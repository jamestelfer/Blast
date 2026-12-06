// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

using System;
using System.Buffers;
using Blast.Core;

namespace Blast
{
    /// <summary>
    /// Static helpers for compressing and decompressing PKWare DCL implode data already held in memory.
    /// </summary>
    public static partial class BlastCodec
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
            BlastDecompressOptions effective = BlastDecompressOptions.ValidateOrDefault(options);
            bool useDbc = effective.InputFormat == BlastInputFormat.DatasusDbc;

            int initialCapacity = ComputeInitialCapacity(source.Length);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(initialCapacity);

            BlastDecoderCore core = BlastDecoderCore.Create(
                window: null,
                multiStream: useDbc ? false : effective.AllowConcatenatedStreams,
                allowMissingEndMarker: effective.AllowMissingEndMarker);
            DbcHeaderReader dbc = useDbc ? DbcHeaderReader.Create() : default;

            try
            {
                int inPos = 0;
                int totalWritten = 0;

                while (true)
                {
                    DecodeStatus status = useDbc
                        ? dbc.Decode(
                            ref core,
                            source.Slice(inPos),
                            buffer.AsSpan(totalWritten),
                            out int consumed,
                            out int written,
                            isFinalBlock: true)
                        : core.Decode(
                            source.Slice(inPos),
                            buffer.AsSpan(totalWritten),
                            out consumed,
                            out written,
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
                            if (nextSize <= buffer.Length)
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
                            throw useDbc
                                ? dbc.CreateException(core.ErrorReason)
                                : BlastDecoder.CreateException(core.ErrorReason);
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
        /// Compresses <paramref name="source"/> into a complete PKWare DCL implode stream and
        /// returns a newly allocated byte array.
        /// </summary>
        public static byte[] Compress(
            ReadOnlySpan<byte> source,
            BlastCompressOptions? options = null)
        {
            BlastCompressOptions effective = options ?? BlastCompressOptions.Default;
            BlastCompressOptions.Validate(effective);

            int initialCapacity = ComputeInitialCompressCapacity(source.Length);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(initialCapacity);
            BlastEncoderCore core = BlastEncoderCore.Create(effective.LiteralMode, effective.DictionarySize);

            try
            {
                int inPos = 0;
                int totalWritten = 0;

                while (true)
                {
                    OperationStatus status = core.Encode(
                        source.Slice(inPos),
                        buffer.AsSpan(totalWritten),
                        out int consumed,
                        out int written,
                        isFinalBlock: true);

                    inPos += consumed;
                    totalWritten += written;

                    if (status == OperationStatus.Done)
                    {
                        byte[] result = GC.AllocateUninitializedArray<byte>(totalWritten);
                        buffer.AsSpan(0, totalWritten).CopyTo(result);
                        return result;
                    }

                    int nextSize = buffer.Length <= Array.MaxLength / 2
                        ? buffer.Length * 2
                        : Array.MaxLength;
                    if (nextSize <= buffer.Length)
                    {
                        throw new InvalidOperationException("Compressed output exceeds maximum array length.");
                    }

                    byte[] grown = ArrayPool<byte>.Shared.Rent(nextSize);
                    buffer.AsSpan(0, totalWritten).CopyTo(grown);
                    ArrayPool<byte>.Shared.Return(buffer, clearArray: false);
                    buffer = grown;
                }
            }
            finally
            {
                core.Dispose();
                ArrayPool<byte>.Shared.Return(buffer, clearArray: false);
            }
        }

        /// <summary>
        /// Attempts to compress <paramref name="source"/> into <paramref name="destination"/>.
        /// Returns <c>false</c> if <paramref name="destination"/> is too small.
        /// </summary>
        public static bool TryCompress(
            ReadOnlySpan<byte> source,
            Span<byte> destination,
            out int bytesWritten,
            BlastCompressOptions? options = null)
        {
            BlastCompressOptions effective = options ?? BlastCompressOptions.Default;
            BlastCompressOptions.Validate(effective);

            BlastEncoderCore core = BlastEncoderCore.Create(effective.LiteralMode, effective.DictionarySize);
            try
            {
                OperationStatus status = core.Encode(
                    source,
                    destination,
                    out _,
                    out int written,
                    isFinalBlock: true);

                if (status == OperationStatus.Done)
                {
                    bytesWritten = written;
                    return true;
                }

                bytesWritten = 0;
                return false;
            }
            finally
            {
                core.Dispose();
            }
        }

        /// <summary>
        /// Low-level, exception-free span compression returning an <see cref="OperationStatus"/>.
        /// </summary>
        public static OperationStatus Compress(
            ReadOnlySpan<byte> source,
            Span<byte> destination,
            out int bytesConsumed,
            out int bytesWritten,
            BlastCompressOptions? options = null)
        {
            BlastCompressOptions effective = options ?? BlastCompressOptions.Default;
            BlastCompressOptions.Validate(effective);

            BlastEncoderCore core = BlastEncoderCore.Create(effective.LiteralMode, effective.DictionarySize);
            try
            {
                return core.Encode(
                    source,
                    destination,
                    out bytesConsumed,
                    out bytesWritten,
                    isFinalBlock: true);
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

        private static int ComputeInitialCompressCapacity(int sourceLength)
        {
            // Worst-case incompressible ASCII output is 14 bits/byte (1.75x) plus header/trailer;
            // binary incompressible is 9 bits/byte (1.125x). Start at ~1.25x + 64, capped at 1 MB.
            long estimated = (long)sourceLength + (sourceLength >> 2) + 64;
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
