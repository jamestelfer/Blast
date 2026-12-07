// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

#if !BLAST_NETSTANDARD20

using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Blast;
using BlastTests.Legacy;
using Shouldly;
using Xunit;

namespace BlastTests
{
    /// <summary>
    /// Proves that the optimised <see cref="BlastEncoderCore"/> produces output byte-identical to
    /// the frozen 2.0.0 encoder (<see cref="LegacyBlastEncoderCore"/>) for every input, option and
    /// chunking pattern, and that its match finder satisfies the documented selection contract
    /// at every position.
    /// </summary>
    public class BlastEncoderDifferentialTest
    {
        private static readonly (BlastLiteralMode Mode, BlastDictionarySize DictSize)[] AllCombinations =
        {
            (BlastLiteralMode.Binary, BlastDictionarySize.Size1024),
            (BlastLiteralMode.Binary, BlastDictionarySize.Size2048),
            (BlastLiteralMode.Binary, BlastDictionarySize.Size4096),
            (BlastLiteralMode.Ascii, BlastDictionarySize.Size1024),
            (BlastLiteralMode.Ascii, BlastDictionarySize.Size2048),
            (BlastLiteralMode.Ascii, BlastDictionarySize.Size4096)
        };

        private static readonly int[] Lengths =
        {
            0, 1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 255, 256, 257, 258, 517, 518, 519, 520, 521,
            1023, 1024, 1025, 2047, 2048, 2049, 4095, 4096, 4097, 4616, 5000, 8191, 8192, 8193,
            8711, 8712, 8713, 9000, 12807, 12808, 12809, 16904, 20000
        };

        private static readonly string[] CorpusFiles =
        {
            "real-world/test.log",
            "real-world/datasus/STAC2401.dbf-body.bin",
            "generated/lorem-medium.txt",
            "generated/mixed-256k.bin",
            "edge/run-100k.bin",
            "edge/max-distance-4096.bin"
        };

        public static IEnumerable<object[]> Profiles()
        {
            foreach (Profile profile in Enum.GetValues<Profile>())
            {
                yield return new object[] { profile };
            }
        }

        public static IEnumerable<object[]> CorpusCases()
        {
            foreach (string file in CorpusFiles)
            {
                yield return new object[] { file };
            }
        }

        public enum Profile
        {
            Random,
            TwoLetter,
            Runs,
            Period1,
            Period2,
            Period3,
            Period4,
            Period5,
            Period6,
            Period7,
            DbfRecords,
            Text,
            NearRepeats
        }

        // ---------------------------------------------------------------------
        // Match finder contract (brute-force oracle at every position)
        // ---------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(Profiles))]
        public void match_finder_satisfies_contract_at_every_position(Profile profile)
        {
            var rng = new Random(0x3A7C + (int)profile);
            foreach (int dictSize in new[] { 1024, 2048, 4096 })
            {
                foreach (int length in new[] { 2, 3, 600, 3000 })
                {
                    byte[] data = Generate(profile, length, rng);
                    CheckMatchFinder(data, dictSize, rng, stride: false);
                    CheckMatchFinder(data, dictSize, rng, stride: true);
                }
            }
        }

        [Fact]
        public void binary_mode_copies_always_cost_fewer_bits_than_literals()
        {
            // Justifies skipping the bit-cost comparison in binary mode: every encodable copy of
            // length 2..4 is cheaper than 9 bits per literal for all dictionary sizes.
            uint[] lenTokens = HuffmanEncodeTables.CopyLengthTokens;
            uint[] distTokens = HuffmanEncodeTables.DistanceHighCodes;
            foreach (int dictBits in new[] { 4, 5, 6 })
            {
                for (int len = 2; len <= 4; len++)
                {
                    int maxDist = len == 2 ? HuffmanEncodeTables.MaxLength2Distance : 64 << dictBits;
                    int lowBits = len == 2 ? 2 : dictBits;
                    for (int dist = 1; dist <= maxDist; dist++)
                    {
                        int copyBits = (int)(lenTokens[len] >> 24) + (int)(distTokens[(dist - 1) >> lowBits] >> 24) + lowBits;
                        copyBits.ShouldBeLessThan(9 * len);
                    }
                }
            }
        }

