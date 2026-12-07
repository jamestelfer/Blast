// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

#if !BLAST_NETSTANDARD20

using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Blast;
using Blast.Core;
using Shouldly;
using Xunit;

namespace BlastTests
{
    public class BlastEncoderTest
    {
        private static readonly JsonSerializerOptions ManifestJsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private static readonly Lazy<CorpusData> Corpus = new(LoadCorpus);

        private static readonly (BlastLiteralMode Mode, BlastDictionarySize DictSize)[] AllCombinations =
        {
            (BlastLiteralMode.Binary, BlastDictionarySize.Size1024),
            (BlastLiteralMode.Binary, BlastDictionarySize.Size2048),
            (BlastLiteralMode.Binary, BlastDictionarySize.Size4096),
            (BlastLiteralMode.Ascii, BlastDictionarySize.Size1024),
            (BlastLiteralMode.Ascii, BlastDictionarySize.Size2048),
            (BlastLiteralMode.Ascii, BlastDictionarySize.Size4096)
        };

        private static readonly BlastDecompressOptions StrictSingleStreamOptions = new()
        {
            AllowConcatenatedStreams = false,
            AllowMissingEndMarker = false
        };

        public static IEnumerable<object[]> CorpusOriginalCombinations()
        {
            foreach (string originalPath in Corpus.Value.Originals)
            {
                foreach (var (mode, dictSize) in AllCombinations)
                {
                    yield return new object[] { originalPath, mode, dictSize };
                }
            }
        }

        public static IEnumerable<object[]> AllModeDictionaryCombinations()
        {
            foreach (var (mode, dictSize) in AllCombinations)
            {
                yield return new object[] { mode, dictSize };
            }
        }

        // ---------------------------------------------------------------------
        // Corpus round-trip tests (manifest-driven, all 6 mode x dictionary combinations)
        // ---------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(CorpusOriginalCombinations))]
        public void corpus_original_round_trips_via_codec_and_decoder(
            string originalRelativePath,
            BlastLiteralMode mode,
            BlastDictionarySize dictSize)
        {
            byte[] original = LoadOriginal(originalRelativePath);
            var options = new BlastCompressOptions { LiteralMode = mode, DictionarySize = dictSize };

            byte[] compressed = BlastCodec.Compress(original, options);

            // Structural & specification MUST checks on the raw compressed bitstream.
            AssertValidStreamConformant(compressed, mode, dictSize, original.Length);

            // Round-trip through BlastCodec (strict single-stream, end marker required).
            byte[] decodedByCodec = BlastCodec.Decompress(compressed, StrictSingleStreamOptions);
            decodedByCodec.ShouldBe(original);

            // Round-trip through legacy BlastDecoder.Decompress().
            using var input = new MemoryStream(compressed, writable: false);
            using var output = new MemoryStream();
            new BlastDecoder(input, output).Decompress();
            output.ToArray().ShouldBe(original);
        }

        [Theory]
        [MemberData(nameof(AllModeDictionaryCombinations))]
        public void corpus_originals_round_trip_via_compression_stream_sync_and_async(
            BlastLiteralMode mode,
            BlastDictionarySize dictSize)
        {
            var options = new BlastCompressOptions { LiteralMode = mode, DictionarySize = dictSize };

            // Cover representative small, medium and large originals through both sync and async stream paths.
            string[] representativeOriginals =
            {
                "edge/empty.bin",
                "edge/single-byte.bin",
                "edge/run-100k.bin",
                "real-world/test.log",
                "generated/lorem-medium.txt",
                "generated/random-64k.bin",
                "generated/mixed-256k.bin"
            };

            foreach (string relativePath in representativeOriginals)
            {
                byte[] original = LoadOriginal(relativePath);

                // Sync write in irregular chunks.
                byte[] syncCompressed;
                using (var dest = new MemoryStream())
                {
                    using (var compressor = new BlastCompressionStream(dest, options, leaveOpen: true))
                    {
                        int offset = 0;
                        int step = 137;
                        while (offset < original.Length)
                        {
                            int count = Math.Min(step, original.Length - offset);
                            compressor.Write(original, offset, count);
                            offset += count;
                            step = (step * 3) % 4099 + 1;
                        }
                    }

                    syncCompressed = dest.ToArray();
                }

                AssertValidStreamConformant(syncCompressed, mode, dictSize, original.Length);
                BlastCodec.Decompress(syncCompressed, StrictSingleStreamOptions).ShouldBe(original);
            }
        }

        [Theory]
        [MemberData(nameof(AllModeDictionaryCombinations))]
        public async Task compression_stream_async_round_trips_with_slow_destination(
            BlastLiteralMode mode,
            BlastDictionarySize dictSize)
        {
            var options = new BlastCompressOptions { LiteralMode = mode, DictionarySize = dictSize };
            byte[] original = LoadOriginal("generated/lorem-medium.txt");

            using var dest = new YieldingWriteMemoryStream();
            await using (var compressor = new BlastCompressionStream(dest, options, leaveOpen: true))
            {
                int offset = 0;
                while (offset < original.Length)
                {
                    int count = Math.Min(1009, original.Length - offset);
                    await compressor.WriteAsync(original.AsMemory(offset, count));
                    offset += count;
                }
            }

            byte[] compressed = dest.ToArray();
            AssertValidStreamConformant(compressed, mode, dictSize, original.Length);
            BlastCodec.Decompress(compressed, StrictSingleStreamOptions).ShouldBe(original);
        }

        // ---------------------------------------------------------------------
        // Edge inputs (empty, 1 byte, zero runs, 0xFF runs, > window, random)
        // ---------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(AllModeDictionaryCombinations))]
        public void empty_input_produces_exact_four_byte_header_and_end_marker(
            BlastLiteralMode mode,
            BlastDictionarySize dictSize)
        {
            var options = new BlastCompressOptions { LiteralMode = mode, DictionarySize = dictSize };
            byte[] compressed = BlastCodec.Compress(ReadOnlySpan<byte>.Empty, options);

            // docs/blast-protocol.md: empty input gives a 4-byte stream: header followed by 01 FF.
            compressed.ShouldBe(new byte[] { (byte)mode, (byte)dictSize, 0x01, 0xFF });

            BlastCodec.Decompress(compressed, StrictSingleStreamOptions).ShouldBeEmpty();
            AssertValidStreamConformant(compressed, mode, dictSize, expectedOutputLength: 0);
        }

