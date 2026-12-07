// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Blast.Core;

namespace Blast
{
    /// <summary>
    /// A read-only stream that decompresses PKWare DCL implode data on demand from an
    /// underlying stream.
    /// </summary>
    /// <remarks>
    /// This stream is not thread-safe. Concurrent read or disposal operations on the same
    /// instance are not supported.
    /// </remarks>
    public sealed class BlastDecompressionStream : Stream
    {
        private const int InputBufferSize = 16384;

        private Stream? _stream;
        private readonly bool _leaveOpen;
        private byte[]? _inputBuffer;
        private byte[]? _windowBuffer;
        private int _inputOffset;
        private int _inputCount;
        private bool _inputEndReached;
        private bool _finished;
        private readonly bool _useDbc;
        private DbcHeaderReader _dbc;
        private BlastDecoderCore _core;

        /// <summary>
        /// Initialises a readable decompressing stream over <paramref name="stream"/> using
        /// the default options.
        /// </summary>
        public BlastDecompressionStream(Stream stream, bool leaveOpen = false)
            : this(stream, options: null, leaveOpen)
        {
        }

        /// <summary>
        /// Initialises a readable decompressing stream over <paramref name="stream"/> with
        /// the supplied <paramref name="options"/>.
        /// </summary>
        public BlastDecompressionStream(Stream stream, BlastDecompressOptions? options, bool leaveOpen = false)
        {
            ArgumentNullException.ThrowIfNull(stream);
            if (!stream.CanRead)
            {
                throw new ArgumentException("The base stream is not readable.", nameof(stream));
            }

            BlastDecompressOptions effective = BlastDecompressOptions.ValidateOrDefault(options);
            bool useDbc = effective.InputFormat == BlastInputFormat.DatasusDbc;

            byte[] inputBuffer = ArrayPool<byte>.Shared.Rent(InputBufferSize);
            byte[] windowBuffer;
            try
            {
                windowBuffer = ArrayPool<byte>.Shared.Rent(BlastDecoder.MAX_WIN);
            }
            catch
            {
                ArrayPool<byte>.Shared.Return(inputBuffer, clearArray: false);
                throw;
            }

            _stream = stream;
            _leaveOpen = leaveOpen;
            _inputBuffer = inputBuffer;
            _windowBuffer = windowBuffer;
            _useDbc = useDbc;
            _dbc = useDbc ? DbcHeaderReader.Create() : default;
            _core = BlastDecoderCore.Create(
                window: _windowBuffer,
                multiStream: useDbc ? false : effective.AllowConcatenatedStreams,
                allowMissingEndMarker: effective.AllowMissingEndMarker);
        }

        /// <summary>
        /// Gets a reference to the underlying compressed stream.
        /// </summary>
        public Stream BaseStream
        {
            get
            {
                EnsureNotDisposed();
                return _stream!;
            }
        }

        /// <inheritdoc />
        public override bool CanRead => _stream is not null && _stream.CanRead;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override long Length => throw new NotSupportedException("This operation is not supported.");

        /// <inheritdoc />
        public override long Position
        {
            get => throw new NotSupportedException("This operation is not supported.");
            set => throw new NotSupportedException("This operation is not supported.");
        }

        /// <inheritdoc />
        public override void Flush()
        {
            EnsureNotDisposed();
        }

        /// <inheritdoc />
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            EnsureNotDisposed();
            return cancellationToken.IsCancellationRequested
                ? Task.FromCanceled(cancellationToken)
                : Task.CompletedTask;
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException("This operation is not supported.");

        /// <inheritdoc />
        public override void SetLength(long value) =>
            throw new NotSupportedException("This operation is not supported.");

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException("Writing to a decompression stream is not supported.");

        /// <inheritdoc />
        public override void Write(ReadOnlySpan<byte> buffer) =>
            throw new NotSupportedException("Writing to a decompression stream is not supported.");

        /// <inheritdoc />
        public override void WriteByte(byte value) =>
            throw new NotSupportedException("Writing to a decompression stream is not supported.");

        /// <inheritdoc />
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Writing to a decompression stream is not supported.");

        /// <inheritdoc />
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Writing to a decompression stream is not supported.");

        /// <inheritdoc />
        public override int ReadByte()
        {
            byte b = 0;
            int read = Read(new Span<byte>(ref b));
            return read == 0 ? -1 : b;
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            return Read(buffer.AsSpan(offset, count));
        }

        /// <inheritdoc />
        public override int Read(Span<byte> buffer)
        {
            EnsureNotDisposed();

            if (_finished || buffer.IsEmpty)
            {
                return 0;
            }

            Stream stream = _stream!;
            byte[] inputBuffer = _inputBuffer!;

            while (true)
            {
                if (_inputCount == 0 && !_inputEndReached)
                {
                    _inputOffset = 0;
                    RecordRead(stream.Read(inputBuffer, 0, InputBufferSize));
                }

                DecodeStatus status = DecodeChunk(inputBuffer, buffer, out int written);
                if (TryResolveStep(status, written, out BlastException? error))
                {
                    if (error is not null)
                    {
                        throw error;
                    }

                    return written;
                }

                if (!_inputEndReached)
                {
                    BlastDecoder.CompactInputBuffer(inputBuffer, ref _inputOffset, _inputCount);
                    RecordRead(stream.Read(inputBuffer, _inputCount, InputBufferSize - _inputCount));
                }
            }
        }

        /// <inheritdoc />
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        /// <inheritdoc />
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            EnsureNotDisposed();