        // ---------------------------------------------------------------------
        // Whole-encoder differential tests against the frozen 2.0.0 encoder
        // ---------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(Profiles))]
        public void one_shot_output_matches_legacy_encoder(Profile profile)
        {
            var rng = new Random(0x51DE + (int)profile);
            foreach (int length in Lengths)
            {
                byte[] data = Generate(profile, length, rng);
                foreach (var (mode, dictSize) in AllCombinations)
                {
                    byte[] expected = EncodeLegacyOneShot(data, mode, dictSize);
                    var options = new BlastCompressOptions { LiteralMode = mode, DictionarySize = dictSize };

                    byte[] destination = new byte[expected.Length + 64];
                    BlastCodec.TryCompress(data, destination, out int written, options).ShouldBeTrue();
                    AssertSame(expected, destination.AsSpan(0, written).ToArray(), profile, length, mode, dictSize, "TryCompress");

                    // Exact-size and one-byte-short destinations exercise the pause path.
                    BlastCodec.TryCompress(data, new byte[expected.Length], out written, options).ShouldBeTrue();
                    written.ShouldBe(expected.Length);
                    BlastCodec.TryCompress(data, new byte[expected.Length - 1], out _, options).ShouldBeFalse();

                    AssertSame(expected, BlastCodec.Compress(data, options), profile, length, mode, dictSize, "Compress(span)");
                }
            }
        }

        [Theory]
        [MemberData(nameof(Profiles))]
        public void chunked_core_matches_legacy_call_for_call(Profile profile)
        {
            var rng = new Random(0xC0DE + (int)profile);
            foreach (int length in Lengths)
            {
                if (length > 13000 && profile != Profile.Text && profile != Profile.DbfRecords)
                {
                    continue;
                }

                byte[] data = Generate(profile, length, rng);
                foreach (var (mode, dictSize) in AllCombinations)
                {
                    int seed = rng.Next();
                    CompareChunked(data, mode, dictSize, seed, maxIn: 3000, maxOut: 40);
                    CompareChunked(data, mode, dictSize, seed + 1, maxIn: 9000, maxOut: 3000);
                }
            }
        }

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void corpus_originals_match_legacy_encoder(string relativePath)
        {
            byte[] data = File.ReadAllBytes(Path.Combine(FindCorpusDirectory(), relativePath));
            var rng = new Random(relativePath.Length);
            foreach (var (mode, dictSize) in AllCombinations)
            {
                byte[] expected = EncodeLegacyOneShot(data, mode, dictSize);
                var options = new BlastCompressOptions { LiteralMode = mode, DictionarySize = dictSize };
                byte[] destination = new byte[expected.Length + 64];
                BlastCodec.TryCompress(data, destination, out int written, options).ShouldBeTrue();
                AssertSame(expected, destination.AsSpan(0, written).ToArray(), Profile.Random, data.Length, mode, dictSize, relativePath);

                CompareChunked(data, mode, dictSize, rng.Next(), maxIn: 70000, maxOut: 9000);
                CompareStream(data, mode, dictSize, rng.Next());
            }
        }

        [Theory]
        [MemberData(nameof(Profiles))]
        public void compression_stream_matches_legacy_encoder(Profile profile)
        {
            var rng = new Random(0x57EA + (int)profile);
            foreach (int length in new[] { 0, 1, 3, 519, 4097, 8713, 12808, 20000 })
            {
                byte[] data = Generate(profile, length, rng);
                foreach (var (mode, dictSize) in AllCombinations)
                {
                    CompareStream(data, mode, dictSize, rng.Next());
                }
            }
        }

        [Fact]
        public void position_renormalisation_preserves_output()
        {
            var rng = new Random(0xBEEF);
            byte[] data = Generate(Profile.Text, 300_000, rng);
            foreach (var (mode, dictSize) in AllCombinations)
            {
                foreach (int threshold in new[] { 1 << 16, (1 << 16) + 4097, 1 << 17 })
                {
                    CompareChunked(data, mode, dictSize, rng.Next(), maxIn: 20000, maxOut: 20000, renormaliseThreshold: threshold);
                }
            }
        }

        // ---------------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------------

