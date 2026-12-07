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
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Blast;
using Shouldly;
using Xunit;

namespace BlastTests
{
    public class ModernApiTest
    {
        private static readonly JsonSerializerOptions ManifestJsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private static readonly Lazy<CorpusManifest> Manifest = new(LoadManifest);

        private static readonly string[] RepresentativeVariedBufferCases =
        [
            "real-world-test-log",
            "lorem-medium.ascii-4096",
            "mixed-256k.binary-4096",
            "multi-stream",
            "multi-stream-nonzero-padding",
            "no-end-marker",
            "empty.binary-1024",
            "single-byte.ascii-4096"
        ];

        public static IEnumerable<object[]> CorpusCases() =>
            Manifest.Value.Entries.Select(entry => new object[] { entry.Id });

        public static IEnumerable<object[]> CorpusErrorCases() =>
            Manifest.Value.Entries
                .Where(entry => entry.ExpectedError is not null)
                .Select(entry => new object[] { entry.Id });

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void blast_codec_decompress_array_matches_corpus(string caseId) =>
            VerifySyncCorpus(caseId, compressed => BlastCodec.Decompress(compressed));

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void blast_codec_try_decompress_matches_corpus(string caseId)
        {
            var (compressed, expected, expectedError) = LoadCase(caseId);

            if (expectedError is not null)
            {
                byte[] dest = new byte[65536];
                BlastCodec.TryDecompress(compressed, dest, out int errorWritten)
                    .ShouldBeFalse($"TryDecompress should return false for error case '{caseId}'");
                errorWritten.ShouldBe(0);
                return;
            }

            byte[] exact = new byte[expected!.Length];
            BlastCodec.TryDecompress(compressed, exact, out int bytesWritten)
                .ShouldBeTrue($"TryDecompress should succeed with exact-sized buffer for '{caseId}'");
            bytesWritten.ShouldBe(expected.Length);
            AssertBytesEqual(expected, exact, caseId);

            if (expected.Length > 0)
            {
                byte[] tooSmall = new byte[expected.Length - 1];
                BlastCodec.TryDecompress(compressed, tooSmall, out int smallWritten)
                    .ShouldBeFalse($"TryDecompress should return false when destination is 1 byte short for '{caseId}'");
                smallWritten.ShouldBe(0);
            }
        }

        [Theory]
        [MemberData(nameof(CorpusErrorCases))]
        public void blast_codec_non_throwing_apis_report_manifest_errors_without_throwing(string caseId)
        {
            var (compressed, _, expectedError) = LoadCase(caseId);
            expectedError.ShouldNotBeNull();

            byte[] largeDest = new byte[65536];
            int tryWritten = -1;
            BlastCodec.TryDecompress(compressed, largeDest, out tryWritten)
                .ShouldBeFalse($"TryDecompress must return false for error case '{caseId}'");
            tryWritten.ShouldBe(0);

            int tryEmptyWritten = -1;
            BlastCodec.TryDecompress(compressed, Span<byte>.Empty, out tryEmptyWritten)
                .ShouldBeFalse($"TryDecompress must return false on empty destination for error case '{caseId}'");
            tryEmptyWritten.ShouldBe(0);

            BlastCodec.Decompress(compressed, largeDest, out int consumed, out int opWritten)
                .ShouldBe(OperationStatus.InvalidData, $"OperationStatus overload must return InvalidData for error case '{caseId}'");
            consumed.ShouldBeGreaterThanOrEqualTo(0);
            consumed.ShouldBeLessThanOrEqualTo(compressed.Length);
            opWritten.ShouldBeGreaterThanOrEqualTo(0);
            opWritten.ShouldBeLessThanOrEqualTo(largeDest.Length);
        }

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void blast_codec_operation_status_matches_corpus(string caseId)
        {
            var (compressed, expected, expectedError) = LoadCase(caseId);

            if (expectedError is not null)
            {
                byte[] dest = new byte[65536];
                BlastCodec.Decompress(compressed, dest, out _, out _).ShouldBe(OperationStatus.InvalidData);
                return;
            }

            byte[] exact = new byte[expected!.Length];
            BlastCodec.Decompress(compressed, exact, out int consumed, out int written)
                .ShouldBe(OperationStatus.Done);
            consumed.ShouldBe(compressed.Length);
            written.ShouldBe(expected.Length);
            AssertBytesEqual(expected, exact, caseId);

            if (expected.Length > 0)
            {
                byte[] tooSmall = new byte[expected.Length - 1];
                BlastCodec.Decompress(compressed, tooSmall, out _, out int partialWritten)
                    .ShouldBe(OperationStatus.DestinationTooSmall);
                partialWritten.ShouldBeLessThanOrEqualTo(tooSmall.Length);
            }
        }

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public Task blast_decoder_decompress_async_matches_corpus(string caseId) =>
            VerifyAsyncCorpus(caseId, async compressed =>
            {
                using var input = new MemoryStream(compressed, writable: false);
                using var output = new MemoryStream();
                await new BlastDecoder(input, output).DecompressAsync();
                return output.ToArray();
            });

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void blast_decompression_stream_sync_matches_corpus(string caseId) =>
            VerifySyncCorpus(caseId, compressed =>
            {
                using var source = new MemoryStream(compressed, writable: false);
                using var stream = new BlastDecompressionStream(source);
                return ReadAllSync(stream, chunkSize: 4096);
            });

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public Task blast_decompression_stream_async_matches_corpus(string caseId) =>
            VerifyAsyncCorpus(caseId, async compressed =>
            {
                using var source = new MemoryStream(compressed, writable: false);
                await using var stream = new BlastDecompressionStream(source);
                return await ReadAllAsync(stream, chunkSize: 4096);
            });