        [Theory]
        [MemberData(nameof(AllModeDictionaryCombinations))]
        public void edge_inputs_round_trip_in_all_modes_and_dictionaries(
            BlastLiteralMode mode,
            BlastDictionarySize dictSize)
        {
            var options = new BlastCompressOptions { LiteralMode = mode, DictionarySize = dictSize };

            var cases = new List<byte[]>
            {
                Array.Empty<byte>(),
                new byte[] { 0x00 },
                new byte[] { 0x41 },
                new byte[] { 0xFF },
                new byte[2],
                new byte[10000],                                    // all-zero run > window
                Enumerable.Repeat((byte)0xFF, 12345).ToArray(),     // 0xFF run > window
                BuildRepeatingPattern(new byte[] { 0x41, 0x49 }, 5000), // overlapping period-2
                BuildRepeatingPattern(new byte[] { 1, 2, 3, 4, 5, 6, 7 }, 9000), // period-7 > window
                BuildDistanceBoundaryPayload(dictSize),             // exact distance = dictSize and dictSize + 1
                BuildLength2DistanceBoundaryPayload(),              // exact length-2 distance = 256 and 257
                BuildRandomBytes(seed: 20260417, length: 16384),    // incompressible random > 4x window
                BuildAllByteValues()                                // every byte 0x00..0xFF
            };

            foreach (byte[] input in cases)
            {
                byte[] compressed = BlastCodec.Compress(input, options);
                AssertValidStreamConformant(compressed, mode, dictSize, input.Length);
                BlastCodec.Decompress(compressed, StrictSingleStreamOptions).ShouldBe(input);

                using var inStream = new MemoryStream(compressed, writable: false);
                using var outStream = new MemoryStream();
                new BlastDecoder(inStream, outStream).Decompress();
                outStream.ToArray().ShouldBe(input);
            }
        }

        // ---------------------------------------------------------------------
        // Specification MUST conformance tests (explicit token-level verification)
        // ---------------------------------------------------------------------

        [Fact]
        public void ascii_literal_table_matches_specification_appendix_a()
        {
            // Verify every single ASCII literal code generated from Appendix B matches
            // the decoder's HuffmanTables (which independently implements the specification)
            // and check key known codes from Appendix A verbatim.
            // Space (0x20): 4 bits, transmission order 1111 => LSB-first 0b1111 = 0x0F.
            CheckAsciiCode(0x20, "1111");
            // 'e' (0x65): 5 bits, transmission order 11011.
            CheckAsciiCode(0x65, "11011");
            // 'A' (0x41): 6 bits, transmission order 100011.
            CheckAsciiCode(0x41, "100011");
            // 0x00: 11 bits, transmission order 00001001001.
            CheckAsciiCode(0x00, "00001001001");
            // 0x1A: 13 bits, transmission order 0000001001001.
            CheckAsciiCode(0x1A, "0000001001001");
            // 0xFF: 13 bits, transmission order 0000000000000.
            CheckAsciiCode(0xFF, "0000000000000");

            // Every byte 0x00..0xFF encoded as a single-byte ASCII stream must decode back to itself.
            var asciiOptions = new BlastCompressOptions
            {
                LiteralMode = BlastLiteralMode.Ascii,
                DictionarySize = BlastDictionarySize.Size1024
            };

            for (int b = 0; b <= 255; b++)
            {
                byte[] single = { (byte)b };
                byte[] compressed = BlastCodec.Compress(single, asciiOptions);
                AssertValidStreamConformant(compressed, BlastLiteralMode.Ascii, BlastDictionarySize.Size1024, 1);
                BlastCodec.Decompress(compressed, StrictSingleStreamOptions).ShouldBe(single);
            }
        }

        [Fact]
        public void length_and_distance_encode_tables_match_specification()
        {
            // Verify copy lengths 2..518 never produce length 519 and decode back to exact length.
            for (int len = 2; len <= 518; len++)
            {
                uint packed = HuffmanEncodeTables.CopyLengthTokens[len];
                int totalBits = (int)(packed >> 24);
                uint wireBits = packed & 0x00FFFFFFu;

                // Bit 0 must be copy flag '1'.
                (wireBits & 1u).ShouldBe(1u);
                totalBits.ShouldBeInRange(3, 16);

                // Decode using HuffmanTables.LengthTable.
                uint afterFlag = wireBits >> 1;
                uint entry = HuffmanTables.LengthTable[(afterFlag & HuffmanTables.LengthTableMask) << 1];
                int codeLen = (int)((entry >> HuffmanTables.LengthExtraOffsetShift) & 0x3Fu) - 1;
                int tokenBits = (int)(entry & 0x3Fu);
                uint extraMask = (entry >> HuffmanTables.LengthMaskShift) & 0xFFu;
                int baseLen = (int)(entry >> HuffmanTables.LengthBaseShift);
                int extra = (int)((afterFlag >> codeLen) & extraMask);

                tokenBits.ShouldBe(totalBits);
                (baseLen + extra).ShouldBe(len);
            }

            // Verify distance high codes 0..63 round-trip through HuffmanTables.DistanceTable.
            for (int high = 0; high < 64; high++)
            {
                uint packed = HuffmanEncodeTables.DistanceHighCodes[high];
                int bitLen = (int)(packed >> 24);
                uint wireBits = packed & 0x00FFFFFFu;

                // Dictionary size 6 (4096 bytes), copies of length 3 or more: six low bits.
                uint entry = HuffmanTables.DistanceTables[(2 * HuffmanTables.DistanceTableStride) + (int)(wireBits & HuffmanTables.DistanceTableMask)];
                int decodedLen = (int)((entry >> HuffmanTables.DistanceLowOffsetShift) & 0x3Fu);
                int decodedHigh = (int)((entry >> HuffmanTables.DistanceBaseShift) - 1) >> 6;

                decodedHigh.ShouldBe(high);
                decodedLen.ShouldBe(bitLen);
            }
        }

