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

        public static IEnumerable<object[]> CorpusCases()
        {
            return Manifest.Value.Entries.Select(entry => new object[] { entry.Id });
        }

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void blast_codec_decompress_array_matches_corpus(string caseId)
        {
            var (compressed, expected, expectedError) = LoadCase(caseId);

            if (expectedError is not null)
            {
                var ex = Should.Throw<BlastException>(() => BlastCodec.Decompress(compressed));
                ex.Message.ShouldBe(expectedError);
            }
            else
            {
                byte[] actual = BlastCodec.Decompress(compressed);
                AssertBytesEqual(expected!, actual, caseId);
            }
        }

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void blast_codec_try_decompress_matches_corpus(string caseId)
        {
            var (compressed, expected, expectedError) = LoadCase(caseId);

            if (expectedError is not null)
            {
                byte[] dest = new byte[65536];
                var ex = Should.Throw<BlastException>(() => BlastCodec.TryDecompress(compressed, dest, out _));
                ex.Message.ShouldBe(expectedError);
            }
            else
            {
                byte[] dest = new byte[expected!.Length];
                bool ok = BlastCodec.TryDecompress(compressed, dest, out int bytesWritten);
                ok.ShouldBeTrue($"TryDecompress should succeed with exact-sized buffer for '{caseId}'");
                bytesWritten.ShouldBe(expected.Length);
                AssertBytesEqual(expected, dest, caseId);

                if (expected.Length > 0)
                {
                    byte[] tooSmall = new byte[expected.Length - 1];
                    bool smallOk = BlastCodec.TryDecompress(compressed, tooSmall, out int smallWritten);
                    smallOk.ShouldBeFalse($"TryDecompress should return false when destination is 1 byte short for '{caseId}'");
                    smallWritten.ShouldBe(0);
                }
            }
        }

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void blast_codec_operation_status_matches_corpus(string caseId)
        {
            var (compressed, expected, expectedError) = LoadCase(caseId);

            if (expectedError is not null)
            {
                byte[] dest = new byte[65536];
                OperationStatus status = BlastCodec.Decompress(compressed, dest, out _, out _);
                status.ShouldBe(OperationStatus.InvalidData);
            }
            else
            {
                byte[] dest = new byte[expected!.Length];
                OperationStatus status = BlastCodec.Decompress(compressed, dest, out int consumed, out int written);
                status.ShouldBe(OperationStatus.Done);
                consumed.ShouldBe(compressed.Length);
                written.ShouldBe(expected.Length);
                AssertBytesEqual(expected, dest, caseId);

                if (expected.Length > 0)
                {
                    byte[] tooSmall = new byte[expected.Length - 1];
                    OperationStatus smallStatus = BlastCodec.Decompress(compressed, tooSmall, out _, out int partialWritten);
                    smallStatus.ShouldBe(OperationStatus.DestinationTooSmall);
                    partialWritten.ShouldBeLessThanOrEqualTo(tooSmall.Length);
                }
            }
        }

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public async Task blast_decoder_decompress_async_matches_corpus(string caseId)
        {
            var (compressed, expected, expectedError) = LoadCase(caseId);

            if (expectedError is not null)
            {
                using var input = new MemoryStream(compressed, writable: false);
                using var output = new MemoryStream();
                var ex = await Should.ThrowAsync<BlastException>(async () =>
                    await new BlastDecoder(input, output).DecompressAsync());
                ex.Message.ShouldBe(expectedError);
            }
            else
            {
                using var input = new MemoryStream(compressed, writable: false);
                using var output = new MemoryStream();
                await new BlastDecoder(input, output).DecompressAsync();
                AssertBytesEqual(expected!, output.ToArray(), caseId);
            }
        }

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public void blast_decompression_stream_sync_matches_corpus(string caseId)
        {
            var (compressed, expected, expectedError) = LoadCase(caseId);

            if (expectedError is not null)
            {
                using var source = new MemoryStream(compressed, writable: false);
                using var stream = new BlastDecompressionStream(source);
                var ex = Should.Throw<BlastException>(() => ReadAllSync(stream, chunkSize: 4096));
                ex.Message.ShouldBe(expectedError);
            }
            else
            {
                using var source = new MemoryStream(compressed, writable: false);
                using var stream = new BlastDecompressionStream(source);
                byte[] actual = ReadAllSync(stream, chunkSize: 4096);
                AssertBytesEqual(expected!, actual, caseId);
            }
        }

        [Theory]
        [MemberData(nameof(CorpusCases))]
        public async Task blast_decompression_stream_async_matches_corpus(string caseId)
        {
            var (compressed, expected, expectedError) = LoadCase(caseId);

            if (expectedError is not null)
            {
                using var source = new MemoryStream(compressed, writable: false);
                await using var stream = new BlastDecompressionStream(source);
                var ex = await Should.ThrowAsync<BlastException>(async () =>
                    await ReadAllAsync(stream, chunkSize: 4096));
                ex.Message.ShouldBe(expectedError);
            }
            else
            {
                using var source = new MemoryStream(compressed, writable: false);
                await using var stream = new BlastDecompressionStream(source);
                byte[] actual = await ReadAllAsync(stream, chunkSize: 4096);
                AssertBytesEqual(expected!, actual, caseId);
            }
        }

        [Theory]
        [InlineData(1)]
        [InlineData(7)]
        [InlineData(13)]
        [InlineData(257)]
        [InlineData(4093)]
        [InlineData(65536)]
        public void blast_decompression_stream_sync_handles_varied_read_buffer_sizes(int readBufferSize)
        {
            string[] representativeCases =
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

            foreach (string caseId in representativeCases)
            {
                var (compressed, expected, _) = LoadCase(caseId);

                // Also throttle underlying source reads on smaller buffers to exercise refill loops.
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
            string[] representativeCases =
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

            foreach (string caseId in representativeCases)
            {
                var (compressed, expected, _) = LoadCase(caseId);

                // Exercise truly asynchronous (yielding) underlying stream completions as well.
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

            // ReadByte() across the whole stream.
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

            // Read(byte[], offset, count) with non-zero offset.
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
        public void blast_decompression_stream_zero_length_read_returns_zero()
        {
            var (compressed, expected, _) = LoadCase("single-byte.binary-4096");
            using var source = new MemoryStream(compressed, writable: false);
            using var stream = new BlastDecompressionStream(source);

            stream.Read(Span<byte>.Empty).ShouldBe(0);
            stream.Read(new byte[4], 0, 0).ShouldBe(0);

            byte[] buf = new byte[4];
            stream.Read(buf).ShouldBe(expected!.Length);
            buf[0].ShouldBe(expected[0]);
            stream.Read(buf).ShouldBe(0);
        }

        [Fact]
        public async Task blast_decompression_stream_zero_length_read_async_returns_zero()
        {
            var (compressed, expected, _) = LoadCase("single-byte.binary-4096");
            using var source = new MemoryStream(compressed, writable: false);
            await using var stream = new BlastDecompressionStream(source);

            (await stream.ReadAsync(Memory<byte>.Empty)).ShouldBe(0);

            byte[] buf = new byte[4];
            (await stream.ReadAsync(buf)).ShouldBe(expected!.Length);
            buf[0].ShouldBe(expected[0]);
            (await stream.ReadAsync(buf)).ShouldBe(0);
        }

        [Fact]
        public void blast_decompression_stream_options_control_concatenation_and_end_marker()
        {
            // Concatenated streams: stop after first stream when AllowConcatenatedStreams is false.
            byte[] streamA = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };
            byte[] streamB = { 0x00, 0x04, 0x82, 0x00 };
            byte[] combined = streamA.Concat(streamB).ToArray();

            var singleStreamOptions = new BlastDecompressOptions { AllowConcatenatedStreams = false };

            BlastCodec.Decompress(combined, singleStreamOptions)
                .ShouldBe(Encoding.ASCII.GetBytes("AIAIAIAIAIAIA"));

            byte[] dest = new byte[32];
            BlastCodec.TryDecompress(combined, dest, out int written, singleStreamOptions).ShouldBeTrue();
            Encoding.ASCII.GetString(dest, 0, written).ShouldBe("AIAIAIAIAIAIA");

            BlastCodec.Decompress(combined, dest, out int consumed, out written, singleStreamOptions)
                .ShouldBe(OperationStatus.Done);
            consumed.ShouldBe(streamA.Length);
            written.ShouldBe(13);

            using (var source = new MemoryStream(combined, writable: false))
            using (var stream = new BlastDecompressionStream(source, singleStreamOptions))
            {
                ReadAllSync(stream, 64).ShouldBe(Encoding.ASCII.GetBytes("AIAIAIAIAIAIA"));
            }

            using (var input = new MemoryStream(combined, writable: false))
            using (var output = new MemoryStream())
            {
                new BlastDecoder(input, output, singleStreamOptions).Decompress();
                output.ToArray().ShouldBe(Encoding.ASCII.GetBytes("AIAIAIAIAIAIA"));
            }

            // Missing end marker rejected when AllowMissingEndMarker is false.
            var strictOptions = new BlastDecompressOptions { AllowMissingEndMarker = false };
            Should.Throw<BlastException>(() => BlastCodec.Decompress(streamB, strictOptions))
                .Message.ShouldBe(BlastException.OutOfInputMessage);
            Should.Throw<BlastException>(() => BlastCodec.TryDecompress(streamB, dest, out _, strictOptions))
                .Message.ShouldBe(BlastException.OutOfInputMessage);
            BlastCodec.Decompress(streamB, dest, out _, out _, strictOptions)
                .ShouldBe(OperationStatus.InvalidData);

            using (var source = new MemoryStream(streamB, writable: false))
            using (var stream = new BlastDecompressionStream(source, strictOptions))
            {
                Should.Throw<BlastException>(() => ReadAllSync(stream, 64))
                    .Message.ShouldBe(BlastException.OutOfInputMessage);
            }

            using (var input = new MemoryStream(streamB, writable: false))
            using (var output = new MemoryStream())
            {
                Should.Throw<BlastException>(() => new BlastDecoder(input, output, strictOptions).Decompress())
                    .Message.ShouldBe(BlastException.OutOfInputMessage);
            }
        }

        [Fact]
        public async Task blast_decoder_decompress_async_honours_options()
        {
            byte[] streamA = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };
            byte[] streamB = { 0x00, 0x04, 0x82, 0x00 };
            byte[] combined = streamA.Concat(streamB).ToArray();

            using (var input = new MemoryStream(combined, writable: false))
            using (var output = new MemoryStream())
            {
                var options = new BlastDecompressOptions { AllowConcatenatedStreams = false };
                await new BlastDecoder(input, output, options).DecompressAsync();
                output.ToArray().ShouldBe(Encoding.ASCII.GetBytes("AIAIAIAIAIAIA"));
            }

            using (var input = new MemoryStream(streamB, writable: false))
            using (var output = new MemoryStream())
            {
                var options = new BlastDecompressOptions { AllowMissingEndMarker = false };
                var ex = await Should.ThrowAsync<BlastException>(async () =>
                    await new BlastDecoder(input, output, options).DecompressAsync());
                ex.Message.ShouldBe(BlastException.OutOfInputMessage);
            }
        }

        [Fact]
        public async Task cancellation_in_decompress_async_throws_operation_canceled_and_releases_buffers()
        {
            // Pre-cancelled token.
            var (compressed, _, _) = LoadCase("lorem-medium.binary-4096");
            using (var preCts = new CancellationTokenSource())
            {
                preCts.Cancel();
                using var input = new MemoryStream(compressed, writable: false);
                using var output = new MemoryStream();
                await Should.ThrowAsync<OperationCanceledException>(async () =>
                    await new BlastDecoder(input, output).DecompressAsync(preCts.Token));
            }

            // Mid-stream cancellation during underlying ReadAsync.
            using (var cts = new CancellationTokenSource())
            {
                using var input = new CancellingReadStream(compressed, cancelOnReadNumber: 2, cts);
                using var output = new MemoryStream();
                await Should.ThrowAsync<OperationCanceledException>(async () =>
                    await new BlastDecoder(input, output).DecompressAsync(cts.Token));
            }

            // Mid-stream cancellation during underlying WriteAsync.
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

            // Pre-cancelled token on Memory<byte> overload and byte[] overload.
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

            // Mid-stream cancellation while underlying stream awaits data; DisposeAsync still returns buffers cleanly.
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

            trackedClosedSync.Disposed.ShouldBeTrue();

            // leaveOpen: true keeps underlying stream open on Dispose.
            var trackedOpenSync = new TrackingStream(compressed);
            var streamLeaveOpen = new BlastDecompressionStream(trackedOpenSync, leaveOpen: true);
            streamLeaveOpen.Dispose();
            streamLeaveOpen.Dispose(); // Idempotent double-dispose.
            trackedOpenSync.Disposed.ShouldBeFalse();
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

            // leaveOpen: false calls DisposeAsync on underlying stream when DisposeAsync is invoked.
            var trackedClosedAsync = new TrackingStream(compressed);
            await using (var asyncStream = new BlastDecompressionStream(trackedClosedAsync, leaveOpen: false))
            {
                byte[] buf = new byte[4];
                (await asyncStream.ReadAsync(buf)).ShouldBe(1);
            }

            trackedClosedAsync.DisposedAsync.ShouldBeTrue();

            // leaveOpen: true leaves underlying stream open on DisposeAsync.
            var trackedOpenAsync = new TrackingStream(compressed);
            var asyncLeaveOpen = new BlastDecompressionStream(trackedOpenAsync, leaveOpen: true);
            await asyncLeaveOpen.DisposeAsync();
            await asyncLeaveOpen.DisposeAsync(); // Idempotent double-DisposeAsync.
            trackedOpenAsync.Disposed.ShouldBeFalse();
            trackedOpenAsync.DisposedAsync.ShouldBeFalse();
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

            // Flush / FlushAsync are no-ops while open.
            stream.Flush();
            await stream.FlushAsync(CancellationToken.None);

            // Buffer argument validation.
            Should.Throw<ArgumentNullException>(() => stream.Read(null!, 0, 0));
            Should.Throw<ArgumentOutOfRangeException>(() => stream.Read(new byte[4], -1, 1));
            Should.Throw<ArgumentOutOfRangeException>(() => stream.Read(new byte[4], 0, 5));
            Should.Throw<ArgumentNullException>(() => stream.ReadAsync(null!, 0, 0, CancellationToken.None));
            Should.Throw<ArgumentOutOfRangeException>(() => stream.ReadAsync(new byte[4], -1, 1, CancellationToken.None));
            Should.Throw<ArgumentOutOfRangeException>(() => stream.ReadAsync(new byte[4], 0, 5, CancellationToken.None));
        }

        [Fact]
        public void blast_codec_try_decompress_distinguishes_too_small_from_invalid_data()
        {
            // Invalid data must throw BlastException even when destination is empty.
            byte[] badHeader = { 0x02, 0x04 };
            Should.Throw<BlastException>(() => BlastCodec.TryDecompress(badHeader, Span<byte>.Empty, out _))
                .Message.ShouldBe(BlastException.LiteralFlagMessage);

            // Empty compressed output succeeds into an empty destination span.
            byte[] emptyStream = { 0x00, 0x04, 0x01, 0xff };
            BlastCodec.TryDecompress(emptyStream, Span<byte>.Empty, out int emptyWritten).ShouldBeTrue();
            emptyWritten.ShouldBe(0);

            // Valid non-empty input with empty destination returns false without throwing.
            byte[] oneByte = { 0x00, 0x04, 0x82, 0x00 };
            BlastCodec.TryDecompress(oneByte, Span<byte>.Empty, out int smallWritten).ShouldBeFalse();
            smallWritten.ShouldBe(0);
        }

        [Fact]
        public async Task blast_decompression_stream_handles_output_larger_than_buffer_with_buffered_input()
        {
            // run-100k compresses to ~250 bytes: entire compressed input fits in one refill,
            // exercising the zero-allocation synchronous ReadAsync fast path across many calls.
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

        private sealed class ChunkedReadStream : Stream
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

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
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

        private sealed class CancellingReadStream : Stream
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

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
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

        private sealed class CancellingWriteStream : Stream
        {
            private readonly int _cancelOnWriteNumber;
            private readonly CancellationTokenSource _cts;
            private int _writeCount;

            public CancellingWriteStream(int cancelOnWriteNumber, CancellationTokenSource cts)
            {
                _cancelOnWriteNumber = cancelOnWriteNumber;
                _cts = cts;
            }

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
            public TrackingStream(byte[] data)
                : base(data, writable: false)
            {
            }

            public bool Disposed { get; private set; }
            public bool DisposedAsync { get; private set; }

            protected override void Dispose(bool disposing)
            {
                Disposed = true;
                base.Dispose(disposing);
            }

            public override ValueTask DisposeAsync()
            {
                DisposedAsync = true;
                return base.DisposeAsync();
            }
        }

        private sealed class WriteOnlyStream : Stream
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
