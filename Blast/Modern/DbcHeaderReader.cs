// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

using System;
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
        internal const int HeaderLengthOffset = 8;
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

        private Phase _phase;
        private int _prefixCount;
        private int _headerRemaining;
        private int _crcRemaining;
        private DbcErrorReason _error;

        // First 10 bytes buffered across chunk boundaries until bytes 8–9 are validated.
        private byte _p0, _p1, _p2, _p3, _p4, _p5, _p6, _p7, _p8, _p9;
        private int _prefixEmitIndex;

        public DbcErrorReason ErrorReason => _error;

        public bool IsPayloadPhase => _phase == Phase.DecodePayload;

        public static DbcHeaderReader Create()
        {
            DbcHeaderReader reader = default;
            reader._phase = Phase.ReadPrefix;
            return reader;
        }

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
            int inLen = input.Length;
            int outLen = output.Length;

            while (true)
            {
                switch (_phase)
                {
                    case Phase.Faulted:
                        bytesConsumed = inPos;
                        bytesWritten = outPos;
                        return DecodeStatus.InvalidData;

                    case Phase.ReadPrefix:
                        {
                            while (_prefixCount < PrefixLength && inPos < inLen)
                            {
                                SetPrefixByte(_prefixCount++, input[inPos++]);
                            }

                            if (_prefixCount < PrefixLength)
                            {
                                if (isFinalBlock)
                                {
                                    _error = DbcErrorReason.TruncatedHeader;
                                    _phase = Phase.Faulted;
                                    bytesConsumed = inPos;
                                    bytesWritten = outPos;
                                    return DecodeStatus.InvalidData;
                                }

                                bytesConsumed = inPos;
                                bytesWritten = outPos;
                                return DecodeStatus.NeedMoreInput;
                            }

                            int headerLength = _p8 | (_p9 << 8);
                            if (headerLength < MinDbfHeaderLength)
                            {
                                _error = DbcErrorReason.InvalidHeaderLength;
                                _phase = Phase.Faulted;
                                bytesConsumed = inPos;
                                bytesWritten = outPos;
                                return DecodeStatus.InvalidData;
                            }

                            _prefixEmitIndex = 0;
                            _headerRemaining = headerLength - PrefixLength;
                            _crcRemaining = CrcLength;
                            _phase = Phase.CopyHeader;
                            continue;
                        }

                    case Phase.CopyHeader:
                        {
                            // First drain the 10 validated prefix bytes into output.
                            while (_prefixEmitIndex < PrefixLength)
                            {
                                if (outPos >= outLen)
                                {
                                    if (TryDetectFinalBlockFramingError(inLen - inPos, isFinalBlock))
                                    {
                                        bytesConsumed = inPos;
                                        bytesWritten = outPos;
                                        return DecodeStatus.InvalidData;
                                    }

                                    bytesConsumed = inPos;
                                    bytesWritten = outPos;
                                    return DecodeStatus.OutputFull;
                                }

                                output[outPos++] = GetPrefixByte(_prefixEmitIndex++);
                            }

                            // Then copy the remaining (H - 10) DBF header bytes directly from input to output.
                            if (_headerRemaining > 0)
                            {
                                int inAvail = inLen - inPos;
                                if (inAvail == 0)
                                {
                                    if (isFinalBlock)
                                    {
                                        _error = DbcErrorReason.TruncatedHeader;
                                        _phase = Phase.Faulted;
                                        bytesConsumed = inPos;
                                        bytesWritten = outPos;
                                        return DecodeStatus.InvalidData;
                                    }

                                    bytesConsumed = inPos;
                                    bytesWritten = outPos;
                                    return DecodeStatus.NeedMoreInput;
                                }

                                int outAvail = outLen - outPos;
                                if (outAvail == 0)
                                {
                                    if (TryDetectFinalBlockFramingError(inAvail, isFinalBlock))
                                    {
                                        bytesConsumed = inPos;
                                        bytesWritten = outPos;
                                        return DecodeStatus.InvalidData;
                                    }

                                    bytesConsumed = inPos;
                                    bytesWritten = outPos;
                                    return DecodeStatus.OutputFull;
                                }

                                int toCopy = _headerRemaining;
                                if (inAvail < toCopy)
                                {
                                    toCopy = inAvail;
                                }

                                if (outAvail < toCopy)
                                {
                                    toCopy = outAvail;
                                }

                                input.Slice(inPos, toCopy).CopyTo(output.Slice(outPos, toCopy));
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
                            if (_crcRemaining > 0)
                            {
                                int inAvail = inLen - inPos;
                                if (inAvail == 0)
                                {
                                    if (isFinalBlock)
                                    {
                                        _error = DbcErrorReason.TruncatedCrc;
                                        _phase = Phase.Faulted;
                                        bytesConsumed = inPos;
                                        bytesWritten = outPos;
                                        return DecodeStatus.InvalidData;
                                    }

                                    bytesConsumed = inPos;
                                    bytesWritten = outPos;
                                    return DecodeStatus.NeedMoreInput;
                                }

                                int toSkip = inAvail < _crcRemaining ? inAvail : _crcRemaining;
                                inPos += toSkip;
                                _crcRemaining -= toSkip;

                                if (_crcRemaining > 0)
                                {
                                    continue;
                                }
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

                            bytesConsumed = inPos + payloadConsumed;
                            bytesWritten = outPos + payloadWritten;
                            return status;
                        }
                }
            }
        }

        internal BlastException CreateException(BlastErrorReason coreError)
        {
            return _error switch
            {
                DbcErrorReason.TruncatedHeader => new BlastException(TruncatedHeaderMessage),
                DbcErrorReason.InvalidHeaderLength => new BlastException(InvalidHeaderLengthMessage),
                DbcErrorReason.TruncatedCrc => new BlastException(TruncatedCrcMessage),
                DbcErrorReason.EmptyPayload => new BlastException(BlastException.OutOfInputMessage),
                _ => BlastDecoder.CreateException(coreError)
            };
        }

        private bool TryDetectFinalBlockFramingError(int remainingInputBytes, bool isFinalBlock)
        {
            if (!isFinalBlock)
            {
                return false;
            }

            if (remainingInputBytes < _headerRemaining)
            {
                _error = DbcErrorReason.TruncatedHeader;
                _phase = Phase.Faulted;
                return true;
            }

            if (remainingInputBytes < _headerRemaining + _crcRemaining)
            {
                _error = DbcErrorReason.TruncatedCrc;
                _phase = Phase.Faulted;
                return true;
            }

            if (remainingInputBytes == _headerRemaining + _crcRemaining)
            {
                _error = DbcErrorReason.EmptyPayload;
                _phase = Phase.Faulted;
                return true;
            }

            return false;
        }

        private void SetPrefixByte(int index, byte value)
        {
            switch (index)
            {
                case 0: _p0 = value; break;
                case 1: _p1 = value; break;
                case 2: _p2 = value; break;
                case 3: _p3 = value; break;
                case 4: _p4 = value; break;
                case 5: _p5 = value; break;
                case 6: _p6 = value; break;
                case 7: _p7 = value; break;
                case 8: _p8 = value; break;
                default: _p9 = value; break;
            }
        }

        private byte GetPrefixByte(int index)
        {
            return index switch
            {
                0 => _p0,
                1 => _p1,
                2 => _p2,
                3 => _p3,
                4 => _p4,
                5 => _p5,
                6 => _p6,
                7 => _p7,
                8 => _p8,
                _ => _p9
            };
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
