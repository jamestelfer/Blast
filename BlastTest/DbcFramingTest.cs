// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Blast;
using Blast.Core;
using Shouldly;
using Xunit;

namespace BlastTests
{
    public class DbcFramingTest
    {
        private static readonly JsonSerializerOptions ManifestJsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private static readonly Lazy<CorpusManifest> Manifest = new(LoadManifest);

        private static readonly BlastDecompressOptions DbcOptions = new()
        {
            InputFormat = BlastInputFormat.DatasusDbc
        };

        // Valid minimal implode stream encoding "AIAIAIAIAIAIA" (13 bytes), with end marker.
        private static readonly byte[] SamplePayload =
            { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };

        private static readonly byte[] SampleDecoded = Encoding.ASCII.GetBytes("AIAIAIAIAIAIA");

        public static IEnumerable<object[]> DbcCorpusCases() =>
            Manifest.Value.Entries
                .Where(e => string.Equals(e.Container, "dbc", StringComparison.Ordinal))
                .Select(e => new object[] { e.Id });

        [Fact]
        public void manifest_contains_at_least_one_dbc_case()
        {
            DbcCorpusCases().ShouldNotBeEmpty();
        }

        [Fact]
        public void dbc_header_reader_contains_no_exception_keywords()
        {
            string repoRoot = GetRepositoryRoot();
            string path = Path.Combine(repoRoot, "Blast", "Modern", "DbcHeaderReader.cs");
            File.Exists(path).ShouldBeTrue();

            string source = File.ReadAllText(path);
            string stripped = StripCommentsAndStrings(source);
            var forbidden = new Regex(@"\b(throw|try|catch|finally)\b", RegexOptions.Compiled);
            var match = forbidden.Match(stripped);

            match.Success.ShouldBeFalse(
                $"DbcHeaderReader.cs must not contain '{match.Value}' so the framing path stays exception-free");
        }

        [Theory]
        [MemberData(nameof(DbcCorpusCases))]
        public async Task dbc_corpus_matches_header_plus_body_across_all_net10_apis(string caseId)
        {
            var (dbcBytes, headerLength, expectedDbf) = LoadDbcCase(caseId);

            // 1. BlastDecoder.Decompress (sync)
            using (var input = new MemoryStream(dbcBytes, writable: false))
            using (var output = new MemoryStream())
            {
                new BlastDecoder(input, output, DbcOptions).Decompress();
                AssertBytesEqual(expectedDbf, output.ToArray(), $"{caseId}: BlastDecoder.Decompress");
            }

            // 2. BlastDecoder.DecompressAsync (async)
            using (var input = new MemoryStream(dbcBytes, writable: false))
            using (var output = new MemoryStream())
            {
                await new BlastDecoder(input, output, DbcOptions).DecompressAsync();
                AssertBytesEqual(expectedDbf, output.ToArray(), $"{caseId}: BlastDecoder.DecompressAsync");
            }

            // 3. BlastDecompressionStream (sync)
            using (var source = new MemoryStream(dbcBytes, writable: false))
            using (var stream = new BlastDecompressionStream(source, DbcOptions))
            {
                byte[] actual = ReadAllSync(stream, chunkSize: 4096);
                AssertBytesEqual(expectedDbf, actual, $"{caseId}: BlastDecompressionStream.Read");
            }

            // 4. BlastDecompressionStream (async)
            using (var source = new ChunkedStream(dbcBytes, maxReadSize: 1024, yieldAsync: true))
            await using (var stream = new BlastDecompressionStream(source, DbcOptions))
            {
                byte[] actual = await ReadAllAsync(stream, chunkSize: 4096);
                AssertBytesEqual(expectedDbf, actual, $"{caseId}: BlastDecompressionStream.ReadAsync");
            }

            // 5. BlastCodec.Decompress (allocating byte[])
            AssertBytesEqual(
                expectedDbf,
                BlastCodec.Decompress(dbcBytes, DbcOptions),
                $"{caseId}: BlastCodec.Decompress(span)");

            // 6. BlastCodec.TryDecompress (exact, 1-byte short, and smaller than header)
            byte[] dest = new byte[expectedDbf.Length];
            BlastCodec.TryDecompress(dbcBytes, dest, out int tryWritten, DbcOptions).ShouldBeTrue();
            tryWritten.ShouldBe(expectedDbf.Length);
            AssertBytesEqual(expectedDbf, dest, $"{caseId}: BlastCodec.TryDecompress");

            byte[] oneShort = new byte[expectedDbf.Length - 1];
            BlastCodec.TryDecompress(dbcBytes, oneShort, out int shortWritten, DbcOptions).ShouldBeFalse();
            shortWritten.ShouldBe(0);

            byte[] headerShort = new byte[headerLength - 1];
            BlastCodec.TryDecompress(dbcBytes, headerShort, out int headerShortWritten, DbcOptions).ShouldBeFalse();
            headerShortWritten.ShouldBe(0);

            byte[] prefixShort = new byte[5];
            BlastCodec.TryDecompress(dbcBytes, prefixShort, out int prefixShortWritten, DbcOptions).ShouldBeFalse();
            prefixShortWritten.ShouldBe(0);

            // 7. BlastCodec.Decompress (OperationStatus)
            byte[] opDest = new byte[expectedDbf.Length];
            BlastCodec.Decompress(dbcBytes, opDest, out int consumed, out int opWritten, DbcOptions)
                .ShouldBe(OperationStatus.Done);
            consumed.ShouldBe(dbcBytes.Length);
            opWritten.ShouldBe(expectedDbf.Length);
            AssertBytesEqual(expectedDbf, opDest, $"{caseId}: BlastCodec.Decompress(OperationStatus)");

            BlastCodec.Decompress(dbcBytes, oneShort, out _, out int partialWritten, DbcOptions)
                .ShouldBe(OperationStatus.DestinationTooSmall);
            partialWritten.ShouldBeGreaterThanOrEqualTo(headerLength);
            partialWritten.ShouldBeLessThanOrEqualTo(oneShort.Length);
            AssertBytesEqual(expectedDbf[..headerLength], oneShort[..headerLength], $"{caseId}: OperationStatus header prefix");

            BlastCodec.Decompress(dbcBytes, headerShort, out _, out int partialHeaderWritten, DbcOptions)
                .ShouldBe(OperationStatus.DestinationTooSmall);
            partialHeaderWritten.ShouldBe(headerShort.Length);
            AssertBytesEqual(expectedDbf[..headerShort.Length], headerShort, $"{caseId}: OperationStatus partial header");
        }