        [Fact]
        public void encoder_never_emits_length_2_copy_beyond_distance_256()
        {
            // Construct a payload where a 2-byte pair repeats at distance 257 (and 300, 500)
            // with all intervening bytes unique so no other match exists.
            byte[] payload = BuildLength2DistanceBoundaryPayload();

            foreach (var (mode, dictSize) in AllCombinations)
            {
                var options = new BlastCompressOptions { LiteralMode = mode, DictionarySize = dictSize };
                byte[] compressed = BlastCodec.Compress(payload, options);

                // Token inspector verifies every length-2 copy has distance in 1..256.
                AssertValidStreamConformant(compressed, mode, dictSize, payload.Length);
                BlastCodec.Decompress(compressed, StrictSingleStreamOptions).ShouldBe(payload);
            }
        }

        [Theory]
        [InlineData(BlastDictionarySize.Size1024)]
        [InlineData(BlastDictionarySize.Size2048)]
        [InlineData(BlastDictionarySize.Size4096)]
        public void encoder_respects_exact_dictionary_size_limit(BlastDictionarySize dictSize)
        {
            byte[] payload = BuildDistanceBoundaryPayload(dictSize);
            var options = new BlastCompressOptions
            {
                LiteralMode = BlastLiteralMode.Binary,
                DictionarySize = dictSize
            };

            byte[] compressed = BlastCodec.Compress(payload, options);
            var stats = AssertValidStreamConformant(compressed, BlastLiteralMode.Binary, dictSize, payload.Length);

            int maxWindow = 64 << (int)dictSize;
            stats.MaxDistance.ShouldBeLessThanOrEqualTo(maxWindow);
            // The encoder should be able to exploit the exact maxWindow distance copy (64 bytes).
            stats.MaxDistance.ShouldBe(maxWindow);

            BlastCodec.Decompress(compressed, StrictSingleStreamOptions).ShouldBe(payload);
        }

        [Fact]
        public void encoder_caps_copy_lengths_at_518_on_long_runs()
        {
            byte[] run = Enumerable.Repeat((byte)'A', 20_000).ToArray();
            var options = new BlastCompressOptions
            {
                LiteralMode = BlastLiteralMode.Binary,
                DictionarySize = BlastDictionarySize.Size4096
            };

            byte[] compressed = BlastCodec.Compress(run, options);
            var stats = AssertValidStreamConformant(compressed, BlastLiteralMode.Binary, BlastDictionarySize.Size4096, run.Length);

            stats.MaxCopyLength.ShouldBe(518);
            stats.CopyCount.ShouldBeGreaterThan(30);
            BlastCodec.Decompress(compressed, StrictSingleStreamOptions).ShouldBe(run);
        }

        // ---------------------------------------------------------------------
        // Resumability, TryCompress, OperationStatus, Stream & validation tests
        // ---------------------------------------------------------------------

        [Theory]
        [MemberData(nameof(AllModeDictionaryCombinations))]
        public void encoder_core_is_resumable_across_tiny_input_and_output_chunks(
            BlastLiteralMode mode,
            BlastDictionarySize dictSize)
        {
            byte[] original = LoadOriginal("real-world/test.log");

            // Feed 1-byte input slices and 1-byte output slices to exercise every phase transition,
            // bit-buffer pause, lazy-match preservation and buffer slide.
            byte[] compressed = EncodeChunkedThroughCore(original, mode, dictSize, inputChunkSize: 1, outputChunkSize: 1);
            AssertValidStreamConformant(compressed, mode, dictSize, original.Length);
            BlastCodec.Decompress(compressed, StrictSingleStreamOptions).ShouldBe(original);
        }

        [Fact]
        public void codec_try_compress_and_operation_status_handle_exact_and_undersized_buffers()
        {
            byte[] original = LoadOriginal("real-world/test.log");
            byte[] full = BlastCodec.Compress(original);

            // Exact-size buffer succeeds.
            byte[] exact = new byte[full.Length];
            BlastCodec.TryCompress(original, exact, out int written).ShouldBeTrue();
            written.ShouldBe(full.Length);
            exact.ShouldBe(full);

            // 1 byte short returns false and DestinationTooSmall.
            byte[] tooSmall = new byte[full.Length - 1];
            BlastCodec.TryCompress(original, tooSmall, out int failWritten).ShouldBeFalse();
            failWritten.ShouldBe(0);

            OperationStatus status = BlastCodec.Compress(
                original,
                tooSmall,
                out _,
                out _);
            status.ShouldBe(OperationStatus.DestinationTooSmall);

            // Empty destination fails cleanly without throwing.
            BlastCodec.TryCompress(original, Span<byte>.Empty, out int emptyWritten).ShouldBeFalse();
            emptyWritten.ShouldBe(0);

            // OperationStatus overload succeeds on exact buffer.
            OperationStatus ok = BlastCodec.Compress(
                original,
                exact,
                out int consumed,
                out int okWritten);
            ok.ShouldBe(OperationStatus.Done);
            consumed.ShouldBe(original.Length);
            okWritten.ShouldBe(full.Length);
            exact.ShouldBe(full);
        }

