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

        public const int LiteralDirectBits = 13;
        public const int LiteralDirectMask = (1 << LiteralDirectBits) - 1;

        // The length table is indexed by the token bits including the leading flag (bit 0), which
        // saves a shift on the decode critical path. Entry i holds the decoding of code bits i >> 1,
        // so both values of the flag bit map to the same entry.
        public const int LengthTokenMask = (LengthTableMask << 1) | 1;

        // A literal token's flag bit is always 0, so masking the token with this value yields the
        // byte offset of its two-byte entry in LiteralDirectTable, again without a shift.
        public const int LiteralTokenByteOffsetMask = LiteralDirectMask << 1;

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

        /// <summary>Number of distance table entries per dictionary size (two 256-entry halves).</summary>
        public const int DistanceTableStride = 2 << DistanceTableBits;

        /// <summary>
        /// Packed length lookup table (256 entries), indexed by the copy flag and the seven bits that
        /// follow it (<see cref="LengthTokenMask"/>). Every shift amount counts from the copy flag (bit 0 of the token), so the
        /// decoder applies them to the bit buffer directly:
        /// <list type="bullet">
        /// <item>bits 0..5: flag + code length + extra bits (the whole length part of the token);</item>
        /// <item>bit 8: set for the length-2 symbol, selecting the upper half of the distance table;</item>
        /// <item>bits 9..14: Huffman code length + 1 (the shift that exposes the extra bits);</item>
        /// <item>bits 15..22: extra bits mask (<c>(1 &lt;&lt; extra) - 1</c>);</item>
        /// <item>bits 23..31: base copy length (2..264).</item>
        /// </list>
        /// Fields that serve as shift counts sit in the low six bits of their extracted value, so a
        /// 64-bit shift by the extracted value ignores the higher fields. In particular, shifting the
        /// bit buffer by the whole entry consumes the length part of the token.
        /// </summary>
        public static readonly uint[] LengthTable;

        public const int LengthLen2Flag = 1 << 8;
        public const int LengthExtraOffsetShift = 9;
        public const int LengthMaskShift = 15;
        public const int LengthBaseShift = 23;

        /// <summary>
        /// Packed distance lookup tables, one block of <see cref="DistanceTableStride"/> entries per
        /// dictionary size (4, 5 and 6 low bits, in that order). Within a block, entries 0..255 serve
        /// copies of length 3 or more and entries 256..511 serve length-2 copies, which always carry
        /// two low distance bits. Each entry is indexed by the next eight bits of the token:
        /// <list type="bullet">
        /// <item>bits 0..5: code length + low distance bits (the whole distance part of the token);</item>
        /// <item>bits 6..11: Huffman code length of the high distance symbol (2..8);</item>
        /// <item>bits 12..17: low distance bits mask;</item>
        /// <item>bits 18..31: <c>(high &lt;&lt; lowBits) + 1</c>, the distance before the low bits are added.</item>
        /// </list>
        /// </summary>
        public static readonly uint[] DistanceTables;

        public const int DistanceLowOffsetShift = 6;
        public const int DistanceMaskShift = 12;
        public const int DistanceBaseShift = 18;

        /// <summary>
        /// Direct 13-bit ASCII literal lookup table (8,192 entries, 16 KB) for single-lookup decoding,
        /// indexed by the 13 bits that follow the literal flag (see <see cref="LiteralTokenByteOffsetMask"/>).
        /// Bits 0..7 = flag + code bit length (5..14), bits 8..15 = symbol.
        /// </summary>
        public static readonly ushort[] LiteralDirectTable;

        static HuffmanTables()
        {
            LengthTable = BuildLengthTable();
            DistanceTables = BuildDistanceTables();
            LiteralDirectTable = BuildLiteralDirectTable();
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
                int baseLen = LengthCodeBase[sym];
                uint packed = (uint)(1 + codeLen + extraBits)
                    | (baseLen == 2 ? (uint)LengthLen2Flag : 0u)
                    | ((uint)(codeLen + 1) << LengthExtraOffsetShift)
                    | ((uint)((1 << extraBits) - 1) << LengthMaskShift)
                    | ((uint)baseLen << LengthBaseShift);

                int step = 1 << codeLen;
                for (int idx = reversedCodes[sym]; idx < tableSize; idx += step)
                {
                    table[idx] = packed;
                }
            }

            return WithFlagBit(table);
        }

        private static T[] WithFlagBit<T>(T[] byCode)
        {
            T[] byToken = new T[byCode.Length * 2];
            for (int i = 0; i < byToken.Length; i++)
            {
                byToken[i] = byCode[i >> 1];
            }

            return byToken;
        }

        private static uint[] BuildDistanceTables()
        {
            byte[] lengths = ExpandLengths(DistanceBitLengths, 64);
            ComputeCanonicalStreamCodes(lengths, out ushort[] reversedCodes);

            int halfSize = 1 << DistanceTableBits;
            uint[] tables = new uint[3 * DistanceTableStride];

            for (int dictBits = 4; dictBits <= 6; dictBits++)
            {
                int blockStart = (dictBits - 4) * DistanceTableStride;
                for (int half = 0; half < 2; half++)
                {
                    int lowBits = half == 0 ? dictBits : 2;
                    int halfStart = blockStart + (half * halfSize);

                    for (int sym = 0; sym < 64; sym++)
                    {
                        int codeLen = lengths[sym];
                        uint packed = (uint)(codeLen + lowBits)
                            | ((uint)codeLen << DistanceLowOffsetShift)
                            | ((uint)((1 << lowBits) - 1) << DistanceMaskShift)
                            | ((uint)((sym << lowBits) + 1) << DistanceBaseShift);

                        int step = 1 << codeLen;
                        for (int idx = reversedCodes[sym]; idx < halfSize; idx += step)
                        {
                            tables[halfStart + idx] = packed;
                        }
                    }
                }
            }

            return tables;
        }

        private static ushort[] BuildLiteralDirectTable()
        {
            byte[] lengths = ExpandLengths(LiteralBitLengths, 256);
            ComputeCanonicalStreamCodes(lengths, out ushort[] reversedCodes);

            int directSize = 1 << LiteralDirectBits;
            ushort[] direct = new ushort[directSize];

            for (int sym = 0; sym < 256; sym++)
            {
                int codeLen = lengths[sym];
                ushort packed = (ushort)((codeLen + 1) | (sym << 8));

                int directStep = 1 << codeLen;
                for (int idx = reversedCodes[sym]; idx < directSize; idx += directStep)
                {
                    direct[idx] = packed;
                }
            }

            return direct;
        }
    }
}
