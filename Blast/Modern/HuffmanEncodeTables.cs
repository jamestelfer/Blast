// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

using System;

namespace Blast
{
    /// <summary>
    /// Static encoding tables for the three fixed canonical Huffman codes specified in
    /// <c>docs/blast-protocol.md</c> (Prefix code construction, Copy lengths, Copy distances
    /// and Appendix B). Built once during static initialisation with zero per-call allocation.
    /// </summary>
    /// <remarks>
    /// Every code word is stored bit-reversed into LSB-first wire order so it can be shifted
    /// straight into a <see cref="ulong"/> LSB-first bit accumulator without per-symbol bit
    /// reversal.
    /// </remarks>
    internal static class HuffmanEncodeTables
    {
        public const int MaxCopyLength = 518;
        public const int MinCopyLength = 2;
        public const int MaxLength2Distance = 256;

        // End-of-stream marker: flag bit 1, length index 15 (0000000), extra bits 255 (11111111).
        // Transmission order: 1 0000000 11111111 (16 bits).
        // LSB-first packed value: bit 0 = 1, bits 1..7 = 0, bits 8..15 = 0xFF => 0xFF01.
        public const ulong EndOfStreamBits = 0xFF01UL;
        public const int EndOfStreamBitLength = 16;

        // Copy length code lengths from docs/blast-protocol.md Appendix B (indexes 0..15).
        private static readonly byte[] LengthCodeLengths =
        {
            3, 2, 3, 3, 4, 4, 4, 5, 5, 5, 5, 6, 6, 6, 7, 7
        };

        // Extra-bit counts for length indexes 0..15 from docs/blast-protocol.md "Copy lengths".
        private static readonly byte[] LengthExtraBits =
        {
            0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8
        };

        // Base offsets for length indexes 0..15 (length = base(i) + extra + 2).
        private static readonly ushort[] LengthBase =
        {
            0, 1, 2, 3, 4, 5, 6, 7, 8, 10, 14, 22, 38, 70, 134, 262
        };

        // Distance high-part code lengths from docs/blast-protocol.md Appendix B (indexes 0..63).
        private static readonly byte[] DistanceCodeLengths =
        {
            2, 4, 4, 5, 5, 5, 5, 6, 6, 6, 6, 6, 6, 6, 6, 6,
            6, 6, 6, 6, 6, 6, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7,
            7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7,
            8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8
        };

        // ASCII literal code lengths from docs/blast-protocol.md Appendix B, stored as
        // (startByte, endByteInclusive, bitLength) triples matching Appendix B verbatim.
        private static readonly (byte Start, byte End, byte Bits)[] AsciiLiteralLengthRanges =
        {
            (0x00, 0x00, 11), (0x01, 0x08, 12), (0x09, 0x09,  8), (0x0A, 0x0A,  7),
            (0x0B, 0x0C, 12), (0x0D, 0x0D,  7), (0x0E, 0x19, 12), (0x1A, 0x1A, 13),
            (0x1B, 0x1F, 12), (0x20, 0x20,  4), (0x21, 0x21, 10), (0x22, 0x22,  8),
            (0x23, 0x23, 12), (0x24, 0x24, 10), (0x25, 0x25, 12), (0x26, 0x26, 10),
            (0x27, 0x27,  8), (0x28, 0x29,  7), (0x2A, 0x2A,  8), (0x2B, 0x2B,  9),
            (0x2C, 0x2C,  7), (0x2D, 0x2D,  6), (0x2E, 0x2E,  7), (0x2F, 0x2F,  8),
            (0x30, 0x30,  7), (0x31, 0x31,  6), (0x32, 0x35,  7), (0x36, 0x36,  8),
            (0x37, 0x38,  7), (0x39, 0x3A,  8), (0x3B, 0x3B, 12), (0x3C, 0x3C, 11),
            (0x3D, 0x3D,  7), (0x3E, 0x3E,  9), (0x3F, 0x3F, 11), (0x40, 0x40, 12),
            (0x41, 0x41,  6), (0x42, 0x42,  7), (0x43, 0x44,  6), (0x45, 0x45,  5),
            (0x46, 0x46,  7), (0x47, 0x48,  8), (0x49, 0x49,  6), (0x4A, 0x4A, 11),
            (0x4B, 0x4B,  9), (0x4C, 0x4C,  6), (0x4D, 0x4D,  7), (0x4E, 0x4F,  6),
            (0x50, 0x50,  7), (0x51, 0x51, 11), (0x52, 0x54,  6), (0x55, 0x55,  7),
            (0x56, 0x56,  9), (0x57, 0x57,  8), (0x58, 0x59,  9), (0x5A, 0x5A, 11),
            (0x5B, 0x5B,  8), (0x5C, 0x5C, 11), (0x5D, 0x5D,  9), (0x5E, 0x5E, 12),
            (0x5F, 0x5F,  8), (0x60, 0x60, 12), (0x61, 0x61,  5), (0x62, 0x64,  6),
            (0x65, 0x65,  5), (0x66, 0x68,  6), (0x69, 0x69,  5), (0x6A, 0x6A, 11),
            (0x6B, 0x6B,  7), (0x6C, 0x6C,  5), (0x6D, 0x6D,  6), (0x6E, 0x6F,  5),
            (0x70, 0x70,  6), (0x71, 0x71, 10), (0x72, 0x75,  5), (0x76, 0x76,  8),
            (0x77, 0x77,  7), (0x78, 0x79,  8), (0x7A, 0x7A, 10), (0x7B, 0x7C, 11),
            (0x7D, 0x7F, 12), (0x80, 0xAF, 13), (0xB0, 0xDF, 12), (0xE0, 0xE0, 13),
            (0xE1, 0xE1, 12), (0xE2, 0xE4, 13), (0xE5, 0xE5, 12), (0xE6, 0xE8, 13),
            (0xE9, 0xE9, 12), (0xEA, 0xED, 13), (0xEE, 0xEE, 12), (0xEF, 0xF1, 13),
            (0xF2, 0xF4, 12), (0xF5, 0xFF, 13)
        };