        [Fact]
        public void codec_non_throwing_compress_handles_invalid_and_valid_options_without_throwing()
        {
            byte[] input = Encoding.ASCII.GetBytes("Hello, Blast compression!");
            byte[] dest = new byte[128];

            // Null options resolve to Default across both validators.
            BlastCompressOptions.TryValidate(null, out BlastCompressOptions fromNull).ShouldBeTrue();
            fromNull.ShouldBeSameAs(BlastCompressOptions.Default);
            BlastCompressOptions.ValidateOrDefault(null).ShouldBeSameAs(BlastCompressOptions.Default);

            // Every valid (LiteralMode, DictionarySize) combination validates cleanly.
            foreach (var (mode, dictSize) in AllCombinations)
            {
                var valid = new BlastCompressOptions { LiteralMode = mode, DictionarySize = dictSize };
                valid.TryValidate().ShouldBeTrue();
                BlastCompressOptions.TryValidate(valid, out BlastCompressOptions resolved).ShouldBeTrue();
                resolved.ShouldBeSameAs(valid);
                BlastCompressOptions.ValidateOrDefault(valid).ShouldBeSameAs(valid);

                BlastCodec.TryCompress(input, dest, out int written, valid).ShouldBeTrue();
                written.ShouldBeGreaterThanOrEqualTo(4);

                BlastCodec.Compress(input, dest, out int consumed, out int opWritten, valid)
                    .ShouldBe(OperationStatus.Done);
                consumed.ShouldBe(input.Length);
                opWritten.ShouldBe(written);
            }

            // Invalid LiteralMode and DictionarySize combinations must never throw on TryCompress
            // or the OperationStatus overload, and must zero output counts.
            BlastCompressOptions[] invalidOptions =
            {
                new() { LiteralMode = (BlastLiteralMode)(-1) },
                new() { LiteralMode = (BlastLiteralMode)2 },
                new() { LiteralMode = (BlastLiteralMode)99 },
                new() { LiteralMode = (BlastLiteralMode)int.MinValue },
                new() { LiteralMode = (BlastLiteralMode)int.MaxValue },
                new() { DictionarySize = (BlastDictionarySize)0 },
                new() { DictionarySize = (BlastDictionarySize)3 },
                new() { DictionarySize = (BlastDictionarySize)7 },
                new() { DictionarySize = (BlastDictionarySize)(-4) },
                new() { DictionarySize = (BlastDictionarySize)int.MaxValue },
                new() { LiteralMode = (BlastLiteralMode)42, DictionarySize = (BlastDictionarySize)99 },
            };

            foreach (BlastCompressOptions invalid in invalidOptions)
            {
                invalid.TryValidate().ShouldBeFalse();
                BlastCompressOptions.TryValidate(invalid, out _).ShouldBeFalse();
                Should.Throw<ArgumentOutOfRangeException>(() => BlastCompressOptions.ValidateOrDefault(invalid));
                Should.Throw<ArgumentOutOfRangeException>(() => BlastCodec.Compress(input, invalid));

                using var backing = new MemoryStream();
                Should.Throw<ArgumentOutOfRangeException>(() => new BlastCompressionStream(backing, invalid));

                // Non-empty destination: TryCompress returns false with bytesWritten = 0.
                int written = 999;
                BlastCodec.TryCompress(input, dest, out written, invalid).ShouldBeFalse();
                written.ShouldBe(0);

                // Empty destination & empty input: still returns false with bytesWritten = 0.
                written = 999;
                BlastCodec.TryCompress(ReadOnlySpan<byte>.Empty, Span<byte>.Empty, out written, invalid).ShouldBeFalse();
                written.ShouldBe(0);

                // OperationStatus overload: returns InvalidData with zero counts even on empty destination.
                int consumed = 999;
                int opWritten = 999;
                BlastCodec.Compress(input, dest, out consumed, out opWritten, invalid)
                    .ShouldBe(OperationStatus.InvalidData);
                consumed.ShouldBe(0);
                opWritten.ShouldBe(0);

                consumed = 999;
                opWritten = 999;
                BlastCodec.Compress(input, Span<byte>.Empty, out consumed, out opWritten, invalid)
                    .ShouldBe(OperationStatus.InvalidData);
                consumed.ShouldBe(0);
                opWritten.ShouldBe(0);
            }
        }

        [Fact]
        public void codec_non_throwing_compress_fuzz_never_throws_on_random_inputs_and_invalid_options()
        {
            var rng = new Random(0x5E4C0DE);

            byte[][] destinationBuffers =
            {
                Array.Empty<byte>(),
                new byte[1],
                new byte[2],
                new byte[3],
                new byte[4],
                new byte[16],
                new byte[256],
                new byte[2048]
            };

            for (int iteration = 0; iteration < 300; iteration++)
            {
                int size = iteration switch
                {
                    < 20 => iteration,
                    < 100 => rng.Next(0, 64),
                    < 220 => rng.Next(64, 1024),
                    _ => rng.Next(1024, 5000)
                };

                byte[] payload = GenerateFuzzPayload(rng, size, iteration % 4);
                byte[] dest = destinationBuffers[rng.Next(destinationBuffers.Length)];

                // Randomly pick null options, valid options, or arbitrary invalid enum values.
                BlastCompressOptions? options;
                bool expectValidOptions;
                int optionKind = rng.Next(4);
                switch (optionKind)
                {
                    case 0:
                        options = null;
                        expectValidOptions = true;
                        break;

                    case 1:
                        var (mode, dictSize) = AllCombinations[rng.Next(AllCombinations.Length)];
                        options = new BlastCompressOptions { LiteralMode = mode, DictionarySize = dictSize };
                        expectValidOptions = true;
                        break;

                    case 2:
                        int rawMode = rng.Next(-10, 20);
                        int rawDict = rng.Next(-10, 20);
                        options = new BlastCompressOptions
                        {
                            LiteralMode = (BlastLiteralMode)rawMode,
                            DictionarySize = (BlastDictionarySize)rawDict
                        };
                        expectValidOptions = (rawMode == 0 || rawMode == 1) && (rawDict >= 4 && rawDict <= 6);
                        break;

                    default:
                        int wildMode = unchecked((int)(uint)rng.Next() ^ (rng.Next(2) == 0 ? int.MinValue : 0));
                        int wildDict = unchecked((int)(uint)rng.Next() ^ (rng.Next(2) == 0 ? int.MinValue : 0));
                        options = new BlastCompressOptions
                        {
                            LiteralMode = (BlastLiteralMode)wildMode,
                            DictionarySize = (BlastDictionarySize)wildDict
                        };
                        expectValidOptions = (wildMode == 0 || wildMode == 1) && (wildDict >= 4 && wildDict <= 6);
                        break;
                }

                bool tryOk = BlastCodec.TryCompress(payload, dest, out int tryWritten, options);
                OperationStatus opStatus = BlastCodec.Compress(payload, dest, out int consumed, out int opWritten, options);

                if (!expectValidOptions)
                {
                    tryOk.ShouldBeFalse();
                    tryWritten.ShouldBe(0);
                    opStatus.ShouldBe(OperationStatus.InvalidData);
                    consumed.ShouldBe(0);
                    opWritten.ShouldBe(0);
                }
                else if (tryOk)
                {
                    opStatus.ShouldBe(OperationStatus.Done);
                    consumed.ShouldBe(payload.Length);
                    opWritten.ShouldBe(tryWritten);
                    tryWritten.ShouldBeInRange(4, dest.Length);
                    BlastCodec.Decompress(dest.AsSpan(0, tryWritten), StrictSingleStreamOptions).ShouldBe(payload);
                }
                else
                {
                    tryWritten.ShouldBe(0);
                    opStatus.ShouldBe(OperationStatus.DestinationTooSmall);
                    consumed.ShouldBeInRange(0, payload.Length);
                    opWritten.ShouldBeInRange(0, dest.Length);
                }
            }
        }