        [Theory]
        [MemberData(nameof(DbcCorpusCases))]
        public async Task dbc_decompression_stream_handles_one_byte_reads_sync_and_async(string caseId)
        {
            var (dbcBytes, _, expectedDbf) = LoadDbcCase(caseId);

            // 1-byte reads on sync stream (including ReadByte across prefix, header, CRC and payload).
            using (var source = new ChunkedStream(dbcBytes, maxReadSize: 251, yieldAsync: false))
            using (var stream = new BlastDecompressionStream(source, DbcOptions))
            {
                byte[] actual = ReadAllSync(stream, chunkSize: 1);
                AssertBytesEqual(expectedDbf, actual, $"{caseId}: sync 1-byte reads");
            }

            // 1-byte reads on async stream with small yielding source chunks crossing header/CRC boundaries.
            using (var source = new ChunkedStream(dbcBytes, maxReadSize: 1021, yieldAsync: true))
            await using (var stream = new BlastDecompressionStream(source, DbcOptions))
            {
                byte[] actual = await ReadAllAsync(stream, chunkSize: 1);
                AssertBytesEqual(expectedDbf, actual, $"{caseId}: async 1-byte reads");
            }
        }

        [Fact]
        public async Task dbc_header_reader_handles_one_byte_input_and_output_slices()
        {
            byte[] header = CreateHeader(headerLength: 64);
            byte[] crc = { 0x11, 0x22, 0x33, 0x44 };
            byte[] dbc = Combine(header, crc, SamplePayload);
            byte[] expected = Combine(header, SampleDecoded);

            // Drive DbcHeaderReader directly with 1-byte input and 1-byte output slices.
            var core = BlastDecoderCore.Create(multiStream: false, allowMissingEndMarker: true);
            var reader = DbcHeaderReader.Create();
            try
            {
                using var output = new MemoryStream();
                byte[] outSlice = new byte[1];
                int inPos = 0;

                while (true)
                {
                    int inCount = inPos < dbc.Length ? 1 : 0;
                    bool isFinal = inPos >= dbc.Length;
                    DecodeStatus status = reader.Decode(
                        ref core,
                        dbc.AsSpan(inPos, inCount),
                        outSlice,
                        out int consumed,
                        out int written,
                        isFinal);

                    inPos += consumed;
                    if (written > 0)
                    {
                        output.Write(outSlice, 0, written);
                    }

                    if (status == DecodeStatus.Done)
                    {
                        break;
                    }

                    status.ShouldNotBe(DecodeStatus.InvalidData);
                }

                inPos.ShouldBe(dbc.Length);
                AssertBytesEqual(expected, output.ToArray(), "DbcHeaderReader 1x1 byte slices");
            }
            finally
            {
                core.Dispose();
            }

            // Also verify 1-byte source chunks and 1-byte reads through BlastDecompressionStream (sync & async).
            using (var source = new ChunkedStream(dbc, maxReadSize: 1, yieldAsync: false))
            using (var stream = new BlastDecompressionStream(source, DbcOptions))
            {
                AssertBytesEqual(expected, ReadAllSync(stream, chunkSize: 1), "sync 1x1");
            }

            using (var source = new ChunkedStream(dbc, maxReadSize: 1, yieldAsync: true))
            await using (var stream = new BlastDecompressionStream(source, DbcOptions))
            {
                AssertBytesEqual(expected, await ReadAllAsync(stream, chunkSize: 1), "async 1x1");
            }

            // And ReadByte() directly.
            using (var source = new ChunkedStream(dbc, maxReadSize: 3, yieldAsync: false))
            using (var stream = new BlastDecompressionStream(source, DbcOptions))
            {
                var bytes = new List<byte>(expected.Length);
                int b;
                while ((b = stream.ReadByte()) != -1)
                {
                    bytes.Add((byte)b);
                }

                stream.ReadByte().ShouldBe(-1);
                AssertBytesEqual(expected, bytes.ToArray(), "ReadByte");
            }
        }

