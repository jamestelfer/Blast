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

        // Bytes a scratch-mode copy may write past its end (32-byte steps, rounded up).
        private const int ScratchCopyOvershoot = 32;

        // Flag bits of six consecutive 9-bit binary literal tokens (bits 0, 9, 18, 27, 36, 45).
        private const ulong BinaryBatchFlagMask =
            (1UL << 0) | (1UL << 9) | (1UL << 18) | (1UL << 27) | (1UL << 36) | (1UL << 45);

        private enum FastExit : byte
        {
            SlowPath = 0,
            EndOfStream = 1,
            Fault = 2,
            WindowCopy = 3
        }

        // Marker types that specialise the hot loop per literal mode and output mode.
        private struct BinaryLiterals
        {
        }

        private struct AsciiLiterals
        {
        }

        // The output span is a decoder-owned buffer: bytes beyond bytesWritten may be overwritten.
        private struct ScratchOutput
        {
        }

        // The output span belongs to the caller: no byte beyond bytesWritten is ever written.
        private struct ExactOutput
        {
        }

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
        private bool _outputIsScratch;

        private BlastErrorReason _error;

        public BlastErrorReason ErrorReason => _error;

        /// <summary>
        /// Initialises the decoder core with default options (<c>multiStream = true</c>,
        /// <c>allowMissingEndMarker = true</c>) and an optional caller-owned 4 KB history buffer.
        /// Set <paramref name="outputIsScratch"/> only when every output span passed to
        /// <see cref="Decode"/> is a decoder-owned buffer: the hot loop may then overwrite up to
        /// <see cref="ScratchCopyOvershoot"/> bytes beyond <c>bytesWritten</c> (never beyond the
        /// span) to use wider copies.
        /// </summary>
        public static BlastDecoderCore Create(
            byte[] window = null,
            bool multiStream = true,
            bool allowMissingEndMarker = true,
            bool outputIsScratch = false)
        {
            BlastDecoderCore core = default;
            if (window != null && window.Length >= MaxWindow)
            {
                core._window = window;
            }

            core._ownsWindow = false;
            core._multiStream = multiStream;
            core._allowMissingEndMarker = allowMissingEndMarker;
            core._outputIsScratch = outputIsScratch;
            core._phase = DecoderPhase.ReadLiteralFlag;
            return core;
        }

        /// <summary>
        /// Returns any internally rented history buffer to <see cref="ArrayPool{T}.Shared"/>
        /// and clears the core's window reference. Safe to call multiple times or when a
        /// caller-owned window was supplied.
        /// </summary>
        public void Dispose()
        {
            if (_ownsWindow && _window != null)
            {
                ArrayPool<byte>.Shared.Return(_window, clearArray: false);
                _ownsWindow = false;
            }

            _window = null;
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

                            outPos = CopyToOutput(output, outPos, streamOutStart, _pendingDistance, toCopy);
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
            int streamOutStart = outPos;

            // Virtual output position of the oldest byte still reachable by a copy. History before
            // streamOutStart lives in the window, so histBase may be negative. A copy distance is
            // valid exactly when it does not exceed outPos - histBase, compared as uint because
            // that difference exceeds int.MaxValue for outputs within MaxWindow bytes of 2 GiB.
            int histBase = streamOutStart - _streamOutputCount;

            // Hot loop: guaranteed >= 8 unread input bytes and enough free output for the longest copy.
            while (input.Length - inPos >= 8 && output.Length - outPos >= MaxCopyLength + ScratchCopyOvershoot)
            {
                FastExit exit;
                if (_codedLiterals)
                {
                    exit = _outputIsScratch
                        ? RunFastLoop<AsciiLiterals, ScratchOutput>(input, output, ref inPos, ref outPos, streamOutStart, histBase)
                        : RunFastLoop<AsciiLiterals, ExactOutput>(input, output, ref inPos, ref outPos, streamOutStart, histBase);
                }
                else
                {
                    exit = _outputIsScratch
                        ? RunFastLoop<BinaryLiterals, ScratchOutput>(input, output, ref inPos, ref outPos, streamOutStart, histBase)
                        : RunFastLoop<BinaryLiterals, ExactOutput>(input, output, ref inPos, ref outPos, streamOutStart, histBase);
                }

                if (exit == FastExit.WindowCopy)
                {
                    // The fast loop stays call-free by handing copies that reach into the history
                    // window back here; the token is already consumed and its distance validated.
                    outPos = CopyFromWindowAndOutput(output, outPos, streamOutStart, _pendingDistance, _pendingLength);
                    _pendingDistance = 0;
                    _pendingLength = 0;
                    continue;
                }

                if (exit == FastExit.EndOfStream)
                {
                    return DecodeStatus.Done;
                }

                if (exit == FastExit.Fault)
                {
                    return DecodeStatus.InvalidData;
                }

                break;
            }

            return RunSlowLoop(input, output, ref inPos, ref outPos, streamOutStart, histBase, isFinalBlock);
        }

        /// <summary>
        /// Decodes tokens while at least 8 input bytes remain and the output can absorb the longest
        /// copy (plus <see cref="ScratchCopyOvershoot"/> in scratch mode). All hot state lives in
        /// locals and is written back once on exit. The bit buffer is refilled unconditionally at the
        /// top of every iteration, which leaves 56..63 valid bits: enough for one 30-bit copy token,
        /// six 9-bit binary literals or four 14-bit coded literals.
        /// </summary>
        private FastExit RunFastLoop<TLiterals, TOutput>(
            ReadOnlySpan<byte> input,
            Span<byte> output,
            ref int inPosRef,
            ref int outPosRef,
            int streamOutStart,
            int histBase)
            where TLiterals : struct
            where TOutput : struct
        {
            int inPos = inPosRef;
            int outPos = outPosRef;
            ulong bitBuf = _bitBuffer;
            int bitCount = _bitCount;

            ref byte inBase = ref MemoryMarshal.GetReference(input);
            ref byte outBase = ref MemoryMarshal.GetReference(output);
            ref uint lenTableRef = ref HuffmanTables.LengthTable.GetArrayDataReferenceCompat();
            ref uint distTableRef = ref Unsafe.Add(
                ref HuffmanTables.DistanceTables.GetArrayDataReferenceCompat(),
                (_dictBits - 4) * HuffmanTables.DistanceTableStride);
            ref byte litTableBytes = ref Unsafe.As<ushort, byte>(ref HuffmanTables.LiteralDirectTable.GetArrayDataReferenceCompat());

            int fastInLimit = input.Length - 8;
            int fastOutLimit = output.Length - MaxCopyLength
                - (typeof(TOutput) == typeof(ScratchOutput) ? ScratchCopyOvershoot : 0);

            FastExit exit = FastExit.SlowPath;

            while (inPos <= fastInLimit && outPos <= fastOutLimit)
            {
                // Branch-free refill: top the buffer up to 56..63 bits from the next eight bytes.
                bitBuf |= ReadUInt64LittleEndian(ref Unsafe.Add(ref inBase, inPos)) << bitCount;
                inPos += (63 - bitCount) >> 3;
                bitCount |= 56;

                if ((bitBuf & 1UL) == 0UL)
                {
                    ref byte dst = ref Unsafe.Add(ref outBase, outPos);
                    if (typeof(TLiterals) == typeof(BinaryLiterals))
                    {
                        if ((bitBuf & BinaryBatchFlagMask) == 0UL)
                        {
                            // Six consecutive 9-bit literals (54 bits) are buffered.
                            dst = (byte)(bitBuf >> 1);
                            Unsafe.Add(ref dst, 1) = (byte)(bitBuf >> 10);
                            Unsafe.Add(ref dst, 2) = (byte)(bitBuf >> 19);
                            Unsafe.Add(ref dst, 3) = (byte)(bitBuf >> 28);
                            Unsafe.Add(ref dst, 4) = (byte)(bitBuf >> 37);
                            Unsafe.Add(ref dst, 5) = (byte)(bitBuf >> 46);
                            bitBuf >>= 54;
                            bitCount -= 54;
                            outPos += 6;
                            continue;
                        }

                        // At least one of the six flag positions is set, so this drains at most
                        // five literals (45 bits) before reaching a copy flag.
                        int n = 0;
                        do
                        {
                            Unsafe.Add(ref dst, n++) = (byte)(bitBuf >> 1);
                            bitBuf >>= 9;
                            bitCount -= 9;
                        }
                        while ((bitBuf & 1UL) == 0UL);

                        outPos += n;
                        continue;
                    }
                    else
                    {
                        // Up to four coded literals (at most 14 bits each including the flag).
                        // Entry bits 0..5 hold the flag + code length, so shifting by the entry
                        // consumes the whole literal (C# masks 64-bit shift counts to six bits).
                        uint entry = LiteralEntry(ref litTableBytes, bitBuf);
                        bitBuf >>= (int)entry;
                        bitCount -= (int)(entry & 0xFF);
                        dst = (byte)(entry >> 8);
                        if ((bitBuf & 1UL) != 0UL)
                        {
                            outPos += 1;
                            continue;
                        }

                        entry = LiteralEntry(ref litTableBytes, bitBuf);
                        bitBuf >>= (int)entry;
                        bitCount -= (int)(entry & 0xFF);
                        Unsafe.Add(ref dst, 1) = (byte)(entry >> 8);
                        if ((bitBuf & 1UL) != 0UL)
                        {
                            outPos += 2;
                            continue;
                        }

                        entry = LiteralEntry(ref litTableBytes, bitBuf);
                        bitBuf >>= (int)entry;
                        bitCount -= (int)(entry & 0xFF);
                        Unsafe.Add(ref dst, 2) = (byte)(entry >> 8);
                        if ((bitBuf & 1UL) != 0UL)
                        {
                            outPos += 3;
                            continue;
                        }

                        entry = LiteralEntry(ref litTableBytes, bitBuf);
                        bitBuf >>= (int)entry;
                        bitCount -= (int)(entry & 0xFF);
                        Unsafe.Add(ref dst, 3) = (byte)(entry >> 8);
                        outPos += 4;
                        continue;
                    }
                }

                // Copy token: length symbol and extra bits, then distance symbol and low bits.
                uint lenEntry = Unsafe.Add(ref lenTableRef, (int)bitBuf & HuffmanTables.LengthTokenMask);
                int copyLength = (int)(lenEntry >> HuffmanTables.LengthBaseShift)
                    + (int)((uint)(bitBuf >> (int)(lenEntry >> HuffmanTables.LengthExtraOffsetShift))
                        & ((lenEntry >> HuffmanTables.LengthMaskShift) & 0xFF));
                bitBuf >>= (int)lenEntry;
                bitCount -= (int)(lenEntry & 0x3F);

                if (copyLength == EndOfStreamLength)
                {
                    exit = FastExit.EndOfStream;
                    break;
                }

                // Select the distance table half from the length entry alone, off the bit buffer chain.
                ref uint distHalfRef = ref Unsafe.Add(ref distTableRef, (int)(lenEntry & HuffmanTables.LengthLen2Flag));
                uint distEntry = Unsafe.Add(ref distHalfRef, (int)bitBuf & HuffmanTables.DistanceTableMask);
                int copyDistance = (int)(distEntry >> HuffmanTables.DistanceBaseShift)
                    + (int)((uint)(bitBuf >> (int)(distEntry >> HuffmanTables.DistanceLowOffsetShift))
                        & ((distEntry >> HuffmanTables.DistanceMaskShift) & 0x3F));
                bitBuf >>= (int)distEntry;
                bitCount -= (int)(distEntry & 0x3F);

                if (copyDistance <= outPos - streamOutStart)
                {
                    CopyMatch<TOutput>(ref Unsafe.Add(ref outBase, outPos), copyDistance, copyLength);
                    outPos += copyLength;
                    continue;
                }

                exit = (uint)copyDistance > (uint)(outPos - histBase) ? FastExit.Fault : FastExit.WindowCopy;
                _pendingDistance = copyDistance;
                _pendingLength = copyLength;
                break;
            }

            inPosRef = inPos;
            outPosRef = outPos;

            if (exit == FastExit.SlowPath || exit == FastExit.WindowCopy)
            {
                _bitBuffer = bitBuf;
                _bitCount = bitCount;
            }
            else if (exit == FastExit.EndOfStream)
            {
                FinishStreamAtEndMarker(bitCount, ref inPosRef);
            }
            else
            {
                // Fault: commit all bytes decoded before this invalid token.
                _pendingDistance = 0;
                _pendingLength = 0;
                CommitWindow(output, streamOutStart, outPos, histBase);
                _bitBuffer = bitBuf;
                _bitCount = bitCount;
                _error = BlastErrorReason.DistanceTooFarBack;
                _phase = DecoderPhase.Faulted;
            }

            return exit;
        }

        /// <summary>
        /// Slow / tail loop: handles small input tails (&lt; 8 bytes), small output space, exact bit
        /// availability checks, OutputFull suspension, and #20 missing end-marker checks.
        /// </summary>
        private DecodeStatus RunSlowLoop(
            ReadOnlySpan<byte> input,
            Span<byte> output,
            ref int inPosRef,
            ref int outPosRef,
            int streamOutStart,
            int histBase,
            bool isFinalBlock)
        {
            int inPos = inPosRef;
            int outPos = outPosRef;
            int inLen = input.Length;
            int outLen = output.Length;
            ulong bitBuf = _bitBuffer;
            int bitCount = _bitCount;
            bool codedLiterals = _codedLiterals;
            ushort[] litTable = HuffmanTables.LiteralDirectTable;
            uint[] lengthTable = HuffmanTables.LengthTable;
            uint[] distanceTables = HuffmanTables.DistanceTables;
            int distTableStart = (_dictBits - 4) * HuffmanTables.DistanceTableStride;
            DecodeStatus status;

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
                    CommitWindow(output, streamOutStart, outPos, histBase);
                    _bitBuffer = 0;
                    _bitCount = 0;

                    if (!isFinalBlock)
                    {
                        status = DecodeStatus.NeedMoreInput;
                    }
                    else if (_allowMissingEndMarker)
                    {
                        _windowPos = 0;
                        _streamOutputCount = 0;
                        _phase = DecoderPhase.Done;
                        status = DecodeStatus.Done;
                    }
                    else
                    {
                        _error = BlastErrorReason.UnexpectedEndOfInput;
                        _phase = DecoderPhase.Faulted;
                        status = DecodeStatus.InvalidData;
                    }

                    break;
                }

                if ((bitBuf & 1UL) == 0UL)
                {
                    // Literal token.
                    int literalBits;
                    byte lit;
                    if (!codedLiterals)
                    {
                        literalBits = 9;
                        lit = (byte)(bitBuf >> 1);
                    }
                    else
                    {
                        // Coded ASCII literal (4..13 code bits after the 1-bit flag).
                        if (bitCount < 5)
                        {
                            CommitWindow(output, streamOutStart, outPos, histBase);
                            status = HandleInsufficientBits(bitBuf, bitCount, isFinalBlock, allowZeroPadding: true);
                            break;
                        }

                        ushort entry = litTable[(int)((bitBuf >> 1) & HuffmanTables.LiteralDirectMask)];
                        literalBits = entry & 0xFF;
                        lit = (byte)(entry >> 8);
                    }

                    if (bitCount < literalBits)
                    {
                        CommitWindow(output, streamOutStart, outPos, histBase);
                        status = HandleInsufficientBits(bitBuf, bitCount, isFinalBlock, allowZeroPadding: true);
                        break;
                    }

                    if (outPos >= outLen)
                    {
                        CommitWindow(output, streamOutStart, outPos, histBase);
                        RewindWholeBytes(ref bitBuf, ref bitCount, ref inPos);
                        _bitBuffer = bitBuf;
                        _bitCount = bitCount;
                        status = DecodeStatus.OutputFull;
                        break;
                    }

                    bitBuf >>= literalBits;
                    bitCount -= literalBits;
                    output[outPos++] = lit;
                    continue;
                }

                // Copy token or end-of-stream marker (starts with flag bit 1).
                if (bitCount < 3)
                {
                    CommitWindow(output, streamOutStart, outPos, histBase);
                    status = HandleInsufficientBits(bitBuf, bitCount, isFinalBlock, allowZeroPadding: false);
                    break;
                }

                uint lenEntry = lengthTable[(int)bitBuf & HuffmanTables.LengthTokenMask];
                int lenBits = (int)(lenEntry & 0x3F);

                // Wait until the flag, the full length code and its extra bits are available.
                if (bitCount < lenBits)
                {
                    CommitWindow(output, streamOutStart, outPos, histBase);
                    status = HandleInsufficientBits(bitBuf, bitCount, isFinalBlock, allowZeroPadding: false);
                    break;
                }

                int copyLength = (int)(lenEntry >> HuffmanTables.LengthBaseShift)
                    + (int)((uint)(bitBuf >> (int)((lenEntry >> HuffmanTables.LengthExtraOffsetShift) & 0x3F))
                        & ((lenEntry >> HuffmanTables.LengthMaskShift) & 0xFF));

                if (copyLength == EndOfStreamLength)
                {
                    FinishStreamAtEndMarker(bitCount - lenBits, ref inPos);
                    status = DecodeStatus.Done;
                    break;
                }

                int availAfterLen = bitCount - lenBits;
                if (availAfterLen < 2)
                {
                    CommitWindow(output, streamOutStart, outPos, histBase);
                    status = HandleInsufficientBits(bitBuf, bitCount, isFinalBlock, allowZeroPadding: false);
                    break;
                }

                ulong distBitsView = bitBuf >> lenBits;
                uint distEntry = distanceTables[distTableStart
                    + (int)(((uint)distBitsView & HuffmanTables.DistanceTableMask) | (lenEntry & HuffmanTables.LengthLen2Flag))];
                int distBits = (int)(distEntry & 0x3F);

                if (availAfterLen < distBits)
                {
                    CommitWindow(output, streamOutStart, outPos, histBase);
                    status = HandleInsufficientBits(bitBuf, bitCount, isFinalBlock, allowZeroPadding: false);
                    break;
                }

                int copyDistance = (int)(distEntry >> HuffmanTables.DistanceBaseShift)
                    + (int)((uint)(distBitsView >> (int)((distEntry >> HuffmanTables.DistanceLowOffsetShift) & 0x3F))
                        & ((distEntry >> HuffmanTables.DistanceMaskShift) & 0x3F));

                if ((uint)copyDistance > (uint)(outPos - histBase))
                {
                    CommitWindow(output, streamOutStart, outPos, histBase);
                    _bitBuffer = bitBuf;
                    _bitCount = bitCount;
                    _error = BlastErrorReason.DistanceTooFarBack;
                    _phase = DecoderPhase.Faulted;
                    status = DecodeStatus.InvalidData;
                    break;
                }

                if (outPos >= outLen)
                {
                    CommitWindow(output, streamOutStart, outPos, histBase);
                    RewindWholeBytes(ref bitBuf, ref bitCount, ref inPos);
                    _bitBuffer = bitBuf;
                    _bitCount = bitCount;
                    status = DecodeStatus.OutputFull;
                    break;
                }

                // Consume the entire copy token now that it is valid and at least 1 byte fits.
                int totalTokenBits = lenBits + distBits;
                bitBuf >>= totalTokenBits;
                bitCount -= totalTokenBits;

                int availableOut = outLen - outPos;
                if (copyLength <= availableOut)
                {
                    outPos = CopyToOutput(output, outPos, streamOutStart, copyDistance, copyLength);
                    continue;
                }

                // Partial copy: fill remaining output space, save remainder in DrainPendingCopy.
                outPos = CopyToOutput(output, outPos, streamOutStart, copyDistance, availableOut);
                CommitWindow(output, streamOutStart, outPos, histBase);
                RewindWholeBytes(ref bitBuf, ref bitCount, ref inPos);
                _bitBuffer = bitBuf;
                _bitCount = bitCount;
                _pendingLength = copyLength - availableOut;
                _pendingDistance = copyDistance;
                _phase = DecoderPhase.DrainPendingCopy;
                status = DecodeStatus.OutputFull;
                break;
            }

            inPosRef = inPos;
            outPosRef = outPos;
            return status;
        }

        /// <summary>
        /// Completes the active stream at an end-of-stream marker: rewinds any whole prefetched
        /// bytes back into <paramref name="inPos"/>, discards intra-byte padding bits, and resets
        /// per-stream window state.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void FinishStreamAtEndMarker(int remainingBits, ref int inPos)
        {
            int wholeBytes = remainingBits >> 3;
            inPos -= wholeBytes <= inPos ? wholeBytes : inPos;
            _bitBuffer = 0;
            _bitCount = 0;
            _windowPos = 0;
            _streamOutputCount = 0;
            _phase = DecoderPhase.StreamBoundary;
        }

        /// <summary>
        /// Handles input exhaustion at a symbol boundary where fewer bits remain than required to
        /// complete the symbol. Implements #20 missing end-marker rules when
        /// <paramref name="isFinalBlock"/> is true.
        /// </summary>
        private DecodeStatus HandleInsufficientBits(
            ulong bitBuf,
            int bitCount,
            bool isFinalBlock,
            bool allowZeroPadding)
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
            if (allowZeroPadding && _allowMissingEndMarker && bitCount <= 7 && bitBuf == 0UL)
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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void RewindWholeBytes(ref ulong bitBuf, ref int bitCount, ref int inPos)
        {
            int wholeBytes = bitCount >> 3;
            int rewind = wholeBytes <= inPos ? wholeBytes : inPos;
            if (rewind > 0)
            {
                inPos -= rewind;
                bitCount -= rewind << 3;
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

        /// <summary>
        /// Records the history reachable after this call (capped at <see cref="MaxWindow"/>) and
        /// appends the bytes produced since <paramref name="streamOutStart"/> to the window.
        /// </summary>
        private void CommitWindow(Span<byte> output, int streamOutStart, int outPos, int histBase)
        {
            uint history = (uint)(outPos - histBase);
            _streamOutputCount = history < MaxWindow ? (int)history : MaxWindow;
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

        /// <summary>
        /// Copies <paramref name="length"/> (2..518) bytes from <paramref name="distance"/> bytes back
        /// to <paramref name="dst"/>, where the whole source lies in already-written output. Chunked
        /// copies are correct for overlapping sources because each chunk is read only after the
        /// previous chunk has been stored, and every chunk is no wider than the distance.
        /// In <see cref="ScratchOutput"/> mode the final chunk may write up to
        /// <see cref="ScratchCopyOvershoot"/> bytes past the end of the copy; in
        /// <see cref="ExactOutput"/> mode no byte past the end is touched.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void CopyMatch<TOutput>(ref byte dst, int distance, int length)
            where TOutput : struct
        {
            ref byte src = ref Unsafe.Subtract(ref dst, distance);
            bool scratch = typeof(TOutput) == typeof(ScratchOutput);

            if (distance >= 16)
            {
                if (scratch)
                {
                    // Two sequential 16-byte chunks per step stay correct for any distance of at
                    // least 16, and a 32-byte first step covers most copies without a loop.
                    Copy16(ref dst, ref src, 0);
                    Copy16(ref dst, ref src, 16);
                    if (length > 32)
                    {
                        int i = 32;
                        do
                        {
                            Copy16(ref dst, ref src, i);
                            Copy16(ref dst, ref src, i + 16);
                            i += 32;
                        }
                        while (i < length);
                    }

                    return;
                }

                if (length >= 16)
                {
                    int i = 0;
                    while (length - i > 16)
                    {
                        Copy16(ref dst, ref src, i);
                        i += 16;
                    }

                    Copy16(ref dst, ref src, length - 16);
                    return;
                }

                CopyShortExact(ref dst, ref src, length);
                return;
            }

            if (distance >= 8)
            {
                if (scratch)
                {
                    int i = 0;
                    do
                    {
                        Copy8(ref dst, ref src, i);
                        i += 8;
                    }
                    while (i < length);

                    return;
                }

                if (length >= 8)
                {
                    int i = 0;
                    while (length - i > 8)
                    {
                        Copy8(ref dst, ref src, i);
                        i += 8;
                    }

                    Copy8(ref dst, ref src, length - 8);
                    return;
                }

                CopyShortExact(ref dst, ref src, length);
                return;
            }

            CopyNearMatch<TOutput>(ref dst, distance, length);
        }

        /// <summary>
        /// Exact copy of 2..15 bytes with a distance of at least 8, using two possibly overlapping
        /// chunks that end exactly at the end of the copy.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void CopyShortExact(ref byte dst, ref byte src, int length)
        {
            if (length >= 8)
            {
                Copy8(ref dst, ref src, 0);
                Copy8(ref dst, ref src, length - 8);
            }
            else if (length >= 4)
            {
                Unsafe.WriteUnaligned(ref dst, Unsafe.ReadUnaligned<uint>(ref src));
                Unsafe.WriteUnaligned(
                    ref Unsafe.Add(ref dst, length - 4),
                    Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref src, length - 4)));
            }
            else
            {
                dst = src;
                Unsafe.Add(ref dst, 1) = Unsafe.Add(ref src, 1);
                Unsafe.Add(ref dst, length - 1) = Unsafe.Add(ref src, length - 1);
            }
        }

        /// <summary>
        /// Copy for distances 1..7, where the source overlaps the bytes being written. Call-free so
        /// that the hot loop keeps its state in registers. Scratch mode may write up to 15 bytes past
        /// the end of a distance-1 run; exact mode never writes past the end.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void CopyNearMatch<TOutput>(ref byte dst, int distance, int length)
            where TOutput : struct
        {
            if (distance == 1)
            {
                byte fill = Unsafe.Subtract(ref dst, 1);
                ulong pattern = fill * 0x0101010101010101UL;
                if (typeof(TOutput) == typeof(ScratchOutput))
                {
                    int i = 0;
                    do
                    {
                        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, i), pattern);
                        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, i + 8), pattern);
                        i += 16;
                    }
                    while (i < length);

                    return;
                }

                if (length >= 8)
                {
                    int i = 0;
                    while (length - i > 8)
                    {
                        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, i), pattern);
                        i += 8;
                    }

                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, length - 8), pattern);
                }
                else if (length >= 4)
                {
                    Unsafe.WriteUnaligned(ref dst, (uint)pattern);
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, length - 4), (uint)pattern);
                }
                else
                {
                    dst = fill;
                    Unsafe.Add(ref dst, 1) = fill;
                    Unsafe.Add(ref dst, length - 1) = fill;
                }

                return;
            }

            // Distances 2..7: once the first (stride - distance) bytes are written, the periodic run
            // extends far enough back to copy in 8-byte chunks from stride bytes back, where stride
            // is the smallest multiple of the distance that is at least 8.
            ref byte src = ref Unsafe.Subtract(ref dst, distance);
            int stride = NearStride(distance);
            int head = stride - distance;
            if (length < head + 8)
            {
                int j = 0;
                do
                {
                    Unsafe.Add(ref dst, j) = Unsafe.Add(ref src, j);
                    j++;
                }
                while (j < length);

                return;
            }

            for (int j = 0; j < head; j++)
            {
                Unsafe.Add(ref dst, j) = Unsafe.Add(ref src, j);
            }

            ref byte strideSrc = ref Unsafe.Subtract(ref dst, stride);
            int pos = head;
            while (length - pos > 8)
            {
                Copy8(ref dst, ref strideSrc, pos);
                pos += 8;
            }

            Copy8(ref dst, ref strideSrc, length - 8);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int NearStride(int distance)
        {
            // Smallest multiple of distance (2..7) that is >= 8: 8, 9, 8, 10, 12, 14.
            return distance == 3 ? 9 : distance >= 5 ? distance * 2 : 8;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Copy16(ref byte dst, ref byte src, int offset)
        {
            Unsafe.CopyBlockUnaligned(ref Unsafe.Add(ref dst, offset), ref Unsafe.Add(ref src, offset), 16);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Copy8(ref byte dst, ref byte src, int offset)
        {
            Unsafe.WriteUnaligned(
                ref Unsafe.Add(ref dst, offset),
                Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref src, offset)));
        }

        /// <summary>
        /// Exact copy used by the slow loop and pending-copy drain; accepts any length from 1.
        /// Returns the advanced output position.
        /// </summary>
        private int CopyToOutput(
            Span<byte> output,
            int outPos,
            int streamOutStart,
            int distance,
            int length)
        {
            if (distance > outPos - streamOutStart)
            {
                return CopyFromWindowAndOutput(output, outPos, streamOutStart, distance, length);
            }

            ref byte dst = ref Unsafe.Add(ref MemoryMarshal.GetReference(output), outPos);
            if (length >= 2)
            {
                CopyMatch<ExactOutput>(ref dst, distance, length);
            }
            else
            {
                dst = Unsafe.Subtract(ref dst, distance);
            }

            return outPos + length;
        }

        /// <summary>
        /// Copies a match whose source starts in the circular history window (and may continue into
        /// the current output span). Returns the advanced output position.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private int CopyFromWindowAndOutput(
            Span<byte> output,
            int outPos,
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

            return outPos;
        }

        /// <summary>
        /// Looks up the literal table entry for the coded literal token at the bottom of
        /// <paramref name="bitBuf"/>, whose flag bit must be 0.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint LiteralEntry(ref byte litTableBytes, ulong bitBuf)
        {
            // A 64-bit offset avoids a sign extension on the decode critical path.
            return Unsafe.As<byte, ushort>(ref Unsafe.AddByteOffset(
                ref litTableBytes,
                (IntPtr)(long)(bitBuf & HuffmanTables.LiteralTokenByteOffsetMask)));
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
