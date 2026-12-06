// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

using System;
using System.Buffers;
using Blast.Core;

namespace Blast
{
    /// <summary>
    /// Static helpers for decompressing PKWare DCL implode data already held in memory.
    /// </summary>
    public static class BlastCodec
    {
        private const int MinInitialCapacity = 256;
        private const int MaxInitialCapacity = 1024 * 1024;

        /// <summary>
        /// Decompresses a complete PKWare DCL implode buffer and returns a newly allocated array.
        /// </summary>
        public static byte[] Decompress(
            ReadOnlySpan<byte> source,
            BlastDecompressOptions? options = null)
        {
            BlastDecompressOptions effective = options ?? BlastDecompressOptions.Default;

            int initialCapacity = ComputeInitialCapacity(source.Length);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(initialCapacity);

            BlastDecoderCore core = BlastDecoderCore.Create(
                window: null,
                multiStream: effective.AllowConcatenatedStreams,
                allowMissingEndMarker: effective.AllowMissingEndMarker);

            try
            {
                int inPos = 0;
                int totalWritten = 0;

                while (true)
                {
                    DecodeStatus status = core.Decode(
                        source.Slice(inPos),
                        buffer.AsSpan(totalWritten),
                        out int consumed,
                        out int written,
                        isFinalBlock: true);

                    inPos += consumed;
                    totalWritten += written;

                    switch (status)
                    {
                        case DecodeStatus.Done:
                            if (totalWritten == 0)
                            {
                                return Array.Empty<byte>();
                            }

                            byte[] result = GC.AllocateUninitializedArray<byte>(totalWritten);
                            buffer.AsSpan(0, totalWritten).CopyTo(result);
                            return result;

                        case DecodeStatus.OutputFull:
                            int nextSize = buffer.Length <= Array.MaxLength / 2
                                ? buffer.Length * 2
                                : Array.MaxLength;
                            if (nextSize == buffer.Length)
                            {
                                throw new InvalidOperationException("Decompressed output exceeds maximum array length.");
                            }

                            byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                            buffer.AsSpan(0, totalWritten).CopyTo(grown);
                            ArrayPool<byte>.Shared.Return(buffer, clearArray: false);
                            buffer = grown;
                            continue;

                        case DecodeStatus.InvalidData:
                        case DecodeStatus.NeedMoreInput:
                        default:
                            throw BlastDecoder.CreateException(core.ErrorReason);
                    }
                }
            }
            finally
            {
                core.Dispose();
                ArrayPool<byte>.Shared.Return(buffer, clearArray: false);
            }
        }

        /// <summary>
        /// Attempts to decompress <paramref name="source"/> into <paramref name="destination"/>.
        /// Returns <c>false</c> solely when <paramref name="destination"/> is too small; throws
        /// <see cref="BlastException"/> on invalid compressed data.
        /// </summary>
        public static bool TryDecompress(
            ReadOnlySpan<byte> source,
            Span<byte> destination,
            out int bytesWritten,
            BlastDecompressOptions? options = null)
        {
            BlastDecompressOptions effective = options ?? BlastDecompressOptions.Default;

            BlastDecoderCore core = BlastDecoderCore.Create(
                window: null,
                multiStream: effective.AllowConcatenatedStreams,
                allowMissingEndMarker: effective.AllowMissingEndMarker);

            try
            {
                DecodeStatus status = core.Decode(
                    source,
                    destination,
                    out _,
                    out int written,
                    isFinalBlock: true);

                switch (status)
                {
                    case DecodeStatus.Done:
                        bytesWritten = written;
                        return true;

                    case DecodeStatus.OutputFull:
                        bytesWritten = 0;
                        return false;

                    case DecodeStatus.InvalidData:
                    case DecodeStatus.NeedMoreInput:
                    default:
                        bytesWritten = 0;
                        throw BlastDecoder.CreateException(core.ErrorReason);
                }
            }
            finally
            {
                core.Dispose();
            }
        }

        /// <summary>
        /// Low-level, exception-free span decompression returning an <see cref="OperationStatus"/>.
        /// </summary>
        public static OperationStatus Decompress(
            ReadOnlySpan<byte> source,
            Span<byte> destination,
            out int bytesConsumed,
            out int bytesWritten,
            BlastDecompressOptions? options = null)
        {
            BlastDecompressOptions effective = options ?? BlastDecompressOptions.Default;

            BlastDecoderCore core = BlastDecoderCore.Create(
                window: null,
                multiStream: effective.AllowConcatenatedStreams,
                allowMissingEndMarker: effective.AllowMissingEndMarker);

            try
            {
                DecodeStatus status = core.Decode(
                    source,
                    destination,
                    out bytesConsumed,
                    out bytesWritten,
                    isFinalBlock: true);

                return status switch
                {
                    DecodeStatus.Done => OperationStatus.Done,
                    DecodeStatus.OutputFull => OperationStatus.DestinationTooSmall,
                    DecodeStatus.NeedMoreInput => OperationStatus.NeedMoreData,
                    _ => OperationStatus.InvalidData
                };
            }
            finally
            {
                core.Dispose();
            }
        }

        private static int ComputeInitialCapacity(int sourceLength)
        {
            long estimated = (long)sourceLength * 4;
            if (estimated < MinInitialCapacity)
            {
                return MinInitialCapacity;
            }

            if (estimated > MaxInitialCapacity)
            {
                return MaxInitialCapacity;
            }

            return (int)estimated;
        }
    }
}