        [Fact]
        public async Task dbc_ignores_trailing_bytes_after_single_stream_and_ignores_allow_concatenated_streams()
        {
            byte[] header = CreateHeader(headerLength: 32);
            byte[] crc = { 0xAA, 0xBB, 0xCC, 0xDD };
            // Append both a second valid implode stream and arbitrary trailing junk.
            byte[] trailing = Combine(SamplePayload, new byte[] { 0xDE, 0xAD, 0xBE, 0xEF });
            byte[] dbc = Combine(header, crc, SamplePayload, trailing);
            byte[] expected = Combine(header, SampleDecoded);

            var optionsWithConcat = new BlastDecompressOptions
            {
                InputFormat = BlastInputFormat.DatasusDbc,
                AllowConcatenatedStreams = true
            };

            // BlastCodec.Decompress(span)
            AssertBytesEqual(expected, BlastCodec.Decompress(dbc, optionsWithConcat), "trailing: Decompress(span)");

            // BlastCodec.TryDecompress
            byte[] dest = new byte[expected.Length];
            BlastCodec.TryDecompress(dbc, dest, out int written, optionsWithConcat).ShouldBeTrue();
            written.ShouldBe(expected.Length);
            AssertBytesEqual(expected, dest, "trailing: TryDecompress");

            // BlastCodec.Decompress(OperationStatus) stops at exact end of single stream
            byte[] opDest = new byte[expected.Length];
            BlastCodec.Decompress(dbc, opDest, out int consumed, out int opWritten, optionsWithConcat)
                .ShouldBe(OperationStatus.Done);
            consumed.ShouldBe(header.Length + crc.Length + SamplePayload.Length);
            opWritten.ShouldBe(expected.Length);
            AssertBytesEqual(expected, opDest, "trailing: OperationStatus");

            // BlastDecoder sync and async
            using (var input = new MemoryStream(dbc, writable: false))
            using (var output = new MemoryStream())
            {
                new BlastDecoder(input, output, optionsWithConcat).Decompress();
                AssertBytesEqual(expected, output.ToArray(), "trailing: BlastDecoder.Decompress");
            }

            using (var input = new MemoryStream(dbc, writable: false))
            using (var output = new MemoryStream())
            {
                await new BlastDecoder(input, output, optionsWithConcat).DecompressAsync();
                AssertBytesEqual(expected, output.ToArray(), "trailing: BlastDecoder.DecompressAsync");
            }

            // BlastDecompressionStream sync and async
            using (var source = new MemoryStream(dbc, writable: false))
            using (var stream = new BlastDecompressionStream(source, optionsWithConcat))
            {
                AssertBytesEqual(expected, ReadAllSync(stream, chunkSize: 16), "trailing: Stream.Read");
            }

            using (var source = new ChunkedStream(dbc, maxReadSize: 7, yieldAsync: true))
            await using (var stream = new BlastDecompressionStream(source, optionsWithConcat))
            {
                AssertBytesEqual(expected, await ReadAllAsync(stream, chunkSize: 16), "trailing: Stream.ReadAsync");
            }
        }

