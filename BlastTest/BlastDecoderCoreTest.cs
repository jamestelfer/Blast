// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Blast;
using Blast.Core;
using Shouldly;
using Xunit;

namespace BlastTests
{
    public class BlastDecoderCoreTest
    {
        private static readonly JsonSerializerOptions ManifestJsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private static readonly Lazy<CorpusManifest> Manifest = new(LoadManifest);

        public static IEnumerable<object[]> CorpusCases()
        {
            return Manifest.Value.Entries.Select(entry => new object[] { entry.Id });
        }

        [Fact]
        public void core_sources_contain_no_exception_keywords()
        {
            string repoRoot = GetRepositoryRoot();
            string coreDir = Path.Combine(repoRoot, "Blast", "Core");
            Directory.Exists(coreDir).ShouldBeTrue($"Core source directory '{coreDir}' must exist");

            string[] files = Directory.GetFiles(coreDir, "*.cs", SearchOption.AllDirectories);
            files.ShouldNotBeEmpty("Blast/Core must contain source files");

            var forbidden = new Regex(@"\b(throw|try|catch|finally)\b", RegexOptions.Compiled);

            foreach (string file in files)
            {
                string source = File.ReadAllText(file);
                string stripped = StripCommentsAndStrings(source);
                var match = forbidden.Match(stripped);
                match.Success.ShouldBeFalse(
                    $"Core source file '{Path.GetRelativePath(repoRoot, file)}' must not contain '{match.Value}'");
            }
        }

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void core_decodes_corpus_single_shot(string caseId)
        {
            var (compressed, expected, expectedReason) = LoadCase(caseId);
            int outputCap = expected is not null ? Math.Max(expected.Length + 16, 16) : 65536;
            RunChunkedAndAssert(caseId, compressed, expected, expectedReason, compressed.Length, outputCap, random: null);
        }

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void core_decodes_corpus_one_byte_input_chunks(string caseId)
        {
            var (compressed, expected, expectedReason) = LoadCase(caseId);
            RunChunkedAndAssert(caseId, compressed, expected, expectedReason, inputChunk: 1, outputChunk: 4096, random: null);
        }

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void core_decodes_corpus_one_byte_output_chunks(string caseId)
        {
            var (compressed, expected, expectedReason) = LoadCase(caseId);
            RunChunkedAndAssert(caseId, compressed, expected, expectedReason, inputChunk: 4096, outputChunk: 1, random: null);
        }

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void core_decodes_corpus_one_byte_input_and_output_chunks(string caseId)
        {
            var (compressed, expected, expectedReason) = LoadCase(caseId);
            // Very large outputs (~1 MB) take many million single-byte calls; cover them with small slices
            // in the random-chunk test while testing every case <= 128 KB with strict 1x1 byte slices.
            int outputChunk = expected is not null && expected.Length > 131072 ? 64 : 1;
            int inputChunk = expected is not null && expected.Length > 131072 ? 3 : 1;
            RunChunkedAndAssert(caseId, compressed, expected, expectedReason, inputChunk, outputChunk, random: null);
        }

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void core_decodes_corpus_random_chunk_sizes(string caseId)
        {
            var (compressed, expected, expectedReason) = LoadCase(caseId);
            // Fixed deterministic seed derived from caseId so failures are reproducible.
            int seed = 0x51A57;
            foreach (char c in caseId)
            {
                seed = unchecked((seed * 31) + c);
            }

            RunChunkedAndAssert(caseId, compressed, expected, expectedReason, inputChunk: 0, outputChunk: 0, new Random(seed));
        }

        [Fact]
        public void core_stops_at_exact_stream_end_when_multi_stream_disabled()
        {
            byte[] streamA = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };
            byte[] trailing = { 0xDE, 0xAD, 0xBE, 0xEF };
            byte[] combined = streamA.Concat(trailing).ToArray();

            var core = BlastDecoderCore.Create(multiStream: false, allowMissingEndMarker: true);
            try
            {
                byte[] output = new byte[64];
                DecodeStatus status = core.Decode(combined, output, out int consumed, out int written, isFinalBlock: true);

                status.ShouldBe(DecodeStatus.Done);
                consumed.ShouldBe(streamA.Length);
                written.ShouldBe(13);
                Encoding.ASCII.GetString(output, 0, written).ShouldBe("AIAIAIAIAIAIA");
                core.ErrorReason.ShouldBe(BlastErrorReason.None);
            }
            finally
            {
                core.Dispose();
            }
        }

