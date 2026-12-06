// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

using System;
using System.Runtime.CompilerServices;
using Blast.Core;

namespace Blast
{
    /// <summary>
    /// Internal, resumable, exception-free state machine that unwraps DATASUS <c>.dbc</c>
    /// container framing before delegating the single embedded implode payload to
    /// <see cref="BlastDecoderCore"/>.
    /// </summary>
    /// <remarks>
    /// A <c>.dbc</c> file consists of a DBF header of <c>H</c> bytes (where <c>H</c> is stored
    /// as a little-endian unsigned 16-bit integer at offsets 8–9, with <c>H &gt;= 32</c>),
    /// followed by a 4-byte CRC (skipped, matching <c>read.dbc</c>'s <c>dbc2dbf</c>), followed
    /// by a single PKWare DCL implode stream whose decoded output forms the DBF body.
    /// </remarks>
    internal struct DbcHeaderReader
    {
        internal const int PrefixLength = 10;
        internal const int MinDbfHeaderLength = 32;
        internal const int CrcLength = 4;

        internal const string TruncatedHeaderMessage = "DATASUS .dbc header is truncated";
        internal const string InvalidHeaderLengthMessage = "DATASUS .dbc header length is less than 32 bytes";
        internal const string TruncatedCrcMessage = "DATASUS .dbc CRC is truncated";

        private enum Phase : byte
        {
            ReadPrefix = 0,
            CopyHeader = 1,
            SkipCrc = 2,
            DecodePayload = 3,
            Faulted = 4
        }

        [InlineArray(PrefixLength)]
        private struct PrefixBuffer
        {
            private byte _element0;
        }

        private Phase _phase;
        private int _prefixCount;
        private int _prefixEmitIndex;
        private int _headerRemaining;
        private int _crcRemaining;
        private DbcErrorReason _error;
        private PrefixBuffer _prefix;

        public DbcErrorReason ErrorReason => _error;

        public static DbcHeaderReader Create() => new() { _phase = Phase.ReadPrefix };

        /// <summary>
        /// Advances the <c>.dbc</c> framing state machine, copying the DBF header into
        /// <paramref name="output"/> and skipping the 4-byte CRC. Once framing completes,
        /// delegates the remaining bytes to <paramref name="core"/>.
        /// Never throws or catches exceptions.
        /// </summary>
        public DecodeStatus Decode(
            ref BlastDecoderCore core,
            ReadOnlySpan<byte> input,
            Span<byte> output,
            out int bytesConsumed,
            out int bytesWritten,
            bool isFinalBlock)
        {
            if (_phase == Phase.DecodePayload)
            {
                return core.Decode(input, output, out bytesConsumed, out bytesWritten, isFinalBlock);
            }

            int inPos = 0;
            int outPos = 0;

            while (true)
            {
                switch (_phase)
                {
                    case Phase.Faulted:
                        return Finish(inPos, outPos, DecodeStatus.InvalidData, out bytesConsumed, out bytesWritten);

                    case Phase.ReadPrefix:
                        {
                            int toRead = Math.Min(PrefixLength - _prefixCount, input.Length - inPos);
                            input.Slice(inPos, toRead).CopyTo(((Span<byte>)_prefix).Slice(_prefixCount));
                            inPos += toRead;
                            _prefixCount += toRead;

                            if (_prefixCount < PrefixLength)
                            {
                                return isFinalBlock
                                    ? Fault(DbcErrorReason.TruncatedHeader, inPos, outPos, out bytesConsumed, out bytesWritten)
                                    : Finish(inPos, outPos, DecodeStatus.NeedMoreInput, out bytesConsumed, out bytesWritten);
                            }

                            int headerLength = _prefix[8] | (_prefix[9] << 8);
                            if (headerLength < MinDbfHeaderLength)
                            {
                                return Fault(DbcErrorReason.InvalidHeaderLength, inPos, outPos, out bytesConsumed, out bytesWritten);
                            }

                            _prefixEmitIndex = 0;
                            _headerRemaining = headerLength - PrefixLength;
                            _crcRemaining = CrcLength;
                            _phase = Phase.CopyHeader;
                            continue;
                        }

                    case Phase.CopyHeader:
                        {
                            // Drain the 10 validated prefix bytes first.
                            int prefixRemaining = PrefixLength - _prefixEmitIndex;
                            if (prefixRemaining > 0)
                            {
                                int outAvail = output.Length - outPos;
                                if (outAvail == 0)
                                {
                                    return HandleOutputFullDuringHeader(input.Length - inPos, isFinalBlock, inPos, outPos, out bytesConsumed, out bytesWritten);
                                }

                                int toEmit = Math.Min(prefixRemaining, outAvail);
                                ((ReadOnlySpan<byte>)_prefix).Slice(_prefixEmitIndex, toEmit).CopyTo(output.Slice(outPos));
                                _prefixEmitIndex += toEmit;
                                outPos += toEmit;

                                if (_prefixEmitIndex < PrefixLength)
                                {
                                    return HandleOutputFullDuringHeader(input.Length - inPos, isFinalBlock, inPos, outPos, out bytesConsumed, out bytesWritten);
                                }
                            }

                            // Copy the remaining (H - 10) DBF header bytes directly from input to output.
                            if (_headerRemaining > 0)
                            {
                                int inAvail = input.Length - inPos;
                                if (inAvail == 0)
                                {
                                    return isFinalBlock
                                        ? Fault(DbcErrorReason.TruncatedHeader, inPos, outPos, out bytesConsumed, out bytesWritten)
                                        : Finish(inPos, outPos, DecodeStatus.NeedMoreInput, out bytesConsumed, out bytesWritten);
                                }

                                int outAvail = output.Length - outPos;
                                if (outAvail == 0)
                                {
                                    return HandleOutputFullDuringHeader(inAvail, isFinalBlock, inPos, outPos, out bytesConsumed, out bytesWritten);
                                }

                                int toCopy = Math.Min(_headerRemaining, Math.Min(inAvail, outAvail));
                                input.Slice(inPos, toCopy).CopyTo(output.Slice(outPos));
                                inPos += toCopy;
                                outPos += toCopy;
                                _headerRemaining -= toCopy;

                                if (_headerRemaining > 0)
                                {
                                    continue;
                                }
                            }

                            _phase = Phase.SkipCrc;
                            continue;
                        }

                    case Phase.SkipCrc:
                        {
                            int inAvail = input.Length - inPos;
                            if (inAvail == 0)
                            {
                                return isFinalBlock
                                    ? Fault(DbcErrorReason.TruncatedCrc, inPos, outPos, out bytesConsumed, out bytesWritten)
                                    : Finish(inPos, outPos, DecodeStatus.NeedMoreInput, out bytesConsumed, out bytesWritten);
                            }

                            int toSkip = Math.Min(_crcRemaining, inAvail);
                            inPos += toSkip;
                            _crcRemaining -= toSkip;

                            if (_crcRemaining > 0)
                            {
                                continue;
                            }

                            _phase = Phase.DecodePayload;
                            continue;
                        }

                    case Phase.DecodePayload:
                        {
                            DecodeStatus status = core.Decode(
                                input.Slice(inPos),
                                output.Slice(outPos),
                                out int payloadConsumed,
                                out int payloadWritten,
                                isFinalBlock);

                            return Finish(inPos + payloadConsumed, outPos + payloadWritten, status, out bytesConsumed, out bytesWritten);
                        }
                }
            }
        }