        [Fact]
        public async Task dbc_respects_allow_missing_end_marker_option()
        {
            byte[] header = CreateHeader(headerLength: 32);
            byte[] crc = { 0x01, 0x02, 0x03, 0x04 };
            // Single literal 'A' with zero padding bits and no end-of-stream marker.
            byte[] noEndMarkerPayload = { 0x00, 0x04, 0x82, 0x00 };
            byte[] dbc = Combine(header, crc, noEndMarkerPayload);
            byte[] expected = Combine(header, new byte[] { (byte)'A' });

            // Default AllowMissingEndMarker = true succeeds.
            AssertBytesEqual(expected, BlastCodec.Decompress(dbc, DbcOptions), "missing end marker allowed");

            // AllowMissingEndMarker = false fails across all APIs with OutOfInputMessage.
            var strictDbc = new BlastDecompressOptions
            {
                InputFormat = BlastInputFormat.DatasusDbc,
                AllowMissingEndMarker = false
            };

            await AssertInvalidAcrossAllApisAsync(dbc, BlastException.OutOfInputMessage, strictDbc);
        }

        public static IEnumerable<object[]> MalformedDbcCases()
        {
            // 1. Fewer than 10 bytes (0, 1, 9 bytes)
            yield return new object[] { "empty-input", Array.Empty<byte>(), DbcHeaderReader.TruncatedHeaderMessage };
            yield return new object[] { "single-byte", new byte[] { 0x03 }, DbcHeaderReader.TruncatedHeaderMessage };
            yield return new object[] { "nine-bytes", new byte[9], DbcHeaderReader.TruncatedHeaderMessage };

            // 2. H smaller than 32 (H = 0, H = 10, H = 31)
            yield return new object[] { "header-length-0", CreateRawPrefix(0, totalLength: 40), DbcHeaderReader.InvalidHeaderLengthMessage };
            yield return new object[] { "header-length-10", CreateRawPrefix(10, totalLength: 40), DbcHeaderReader.InvalidHeaderLengthMessage };
            yield return new object[] { "header-length-31", CreateRawPrefix(31, totalLength: 64), DbcHeaderReader.InvalidHeaderLengthMessage };

            // 3. H beyond the end of input (H = 32 with 10 bytes, H = 32 with 31 bytes, H = 500 with 64 bytes)
            yield return new object[] { "header-truncated-at-prefix", CreateRawPrefix(32, totalLength: 10), DbcHeaderReader.TruncatedHeaderMessage };
            yield return new object[] { "header-truncated-by-one", CreateRawPrefix(32, totalLength: 31), DbcHeaderReader.TruncatedHeaderMessage };
            yield return new object[] { "header-far-beyond-eof", CreateRawPrefix(500, totalLength: 64), DbcHeaderReader.TruncatedHeaderMessage };

            // 4. Truncated CRC (0, 1, and 3 bytes of CRC after complete H-byte header)
            yield return new object[] { "crc-missing", CreateHeader(32), DbcHeaderReader.TruncatedCrcMessage };
            yield return new object[] { "crc-1-byte", Combine(CreateHeader(32), new byte[] { 0x01 }), DbcHeaderReader.TruncatedCrcMessage };
            yield return new object[] { "crc-3-bytes", Combine(CreateHeader(32), new byte[] { 0x01, 0x02, 0x03 }), DbcHeaderReader.TruncatedCrcMessage };

            // 5. Empty payload after header + 4-byte CRC (and 1-byte truncated implode header)
            yield return new object[] { "empty-payload", Combine(CreateHeader(32), new byte[4]), BlastException.OutOfInputMessage };
            yield return new object[] { "one-byte-payload", Combine(CreateHeader(32), new byte[4], new byte[] { 0x00 }), BlastException.OutOfInputMessage };

            // 6. Invalid implode header after valid DBC framing
            yield return new object[] { "bad-literal-flag", Combine(CreateHeader(32), new byte[4], new byte[] { 0x02, 0x04 }), BlastException.LiteralFlagMessage };
            yield return new object[] { "bad-dict-size", Combine(CreateHeader(32), new byte[4], new byte[] { 0x00, 0x07 }), BlastException.DictionarySizeMessage };
        }

