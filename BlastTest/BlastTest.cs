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
using Blast;
using Shouldly;
using Xunit;

namespace BlastTests
{
    public class BlastTest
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

        private static CorpusManifest LoadManifest()
        {
            var corpusDir = GetCorpusDirectory();
            var manifestPath = Path.Combine(corpusDir, "manifest.json");
            var entries = JsonSerializer.Deserialize<List<CorpusManifestEntry>>(
                File.ReadAllText(manifestPath),
                ManifestJsonOptions);

            entries.ShouldNotBeNull("Corpus manifest must deserialise to a list of entries");
            entries.ShouldNotBeEmpty("Corpus manifest must contain at least one entry");

            var byId = entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
            return new CorpusManifest(corpusDir, entries, byId);
        }

        [Fact]
        public void basic_decompression_from_example()
        {
            // setup
            byte[] compressedInput = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };
            byte[] expectedResult = Encoding.ASCII.GetBytes("AIAIAIAIAIAIA");

            var actualOutput = new MemoryStream();

            // test
            var sut = new BlastDecoder(new MemoryStream(compressedInput, writable: false), actualOutput);
            sut.Decompress();

            byte[] actualResult = actualOutput.ToArray();

            // assert
            actualResult.ShouldBe(expectedResult);
        }

        [Fact]
        public void single_stream_with_nonzero_padding_decompresses()
        {
            byte[] compressedInput = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0xff };

            Decompress(compressedInput).ShouldBe(Encoding.ASCII.GetBytes("AIAIAIAIAIAIA"));
        }

        [Fact]
        public void multiple_streams_with_zero_padding_decompress()
        {
            byte[] a = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };

            Decompress(a.Concat(a).ToArray())
                .ShouldBe(Encoding.ASCII.GetBytes("AIAIAIAIAIAIAAIAIAIAIAIAIA"));
        }

        [Fact]
        public void nonzero_padding_does_not_corrupt_following_stream()
        {
            byte[] a = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };
            byte[] b = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0xff };

            Decompress(b.Concat(a).ToArray())
                .ShouldBe(Encoding.ASCII.GetBytes("AIAIAIAIAIAIAAIAIAIAIAIAIA"));
        }

        [Fact]
        public void stream_without_end_marker_at_byte_boundary_succeeds()
        {
            // Specification vector V5: eight binary literals 'A'..'H' (72 bits), no end marker.
            byte[] input = { 0x00, 0x04, 0x82, 0x08, 0x19, 0x42, 0xa4, 0x88, 0x91, 0x23, 0x48 };

            Decompress(input).ShouldBe(Encoding.ASCII.GetBytes("ABCDEFGH"));
        }

        [Fact]
        public void stream_without_end_marker_and_zero_padding_bits_succeeds()
        {
            // Binary literal 'A' (9 bits) + 7 zero padding bits in the final byte.
            byte[] binarySingle = { 0x00, 0x04, 0x82, 0x00 };
            Decompress(binarySingle).ShouldBe(Encoding.ASCII.GetBytes("A"));

            // Binary literals 'A' and 0x00 (18 bits) + 6 zero padding bits:
            // the all-zero literal spans a byte boundary and must not be dropped.
            byte[] binaryWithZeroLiteral = { 0x00, 0x04, 0x82, 0x00, 0x00 };
            Decompress(binaryWithZeroLiteral).ShouldBe(new byte[] { (byte)'A', 0x00 });

            // Example stream "AIAIAIAIAIAIA" with end marker removed: 1 trailing zero bit.
            byte[] binaryCopy = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x0f };
            Decompress(binaryCopy).ShouldBe(Encoding.ASCII.GetBytes("AIAIAIAIAIAIA"));

            // Specification vector V10 ("hello hello") in ASCII mode with end marker removed: 2 trailing zero bits.
            byte[] asciiStream = { 0x01, 0x04, 0x14, 0xdb, 0x34, 0x75, 0xdf, 0x17 };
            Decompress(asciiStream).ShouldBe(Encoding.ASCII.GetBytes("hello hello"));

            // ASCII literal 0x20 (5 bits) + 0xFF (14 zero bits) + 5 zero padding bits:
            // the all-zero 0xFF literal spans two bytes and must not be dropped.
            byte[] asciiWithAllZeroLiteral = { 0x01, 0x04, 0x1e, 0x00, 0x00 };
            Decompress(asciiWithAllZeroLiteral).ShouldBe(new byte[] { 0x20, 0xff });
        }

        [Fact]
        public void stream_without_end_marker_after_terminated_stream_succeeds()
        {
            byte[] terminated = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };
            byte[] unterminated = { 0x00, 0x04, 0x82, 0x00 };

            Decompress(terminated.Concat(unterminated).ToArray())
                .ShouldBe(Encoding.ASCII.GetBytes("AIAIAIAIAIAIAA"));
        }

        [Fact]
        public void stream_truncated_mid_all_zero_symbol_across_byte_boundary_fails()
        {
            // ASCII literal 0x20 (5 bits) followed by 11 zero bits of a truncated 14-bit 0xFF literal.
            byte[] truncatedAscii = { 0x01, 0x04, 0x1e, 0x00 };
            var ex1 = Should.Throw<BlastException>(() => Decompress(truncatedAscii));
            ex1.Message.ShouldBe(BlastException.OutOfInputMessage);

            // Header + 0x00 byte = 8 zero bits (truncated 9-bit binary literal 0x00 at byte boundary).
            byte[] truncatedBinary = { 0x00, 0x04, 0x00 };
            var ex2 = Should.Throw<BlastException>(() => Decompress(truncatedBinary));
            ex2.Message.ShouldBe(BlastException.OutOfInputMessage);

            // ASCII literal 0xFF (14 zero bits) truncated at 8 zero bits (one all-zero byte after header).
            byte[] truncatedAsciiOneByte = { 0x01, 0x04, 0x00 };
            var ex3 = Should.Throw<BlastException>(() => Decompress(truncatedAsciiOneByte));
            ex3.Message.ShouldBe(BlastException.OutOfInputMessage);

            // Binary literal 'A' (9 bits) + 7 zero bits + 0x00 byte + 0x00 byte = 23 zero bits after 'A':
            // completes two 9-bit 0x00 literals (18 bits), leaving 5 trailing zero padding bits -> succeeds.
            byte[] twoZeroLiterals = { 0x00, 0x04, 0x82, 0x00, 0x00, 0x00 };
            Decompress(twoZeroLiterals).ShouldBe(new byte[] { (byte)'A', 0x00, 0x00 });

            // ASCII literal 0x20 (5 bits) + 0xFF (14 zero bits) + 13 zero bits of a second truncated 0xFF:
            // total 32 bits (4 bytes), so after 0x20 (5) + 0xFF (14) = 19 bits, 13 zero bits remain across
            // two bytes (5 bits in byte 2 + 8 bits in byte 3) -> must fail.
            byte[] truncatedSecondAsciiZero = { 0x01, 0x04, 0x1e, 0x00, 0x00, 0x00 };
            var ex4 = Should.Throw<BlastException>(() => Decompress(truncatedSecondAsciiZero));
            ex4.Message.ShouldBe(BlastException.OutOfInputMessage);
        }

        [Fact]
        public void stream_without_end_marker_with_header_only_produces_empty_output()
        {
            byte[] input = { 0x00, 0x04 };

            Decompress(input).ShouldBeEmpty();
        }

        [Fact]
        public void stream_without_end_marker_and_nonzero_trailing_bits_fails()
        {
            // Binary literal 'A' followed by a non-zero bit in the remaining 7 bits.
            byte[] nonZeroBit = { 0x00, 0x04, 0x82, 0x80 };
            var ex1 = Should.Throw<BlastException>(() => Decompress(nonZeroBit));
            ex1.Message.ShouldBe(BlastException.OutOfInputMessage);

            // Example stream "AIAIAIAIAIAIA" with a trailing '1' bit (start of copy/end token) and no more bytes.
            byte[] copyFlagOnly = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f };
            var ex2 = Should.Throw<BlastException>(() => Decompress(copyFlagOnly));
            ex2.Message.ShouldBe(BlastException.OutOfInputMessage);
        }

        [Fact]
        public void stream_truncated_mid_symbol_fails()
        {
            // Specification vector V7: literals 'A' and 'B', then partial copy token.
            byte[] input = { 0x00, 0x04, 0x82, 0x08, 0x1d };
            var ex = Should.Throw<BlastException>(() => Decompress(input));
            ex.Message.ShouldBe(BlastException.OutOfInputMessage);
        }

        [Fact]
        public void stream_truncated_in_header_fails()
        {
            byte[] oneByte = { 0x00 };
            var ex1 = Should.Throw<BlastException>(() => Decompress(oneByte));
            ex1.Message.ShouldBe(BlastException.OutOfInputMessage);

            byte[] empty = Array.Empty<byte>();
            var ex2 = Should.Throw<BlastException>(() => Decompress(empty));
            ex2.Message.ShouldBe(BlastException.OutOfInputMessage);
        }

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void decompress_corpus_case(string caseId) =>
            AssertCorpusCase(caseId, (compressed, offset) => Decompress(compressed, offset));

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void decompress_corpus_case_from_input_stream_returning_short_reads(string caseId)
        {
            // Each Read returns between 1 and 97 bytes, so the decoder repeatedly resumes with input
            // tails shorter than the fast loop needs.
            int seed = 0x7A11;
            foreach (char c in caseId)
            {
                seed = unchecked((seed * 31) + c);
            }

            AssertCorpusCase(caseId, (compressed, offset) =>
            {
                var output = new MemoryStream();
                var input = new ShortReadStream(compressed, offset, new Random(seed), maxReadSize: 97);
                new BlastDecoder(input, output).Decompress();
                return output.ToArray();
            });
        }

        private static void AssertCorpusCase(string caseId, Func<byte[], int, byte[]> decompress)
        {
            var manifest = Manifest.Value;
            var entry = manifest.ById[caseId];

            var compressedPath = Path.Combine(manifest.Directory, entry.Compressed);
            File.Exists(compressedPath).ShouldBeTrue($"Compressed file '{compressedPath}' must exist");

            byte[] compressed = File.ReadAllBytes(compressedPath);
            int offset = GetStreamOffset(compressed, entry.Container);

            if (entry.ExpectedError is not null)
            {
                entry.Expected.ShouldBeNull($"Error case '{entry.Id}' must not specify an expected output file");
                entry.ExpectedLength.ShouldBeNull($"Error case '{entry.Id}' must not specify expectedLength");

                var ex = Should.Throw<BlastException>(() => decompress(compressed, offset));
                ex.Message.ShouldBe(entry.ExpectedError);
            }
            else
            {
                entry.Expected.ShouldNotBeNull($"Normal case '{entry.Id}' must specify an expected output file");

                var expectedPath = Path.Combine(manifest.Directory, entry.Expected);
                File.Exists(expectedPath).ShouldBeTrue($"Expected output file '{expectedPath}' must exist");

                byte[] expected = File.ReadAllBytes(expectedPath);
                if (entry.ExpectedLength.HasValue)
                {
                    entry.ExpectedLength.Value.ShouldBeGreaterThanOrEqualTo(
                        0,
                        $"expectedLength for '{entry.Id}' must be non-negative");
                    expected.Length.ShouldBeGreaterThanOrEqualTo(
                        entry.ExpectedLength.Value,
                        $"Expected output file '{expectedPath}' is shorter than expectedLength {entry.ExpectedLength.Value}");
                    expected = expected.AsSpan(0, entry.ExpectedLength.Value).ToArray();
                }

                byte[] actual = decompress(compressed, offset);

                actual.Length.ShouldBe(expected.Length, $"Decompressed length mismatch for '{entry.Id}'");
                AssertBytesEqual(expected, actual, entry.Id);
            }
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

        private static int GetStreamOffset(byte[] input, string container)
        {
            return container switch
            {
                null => 0,
                "dbc" => DbcStreamOffset(input),
                _ => throw new InvalidOperationException($"Unsupported container type '{container}'.")
            };
        }

        /// <summary>
        /// Offset of the DCL implode stream in a DATASUS .dbc file. The file is a DBF header,
        /// a 4-byte CRC, then the stream. Bytes 8-9 hold the little-endian DBF header length,
        /// as read by src/dbc2dbf.c in danicat/read.dbc.
        /// </summary>
        private static int DbcStreamOffset(byte[] dbc)
        {
            int headerLength = dbc[8] | (dbc[9] << 8);
            return headerLength + 4;
        }

        private static byte[] Decompress(byte[] compressedInput, int offset = 0)
        {
            var output = new MemoryStream();
            var input = new MemoryStream(compressedInput, offset, compressedInput.Length - offset, writable: false);
            new BlastDecoder(input, output).Decompress();
            return output.ToArray();
        }

        internal static string GetCorpusDirectory()
        {
            var assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)
                ?? throw new InvalidOperationException("Unable to determine test assembly location.");

            var dir = new DirectoryInfo(assemblyDir);
            while (dir is not null)
            {
                var candidate = Path.Combine(dir.FullName, "test-data");
                if (File.Exists(Path.Combine(candidate, "manifest.json")))
                {
                    return candidate;
                }

                var siblingCandidate = Path.Combine(dir.FullName, "BlastTest", "test-data");
                if (File.Exists(Path.Combine(siblingCandidate, "manifest.json")))
                {
                    return siblingCandidate;
                }

                dir = dir.Parent;
            }

            var cwdCandidate = Path.Combine(Environment.CurrentDirectory, "test-data");
            if (File.Exists(Path.Combine(cwdCandidate, "manifest.json")))
            {
                return cwdCandidate;
            }

            var cwdSiblingCandidate = Path.Combine(Environment.CurrentDirectory, "BlastTest", "test-data");
            if (File.Exists(Path.Combine(cwdSiblingCandidate, "manifest.json")))
            {
                return cwdSiblingCandidate;
            }

            throw new DirectoryNotFoundException(
                $"Corpus directory 'test-data' with manifest.json not found relative to '{assemblyDir}' or '{Environment.CurrentDirectory}'.");
        }

        /// <summary>
        /// Read-only stream that returns a random number of bytes (at most
        /// <c>maxReadSize</c>) from each <see cref="Read"/> call.
        /// </summary>
        private sealed class ShortReadStream : Stream
        {
            private readonly byte[] _data;
            private readonly Random _random;
            private readonly int _maxReadSize;
            private int _pos;

            public ShortReadStream(byte[] data, int offset, Random random, int maxReadSize)
            {
                _data = data;
                _pos = offset;
                _random = random;
                _maxReadSize = maxReadSize;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count)
            {
                int toCopy = Math.Min(Math.Min(count, _data.Length - _pos), _random.Next(1, _maxReadSize + 1));
                Buffer.BlockCopy(_data, _pos, buffer, offset, toCopy);
                _pos += toCopy;
                return toCopy;
            }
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