        /// <summary>
        /// Pre-packed ASCII literal tokens (flag bit <c>0</c> plus Huffman code) in LSB-first order,
        /// indexed by literal byte value <c>0..255</c>.
        /// Bits 0..13 hold the wire bits (with bit 0 equal to 0); bits 24..31 hold total bit length (5..14).
        /// </summary>
        public static readonly uint[] AsciiLiteralTokens;

        /// <summary>
        /// Pre-packed copy length tokens (flag bit <c>1</c>, length prefix code and extra bits)
        /// in LSB-first order, indexed directly by copy length <c>2..518</c>.
        /// Bits 0..15 hold the wire bits; bits 24..31 hold total bit length (3..16).
        /// </summary>
        public static readonly uint[] CopyLengthTokens;

        /// <summary>
        /// Pre-packed distance high-part prefix codes in LSB-first order, indexed by high value <c>0..63</c>.
        /// Bits 0..7 hold the wire bits; bits 24..31 hold bit length (2..8).
        /// </summary>
        public static readonly uint[] DistanceHighCodes;

        static HuffmanEncodeTables()
        {
            AsciiLiteralTokens = BuildAsciiLiteralTokens();
            CopyLengthTokens = BuildCopyLengthTokens();
            DistanceHighCodes = BuildDistanceHighCodes();
        }

        private static uint[] BuildAsciiLiteralTokens()
        {
            byte[] lengths = new byte[256];
            for (int i = 0; i < AsciiLiteralLengthRanges.Length; i++)
            {
                var (start, end, bits) = AsciiLiteralLengthRanges[i];
                for (int sym = start; sym <= end; sym++)
                {
                    lengths[sym] = bits;
                }
            }

            uint[] codes = BuildReversedComplementedCodes(lengths, maxBits: 13);
            uint[] tokens = new uint[256];
            for (int sym = 0; sym < 256; sym++)
            {
                // Flag bit 0 at bit position 0, followed by the reversed code starting at bit 1.
                uint wireBits = codes[sym] << 1;
                uint totalLen = (uint)(lengths[sym] + 1);
                tokens[sym] = wireBits | (totalLen << 24);
            }

            return tokens;
        }

        private static uint[] BuildCopyLengthTokens()
        {
            uint[] codes = BuildReversedComplementedCodes(LengthCodeLengths, maxBits: 7);
            uint[] tokens = new uint[MaxCopyLength + 1];

            for (int i = 0; i < 16; i++)
            {
                int codeLen = LengthCodeLengths[i];
                int extraBits = LengthExtraBits[i];
                int baseLen = LengthBase[i] + 2;
                int count = 1 << extraBits;
                uint prefix = 1u | (codes[i] << 1); // copy flag bit 1 at bit 0, then length code
                int prefixLen = 1 + codeLen;

                for (int extra = 0; extra < count; extra++)
                {
                    int copyLen = baseLen + extra;
                    if (copyLen > MaxCopyLength)
                    {
                        // Copy length 519 is reserved for end of stream and must never be emitted as a copy.
                        break;
                    }

                    uint wireBits = prefix | ((uint)extra << prefixLen);
                    uint totalLen = (uint)(prefixLen + extraBits);
                    tokens[copyLen] = wireBits | (totalLen << 24);
                }
            }

            return tokens;
        }

        private static uint[] BuildDistanceHighCodes()
        {
            uint[] codes = BuildReversedComplementedCodes(DistanceCodeLengths, maxBits: 8);
            uint[] packed = new uint[64];
            for (int high = 0; high < 64; high++)
            {
                packed[high] = codes[high] | ((uint)DistanceCodeLengths[high] << 24);
            }

            return packed;
        }

        /// <summary>
        /// Constructs canonical Huffman codes from <paramref name="lengths"/>, complements every
        /// bit as required by the specification, and reverses each code into LSB-first wire order
        /// so bit 0 is the first bit transmitted.
        /// </summary>
        private static uint[] BuildReversedComplementedCodes(byte[] lengths, int maxBits)
        {
            int n = lengths.Length;
            int[] count = new int[maxBits + 1];
            for (int i = 0; i < n; i++)
            {
                count[lengths[i]]++;
            }

            int[] nextCode = new int[maxBits + 1];
            int code = 0;
            for (int bits = 1; bits <= maxBits; bits++)
            {
                code = (code + count[bits - 1]) << 1;
                nextCode[bits] = code;
            }

            uint[] wireCodes = new uint[n];
            for (int sym = 0; sym < n; sym++)
            {
                int len = lengths[sym];
                int canonical = nextCode[len]++;
                int complemented = canonical ^ ((1 << len) - 1);
                wireCodes[sym] = ReverseBits((uint)complemented, len);
            }

            return wireCodes;
        }

        private static uint ReverseBits(uint value, int bitCount)
        {
            uint reversed = 0;
            for (int i = 0; i < bitCount; i++)
            {
                reversed = (reversed << 1) | (value & 1u);
                value >>= 1;
            }

            return reversed;
        }
    }
}