        private static void CheckMatchFinder(byte[] data, int dictSize, Random rng, bool stride)
        {
            const int Hash3Size = 1 << 13;
            int[] tables = new int[Hash3Size + 8192];
            ushort[] pairs = new ushort[1 << 16];

            // Garbage in the chain links and pair table must never influence the result.
            for (int i = Hash3Size; i < tables.Length; i++)
            {
                tables[i] = rng.Next(-5, data.Length + 5);
            }

            for (int i = 0; i < pairs.Length; i++)
            {
                pairs[i] = (ushort)rng.Next(0, 65536);
            }

            tables.AsSpan(0, Hash3Size).Fill(-1);
            int hashedUpTo = 0;
            ref byte buf = ref MemoryMarshal.GetArrayDataReference(data);
            ref int head3 = ref MemoryMarshal.GetArrayDataReference(tables);
            ref int chain = ref tables[Hash3Size];
            ref ushort pairRef = ref MemoryMarshal.GetArrayDataReference(pairs);

            int q = 0;
            while (q < data.Length)
            {
                // Occasionally probe with a lazy-lookahead threshold first, exactly as the encoder does.
                if (rng.Next(4) == 0)
                {
                    int threshold = rng.Next(2, 10);
                    int lookahead = BlastEncoderCore.FindMatch(
                        ref buf, q, data.Length, 0, dictSize, threshold, ref hashedUpTo, ref head3, ref chain, ref pairRef);
                    int expectedLookahead = BruteForce(data, q, dictSize, threshold);
                    if (lookahead != expectedLookahead)
                    {
                        throw new ShouldAssertException(
                            $"Thresholded match mismatch at q={q}, threshold={threshold}, dict={dictSize}: " +
                            $"got {Describe(lookahead)}, expected {Describe(expectedLookahead)}");
                    }
                }

                int match = BlastEncoderCore.FindMatch(
                    ref buf, q, data.Length, 0, dictSize, 0, ref hashedUpTo, ref head3, ref chain, ref pairRef);
                int expected = BruteForce(data, q, dictSize, 0);
                if (match != expected)
                {
                    throw new ShouldAssertException(
                        $"Match mismatch at q={q}, dict={dictSize}, n={data.Length}: got {Describe(match)}, expected {Describe(expected)}");
                }

                // With stride, skip ahead like an emitted copy so insertion is deferred across gaps.
                int len = match >> 16;
                q += stride && len >= 2 ? len : 1;
            }
        }

        private static string Describe(int packed) => $"(len {packed >> 16}, dist {packed & 0xFFFF})";

        /// <summary>
        /// Direct implementation of the match selection contract documented on
        /// <see cref="BlastEncoderCore"/>.
        /// </summary>
        private static int BruteForce(byte[] data, int q, int dictSize, int threshold)
        {
            int n = data.Length;
            if (n - q < 2 || q == 0)
            {
                return 0;
            }

            int maxLen = Math.Min(518, n - q);
            int best = 0;
            int bestPos = -1;
            int nearest = -1;
            for (int c = q - 1; c >= Math.Max(0, q - dictSize); c--)
            {
                if (data[c] != data[q] || data[c + 1] != data[q + 1])
                {
                    continue;
                }

                if (nearest < 0)
                {
                    nearest = c;
                }

                int len = data.AsSpan(c, maxLen).CommonPrefixLength(data.AsSpan(q, maxLen));

                if (len > best)
                {
                    best = len;
                    bestPos = c;
                }
            }

            if (threshold > 0)
            {
                return best > threshold ? (best << 16) | (q - bestPos) : 0;
            }

            if (best >= 3)
            {
                return (best << 16) | (q - bestPos);
            }

            if (best == 2 && q - nearest <= 256)
            {
                return (2 << 16) | (q - nearest);
            }

            return 0;
        }

        private static byte[] EncodeLegacyOneShot(byte[] data, BlastLiteralMode mode, BlastDictionarySize dictSize)
        {
            var core = LegacyBlastEncoderCore.Create(mode, dictSize);
            byte[] output = new byte[data.Length * 2 + 64];
            try
            {
                core.Encode(data, output, out int consumed, out int written, isFinalBlock: true)
                    .ShouldBe(OperationStatus.Done);
                consumed.ShouldBe(data.Length);
                return output.AsSpan(0, written).ToArray();
            }
            finally
            {
                core.Dispose();
            }
        }

