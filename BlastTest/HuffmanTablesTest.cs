// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

using Blast.Core;
using Shouldly;
using Xunit;

namespace BlastTests
{
    /// <summary>
    /// Checks every entry of the packed decoder lookup tables against an independent bit-at-a-time
    /// canonical Huffman decoder built the way Mark Adler's <c>blast.c</c> builds its codes.
    /// </summary>
    public class HuffmanTablesTest
    {
        // Compact code lengths from blast.c: high nibble + 1 = repeat count, low nibble = bit length.
        private static readonly byte[] LiteralCompact =
        {
            11, 124, 8, 7, 28, 7, 188, 13, 76, 4, 10, 8, 12, 10, 12, 10, 8, 23, 8,
            9, 7, 6, 7, 8, 7, 6, 55, 8, 23, 24, 12, 11, 7, 9, 11, 12, 6, 7, 22, 5,
            7, 24, 6, 11, 9, 6, 7, 22, 7, 11, 38, 7, 9, 8, 25, 11, 8, 11, 9, 12,
            8, 12, 5, 38, 5, 38, 5, 11, 7, 5, 6, 21, 6, 10, 53, 8, 7, 24, 10, 27,
            44, 253, 253, 253, 252, 252, 252, 13, 12, 45, 12, 45, 12, 61, 12, 45,
            44, 173
        };

        private static readonly byte[] LengthCompact = { 2, 35, 36, 53, 38, 23 };
        private static readonly byte[] DistanceCompact = { 2, 20, 53, 230, 247, 151, 248 };
        private static readonly int[] LengthBase = { 3, 2, 4, 5, 6, 7, 8, 9, 10, 12, 16, 24, 40, 72, 136, 264 };
        private static readonly int[] LengthExtra = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 };

        [Fact]
        public void length_table_matches_reference_decoding_for_every_index()
        {
            var code = new ReferenceCode(LengthCompact, 16);
            HuffmanTables.LengthTable.Length.ShouldBe(HuffmanTables.LengthTokenMask + 1);
            for (int token = 0; token <= HuffmanTables.LengthTokenMask; token++)
            {
                int idx = token >> 1;
                (int sym, int codeLen) = code.Decode(idx);
                uint entry = HuffmanTables.LengthTable[token];

                ((int)((entry >> HuffmanTables.LengthExtraOffsetShift) & 0x3F)).ShouldBe(codeLen + 1, $"index {idx}: code length");
                ((entry & HuffmanTables.LengthLen2Flag) != 0).ShouldBe(LengthBase[sym] == 2, $"index {idx}: length-2 flag");
                ((int)(entry & 0x3F)).ShouldBe(1 + codeLen + LengthExtra[sym], $"index {idx}: token bits");
                ((int)((entry >> HuffmanTables.LengthMaskShift) & 0xFF)).ShouldBe((1 << LengthExtra[sym]) - 1, $"index {idx}: extra mask");
                ((int)(entry >> HuffmanTables.LengthBaseShift)).ShouldBe(LengthBase[sym], $"index {idx}: base length");
            }
        }

        [Fact]
        public void distance_tables_match_reference_decoding_for_every_index()
        {
            var code = new ReferenceCode(DistanceCompact, 64);
            HuffmanTables.DistanceTables.Length.ShouldBe(3 * HuffmanTables.DistanceTableStride);

            for (int dictBits = 4; dictBits <= 6; dictBits++)
            {
                for (int len2 = 0; len2 <= 1; len2++)
                {
                    int lowBits = len2 == 1 ? 2 : dictBits;
                    for (int idx = 0; idx <= HuffmanTables.DistanceTableMask; idx++)
                    {
                        (int high, int codeLen) = code.Decode(idx);
                        int tableIndex = ((dictBits - 4) * HuffmanTables.DistanceTableStride)
                            + (len2 * HuffmanTables.LengthLen2Flag)
                            + idx;
                        uint entry = HuffmanTables.DistanceTables[tableIndex];
                        string where = $"dictBits {dictBits}, len2 {len2}, index {idx}";

                        ((int)((entry >> HuffmanTables.DistanceLowOffsetShift) & 0x3F)).ShouldBe(codeLen, where + ": code length");
                        ((int)(entry & 0x3F)).ShouldBe(codeLen + lowBits, where + ": token bits");
                        ((int)((entry >> HuffmanTables.DistanceMaskShift) & 0x3F)).ShouldBe((1 << lowBits) - 1, where + ": low mask");
                        ((int)(entry >> HuffmanTables.DistanceBaseShift)).ShouldBe((high << lowBits) + 1, where + ": base distance");
                    }
                }
            }
        }

        [Fact]
        public void literal_table_matches_reference_decoding_for_every_index()
        {
            var code = new ReferenceCode(LiteralCompact, 256);
            HuffmanTables.LiteralDirectTable.Length.ShouldBe(HuffmanTables.LiteralDirectMask + 1);
            for (int idx = 0; idx <= HuffmanTables.LiteralDirectMask; idx++)
            {
                (int sym, int codeLen) = code.Decode(idx);
                ushort entry = HuffmanTables.LiteralDirectTable[idx];

                // The decoder addresses entries by byte offset taken from the token (flag bit 0).
                ((idx << 1) & HuffmanTables.LiteralTokenByteOffsetMask).ShouldBe(idx * sizeof(ushort));

                (entry & 0xFF).ShouldBe(codeLen + 1, $"index {idx}: flag + code length");
                (entry >> 8).ShouldBe(sym, $"index {idx}: symbol");
            }
        }

        /// <summary>
        /// Canonical Huffman code decoded one bit at a time with inverted bits, as in blast.c.
        /// </summary>
        private sealed class ReferenceCode
        {
            private readonly int[] _count = new int[14];
            private readonly int[] _symbol;

            public ReferenceCode(byte[] compact, int symbols)
            {
                int[] lengths = new int[symbols];
                int n = 0;
                foreach (byte b in compact)
                {
                    for (int r = (b >> 4) + 1; r > 0; r--)
                    {
                        lengths[n++] = b & 15;
                    }
                }

                n.ShouldBe(symbols);
                foreach (int len in lengths)
                {
                    _count[len]++;
                }

                int[] offs = new int[14];
                for (int len = 1; len < 13; len++)
                {
                    offs[len + 1] = offs[len] + _count[len];
                }

                _symbol = new int[symbols];
                for (int sym = 0; sym < symbols; sym++)
                {
                    _symbol[offs[lengths[sym]]++] = sym;
                }
            }

            // Decodes from LSB-first stream bits; returns the symbol and the number of bits used.
            public (int Symbol, int Length) Decode(int bits)
            {
                int code = 0;
                int first = 0;
                int index = 0;
                for (int len = 1; len <= 13; len++)
                {
                    code |= ((bits >> (len - 1)) & 1) ^ 1;
                    int count = _count[len];
                    if (code < first + count)
                    {
                        return (_symbol[index + (code - first)], len);
                    }

                    index += count;
                    first += count;
                    first <<= 1;
                    code <<= 1;
                }

                throw new System.InvalidOperationException("Incomplete code.");
            }
        }
    }
}