            if (cancellationToken.IsCancellationRequested)
            {
                return ValueTask.FromCanceled<int>(cancellationToken);
            }

            if (_finished || buffer.IsEmpty)
            {
                return new ValueTask<int>(0);
            }

            Stream stream = _stream!;
            byte[] inputBuffer = _inputBuffer!;

            // Fast path: decode from already-buffered input or synchronously completing reads
            // without allocating or entering an async state machine.
            if (_inputCount > 0 || _inputEndReached)
            {
                DecodeStatus status = DecodeChunk(inputBuffer, buffer.Span, out int written);
                if (TryResolveStep(status, written, out BlastException? error))
                {
                    return error is not null
                        ? ValueTask.FromException<int>(error)
                        : new ValueTask<int>(written);
                }
            }

            while (true)
            {
                if (!_inputEndReached)
                {
                    BlastDecoder.CompactInputBuffer(inputBuffer, ref _inputOffset, _inputCount);
                    ValueTask<int> readTask = stream.ReadAsync(
                        inputBuffer.AsMemory(_inputCount, InputBufferSize - _inputCount),
                        cancellationToken);

                    if (!readTask.IsCompletedSuccessfully)
                    {
                        return ReadAsyncSlow(readTask, buffer, cancellationToken);
                    }

                    RecordRead(readTask.GetAwaiter().GetResult());
                }

                DecodeStatus status = DecodeChunk(inputBuffer, buffer.Span, out int written);
                if (TryResolveStep(status, written, out BlastException? error))
                {
                    return error is not null
                        ? ValueTask.FromException<int>(error)
                        : new ValueTask<int>(written);
                }
            }
        }

        private async ValueTask<int> ReadAsyncSlow(
            ValueTask<int> pendingRead,
            Memory<byte> buffer,
            CancellationToken cancellationToken)
        {
            Stream stream = _stream!;
            byte[] inputBuffer = _inputBuffer!;

            RecordRead(await pendingRead.ConfigureAwait(false));

            while (true)
            {
                DecodeStatus status = DecodeChunk(inputBuffer, buffer.Span, out int written);
                if (TryResolveStep(status, written, out BlastException? error))
                {
                    if (error is not null)
                    {
                        throw error;
                    }

                    return written;
                }

                if (!_inputEndReached)
                {
                    BlastDecoder.CompactInputBuffer(inputBuffer, ref _inputOffset, _inputCount);
                    int bytesRead = await stream
                        .ReadAsync(inputBuffer.AsMemory(_inputCount, InputBufferSize - _inputCount), cancellationToken)
                        .ConfigureAwait(false);
                    RecordRead(bytesRead);
                }
            }
        }

        private DecodeStatus DecodeChunk(byte[] inputBuffer, Span<byte> destination, out int written)
        {
            DecodeStatus status = _useDbc
                ? _dbc.Decode(
                    ref _core,
                    inputBuffer.AsSpan(_inputOffset, _inputCount),
                    destination,
                    out int consumed,
                    out written,
                    _inputEndReached)
                : _core.Decode(
                    inputBuffer.AsSpan(_inputOffset, _inputCount),
                    destination,
                    out consumed,
                    out written,
                    _inputEndReached);

            _inputOffset += consumed;
            _inputCount -= consumed;
            return status;
        }

        private bool TryResolveStep(DecodeStatus status, int written, out BlastException? error)
        {
            switch (status)
            {
                case DecodeStatus.Done:
                    _finished = true;
                    error = null;
                    return true;

                case DecodeStatus.OutputFull:
                    error = null;
                    return true;

                case DecodeStatus.NeedMoreInput:
                    error = null;
                    return written > 0;

                case DecodeStatus.InvalidData:
                default:
                    error = _useDbc
                        ? _dbc.CreateException(_core.ErrorReason)
                        : BlastDecoder.CreateException(_core.ErrorReason);
                    return true;
            }
        }

        private void RecordRead(int bytesRead)
        {
            if (bytesRead == 0)
            {
                _inputEndReached = true;
            }
            else
            {
                _inputCount += bytesRead;
            }
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            try
            {
                if (disposing)
                {
                    Stream? stream = Interlocked.Exchange(ref _stream, null);
                    if (stream is not null && !_leaveOpen)
                    {
                        stream.Dispose();
                    }
                }
            }
            finally
            {
                ReleaseResources();
                base.Dispose(disposing);
            }
        }

        /// <inheritdoc />
        public override ValueTask DisposeAsync()
        {
            Stream? stream = Interlocked.Exchange(ref _stream, null);
            if (stream is not null && !_leaveOpen)
            {
                return DisposeAsyncCore(stream);
            }

            ReleaseResources();
            GC.SuppressFinalize(this);
            return ValueTask.CompletedTask;
        }

        private async ValueTask DisposeAsyncCore(Stream stream)
        {
            try
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                ReleaseResources();
                GC.SuppressFinalize(this);
            }
        }

        private void ReleaseResources()
        {
            Interlocked.Exchange(ref _stream, null);
            _core.Dispose();

            byte[]? windowBuffer = Interlocked.Exchange(ref _windowBuffer, null);
            if (windowBuffer is not null)
            {
                ArrayPool<byte>.Shared.Return(windowBuffer, clearArray: false);
            }

            byte[]? inputBuffer = Interlocked.Exchange(ref _inputBuffer, null);
            if (inputBuffer is not null)
            {
                ArrayPool<byte>.Shared.Return(inputBuffer, clearArray: false);
            }
        }

        private void EnsureNotDisposed()
        {
            ObjectDisposedException.ThrowIf(_stream is null, this);
        }
    }
}