        [Theory]
        [InlineData(1)]
        [InlineData(7)]
        [InlineData(13)]
        [InlineData(257)]
        [InlineData(4093)]
        [InlineData(65536)]
        public void blast_decompression_stream_sync_handles_varied_read_buffer_sizes(int readBufferSize)
        {
            foreach (string caseId in RepresentativeVariedBufferCases)
            {
                var (compressed, expected, _) = LoadCase(caseId);
                int sourceChunk = readBufferSize <= 13 ? 17 : int.MaxValue;
                using var source = new ChunkedReadStream(compressed, sourceChunk, yieldAsync: false);
                using var stream = new BlastDecompressionStream(source);

                byte[] actual = ReadAllSync(stream, readBufferSize);
                AssertBytesEqual(expected!, actual, $"{caseId} (sync buf={readBufferSize})");
            }
        }

        [Theory]
        [InlineData(1)]
        [InlineData(7)]
        [InlineData(13)]
        [InlineData(257)]
        [InlineData(4093)]
        [InlineData(65536)]
        public async Task blast_decompression_stream_async_handles_varied_read_buffer_sizes(int readBufferSize)
        {
            foreach (string caseId in RepresentativeVariedBufferCases)
            {
                var (compressed, expected, _) = LoadCase(caseId);
                int sourceChunk = readBufferSize <= 257 ? 53 : 8192;
                using var source = new ChunkedReadStream(compressed, sourceChunk, yieldAsync: true);
                await using var stream = new BlastDecompressionStream(source);

                byte[] actual = await ReadAllAsync(stream, readBufferSize);
                AssertBytesEqual(expected!, actual, $"{caseId} (async buf={readBufferSize})");
            }
        }

        [Fact]
        public void blast_decompression_stream_read_byte_and_array_overload_work()
        {
            var (compressed, expected, _) = LoadCase("real-world-test-log");

            using (var source = new MemoryStream(compressed, writable: false))
            using (var stream = new BlastDecompressionStream(source))
            {
                var output = new List<byte>(expected!.Length);
                int b;
                while ((b = stream.ReadByte()) != -1)
                {
                    output.Add((byte)b);
                }

                stream.ReadByte().ShouldBe(-1);
                AssertBytesEqual(expected, output.ToArray(), "ReadByte");
            }

            using (var source = new MemoryStream(compressed, writable: false))
            using (var stream = new BlastDecompressionStream(source))
            {
                byte[] buffer = new byte[128];
                using var ms = new MemoryStream();
                int read;
                while ((read = stream.Read(buffer, 17, 61)) > 0)
                {
                    ms.Write(buffer, 17, read);
                }

                AssertBytesEqual(expected!, ms.ToArray(), "Read(byte[], offset, count)");
            }
        }

        [Fact]
        public async Task blast_decompression_stream_read_async_array_overload_works()
        {
            var (compressed, expected, _) = LoadCase("real-world-test-log");

            using var source = new ChunkedReadStream(compressed, maxReadSize: 64, yieldAsync: true);
            await using var stream = new BlastDecompressionStream(source);

            byte[] buffer = new byte[128];
            using var ms = new MemoryStream();
            int read;
            while ((read = await stream.ReadAsync(buffer, 11, 59, CancellationToken.None)) > 0)
            {
                ms.Write(buffer, 11, read);
            }

            AssertBytesEqual(expected!, ms.ToArray(), "ReadAsync(byte[], offset, count)");
        }

        [Fact]
        public async Task blast_decompression_stream_zero_length_reads_and_partial_output_semantics()
        {
            var (compressed, expected, _) = LoadCase("single-byte.binary-4096");

            using (var source = new MemoryStream(compressed, writable: false))
            using (var stream = new BlastDecompressionStream(source))
            {
                stream.Read(Span<byte>.Empty).ShouldBe(0);
                stream.Read(new byte[4], 0, 0).ShouldBe(0);

                byte[] buf = new byte[4];
                stream.Read(buf).ShouldBe(expected!.Length);
                buf[0].ShouldBe(expected[0]);
                stream.Read(buf).ShouldBe(0);
            }

            using (var source = new MemoryStream(compressed, writable: false))
            await using (var stream = new BlastDecompressionStream(source))
            {
                (await stream.ReadAsync(Memory<byte>.Empty)).ShouldBe(0);

                byte[] buf = new byte[4];
                (await stream.ReadAsync(buf)).ShouldBe(expected!.Length);
                buf[0].ShouldBe(expected[0]);
                (await stream.ReadAsync(buf)).ShouldBe(0);
            }

            // Partial read: returns available output immediately without blocking for the rest of the buffer.
            var (mediumCompressed, mediumExpected, _) = LoadCase("real-world-test-log");
            using (var source = new ChunkedReadStream(mediumCompressed, maxReadSize: 64, yieldAsync: false))
            using (var stream = new BlastDecompressionStream(source))
            {
                byte[] largeBuf = new byte[mediumExpected!.Length * 2];
                int firstRead = stream.Read(largeBuf);
                firstRead.ShouldBeGreaterThan(0);
                firstRead.ShouldBeLessThan(mediumExpected.Length);
                source.ReadCalls.ShouldBe(1);
            }

            using (var source = new ChunkedReadStream(mediumCompressed, maxReadSize: 64, yieldAsync: true))
            await using (var stream = new BlastDecompressionStream(source))
            {
                byte[] largeBuf = new byte[mediumExpected!.Length * 2];
                int firstRead = await stream.ReadAsync(largeBuf);
                firstRead.ShouldBeGreaterThan(0);
                firstRead.ShouldBeLessThan(mediumExpected.Length);
                source.ReadCalls.ShouldBe(1);
            }
        }

