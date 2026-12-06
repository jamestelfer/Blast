// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

namespace Blast.Core
{
    /// <summary>
    /// Static lookup tables for the three fixed canonical Huffman codes of the PKWare DCL
    /// implode format. All tables are built once during static initialisation and shared across
    /// calls with zero per-call allocation.
    /// </summary>
    internal static class HuffmanTables
    {
        public const int MaxBits = 13;

        public const int LengthTableBits = 7;
        public const int LengthTableMask = (1 << LengthTableBits) - 1;

        public const int DistanceTableBits = 8;
        public const int DistanceTableMask = (1 << DistanceTableBits) - 1;

        public const int LiteralPrimaryBits = 8;
        public const int LiteralPrimaryMask = (1 << LiteralPrimaryBits) - 1;
        public const int LiteralSecondaryBits = 5;
        public const int LiteralSecondaryMask = (1 << LiteralSecondaryBits) - 1;
        public const ushort LiteralEscapeFlag = 0x8000;

        public const int LiteralDirectBits = 13;
        public const int LiteralDirectMask = (1 << LiteralDirectBits) - 1;

        // Compact run-length code lengths from the Blast specification:
        // high nibble + 1 = repeat count, low nibble = bit length.
        private static readonly byte[] LiteralBitLengths =
        {
            11, 124, 8, 7, 28, 7, 188, 13, 76, 4, 10, 8, 12, 10, 12, 10, 8, 23, 8,
            9, 7, 6, 7, 8, 7, 6, 55, 8, 23, 24, 12, 11, 7, 9, 11, 12, 6, 7, 22, 5,
            7, 24, 6, 11, 9, 6, 7, 22, 7, 11, 38, 7, 9, 8, 25, 11, 8, 11, 9, 12,
            8, 12, 5, 38, 5, 38, 5, 11, 7, 5, 6, 21, 6, 10, 53, 8, 7, 24, 10, 27,
            44, 253, 253, 253, 252, 252, 252, 13, 12, 45, 12, 45, 12, 61, 12, 45,
            44, 173
        };

        private static readonly byte[] LengthBitLengths = { 2, 35, 36, 53, 38, 23 };
        private static readonly byte[] DistanceBitLengths = { 2, 20, 53, 230, 247, 151, 248 };

        private static readonly short[] LengthCodeBase =
        {
            3, 2, 4, 5, 6, 7, 8, 9, 10, 12, 16, 24, 40, 72, 136, 264
        };

        private static readonly byte[] LengthCodeExtra =
        {
            0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8
        };

        /// <summary>
        /// Packed 7-bit length lookup table (128 entries).
        /// Bits 0..3: Huffman code bit length (2..7).
        /// Bits 4..7: extra bits count (0..8).
        /// Bits 8..15: total token bits after the 1-bit flag (codeLen + extraBits, 2..15).
        /// Bits 16..31: base copy length (2..264).
        /// </summary>
        public static readonly uint[] LengthTable;

        /// <summary>
        /// Packed 8-bit distance high-code lookup table (256 entries).
        /// Bits 0..7: distance high symbol (0..63).
        /// Bits 8..15: Huffman code bit length (2..8).
        /// </summary>
        public static readonly ushort[] DistanceTable;

        /// <summary>
        /// Two-level ASCII literal primary table (256 entries, 8-bit index).
        /// If bit 15 is 0: bits 0..7 = symbol, bits 8..11 = code bit length (4..8).
        /// If bit 15 is 1: bits 0..14 = base offset into <see cref="LiteralSecondaryTable"/>.
        /// </summary>
        public static readonly ushort[] LiteralPrimaryTable;

        /// <summary>
        /// Two-level ASCII literal secondary table (indexed by <c>baseOffset + ((bits &gt;&gt; 8) &amp; 0x1F)</c>).
        /// Bits 0..7 = symbol, bits 8..15 = full code bit length (9..13).
        /// </summary>
        public static readonly ushort[] LiteralSecondaryTable;

        /// <summary>
        /// Direct 13-bit ASCII literal lookup table (8,192 entries) for single-lookup decoding.
        /// Bits 0..7 = symbol, bits 8..15 = code bit length (4..13).
        /// </summary>
        public static readonly ushort[] LiteralDirectTable;

        static HuffmanTables()
        {
            LengthTable = BuildLengthTable();
            DistanceTable = BuildDistanceTable();
            BuildLiteralTables(out LiteralPrimaryTable, out LiteralSecondaryTable, out LiteralDirectTable);
        }

        private static byte[] ExpandLengths(byte[] compacted, int symbolCount)
        {
            byte[] lengths = new byte[symbolCount];
            int symbol = 0;
            for (int i = 0; i < compacted.Length; i++)
            {
                int entry = compacted[i];
                int repeat = (entry >> 4) + 1;
                byte bitLen = (byte)(entry & 0x0F);
                while (repeat-- > 0 && symbol < symbolCount)
                {
                    lengths[symbol++] = bitLen;
                }
            }

            return lengths;
        }