        internal BlastException CreateException(BlastErrorReason coreError) =>
            _error switch
            {
                DbcErrorReason.TruncatedHeader => new BlastException(TruncatedHeaderMessage),
                DbcErrorReason.InvalidHeaderLength => new BlastException(InvalidHeaderLengthMessage),
                DbcErrorReason.TruncatedCrc => new BlastException(TruncatedCrcMessage),
                DbcErrorReason.EmptyPayload => new BlastException(BlastException.OutOfInputMessage),
                _ => BlastDecoder.CreateException(coreError)
            };

        private DecodeStatus HandleOutputFullDuringHeader(
            int remainingInputBytes,
            bool isFinalBlock,
            int inPos,
            int outPos,
            out int bytesConsumed,
            out int bytesWritten)
        {
            if (isFinalBlock)
            {
                if (remainingInputBytes < _headerRemaining)
                {
                    return Fault(DbcErrorReason.TruncatedHeader, inPos, outPos, out bytesConsumed, out bytesWritten);
                }

                if (remainingInputBytes < _headerRemaining + _crcRemaining)
                {
                    return Fault(DbcErrorReason.TruncatedCrc, inPos, outPos, out bytesConsumed, out bytesWritten);
                }

                if (remainingInputBytes == _headerRemaining + _crcRemaining)
                {
                    return Fault(DbcErrorReason.EmptyPayload, inPos, outPos, out bytesConsumed, out bytesWritten);
                }
            }

            return Finish(inPos, outPos, DecodeStatus.OutputFull, out bytesConsumed, out bytesWritten);
        }

        private DecodeStatus Fault(
            DbcErrorReason reason,
            int inPos,
            int outPos,
            out int bytesConsumed,
            out int bytesWritten)
        {
            _error = reason;
            _phase = Phase.Faulted;
            return Finish(inPos, outPos, DecodeStatus.InvalidData, out bytesConsumed, out bytesWritten);
        }

        private static DecodeStatus Finish(
            int inPos,
            int outPos,
            DecodeStatus status,
            out int bytesConsumed,
            out int bytesWritten)
        {
            bytesConsumed = inPos;
            bytesWritten = outPos;
            return status;
        }
    }

    /// <summary>
    /// Reason a DATASUS <c>.dbc</c> header failed validation before the implode payload began.
    /// </summary>
    internal enum DbcErrorReason : byte
    {
        None = 0,
        TruncatedHeader = 1,
        InvalidHeaderLength = 2,
        TruncatedCrc = 3,
        EmptyPayload = 4
    }
}