        [Fact]
        public void core_rejects_missing_end_marker_when_disabled()
        {
            // Specification vector V5: 8 literals at byte boundary, no end marker.
            byte[] byteAligned = { 0x00, 0x04, 0x82, 0x08, 0x19, 0x42, 0xa4, 0x88, 0x91, 0x23, 0x48 };
            var core1 = BlastDecoderCore.Create(multiStream: true, allowMissingEndMarker: false);
            try
            {
                byte[] output = new byte[32];
                DecodeStatus status = core1.Decode(byteAligned, output, out _, out int written, isFinalBlock: true);
                status.ShouldBe(DecodeStatus.InvalidData);
                core1.ErrorReason.ShouldBe(BlastErrorReason.UnexpectedEndOfInput);
                // All 8 literals decoded before EOF must still have been written.
                Encoding.ASCII.GetString(output, 0, written).ShouldBe("ABCDEFGH");
            }
            finally
            {
                core1.Dispose();
            }

            // Binary literal 'A' with 7 trailing zero padding bits, no end marker.
            byte[] zeroPadded = { 0x00, 0x04, 0x82, 0x00 };
            var core2 = BlastDecoderCore.Create(multiStream: true, allowMissingEndMarker: false);
            try
            {
                byte[] output = new byte[32];
                DecodeStatus status = core2.Decode(zeroPadded, output, out _, out int written, isFinalBlock: true);
                status.ShouldBe(DecodeStatus.InvalidData);
                core2.ErrorReason.ShouldBe(BlastErrorReason.UnexpectedEndOfInput);
                Encoding.ASCII.GetString(output, 0, written).ShouldBe("A");
            }
            finally
            {
                core2.Dispose();
            }
        }

        [Fact]
        public void core_preserves_issue_20_missing_end_marker_rules_across_one_byte_chunks()
        {
            var validCases = new (byte[] Input, byte[] Expected)[]
            {
                (new byte[] { 0x00, 0x04 }, Array.Empty<byte>()),
                (new byte[] { 0x00, 0x04, 0x82, 0x00 }, Encoding.ASCII.GetBytes("A")),
                (new byte[] { 0x00, 0x04, 0x82, 0x00, 0x00 }, new byte[] { (byte)'A', 0x00 }),
                (new byte[] { 0x00, 0x04, 0x82, 0x00, 0x00, 0x00 }, new byte[] { (byte)'A', 0x00, 0x00 }),
                (new byte[] { 0x00, 0x04, 0x82, 0x24, 0x25, 0x0f }, Encoding.ASCII.GetBytes("AIAIAIAIAIAIA")),
                (new byte[] { 0x01, 0x04, 0x14, 0xdb, 0x34, 0x75, 0xdf, 0x17 }, Encoding.ASCII.GetBytes("hello hello")),
                (new byte[] { 0x01, 0x04, 0x1e, 0x00, 0x00 }, new byte[] { 0x20, 0xff }),
                (
                    new byte[] { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f, 0x00, 0x04, 0x82, 0x00 },
                    Encoding.ASCII.GetBytes("AIAIAIAIAIAIAA")
                ),
            };

            foreach (var (input, expected) in validCases)
            {
                RunChunkedAndAssert("issue-20-valid", input, expected, expectedReason: null, inputChunk: 1, outputChunk: 1, random: null);
            }

            var invalidCases = new byte[][]
            {
                Array.Empty<byte>(),
                new byte[] { 0x00 },
                new byte[] { 0x00, 0x04, 0x00 },
                new byte[] { 0x01, 0x04, 0x00 },
                new byte[] { 0x01, 0x04, 0x1e, 0x00 },
                new byte[] { 0x01, 0x04, 0x1e, 0x00, 0x00, 0x00 },
                new byte[] { 0x00, 0x04, 0x82, 0x80 },
                new byte[] { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f },
                new byte[] { 0x00, 0x04, 0x82, 0x08, 0x1d },
            };

            foreach (var input in invalidCases)
            {
                RunChunkedAndAssert("issue-20-invalid", input, expected: null, BlastErrorReason.UnexpectedEndOfInput, inputChunk: 1, outputChunk: 1, random: null);
            }
        }