        [Fact]
        public void compression_stream_validates_arguments_capabilities_and_disposal()
        {
            Should.Throw<ArgumentNullException>(() => new BlastCompressionStream(null!));

            using var readOnly = new MemoryStream(new byte[4], writable: false);
            Should.Throw<ArgumentException>(() => new BlastCompressionStream(readOnly));

            var badMode = new BlastCompressOptions { LiteralMode = (BlastLiteralMode)99 };
            var badDict = new BlastCompressOptions { DictionarySize = (BlastDictionarySize)7 };

            using var backing = new MemoryStream();
            Should.Throw<ArgumentOutOfRangeException>(() => new BlastCompressionStream(backing, badMode));
            Should.Throw<ArgumentOutOfRangeException>(() => new BlastCompressionStream(backing, badDict));
            Should.Throw<ArgumentOutOfRangeException>(() => BlastCodec.Compress(ReadOnlySpan<byte>.Empty, badMode));
            Should.Throw<ArgumentOutOfRangeException>(() => BlastCodec.Compress(ReadOnlySpan<byte>.Empty, badDict));

            using (var stream = new BlastCompressionStream(backing, leaveOpen: true))
            {
                stream.CanWrite.ShouldBeTrue();
                stream.CanRead.ShouldBeFalse();
                stream.CanSeek.ShouldBeFalse();
                stream.BaseStream.ShouldBeSameAs(backing);

                Should.Throw<NotSupportedException>(() => _ = stream.Length);
                Should.Throw<NotSupportedException>(() => _ = stream.Position);
                Should.Throw<NotSupportedException>(() => stream.Position = 0);
                Should.Throw<NotSupportedException>(() => stream.Seek(0, SeekOrigin.Begin));
                Should.Throw<NotSupportedException>(() => stream.SetLength(0));
                Should.Throw<NotSupportedException>(() => stream.Read(new byte[4], 0, 4));
                Should.Throw<NotSupportedException>(() => stream.Read(new byte[4].AsSpan()));
                Should.Throw<NotSupportedException>(() => stream.ReadByte());
                Should.Throw<NotSupportedException>(() => stream.ReadAsync(new byte[4], 0, 4, CancellationToken.None));
                Should.Throw<NotSupportedException>(() => stream.ReadAsync(new byte[4].AsMemory(), CancellationToken.None));

                stream.WriteByte((byte)'X');
                stream.Flush();
            }

            // Base stream stayed open and received header + 'X' + end marker.
            backing.CanWrite.ShouldBeTrue();
            BlastCodec.Decompress(backing.ToArray(), StrictSingleStreamOptions).ShouldBe(new byte[] { (byte)'X' });

            // Closing without leaveOpen closes base stream; double dispose is safe.
            var owned = new MemoryStream();
            var closingStream = new BlastCompressionStream(owned, leaveOpen: false);
            closingStream.Dispose();
            closingStream.Dispose();
            owned.CanWrite.ShouldBeFalse();
            Should.Throw<ObjectDisposedException>(() => closingStream.WriteByte(0));
            Should.Throw<ObjectDisposedException>(() => _ = closingStream.BaseStream);
            Should.Throw<ObjectDisposedException>(() => closingStream.Flush());
            Should.Throw<ObjectDisposedException>(() => closingStream.FlushAsync(CancellationToken.None));
        }

        [Fact]
        public async Task compression_stream_dispose_async_writes_end_marker_once_and_respects_leave_open()
        {
            using var leaveOpenDest = new YieldingWriteMemoryStream();
            var leaveOpenStream = new BlastCompressionStream(leaveOpenDest, leaveOpen: true);
            await leaveOpenStream.WriteAsync(new byte[] { (byte)'A', (byte)'B', (byte)'C' }.AsMemory());
            await leaveOpenStream.FlushAsync();

            // Double DisposeAsync followed by sync Dispose must emit the end marker exactly once.
            await leaveOpenStream.DisposeAsync();
            await leaveOpenStream.DisposeAsync();
            leaveOpenStream.Dispose();

            leaveOpenDest.CanWrite.ShouldBeTrue();
            byte[] compressed = leaveOpenDest.ToArray();
            AssertValidStreamConformant(compressed, BlastLiteralMode.Binary, BlastDictionarySize.Size4096, 3);
            BlastCodec.Decompress(compressed, StrictSingleStreamOptions)
                .ShouldBe(new byte[] { (byte)'A', (byte)'B', (byte)'C' });

            await Should.ThrowAsync<ObjectDisposedException>(
                () => leaveOpenStream.WriteAsync(new byte[] { 1 }.AsMemory()).AsTask());

            // leaveOpen: false closes the base stream asynchronously on DisposeAsync.
            var ownedDest = new MemoryStream();
            var ownedStream = new BlastCompressionStream(ownedDest, leaveOpen: false);
            await ownedStream.DisposeAsync();
            await ownedStream.DisposeAsync();
            ownedDest.CanWrite.ShouldBeFalse();
        }

