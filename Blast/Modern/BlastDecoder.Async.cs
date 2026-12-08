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
    public partial class BlastDecoder
    {
        /// <summary>
        /// Initialises a decoder that reads PKWare DCL implode data from
        /// <paramref name="inputStream"/> and writes decompressed bytes to
        /// <paramref name="outputStream"/> using the supplied <paramref name="options"/>.
        /// </summary>
        public BlastDecoder(Stream inputStream, Stream outputStream, BlastDecompressOptions? options)
        {
            ArgumentNullException.ThrowIfNull(inputStream);
            ArgumentNullException.ThrowIfNull(outputStream);

            BlastDecompressOptions effective = BlastDecompressOptions.ValidateOrDefault(options);

            _inputStream = inputStream;
            _outputStream = outputStream;
            _inputFormat = effective.InputFormat;
            _allowConcatenatedStreams = effective.InputFormat == BlastInputFormat.DatasusDbc
                ? false
                : effective.AllowConcatenatedStreams;
            _allowMissingEndMarker = effective.AllowMissingEndMarker;
        }

        /// <summary>
        /// Asynchronously decodes a PKWare Compression Library stream from the input stream
        /// to the output stream.
        /// </summary>
        public async ValueTask DecompressAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            byte[] inputBuffer = ArrayPool<byte>.Shared.Rent(InputBufferSize);
            byte[]? outputBuffer = null;
            byte[]? windowBuffer = null;
            BlastDecoderCore core = default;
            bool useDbc = _inputFormat == BlastInputFormat.DatasusDbc;
            DbcHeaderReader dbc = useDbc ? DbcHeaderReader.Create() : default;

            try
            {
                outputBuffer = ArrayPool<byte>.Shared.Rent(OutputBufferSize);
                windowBuffer = ArrayPool<byte>.Shared.Rent(MAX_WIN);

                core = BlastDecoderCore.Create(
                    window: windowBuffer,
                    multiStream: _allowConcatenatedStreams,
                    allowMissingEndMarker: _allowMissingEndMarker,
                    outputIsScratch: true);

                int inputOffset = 0;
                int inputCount = 0;
                bool isFinalBlock = false;

                while (true)
                {
                    if (inputCount == 0 && !isFinalBlock)
                    {
                        inputOffset = 0;
                        inputCount = await _inputStream
                            .ReadAsync(inputBuffer.AsMemory(0, InputBufferSize), cancellationToken)
                            .ConfigureAwait(false);
                        if (inputCount == 0)
                        {
                            isFinalBlock = true;
                        }
                    }

                    DecodeStatus status = useDbc
                        ? dbc.Decode(
                            ref core,
                            inputBuffer.AsSpan(inputOffset, inputCount),
                            outputBuffer.AsSpan(0, OutputBufferSize),
                            out int consumed,
                            out int written,
                            isFinalBlock)
                        : core.Decode(
                            inputBuffer.AsSpan(inputOffset, inputCount),
                            outputBuffer.AsSpan(0, OutputBufferSize),
                            out consumed,
                            out written,
                            isFinalBlock);

                    inputOffset += consumed;
                    inputCount -= consumed;

                    if (written > 0)
                    {
                        await _outputStream
                            .WriteAsync(outputBuffer.AsMemory(0, written), cancellationToken)
                            .ConfigureAwait(false);
                    }

                    switch (status)
                    {
                        case DecodeStatus.Done:
                            return;

                        case DecodeStatus.OutputFull:
                            cancellationToken.ThrowIfCancellationRequested();
                            continue;

                        case DecodeStatus.NeedMoreInput:
                            CompactInputBuffer(inputBuffer, ref inputOffset, inputCount);

                            int bytesRead = await _inputStream
                                .ReadAsync(inputBuffer.AsMemory(inputCount, InputBufferSize - inputCount), cancellationToken)
                                .ConfigureAwait(false);
                            if (bytesRead == 0)
                            {
                                isFinalBlock = true;
                            }
                            else
                            {
                                inputCount += bytesRead;
                            }

                            continue;

                        case DecodeStatus.InvalidData:
                            throw useDbc
                                ? dbc.CreateException(core.ErrorReason)
                                : CreateException(core.ErrorReason);
                    }
                }
            }
            finally
            {
                core.Dispose();
                if (windowBuffer is not null)
                {
                    ArrayPool<byte>.Shared.Return(windowBuffer, clearArray: false);
                }

                if (outputBuffer is not null)
                {
                    ArrayPool<byte>.Shared.Return(outputBuffer, clearArray: false);
                }

                ArrayPool<byte>.Shared.Return(inputBuffer, clearArray: false);
            }
        }
    }
}