        [Fact]
        public async Task blast_decompression_stream_repeated_reads_after_error_throw_consistently()
        {
            byte[] invalidHeader = { 0x02, 0x04 };

            using (var source = new MemoryStream(invalidHeader, writable: false))
            using (var stream = new BlastDecompressionStream(source))
            {
                byte[] buf = new byte[16];
                Should.Throw<BlastException>(() => stream.Read(buf))
                    .Message.ShouldBe(BlastException.LiteralFlagMessage);
                Should.Throw<BlastException>(() => stream.Read(buf))
                    .Message.ShouldBe(BlastException.LiteralFlagMessage);
            }

            using (var source = new MemoryStream(invalidHeader, writable: false))
            await using (var stream = new BlastDecompressionStream(source))
            {
                byte[] buf = new byte[16];
                (await Should.ThrowAsync<BlastException>(async () => _ = await stream.ReadAsync(buf)))
                    .Message.ShouldBe(BlastException.LiteralFlagMessage);
                (await Should.ThrowAsync<BlastException>(async () => _ = await stream.ReadAsync(buf)))
                    .Message.ShouldBe(BlastException.LiteralFlagMessage);
            }
        }

        [Fact]
        public async Task options_control_concatenation_and_end_marker_across_all_apis()
        {
            byte[] streamA = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };
            byte[] streamB = { 0x00, 0x04, 0x82, 0x00 };
            byte[] combined = streamA.Concat(streamB).ToArray();
            byte[] expectedA = Encoding.ASCII.GetBytes("AIAIAIAIAIAIA");

            // Defaults match legacy BlastDecoder.Decompress() (both options true).
            BlastDecompressOptions.Default.AllowConcatenatedStreams.ShouldBeTrue();
            BlastDecompressOptions.Default.AllowMissingEndMarker.ShouldBeTrue();
            BlastCodec.Decompress(combined).ShouldBe(Encoding.ASCII.GetBytes("AIAIAIAIAIAIAA"));
            BlastCodec.Decompress(streamB).ShouldBe(Encoding.ASCII.GetBytes("A"));

            // AllowConcatenatedStreams = false stops after the first stream across every API.
            var singleStreamOptions = new BlastDecompressOptions { AllowConcatenatedStreams = false };
            BlastCodec.Decompress(combined, singleStreamOptions).ShouldBe(expectedA);

            byte[] dest = new byte[32];
            BlastCodec.TryDecompress(combined, dest, out int written, singleStreamOptions).ShouldBeTrue();
            dest.AsSpan(0, written).ToArray().ShouldBe(expectedA);

            BlastCodec.Decompress(combined, dest, out int consumed, out written, singleStreamOptions)
                .ShouldBe(OperationStatus.Done);
            consumed.ShouldBe(streamA.Length);
            written.ShouldBe(expectedA.Length);

            using (var source = new MemoryStream(combined, writable: false))
            using (var stream = new BlastDecompressionStream(source, singleStreamOptions))
            {
                ReadAllSync(stream, 64).ShouldBe(expectedA);
            }

            using (var source = new ChunkedReadStream(combined, maxReadSize: 4, yieldAsync: true))
            await using (var stream = new BlastDecompressionStream(source, singleStreamOptions))
            {
                (await ReadAllAsync(stream, 64)).ShouldBe(expectedA);
            }

            using (var input = new MemoryStream(combined, writable: false))
            using (var output = new MemoryStream())
            {
                new BlastDecoder(input, output, singleStreamOptions).Decompress();
                output.ToArray().ShouldBe(expectedA);
            }

            using (var input = new MemoryStream(combined, writable: false))
            using (var output = new MemoryStream())
            {
                await new BlastDecoder(input, output, singleStreamOptions).DecompressAsync();
                output.ToArray().ShouldBe(expectedA);
            }

            // AllowMissingEndMarker = false rejects streams lacking an end marker across every API.
            var strictOptions = new BlastDecompressOptions { AllowMissingEndMarker = false };
            Should.Throw<BlastException>(() => BlastCodec.Decompress(streamB, strictOptions))
                .Message.ShouldBe(BlastException.OutOfInputMessage);
            BlastCodec.TryDecompress(streamB, dest, out int strictTryWritten, strictOptions).ShouldBeFalse();
            strictTryWritten.ShouldBe(0);
            BlastCodec.Decompress(streamB, dest, out _, out _, strictOptions)
                .ShouldBe(OperationStatus.InvalidData);

            using (var source = new MemoryStream(streamB, writable: false))
            using (var stream = new BlastDecompressionStream(source, strictOptions))
            {
                Should.Throw<BlastException>(() => ReadAllSync(stream, 64))
                    .Message.ShouldBe(BlastException.OutOfInputMessage);
            }

            using (var source = new ChunkedReadStream(streamB, maxReadSize: 2, yieldAsync: true))
            await using (var stream = new BlastDecompressionStream(source, strictOptions))
            {
                (await Should.ThrowAsync<BlastException>(async () => _ = await ReadAllAsync(stream, 64)))
                    .Message.ShouldBe(BlastException.OutOfInputMessage);
            }

            using (var input = new MemoryStream(streamB, writable: false))
            using (var output = new MemoryStream())
            {
                Should.Throw<BlastException>(() => new BlastDecoder(input, output, strictOptions).Decompress())
                    .Message.ShouldBe(BlastException.OutOfInputMessage);
            }

            using (var input = new MemoryStream(streamB, writable: false))
            using (var output = new MemoryStream())
            {
                (await Should.ThrowAsync<BlastException>(async () =>
                    await new BlastDecoder(input, output, strictOptions).DecompressAsync()))
                    .Message.ShouldBe(BlastException.OutOfInputMessage);
            }
        }