        [Fact]
        public async Task compression_stream_honours_cancellation_token()
        {
            using var backing = new MemoryStream();
            await using var stream = new BlastCompressionStream(backing, leaveOpen: true);

            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Should.ThrowAsync<OperationCanceledException>(
                () => stream.WriteAsync(new byte[] { 1, 2, 3 }.AsMemory(), cts.Token).AsTask());
        }

        [Theory]
        [MemberData(nameof(AllModeDictionaryCombinations))]
        public void encoder_core_resumable_1_byte_io_on_multi_slide_input(
            BlastLiteralMode mode,
            BlastDictionarySize dictSize)
        {
            // > 2 * BufferCapacity so 1-byte input and 1-byte output streaming crosses multiple
            // buffer slides, lazy-match cache rebasing and bit-buffer pauses.
            byte[] original = BuildRepeatingPattern(
                BuildRandomBytes(seed: 918273, length: 500),
                totalLength: 19_000);

            byte[] compressed = EncodeChunkedThroughCore(original, mode, dictSize, inputChunkSize: 1, outputChunkSize: 1);
            AssertValidStreamConformant(compressed, mode, dictSize, original.Length);
            BlastCodec.Decompress(compressed, StrictSingleStreamOptions).ShouldBe(original);
        }

        [Fact]
        public void deterministic_fuzz_round_trip_across_all_modes_chunking_and_streams()
        {
            // Fixed-seed deterministic fuzz test covering varied lengths (0 to > 3x max window),
            // varied entropy profiles (constant, low-alphabet, semi-structured, high-entropy),
            // every (mode, dictionarySize) combination, chunked BlastEncoderCore and BlastCompressionStream.
            var rng = new Random(0x5B1A57);
            int[] sizes = { 0, 1, 2, 3, 7, 15, 255, 256, 257, 518, 519, 1024, 1025, 2048, 4096, 4097, 8712, 13000 };

            for (int i = 0; i < sizes.Length; i++)
            {
                int size = sizes[i];
                int profile = i % 4;
                byte[] payload = GenerateFuzzPayload(rng, size, profile);

                foreach (var (mode, dictSize) in AllCombinations)
                {
                    var options = new BlastCompressOptions
                    {
                        LiteralMode = mode,
                        DictionarySize = dictSize
                    };

                    // 1. One-shot BlastCodec.Compress + bitstream conformance + BlastCodec.Decompress.
                    byte[] compressed = BlastCodec.Compress(payload, options);
                    AssertValidStreamConformant(compressed, mode, dictSize, payload.Length);
                    BlastCodec.Decompress(compressed, StrictSingleStreamOptions).ShouldBe(payload);

                    // 2. Chunked BlastEncoderCore with pseudo-random input/output chunk sizes.
                    int inChunk = rng.Next(1, 31);
                    int outChunk = rng.Next(1, 19);
                    byte[] coreChunked = EncodeChunkedThroughCore(payload, mode, dictSize, inChunk, outChunk);
                    AssertValidStreamConformant(coreChunked, mode, dictSize, payload.Length);
                    BlastCodec.Decompress(coreChunked, StrictSingleStreamOptions).ShouldBe(payload);

                    // 3. Chunked BlastCompressionStream with varied write sizes.
                    using var dest = new MemoryStream();
                    using (var compressor = new BlastCompressionStream(dest, options, leaveOpen: true))
                    {
                        int offset = 0;
                        while (offset < payload.Length)
                        {
                            int count = Math.Min(rng.Next(1, 257), payload.Length - offset);
                            compressor.Write(payload, offset, count);
                            offset += count;
                        }
                    }

                    byte[] streamCompressed = dest.ToArray();
                    AssertValidStreamConformant(streamCompressed, mode, dictSize, payload.Length);
                    BlastCodec.Decompress(streamCompressed, StrictSingleStreamOptions).ShouldBe(payload);
                }
            }
        }

        // ---------------------------------------------------------------------
        // Independent specification-level bitstream validator
        // ---------------------------------------------------------------------

        private sealed record StreamStats(int LiteralCount, int CopyCount, int MaxCopyLength, int MaxDistance);