        [Theory]
        [MemberData(nameof(MalformedDbcCases))]
        public async Task malformed_dbc_inputs_fail_consistently_across_all_apis(
            string caseName,
            byte[] malformedDbc,
            string expectedMessage)
        {
            _ = caseName;
            await AssertInvalidAcrossAllApisAsync(malformedDbc, expectedMessage, DbcOptions);
        }

        [Fact]
        public void malformed_dbc_with_empty_destination_still_throws_from_try_decompress()
        {
            // Ensure TryDecompress never misreports a truncated header/CRC as "destination too small".
            byte[][] cases =
            {
                CreateRawPrefix(31, totalLength: 64),
                CreateRawPrefix(64, totalLength: 32),
                Combine(CreateHeader(32), new byte[] { 0x01, 0x02 }),
                Combine(CreateHeader(32), new byte[4])
            };

            foreach (byte[] malformed in cases)
            {
                Should.Throw<BlastException>(() => BlastCodec.TryDecompress(malformed, Span<byte>.Empty, out _, DbcOptions));
                BlastCodec.Decompress(malformed, Span<byte>.Empty, out _, out _, DbcOptions)
                    .ShouldBe(OperationStatus.InvalidData);
            }
        }

        [Fact]
        public async Task invalid_input_format_enum_value_throws_argument_out_of_range()
        {
            var badOptions = new BlastDecompressOptions { InputFormat = (BlastInputFormat)99 };
            byte[] dummy = { 0x00, 0x04, 0x01, 0xff };

            Should.Throw<ArgumentOutOfRangeException>(() => new BlastDecoder(Stream.Null, Stream.Null, badOptions));
            Should.Throw<ArgumentOutOfRangeException>(() => new BlastDecompressionStream(new MemoryStream(dummy), badOptions));
            Should.Throw<ArgumentOutOfRangeException>(() => BlastCodec.Decompress(dummy, badOptions));
            Should.Throw<ArgumentOutOfRangeException>(() => BlastCodec.TryDecompress(dummy, new byte[16], out _, badOptions));
            Should.Throw<ArgumentOutOfRangeException>(() => BlastCodec.Decompress(dummy, new byte[16], out _, out _, badOptions));
            await Task.CompletedTask;
        }

        [Fact]
        public void default_options_input_format_is_raw()
        {
            BlastDecompressOptions.Default.InputFormat.ShouldBe(BlastInputFormat.Raw);
            new BlastDecompressOptions().InputFormat.ShouldBe(BlastInputFormat.Raw);
        }

        private static async Task AssertInvalidAcrossAllApisAsync(
            byte[] inputBytes,
            string expectedMessage,
            BlastDecompressOptions options)
        {
            // 1. BlastCodec.Decompress (allocating)
            Should.Throw<BlastException>(() => BlastCodec.Decompress(inputBytes, options))
                .Message.ShouldBe(expectedMessage);

            // 2. BlastCodec.TryDecompress
            byte[] dest = new byte[1024];
            Should.Throw<BlastException>(() => BlastCodec.TryDecompress(inputBytes, dest, out _, options))
                .Message.ShouldBe(expectedMessage);

            // 3. BlastCodec.Decompress (OperationStatus)
            BlastCodec.Decompress(inputBytes, dest, out _, out _, options)
                .ShouldBe(OperationStatus.InvalidData);

            // 4. BlastDecoder.Decompress (sync)
            using (var input = new MemoryStream(inputBytes, writable: false))
            using (var output = new MemoryStream())
            {
                Should.Throw<BlastException>(() => new BlastDecoder(input, output, options).Decompress())
                    .Message.ShouldBe(expectedMessage);
            }

            // 5. BlastDecoder.DecompressAsync (async)
            using (var input = new MemoryStream(inputBytes, writable: false))
            using (var output = new MemoryStream())
            {
                (await Should.ThrowAsync<BlastException>(async () =>
                    await new BlastDecoder(input, output, options).DecompressAsync()))
                    .Message.ShouldBe(expectedMessage);
            }

            // 6. BlastDecompressionStream (sync, 1-byte source chunks and 1-byte reads)
            using (var source = new ChunkedStream(inputBytes, maxReadSize: 1, yieldAsync: false))
            using (var stream = new BlastDecompressionStream(source, options))
            {
                Should.Throw<BlastException>(() => ReadAllSync(stream, chunkSize: 1))
                    .Message.ShouldBe(expectedMessage);
            }

            // 7. BlastDecompressionStream (async, small yielding source chunks)
            using (var source = new ChunkedStream(inputBytes, maxReadSize: 3, yieldAsync: true))
            await using (var stream = new BlastDecompressionStream(source, options))
            {
                (await Should.ThrowAsync<BlastException>(async () => _ = await ReadAllAsync(stream, chunkSize: 16)))
                    .Message.ShouldBe(expectedMessage);
            }
        }