        [Fact]
        public void decompress_flushes_decoded_bytes_before_error()
        {
            // Specification vector V7: literals 'A' and 'B', then truncated copy token.
            byte[] truncated = { 0x00, 0x04, 0x82, 0x08, 0x1d };
            using (var input = new MemoryStream(truncated, writable: false))
            using (var output = new MemoryStream())
            {
                var ex = Should.Throw<BlastException>(() => new BlastDecoder(input, output).Decompress());
                ex.Message.ShouldBe(BlastException.OutOfInputMessage);
                output.ToArray().ShouldBe(Encoding.ASCII.GetBytes("AB"));
            }

            // Valid stream followed by a single trailing 0x00 (valid literal flag, missing dict byte).
            byte[] validPlusJunk = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f, 0x00 };
            using (var input = new MemoryStream(validPlusJunk, writable: false))
            using (var output = new MemoryStream())
            {
                var ex = Should.Throw<BlastException>(() => new BlastDecoder(input, output).Decompress());
                ex.Message.ShouldBe(BlastException.OutOfInputMessage);
                output.ToArray().ShouldBe(Encoding.ASCII.GetBytes("AIAIAIAIAIAIA"));
            }

            // Valid stream followed by invalid literal flag 0x02.
            byte[] validPlusBadFlag = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f, 0x02, 0x04 };
            using (var input = new MemoryStream(validPlusBadFlag, writable: false))
            using (var output = new MemoryStream())
            {
                var ex = Should.Throw<BlastException>(() => new BlastDecoder(input, output).Decompress());
                ex.Message.ShouldBe(BlastException.LiteralFlagMessage);
                output.ToArray().ShouldBe(Encoding.ASCII.GetBytes("AIAIAIAIAIAIA"));
            }
        }

        [Fact]
        public void core_handles_zero_length_output_and_input_slices_without_looping()
        {
            byte[] input = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };
            var core = BlastDecoderCore.Create();
            try
            {
                // Non-final empty input must ask for more input without faulting.
                DecodeStatus s0 = core.Decode(ReadOnlySpan<byte>.Empty, Span<byte>.Empty, out int c0, out int w0, isFinalBlock: false);
                s0.ShouldBe(DecodeStatus.NeedMoreInput);
                c0.ShouldBe(0);
                w0.ShouldBe(0);

                // Header with zero output space should consume header and report OutputFull on first literal.
                DecodeStatus s1 = core.Decode(input, Span<byte>.Empty, out int c1, out int w1, isFinalBlock: true);
                s1.ShouldBe(DecodeStatus.OutputFull);
                w1.ShouldBe(0);

                // Resume with remaining input and full output buffer.
                byte[] output = new byte[32];
                DecodeStatus s2 = core.Decode(input.AsSpan(c1), output, out int c2, out int w2, isFinalBlock: true);
                s2.ShouldBe(DecodeStatus.Done);
                (c1 + c2).ShouldBe(input.Length);
                Encoding.ASCII.GetString(output, 0, w2).ShouldBe("AIAIAIAIAIAIA");
            }
            finally
            {
                core.Dispose();
            }
        }

        [Fact]
        public void core_handles_stream_boundary_suspension_and_resumption()
        {
            byte[] streamA = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };
            byte[] streamB = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0xff };
            var core = BlastDecoderCore.Create(multiStream: true, allowMissingEndMarker: true);
            try
            {
                byte[] output = new byte[64];
                // Feed stream A as non-final: core must decode stream A and pause in StreamBoundary with NeedMoreInput.
                DecodeStatus s1 = core.Decode(streamA, output, out int c1, out int w1, isFinalBlock: false);
                s1.ShouldBe(DecodeStatus.NeedMoreInput);
                c1.ShouldBe(streamA.Length);
                Encoding.ASCII.GetString(output, 0, w1).ShouldBe("AIAIAIAIAIAIA");

                // Feed stream B as non-final: core decodes stream B and pauses again.
                DecodeStatus s2 = core.Decode(streamB, output.AsSpan(w1), out int c2, out int w2, isFinalBlock: false);
                s2.ShouldBe(DecodeStatus.NeedMoreInput);
                c2.ShouldBe(streamB.Length);
                Encoding.ASCII.GetString(output, w1, w2).ShouldBe("AIAIAIAIAIAIA");

                // Signal final empty block: core transitions cleanly to Done.
                DecodeStatus s3 = core.Decode(ReadOnlySpan<byte>.Empty, output.AsSpan(w1 + w2), out int c3, out int w3, isFinalBlock: true);
                s3.ShouldBe(DecodeStatus.Done);
                c3.ShouldBe(0);
                w3.ShouldBe(0);
                core.ErrorReason.ShouldBe(BlastErrorReason.None);
            }
            finally
            {
                core.Dispose();
            }
        }

        private static void RunChunkedAndAssert(
            string caseId,
            byte[] compressed,
            byte[] expected,
            BlastErrorReason? expectedReason,
            int inputChunk,
            int outputChunk,
            Random random)
        {
            var core = BlastDecoderCore.Create(multiStream: true, allowMissingEndMarker: true);
            try
            {
                var result = new MemoryStream(expected?.Length ?? 0);
                int inPos = 0;
                int inLen = compressed.Length;
                int inWindowEnd = 0;
                bool inputExhausted = false;
                byte[] outScratch = new byte[random is not null ? 4096 : Math.Max(outputChunk, 1)];
                int stallGuard = 0;

                while (true)
                {
                    if (inPos == inWindowEnd && !inputExhausted)
                    {
                        if (inWindowEnd >= inLen)
                        {
                            inputExhausted = true;
                        }
                        else
                        {
                            int step = random is not null ? random.Next(1, 33) : Math.Max(inputChunk, 1);
                            inWindowEnd = Math.Min(inLen, inWindowEnd + step);
                        }
                    }

                    int outSize = random is not null ? random.Next(1, 257) : Math.Max(outputChunk, 1);
                    if (outSize > outScratch.Length)
                    {
                        outScratch = new byte[outSize];
                    }

                    bool isFinal = inputExhausted && inPos == inLen;
                    var inSlice = compressed.AsSpan(inPos, inWindowEnd - inPos);
                    var outSlice = outScratch.AsSpan(0, outSize);

                    DecodeStatus status = core.Decode(inSlice, outSlice, out int consumed, out int written, isFinal);
                    consumed.ShouldBeGreaterThanOrEqualTo(0);
                    consumed.ShouldBeLessThanOrEqualTo(inSlice.Length);
                    written.ShouldBeGreaterThanOrEqualTo(0);
                    written.ShouldBeLessThanOrEqualTo(outSlice.Length);

                    inPos += consumed;
                    if (written > 0)
                    {
                        result.Write(outScratch, 0, written);
                    }

                    if (status == DecodeStatus.Done)
                    {
                        expectedReason.ShouldBeNull($"Case '{caseId}' expected error {expectedReason} but returned Done");
                        core.ErrorReason.ShouldBe(BlastErrorReason.None);
                        inPos.ShouldBe(inLen, $"Case '{caseId}' left unread bytes after Done");

                        byte[] actual = result.ToArray();
                        actual.Length.ShouldBe(expected.Length, $"Length mismatch for '{caseId}'");
                        AssertBytesEqual(expected, actual, caseId);
                        return;
                    }

                    if (status == DecodeStatus.InvalidData)
                    {
                        expectedReason.ShouldNotBeNull($"Case '{caseId}' failed unexpectedly with {core.ErrorReason}");
                        core.ErrorReason.ShouldBe(expectedReason.Value, $"Error reason mismatch for '{caseId}'");
                        return;
                    }

                    if (status == DecodeStatus.NeedMoreInput)
                    {
                        if (inWindowEnd < inLen)
                        {
                            int step = random is not null ? random.Next(1, 33) : Math.Max(inputChunk, 1);
                            inWindowEnd = Math.Min(inLen, inWindowEnd + step);
                        }
                        else if (!inputExhausted)
                        {
                            inputExhausted = true;
                        }
                        else
                        {
                            Assert.Fail($"Case '{caseId}' returned NeedMoreInput after isFinalBlock=true");
                        }
                    }

                    if (consumed == 0 && written == 0)
                    {
                        stallGuard++;
                        stallGuard.ShouldBeLessThan(100, $"Decoder stalled on '{caseId}'");
                    }
                    else
                    {
                        stallGuard = 0;
                    }
                }
            }
            finally
            {
                core.Dispose();
            }
        }

        private static (byte[] Compressed, byte[] Expected, BlastErrorReason? ExpectedReason) LoadCase(string caseId)
        {
            var manifest = Manifest.Value;
            var entry = manifest.ById[caseId];
            byte[] raw = File.ReadAllBytes(Path.Combine(manifest.Directory, entry.Compressed));
            int offset = entry.Container switch
            {
                null => 0,
                "dbc" => (raw[8] | (raw[9] << 8)) + 4,
                _ => throw new InvalidOperationException($"Unsupported container '{entry.Container}'.")
            };

            byte[] compressed = offset == 0 ? raw : raw.AsSpan(offset).ToArray();

            if (entry.ExpectedError is not null)
            {
                BlastErrorReason reason = entry.ExpectedError switch
                {
                    BlastException.LiteralFlagMessage => BlastErrorReason.InvalidLiteralFlag,
                    BlastException.DictionarySizeMessage => BlastErrorReason.InvalidDictionarySize,
                    BlastException.DistanceMessage => BlastErrorReason.DistanceTooFarBack,
                    BlastException.OutOfInputMessage => BlastErrorReason.UnexpectedEndOfInput,
                    _ => throw new InvalidOperationException($"Unknown expectedError '{entry.ExpectedError}'.")
                };

                return (compressed, null, reason);
            }

            byte[] expected = File.ReadAllBytes(Path.Combine(manifest.Directory, entry.Expected));
            if (entry.ExpectedLength.HasValue)
            {
                expected = expected.AsSpan(0, entry.ExpectedLength.Value).ToArray();
            }

            return (compressed, expected, null);
        }

        private static void AssertBytesEqual(byte[] expected, byte[] actual, string caseId)
        {
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] != actual[i])
                {
                    Assert.Fail($"Output mismatch for '{caseId}' at byte offset {i}: expected 0x{expected[i]:X2}, actual 0x{actual[i]:X2}.");
                }
            }
        }

        private static string StripCommentsAndStrings(string source)
        {
            var sb = new StringBuilder(source.Length);
            int i = 0;
            int n = source.Length;
            while (i < n)
            {
                char c = source[i];
                if (c == '/' && i + 1 < n && source[i + 1] == '/')
                {
                    i += 2;
                    while (i < n && source[i] != '\n')
                    {
                        i++;
                    }
                }
                else if (c == '/' && i + 1 < n && source[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < n && !(source[i] == '*' && source[i + 1] == '/'))
                    {
                        i++;
                    }

                    i += 2;
                }
                else if (c == '"')
                {
                    i++;
                    while (i < n && source[i] != '"')
                    {
                        if (source[i] == '\\' && i + 1 < n)
                        {
                            i += 2;
                        }
                        else
                        {
                            i++;
                        }
                    }

                    i++;
                }
                else
                {
                    sb.Append(c);
                    i++;
                }
            }

            return sb.ToString();
        }

        private static CorpusManifest LoadManifest()
        {
            var corpusDir = GetCorpusDirectory();
            var manifestPath = Path.Combine(corpusDir, "manifest.json");
            var entries = JsonSerializer.Deserialize<List<CorpusManifestEntry>>(
                File.ReadAllText(manifestPath),
                ManifestJsonOptions);

            entries.ShouldNotBeNull();
            var byId = entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
            return new CorpusManifest(corpusDir, entries, byId);
        }

        private static string GetCorpusDirectory()
        {
            return Path.Combine(GetRepositoryRoot(), "BlastTest", "test-data");
        }

        private static string GetRepositoryRoot()
        {
            var assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)
                ?? throw new InvalidOperationException("Unable to determine test assembly location.");

            var dir = new DirectoryInfo(assemblyDir);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Blast.sln")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }

            if (File.Exists(Path.Combine(Environment.CurrentDirectory, "Blast.sln")))
            {
                return Environment.CurrentDirectory;
            }

            throw new DirectoryNotFoundException("Repository root containing Blast.sln not found.");
        }

        private sealed record CorpusManifest(
            string Directory,
            List<CorpusManifestEntry> Entries,
            Dictionary<string, CorpusManifestEntry> ById);

        private sealed class CorpusManifestEntry
        {
            [JsonPropertyName("id")]
            public string Id { get; set; } = string.Empty;

            [JsonPropertyName("compressed")]
            public string Compressed { get; set; } = string.Empty;

            [JsonPropertyName("container")]
            public string Container { get; set; }

            [JsonPropertyName("expected")]
            public string Expected { get; set; }

            [JsonPropertyName("expectedLength")]
            public int? ExpectedLength { get; set; }

            [JsonPropertyName("expectedError")]
            public string ExpectedError { get; set; }
        }
    }
}