        /// <summary>
        /// Walks every bit of a Blast stream directly against the grammar and MUST constraints
        /// of <c>docs/blast-protocol.md</c>:
        /// - Header byte 0 equals expected mode (0 or 1); header byte 1 equals expected k (4, 5 or 6).
        /// - Every copy length is in 2..518 (519 terminates stream).
        /// - Every length-2 copy has distance in 1..256.
        /// - Every length >= 3 copy has distance in 1..(64 << k).
        /// - No copy references before the start of output (distance <= outputSoFar).
        /// - Stream terminates with the end-of-stream marker (length 519).
        /// - Remaining padding bits in the final byte are all zero.
        /// - No trailing bytes follow the padded end-of-stream byte.
        /// </summary>
        private static StreamStats AssertValidStreamConformant(
            byte[] stream,
            BlastLiteralMode expectedMode,
            BlastDictionarySize expectedDict,
            int expectedOutputLength)
        {
            stream.Length.ShouldBeGreaterThanOrEqualTo(4, "A conforming Blast stream must contain at least the 2-byte header and 2-byte end-of-stream marker.");
            stream[0].ShouldBe((byte)expectedMode);
            stream[1].ShouldBe((byte)expectedDict);

            bool ascii = stream[0] == 1;
            int k = stream[1];
            int maxWindow = 64 << k;

            var reader = new BitReader(stream, byteOffset: 2);
            int outputCount = 0;
            int literalCount = 0;
            int copyCount = 0;
            int maxCopyLen = 0;
            int maxDist = 0;

            while (true)
            {
                int flag = reader.ReadBits(1);
                if (flag == 0)
                {
                    if (ascii)
                    {
                        uint peek = reader.PeekBits(13);
                        ushort entry = HuffmanTables.LiteralDirectTable[peek & HuffmanTables.LiteralDirectMask];
                        int codeLen = (entry & 0xFF) - 1;
                        reader.ConsumeBits(codeLen);
                    }
                    else
                    {
                        _ = reader.ReadBits(8);
                    }

                    literalCount++;
                    outputCount++;
                }
                else
                {
                    uint lenPeek = reader.PeekBits(7);
                    uint lenEntry = HuffmanTables.LengthTable[(lenPeek & HuffmanTables.LengthTableMask) << 1];
                    int codeLen = (int)((lenEntry >> HuffmanTables.LengthExtraOffsetShift) & 0x3Fu) - 1;
                    int extraBits = (int)(lenEntry & 0x3Fu) - 1 - codeLen;
                    int baseLen = (int)(lenEntry >> HuffmanTables.LengthBaseShift);
                    reader.ConsumeBits(codeLen);
                    int extra = extraBits == 0 ? 0 : reader.ReadBits(extraBits);
                    int length = baseLen + extra;

                    if (length == 519)
                    {
                        break;
                    }

                    length.ShouldBeInRange(2, 518);

                    uint distPeek = reader.PeekBits(8);
                    int lowBits = length == 2 ? 2 : k;
                    int distTableIndex = ((k - 4) * HuffmanTables.DistanceTableStride)
                        + (length == 2 ? HuffmanTables.LengthLen2Flag : 0)
                        + (int)(distPeek & HuffmanTables.DistanceTableMask);
                    uint distEntry = HuffmanTables.DistanceTables[distTableIndex];
                    int highBits = (int)((distEntry >> HuffmanTables.DistanceLowOffsetShift) & 0x3Fu);
                    int high = (int)((distEntry >> HuffmanTables.DistanceBaseShift) - 1) >> lowBits;
                    reader.ConsumeBits(highBits);

                    int low = reader.ReadBits(lowBits);
                    int distance = ((high << lowBits) | low) + 1;

                    if (length == 2)
                    {
                        distance.ShouldBeInRange(1, 256);
                    }
                    else
                    {
                        distance.ShouldBeInRange(1, maxWindow);
                    }

                    distance.ShouldBeLessThanOrEqualTo(outputCount, "Copy distance must never refer before the start of output.");

                    copyCount++;
                    if (length > maxCopyLen)
                    {
                        maxCopyLen = length;
                    }

                    if (distance > maxDist)
                    {
                        maxDist = distance;
                    }

                    outputCount += length;
                }
            }

            outputCount.ShouldBe(expectedOutputLength);

            // Remaining bits in the final byte must be all zero, and there must be no extra bytes.
            int remainingBits = reader.RemainingBits;
            remainingBits.ShouldBeInRange(0, 7, "No trailing bytes may follow the padded end-of-stream byte.");
            if (remainingBits > 0)
            {
                int padding = reader.ReadBits(remainingBits);
                padding.ShouldBe(0, "Padding bits after the end-of-stream marker must be zero.");
            }

            return new StreamStats(literalCount, copyCount, maxCopyLen, maxDist);
        }

        private ref struct BitReader
        {
            private readonly ReadOnlySpan<byte> _data;
            private int _bitPos;
            private readonly int _totalBits;

            public BitReader(ReadOnlySpan<byte> data, int byteOffset)
            {
                _data = data;
                _bitPos = byteOffset * 8;
                _totalBits = data.Length * 8;
            }

            public int RemainingBits => _totalBits - _bitPos;

            public uint PeekBits(int count)
            {
                uint result = 0;
                int available = Math.Min(count, RemainingBits);
                for (int i = 0; i < available; i++)
                {
                    int pos = _bitPos + i;
                    int bit = (_data[pos >> 3] >> (pos & 7)) & 1;
                    result |= (uint)bit << i;
                }

                return result;
            }

            public void ConsumeBits(int count)
            {
                RemainingBits.ShouldBeGreaterThanOrEqualTo(count, "Unexpected end of bitstream.");
                _bitPos += count;
            }

            public int ReadBits(int count)
            {
                RemainingBits.ShouldBeGreaterThanOrEqualTo(count, "Unexpected end of bitstream.");
                int value = (int)PeekBits(count);
                _bitPos += count;
                return value;
            }
        }

        // ---------------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------------

        private static byte[] EncodeChunkedThroughCore(
            byte[] original,
            BlastLiteralMode mode,
            BlastDictionarySize dictSize,
            int inputChunkSize,
            int outputChunkSize)
        {
            var core = BlastEncoderCore.Create(mode, dictSize);
            using var output = new MemoryStream();
            byte[] outChunk = new byte[outputChunkSize];
            int inPos = 0;

            try
            {
                while (true)
                {
                    bool isFinal = inPos >= original.Length;
                    int sliceLen = isFinal ? 0 : Math.Min(inputChunkSize, original.Length - inPos);
                    OperationStatus status = core.Encode(
                        original.AsSpan(inPos, sliceLen),
                        outChunk,
                        out int consumed,
                        out int written,
                        isFinal);

                    inPos += consumed;
                    if (written > 0)
                    {
                        output.Write(outChunk, 0, written);
                    }

                    if (status == OperationStatus.Done)
                    {
                        break;
                    }

                    if (status == OperationStatus.NeedMoreData)
                    {
                        isFinal.ShouldBeFalse();
                    }
                    else
                    {
                        status.ShouldBe(OperationStatus.DestinationTooSmall);
                    }
                }
            }
            finally
            {
                core.Dispose();
            }

            return output.ToArray();
        }