        [Fact]
        public async Task cancellation_in_decompress_async_throws_operation_canceled_and_releases_buffers()
        {
            var (compressed, _, _) = LoadCase("lorem-medium.binary-4096");

            using (var preCts = new CancellationTokenSource())
            {
                preCts.Cancel();
                using var input = new MemoryStream(compressed, writable: false);
                using var output = new MemoryStream();
                await Should.ThrowAsync<OperationCanceledException>(async () =>
                    await new BlastDecoder(input, output).DecompressAsync(preCts.Token));
            }

            using (var cts = new CancellationTokenSource())
            {
                using var input = new CancellingReadStream(compressed, cancelOnReadNumber: 2, cts);
                using var output = new MemoryStream();
                await Should.ThrowAsync<OperationCanceledException>(async () =>
                    await new BlastDecoder(input, output).DecompressAsync(cts.Token));
            }

            using (var cts = new CancellationTokenSource())
            {
                using var input = new MemoryStream(compressed, writable: false);
                using var output = new CancellingWriteStream(cancelOnWriteNumber: 2, cts);
                await Should.ThrowAsync<OperationCanceledException>(async () =>
                    await new BlastDecoder(input, output).DecompressAsync(cts.Token));
            }
        }

        [Fact]
        public async Task cancellation_in_decompression_stream_read_async_throws_operation_canceled()
        {
            var (compressed, _, _) = LoadCase("lorem-medium.binary-4096");

            using (var preCts = new CancellationTokenSource())
            {
                preCts.Cancel();
                using var source = new MemoryStream(compressed, writable: false);
                await using var stream = new BlastDecompressionStream(source);

                byte[] buf = new byte[64];
                await Should.ThrowAsync<OperationCanceledException>(async () =>
                    _ = await stream.ReadAsync(buf.AsMemory(), preCts.Token));
                await Should.ThrowAsync<OperationCanceledException>(async () =>
                    _ = await stream.ReadAsync(buf, 0, buf.Length, preCts.Token));
                await Should.ThrowAsync<OperationCanceledException>(async () =>
                    await stream.FlushAsync(preCts.Token));
            }

            using (var cts = new CancellationTokenSource())
            {
                using var source = new CancellingReadStream(compressed, cancelOnReadNumber: 2, cts);
                await using var stream = new BlastDecompressionStream(source, leaveOpen: true);

                byte[] buf = new byte[256];
                await Should.ThrowAsync<OperationCanceledException>(async () =>
                {
                    while (await stream.ReadAsync(buf.AsMemory(), cts.Token) > 0)
                    {
                    }
                });
            }
        }

        [Fact]
        public async Task blast_decompression_stream_leave_open_and_disposal_semantics()
        {
            var (compressed, _, _) = LoadCase("single-byte.binary-4096");

            // leaveOpen: false closes underlying stream on Dispose.
            var trackedClosedSync = new TrackingStream(compressed);
            using (var stream = new BlastDecompressionStream(trackedClosedSync, leaveOpen: false))
            {
                stream.BaseStream.ShouldBeSameAs(trackedClosedSync);
                stream.CanRead.ShouldBeTrue();
                stream.ReadByte().ShouldBe((byte)'A');
            }

            trackedClosedSync.DisposeCount.ShouldBe(1);

            // leaveOpen: true keeps underlying stream open on Dispose and double-Dispose is idempotent.
            var trackedOpenSync = new TrackingStream(compressed);
            var streamLeaveOpen = new BlastDecompressionStream(trackedOpenSync, leaveOpen: true);
            streamLeaveOpen.Dispose();
            streamLeaveOpen.Dispose();
            trackedOpenSync.DisposeCount.ShouldBe(0);
            streamLeaveOpen.CanRead.ShouldBeFalse();

            // Disposed stream throws ObjectDisposedException on read/flush/BaseStream.
            Should.Throw<ObjectDisposedException>(() => _ = streamLeaveOpen.BaseStream);
            Should.Throw<ObjectDisposedException>(() => streamLeaveOpen.Read(new byte[4], 0, 4));
            Should.Throw<ObjectDisposedException>(() => streamLeaveOpen.Read(new byte[4].AsSpan()));
            Should.Throw<ObjectDisposedException>(() => streamLeaveOpen.ReadByte());
            Should.Throw<ObjectDisposedException>(() => streamLeaveOpen.Flush());
            Should.Throw<ObjectDisposedException>(() => streamLeaveOpen.FlushAsync(CancellationToken.None));
            Should.Throw<ObjectDisposedException>(() => streamLeaveOpen.ReadAsync(new byte[4].AsMemory()));
            Should.Throw<ObjectDisposedException>(() => streamLeaveOpen.ReadAsync(new byte[4], 0, 4, CancellationToken.None));

            // leaveOpen: false invokes DisposeAsync once on underlying stream; mixed Dispose + DisposeAsync is idempotent.
            var trackedClosedAsync = new TrackingStream(compressed);
            var asyncStream = new BlastDecompressionStream(trackedClosedAsync, leaveOpen: false);
            byte[] buf = new byte[4];
            (await asyncStream.ReadAsync(buf)).ShouldBe(1);
            await asyncStream.DisposeAsync();
            asyncStream.Dispose();
            await asyncStream.DisposeAsync();

            trackedClosedAsync.DisposeAsyncCount.ShouldBe(1);
            trackedClosedAsync.DisposeCount.ShouldBe(0);

            // Concurrent Dispose and DisposeAsync dispose the underlying stream exactly once.
            var trackedConcurrent = new TrackingStream(compressed);
            var concurrentStream = new BlastDecompressionStream(trackedConcurrent, leaveOpen: false);
            var t1 = Task.Run(() => concurrentStream.Dispose());
            var t2 = Task.Run(async () => await concurrentStream.DisposeAsync());
            await Task.WhenAll(t1, t2);
            (trackedConcurrent.DisposeCount + trackedConcurrent.DisposeAsyncCount).ShouldBe(1);

            // leaveOpen: true leaves underlying stream open on DisposeAsync.
            var trackedOpenAsync = new TrackingStream(compressed);
            var asyncLeaveOpen = new BlastDecompressionStream(trackedOpenAsync, leaveOpen: true);
            await asyncLeaveOpen.DisposeAsync();
            await asyncLeaveOpen.DisposeAsync();
            trackedOpenAsync.DisposeCount.ShouldBe(0);
            trackedOpenAsync.DisposeAsyncCount.ShouldBe(0);
            asyncLeaveOpen.CanRead.ShouldBeFalse();
        }