        private static void ComputeCanonicalStreamCodes(
            byte[] lengths,
            out ushort[] streamCodes)
        {
            int n = lengths.Length;
            int[] count = new int[MaxBits + 1];
            for (int i = 0; i < n; i++)
            {
                count[lengths[i]]++;
            }

            int[] nextCode = new int[MaxBits + 1];
            int code = 0;
            for (int bits = 1; bits <= MaxBits; bits++)
            {
                code = (code + count[bits - 1]) << 1;
                nextCode[bits] = code;
            }

            streamCodes = new ushort[n];
            for (int sym = 0; sym < n; sym++)
            {
                int len = lengths[sym];
                if (len == 0)
                {
                    continue;
                }

                int canonical = nextCode[len]++;
                // Stream code is the bitwise complement of the canonical code, transmitted MSB first.
                // Reverse the low len bits so bit 0 is the first bit read from the LSB-first stream.
                int complemented = canonical ^ ((1 << len) - 1);
                streamCodes[sym] = (ushort)ReverseBits(complemented, len);
            }
        }

        private static int ReverseBits(int value, int bitCount)
        {
            int reversed = 0;
            for (int i = 0; i < bitCount; i++)
            {
                reversed = (reversed << 1) | (value & 1);
                value >>= 1;
            }

            return reversed;
        }

        private static uint[] BuildLengthTable()
        {
            byte[] lengths = ExpandLengths(LengthBitLengths, 16);
            ComputeCanonicalStreamCodes(lengths, out ushort[] reversedCodes);

            int tableSize = 1 << LengthTableBits;
            uint[] table = new uint[tableSize];

            for (int sym = 0; sym < 16; sym++)
            {
                int codeLen = lengths[sym];
                int extraBits = LengthCodeExtra[sym];
                int totalBits = codeLen + extraBits;
                int baseLen = LengthCodeBase[sym];
                uint packed = (uint)codeLen
                    | ((uint)extraBits << 4)
                    | ((uint)totalBits << 8)
                    | ((uint)baseLen << 16);

                int step = 1 << codeLen;
                for (int idx = reversedCodes[sym]; idx < tableSize; idx += step)
                {
                    table[idx] = packed;
                }
            }

            return table;
        }

        private static ushort[] BuildDistanceTable()
        {
            byte[] lengths = ExpandLengths(DistanceBitLengths, 64);
            ComputeCanonicalStreamCodes(lengths, out ushort[] reversedCodes);

            int tableSize = 1 << DistanceTableBits;
            ushort[] table = new ushort[tableSize];

            for (int sym = 0; sym < 64; sym++)
            {
                int codeLen = lengths[sym];
                ushort packed = (ushort)(sym | (codeLen << 8));
                int step = 1 << codeLen;
                for (int idx = reversedCodes[sym]; idx < tableSize; idx += step)
                {
                    table[idx] = packed;
                }
            }

            return table;
        }

        private static void BuildLiteralTables(
            out ushort[] primary,
            out ushort[] secondary,
            out ushort[] direct)
        {
            byte[] lengths = ExpandLengths(LiteralBitLengths, 256);
            ComputeCanonicalStreamCodes(lengths, out ushort[] reversedCodes);

            int directSize = 1 << LiteralDirectBits;
            direct = new ushort[directSize];

            int primarySize = 1 << LiteralPrimaryBits;
            primary = new ushort[primarySize];

            int secondaryBlockSize = 1 << LiteralSecondaryBits;
            bool[] needsSecondary = new bool[primarySize];
            int secondaryPrefixCount = 0;

            for (int sym = 0; sym < 256; sym++)
            {
                int codeLen = lengths[sym];
                ushort packed = (ushort)(sym | (codeLen << 8));

                int directStep = 1 << codeLen;
                for (int idx = reversedCodes[sym]; idx < directSize; idx += directStep)
                {
                    direct[idx] = packed;
                }

                if (codeLen <= LiteralPrimaryBits)
                {
                    int primaryStep = 1 << codeLen;
                    for (int idx = reversedCodes[sym]; idx < primarySize; idx += primaryStep)
                    {
                        primary[idx] = packed;
                    }
                }
                else
                {
                    int prefix = reversedCodes[sym] & LiteralPrimaryMask;
                    if (!needsSecondary[prefix])
                    {
                        needsSecondary[prefix] = true;
                        secondaryPrefixCount++;
                    }
                }
            }

            secondary = new ushort[secondaryPrefixCount * secondaryBlockSize];
            int nextOffset = 0;
            for (int prefix = 0; prefix < primarySize; prefix++)
            {
                if (needsSecondary[prefix])
                {
                    primary[prefix] = (ushort)(LiteralEscapeFlag | nextOffset);
                    nextOffset += secondaryBlockSize;
                }
            }

            for (int sym = 0; sym < 256; sym++)
            {
                int codeLen = lengths[sym];
                if (codeLen <= LiteralPrimaryBits)
                {
                    continue;
                }

                int code = reversedCodes[sym];
                int prefix = code & LiteralPrimaryMask;
                int baseOffset = primary[prefix] & ~LiteralEscapeFlag;
                int suffix = code >> LiteralPrimaryBits;
                int suffixLen = codeLen - LiteralPrimaryBits;
                ushort packed = (ushort)(sym | (codeLen << 8));

                int step = 1 << suffixLen;
                for (int idx = suffix; idx < secondaryBlockSize; idx += step)
                {
                    secondary[baseOffset + idx] = packed;
                }
            }
        }
    }
}