        private static byte[] CreateHeader(int headerLength)
        {
            byte[] header = new byte[headerLength];
            header[0] = 0x03; // dBASE III signature
            header[8] = (byte)(headerLength & 0xFF);
            header[9] = (byte)((headerLength >> 8) & 0xFF);
            for (int i = 10; i < headerLength; i++)
            {
                header[i] = (byte)((i * 37) & 0xFF);
            }

            header[headerLength - 1] = 0x0D; // DBF header terminator
            return header;
        }

        private static byte[] CreateRawPrefix(int declaredHeaderLength, int totalLength)
        {
            byte[] data = new byte[totalLength];
            if (totalLength > 0)
            {
                data[0] = 0x03;
            }

            if (totalLength >= 10)
            {
                data[8] = (byte)(declaredHeaderLength & 0xFF);
                data[9] = (byte)((declaredHeaderLength >> 8) & 0xFF);
            }

            return data;
        }

        private static byte[] Combine(params byte[][] parts)
        {
            int total = parts.Sum(p => p.Length);
            byte[] result = new byte[total];
            int offset = 0;
            foreach (byte[] part in parts)
            {
                Buffer.BlockCopy(part, 0, result, offset, part.Length);
                offset += part.Length;
            }

            return result;
        }

        private static (byte[] DbcBytes, int HeaderLength, byte[] ExpectedDbf) LoadDbcCase(string caseId)
        {
            var manifest = Manifest.Value;
            var entry = manifest.ById[caseId];

            string dbcPath = Path.Combine(manifest.Directory, entry.Compressed);
            string bodyPath = Path.Combine(manifest.Directory, entry.Expected!);

            byte[] dbcBytes = File.ReadAllBytes(dbcPath);
            byte[] bodyBytes = File.ReadAllBytes(bodyPath);

            int headerLength = dbcBytes[8] | (dbcBytes[9] << 8);
            byte[] expectedDbf = new byte[headerLength + bodyBytes.Length];
            Buffer.BlockCopy(dbcBytes, 0, expectedDbf, 0, headerLength);
            Buffer.BlockCopy(bodyBytes, 0, expectedDbf, headerLength, bodyBytes.Length);

            return (dbcBytes, headerLength, expectedDbf);
        }

        private static byte[] ReadAllSync(Stream stream, int chunkSize)
        {
            byte[] buffer = new byte[chunkSize];
            using var ms = new MemoryStream();
            int read;
            while ((read = stream.Read(buffer.AsSpan())) > 0)
            {
                ms.Write(buffer, 0, read);
            }

            return ms.ToArray();
        }