        [Fact]
        public async Task blast_decompression_stream_unsupported_operations_and_argument_validation()
        {
            Should.Throw<ArgumentNullException>(() => new BlastDecompressionStream(null!));
            Should.Throw<ArgumentNullException>(() => new BlastDecompressionStream(null!, BlastDecompressOptions.Default));
            Should.Throw<ArgumentException>(() => new BlastDecompressionStream(new WriteOnlyStream()));
            Should.Throw<ArgumentNullException>(() => new BlastDecoder(null!, Stream.Null, BlastDecompressOptions.Default));
            Should.Throw<ArgumentNullException>(() => new BlastDecoder(Stream.Null, null!, BlastDecompressOptions.Default));

            var (compressed, _, _) = LoadCase("single-byte.binary-4096");
            using var source = new MemoryStream(compressed, writable: false);
            using var stream = new BlastDecompressionStream(source);

            stream.CanRead.ShouldBeTrue();
            stream.CanSeek.ShouldBeFalse();
            stream.CanWrite.ShouldBeFalse();

            Should.Throw<NotSupportedException>(() => _ = stream.Length);
            Should.Throw<NotSupportedException>(() => _ = stream.Position);
            Should.Throw<NotSupportedException>(() => stream.Position = 0);
            Should.Throw<NotSupportedException>(() => stream.Seek(0, SeekOrigin.Begin));
            Should.Throw<NotSupportedException>(() => stream.SetLength(0));
            Should.Throw<NotSupportedException>(() => stream.Write(new byte[1], 0, 1));
            Should.Throw<NotSupportedException>(() => stream.Write(ReadOnlySpan<byte>.Empty));
            Should.Throw<NotSupportedException>(() => stream.WriteByte(0));
            Should.Throw<NotSupportedException>(() => stream.WriteAsync(new byte[1], 0, 1, CancellationToken.None));
            Should.Throw<NotSupportedException>(() => stream.WriteAsync(ReadOnlyMemory<byte>.Empty, CancellationToken.None));

            stream.Flush();
            await stream.FlushAsync(CancellationToken.None);

            Should.Throw<ArgumentNullException>(() => stream.Read(null!, 0, 0));
            Should.Throw<ArgumentOutOfRangeException>(() => stream.Read(new byte[4], -1, 1));
            Should.Throw<ArgumentOutOfRangeException>(() => stream.Read(new byte[4], 0, 5));
            Should.Throw<ArgumentNullException>(() => stream.ReadAsync(null!, 0, 0, CancellationToken.None));
            Should.Throw<ArgumentOutOfRangeException>(() => stream.ReadAsync(new byte[4], -1, 1, CancellationToken.None));
            Should.Throw<ArgumentOutOfRangeException>(() => stream.ReadAsync(new byte[4], 0, 5, CancellationToken.None));
        }

        [Fact]
        public void non_throwing_api_call_path_sources_contain_no_exception_keywords()
        {
            string repoRoot = BlastDecoderCoreTest.GetRepositoryRoot();

            // Every library source file reachable from BlastCodec.TryDecompress,
            // BlastCodec.TryCompress, and the OperationStatus BlastCodec.Decompress / Compress
            // overloads must contain no throw/try/catch/finally.
            var nonThrowingFiles = new List<string>
            {
                Path.Combine(repoRoot, "Blast", "Modern", "BlastCodec.NonThrowing.cs"),
                Path.Combine(repoRoot, "Blast", "Modern", "BlastDecompressOptions.cs"),
                Path.Combine(repoRoot, "Blast", "Modern", "DbcHeaderReader.cs"),
                Path.Combine(repoRoot, "Blast", "Modern", "BlastCompressOptions.cs"),
                Path.Combine(repoRoot, "Blast", "Modern", "BlastEncoderCore.cs"),
                Path.Combine(repoRoot, "Blast", "Modern", "HuffmanEncodeTables.cs"),
            };

            string coreDir = Path.Combine(repoRoot, "Blast", "Core");
            Directory.Exists(coreDir).ShouldBeTrue($"Core source directory '{coreDir}' must exist");
            nonThrowingFiles.AddRange(Directory.GetFiles(coreDir, "*.cs", SearchOption.AllDirectories));

            var forbidden = new Regex(@"\b(throw|try|catch|finally)\b", RegexOptions.Compiled);

            foreach (string file in nonThrowingFiles)
            {
                File.Exists(file).ShouldBeTrue($"Non-throwing source file '{file}' must exist");
                string source = File.ReadAllText(file);
                string stripped = BlastDecoderCoreTest.StripCommentsAndStrings(source);
                var match = forbidden.Match(stripped);
                match.Success.ShouldBeFalse(
                    $"Non-throwing source file '{Path.GetRelativePath(repoRoot, file)}' must not contain '{match.Value}'");
            }
        }

