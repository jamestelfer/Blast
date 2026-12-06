// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Blast.Core
{
    /// <summary>
    /// Resumable, span-based, exception-free decoder core for the PKWare DCL implode format.
    /// </summary>
    internal struct BlastDecoderCore
    {
        public const int MaxWindow = 4096;
        private const int WindowMask = MaxWindow - 1;
        private const int EndOfStreamLength = 519;
        private const int MaxCopyLength = 518;

        private enum DecoderPhase : byte
        {
            ReadLiteralFlag = 0,
            ReadDictSize = 1,
            TokenLoop = 2,
            DrainPendingCopy = 3,
            StreamBoundary = 4,
            Done = 5,
            Faulted = 6
        }

        private ulong _bitBuffer;
        private int _bitCount;
        private DecoderPhase _phase;
        private bool _codedLiterals;
        private int _dictBits;

        // Caller-supplied or pooled 4 KB circular history buffer.
        // May be null while all stream history resides inside the current output span.
        private byte[] _window;
        private bool _ownsWindow;
        private int _windowPos;
        private int _streamOutputCount;

        // Pending LZ77 copy interrupted by OutputFull.
        private int _pendingLength;
        private int _pendingDistance;

        // Options (default true to match legacy BlastDecoder semantics).
        private bool _multiStream;
        private bool _allowMissingEndMarker;

        private BlastErrorReason _error;

        public BlastErrorReason ErrorReason => _error;

        /// <summary>
        /// Initialises the decoder core with default options (<c>multiStream = true</c>,
        /// <c>allowMissingEndMarker = true</c>) and an optional caller-owned 4 KB history buffer.
        /// </summary>
        public static BlastDecoderCore Create(
            byte[] window = null,
            bool multiStream = true,
            bool allowMissingEndMarker = true)
        {
            BlastDecoderCore core = default;
            core._window = window;
            core._ownsWindow = false;
            core._multiStream = multiStream;
            core._allowMissingEndMarker = allowMissingEndMarker;
            core._phase = DecoderPhase.ReadLiteralFlag;
            return core;
        }

        /// <summary>
        /// Returns any internally rented history buffer to <see cref="ArrayPool{T}.Shared"/>.
        /// Safe to call multiple times or when a caller-owned window was supplied.
        /// </summary>
        public void Dispose()
        {
            if (_ownsWindow && _window != null)
            {
                ArrayPool<byte>.Shared.Return(_window, clearArray: false);
                _window = null;
                _ownsWindow = false;
            }
        }

        /// <summary>
        /// Decodes compressed bytes from <paramref name="input"/> into <paramref name="output"/>.
        /// Never throws or catches exceptions.
        /// </summary>
        public DecodeStatus Decode(
            ReadOnlySpan<byte> input,
            Span<byte> output,
            out int bytesConsumed,
            out int bytesWritten,
            bool isFinalBlock)
        {
            int inPos = 0;
            int outPos = 0;
            int inLen = input.Length;
            int outLen = output.Length;

            while (true)
            {
                switch (_phase)
                {
                    case DecoderPhase.Done:
                        bytesConsumed = inPos;
                        bytesWritten = outPos;
                        return DecodeStatus.Done;

                    case DecoderPhase.Faulted:
                        bytesConsumed = inPos;
                        bytesWritten = outPos;
                        return DecodeStatus.InvalidData;

                    case DecoderPhase.ReadLiteralFlag:
                        {
                            if (inPos >= inLen)
                            {
                                if (isFinalBlock)
                                {
                                    _error = BlastErrorReason.UnexpectedEndOfInput;
                                    _phase = DecoderPhase.Faulted;
                                    bytesConsumed = inPos;
                                    bytesWritten = outPos;
                                    return DecodeStatus.InvalidData;
                                }

                                bytesConsumed = inPos;
                                bytesWritten = outPos;
                                return DecodeStatus.NeedMoreInput;
                            }

                            byte litFlag = input[inPos++];
                            if (litFlag > 1)
                            {
                                _error = BlastErrorReason.InvalidLiteralFlag;
                                _phase = DecoderPhase.Faulted;
                                bytesConsumed = inPos;
                                bytesWritten = outPos;
                                return DecodeStatus.InvalidData;
                            }

                            _codedLiterals = litFlag != 0;
                            _phase = DecoderPhase.ReadDictSize;
                            continue;
                        }

                    case DecoderPhase.ReadDictSize:
                        {
                            if (inPos >= inLen)
                            {
                                if (isFinalBlock)
                                {
                                    _error = BlastErrorReason.UnexpectedEndOfInput;
                                    _phase = DecoderPhase.Faulted;
                                    bytesConsumed = inPos;
                                    bytesWritten = outPos;
                                    return DecodeStatus.InvalidData;
                                }

                                bytesConsumed = inPos;
                                bytesWritten = outPos;
                                return DecodeStatus.NeedMoreInput;
                            }

                            byte dictByte = input[inPos++];
                            if (dictByte < 4 || dictByte > 6)
                            {
                                _error = BlastErrorReason.InvalidDictionarySize;
                                _phase = DecoderPhase.Faulted;
                                bytesConsumed = inPos;
                                bytesWritten = outPos;
                                return DecodeStatus.InvalidData;
                            }

                            _dictBits = dictByte;
                            _bitBuffer = 0;
                            _bitCount = 0;
                            _windowPos = 0;
                            _streamOutputCount = 0;
                            _pendingLength = 0;
                            _pendingDistance = 0;
                            _phase = DecoderPhase.TokenLoop;
                            continue;
                        }

                    case DecoderPhase.DrainPendingCopy:
                        {
                            if (outPos >= outLen)
                            {
                                bytesConsumed = inPos;
                                bytesWritten = outPos;
                                return DecodeStatus.OutputFull;
                            }

                            int available = outLen - outPos;
                            int toCopy = _pendingLength <= available ? _pendingLength : available;
                            int streamOutStart = outPos;

                            CopyToOutput(output, ref outPos, streamOutStart, _pendingDistance, toCopy);
                            UpdateWindowFromOutput(output.Slice(streamOutStart, toCopy));
                            AdvanceStreamOutputCount(toCopy);

                            _pendingLength -= toCopy;
                            if (_pendingLength > 0)
                            {
                                bytesConsumed = inPos;
                                bytesWritten = outPos;
                                return DecodeStatus.OutputFull;
                            }

                            _phase = DecoderPhase.TokenLoop;
                            continue;
                        }

                    case DecoderPhase.StreamBoundary:
                        {
                            if (!_multiStream)
                            {
                                _phase = DecoderPhase.Done;
                                bytesConsumed = inPos;
                                bytesWritten = outPos;
                                return DecodeStatus.Done;
                            }

                            if (inPos < inLen)
                            {
                                _phase = DecoderPhase.ReadLiteralFlag;
                                continue;
                            }

                            if (isFinalBlock)
                            {
                                _phase = DecoderPhase.Done;
                                bytesConsumed = inPos;
                                bytesWritten = outPos;
                                return DecodeStatus.Done;
                            }

                            bytesConsumed = inPos;
                            bytesWritten = outPos;
                            return DecodeStatus.NeedMoreInput;
                        }

                    case DecoderPhase.TokenLoop:
                        {
                            DecodeStatus loopStatus = RunTokenLoop(
                                input,
                                output,
                                ref inPos,
                                ref outPos,
                                isFinalBlock);

                            if (loopStatus == DecodeStatus.Done && _phase == DecoderPhase.StreamBoundary)
                            {
                                // End-of-stream marker hit; loop around to evaluate StreamBoundary.
                                continue;
                            }

                            bytesConsumed = inPos;
                            bytesWritten = outPos;
                            return loopStatus;
                        }
                }
            }
        }

        private DecodeStatus RunTokenLoop(
            ReadOnlySpan<byte> input,
            Span<byte> output,
            ref int inPos,
            ref int outPos,
            bool isFinalBlock)
        {
            int inLen = input.Length;
            int outLen = output.Length;
            int streamOutStart = outPos;

            ulong bitBuf = _bitBuffer;
            int bitCount = _bitCount;
            bool codedLiterals = _codedLiterals;
            int dictBits = _dictBits;
            int dictMask = (1 << dictBits) - 1;
            int streamOutCount = _streamOutputCount;

            uint[] lengthTable = HuffmanTables.LengthTable;
            ushort[] distanceTable = HuffmanTables.DistanceTable;
            ushort[] litDirect = HuffmanTables.LiteralDirectTable;

            // Hot loop: guaranteed >= 8 unread input bytes and >= MaxCopyLength free output bytes.
            // Refilling 64 bits once guarantees >= 56 bits, covering the worst-case 30-bit copy token
            // (1 flag + 7 length code + 8 length extra + 8 dist code + 6 dist extra) with room to spare.
            if (inLen - inPos >= 8 && outLen - outPos >= MaxCopyLength)
            {
                ref byte inBase = ref MemoryMarshal.GetReference(input);
                ref byte outBase = ref MemoryMarshal.GetReference(output);
                ref uint lenTableRef = ref ArrayDataReferenceHelper.GetArrayDataReferenceCompat(lengthTable);
                ref ushort distTableRef = ref ArrayDataReferenceHelper.GetArrayDataReferenceCompat(distanceTable);

                int fastInLimit = inLen - 8;
                int fastOutLimit = outLen - MaxCopyLength;

                if (!codedLiterals)
                {
                    // Specialised hot loop for binary literal mode (mode 0).
                    while (inPos <= fastInLimit && outPos <= fastOutLimit)
                    {
                        if (bitCount < 32)
                        {
                            ulong nextWord = ReadUInt64LittleEndian(ref Unsafe.Add(ref inBase, inPos));
                            bitBuf |= nextWord << bitCount;
                            int bytesLoaded = (63 - bitCount) >> 3;
                            inPos += bytesLoaded;
                            bitCount += bytesLoaded << 3;
                        }

                        if ((bitBuf & 1UL) == 0UL)
                        {
                            // Drain consecutive binary literals from the 56..63 buffered bits.
                            Unsafe.Add(ref outBase, outPos++) = (byte)(bitBuf >> 1);
                            bitBuf >>= 9;
                            bitCount -= 9;

                            while ((bitBuf & 1UL) == 0UL && bitCount >= 9 && outPos <= fastOutLimit)
                            {
                                Unsafe.Add(ref outBase, outPos++) = (byte)(bitBuf >> 1);
                                bitBuf >>= 9;
                                bitCount -= 9;
                            }

                            if (streamOutCount < MaxWindow)
                            {
                                int updated = _streamOutputCount + (outPos - streamOutStart);
                                streamOutCount = updated < MaxWindow ? updated : MaxWindow;
                            }

                            continue;
                        }

                        if (DecodeHotCopy(
                            output,
                            ref outBase,
                            ref lenTableRef,
                            ref distTableRef,
                            ref bitBuf,
                            ref bitCount,
                            ref inPos,
                            ref outPos,
                            ref streamOutCount,
                            streamOutStart,
                            dictBits,
                            dictMask,
                            out DecodeStatus exitStatus))
                        {
                            return exitStatus;
                        }
                    }
                }
                else
                {
                    // Specialised hot loop for ASCII coded literal mode (mode 1).
                    ref ushort litDirectRef = ref ArrayDataReferenceHelper.GetArrayDataReferenceCompat(litDirect);
                    while (inPos <= fastInLimit && outPos <= fastOutLimit)
                    {
                        if (bitCount < 32)
                        {
                            ulong nextWord = ReadUInt64LittleEndian(ref Unsafe.Add(ref inBase, inPos));
                            bitBuf |= nextWord << bitCount;
                            int bytesLoaded = (63 - bitCount) >> 3;
                            inPos += bytesLoaded;
                            bitCount += bytesLoaded << 3;
                        }

                        if ((bitBuf & 1UL) == 0UL)
                        {
                            ushort entry = Unsafe.Add(ref litDirectRef, (int)((bitBuf >> 1) & HuffmanTables.LiteralDirectMask));
                            int codeLen = entry >> 8;
                            bitBuf >>= codeLen + 1;
                            bitCount -= codeLen + 1;
                            Unsafe.Add(ref outBase, outPos++) = (byte)entry;

                            while ((bitBuf & 1UL) == 0UL && bitCount >= 14 && outPos <= fastOutLimit)
                            {
                                entry = Unsafe.Add(ref litDirectRef, (int)((bitBuf >> 1) & HuffmanTables.LiteralDirectMask));
                                codeLen = entry >> 8;
                                bitBuf >>= codeLen + 1;
                                bitCount -= codeLen + 1;
                                Unsafe.Add(ref outBase, outPos++) = (byte)entry;
                            }

                            if (streamOutCount < MaxWindow)
                            {
                                int updated = _streamOutputCount + (outPos - streamOutStart);
                                streamOutCount = updated < MaxWindow ? updated : MaxWindow;
                            }

                            continue;
                        }

                        if (DecodeHotCopy(
                            output,
                            ref outBase,
                            ref lenTableRef,
                            ref distTableRef,
                            ref bitBuf,
                            ref bitCount,
                            ref inPos,
                            ref outPos,
                            ref streamOutCount,
                            streamOutStart,
                            dictBits,
                            dictMask,
                            out DecodeStatus exitStatus))
                        {
                            return exitStatus;
                        }
                    }
                }
            }

            // Slow / tail loop: handles small input tails (< 8 bytes), small output space (< 518 bytes),
            // exact bit availability checks, OutputFull suspension, and #20 missing end-marker checks.
            while (true)
            {
                // Top up byte-by-byte as much as possible without overflowing 64 bits.
                while (bitCount <= 56 && inPos < inLen)
                {
                    bitBuf |= (ulong)input[inPos++] << bitCount;
                    bitCount += 8;
                }

                if (bitCount == 0)
                {
                    // Symbol boundary with zero bits buffered and input exhausted.
                    CommitWindow(output, streamOutStart, outPos, streamOutCount);
                    _bitBuffer = 0;
                    _bitCount = 0;

                    if (!isFinalBlock)
                    {
                        return DecodeStatus.NeedMoreInput;
                    }

                    if (_allowMissingEndMarker)
                    {
                        _windowPos = 0;
                        _streamOutputCount = 0;
                        _phase = DecoderPhase.Done;
                        return DecodeStatus.Done;
                    }

                    _error = BlastErrorReason.UnexpectedEndOfInput;
                    _phase = DecoderPhase.Faulted;
                    return DecodeStatus.InvalidData;
                }

                if ((bitBuf & 1UL) == 0UL)
                {
                    // Literal token.
                    if (!codedLiterals)
                    {
                        if (bitCount < 9)
                        {
                            // Not enough bits for a binary literal (1 flag + 8 value bits).
                            CommitWindow(output, streamOutStart, outPos, streamOutCount);
                            return HandleInsufficientBitsAtSymbolBoundary(bitBuf, bitCount, isFinalBlock);
                        }

                        if (outPos >= outLen)
                        {
                            CommitWindow(output, streamOutStart, outPos, streamOutCount);
                            RewindWholeBytes(ref bitBuf, ref bitCount, ref inPos);
                            _bitBuffer = bitBuf;
                            _bitCount = bitCount;
                            return DecodeStatus.OutputFull;
                        }

                        byte lit = (byte)(bitBuf >> 1);
                        bitBuf >>= 9;
                        bitCount -= 9;
                        output[outPos++] = lit;
                        if (streamOutCount < MaxWindow)
                        {
                            streamOutCount++;
                        }

                        continue;
                    }
                    else
                    {
                        // Coded ASCII literal (4..13 code bits after the 1-bit flag).
                        int availAfterFlag = bitCount - 1;
                        if (availAfterFlag < 4)
                        {
                            CommitWindow(output, streamOutStart, outPos, streamOutCount);
                            return HandleInsufficientBitsAtSymbolBoundary(bitBuf, bitCount, isFinalBlock);
                        }

                        ulong shifted = bitBuf >> 1;
                        ushort entry = litDirect[(int)(shifted & HuffmanTables.LiteralDirectMask)];
                        int codeLen = entry >> 8;
                        byte lit = (byte)entry;

                        if (availAfterFlag < codeLen)
                        {
                            CommitWindow(output, streamOutStart, outPos, streamOutCount);
                            return HandleInsufficientBitsAtSymbolBoundary(bitBuf, bitCount, isFinalBlock);
                        }

                        if (outPos >= outLen)
                        {
                            CommitWindow(output, streamOutStart, outPos, streamOutCount);
                            RewindWholeBytes(ref bitBuf, ref bitCount, ref inPos);
                            _bitBuffer = bitBuf;
                            _bitCount = bitCount;
                            return DecodeStatus.OutputFull;
                        }

                        bitBuf >>= codeLen + 1;
                        bitCount -= codeLen + 1;
                        output[outPos++] = lit;
                        if (streamOutCount < MaxWindow)
                        {
                            streamOutCount++;
                        }

                        continue;
                    }
                }
                else
                {
                    // Copy token or end-of-stream marker (starts with flag bit 1).
                    int availAfterFlag = bitCount - 1;
                    if (availAfterFlag < 2)
                    {
                        CommitWindow(output, streamOutStart, outPos, streamOutCount);
                        return HandleInsufficientBitsForCopy(bitBuf, bitCount, isFinalBlock);
                    }

                    ulong copyBits = bitBuf >> 1;
                    uint lenEntry = lengthTable[(int)(copyBits & HuffmanTables.LengthTableMask)];
                    int lenCodeBits = (int)(lenEntry & 0x0F);
                    int lenExtraBits = (int)((lenEntry >> 4) & 0x0F);
                    int lenTotalBits = (int)((lenEntry >> 8) & 0xFF);

                    // Wait until the full length code and its extra bits are available.
                    if (availAfterFlag < lenCodeBits || availAfterFlag < lenTotalBits)
                    {
                        CommitWindow(output, streamOutStart, outPos, streamOutCount);
                        return HandleInsufficientBitsForCopy(bitBuf, bitCount, isFinalBlock);
                    }

                    int copyLength = (int)(lenEntry >> 16);
                    if (lenExtraBits != 0)
                    {
                        copyLength += (int)((copyBits >> lenCodeBits) & ((1UL << lenExtraBits) - 1UL));
                    }

                    if (copyLength == EndOfStreamLength)
                    {
                        bitBuf >>= lenTotalBits + 1;
                        bitCount -= lenTotalBits + 1;

                        // Rewind whole prefetched bytes back into input and discard intra-byte padding.
                        inPos -= bitCount >> 3;
                        _bitBuffer = 0;
                        _bitCount = 0;
                        _windowPos = 0;
                        _streamOutputCount = 0;
                        _phase = DecoderPhase.StreamBoundary;
                        return DecodeStatus.Done;
                    }

                    int availAfterLen = availAfterFlag - lenTotalBits;
                    if (availAfterLen < 2)
                    {
                        CommitWindow(output, streamOutStart, outPos, streamOutCount);
                        return HandleInsufficientBitsForCopy(bitBuf, bitCount, isFinalBlock);
                    }

                    ulong distBitsView = copyBits >> lenTotalBits;
                    ushort distEntry = distanceTable[(int)(distBitsView & HuffmanTables.DistanceTableMask)];
                    int distHigh = distEntry & 0xFF;
                    int distCodeBits = distEntry >> 8;
                    int extraDistBits = copyLength == 2 ? 2 : dictBits;
                    int distTotalBits = distCodeBits + extraDistBits;

                    if (availAfterLen < distCodeBits || availAfterLen < distTotalBits)
                    {
                        CommitWindow(output, streamOutStart, outPos, streamOutCount);
                        return HandleInsufficientBitsForCopy(bitBuf, bitCount, isFinalBlock);
                    }

                    int extraDistMask = copyLength == 2 ? 3 : dictMask;
                    int extraDist = (int)((distBitsView >> distCodeBits) & (uint)extraDistMask);
                    int copyDistance = (distHigh << extraDistBits) + extraDist + 1;

                    if (copyDistance > streamOutCount)
                    {
                        CommitWindow(output, streamOutStart, outPos, streamOutCount);
                        _bitBuffer = bitBuf;
                        _bitCount = bitCount;
                        _error = BlastErrorReason.DistanceTooFarBack;
                        _phase = DecoderPhase.Faulted;
                        return DecodeStatus.InvalidData;
                    }

                    if (outPos >= outLen)
                    {
                        CommitWindow(output, streamOutStart, outPos, streamOutCount);
                        RewindWholeBytes(ref bitBuf, ref bitCount, ref inPos);
                        _bitBuffer = bitBuf;
                        _bitCount = bitCount;
                        return DecodeStatus.OutputFull;
                    }

                    // Consume the entire copy token now that we know it is valid and at least 1 byte fits.
                    int totalTokenBits = 1 + lenTotalBits + distTotalBits;
                    bitBuf >>= totalTokenBits;
                    bitCount -= totalTokenBits;

                    int availableOut = outLen - outPos;
                    if (copyLength <= availableOut)
                    {
                        CopyToOutput(output, ref outPos, streamOutStart, copyDistance, copyLength);
                        if (streamOutCount < MaxWindow)
                        {
                            streamOutCount += copyLength;
                            if (streamOutCount > MaxWindow)
                            {
                                streamOutCount = MaxWindow;
                            }
                        }

                        continue;
                    }
                    else
                    {
                        // Partial copy: fill remaining output space, save remainder in DrainPendingCopy.
                        CopyToOutput(output, ref outPos, streamOutStart, copyDistance, availableOut);
                        if (streamOutCount < MaxWindow)
                        {
                            streamOutCount += availableOut;
                            if (streamOutCount > MaxWindow)
                            {
                                streamOutCount = MaxWindow;
                            }
                        }

                        CommitWindow(output, streamOutStart, outPos, streamOutCount);
                        RewindWholeBytes(ref bitBuf, ref bitCount, ref inPos);
                        _bitBuffer = bitBuf;
                        _bitCount = bitCount;
                        _pendingLength = copyLength - availableOut;
                        _pendingDistance = copyDistance;
                        _phase = DecoderPhase.DrainPendingCopy;
                        return DecodeStatus.OutputFull;
                    }
                }
            }
        }

        /// <summary>
        /// Decodes a copy token or end-of-stream marker on the hot path.
        /// Returns <c>true</c> if the token loop must exit immediately (end-of-stream or fault).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool DecodeHotCopy(
            Span<byte> output,
            ref byte outBase,
            ref uint lenTableRef,
            ref ushort distTableRef,
            ref ulong bitBuf,
            ref int bitCount,
            ref int inPos,
            ref int outPos,
            ref int streamOutCount,
            int streamOutStart,
            int dictBits,
            int dictMask,
            out DecodeStatus exitStatus)
        {
            ulong copyBits = bitBuf >> 1;
            uint lenEntry = Unsafe.Add(ref lenTableRef, (int)(copyBits & HuffmanTables.LengthTableMask));
            int lenCodeBits = (int)(lenEntry & 0x0F);
            int lenExtraBits = (int)((lenEntry >> 4) & 0x0F);
            int lenTotalBits = (int)((lenEntry >> 8) & 0xFF);
            int copyLength = (int)(lenEntry >> 16);

            if (lenExtraBits != 0)
            {
                copyLength += (int)((copyBits >> lenCodeBits) & ((1UL << lenExtraBits) - 1UL));
            }

            if (copyLength == EndOfStreamLength)
            {
                bitBuf >>= lenTotalBits + 1;
                bitCount -= lenTotalBits + 1;

                // Rewind whole prefetched bytes back into input and discard intra-byte padding.
                inPos -= bitCount >> 3;
                _bitBuffer = 0;
                _bitCount = 0;
                _windowPos = 0;
                _streamOutputCount = 0;
                _phase = DecoderPhase.StreamBoundary;
                exitStatus = DecodeStatus.Done;
                return true;
            }

            ulong distBitsView = copyBits >> lenTotalBits;
            ushort distEntry = Unsafe.Add(ref distTableRef, (int)(distBitsView & HuffmanTables.DistanceTableMask));
            int distHigh = distEntry & 0xFF;
            int distCodeBits = distEntry >> 8;

            int extraDistBits = copyLength == 2 ? 2 : dictBits;
            int extraDistMask = copyLength == 2 ? 3 : dictMask;
            int extraDist = (int)((distBitsView >> distCodeBits) & (uint)extraDistMask);
            int copyDistance = (distHigh << extraDistBits) + extraDist + 1;

            if (copyDistance > streamOutCount)
            {
                // Fault: commit all bytes decoded before this invalid token.
                CommitWindow(output, streamOutStart, outPos, streamOutCount);
                _bitBuffer = bitBuf;
                _bitCount = bitCount;
                _error = BlastErrorReason.DistanceTooFarBack;
                _phase = DecoderPhase.Faulted;
                exitStatus = DecodeStatus.InvalidData;
                return true;
            }

            int totalTokenBits = 1 + lenTotalBits + distCodeBits + extraDistBits;
            bitBuf >>= totalTokenBits;
            bitCount -= totalTokenBits;

            CopyToOutputFast(output, ref outBase, ref outPos, streamOutStart, copyDistance, copyLength);
            if (streamOutCount < MaxWindow)
            {
                streamOutCount += copyLength;
                if (streamOutCount > MaxWindow)
                {
                    streamOutCount = MaxWindow;
                }
            }

            exitStatus = default;
            return false;
        }

        /// <summary>
        /// Handles input exhaustion at a symbol boundary where the next token starts with flag 0
        /// (a literal) and fewer bits remain than required to complete the symbol.
        /// Implements #20 missing end-marker rules when <paramref name="isFinalBlock"/> is true.
        /// </summary>
        private DecodeStatus HandleInsufficientBitsAtSymbolBoundary(
            ulong bitBuf,
            int bitCount,
            bool isFinalBlock)
        {
            _bitBuffer = bitBuf;
            _bitCount = bitCount;

            if (!isFinalBlock)
            {
                return DecodeStatus.NeedMoreInput;
            }

            // Issue #20 rule: 1..7 trailing zero bits in the final byte at a symbol boundary
            // constitute clean zero padding when missing end markers are permitted.
            // If bitCount >= 8, an unconsumed whole byte was present (e.g., header + 0x00),
            // which is a truncated all-zero symbol and must fail.
            if (_allowMissingEndMarker && bitCount <= 7 && bitBuf == 0UL)
            {
                _bitBuffer = 0;
                _bitCount = 0;
                _windowPos = 0;
                _streamOutputCount = 0;
                _phase = DecoderPhase.Done;
                return DecodeStatus.Done;
            }

            _error = BlastErrorReason.UnexpectedEndOfInput;
            _phase = DecoderPhase.Faulted;
            return DecodeStatus.InvalidData;
        }

        /// <summary>
        /// Handles input exhaustion while attempting to read a copy/end-of-stream token
        /// (which begins with a non-zero 1 flag bit, so can never be clean zero padding).
        /// </summary>
        private DecodeStatus HandleInsufficientBitsForCopy(
            ulong bitBuf,
            int bitCount,
            bool isFinalBlock)
        {
            _bitBuffer = bitBuf;
            _bitCount = bitCount;

            if (!isFinalBlock)
            {
                return DecodeStatus.NeedMoreInput;
            }

            _error = BlastErrorReason.UnexpectedEndOfInput;
            _phase = DecoderPhase.Faulted;
            return DecodeStatus.InvalidData;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void RewindWholeBytes(ref ulong bitBuf, ref int bitCount, ref int inPos)
        {
            int wholeBytes = bitCount >> 3;
            if (wholeBytes > 0 && wholeBytes <= inPos)
            {
                inPos -= wholeBytes;
                bitCount &= 7;
                bitBuf &= (1UL << bitCount) - 1UL;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void AdvanceStreamOutputCount(int written)
        {
            if (_streamOutputCount < MaxWindow)
            {
                _streamOutputCount += written;
                if (_streamOutputCount > MaxWindow)
                {
                    _streamOutputCount = MaxWindow;
                }
            }
        }

        private void CommitWindow(Span<byte> output, int streamOutStart, int outPos, int streamOutCount)
        {
            _streamOutputCount = streamOutCount;
            int produced = outPos - streamOutStart;
            if (produced > 0)
            {
                UpdateWindowFromOutput(output.Slice(streamOutStart, produced));
            }
        }

        private void UpdateWindowFromOutput(ReadOnlySpan<byte> produced)
        {
            int count = produced.Length;
            if (count == 0)
            {
                return;
            }

            byte[] window = EnsureWindow();

            if (count >= MaxWindow)
            {
                produced.Slice(count - MaxWindow, MaxWindow).CopyTo(window);
                _windowPos = 0;
                return;
            }

            int tailSpace = MaxWindow - _windowPos;
            if (count <= tailSpace)
            {
                produced.CopyTo(window.AsSpan(_windowPos, count));
                _windowPos = (_windowPos + count) & WindowMask;
            }
            else
            {
                produced.Slice(0, tailSpace).CopyTo(window.AsSpan(_windowPos, tailSpace));
                int wrap = count - tailSpace;
                produced.Slice(tailSpace, wrap).CopyTo(window.AsSpan(0, wrap));
                _windowPos = wrap;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private byte[] EnsureWindow()
        {
            byte[] window = _window;
            if (window == null)
            {
                window = ArrayPool<byte>.Shared.Rent(MaxWindow);
                _window = window;
                _ownsWindow = true;
            }

            return window;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void CopyToOutputFast(
            Span<byte> output,
            ref byte outBase,
            ref int outPos,
            int streamOutStart,
            int distance,
            int length)
        {
            int currentSpanBytes = outPos - streamOutStart;
            if (distance <= currentSpanBytes)
            {
                // Entire copy source begins inside the current output span.
                int srcPos = outPos - distance;
                if (distance == 1)
                {
                    byte fill = Unsafe.Add(ref outBase, srcPos);
                    output.Slice(outPos, length).Fill(fill);
                    outPos += length;
                    return;
                }

                if (distance >= length)
                {
                    // Non-overlapping block copy within output.
                    Unsafe.CopyBlockUnaligned(
                        ref Unsafe.Add(ref outBase, outPos),
                        ref Unsafe.Add(ref outBase, srcPos),
                        (uint)length);
                    outPos += length;
                    return;
                }

                // Overlapping copy (1 < distance < length): seed `distance` bytes then double-copy.
                Unsafe.CopyBlockUnaligned(
                    ref Unsafe.Add(ref outBase, outPos),
                    ref Unsafe.Add(ref outBase, srcPos),
                    (uint)distance);
                int copied = distance;
                int dstStart = outPos;
                outPos += distance;
                int remaining = length - distance;

                while (remaining > 0)
                {
                    int chunk = copied <= remaining ? copied : remaining;
                    Unsafe.CopyBlockUnaligned(
                        ref Unsafe.Add(ref outBase, outPos),
                        ref Unsafe.Add(ref outBase, dstStart),
                        (uint)chunk);
                    outPos += chunk;
                    copied += chunk;
                    remaining -= chunk;
                }

                return;
            }

            // Copy starts inside the circular history window (and may cross into current output span).
            CopyFromWindowAndOutput(output, ref outPos, streamOutStart, distance, length);
        }

        private void CopyToOutput(
            Span<byte> output,
            ref int outPos,
            int streamOutStart,
            int distance,
            int length)
        {
            int currentSpanBytes = outPos - streamOutStart;
            if (distance <= currentSpanBytes)
            {
                int srcPos = outPos - distance;
                if (distance == 1)
                {
                    output.Slice(outPos, length).Fill(output[srcPos]);
                    outPos += length;
                    return;
                }

                if (distance >= length)
                {
                    output.Slice(srcPos, length).CopyTo(output.Slice(outPos, length));
                    outPos += length;
                    return;
                }

                // Overlapping copy within output span.
                output.Slice(srcPos, distance).CopyTo(output.Slice(outPos, distance));
                int dstStart = outPos;
                int copied = distance;
                outPos += distance;
                int remaining = length - distance;

                while (remaining > 0)
                {
                    int chunk = copied <= remaining ? copied : remaining;
                    output.Slice(dstStart, chunk).CopyTo(output.Slice(outPos, chunk));
                    outPos += chunk;
                    copied += chunk;
                    remaining -= chunk;
                }

                return;
            }

            CopyFromWindowAndOutput(output, ref outPos, streamOutStart, distance, length);
        }

        private void CopyFromWindowAndOutput(
            Span<byte> output,
            ref int outPos,
            int streamOutStart,
            int distance,
            int length)
        {
            // Bytes before streamOutStart live in the circular window ending at _windowPos.
            byte[] window = _window;
            int currentSpanBytes = outPos - streamOutStart;
            int beforeSpan = distance - currentSpanBytes; // > 0
            int winReadPos = (_windowPos - beforeSpan) & WindowMask;

            int fromWindow = length <= beforeSpan ? length : beforeSpan;
            int firstPart = MaxWindow - winReadPos;
            if (fromWindow <= firstPart)
            {
                window.AsSpan(winReadPos, fromWindow).CopyTo(output.Slice(outPos, fromWindow));
                outPos += fromWindow;
            }
            else
            {
                window.AsSpan(winReadPos, firstPart).CopyTo(output.Slice(outPos, firstPart));
                outPos += firstPart;
                int secondPart = fromWindow - firstPart;
                window.AsSpan(0, secondPart).CopyTo(output.Slice(outPos, secondPart));
                outPos += secondPart;
            }

            int remaining = length - fromWindow;
            if (remaining > 0)
            {
                // Remainder reads sequentially from streamOutStart onward (which is now in output,
                // possibly overlapping what was just written from the window).
                int srcPos = streamOutStart;
                while (remaining > 0)
                {
                    int avail = outPos - srcPos;
                    int chunk = avail <= remaining ? avail : remaining;
                    output.Slice(srcPos, chunk).CopyTo(output.Slice(outPos, chunk));
                    srcPos += chunk;
                    outPos += chunk;
                    remaining -= chunk;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong ReadUInt64LittleEndian(ref byte source)
        {
            ulong value = Unsafe.ReadUnaligned<ulong>(ref source);
            if (!BitConverter.IsLittleEndian)
            {
                value = BinaryPrimitives.ReverseEndianness(value);
            }

            return value;
        }
    }

    internal static class ArrayDataReferenceHelper
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ref T GetArrayDataReferenceCompat<T>(this T[] array)
        {
#if NET
            return ref MemoryMarshal.GetArrayDataReference(array);
#else
            return ref array[0];
#endif
        }
    }
}
