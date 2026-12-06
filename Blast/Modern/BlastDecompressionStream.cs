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

            BlastDecompressOptions effective = options ?? BlastDecompressOptions.Default;

            _stream = stream;
            _leaveOpen = leaveOpen;
            _inputBuffer = ArrayPool<byte>.Shared.Rent(InputBufferSize);
            _windowBuffer = ArrayPool<byte>.Shared.Rent(BlastDecoder.MAX_WIN);
            _core = BlastDecoderCore.Create(
                window: _windowBuffer,
                multiStream: effective.AllowConcatenatedStreams,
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
            int totalWritten = 0;

            while (totalWritten < buffer.Length)
            {
                if (_inputCount == 0 && !_inputEndReached)
                {
                    _inputOffset = 0;
                    _inputCount = stream.Read(inputBuffer, 0, InputBufferSize);
                    if (_inputCount == 0)
                    {
                        _inputEndReached = true;
                    }
                }

                DecodeStatus status = _core.Decode(
                    inputBuffer.AsSpan(_inputOffset, _inputCount),
                    buffer.Slice(totalWritten),
                    out int consumed,
                    out int written,
                    _inputEndReached);

                _inputOffset += consumed;
                _inputCount -= consumed;
                totalWritten += written;

                switch (status)
                {
                    case DecodeStatus.Done:
                        _finished = true;
                        return totalWritten;

                    case DecodeStatus.OutputFull:
                        return totalWritten;

                    case DecodeStatus.NeedMoreInput:
                        if (totalWritten > 0)
                        {
                            return totalWritten;
                        }

                        CompactInputBuffer(inputBuffer);
                        int bytesRead = stream.Read(inputBuffer, _inputCount, InputBufferSize - _inputCount);
                        if (bytesRead == 0)
                        {
                            _inputEndReached = true;
                        }
                        else
                        {
                            _inputCount += bytesRead;
                        }

                        continue;

                    case DecodeStatus.InvalidData:
                        throw BlastDecoder.CreateException(_core.ErrorReason);
                }
            }

            return totalWritten;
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

            // Fast path: when input bytes are already buffered (or EOF was already observed),
            // decode synchronously without allocating or entering an async state machine.
            if (_inputCount > 0 || _inputEndReached)
            {
                byte[] inputBuffer = _inputBuffer!;
                DecodeStatus status = _core.Decode(
                    inputBuffer.AsSpan(_inputOffset, _inputCount),
                    buffer.Span,
                    out int consumed,
                    out int written,
                    _inputEndReached);

                _inputOffset += consumed;
                _inputCount -= consumed;

                switch (status)
                {
                    case DecodeStatus.Done:
                        _finished = true;
                        return new ValueTask<int>(written);

                    case DecodeStatus.OutputFull:
                        return new ValueTask<int>(written);

                    case DecodeStatus.NeedMoreInput:
                        if (written > 0)
                        {
                            return new ValueTask<int>(written);
                        }

                        // Buffered bytes were insufficient to produce even one byte; refill asynchronously.
                        break;

                    case DecodeStatus.InvalidData:
                        return ValueTask.FromException<int>(BlastDecoder.CreateException(_core.ErrorReason));
                }
            }

            return ReadAsyncWithRefill(buffer, cancellationToken);
        }

        private ValueTask<int> ReadAsyncWithRefill(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            Stream stream = _stream!;
            byte[] inputBuffer = _inputBuffer!;
            int totalWritten = 0;

            while (totalWritten < buffer.Length)
            {
                if (!_inputEndReached)
                {
                    CompactInputBuffer(inputBuffer);
                    ValueTask<int> readTask = stream.ReadAsync(
                        inputBuffer.AsMemory(_inputCount, InputBufferSize - _inputCount),
                        cancellationToken);

                    if (!readTask.IsCompletedSuccessfully)
                    {
                        return ReadAsyncSlow(readTask, buffer, totalWritten, cancellationToken);
                    }

                    int bytesRead = readTask.GetAwaiter().GetResult();
                    if (bytesRead == 0)
                    {
                        _inputEndReached = true;
                    }
                    else
                    {
                        _inputCount += bytesRead;
                    }
                }

                DecodeStatus status = _core.Decode(
                    inputBuffer.AsSpan(_inputOffset, _inputCount),
                    buffer.Span.Slice(totalWritten),
                    out int consumed,
                    out int written,
                    _inputEndReached);

                _inputOffset += consumed;
                _inputCount -= consumed;
                totalWritten += written;

                switch (status)
                {
                    case DecodeStatus.Done:
                        _finished = true;
                        return new ValueTask<int>(totalWritten);

                    case DecodeStatus.OutputFull:
                        return new ValueTask<int>(totalWritten);

                    case DecodeStatus.NeedMoreInput:
                        if (totalWritten > 0)
                        {
                            return new ValueTask<int>(totalWritten);
                        }

                        continue;

                    case DecodeStatus.InvalidData:
                        return ValueTask.FromException<int>(BlastDecoder.CreateException(_core.ErrorReason));
                }
            }

            return new ValueTask<int>(totalWritten);
        }

        private async ValueTask<int> ReadAsyncSlow(
            ValueTask<int> pendingRead,
            Memory<byte> buffer,
            int totalWritten,
            CancellationToken cancellationToken)
        {
            Stream stream = _stream!;
            byte[] inputBuffer = _inputBuffer!;

            int bytesRead = await pendingRead.ConfigureAwait(false);
            if (bytesRead == 0)
            {
                _inputEndReached = true;
            }
            else
            {
                _inputCount += bytesRead;
            }

            while (totalWritten < buffer.Length)
            {
                DecodeStatus status = _core.Decode(
                    inputBuffer.AsSpan(_inputOffset, _inputCount),
                    buffer.Span.Slice(totalWritten),
                    out int consumed,
                    out int written,
                    _inputEndReached);

                _inputOffset += consumed;
                _inputCount -= consumed;
                totalWritten += written;

                switch (status)
                {
                    case DecodeStatus.Done:
                        _finished = true;
                        return totalWritten;

                    case DecodeStatus.OutputFull:
                        return totalWritten;

                    case DecodeStatus.NeedMoreInput:
                        if (totalWritten > 0)
                        {
                            return totalWritten;
                        }

                        if (!_inputEndReached)
                        {
                            CompactInputBuffer(inputBuffer);
                            bytesRead = await stream
                                .ReadAsync(inputBuffer.AsMemory(_inputCount, InputBufferSize - _inputCount), cancellationToken)
                                .ConfigureAwait(false);
                            if (bytesRead == 0)
                            {
                                _inputEndReached = true;
                            }
                            else
                            {
                                _inputCount += bytesRead;
                            }
                        }

                        continue;

                    case DecodeStatus.InvalidData:
                        throw BlastDecoder.CreateException(_core.ErrorReason);
                }
            }

            return totalWritten;
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            try
            {
                if (disposing && _stream is not null && !_leaveOpen)
                {
                    _stream.Dispose();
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
            Stream? stream = _stream;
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
            _stream = null;
            _core.Dispose();

            byte[]? windowBuffer = _windowBuffer;
            if (windowBuffer is not null)
            {
                _windowBuffer = null;
                ArrayPool<byte>.Shared.Return(windowBuffer, clearArray: false);
            }

            byte[]? inputBuffer = _inputBuffer;
            if (inputBuffer is not null)
            {
                _inputBuffer = null;
                ArrayPool<byte>.Shared.Return(inputBuffer, clearArray: false);
            }
        }

        private void CompactInputBuffer(byte[] inputBuffer)
        {
            if (_inputCount > 0 && _inputOffset > 0)
            {
                Buffer.BlockCopy(inputBuffer, _inputOffset, inputBuffer, 0, _inputCount);
                _inputOffset = 0;
            }
            else if (_inputCount == 0)
            {
                _inputOffset = 0;
            }
        }

        private void EnsureNotDisposed()
        {
            ObjectDisposedException.ThrowIf(_stream is null, this);
        }
    }
}
