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

        public static IEnumerable<object[]> CorpusCases()
        {
            var corpusDir = GetCorpusDirectory();
            var manifestPath = Path.Combine(corpusDir, "manifest.json");
            var entries = JsonSerializer.Deserialize<List<CorpusManifestEntry>>(
                File.ReadAllText(manifestPath),
                ManifestJsonOptions);

            entries.ShouldNotBeNull("Corpus manifest must deserialise to a list of entries");
            entries.ShouldNotBeEmpty("Corpus manifest must contain at least one entry");

            foreach (var entry in entries)
            {
                yield return new object[] { entry.Id };
            }
        }

        private static readonly Lazy<Dictionary<string, CorpusManifestEntry>> ManifestById = new(() =>
        {
            var corpusDir = GetCorpusDirectory();
            var manifestPath = Path.Combine(corpusDir, "manifest.json");
            var entries = JsonSerializer.Deserialize<List<CorpusManifestEntry>>(
                File.ReadAllText(manifestPath),
                ManifestJsonOptions);

            entries.ShouldNotBeNull("Corpus manifest must deserialise to a list of entries");
            return entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        });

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

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void decompress_corpus_case(string caseId)
        {
            var corpusDir = GetCorpusDirectory();
            var entry = ManifestById.Value[caseId];

            var compressedPath = Path.Combine(corpusDir, entry.Compressed);
            File.Exists(compressedPath).ShouldBeTrue($"Compressed file '{compressedPath}' must exist");

            byte[] compressed = File.ReadAllBytes(compressedPath);
            int offset = GetStreamOffset(compressed, entry.Container);

            if (entry.ExpectedError is not null)
            {
                entry.Expected.ShouldBeNull($"Error case '{entry.Id}' must not specify an expected output file");

                var ex = Should.Throw<BlastException>(() => Decompress(compressed, offset));
                ex.Message.ShouldBe(entry.ExpectedError);
            }
            else
            {
                entry.Expected.ShouldNotBeNull($"Normal case '{entry.Id}' must specify an expected output file");

                var expectedPath = Path.Combine(corpusDir, entry.Expected);
                File.Exists(expectedPath).ShouldBeTrue($"Expected output file '{expectedPath}' must exist");

                byte[] expected = File.ReadAllBytes(expectedPath);
                byte[] actual = Decompress(compressed, offset);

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

        private static int GetStreamOffset(byte[] input, string? container)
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

        private static string GetCorpusDirectory()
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

                dir = dir.Parent;
            }

            var cwdCandidate = Path.Combine(Environment.CurrentDirectory, "test-data");
            if (File.Exists(Path.Combine(cwdCandidate, "manifest.json")))
            {
                return cwdCandidate;
            }

            throw new DirectoryNotFoundException(
                $"Corpus directory 'test-data' with manifest.json not found relative to '{assemblyDir}' or '{Environment.CurrentDirectory}'.");
        }

        private sealed class CorpusManifestEntry
        {
            [JsonPropertyName("id")]
            public string Id { get; set; } = string.Empty;

            [JsonPropertyName("compressed")]
            public string Compressed { get; set; } = string.Empty;

            [JsonPropertyName("container")]
            public string? Container { get; set; }

            [JsonPropertyName("expected")]
            public string? Expected { get; set; }

            [JsonPropertyName("expectedError")]
            public string? ExpectedError { get; set; }
        }
    }
}