        private static void CompareChunked(
            byte[] data,
            BlastLiteralMode mode,
            BlastDictionarySize dictSize,
            int seed,
            int maxIn,
            int maxOut,
            int renormaliseThreshold = 1 << 30)
        {
            var rngNew = new Random(seed);
            var legacy = LegacyBlastEncoderCore.Create(mode, dictSize);
            var current = BlastEncoderCore.Create(mode, dictSize, renormaliseThreshold);
            byte[] outLegacy = new byte[maxOut];
            byte[] outCurrent = new byte[maxOut];
            int inPos = 0;
            int calls = 0;

            try
            {
                while (true)
                {
                    int sliceLen = Math.Min(rngNew.Next(0, maxIn + 1), data.Length - inPos);
                    bool isFinal = inPos + sliceLen == data.Length && rngNew.Next(3) != 0;
                    int outLen = rngNew.Next(0, maxOut + 1);
                    ReadOnlySpan<byte> slice = data.AsSpan(inPos, sliceLen);

                    OperationStatus s1 = legacy.Encode(slice, outLegacy.AsSpan(0, outLen), out int c1, out int w1, isFinal);
                    OperationStatus s2 = current.Encode(slice, outCurrent.AsSpan(0, outLen), out int c2, out int w2, isFinal);

                    if (s1 != s2 || c1 != c2 || w1 != w2 ||
                        !outLegacy.AsSpan(0, w1).SequenceEqual(outCurrent.AsSpan(0, w2)))
                    {
                        throw new ShouldAssertException(
                            $"Chunked divergence at call {calls} (n={data.Length}, {mode}, {dictSize}, seed={seed}, inPos={inPos}): " +
                            $"legacy {s1}/{c1}/{w1}, current {s2}/{c2}/{w2}");
                    }

                    inPos += c1;
                    calls++;
                    if (s1 == OperationStatus.Done)
                    {
                        break;
                    }
                }
            }
            finally
            {
                legacy.Dispose();
                current.Dispose();
            }
        }

        private static void CompareStream(byte[] data, BlastLiteralMode mode, BlastDictionarySize dictSize, int seed)
        {
            const int StreamOutputBufferSize = 16384; // BlastCompressionStream.OutputBufferSize
            var rng = new Random(seed);
            var writes = new List<int>();
            int remaining = data.Length;
            while (remaining > 0)
            {
                int w = Math.Min(remaining, rng.Next(2) == 0 ? rng.Next(1, 64) : rng.Next(1, 40000));
                writes.Add(w);
                remaining -= w;
            }

            // Legacy core driven exactly as BlastCompressionStream drives its core.
            var legacy = LegacyBlastEncoderCore.Create(mode, dictSize);
            using var expected = new MemoryStream();
            byte[] buffer = new byte[StreamOutputBufferSize];
            try
            {
                int offset = 0;
                foreach (int w in writes)
                {
                    int end = offset + w;
                    while (offset < end)
                    {
                        OperationStatus status = legacy.Encode(
                            data.AsSpan(offset, end - offset), buffer, out int consumed, out int written, isFinalBlock: false);
                        offset += consumed;
                        expected.Write(buffer, 0, written);
                        if (status == OperationStatus.NeedMoreData || status == OperationStatus.Done)
                        {
                            break;
                        }
                    }
                }

                while (true)
                {
                    OperationStatus status = legacy.Encode(
                        ReadOnlySpan<byte>.Empty, buffer, out _, out int written, isFinalBlock: true);
                    expected.Write(buffer, 0, written);
                    if (status == OperationStatus.Done)
                    {
                        break;
                    }
                }
            }
            finally
            {
                legacy.Dispose();
            }

            using var actual = new MemoryStream();
            var options = new BlastCompressOptions { LiteralMode = mode, DictionarySize = dictSize };
            using (var stream = new BlastCompressionStream(actual, options, leaveOpen: true))
            {
                int offset = 0;
                foreach (int w in writes)
                {
                    stream.Write(data, offset, w);
                    offset += w;
                }
            }

            AssertSame(expected.ToArray(), actual.ToArray(), Profile.Random, data.Length, mode, dictSize, "stream");
        }

        private static void AssertSame(
            byte[] expected,
            byte[] actual,
            Profile profile,
            int length,
            BlastLiteralMode mode,
            BlastDictionarySize dictSize,
            string path)
        {
            if (expected.AsSpan().SequenceEqual(actual))
            {
                return;
            }

            int i = 0;
            while (i < expected.Length && i < actual.Length && expected[i] == actual[i])
            {
                i++;
            }

            throw new ShouldAssertException(
                $"{path} output differs from legacy encoder for {profile} n={length} {mode} {dictSize}: " +
                $"first difference at byte {i} (expected length {expected.Length}, actual {actual.Length})");
        }

