// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Blast
{
    /// <summary>
    /// A write-only stream that compresses written bytes into a PKWare DCL implode stream
    /// and writes the end-of-stream marker when disposed.
    /// </summary>
    /// <remarks>
    /// This stream is not thread-safe. Concurrent write, flush or disposal operations on the
    /// same instance are not supported.
    /// </remarks>
    public sealed class BlastCompressionStream : Stream
    {
        private const int OutputBufferSize = 16384;

        private Stream? _stream;
        private readonly bool _leaveOpen;
        private byte[]? _outputBuffer;
        private BlastEncoderCore _core;
        private bool _finalised;

        /// <summary>
        /// Initialises a writable compressing stream over <paramref name="stream"/> using the
        /// default compression options (binary literals, 4,096-byte dictionary).
        /// </summary>
        public BlastCompressionStream(Stream stream, bool leaveOpen = false)
            : this(stream, options: null, leaveOpen)
        {
        }

        /// <summary>
        /// Initialises a writable compressing stream over <paramref name="stream"/> with the
        /// supplied <paramref name="options"/>.
        /// </summary>
        public BlastCompressionStream(Stream stream, BlastCompressOptions? options, bool leaveOpen = false)
        {
            ArgumentNullException.ThrowIfNull(stream);
            if (!stream.CanWrite)
            {
                throw new ArgumentException("The base stream is not writable.", nameof(stream));
            }

            BlastCompressOptions effective = options ?? BlastCompressOptions.Default;
            BlastCompressOptions.Validate(effective);

            _stream = stream;
            _leaveOpen = leaveOpen;
            _outputBuffer = ArrayPool<byte>.Shared.Rent(OutputBufferSize);
            _core = BlastEncoderCore.Create(effective.LiteralMode, effective.DictionarySize);
        }

        /// <summary>
        /// Gets a reference to the underlying destination stream.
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
        public override bool CanRead => false;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => _stream is not null && _stream.CanWrite;

        /// <inheritdoc />
        public override long Length => throw new NotSupportedException("This operation is not supported.");

        /// <inheritdoc />
        public override long Position
        {
            get => throw new NotSupportedException("This operation is not supported.");
            set => throw new NotSupportedException("This operation is not supported.");
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException("This operation is not supported.");

        /// <inheritdoc />
        public override void SetLength(long value) =>
            throw new NotSupportedException("This operation is not supported.");

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException("Reading from a compression stream is not supported.");

        /// <inheritdoc />
        public override int Read(Span<byte> buffer) =>
            throw new NotSupportedException("Reading from a compression stream is not supported.");

        /// <inheritdoc />
        public override int ReadByte() =>
            throw new NotSupportedException("Reading from a compression stream is not supported.");

        /// <inheritdoc />
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Reading from a compression stream is not supported.");

        /// <inheritdoc />
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Reading from a compression stream is not supported.");

        /// <inheritdoc />
        public override void WriteByte(byte value)
        {
            Write(new ReadOnlySpan<byte>(in value));
        }

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            Write(buffer.AsSpan(offset, count));
        }

        /// <inheritdoc />
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            EnsureNotDisposed();

            if (buffer.IsEmpty)
            {
                return;
            }

            Stream stream = _stream!;
            byte[] outputBuffer = _outputBuffer!;
            int offset = 0;

            while (offset < buffer.Length)
            {
                OperationStatus status = _core.Encode(
                    buffer.Slice(offset),
                    outputBuffer.AsSpan(0, OutputBufferSize),
                    out int consumed,
                    out int written,
                    isFinalBlock: false);

                offset += consumed;

                if (written > 0)
                {
                    stream.Write(outputBuffer, 0, written);
                }

                if (status == OperationStatus.NeedMoreData || status == OperationStatus.Done)
                {
                    break;
                }
            }
        }

        /// <inheritdoc />
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        /// <inheritdoc />
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            EnsureNotDisposed();

            if (cancellationToken.IsCancellationRequested)
            {
                return ValueTask.FromCanceled(cancellationToken);
            }

            if (buffer.IsEmpty)
            {
                return ValueTask.CompletedTask;
            }

            Stream stream = _stream!;
            byte[] outputBuffer = _outputBuffer!;
            int offset = 0;

            // Fast path: encode and write synchronously while underlying WriteAsync completes synchronously.
            while (offset < buffer.Length)
            {
                OperationStatus status = _core.Encode(
                    buffer.Span.Slice(offset),
                    outputBuffer.AsSpan(0, OutputBufferSize),
                    out int consumed,
                    out int written,
                    isFinalBlock: false);

                offset += consumed;

                if (written > 0)
                {
                    ValueTask writeTask = stream.WriteAsync(
                        outputBuffer.AsMemory(0, written),
                        cancellationToken);

                    if (!writeTask.IsCompletedSuccessfully)
                    {
                        return WriteAsyncSlow(writeTask, buffer, offset, status, cancellationToken);
                    }

                    writeTask.GetAwaiter().GetResult();
                }

                if (status == OperationStatus.NeedMoreData || status == OperationStatus.Done)
                {
                    break;
                }
            }

            return ValueTask.CompletedTask;
        }

        private async ValueTask WriteAsyncSlow(
            ValueTask pendingWrite,
            ReadOnlyMemory<byte> buffer,
            int offset,
            OperationStatus lastStatus,
            CancellationToken cancellationToken)
        {
            await pendingWrite.ConfigureAwait(false);

            if (lastStatus == OperationStatus.NeedMoreData || lastStatus == OperationStatus.Done)
            {
                return;
            }

            Stream stream = _stream!;
            byte[] outputBuffer = _outputBuffer!;

            while (offset < buffer.Length)
            {
                OperationStatus status = _core.Encode(
                    buffer.Span.Slice(offset),
                    outputBuffer.AsSpan(0, OutputBufferSize),
                    out int consumed,
                    out int written,
                    isFinalBlock: false);

                offset += consumed;

                if (written > 0)
                {
                    await stream
                        .WriteAsync(outputBuffer.AsMemory(0, written), cancellationToken)
                        .ConfigureAwait(false);
                }

                if (status == OperationStatus.NeedMoreData || status == OperationStatus.Done)
                {
                    break;
                }
            }
        }

        /// <summary>
        /// Flushes the underlying destination stream.
        /// </summary>
        /// <remarks>
        /// The PKWare DCL implode format defines no sync-flush or block-boundary marker;
        /// buffered lookahead bytes and partial bits remain inside the encoder until
        /// subsequent writes advance past the lookahead window or the stream is disposed.
        /// </remarks>
        public override void Flush()
        {
            EnsureNotDisposed();
            _stream!.Flush();
        }

        /// <summary>
        /// Asynchronously flushes the underlying destination stream.
        /// </summary>
        /// <remarks>
        /// The PKWare DCL implode format defines no sync-flush or block-boundary marker;
        /// buffered lookahead bytes and partial bits remain inside the encoder until
        /// subsequent writes advance past the lookahead window or the stream is disposed.
        /// </remarks>
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            EnsureNotDisposed();
            return _stream!.FlushAsync(cancellationToken);
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            try
            {
                if (disposing)
                {
                    Stream? stream = Interlocked.Exchange(ref _stream, null);
                    if (stream is not null)
                    {
                        try
                        {
                            FinaliseSync(stream);
                        }
                        finally
                        {
                            if (!_leaveOpen)
                            {
                                stream.Dispose();
                            }
                        }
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
            if (stream is not null)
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
                try
                {
                    await FinaliseAsync(stream).ConfigureAwait(false);
                }
                finally
                {
                    if (!_leaveOpen)
                    {
                        await stream.DisposeAsync().ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                ReleaseResources();
                GC.SuppressFinalize(this);
            }
        }

        private void FinaliseSync(Stream stream)
        {
            if (_finalised)
            {
                return;
            }

            _finalised = true;
            byte[] outputBuffer = _outputBuffer!;

            while (true)
            {
                OperationStatus status = _core.Encode(
                    ReadOnlySpan<byte>.Empty,
                    outputBuffer.AsSpan(0, OutputBufferSize),
                    out _,
                    out int written,
                    isFinalBlock: true);

                if (written > 0)
                {
                    stream.Write(outputBuffer, 0, written);
                }

                if (status == OperationStatus.Done)
                {
                    return;
                }
            }
        }

        private async ValueTask FinaliseAsync(Stream stream)
        {
            if (_finalised)
            {
                return;
            }

            _finalised = true;
            byte[] outputBuffer = _outputBuffer!;

            while (true)
            {
                OperationStatus status = _core.Encode(
                    ReadOnlySpan<byte>.Empty,
                    outputBuffer.AsSpan(0, OutputBufferSize),
                    out _,
                    out int written,
                    isFinalBlock: true);

                if (written > 0)
                {
                    await stream
                        .WriteAsync(outputBuffer.AsMemory(0, written))
                        .ConfigureAwait(false);
                }

                if (status == OperationStatus.Done)
                {
                    return;
                }
            }
        }

        private void ReleaseResources()
        {
            Interlocked.Exchange(ref _stream, null);
            _core.Dispose();

            byte[]? outputBuffer = Interlocked.Exchange(ref _outputBuffer, null);
            if (outputBuffer is not null)
            {
                ArrayPool<byte>.Shared.Return(outputBuffer, clearArray: false);
            }
        }

        private void EnsureNotDisposed()
        {
            ObjectDisposedException.ThrowIf(_stream is null, this);
        }
    }
}