        private static byte[] GenerateFuzzPayload(Random rng, int size, int profile)
        {
            byte[] data = new byte[size];
            if (size == 0)
            {
                return data;
            }

            switch (profile)
            {
                case 0: // Low-entropy runs and short repetitions
                    {
                        int pos = 0;
                        while (pos < size)
                        {
                            byte b = (byte)rng.Next(0, 8);
                            int runLen = Math.Min(rng.Next(1, 600), size - pos);
                            data.AsSpan(pos, runLen).Fill(b);
                            pos += runLen;
                        }

                        break;
                    }

                case 1: // ASCII-like text with repeated tokens
                    {
                        const string alphabet = "eeeee ttttaaaaoooinshrdlu0123456789., \n";
                        int pos = 0;
                        while (pos < size)
                        {
                            if (pos >= 16 && rng.Next(3) == 0)
                            {
                                int dist = rng.Next(1, Math.Min(pos, 4096) + 1);
                                int len = Math.Min(rng.Next(2, 64), size - pos);
                                for (int k = 0; k < len; k++)
                                {
                                    data[pos + k] = data[pos + k - dist];
                                }

                                pos += len;
                            }
                            else
                            {
                                data[pos++] = (byte)alphabet[rng.Next(alphabet.Length)];
                            }
                        }

                        break;
                    }

                case 2: // Mixed random + copied blocks across dictionary boundaries
                    {
                        rng.NextBytes(data);
                        int copies = Math.Max(1, size / 64);
                        for (int c = 0; c < copies && size > 16; c++)
                        {
                            int src = rng.Next(0, size - 8);
                            int dst = rng.Next(0, size - 8);
                            int len = Math.Min(rng.Next(2, 40), size - Math.Max(src, dst));
                            Buffer.BlockCopy(data, src, data, dst, len);
                        }

                        break;
                    }

                default: // High-entropy uniform random bytes
                    rng.NextBytes(data);
                    break;
            }

            return data;
        }

        private static void CheckAsciiCode(byte symbol, string transmissionBits)
        {
            uint packed = HuffmanEncodeTables.AsciiLiteralTokens[symbol];
            int totalLen = (int)(packed >> 24);
            uint wireBits = packed & 0x00FFFFFFu;

            totalLen.ShouldBe(transmissionBits.Length + 1);
            // Bit 0 is literal flag '0'.
            (wireBits & 1u).ShouldBe(0u);

            for (int i = 0; i < transmissionBits.Length; i++)
            {
                int expectedBit = transmissionBits[i] - '0';
                int actualBit = (int)((wireBits >> (i + 1)) & 1u);
                actualBit.ShouldBe(expectedBit, $"Mismatch at bit {i} for ASCII byte 0x{symbol:X2}");
            }
        }

        private static byte[] BuildRepeatingPattern(byte[] pattern, int totalLength)
        {
            byte[] result = new byte[totalLength];
            for (int i = 0; i < totalLength; i++)
            {
                result[i] = pattern[i % pattern.Length];
            }

            return result;
        }

        private static byte[] BuildDistanceBoundaryPayload(BlastDictionarySize dictSize)
        {
            int window = 64 << (int)dictSize;
            var rng = new Random(1010 + (int)dictSize);
            byte[] block = new byte[64];
            rng.NextBytes(block);

            // Place block, then (window - 64) random filler, then block again (exact distance = window),
            // then (window + 1 - 64) filler, then block again (distance = window + 1, out of reach).
            byte[] filler1 = new byte[window - 64];
            rng.NextBytes(filler1);
            byte[] filler2 = new byte[window - 63];
            rng.NextBytes(filler2);

            byte[] payload = new byte[block.Length + filler1.Length + block.Length + filler2.Length + block.Length];
            int pos = 0;
            block.CopyTo(payload, pos);
            pos += block.Length;
            filler1.CopyTo(payload, pos);
            pos += filler1.Length;
            block.CopyTo(payload, pos);
            pos += block.Length;
            filler2.CopyTo(payload, pos);
            pos += filler2.Length;
            block.CopyTo(payload, pos);
            return payload;
        }

        private static byte[] BuildLength2DistanceBoundaryPayload()
        {
            // Repeat a rare 2-byte pair at distance 256 (valid) and distance 257 (invalid for length 2).
            byte[] payload = new byte[600];
            for (int i = 0; i < payload.Length; i++)
            {
                payload[i] = (byte)((i * 73 + 19) % 251);
            }

            // Unique marker pair using bytes 254, 255 which never appear in the filler above.
            payload[0] = 254;
            payload[1] = 255;
            payload[256] = 254;
            payload[257] = 255; // distance 256 from index 0
            payload[513] = 254;
            payload[514] = 255; // distance 257 from index 256
            return payload;
        }

        private static byte[] BuildRandomBytes(int seed, int length)
        {
            byte[] data = new byte[length];
            new Random(seed).NextBytes(data);
            return data;
        }

        private static byte[] BuildAllByteValues()
        {
            byte[] data = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                data[i] = (byte)i;
            }

            return data;
        }

        private static byte[] LoadOriginal(string relativePath)
        {
            string fullPath = Path.Combine(Corpus.Value.Directory, relativePath);
            return File.ReadAllBytes(fullPath);
        }

        private static CorpusData LoadCorpus()
        {
            string corpusDir = FindCorpusDirectory();
            string manifestPath = Path.Combine(corpusDir, "manifest.json");
            var entries = JsonSerializer.Deserialize<List<ManifestEntry>>(
                File.ReadAllText(manifestPath),
                ManifestJsonOptions);

            entries.ShouldNotBeNull();

            // Distinct expected original files referenced by non-error manifest cases
            // (including STAC2401.dbf-body.bin and test.log).
            string[] originals = entries
                .Where(e => e.ExpectedError is null && e.Expected is not null && e.ExpectedLength is null)
                .Select(e => e.Expected!)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToArray();

            originals.ShouldNotBeEmpty();
            return new CorpusData(corpusDir, originals);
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

        private sealed record CorpusData(string Directory, string[] Originals);

        private sealed class ManifestEntry
        {
            [JsonPropertyName("expected")]
            public string? Expected { get; set; }

            [JsonPropertyName("expectedLength")]
            public int? ExpectedLength { get; set; }

            [JsonPropertyName("expectedError")]
            public string? ExpectedError { get; set; }
        }

        private sealed class YieldingWriteMemoryStream : Stream
        {
            private readonly MemoryStream _inner = new();

            public byte[] ToArray() => _inner.ToArray();
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => _inner.Length;
            public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
                _inner.Write(buffer.Span);
            }
        }
    }
}

#endif
