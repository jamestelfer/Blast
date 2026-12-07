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

            var files = new List<string>(Directory.GetFiles(coreDir, "*.cs", SearchOption.AllDirectories));
            files.ShouldNotBeEmpty("Blast/Core must contain source files");

            // Encoder core and its static tables (net10.0) are likewise exception-free.
            string[] encoderCoreFiles =
            {
                Path.Combine(repoRoot, "Blast", "Modern", "BlastEncoderCore.cs"),
                Path.Combine(repoRoot, "Blast", "Modern", "HuffmanEncodeTables.cs")
            };

            foreach (string encoderFile in encoderCoreFiles)
            {
                File.Exists(encoderFile).ShouldBeTrue($"Encoder core source file '{encoderFile}' must exist");
                files.Add(encoderFile);
            }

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

        public static IEnumerable<object[]> CorpusCasesInBothOutputModes()
        {
            return Manifest.Value.Entries.SelectMany(entry => new[]
            {
                new object[] { entry.Id, false },
                new object[] { entry.Id, true }
            });
        }

        // Output slice sizes either side of the fast-loop entry thresholds: the longest copy (518)
        // in exact mode, and the longest copy plus the 16-byte overshoot (534) in scratch mode.
        public static readonly int[] FastLoopBoundaryOutputSizes = { 517, 518, 527, 528, 533, 534, 535, 600 };

        // Input slice sizes either side of the fast loop's 8-byte refill requirement.
        public static readonly int[] FastLoopBoundaryInputSizes = { 7, 8, 9, 64 };

        [Theory]
        [MemberData(nameof(CorpusCasesInBothOutputModes))]
        public void core_decodes_corpus_with_output_slices_at_fast_loop_boundaries(string caseId, bool outputIsScratch)
        {
            var (compressed, expected, expectedReason) = LoadCase(caseId);
            foreach (int outputSize in FastLoopBoundaryOutputSizes)
            {
                RunResumableAndAssert(
                    $"{caseId}:out-{outputSize}",
                    compressed,
                    expected,
                    expectedReason,
                    nextInputStep: () => compressed.Length,
                    nextOutputSize: () => outputSize,
                    outputIsScratch);
            }
        }

        [Theory]
        [MemberData(nameof(CorpusCasesInBothOutputModes))]
        public void core_decodes_corpus_with_input_slices_at_fast_loop_boundaries(string caseId, bool outputIsScratch)
        {
            var (compressed, expected, expectedReason) = LoadCase(caseId);
            foreach (int inputSize in FastLoopBoundaryInputSizes)
            {
                RunResumableAndAssert(
                    $"{caseId}:in-{inputSize}",
                    compressed,
                    expected,
                    expectedReason,
                    nextInputStep: () => inputSize,
                    nextOutputSize: () => 4096,
                    outputIsScratch);
            }
        }

        [Theory]
        [MemberData(nameof(CorpusCasesInBothOutputModes))]
        public void core_decodes_corpus_with_random_fast_loop_slices(string caseId, bool outputIsScratch)
        {
            var (compressed, expected, expectedReason) = LoadCase(caseId);
            int seed = outputIsScratch ? 0x5C7A7C : 0xE4AC7;
            foreach (char c in caseId)
            {
                seed = unchecked((seed * 31) + c);
            }

            var random = new Random(seed);
            RunResumableAndAssert(
                caseId,
                compressed,
                expected,
                expectedReason,
                nextInputStep: () => random.Next(1, 513),
                nextOutputSize: () => random.Next(512, 4097),
                outputIsScratch);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void core_rejects_second_stream_copy_reaching_before_its_start(bool outputIsScratch)
        {
            // The first stream fills enough output that a stale history would satisfy the copy, and
            // enough input follows the copy for the fast loop to decode it.
            byte[] first = BuildBinaryLiteralStreamWithEos(600, nonZeroPadding: false);
            byte[] firstOutput = Enumerable.Range(0, 600).Select(i => (byte)('A' + (i % 26))).ToArray();

            byte[] secondLiterals = Enumerable.Range(0, 20).Select(i => (byte)(0x30 + i)).ToArray();
            byte[] trailingLiterals = Enumerable.Range(0, 40).Select(i => (byte)(0x60 + i)).ToArray();

            // Distance 20 reaches exactly the first byte of the second stream: valid.
            byte[] valid = first.Concat(BuildBinaryStreamWithShortCopy(secondLiterals, 20, trailingLiterals)).ToArray();
            byte[] validExpected = firstOutput
                .Concat(secondLiterals)
                .Concat(secondLiterals.Take(3))
                .Concat(trailingLiterals)
                .ToArray();

            // Distance 21 reaches one byte before the second stream starts: invalid.
            byte[] invalid = first.Concat(BuildBinaryStreamWithShortCopy(secondLiterals, 21, trailingLiterals)).ToArray();

            RunResumableAndAssert("second-stream-dist-20", valid, validExpected, null, () => valid.Length, () => 8192, outputIsScratch);
            RunResumableAndAssert("second-stream-dist-21", invalid, null, BlastErrorReason.DistanceTooFarBack, () => invalid.Length, () => 8192, outputIsScratch);
            RunResumableAndAssert("second-stream-dist-21:chunked", invalid, null, BlastErrorReason.DistanceTooFarBack, () => 9, () => 600, outputIsScratch);

            // Single call: every byte decoded before the invalid copy must still be reported.
            var core = BlastDecoderCore.Create(outputIsScratch: outputIsScratch);
            try
            {
                byte[] output = new byte[8192];
                DecodeStatus status = core.Decode(invalid, output, out _, out int written, isFinalBlock: true);
                status.ShouldBe(DecodeStatus.InvalidData);
                core.ErrorReason.ShouldBe(BlastErrorReason.DistanceTooFarBack);
                output.AsSpan(0, written).ToArray().ShouldBe(firstOutput.Concat(secondLiterals).ToArray());
            }
            finally
            {
                core.Dispose();
            }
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

        [Fact]
        public void core_rewinds_prefetched_bytes_accurately_across_all_end_marker_bit_offsets()
        {
            // Verify hot-loop and tail-loop end-of-stream rewind when EOS finishes at every bit offset 0..7
            // and is followed immediately by trailing bytes (single-stream) or another stream (multi-stream).
            byte[] trailing = { 0xDE, 0xAD, 0xBE, 0xEF, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66 };

            for (int litCount = 0; litCount < 24; litCount++)
            {
                byte[] stream = BuildBinaryLiteralStreamWithEos(litCount, nonZeroPadding: (litCount & 1) != 0);
                byte[] combined = stream.Concat(trailing).ToArray();

                // Single-stream: must stop at exact stream.Length with zero over-consumption.
                var single = BlastDecoderCore.Create(multiStream: false, allowMissingEndMarker: true);
                try
                {
                    byte[] output = new byte[litCount + 1024];
                    DecodeStatus status = single.Decode(combined, output, out int consumed, out int written, isFinalBlock: true);
                    status.ShouldBe(DecodeStatus.Done);
                    consumed.ShouldBe(stream.Length, $"Single-stream rewind mismatch for litCount={litCount}");
                    written.ShouldBe(litCount);
                    single.ErrorReason.ShouldBe(BlastErrorReason.None);
                }
                finally
                {
                    single.Dispose();
                }

                // Multi-stream: two concatenated streams with non-zero padding must decode cleanly.
                byte[] doubled = stream.Concat(stream).ToArray();
                var multi = BlastDecoderCore.Create(multiStream: true, allowMissingEndMarker: true);
                try
                {
                    byte[] output = new byte[(litCount * 2) + 1024];
                    DecodeStatus status = multi.Decode(doubled, output, out int consumed, out int written, isFinalBlock: true);
                    status.ShouldBe(DecodeStatus.Done);
                    consumed.ShouldBe(doubled.Length, $"Multi-stream rewind mismatch for litCount={litCount}");
                    written.ShouldBe(litCount * 2);
                    multi.ErrorReason.ShouldBe(BlastErrorReason.None);
                }
                finally
                {
                    multi.Dispose();
                }
            }
        }

        [Fact]
        public void core_ignores_undersized_caller_window_and_decodes_safely()
        {
            // Passing a caller window smaller than 4096 must not cause an out-of-range access.
            byte[] stream = BuildBinaryStreamWithMaxDistanceCopy(4096, 4096);
            byte[] tinyWindow = new byte[16];
            var core = BlastDecoderCore.Create(window: tinyWindow);
            try
            {
                var result = new MemoryStream();
                byte[] outChunk = new byte[256];
                int inPos = 0;

                while (true)
                {
                    DecodeStatus status = core.Decode(
                        stream.AsSpan(inPos),
                        outChunk,
                        out int consumed,
                        out int written,
                        isFinalBlock: true);

                    inPos += consumed;
                    if (written > 0)
                    {
                        result.Write(outChunk, 0, written);
                    }

                    if (status == DecodeStatus.Done)
                    {
                        break;
                    }

                    status.ShouldBe(DecodeStatus.OutputFull);
                }

                result.Length.ShouldBe(4096 + 3);
            }
            finally
            {
                core.Dispose();
            }
        }

        [Fact]
        public void core_handles_distance_4096_boundary_and_window_wrap()
        {
            // 4095 bytes emitted -> distance 4096 must fail with DistanceTooFarBack.
            byte[] tooFar = BuildBinaryStreamWithMaxDistanceCopy(4095, 4096);
            RunChunkedAndAssert("dist-4096-at-4095", tooFar, expected: null, BlastErrorReason.DistanceTooFarBack, 64, 64, random: null);

            // 4096 bytes emitted -> distance 4096 must succeed across chunked window wrap.
            byte[] exact = BuildBinaryStreamWithMaxDistanceCopy(4096, 4096);
            byte[] expectedExact = new byte[4099];
            for (int i = 0; i < 4096; i++)
            {
                expectedExact[i] = (byte)(i & 0xFF);
            }

            expectedExact[4096] = expectedExact[0];
            expectedExact[4097] = expectedExact[1];
            expectedExact[4098] = expectedExact[2];
            RunChunkedAndAssert("dist-4096-at-4096", exact, expectedExact, expectedReason: null, 13, 37, random: null);
        }

        [Fact]
        public void decompress_cleans_up_on_output_stream_exception()
        {
            byte[] inputBytes = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };
            using var input = new MemoryStream(inputBytes, writable: false);
            using var failingOutput = new ThrowingWriteStream();

            Should.Throw<IOException>(() => new BlastDecoder(input, failingOutput).Decompress());
        }

        [Fact]
        public void core_and_decompress_never_crash_on_deterministic_fuzzed_inputs()
        {
            // Fixed seed, bounded run time: mutate every corpus stream with bit flips, byte mutations,
            // truncations, and random garbage, exercising full-size and 1-byte chunked buffers.
            var inputs = GenerateDeterministicFuzzInputs();

            byte[] fullScratch = new byte[16384];
            byte[] oneByteScratch = new byte[1];

            for (int i = 0; i < inputs.Count; i++)
            {
                var (label, data) = inputs[i];

                // 1. Direct core with full-size buffers.
                AssertCoreFuzzSafe(label, data, fullScratch, inputChunkSize: Math.Max(data.Length, 1), maxTotalOutput: 262144);

                // 2. Direct core with 1-byte input and 1-byte output chunks (capped to keep run time bounded).
                byte[] smallSlice = data.Length <= 256 ? data : data.AsSpan(0, 256).ToArray();
                AssertCoreFuzzSafe(label + ":1x1", smallSlice, oneByteScratch, inputChunkSize: 1, maxTotalOutput: 8192);

                // 3. BlastDecoder.Decompress(): must either succeed or throw only BlastException.
                using var input = new MemoryStream(data, writable: false);
                using var output = new BoundedNullStream(262144);
                try
                {
                    new BlastDecoder(input, output).Decompress();
                }
                catch (BlastException)
                {
                    // Expected for malformed streams.
                }
                catch (OutputLimitReachedException)
                {
                    // Valid expansion exceeded fuzz output cap; still proves no unexpected core failure.
                }
            }
        }

        internal static List<(string Label, byte[] Data)> GenerateDeterministicFuzzInputs()
        {
            const int seed = 0x25F02219;
            var rng = new Random(seed);
            var inputs = new List<(string Label, byte[] Data)>();

            foreach (var entry in Manifest.Value.Entries)
            {
                var (compressed, _, _) = LoadCase(entry.Id);
                byte[] sample = compressed.Length <= 4096 ? compressed : compressed.AsSpan(0, 4096).ToArray();

                // Truncations
                for (int t = 0; t < 4; t++)
                {
                    int len = sample.Length == 0 ? 0 : rng.Next(0, sample.Length);
                    inputs.Add(($"{entry.Id}:trunc:{t}", sample.AsSpan(0, len).ToArray()));
                }

                // Single-bit flips
                for (int f = 0; f < 4; f++)
                {
                    if (sample.Length == 0)
                    {
                        break;
                    }

                    byte[] mut = (byte[])sample.Clone();
                    int idx = rng.Next(mut.Length);
                    mut[idx] ^= (byte)(1 << rng.Next(8));
                    inputs.Add(($"{entry.Id}:bitflip:{f}", mut));
                }

                // Multi-byte mutations
                for (int m = 0; m < 4; m++)
                {
                    if (sample.Length == 0)
                    {
                        break;
                    }

                    byte[] mut = (byte[])sample.Clone();
                    int edits = rng.Next(1, Math.Min(8, mut.Length + 1));
                    for (int k = 0; k < edits; k++)
                    {
                        mut[rng.Next(mut.Length)] = (byte)rng.Next(256);
                    }

                    inputs.Add(($"{entry.Id}:bytemut:{m}", mut));
                }
            }

            // Random garbage (mix of valid headers + random payloads and completely random bytes).
            for (int g = 0; g < 160; g++)
            {
                int len = rng.Next(0, 256);
                byte[] buf = new byte[len];
                rng.NextBytes(buf);
                if (g < 120 && len >= 2)
                {
                    buf[0] = (byte)rng.Next(2);
                    buf[1] = (byte)rng.Next(4, 7);
                }

                inputs.Add(($"garbage:{g}", buf));
            }

            return inputs;
        }

        private static void AssertCoreFuzzSafe(
            string label,
            byte[] data,
            byte[] outputBuffer,
            int inputChunkSize,
            int maxTotalOutput)
        {
            var core = BlastDecoderCore.Create(multiStream: true, allowMissingEndMarker: true);
            try
            {
                int inPos = 0;
                int inLen = data.Length;
                int inWindowEnd = 0;
                bool inputExhausted = false;
                int totalWritten = 0;
                int stallGuard = 0;

                while (totalWritten < maxTotalOutput)
                {
                    if (inPos == inWindowEnd && !inputExhausted)
                    {
                        if (inWindowEnd >= inLen)
                        {
                            inputExhausted = true;
                        }
                        else
                        {
                            inWindowEnd = Math.Min(inLen, inWindowEnd + inputChunkSize);
                        }
                    }

                    bool isFinal = inputExhausted && inPos == inLen;
                    var inSlice = data.AsSpan(inPos, inWindowEnd - inPos);
                    var outSlice = outputBuffer.AsSpan();

                    DecodeStatus status = core.Decode(inSlice, outSlice, out int consumed, out int written, isFinal);

                    (status is DecodeStatus.Done or DecodeStatus.NeedMoreInput or DecodeStatus.OutputFull or DecodeStatus.InvalidData)
                        .ShouldBeTrue($"Invalid status {status} on '{label}'");
                    consumed.ShouldBeGreaterThanOrEqualTo(0, $"Negative consumed on '{label}'");
                    consumed.ShouldBeLessThanOrEqualTo(inSlice.Length, $"Consumed exceeded input slice on '{label}'");
                    written.ShouldBeGreaterThanOrEqualTo(0, $"Negative written on '{label}'");
                    written.ShouldBeLessThanOrEqualTo(outSlice.Length, $"Written exceeded output slice on '{label}'");

                    inPos += consumed;
                    totalWritten += written;

                    if (status == DecodeStatus.Done)
                    {
                        core.ErrorReason.ShouldBe(BlastErrorReason.None, $"Done with non-None error on '{label}'");
                        return;
                    }

                    if (status == DecodeStatus.InvalidData)
                    {
                        core.ErrorReason.ShouldNotBe(BlastErrorReason.None, $"InvalidData with None error on '{label}'");
                        return;
                    }

                    if (status == DecodeStatus.NeedMoreInput)
                    {
                        if (inWindowEnd < inLen)
                        {
                            inWindowEnd = Math.Min(inLen, inWindowEnd + inputChunkSize);
                        }
                        else if (!inputExhausted)
                        {
                            inputExhausted = true;
                        }
                        else
                        {
                            Assert.Fail($"Fuzz input '{label}' returned NeedMoreInput after isFinalBlock=true");
                        }
                    }

                    if (consumed == 0 && written == 0)
                    {
                        stallGuard++;
                        stallGuard.ShouldBeLessThan(64, $"Decoder stalled on fuzz input '{label}'");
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

        private static byte[] BuildBinaryLiteralStreamWithEos(int literalCount, bool nonZeroPadding)
        {
            using var ms = new MemoryStream();
            ms.WriteByte(0x00); // uncoded literals
            ms.WriteByte(0x04); // k = 4
            ulong buf = 0;
            int count = 0;

            void WriteBits(uint val, int bits)
            {
                buf |= (ulong)val << count;
                count += bits;
                while (count >= 8)
                {
                    ms.WriteByte((byte)buf);
                    buf >>= 8;
                    count -= 8;
                }
            }

            for (int i = 0; i < literalCount; i++)
            {
                WriteBits(0, 1);
                WriteBits((uint)('A' + (i % 26)), 8);
            }

            // End-of-stream marker: flag 1, length sym 15 (7 zero bits), extra 0xFF (8 one bits).
            WriteBits(1, 1);
            WriteBits(0, 7);
            WriteBits(0xFF, 8);

            if (count > 0)
            {
                if (nonZeroPadding)
                {
                    int padBits = 8 - count;
                    buf |= ((1UL << padBits) - 1UL) << count;
                }

                ms.WriteByte((byte)buf);
            }

            return ms.ToArray();
        }

        private static byte[] BuildBinaryStreamWithMaxDistanceCopy(int literalCount, int distance)
        {
            using var ms = new MemoryStream();
            ms.WriteByte(0x00); // uncoded literals
            ms.WriteByte(0x06); // k = 6 -> 4096-byte dictionary
            ulong buf = 0;
            int count = 0;

            void WriteBits(uint val, int bits)
            {
                buf |= (ulong)val << count;
                count += bits;
                while (count >= 8)
                {
                    ms.WriteByte((byte)buf);
                    buf >>= 8;
                    count -= 8;
                }
            }

            for (int i = 0; i < literalCount; i++)
            {
                WriteBits(0, 1);
                WriteBits((uint)(i & 0xFF), 8);
            }

            // Copy of length 3 (length symbol 0: 2 one bits) at distance 4096 (distHigh=63: 8 zero bits, extra=63).
            WriteBits(1, 1);
            WriteBits(0b11, 2);
            int d = distance - 1;
            int distHigh = d >> 6;
            int extra = d & 63;
            distHigh.ShouldBe(63);
            WriteBits(0, 8);
            WriteBits((uint)extra, 6);

            // End-of-stream marker.
            WriteBits(1, 1);
            WriteBits(0, 7);
            WriteBits(0xFF, 8);

            if (count > 0)
            {
                ms.WriteByte((byte)buf);
            }

            return ms.ToArray();
        }

        /// <summary>
        /// Builds a binary-literal stream with a 4096-byte dictionary: <paramref name="before"/> as
        /// literals, a length-3 copy at <paramref name="distance"/> (1..64), <paramref name="after"/>
        /// as literals, then the end-of-stream marker.
        /// </summary>
        private static byte[] BuildBinaryStreamWithShortCopy(byte[] before, int distance, byte[] after)
        {
            distance.ShouldBeInRange(1, 64);
            using var ms = new MemoryStream();
            ms.WriteByte(0x00); // uncoded literals
            ms.WriteByte(0x06); // k = 6 -> 4096-byte dictionary
            ulong buf = 0;
            int count = 0;

            void WriteBits(uint val, int bits)
            {
                buf |= (ulong)val << count;
                count += bits;
                while (count >= 8)
                {
                    ms.WriteByte((byte)buf);
                    buf >>= 8;
                    count -= 8;
                }
            }

            foreach (byte b in before)
            {
                WriteBits(0, 1);
                WriteBits(b, 8);
            }

            // Copy of length 3 (length symbol 0: 2 one bits); distance symbol 0 (2 one bits) and
            // six low bits of distance - 1.
            WriteBits(1, 1);
            WriteBits(0b11, 2);
            WriteBits(0b11, 2);
            WriteBits((uint)(distance - 1), 6);

            foreach (byte b in after)
            {
                WriteBits(0, 1);
                WriteBits(b, 8);
            }

            // End-of-stream marker.
            WriteBits(1, 1);
            WriteBits(0, 7);
            WriteBits(0xFF, 8);

            if (count > 0)
            {
                ms.WriteByte((byte)buf);
            }

            return ms.ToArray();
        }

        private sealed class ThrowingWriteStream : Stream
        {
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => 0;
            public override long Position { get => 0; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new IOException("Simulated output failure.");
        }

        private sealed class OutputLimitReachedException : Exception
        {
        }

        private sealed class BoundedNullStream : Stream
        {
            private readonly int _maxBytes;
            private int _written;

            public BoundedNullStream(int maxBytes) => _maxBytes = maxBytes;
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => _written;
            public override long Position { get => _written; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count)
            {
                _written += count;
                if (_written > _maxBytes)
                {
                    throw new OutputLimitReachedException();
                }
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
            Func<int> nextInputStep = random is not null ? () => random.Next(1, 33) : () => Math.Max(inputChunk, 1);
            Func<int> nextOutputSize = random is not null ? () => random.Next(1, 257) : () => Math.Max(outputChunk, 1);
            RunResumableAndAssert(caseId, compressed, expected, expectedReason, nextInputStep, nextOutputSize, outputIsScratch: false);
        }

        /// <summary>
        /// Decodes <paramref name="compressed"/> through repeated <see cref="BlastDecoderCore.Decode"/>
        /// calls whose input and output slice sizes come from the supplied generators, and checks the
        /// result. Every output slice is followed by guard bytes that must never change; in exact mode
        /// the bytes of the slice beyond <c>bytesWritten</c> must not change either.
        /// </summary>
        private static void RunResumableAndAssert(
            string caseId,
            byte[] compressed,
            byte[] expected,
            BlastErrorReason? expectedReason,
            Func<int> nextInputStep,
            Func<int> nextOutputSize,
            bool outputIsScratch)
        {
            const int GuardBytes = 64;
            var core = BlastDecoderCore.Create(multiStream: true, allowMissingEndMarker: true, outputIsScratch: outputIsScratch);
            try
            {
                var result = new MemoryStream(expected?.Length ?? 0);
                int inPos = 0;
                int inLen = compressed.Length;
                int inWindowEnd = 0;
                bool inputExhausted = false;
                byte[] outScratch = new byte[4096 + GuardBytes];
                int stallGuard = 0;
                int call = 0;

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
                            inWindowEnd = (int)Math.Min(inLen, (long)inWindowEnd + nextInputStep());
                        }
                    }

                    int outSize = nextOutputSize();
                    if (outSize + GuardBytes > outScratch.Length)
                    {
                        outScratch = new byte[outSize + GuardBytes];
                    }

                    // Vary the canary so that a stray write of a matching value is unlikely to hide.
                    byte canary = (byte)(0xA5 ^ call++);
                    int canaryStart = outputIsScratch ? outSize : 0;
                    outScratch.AsSpan(canaryStart, outSize + GuardBytes - canaryStart).Fill(canary);

                    bool isFinal = inputExhausted && inPos == inLen;
                    var inSlice = compressed.AsSpan(inPos, inWindowEnd - inPos);
                    var outSlice = outScratch.AsSpan(0, outSize);

                    DecodeStatus status = core.Decode(inSlice, outSlice, out int consumed, out int written, isFinal);
                    consumed.ShouldBeGreaterThanOrEqualTo(0);
                    consumed.ShouldBeLessThanOrEqualTo(inSlice.Length);
                    written.ShouldBeGreaterThanOrEqualTo(0);
                    written.ShouldBeLessThanOrEqualTo(outSlice.Length);

                    int untouchedFrom = outputIsScratch ? outSize : written;
                    int changed = outScratch.AsSpan(untouchedFrom, outSize + GuardBytes - untouchedFrom).IndexOfAnyExcept(canary);
                    if (changed >= 0)
                    {
                        Assert.Fail(
                            $"Case '{caseId}' wrote output byte {untouchedFrom + changed} beyond the permitted range "
                            + $"(written {written}, slice {outSize}, scratch {outputIsScratch}).");
                    }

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
                            inWindowEnd = (int)Math.Min(inLen, (long)inWindowEnd + nextInputStep());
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

        internal static string StripCommentsAndStrings(string source)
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

        internal static string GetRepositoryRoot()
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
