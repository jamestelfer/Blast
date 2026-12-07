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
        public enum ApiKind
        {
            BlastDecoderSync,
            BlastDecoderAsync,
            DecompressionStreamSync,
            DecompressionStreamAsync,
            CodecDecompress,
            CodecTryDecompress,
            CodecOperationStatus
        }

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

        private static readonly ApiKind[] AllApis = Enum.GetValues<ApiKind>();

        private static readonly string[] DbcCorpusIds =
            LoadManifest().Entries
                .Where(e => string.Equals(e.Container, "dbc", StringComparison.Ordinal))
                .Select(e => e.Id)
                .ToArray();

        public static IEnumerable<object[]> DbcCorpusCases() =>
            DbcCorpusIds.Select(id => new object[] { id });

        public static IEnumerable<object[]> DbcCorpusByApi() =>
            from id in DbcCorpusIds
            from api in AllApis
            select new object[] { id, api };

        public static IEnumerable<object[]> DbcCorpusChunkModes() =>
            from id in DbcCorpusIds
            from mode in new (bool AsyncMode, int SourceChunk, int ReadChunk)[]
            {
                (false, 251, 1),
                (true, 1021, 1),
                (false, 1, 4096)
            }
            select new object[] { id, mode.AsyncMode, mode.SourceChunk, mode.ReadChunk };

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

        [Fact]
        public void manifest_contains_at_least_one_dbc_case()
        {
            DbcCorpusCases().ShouldNotBeEmpty();
        }

        [Fact]
        public void dbc_header_reader_contains_no_exception_keywords()
        {
            string path = Path.Combine(FindAncestorDirectory("Blast.sln"), "Blast", "Modern", "DbcHeaderReader.cs");
            string source = File.ReadAllText(path);
            string stripped = Regex.Replace(source, @"//[^\n]*|/\*[\s\S]*?\*/|""(?:\\.|[^""\\])*""", " ");
            var match = Regex.Match(stripped, @"\b(throw|try|catch|finally)\b");
            match.Success.ShouldBeFalse(
                $"DbcHeaderReader.cs must not contain '{match.Value}' so the framing path stays exception-free");
        }

        [Theory]
        [MemberData(nameof(DbcCorpusByApi))]
        public async Task dbc_corpus_matches_header_plus_body(string caseId, ApiKind api)
        {
            var (dbcBytes, _, expectedDbf) = LoadDbcCase(caseId);
            byte[] actual = await DecodeWithApiAsync(api, dbcBytes, DbcOptions, expectedDbf.Length, expectedConsumed: dbcBytes.Length);
            AssertBytesEqual(expectedDbf, actual, $"{caseId}: {api}");
        }

        [Theory]
        [MemberData(nameof(DbcCorpusCases))]
        public void dbc_corpus_undersized_destination_behaves_consistently(string caseId)
        {
            var (dbcBytes, headerLength, expectedDbf) = LoadDbcCase(caseId);

            // TryDecompress returns false and bytesWritten == 0 when destination is shorter than full output.
            foreach (int length in new[] { expectedDbf.Length - 1, headerLength - 1, 5, 0 })
            {
                BlastCodec.TryDecompress(dbcBytes, new byte[length], out int written, DbcOptions).ShouldBeFalse();
                written.ShouldBe(0);
            }

            // OperationStatus returns DestinationTooSmall and writes header bytes into partial destination.
            byte[] oneShort = new byte[expectedDbf.Length - 1];
            BlastCodec.Decompress(dbcBytes, oneShort, out _, out int partialWritten, DbcOptions)
                .ShouldBe(OperationStatus.DestinationTooSmall);
            partialWritten.ShouldBeInRange(headerLength, oneShort.Length);
            AssertBytesEqual(expectedDbf[..headerLength], oneShort[..headerLength], $"{caseId}: OperationStatus header prefix");

            byte[] headerShort = new byte[headerLength - 1];
            BlastCodec.Decompress(dbcBytes, headerShort, out _, out int partialHeaderWritten, DbcOptions)
                .ShouldBe(OperationStatus.DestinationTooSmall);
            partialHeaderWritten.ShouldBe(headerShort.Length);
            AssertBytesEqual(expectedDbf[..headerShort.Length], headerShort, $"{caseId}: OperationStatus partial header");
        }

        [Theory]
        [MemberData(nameof(DbcCorpusChunkModes))]
        public async Task dbc_corpus_stream_handles_chunked_reads(
            string caseId,
            bool asyncMode,
            int sourceChunk,
            int readChunk)
        {
            var (dbcBytes, _, expectedDbf) = LoadDbcCase(caseId);

            using var source = new ChunkedStream(dbcBytes, maxReadSize: sourceChunk, yieldAsync: asyncMode);
            await using var stream = new BlastDecompressionStream(source, DbcOptions);
            byte[] actual = asyncMode
                ? await ReadAllAsync(stream, readChunk)
                : ReadAllSync(stream, readChunk);

            AssertBytesEqual(expectedDbf, actual, $"{caseId}: async={asyncMode}, src={sourceChunk}, dst={readChunk}");
        }

        [Theory]
        [InlineData(32)]
        [InlineData(64)]
        [InlineData(32768)] // Exercises unsigned 16-bit header length H >= 0x8000 (high bit set in byte 9).
        public async Task dbc_header_length_and_one_byte_boundary_straddling_work(int headerLength)
        {
            byte[] header = CreateHeader(headerLength);
            byte[] crc = { 0x11, 0x22, 0x33, 0x44 };
            byte[] dbc = Combine(header, crc, SamplePayload);
            byte[] expected = Combine(header, SampleDecoded);

            // For smaller headers, drive 1x1 byte slices through DbcHeaderReader and both sync/async streams.
            // For the 32 KB unsigned-H case, drive 1-byte input chunks so every framing boundary is crossed.
            int outSliceSize = headerLength <= 64 ? 1 : 4096;
            byte[] coreActual = DecodeCoreChunked(dbc, inputChunk: 1, outputChunk: outSliceSize, out int totalConsumed);
            totalConsumed.ShouldBe(dbc.Length);
            AssertBytesEqual(expected, coreActual, $"core H={headerLength}");

            using (var source = new ChunkedStream(dbc, maxReadSize: 1, yieldAsync: false))
            using (var stream = new BlastDecompressionStream(source, DbcOptions))
            {
                AssertBytesEqual(expected, ReadAllSync(stream, chunkSize: outSliceSize), $"sync H={headerLength}");
            }

            if (headerLength <= 64)
            {
                using (var source = new ChunkedStream(dbc, maxReadSize: 1, yieldAsync: true))
                await using (var stream = new BlastDecompressionStream(source, DbcOptions))
                {
                    AssertBytesEqual(expected, await ReadAllAsync(stream, chunkSize: 1), $"async H={headerLength}");
                }

                // Also verify ReadByte() directly across prefix, header, CRC and payload.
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
                    AssertBytesEqual(expected, bytes.ToArray(), $"ReadByte H={headerLength}");
                }
            }
            else
            {
                // Confirm in-memory APIs also handle unsigned H >= 32768.
                AssertBytesEqual(expected, BlastCodec.Decompress(dbc, DbcOptions), $"codec H={headerLength}");
            }
        }

        [Fact]
        public void dbc_header_reader_split_at_every_single_offset_across_header_and_crc()
        {
            byte[] header = CreateHeader(headerLength: 48);
            byte[] crc = { 0x11, 0x22, 0x33, 0x44 };
            byte[] dbc = Combine(header, crc, SamplePayload);
            byte[] expected = Combine(header, SampleDecoded);

            // Split the input into two chunks at every possible offset 1..(H + 4 + payload - 1).
            for (int split = 1; split < dbc.Length; split++)
            {
                var core = BlastDecoderCore.Create(multiStream: false, allowMissingEndMarker: true);
                var reader = DbcHeaderReader.Create();
                try
                {
                    byte[] output = new byte[expected.Length];
                    DecodeStatus s1 = reader.Decode(
                        ref core,
                        dbc.AsSpan(0, split),
                        output,
                        out int c1,
                        out int w1,
                        isFinalBlock: false);
                    s1.ShouldBe(DecodeStatus.NeedMoreInput, $"split={split}");
                    c1.ShouldBe(split, $"split={split}");

                    DecodeStatus s2 = reader.Decode(
                        ref core,
                        dbc.AsSpan(split),
                        output.AsSpan(w1),
                        out int c2,
                        out int w2,
                        isFinalBlock: true);
                    s2.ShouldBe(DecodeStatus.Done, $"split={split}");
                    (c1 + c2).ShouldBe(dbc.Length, $"split={split}");
                    (w1 + w2).ShouldBe(expected.Length, $"split={split}");
                    AssertBytesEqual(expected, output, $"split={split}");
                }
                finally
                {
                    core.Dispose();
                }
            }
        }

        [Fact]
        public async Task dbc_ignores_trailing_bytes_after_single_stream_and_ignores_allow_concatenated_streams()
        {
            byte[] header = CreateHeader(headerLength: 32);
            byte[] crc = { 0xAA, 0xBB, 0xCC, 0xDD };
            byte[] trailing = Combine(SamplePayload, new byte[] { 0xDE, 0xAD, 0xBE, 0xEF });
            byte[] dbc = Combine(header, crc, SamplePayload, trailing);
            byte[] expected = Combine(header, SampleDecoded);

            var optionsWithConcat = new BlastDecompressOptions
            {
                InputFormat = BlastInputFormat.DatasusDbc,
                AllowConcatenatedStreams = true
            };

            int expectedConsumed = header.Length + crc.Length + SamplePayload.Length;
            foreach (ApiKind api in AllApis)
            {
                byte[] actual = await DecodeWithApiAsync(api, dbc, optionsWithConcat, expected.Length, expectedConsumed);
                AssertBytesEqual(expected, actual, $"trailing: {api}");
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
        public void malformed_dbc_with_empty_destination_fails_without_throwing_on_non_throwing_apis()
        {
            // Ensure TryDecompress returns false with bytesWritten = 0 and OperationStatus
            // reports InvalidData (not DestinationTooSmall) on truncated headers, truncated CRCs,
            // and empty payloads even when destination is empty.
            byte[][] cases =
            {
                CreateRawPrefix(31, totalLength: 64),
                CreateRawPrefix(64, totalLength: 32),
                Combine(CreateHeader(32), new byte[] { 0x01, 0x02 }),
                Combine(CreateHeader(32), new byte[4])
            };

            foreach (byte[] malformed in cases)
            {
                int tryWritten = -1;
                BlastCodec.TryDecompress(malformed, Span<byte>.Empty, out tryWritten, DbcOptions).ShouldBeFalse();
                tryWritten.ShouldBe(0);

                BlastCodec.Decompress(malformed, Span<byte>.Empty, out int consumed, out int opWritten, DbcOptions)
                    .ShouldBe(OperationStatus.InvalidData);
                consumed.ShouldBeInRange(0, malformed.Length);
                opWritten.ShouldBe(0);
            }
        }

        [Fact]
        public void invalid_input_format_enum_value_fails_according_to_api_contract()
        {
            var badOptions = new BlastDecompressOptions { InputFormat = (BlastInputFormat)99 };
            byte[] dummy = { 0x00, 0x04, 0x01, 0xff };

            // Throwing APIs reject undefined InputFormat values with ArgumentOutOfRangeException.
            Should.Throw<ArgumentOutOfRangeException>(() => new BlastDecoder(Stream.Null, Stream.Null, badOptions));
            Should.Throw<ArgumentOutOfRangeException>(() => new BlastDecompressionStream(new MemoryStream(dummy), badOptions));
            Should.Throw<ArgumentOutOfRangeException>(() => BlastCodec.Decompress(dummy, badOptions));

            // Non-throwing APIs never throw: TryDecompress returns false with bytesWritten = 0,
            // and OperationStatus returns InvalidData with zero counts.
            int tryWritten = -1;
            BlastCodec.TryDecompress(dummy, new byte[16], out tryWritten, badOptions).ShouldBeFalse();
            tryWritten.ShouldBe(0);

            int consumed = -1;
            int opWritten = -1;
            BlastCodec.Decompress(dummy, new byte[16], out consumed, out opWritten, badOptions)
                .ShouldBe(OperationStatus.InvalidData);
            consumed.ShouldBe(0);
            opWritten.ShouldBe(0);

            badOptions.TryValidate().ShouldBeFalse();
            BlastDecompressOptions.TryValidate(badOptions, out _).ShouldBeFalse();
        }

        [Fact]
        public void non_throwing_apis_never_throw_on_fuzzed_dbc_inputs()
        {
            // Mutate in-memory copies of STAC2401.dbc (never modifying the file on disk) across
            // header, length field (bytes 8-9), CRC, payload boundary, and random inputs.
            var (stacDbc, headerLength, _) = LoadDbcCase(DbcCorpusIds[0]);

            var fuzzedInputs = new List<(string Label, byte[] Data)>
            {
                ("empty", Array.Empty<byte>()),
                ("trunc-1", stacDbc[..1]),
                ("trunc-9", stacDbc[..9]),
                ("trunc-10", stacDbc[..10]),
                ("trunc-half-header", stacDbc[..(headerLength / 2)]),
                ("trunc-header-minus-1", stacDbc[..(headerLength - 1)]),
                ("trunc-crc-0", stacDbc[..headerLength]),
                ("trunc-crc-2", stacDbc[..(headerLength + 2)]),
                ("trunc-payload-0", stacDbc[..(headerLength + 4)]),
                ("trunc-payload-1", stacDbc[..(headerLength + 5)]),
                ("trunc-payload-16", stacDbc[..(headerLength + 20)]),
                ("trunc-half-file", stacDbc[..(stacDbc.Length / 2)]),
            };

            // Mutated header length values (bytes 8..9) on an in-memory copy of the first 8 KB.
            byte[] samplePrefix = stacDbc[..Math.Min(stacDbc.Length, headerLength + 512)];
            ushort[] mutatedHeaderLengths = { 0, 1, 9, 10, 31, 32, 33, 64, 512, 4096, 32768, 65535 };
            foreach (ushort h in mutatedHeaderLengths)
            {
                byte[] copy = (byte[])samplePrefix.Clone();
                copy[8] = (byte)(h & 0xFF);
                copy[9] = (byte)((h >> 8) & 0xFF);
                fuzzedInputs.Add(($"mutated-H-{h}", copy));
            }

            // Deterministic random mutations of header, CRC, and payload bytes, plus pure random buffers.
            var rng = new Random(0x27DBC001);
            for (int i = 0; i < 64; i++)
            {
                byte[] copy = (byte[])samplePrefix.Clone();
                int flips = rng.Next(1, 16);
                for (int f = 0; f < flips; f++)
                {
                    int idx = rng.Next(copy.Length);
                    copy[idx] ^= (byte)rng.Next(1, 256);
                }

                // Vary total slice length to hit header, CRC, and payload truncations as well.
                int sliceLen = rng.Next(0, copy.Length + 1);
                fuzzedInputs.Add(($"mutated-stac-{i}", copy[..sliceLen]));
            }

            for (int i = 0; i < 64; i++)
            {
                byte[] randomBuf = new byte[rng.Next(0, 256)];
                rng.NextBytes(randomBuf);
                fuzzedInputs.Add(($"random-{i}", randomBuf));
            }

            byte[][] destinations =
            {
                Array.Empty<byte>(),
                new byte[1],
                new byte[32],
                new byte[16384],
            };

            BlastDecompressOptions[] optionVariants =
            {
                DbcOptions,
                new BlastDecompressOptions { InputFormat = BlastInputFormat.DatasusDbc, AllowMissingEndMarker = false },
                new BlastDecompressOptions { InputFormat = BlastInputFormat.DatasusDbc, AllowConcatenatedStreams = false },
            };

            for (int i = 0; i < fuzzedInputs.Count; i++)
            {
                var (label, data) = fuzzedInputs[i];
                BlastDecompressOptions opts = optionVariants[i % optionVariants.Length];

                foreach (byte[] dest in destinations)
                {
                    int tryWritten = -1;
                    bool ok = BlastCodec.TryDecompress(data, dest, out tryWritten, opts);
                    if (ok)
                    {
                        tryWritten.ShouldBeInRange(0, dest.Length, $"TryDecompress bytesWritten out of range on '{label}'");
                    }
                    else
                    {
                        tryWritten.ShouldBe(0, $"Failed TryDecompress must zero bytesWritten on '{label}'");
                    }

                    OperationStatus status = BlastCodec.Decompress(data, dest, out int consumed, out int opWritten, opts);
                    (status is OperationStatus.Done
                        or OperationStatus.DestinationTooSmall
                        or OperationStatus.InvalidData)
                        .ShouldBeTrue($"Unexpected OperationStatus {status} on '{label}'");
                    consumed.ShouldBeInRange(0, data.Length, $"bytesConsumed out of range on '{label}'");
                    opWritten.ShouldBeInRange(0, dest.Length, $"bytesWritten out of range on '{label}'");

                    if (status == OperationStatus.Done)
                    {
                        ok.ShouldBeTrue($"TryDecompress and OperationStatus disagreed on Done for '{label}'");
                        tryWritten.ShouldBe(opWritten, $"bytesWritten mismatch on '{label}'");
                    }
                    else
                    {
                        ok.ShouldBeFalse($"TryDecompress must return false when OperationStatus is {status} on '{label}'");
                    }
                }
            }
        }

        [Fact]
        public void default_options_input_format_is_raw()
        {
            BlastDecompressOptions.Default.InputFormat.ShouldBe(BlastInputFormat.Raw);
            new BlastDecompressOptions().InputFormat.ShouldBe(BlastInputFormat.Raw);
        }

        private static async Task<byte[]> DecodeWithApiAsync(
            ApiKind api,
            byte[] inputBytes,
            BlastDecompressOptions options,
            int expectedLength,
            int expectedConsumed)
        {
            switch (api)
            {
                case ApiKind.BlastDecoderSync:
                    using (var input = new MemoryStream(inputBytes, writable: false))
                    using (var output = new MemoryStream())
                    {
                        new BlastDecoder(input, output, options).Decompress();
                        return output.ToArray();
                    }

                case ApiKind.BlastDecoderAsync:
                    using (var input = new MemoryStream(inputBytes, writable: false))
                    using (var output = new MemoryStream())
                    {
                        await new BlastDecoder(input, output, options).DecompressAsync();
                        return output.ToArray();
                    }

                case ApiKind.DecompressionStreamSync:
                    using (var source = new MemoryStream(inputBytes, writable: false))
                    using (var stream = new BlastDecompressionStream(source, options))
                    {
                        return ReadAllSync(stream, chunkSize: 4096);
                    }

                case ApiKind.DecompressionStreamAsync:
                    using (var source = new ChunkedStream(inputBytes, maxReadSize: 1024, yieldAsync: true))
                    await using (var stream = new BlastDecompressionStream(source, options))
                    {
                        return await ReadAllAsync(stream, chunkSize: 4096);
                    }

                case ApiKind.CodecDecompress:
                    return BlastCodec.Decompress(inputBytes, options);

                case ApiKind.CodecTryDecompress:
                    {
                        byte[] dest = new byte[expectedLength];
                        BlastCodec.TryDecompress(inputBytes, dest, out int written, options).ShouldBeTrue();
                        written.ShouldBe(expectedLength);
                        return dest;
                    }

                case ApiKind.CodecOperationStatus:
                    {
                        byte[] dest = new byte[expectedLength];
                        BlastCodec.Decompress(inputBytes, dest, out int consumed, out int written, options)
                            .ShouldBe(OperationStatus.Done);
                        consumed.ShouldBe(expectedConsumed);
                        written.ShouldBe(expectedLength);
                        return dest;
                    }

                default:
                    throw new ArgumentOutOfRangeException(nameof(api), api, null);
            }
        }

        private static async Task AssertInvalidAcrossAllApisAsync(
            byte[] inputBytes,
            string expectedMessage,
            BlastDecompressOptions options)
        {
            foreach (ApiKind api in AllApis)
            {
                if (api == ApiKind.CodecTryDecompress)
                {
                    int tryWritten = -1;
                    BlastCodec.TryDecompress(inputBytes, new byte[1024], out tryWritten, options)
                        .ShouldBeFalse();
                    tryWritten.ShouldBe(0);
                    continue;
                }

                if (api == ApiKind.CodecOperationStatus)
                {
                    BlastCodec.Decompress(inputBytes, new byte[1024], out int consumed, out int written, options)
                        .ShouldBe(OperationStatus.InvalidData);
                    consumed.ShouldBeInRange(0, inputBytes.Length);
                    written.ShouldBeInRange(0, 1024);
                    continue;
                }

                BlastException ex = await Should.ThrowAsync<BlastException>(() =>
                    DecodeWithApiAsync(api, inputBytes, options, expectedLength: 1024, expectedConsumed: 0));
                ex.Message.ShouldBe(expectedMessage, $"api={api}");
            }

            // Also verify 1-byte source chunks and 1-byte reads on sync stream.
            using (var source = new ChunkedStream(inputBytes, maxReadSize: 1, yieldAsync: false))
            using (var stream = new BlastDecompressionStream(source, options))
            {
                Should.Throw<BlastException>(() => ReadAllSync(stream, chunkSize: 1))
                    .Message.ShouldBe(expectedMessage);
            }
        }

        private static byte[] DecodeCoreChunked(byte[] dbc, int inputChunk, int outputChunk, out int totalConsumed)
        {
            var core = BlastDecoderCore.Create(multiStream: false, allowMissingEndMarker: true);
            var reader = DbcHeaderReader.Create();
            try
            {
                using var output = new MemoryStream();
                byte[] outSlice = new byte[outputChunk];
                int inPos = 0;

                while (true)
                {
                    int inCount = Math.Min(inputChunk, dbc.Length - inPos);
                    bool isFinal = inPos + inCount >= dbc.Length;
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

                totalConsumed = inPos;
                return output.ToArray();
            }
            finally
            {
                core.Dispose();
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

            byte[] dbcBytes = File.ReadAllBytes(Path.Combine(manifest.Directory, entry.Compressed));
            byte[] bodyBytes = File.ReadAllBytes(Path.Combine(manifest.Directory, entry.Expected!));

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
            if (!expected.AsSpan().SequenceEqual(actual))
            {
                int i = expected.AsSpan().CommonPrefixLength(actual);
                Assert.Fail($"Output mismatch for '{context}' at byte offset {i}: expected 0x{expected[i]:X2}, actual 0x{actual[i]:X2}.");
            }
        }

        private static CorpusManifest LoadManifest()
        {
            string root = FindAncestorDirectory("Blast.sln");
            string corpusDir = Path.Combine(root, "BlastTest", "test-data");
            string manifestPath = Path.Combine(corpusDir, "manifest.json");
            var entries = JsonSerializer.Deserialize<List<CorpusManifestEntry>>(
                File.ReadAllText(manifestPath),
                ManifestJsonOptions);

            if (entries is null || entries.Count == 0)
            {
                throw new InvalidOperationException($"Corpus manifest '{manifestPath}' is empty or invalid.");
            }

            return new CorpusManifest(corpusDir, entries, entries.ToDictionary(e => e.Id, StringComparer.Ordinal));
        }

        private static string FindAncestorDirectory(string markerFile)
        {
            string assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)
                ?? throw new InvalidOperationException("Unable to determine test assembly location.");

            for (var dir = new DirectoryInfo(assemblyDir); dir is not null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, markerFile)))
                {
                    return dir.FullName;
                }
            }

            throw new DirectoryNotFoundException($"Ancestor directory containing '{markerFile}' not found.");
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
                int toCopy = Math.Min(_data.Length - _pos, Math.Min(count, _maxReadSize));
                if (toCopy == 0)
                {
                    return 0;
                }

                Buffer.BlockCopy(_data, _pos, buffer, offset, toCopy);
                _pos += toCopy;
                return toCopy;
            }

            public override ValueTask<int> ReadAsync(
                Memory<byte> buffer,
                System.Threading.CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return _yieldAsync
                    ? ReadYieldAsync(buffer, cancellationToken)
                    : new ValueTask<int>(ReadIntoSpan(buffer.Span));
            }

            private async ValueTask<int> ReadYieldAsync(
                Memory<byte> buffer,
                System.Threading.CancellationToken cancellationToken)
            {
                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
                return ReadIntoSpan(buffer.Span);
            }

            private int ReadIntoSpan(Span<byte> destination)
            {
                int toCopy = Math.Min(_data.Length - _pos, Math.Min(destination.Length, _maxReadSize));
                if (toCopy == 0)
                {
                    return 0;
                }

                _data.AsSpan(_pos, toCopy).CopyTo(destination);
                _pos += toCopy;
                return toCopy;
            }
        }
    }
}