        [Fact]
        public void blast_codec_try_decompress_never_throws_and_zeroes_bytes_written_on_failure()
        {
            // Invalid literal flag: returns false with bytesWritten = 0 (both non-empty and empty destination).
            byte[] badLiteral = { 0x02, 0x04 };
            byte[] dest = new byte[64];
            BlastCodec.TryDecompress(badLiteral, dest, out int written).ShouldBeFalse();
            written.ShouldBe(0);
            BlastCodec.TryDecompress(badLiteral, Span<byte>.Empty, out written).ShouldBeFalse();
            written.ShouldBe(0);

            // Invalid dictionary size: returns false with bytesWritten = 0.
            byte[] badDict = { 0x00, 0x07 };
            BlastCodec.TryDecompress(badDict, dest, out written).ShouldBeFalse();
            written.ShouldBe(0);

            // Distance too far back: returns false with bytesWritten = 0.
            byte[] badDistance = { 0x00, 0x06, 0x07, 0x00, 0x00 };
            BlastCodec.TryDecompress(badDistance, dest, out written).ShouldBeFalse();
            written.ShouldBe(0);

            // Truncated input (empty, 1-byte header, mid-token): returns false with bytesWritten = 0.
            BlastCodec.TryDecompress(ReadOnlySpan<byte>.Empty, dest, out written).ShouldBeFalse();
            written.ShouldBe(0);
            BlastCodec.TryDecompress(new byte[] { 0x00 }, dest, out written).ShouldBeFalse();
            written.ShouldBe(0);
            BlastCodec.TryDecompress(new byte[] { 0x00, 0x04, 0x82, 0x08, 0x1d }, dest, out written).ShouldBeFalse();
            written.ShouldBe(0);

            // OperationStatus overload distinguishes invalid data from short destination without throwing.
            BlastCodec.Decompress(badLiteral, dest, out _, out _).ShouldBe(OperationStatus.InvalidData);
            BlastCodec.Decompress(badDict, dest, out _, out _).ShouldBe(OperationStatus.InvalidData);
            BlastCodec.Decompress(badDistance, dest, out _, out _).ShouldBe(OperationStatus.InvalidData);
            BlastCodec.Decompress(ReadOnlySpan<byte>.Empty, dest, out _, out _).ShouldBe(OperationStatus.InvalidData);

            // Empty compressed output succeeds into an empty destination span.
            byte[] emptyStream = { 0x00, 0x04, 0x01, 0xff };
            BlastCodec.TryDecompress(emptyStream, Span<byte>.Empty, out int emptyWritten).ShouldBeTrue();
            emptyWritten.ShouldBe(0);

            // Valid non-empty input with empty destination returns false without throwing.
            byte[] oneByte = { 0x00, 0x04, 0x82, 0x00 };
            BlastCodec.TryDecompress(oneByte, Span<byte>.Empty, out int smallWritten).ShouldBeFalse();
            smallWritten.ShouldBe(0);
            BlastCodec.Decompress(oneByte, Span<byte>.Empty, out int consumed, out smallWritten)
                .ShouldBe(OperationStatus.DestinationTooSmall);
            consumed.ShouldBeGreaterThanOrEqualTo(0);
            smallWritten.ShouldBe(0);
        }

        [Fact]
        public void blast_decompress_options_validation_accepts_null_and_valid_combinations()
        {
            byte[] valid = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };
            byte[] expected = Encoding.ASCII.GetBytes("AIAIAIAIAIAIA");
            byte[] dest = new byte[expected.Length];

            // Null options map to Default across both non-throwing and throwing validators.
            BlastDecompressOptions.TryValidate(null, out BlastDecompressOptions effectiveFromNull).ShouldBeTrue();
            effectiveFromNull.ShouldBeSameAs(BlastDecompressOptions.Default);
            BlastDecompressOptions.ValidateOrDefault(null).ShouldBeSameAs(BlastDecompressOptions.Default);

            BlastCodec.TryDecompress(valid, dest, out int written, options: null).ShouldBeTrue();
            written.ShouldBe(expected.Length);
            dest.ShouldBe(expected);

            BlastCodec.Decompress(valid, dest, out int consumed, out written, options: null)
                .ShouldBe(OperationStatus.Done);
            consumed.ShouldBe(valid.Length);
            written.ShouldBe(expected.Length);