        private static async Task<byte[]> ReadAllAsync(Stream stream, int chunkSize)
        {
            byte[] buffer = new byte[chunkSize];
            using var ms = new MemoryStream();
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory())) > 0)
            {
                ms.Write(buffer, 0, read);
            }

            return ms.ToArray();
        }

        private static void AssertBytesEqual(byte[] expected, byte[] actual, string context)
        {
            actual.Length.ShouldBe(expected.Length, $"Output length mismatch for '{context}'");
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] != actual[i])
                {
                    Assert.Fail($"Output mismatch for '{context}' at byte offset {i}: expected 0x{expected[i]:X2}, actual 0x{actual[i]:X2}.");
                }
            }
        }

        private static CorpusManifest LoadManifest()
        {
            string corpusDir = GetCorpusDirectory();
            string manifestPath = Path.Combine(corpusDir, "manifest.json");
            var entries = JsonSerializer.Deserialize<List<CorpusManifestEntry>>(
                File.ReadAllText(manifestPath),
                ManifestJsonOptions);

            if (entries is null || entries.Count == 0)
            {
                throw new InvalidOperationException($"Corpus manifest '{manifestPath}' is empty or invalid.");
            }

            var byId = entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
            return new CorpusManifest(corpusDir, entries, byId);
        }

        private static string GetCorpusDirectory()
        {
            string assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)
                ?? throw new InvalidOperationException("Unable to determine test assembly location.");

            var dir = new DirectoryInfo(assemblyDir);
            while (dir is not null)
            {
                string candidate = Path.Combine(dir.FullName, "test-data");
                if (File.Exists(Path.Combine(candidate, "manifest.json")))
                {
                    return candidate;
                }

                string siblingCandidate = Path.Combine(dir.FullName, "BlastTest", "test-data");
                if (File.Exists(Path.Combine(siblingCandidate, "manifest.json")))
                {
                    return siblingCandidate;
                }

                dir = dir.Parent;
            }

            throw new DirectoryNotFoundException("Corpus directory 'test-data' with manifest.json not found.");
        }

        private static string GetRepositoryRoot()
        {
            string assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)
                ?? throw new InvalidOperationException("Unable to determine test assembly location.");

            var dir = new DirectoryInfo(assemblyDir);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Blast.sln")) &&
                    Directory.Exists(Path.Combine(dir.FullName, "Blast", "Modern")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }

            throw new DirectoryNotFoundException("Repository root containing Blast.sln not found.");
        }

        private static string StripCommentsAndStrings(string source)
        {
            var sb = new StringBuilder(source.Length);
            int i = 0;
            while (i < source.Length)
            {
                if (i + 1 < source.Length && source[i] == '/' && source[i + 1] == '/')
                {
                    while (i < source.Length && source[i] != '\n')
                    {
                        i++;
                    }
                }
                else if (i + 1 < source.Length && source[i] == '/' && source[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                    {
                        i++;
                    }

                    i += 2;
                }
                else if (source[i] == '"')
                {
                    sb.Append(' ');
                    i++;
                    while (i < source.Length && source[i] != '"')
                    {
                        if (source[i] == '\\' && i + 1 < source.Length)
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
                    sb.Append(source[i++]);
                }
            }

            return sb.ToString();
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
            public string? Container { get; set; }

            [JsonPropertyName("expected")]
            public string? Expected { get; set; }
        }

        private sealed class ChunkedStream : Stream
        {
            private readonly byte[] _data;
            private readonly int _maxReadSize;
            private readonly bool _yieldAsync;
            private int _pos;

            public ChunkedStream(byte[] data, int maxReadSize, bool yieldAsync)
            {
                _data = data;
                _maxReadSize = maxReadSize;
                _yieldAsync = yieldAsync;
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
                int remaining = _data.Length - _pos;
                if (remaining == 0)
                {
                    return 0;
                }

                int toCopy = Math.Min(remaining, Math.Min(count, _maxReadSize));
                Buffer.BlockCopy(_data, _pos, buffer, offset, toCopy);
                _pos += toCopy;
                return toCopy;
            }

            public override ValueTask<int> ReadAsync(
                Memory<byte> buffer,
                System.Threading.CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_yieldAsync)
                {
                    return ReadYieldAsync(buffer, cancellationToken);
                }

                int remaining = _data.Length - _pos;
                if (remaining == 0)
                {
                    return new ValueTask<int>(0);
                }

                int toCopy = Math.Min(remaining, Math.Min(buffer.Length, _maxReadSize));
                _data.AsSpan(_pos, toCopy).CopyTo(buffer.Span);
                _pos += toCopy;
                return new ValueTask<int>(toCopy);
            }

            private async ValueTask<int> ReadYieldAsync(
                Memory<byte> buffer,
                System.Threading.CancellationToken cancellationToken)
            {
                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();

                int remaining = _data.Length - _pos;
                if (remaining == 0)
                {
                    return 0;
                }

                int toCopy = Math.Min(remaining, Math.Min(buffer.Length, _maxReadSize));
                _data.AsSpan(_pos, toCopy).CopyTo(buffer.Span);
                _pos += toCopy;
                return toCopy;
            }
        }
    }
}