        private static byte[] Generate(Profile profile, int length, Random rng)
        {
            byte[] data = new byte[length];
            switch (profile)
            {
                case Profile.Random:
                    rng.NextBytes(data);
                    break;

                case Profile.TwoLetter:
                    for (int i = 0; i < length; i++)
                    {
                        data[i] = rng.Next(2) == 0 ? (byte)'a' : (byte)'b';
                    }

                    break;

                case Profile.Runs:
                    {
                        int pos = 0;
                        while (pos < length)
                        {
                            byte b = (byte)rng.Next(0, 4);
                            int run = Math.Min(rng.Next(1, rng.Next(2) == 0 ? 8 : 1200), length - pos);
                            data.AsSpan(pos, run).Fill(b);
                            pos += run;
                        }

                        break;
                    }

                case Profile.Period1:
                case Profile.Period2:
                case Profile.Period3:
                case Profile.Period4:
                case Profile.Period5:
                case Profile.Period6:
                case Profile.Period7:
                    {
                        int period = profile - Profile.Period1 + 1;
                        byte[] unit = new byte[period];
                        rng.NextBytes(unit);
                        for (int i = 0; i < length; i++)
                        {
                            data[i] = unit[i % period];
                        }

                        // Sparse mutations break runs at awkward places.
                        for (int m = 0; m < length / 997; m++)
                        {
                            data[rng.Next(length)] ^= (byte)rng.Next(1, 256);
                        }

                        break;
                    }

                case Profile.DbfRecords:
                    {
                        // Fixed-width records: space-padded text, zero-padded numbers, dates.
                        var sb = new StringBuilder();
                        string[] names = { "SAO PAULO", "RIO DE JANEIRO", "BELO HORIZONTE", "CURITIBA", "RECIFE" };
                        while (sb.Length < length)
                        {
                            sb.Append(' ');
                            sb.Append(names[rng.Next(names.Length)].PadRight(20));
                            sb.Append(rng.Next(0, 100000).ToString("D8"));
                            sb.Append("2024").Append(rng.Next(1, 13).ToString("D2")).Append(rng.Next(1, 29).ToString("D2"));
                            sb.Append(rng.Next(3) == 0 ? "S" : "N");
                            sb.Append(new string(' ', rng.Next(0, 3) == 0 ? 30 : 12));
                            sb.Append(rng.Next(0, 1000).ToString().PadLeft(10, '0'));
                        }

                        Encoding.ASCII.GetBytes(sb.ToString(0, length), data);
                        break;
                    }

                case Profile.Text:
                    {
                        string[] words = { "lorem", "ipsum", "dolor", "sit", "amet", "the", "a", "consectetur", "e", "ee", "est", "\n" };
                        var sb = new StringBuilder();
                        while (sb.Length < length)
                        {
                            sb.Append(words[rng.Next(words.Length)]).Append(rng.Next(5) == 0 ? ", " : " ");
                        }

                        Encoding.ASCII.GetBytes(sb.ToString(0, length), data);
                        break;
                    }

                case Profile.NearRepeats:
                    {
                        // Blocks repeated from random distances up to just beyond the largest
                        // window, with a few bytes changed, to stress equal-length tie breaks.
                        int pos = 0;
                        while (pos < length)
                        {
                            if (pos > 64 && rng.Next(3) != 0)
                            {
                                int dist = rng.Next(1, Math.Min(pos, 4200) + 1);
                                int len = Math.Min(rng.Next(2, 700), length - pos);
                                for (int k = 0; k < len; k++)
                                {
                                    data[pos + k] = data[pos + k - dist];
                                }

                                if (rng.Next(2) == 0)
                                {
                                    data[pos + rng.Next(len)] ^= 1;
                                }

                                pos += len;
                            }
                            else
                            {
                                data[pos++] = (byte)rng.Next(0, 6);
                            }
                        }

                        break;
                    }
            }

            return data;
        }

        private static string FindCorpusDirectory()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                string candidate = Path.Combine(dir.FullName, "BlastTest", "test-data");
                if (File.Exists(Path.Combine(candidate, "manifest.json")))
                {
                    return candidate;
                }

                dir = dir.Parent;
            }

            throw new DirectoryNotFoundException("Could not locate BlastTest/test-data/manifest.json.");
        }
    }
}

#endif