            // Every valid boolean combination validates cleanly without throwing.
            foreach (bool allowConcat in new[] { false, true })
            {
                foreach (bool allowMissing in new[] { false, true })
                {
                    var opts = new BlastDecompressOptions
                    {
                        AllowConcatenatedStreams = allowConcat,
                        AllowMissingEndMarker = allowMissing
                    };

                    opts.TryValidate().ShouldBeTrue();
                    BlastDecompressOptions.TryValidate(opts, out BlastDecompressOptions resolved).ShouldBeTrue();
                    resolved.ShouldBeSameAs(opts);
                    BlastDecompressOptions.ValidateOrDefault(opts).ShouldBeSameAs(opts);

                    BlastCodec.TryDecompress(valid, dest, out written, opts).ShouldBeTrue();
                    written.ShouldBe(expected.Length);

                    BlastCodec.Decompress(valid, dest, out consumed, out written, opts)
                        .ShouldBe(OperationStatus.Done);
                    consumed.ShouldBe(valid.Length);
                    written.ShouldBe(expected.Length);
                }
            }
        }

        [Fact]
        public void blast_codec_non_throwing_apis_never_throw_on_deterministic_fuzzed_inputs()
        {
            // Uses the same deterministic fuzz corpus as BlastDecoderCoreTest across multiple
            // destination sizes (empty, 1 byte, 64 bytes, 16 KB) and option combinations.
            var inputs = BlastDecoderCoreTest.GenerateDeterministicFuzzInputs();
            inputs.Count.ShouldBeGreaterThan(500);

            byte[][] destinationBuffers =
            [
                Array.Empty<byte>(),
                new byte[1],
                new byte[64],
                new byte[16384]
            ];

            BlastDecompressOptions?[] optionVariants =
            [
                null,
                BlastDecompressOptions.Default,
                new BlastDecompressOptions { AllowConcatenatedStreams = false, AllowMissingEndMarker = false }
            ];

            for (int i = 0; i < inputs.Count; i++)
            {
                var (label, data) = inputs[i];
                BlastDecompressOptions? options = optionVariants[i % optionVariants.Length];

                for (int b = 0; b < destinationBuffers.Length; b++)
                {
                    byte[] dest = destinationBuffers[b];

                    bool ok = BlastCodec.TryDecompress(data, dest, out int tryWritten, options);
                    if (ok)
                    {
                        tryWritten.ShouldBeGreaterThanOrEqualTo(0, $"Negative bytesWritten on '{label}'");
                        tryWritten.ShouldBeLessThanOrEqualTo(dest.Length, $"bytesWritten exceeded destination on '{label}'");
                    }
                    else
                    {
                        tryWritten.ShouldBe(0, $"Failed TryDecompress must zero bytesWritten on '{label}'");
                    }

                    OperationStatus status = BlastCodec.Decompress(
                        data,
                        dest,
                        out int consumed,
                        out int opWritten,
                        options);

                    (status is OperationStatus.Done
                        or OperationStatus.DestinationTooSmall
                        or OperationStatus.InvalidData)
                        .ShouldBeTrue($"Unexpected OperationStatus {status} on '{label}'");
                    consumed.ShouldBeGreaterThanOrEqualTo(0, $"Negative bytesConsumed on '{label}'");
                    consumed.ShouldBeLessThanOrEqualTo(data.Length, $"bytesConsumed exceeded source on '{label}'");
                    opWritten.ShouldBeGreaterThanOrEqualTo(0, $"Negative bytesWritten on '{label}'");
                    opWritten.ShouldBeLessThanOrEqualTo(dest.Length, $"bytesWritten exceeded destination on '{label}'");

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
        public async Task blast_decompression_stream_handles_output_larger_than_buffer_with_buffered_input()
        {
            var (compressed, expected, _) = LoadCase("run-100k.binary-4096");
            compressed.Length.ShouldBeLessThan(16384);

            using var source = new MemoryStream(compressed, writable: false);
            await using var stream = new BlastDecompressionStream(source);

            byte[] buf = new byte[1024];
            using var ms = new MemoryStream();
            int totalCalls = 0;
            while (true)
            {
                ValueTask<int> vt = stream.ReadAsync(buf.AsMemory());
                vt.IsCompletedSuccessfully.ShouldBeTrue();
                int n = await vt;
                if (n == 0)
                {
                    break;
                }

                totalCalls++;
                ms.Write(buf, 0, n);
            }

            totalCalls.ShouldBeGreaterThan(50);
            AssertBytesEqual(expected!, ms.ToArray(), "run-100k-fast-path");
        }

        [Fact]
        public async Task readme_usage_examples_compile_and_run()
        {
            byte[] compressedBytes = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };
            byte[] expected = Encoding.ASCII.GetBytes("AIAIAIAIAIAIA");
            CancellationToken cancellationToken = CancellationToken.None;

            // Compatible stream-to-stream decoder
            using (var sourceStream = new MemoryStream(compressedBytes, writable: false))
            using (var destinationStream = new MemoryStream())
            {
                new BlastDecoder(sourceStream, destinationStream).Decompress();
                destinationStream.ToArray().ShouldBe(expected);
            }

            // Asynchronous stream-to-stream decoder
            using (var sourceStream = new MemoryStream(compressedBytes, writable: false))
            using (var destinationStream = new MemoryStream())
            {
                var options = new BlastDecompressOptions
                {
                    AllowConcatenatedStreams = true,
                    AllowMissingEndMarker = true
                };

                await new BlastDecoder(sourceStream, destinationStream, options)
                    .DecompressAsync(cancellationToken);
                destinationStream.ToArray().ShouldBe(expected);
            }

            // Readable decompressing stream (sync + async)
            using (var sourceStream = new MemoryStream(compressedBytes, writable: false))
            using (var destinationStream = new MemoryStream())
            {
                using (var decompressor = new BlastDecompressionStream(sourceStream, leaveOpen: true))
                {
                    decompressor.CopyTo(destinationStream);
                }

                destinationStream.ToArray().ShouldBe(expected);
            }

            using (var sourceStream = new MemoryStream(compressedBytes, writable: false))
            using (var destinationStream = new MemoryStream())
            {
                await using (var decompressor = new BlastDecompressionStream(sourceStream, leaveOpen: true))
                {
                    byte[] buffer = new byte[16384];
                    int bytesRead;
                    while ((bytesRead = await decompressor.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
                    {
                        await destinationStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                    }
                }

                destinationStream.ToArray().ShouldBe(expected);
            }

            // In-memory helpers
            ReadOnlySpan<byte> compressedSpan = compressedBytes;
            byte[] decompressed = BlastCodec.Decompress(compressedSpan);
            decompressed.ShouldBe(expected);

            Span<byte> destinationSpan = new byte[expected.Length];
            BlastCodec.TryDecompress(compressedSpan, destinationSpan, out int bytesWritten).ShouldBeTrue();
            destinationSpan[..bytesWritten].ToArray().ShouldBe(expected);

            OperationStatus status = BlastCodec.Decompress(
                compressedSpan,
                destinationSpan,
                out int bytesConsumed,
                out int written);
            status.ShouldBe(OperationStatus.Done);
            bytesConsumed.ShouldBe(compressedBytes.Length);
            written.ShouldBe(expected.Length);

            // DATASUS .dbc usage example
            byte[] header = new byte[32];
            header[0] = 0x03;
            header[8] = 32;
            byte[] dbcBytes = header.Concat(new byte[] { 1, 2, 3, 4 }).Concat(compressedBytes).ToArray();
            byte[] expectedDbf = header.Concat(expected).ToArray();

            var dbcOptions = new BlastDecompressOptions
            {
                InputFormat = BlastInputFormat.DatasusDbc
            };

            using (var dbcStream = new MemoryStream(dbcBytes, writable: false))
            using (var dbfStream = new MemoryStream())
            {
                await new BlastDecoder(dbcStream, dbfStream, dbcOptions).DecompressAsync(cancellationToken);
                dbfStream.ToArray().ShouldBe(expectedDbf);
            }

            using (var dbcStream = new MemoryStream(dbcBytes, writable: false))
            using (var dbfStream = new MemoryStream())
            {
                await using (var dbfReader = new BlastDecompressionStream(dbcStream, dbcOptions, leaveOpen: true))
                {
                    await dbfReader.CopyToAsync(dbfStream, cancellationToken);
                }

                dbfStream.ToArray().ShouldBe(expectedDbf);
            }

            byte[] dbfBytes = BlastCodec.Decompress(dbcBytes, dbcOptions);
            dbfBytes.ShouldBe(expectedDbf);
        }

        private static void VerifySyncCorpus(string caseId, Func<byte[], byte[]> decode)
        {
            var (compressed, expected, expectedError) = LoadCase(caseId);

            if (expectedError is not null)
            {
                Should.Throw<BlastException>(() => decode(compressed))
                    .Message.ShouldBe(expectedError);
            }
            else
            {
                AssertBytesEqual(expected!, decode(compressed), caseId);
            }
        }

        private static async Task VerifyAsyncCorpus(string caseId, Func<byte[], Task<byte[]>> decodeAsync)
        {
            var (compressed, expected, expectedError) = LoadCase(caseId);

            if (expectedError is not null)
            {
                (await Should.ThrowAsync<BlastException>(async () => _ = await decodeAsync(compressed)))
                    .Message.ShouldBe(expectedError);
            }
            else
            {
                AssertBytesEqual(expected!, await decodeAsync(compressed), caseId);
            }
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

        private static (byte[] Compressed, byte[]? Expected, string? ExpectedError) LoadCase(string caseId)
        {
            var manifest = Manifest.Value;
            var entry = manifest.ById[caseId];

            string compressedPath = Path.Combine(manifest.Directory, entry.Compressed);
            byte[] rawCompressed = File.ReadAllBytes(compressedPath);
            int offset = entry.Container switch
            {
                null => 0,
                "dbc" => (rawCompressed[8] | (rawCompressed[9] << 8)) + 4,
                _ => throw new InvalidOperationException($"Unsupported container type '{entry.Container}'.")
            };
            byte[] compressed = offset == 0 ? rawCompressed : rawCompressed.AsSpan(offset).ToArray();

            if (entry.ExpectedError is not null)
            {
                return (compressed, null, entry.ExpectedError);
            }

            string expectedPath = Path.Combine(manifest.Directory, entry.Expected!);
            byte[] expected = File.ReadAllBytes(expectedPath);
            if (entry.ExpectedLength.HasValue)
            {
                expected = expected.AsSpan(0, entry.ExpectedLength.Value).ToArray();
            }

            return (compressed, expected, null);
        }

        private static void AssertBytesEqual(byte[] expected, byte[] actual, string caseId)
        {
            actual.Length.ShouldBe(expected.Length, $"Decompressed length mismatch for '{caseId}'");
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] != actual[i])
                {
                    Assert.Fail($"Output mismatch for '{caseId}' at byte offset {i}: expected 0x{expected[i]:X2}, actual 0x{actual[i]:X2}.");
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

            [JsonPropertyName("expectedLength")]
            public int? ExpectedLength { get; set; }

            [JsonPropertyName("expectedError")]
            public string? ExpectedError { get; set; }
        }

        private abstract class ReadOnlyTestStream : Stream
        {
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        private sealed class ChunkedReadStream : ReadOnlyTestStream
        {
            private readonly byte[] _data;
            private readonly int _maxReadSize;
            private readonly bool _yieldAsync;
            private int _pos;

            public ChunkedReadStream(byte[] data, int maxReadSize, bool yieldAsync)
            {
                _data = data;
                _maxReadSize = maxReadSize;
                _yieldAsync = yieldAsync;
            }

            public int ReadCalls { get; private set; }

            public override int Read(byte[] buffer, int offset, int count)
            {
                ReadCalls++;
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

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                ReadCalls++;
                cancellationToken.ThrowIfCancellationRequested();
                if (_yieldAsync)
                {
                    await Task.Yield();
                    cancellationToken.ThrowIfCancellationRequested();
                }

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

        private sealed class CancellingReadStream : ReadOnlyTestStream
        {
            private readonly byte[] _data;
            private readonly int _cancelOnReadNumber;
            private readonly CancellationTokenSource _cts;
            private int _pos;
            private int _readCount;

            public CancellingReadStream(byte[] data, int cancelOnReadNumber, CancellationTokenSource cts)
            {
                _data = data;
                _cancelOnReadNumber = cancelOnReadNumber;
                _cts = cts;
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                _readCount++;
                if (_readCount >= _cancelOnReadNumber)
                {
                    _cts.Cancel();
                    await Task.Yield();
                    cancellationToken.ThrowIfCancellationRequested();
                }

                int remaining = _data.Length - _pos;
                int toCopy = Math.Min(remaining, Math.Min(buffer.Length, 128));
                _data.AsSpan(_pos, toCopy).CopyTo(buffer.Span);
                _pos += toCopy;
                return toCopy;
            }
        }

        private sealed class CancellingWriteStream : WriteOnlyStream
        {
            private readonly int _cancelOnWriteNumber;
            private readonly CancellationTokenSource _cts;
            private int _writeCount;

            public CancellingWriteStream(int cancelOnWriteNumber, CancellationTokenSource cts)
            {
                _cancelOnWriteNumber = cancelOnWriteNumber;
                _cts = cts;
            }

            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                _writeCount++;
                if (_writeCount >= _cancelOnWriteNumber)
                {
                    _cts.Cancel();
                    await Task.Yield();
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
        }

        private sealed class TrackingStream : MemoryStream
        {
            private int _disposeCount;
            private int _disposeAsyncCount;

            public TrackingStream(byte[] data)
                : base(data, writable: false)
            {
            }

            public int DisposeCount => Volatile.Read(ref _disposeCount);
            public int DisposeAsyncCount => Volatile.Read(ref _disposeAsyncCount);

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    Interlocked.Increment(ref _disposeCount);
                }

                base.Dispose(disposing);
            }

            public override ValueTask DisposeAsync()
            {
                Interlocked.Increment(ref _disposeAsyncCount);
                return ValueTask.CompletedTask;
            }
        }

        private class WriteOnlyStream : Stream
        {
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) { }
        }
    }
}
