// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

using System;
using System.Buffers;
using Blast.Core;

namespace Blast
{
    public static partial class BlastCodec
    {
        /// <summary>
        /// Attempts to decompress <paramref name="source"/> into <paramref name="destination"/>.
        /// Never throws: returns <see langword="false"/> with <paramref name="bytesWritten"/> set to 0
        /// when <paramref name="destination"/> is too small, when <paramref name="source"/> is invalid
        /// or truncated (including malformed or truncated DATASUS <c>.dbc</c> framing), or when
        /// <paramref name="options"/> is invalid (including an undefined <see cref="BlastInputFormat"/>).
        /// A <see langword="null"/> <paramref name="options"/> reference uses
        /// <see cref="BlastDecompressOptions.Default"/>.
        /// </summary>
        public static bool TryDecompress(
            ReadOnlySpan<byte> source,
            Span<byte> destination,
            out int bytesWritten,
            BlastDecompressOptions? options = null)
        {
            if (!BlastDecompressOptions.TryValidate(options, out BlastDecompressOptions effective))
            {
                bytesWritten = 0;
                return false;
            }

            bool useDbc = effective.InputFormat == BlastInputFormat.DatasusDbc;

            BlastDecoderCore core = BlastDecoderCore.Create(
                window: null,
                multiStream: useDbc ? false : effective.AllowConcatenatedStreams,
                allowMissingEndMarker: effective.AllowMissingEndMarker);
            DbcHeaderReader dbc = useDbc ? DbcHeaderReader.Create() : default;

            DecodeStatus status = useDbc
                ? dbc.Decode(
                    ref core,
                    source,
                    destination,
                    out _,
                    out int written,
                    isFinalBlock: true)
                : core.Decode(
                    source,
                    destination,
                    out _,
                    out written,
                    isFinalBlock: true);

            core.Dispose();

            if (status == DecodeStatus.Done)
            {
                bytesWritten = written;
                return true;
            }

            bytesWritten = 0;
            return false;
        }

        /// <summary>
        /// Low-level, exception-free span decompression returning an <see cref="OperationStatus"/>.
        /// Never throws: malformed or truncated input (including DATASUS <c>.dbc</c> framing) and
        /// invalid <paramref name="options"/> (including an undefined <see cref="BlastInputFormat"/>)
        /// return <see cref="OperationStatus.InvalidData"/> (with <paramref name="bytesConsumed"/> and
        /// <paramref name="bytesWritten"/> set to 0 for invalid options). A <see langword="null"/>
        /// <paramref name="options"/> reference uses <see cref="BlastDecompressOptions.Default"/>.
        /// </summary>
        public static OperationStatus Decompress(
            ReadOnlySpan<byte> source,
            Span<byte> destination,
            out int bytesConsumed,
            out int bytesWritten,
            BlastDecompressOptions? options = null)
        {
            if (!BlastDecompressOptions.TryValidate(options, out BlastDecompressOptions effective))
            {
                bytesConsumed = 0;
                bytesWritten = 0;
                return OperationStatus.InvalidData;
            }

            bool useDbc = effective.InputFormat == BlastInputFormat.DatasusDbc;

            BlastDecoderCore core = BlastDecoderCore.Create(
                window: null,
                multiStream: useDbc ? false : effective.AllowConcatenatedStreams,
                allowMissingEndMarker: effective.AllowMissingEndMarker);
            DbcHeaderReader dbc = useDbc ? DbcHeaderReader.Create() : default;

            DecodeStatus status = useDbc
                ? dbc.Decode(
                    ref core,
                    source,
                    destination,
                    out bytesConsumed,
                    out bytesWritten,
                    isFinalBlock: true)
                : core.Decode(
                    source,
                    destination,
                    out bytesConsumed,
                    out bytesWritten,
                    isFinalBlock: true);

            core.Dispose();

            return status switch
            {
                DecodeStatus.Done => OperationStatus.Done,
                DecodeStatus.OutputFull => OperationStatus.DestinationTooSmall,
                DecodeStatus.NeedMoreInput => OperationStatus.NeedMoreData,
                _ => OperationStatus.InvalidData
            };
        }

        /// <summary>
        /// Attempts to compress <paramref name="source"/> into <paramref name="destination"/>.
        /// Never throws: returns <see langword="false"/> with <paramref name="bytesWritten"/> set to 0
        /// when <paramref name="destination"/> is too small or when <paramref name="options"/> is
        /// invalid (including an undefined <see cref="BlastLiteralMode"/> or
        /// <see cref="BlastDictionarySize"/>). A <see langword="null"/> <paramref name="options"/>
        /// reference uses <see cref="BlastCompressOptions.Default"/>.
        /// </summary>
        public static bool TryCompress(
            ReadOnlySpan<byte> source,
            Span<byte> destination,
            out int bytesWritten,
            BlastCompressOptions? options = null)
        {
            if (!BlastCompressOptions.TryValidate(options, out BlastCompressOptions effective))
            {
                bytesWritten = 0;
                return false;
            }

            BlastEncoderCore core = BlastEncoderCore.Create(effective.LiteralMode, effective.DictionarySize);

            OperationStatus status = core.Encode(
                source,
                destination,
                out _,
                out int written,
                isFinalBlock: true);

            core.Dispose();

            if (status == OperationStatus.Done)
            {
                bytesWritten = written;
                return true;
            }

            bytesWritten = 0;
            return false;
        }

        /// <summary>
        /// Low-level, exception-free span compression returning an <see cref="OperationStatus"/>.
        /// Never throws: returns <see cref="OperationStatus.DestinationTooSmall"/> when
        /// <paramref name="destination"/> is too small, and <see cref="OperationStatus.InvalidData"/>
        /// with <paramref name="bytesConsumed"/> and <paramref name="bytesWritten"/> set to 0 when
        /// <paramref name="options"/> is invalid (including an undefined
        /// <see cref="BlastLiteralMode"/> or <see cref="BlastDictionarySize"/>). A
        /// <see langword="null"/> <paramref name="options"/> reference uses
        /// <see cref="BlastCompressOptions.Default"/>.
        /// </summary>
        public static OperationStatus Compress(
            ReadOnlySpan<byte> source,
            Span<byte> destination,
            out int bytesConsumed,
            out int bytesWritten,
            BlastCompressOptions? options = null)
        {
            if (!BlastCompressOptions.TryValidate(options, out BlastCompressOptions effective))
            {
                bytesConsumed = 0;
                bytesWritten = 0;
                return OperationStatus.InvalidData;
            }

            BlastEncoderCore core = BlastEncoderCore.Create(effective.LiteralMode, effective.DictionarySize);

            OperationStatus status = core.Encode(
                source,
                destination,
                out bytesConsumed,
                out bytesWritten,
                isFinalBlock: true);

            core.Dispose();
            return status;
        }
    }
}
