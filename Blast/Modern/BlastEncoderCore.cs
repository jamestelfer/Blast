// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Blast
{
    /// <summary>
    /// Internal, resumable, span-based, exception-free encoder core for the PKWare DCL implode
    /// format, implemented strictly from <c>docs/blast-protocol.md</c>.
    /// </summary>
    /// <remarks>
    /// Enforces every normative encoder constraint in <c>docs/blast-protocol.md</c>:
    /// <list type="bullet">
    /// <item><description>Valid 2-byte stream header (mode in <c>0..1</c>, <c>k</c> in <c>4..6</c>).</description></item>
    /// <item><description>Length-2 copies restricted to distances <c>1..256</c>.</description></item>
    /// <item><description>Length &gt;= 3 copies restricted to distances <c>1..(64 &lt;&lt; k)</c>.</description></item>
    /// <item><description>Copy distances never exceed the bytes emitted so far.</description></item>
    /// <item><description>Copy lengths strictly in <c>2..518</c> (519 is reserved for end of stream).</description></item>
    /// <item><description>Stream terminated by the 16-bit end-of-stream marker (<c>1 0000000 11111111</c>) and zero padding to a byte boundary, even for empty input.</description></item>
    /// </list>
    /// Never throws or catches exceptions.
    /// <para>
    /// The specification's encoder algorithm was derived from PKLib's <c>implode.c</c> by
    /// Ladislav Zezula (StormLib, MIT licence). This implementation was written without reference
    /// to that code and contains no StormLib code: see <c>LICENSE.md</c>.
    /// </para>
    /// <para>
    /// Match selection contract (relied on by the differential tests): for a position <c>q</c>
    /// with <c>n</c> bytes buffered, let <c>S</c> be every earlier position <c>c</c> in
    /// <c>[max(0, q - dictSize), q)</c> whose two bytes equal those at <c>q</c>, and let
    /// <c>L(c)</c> be the common prefix length capped at <c>min(518, n - q)</c>. With
    /// <c>M = max L</c>, the match is <c>(M, q - c)</c> for the nearest <c>c</c> with
    /// <c>L(c) = M</c> when <c>M &gt;= 3</c>; <c>(2, q - max S)</c> when <c>M = 2</c> and that
    /// distance is at most 256; otherwise no match.
    /// </para>
    /// </remarks>
    internal struct BlastEncoderCore
    {
        private const int MaxDictSize = 4096;
        private const int BlockSize = 4096;
        private const int LookaheadMargin = HuffmanEncodeTables.MaxCopyLength + 2; // 520 bytes
        private const int BufferCapacity = MaxDictSize + BlockSize + LookaheadMargin; // 8,712 bytes

        // 3-byte hash chain: heads indexed by hash, links indexed by absolute position modulo
        // ChainSize. Positions are inserted only up to the current position and links are read
        // only inside the window of at most ChainSize bytes, so a link read for a position was
        // written when that position was inserted and not yet overwritten.
        private const int Hash3Bits = 13;
        private const int Hash3Size = 1 << Hash3Bits;
        private const int ChainSize = MaxDictSize;
        private const int ChainMask = ChainSize - 1;
        private const int TableSize = Hash3Size + ChainSize;

        // Low 8 bits of the most recent absolute position of every exact byte pair. Only
        // distances 1..256 are ever accepted, and those are recovered exactly from 8 bits.
        private const int PairTableSize = 1 << 16;

        // Absolute positions are renormalised by a multiple of 65,536 once the buffer origin
        // passes this value, so they never overflow and chain slots and pair-table low bits stay
        // consistent.
        private const int DefaultRenormaliseThreshold = 1 << 30;

        // Minimum copy length emitted immediately without one-byte lazy lookahead
        // (docs/blast-protocol.md "Match selection").
        private const int ImmediateMatchLength = 8;

        private const int InvalidPosition = -1;

        // Output room below which the encoder falls back to draining after every symbol so that
        // DestinationTooSmall pauses happen at exactly the same points as an eager drain.
        private const int LazyFlushRoom = 16;

        private enum EncoderPhase : byte
        {
            WriteHeader = 0,
            Encoding = 1,
            FlushEndMarker = 2,
            Done = 3
        }

        private EncoderPhase _phase;
        private byte _literalMode;
        private byte _dictBits;
        private int _dictSize;

        // Sliding input + history buffer and match-finder tables (rented lazily).
        // _buf[0.._bufEnd) holds history [0.._pos) followed by unencoded lookahead [_pos.._bufEnd).
        // _buf[i] is the byte at absolute stream position _base + i; the tables hold absolute
        // positions, so sliding the buffer needs no table rebasing.
        private byte[]? _buf;
        private int[]? _tables;
        private byte[]? _pairs;
        private int _pos;
        private int _bufEnd;
        private int _base;
        private int _renormaliseThreshold;

        // Absolute position up to which positions have been inserted into the match tables.
        private int _hashedUpTo;

        // LSB-first 64-bit bit accumulator.
        private ulong _bitBuffer;
        private int _bitCount;

        // Header bytes already written (0, 1 or 2).
        private byte _headerBytesWritten;

        // End-of-stream marker written into _bitBuffer.
        private bool _endMarkerQueued;

        // Cached lazy lookahead match preserved across DestinationTooSmall pauses.
        private bool _havePendingMatch;
        private int _pendingMatchPos;
        private int _pendingMatchLen;
        private int _pendingMatchDist;

        /// <summary>
        /// Creates a new encoder core for the specified literal mode and dictionary size.
        /// Invalid enum values are clamped to safe defaults so the core never throws; callers
        /// validate public options before calling <see cref="Create"/>.
        /// </summary>
        public static BlastEncoderCore Create(BlastLiteralMode literalMode, BlastDictionarySize dictionarySize)
        {
            return Create(literalMode, dictionarySize, DefaultRenormaliseThreshold);
        }

        /// <summary>
        /// Creates a new encoder core with a custom position renormalisation threshold, so tests
        /// can exercise renormalisation without multi-gigabyte inputs.
        /// </summary>
        internal static BlastEncoderCore Create(
            BlastLiteralMode literalMode,
            BlastDictionarySize dictionarySize,
            int renormaliseThreshold)
        {
            byte mode = literalMode == BlastLiteralMode.Ascii ? (byte)1 : (byte)0;
            byte dictBits = dictionarySize switch
            {
                BlastDictionarySize.Size1024 => (byte)4,
                BlastDictionarySize.Size2048 => (byte)5,
                _ => (byte)6
            };

            BlastEncoderCore core = default;
            core._phase = EncoderPhase.WriteHeader;
            core._literalMode = mode;
            core._dictBits = dictBits;
            core._dictSize = 64 << dictBits;
            core._renormaliseThreshold = renormaliseThreshold;
            return core;
        }

        /// <summary>
        /// Returns pooled internal buffers to <see cref="ArrayPool{T}.Shared"/>.
        /// Safe to call multiple times.
        /// </summary>
        public void Dispose()
        {
            byte[]? buf = _buf;
            if (buf is not null)
            {
                _buf = null;
                ArrayPool<byte>.Shared.Return(buf, clearArray: false);
            }

            int[]? tables = _tables;
            if (tables is not null)
            {
                _tables = null;
                ArrayPool<int>.Shared.Return(tables, clearArray: false);
            }

            byte[]? pairs = _pairs;
            if (pairs is not null)
            {
                _pairs = null;
                ArrayPool<byte>.Shared.Return(pairs, clearArray: false);
            }
        }

        /// <summary>
        /// Encodes uncompressed bytes from <paramref name="input"/> into <paramref name="output"/>.
        /// Never throws or catches exceptions.
        /// </summary>
        public OperationStatus Encode(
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
                    case EncoderPhase.Done:
                        bytesConsumed = inPos;
                        bytesWritten = outPos;
                        return OperationStatus.Done;

                    case EncoderPhase.WriteHeader:
                        {
                            if (_headerBytesWritten == 0)
                            {
                                if (outPos >= outLen)
                                {
                                    bytesConsumed = inPos;
                                    bytesWritten = outPos;
                                    return OperationStatus.DestinationTooSmall;
                                }

                                output[outPos++] = _literalMode;
                                _headerBytesWritten = 1;
                            }

                            if (_headerBytesWritten == 1)
                            {
                                if (outPos >= outLen)
                                {
                                    bytesConsumed = inPos;
                                    bytesWritten = outPos;
                                    return OperationStatus.DestinationTooSmall;
                                }

                                output[outPos++] = _dictBits;
                                _headerBytesWritten = 2;
                            }

                            _phase = EncoderPhase.Encoding;
                            continue;
                        }

                    case EncoderPhase.Encoding:
                        {
                            // First drain any buffered bits so the output span has maximum room.
                            DrainBitBuffer(output, ref outPos);
                            if (_bitCount >= 8)
                            {
                                bytesConsumed = inPos;
                                bytesWritten = outPos;
                                return OperationStatus.DestinationTooSmall;
                            }

                            // Fast path for empty final input: skip allocating history/hash buffers.
                            if (_buf is null && inLen == 0 && isFinalBlock)
                            {
                                _phase = EncoderPhase.FlushEndMarker;
                                continue;
                            }

                            if (_buf is null)
                            {
                                EnsureBuffers();
                            }

                            // Fill the sliding buffer from the caller's input span.
                            if (inPos < inLen)
                            {
                                SlideIfNeeded();
                                int room = BufferCapacity - _bufEnd;
                                if (room > 0)
                                {
                                    int toCopy = Math.Min(room, inLen - inPos);
                                    input.Slice(inPos, toCopy).CopyTo(_buf.AsSpan(_bufEnd, toCopy));
                                    _bufEnd += toCopy;
                                    inPos += toCopy;
                                }
                            }

                            // Encode while enough lookahead is buffered (or until _bufEnd on the
                            // final block) and room remains in the output span.
                            int stopLimit = isFinalBlock && inPos == inLen
                                ? _bufEnd
                                : _bufEnd - LookaheadMargin;

                            if (_pos < stopLimit)
                            {
                                OperationStatus encodeStatus = EncodeBuffered(output, ref outPos, stopLimit);
                                if (encodeStatus == OperationStatus.DestinationTooSmall)
                                {
                                    bytesConsumed = inPos;
                                    bytesWritten = outPos;
                                    return OperationStatus.DestinationTooSmall;
                                }
                            }

                            // If more caller input remains, loop to ingest and encode it.
                            if (inPos < inLen)
                            {
                                continue;
                            }

                            if (isFinalBlock)
                            {
                                if (_pos < _bufEnd)
                                {
                                    continue;
                                }

                                _phase = EncoderPhase.FlushEndMarker;
                                continue;
                            }

                            bytesConsumed = inPos;
                            bytesWritten = outPos;
                            return OperationStatus.NeedMoreData;
                        }

                    case EncoderPhase.FlushEndMarker:
                        {
                            DrainBitBuffer(output, ref outPos);
                            if (_bitCount >= 8)
                            {
                                bytesConsumed = inPos;
                                bytesWritten = outPos;
                                return OperationStatus.DestinationTooSmall;
                            }

                            if (!_endMarkerQueued)
                            {
                                // End-of-stream marker: 16 bits (1 0000000 11111111).
                                // _bitCount is currently 0..7, so adding 16 bits leaves 16..23 bits
                                // well within the 64-bit accumulator.
                                _bitBuffer |= HuffmanEncodeTables.EndOfStreamBits << _bitCount;
                                _bitCount += HuffmanEncodeTables.EndOfStreamBitLength;
                                _endMarkerQueued = true;
                            }

                            DrainBitBuffer(output, ref outPos);
                            if (_bitCount >= 8)
                            {
                                bytesConsumed = inPos;
                                bytesWritten = outPos;
                                return OperationStatus.DestinationTooSmall;
                            }

                            // Pad any remaining 1..7 bits with zero bits to the next byte boundary.
                            if (_bitCount > 0)
                            {
                                if (outPos >= outLen)
                                {
                                    bytesConsumed = inPos;
                                    bytesWritten = outPos;
                                    return OperationStatus.DestinationTooSmall;
                                }

                                // Upper bits above _bitCount are always kept zero, so casting
                                // directly emits zero padding in the high bits of the final byte.
                                output[outPos++] = (byte)_bitBuffer;
                                _bitBuffer = 0;
                                _bitCount = 0;
                            }

                            _phase = EncoderPhase.Done;
                            bytesConsumed = inPos;
                            bytesWritten = outPos;
                            return OperationStatus.Done;
                        }
                }
            }
        }

        private void EnsureBuffers()
        {
            _buf = ArrayPool<byte>.Shared.Rent(BufferCapacity);
            _tables = ArrayPool<int>.Shared.Rent(TableSize);

            // The pair table needs no initialisation: every entry read is validated against the
            // buffered bytes, and an entry can only validate if it was written by this stream.
            _pairs = ArrayPool<byte>.Shared.Rent(PairTableSize);

            // Chain links need no initialisation either: a link is only read for a position
            // inside the window, and every such position has been inserted.
            _tables.AsSpan(0, Hash3Size).Fill(InvalidPosition);
            _pos = 0;
            _bufEnd = 0;
            _base = 0;
            _hashedUpTo = 0;
        }

        /// <summary>
        /// Slides the buffer left when the write cursor approaches capacity, retaining the most
        /// recent <c>_dictSize</c> history bytes plus all unencoded lookahead bytes.
        /// </summary>
        private void SlideIfNeeded()
        {
            if (_bufEnd < BufferCapacity - BlockSize && _pos < _dictSize + BlockSize)
            {
                return;
            }

            if (_pos <= _dictSize)
            {
                return;
            }

            int shift = _pos - _dictSize;
            byte[] buf = _buf!;
            int remaining = _bufEnd - shift;
            Buffer.BlockCopy(buf, shift, buf, 0, remaining);

            _pos -= shift;
            _bufEnd -= shift;
            _base += shift;
            if (_havePendingMatch)
            {
                _pendingMatchPos -= shift;
                if (_pendingMatchPos < 0)
                {
                    _havePendingMatch = false;
                }
            }

            if (_base >= _renormaliseThreshold)
            {
                Renormalise();
            }
        }

        /// <summary>
        /// Subtracts a multiple of 65,536 from every stored absolute position. The multiple keeps
        /// chain slot indices and pair-table low bits unchanged; positions before the new origin
        /// lie outside the window and become invalid.
        /// </summary>
        private void Renormalise()
        {
            int delta = _base & ~0xFFFF;
            if (delta == 0)
            {
                return;
            }

            _base -= delta;
            _hashedUpTo = _hashedUpTo >= delta ? _hashedUpTo - delta : 0;

            int[] tables = _tables!;
            for (int i = 0; i < TableSize; i++)
            {
                int p = tables[i];
                tables[i] = p >= delta ? p - delta : InvalidPosition;
            }
        }

        /// <summary>
        /// Encodes symbols from <c>_buf[_pos..stopLimit)</c>, pausing cleanly with
        /// <see cref="OperationStatus.DestinationTooSmall"/> at exactly the points where draining
        /// whole bytes after every symbol would fill the output.
        /// </summary>
        private OperationStatus EncodeBuffered(Span<byte> output, ref int outPosRef, int stopLimit)
        {
            ref byte buf = ref MemoryMarshal.GetArrayDataReference(_buf!);
            ref int head3 = ref MemoryMarshal.GetArrayDataReference(_tables!);
            ref int chain = ref Unsafe.Add(ref head3, Hash3Size);
            ref byte pairs = ref MemoryMarshal.GetArrayDataReference(_pairs!);
            ref byte outRef = ref MemoryMarshal.GetReference(output);
            int outLen = output.Length;

            int dictSize = _dictSize;
            int dictBits = _dictBits;
            bool asciiMode = _literalMode != 0;

            int outPos = outPosRef;
            int pos = _pos;
            int bufEnd = _bufEnd;
            int baseAbs = _base;
            int hashedUpTo = _hashedUpTo;
            ulong bitBuffer = _bitBuffer;
            int bitCount = _bitCount;

            ref uint asciiTokens = ref MemoryMarshal.GetArrayDataReference(HuffmanEncodeTables.AsciiLiteralTokens);
            ref uint copyLenTokens = ref MemoryMarshal.GetArrayDataReference(HuffmanEncodeTables.CopyLengthTokens);
            ref uint distHighCodes = ref MemoryMarshal.GetArrayDataReference(HuffmanEncodeTables.DistanceHighCodes);

            // Pending lazy match cached when looking one byte ahead to avoid searching the same
            // position twice. Restored from fields so DestinationTooSmall pauses preserve it.
            bool haveNextMatch = _havePendingMatch && _pendingMatchPos == pos;
            int nextMatch = PackMatch(_pendingMatchLen, _pendingMatchDist);
            _havePendingMatch = false;

            OperationStatus status = OperationStatus.Done;

            while (pos < stopLimit)
            {
                bool eager = outLen - outPos < LazyFlushRoom;
                if (eager)
                {
                    // Near the end of the output, reproduce the per-symbol drain exactly so that
                    // pauses (and therefore pass boundaries on resumption) are unchanged.
                    DrainBits(ref outRef, outLen, ref outPos, ref bitBuffer, ref bitCount);
                    if (outLen - outPos == 0 && bitCount >= 8)
                    {
                        status = OperationStatus.DestinationTooSmall;
                        break;
                    }
                }

                // Find best match at pos (reusing cached lazy lookahead if valid).
                int match;
                if (haveNextMatch)
                {
                    match = nextMatch;
                    haveNextMatch = false;
                }
                else
                {
                    match = FindMatch(
                        ref buf, pos, bufEnd, baseAbs, dictSize, 0, ref hashedUpTo, ref head3, ref chain, ref pairs);
                }

                int matchLen = match >> 16;
                int matchDist = match & 0xFFFF;

                // Every match returned is encodable; in binary mode every encodable copy of
                // length 2..4 costs fewer bits than its literals, so only ASCII mode needs the
                // exact bit-cost comparison (docs/blast-protocol.md "Match selection").
                bool useMatch = matchLen >= 2 && (!asciiMode || IsMatchWorthEmitting(
                    ref buf, pos, matchLen, matchDist, dictBits, ref asciiTokens, ref copyLenTokens, ref distHighCodes));

                if (useMatch && matchLen < ImmediateMatchLength && pos + 1 < stopLimit)
                {
                    // Lazy one-byte lookahead: defer only if the match at pos + 1 is longer by
                    // >= 2, or by 1 when the current distance exceeds 128, so search pos + 1 only
                    // for matches longer than that threshold.
                    int threshold = matchLen + (matchDist > 128 ? 0 : 1);
                    int next = FindMatch(
                        ref buf, pos + 1, bufEnd, baseAbs, dictSize, threshold, ref hashedUpTo, ref head3, ref chain, ref pairs);

                    if (next != 0 && (!asciiMode || IsMatchWorthEmitting(
                        ref buf, pos + 1, next >> 16, next & 0xFFFF, dictBits, ref asciiTokens, ref copyLenTokens, ref distHighCodes)))
                    {
                        nextMatch = next;
                        haveNextMatch = true;
                        useMatch = false;
                    }
                }

                if (useMatch)
                {
                    // Length token: flag bit 1 + length prefix code + extra bits (3..16 bits).
                    uint lenTok = Unsafe.Add(ref copyLenTokens, matchLen);
                    bitBuffer |= (ulong)(lenTok & 0x00FFFFFFu) << bitCount;
                    bitCount += (int)(lenTok >> 24);

                    // Distance token: high prefix code (2..8 bits) + low plain integer
                    // (2 bits for length 2, k bits for length >= 3).
                    int lowBits = matchLen == 2 ? 2 : dictBits;
                    int distMinus1 = matchDist - 1;
                    uint distTok = Unsafe.Add(ref distHighCodes, distMinus1 >> lowBits);
                    int highLen = (int)(distTok >> 24);
                    uint low = (uint)(distMinus1 & ((1 << lowBits) - 1));
                    bitBuffer |= (ulong)((distTok & 0x00FFFFFFu) | (low << highLen)) << bitCount;
                    bitCount += highLen + lowBits;

                    pos += matchLen;
                }
                else
                {
                    uint literal = Unsafe.Add(ref buf, pos);
                    if (asciiMode)
                    {
                        uint tok = Unsafe.Add(ref asciiTokens, (int)literal);
                        bitBuffer |= (ulong)(tok & 0x00FFFFFFu) << bitCount;
                        bitCount += (int)(tok >> 24);
                    }
                    else
                    {
                        // Flag bit 0 at bit 0, followed by 8-bit plain literal in bits 1..8.
                        bitBuffer |= (ulong)(literal << 1) << bitCount;
                        bitCount += 9;
                    }

                    pos++;
                }

                if (!eager)
                {
                    // At least 16 bytes of room: flush 32 bits at a time and leave fewer than 32
                    // bits pending. A symbol adds at most 30 bits, so the accumulator never overflows.
                    if (bitCount >= 32)
                    {
                        WriteUInt32LittleEndian(ref Unsafe.Add(ref outRef, outPos), (uint)bitBuffer);
                        outPos += 4;
                        bitBuffer >>= 32;
                        bitCount -= 32;
                    }
                }
                else
                {
                    DrainBits(ref outRef, outLen, ref outPos, ref bitBuffer, ref bitCount);
                    if (bitCount >= 8)
                    {
                        // Destination filled before draining all bytes of the emitted token;
                        // pos has already advanced and the remaining bits stay safely in the
                        // accumulator to be drained on the next Encode call.
                        status = OperationStatus.DestinationTooSmall;
                        break;
                    }
                }
            }

            if (status == OperationStatus.Done)
            {
                // Leave the same state as an eager drain: fewer than 8 bits pending. The last
                // lazy iteration left at least 12 bytes of room for at most 3 pending bytes.
                DrainBits(ref outRef, outLen, ref outPos, ref bitBuffer, ref bitCount);
            }

            _pos = pos;
            _hashedUpTo = hashedUpTo;
            _bitBuffer = bitBuffer;
            _bitCount = bitCount;
            outPosRef = outPos;

            if (haveNextMatch)
            {
                _havePendingMatch = true;
                _pendingMatchPos = pos;
                _pendingMatchLen = nextMatch >> 16;
                _pendingMatchDist = nextMatch & 0xFFFF;
            }

            return status;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int PackMatch(int length, int distance) => (length << 16) | distance;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint Hash3(uint threeBytes) => (threeBytes * 0x9E3779B1u) >> (32 - Hash3Bits);

        /// <summary>
        /// Returns the best match at buffer index <paramref name="q"/> packed as
        /// <c>(length &lt;&lt; 16) | distance</c>, or 0 when there is none, following the match
        /// selection contract in the type remarks. With a non-zero <paramref name="threshold"/>,
        /// returns the best match only if its length exceeds the threshold, and 0 otherwise.
        /// Inserts every window position before <paramref name="q"/> into the tables first.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int FindMatch(
            ref byte buf,
            int q,
            int bufEnd,
            int baseAbs,
            int dictSize,
            int threshold,
            ref int hashedUpTo,
            ref int head3,
            ref int chain,
            ref byte pairs)
        {
            int avail = bufEnd - q;
            int qAbs = q + baseAbs;
            if (avail < HuffmanEncodeTables.MinCopyLength || qAbs == 0)
            {
                return 0;
            }

            int maxLen = avail < HuffmanEncodeTables.MaxCopyLength ? avail : HuffmanEncodeTables.MaxCopyLength;
            if (maxLen <= threshold)
            {
                return 0;
            }

            int bestLen = threshold;
            int bestDist = 0;

            // Run-length repetition at distance 1: the nearest possible candidate, so a full
            // length match is final without touching the tables.
            byte b0 = Unsafe.Add(ref buf, q);
            if (Unsafe.Add(ref buf, q - 1) == b0)
            {
                int rleLen = MeasureMatchLength(ref buf, q - 1, q, maxLen);
                if (rleLen >= 2 && rleLen > bestLen)
                {
                    if (rleLen == maxLen)
                    {
                        return PackMatch(rleLen, 1);
                    }

                    bestLen = rleLen;
                    bestDist = 1;
                }
            }

            int minCandidate = qAbs - dictSize;

            // Deferred insertion of every position in [max(hashedUpTo, q - dictSize), q).
            int start = hashedUpTo > minCandidate ? hashedUpTo : minCandidate;
            if (start < qAbs)
            {
                InsertRange(ref buf, start, qAbs, baseAbs, ref head3, ref chain, ref pairs);
                hashedUpTo = qAbs;
            }

            if (minCandidate < 0)
            {
                minCandidate = 0;
            }

            if (maxLen >= 3)
            {
                uint q3 = b0 | ((uint)Unsafe.Add(ref buf, q + 1) << 8) | ((uint)Unsafe.Add(ref buf, q + 2) << 16);
                int candidate = Unsafe.Add(ref head3, (int)Hash3(q3));

                while (candidate >= minCandidate)
                {
                    int c = candidate - baseAbs;

                    // Quick rejection: a candidate can only beat bestLen if the 4 bytes ending at
                    // offset bestLen match; below length 3, require the full 3-byte prefix.
                    // Every read stays below q + maxLen <= bufEnd.
                    bool possible = bestLen >= 3
                        ? Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref buf, c + bestLen - 3)) ==
                          Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref buf, q + bestLen - 3))
                        : (ReadUInt32LittleEndian(ref Unsafe.Add(ref buf, c)) & 0x00FFFFFFu) == q3;

                    if (possible)
                    {
                        int len = MeasureMatchLength(ref buf, c, q, maxLen);
                        if (len > bestLen)
                        {
                            bestLen = len;
                            bestDist = qAbs - candidate;
                            if (len == maxLen)
                            {
                                break;
                            }
                        }
                    }

                    candidate = Unsafe.Add(ref chain, candidate & ChainMask);
                }

                if (bestLen >= 3)
                {
                    return bestDist != 0 ? PackMatch(bestLen, bestDist) : 0;
                }
            }

            if (bestDist != 0)
            {
                // Length-2 run at distance 1 (no threshold applies below length 3).
                return PackMatch(bestLen, bestDist);
            }

            if (threshold >= 2)
            {
                return 0;
            }

            // Length 2: the most recent occurrence of the pair, if within distance 256. Every
            // position within 256 bytes has been inserted, so if the most recent occurrence is
            // that close the low 8 bits give its distance exactly (0 meaning 256); otherwise no
            // occurrence exists at the computed distance and the byte check rejects it.
            uint pair = b0 | ((uint)Unsafe.Add(ref buf, q + 1) << 8);
            int dist = ((qAbs - Unsafe.Add(ref pairs, (int)pair) - 1) & 0xFF) + 1;
            if (dist <= qAbs &&
                ReadUInt16LittleEndian(ref Unsafe.Add(ref buf, q - dist)) == (ushort)pair)
            {
                return PackMatch(2, dist);
            }

            return 0;
        }

        /// <summary>
        /// Inserts absolute positions <c>[startAbs, endAbs)</c> into the 3-byte hash chain and the
        /// pair table. Reads bytes up to <c>endAbs + 1</c>.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void InsertRange(
            ref byte buf,
            int startAbs,
            int endAbs,
            int baseAbs,
            ref int head3,
            ref int chain,
            ref byte pairs)
        {
            int r = startAbs - baseAbs;
            uint v = Unsafe.Add(ref buf, r) | ((uint)Unsafe.Add(ref buf, r + 1) << 8);
            for (int c = startAbs; c < endAbs; c++)
            {
                v |= (uint)Unsafe.Add(ref buf, r + 2) << 16;
                ref int head = ref Unsafe.Add(ref head3, (int)Hash3(v));
                Unsafe.Add(ref chain, c & ChainMask) = head;
                head = c;
                Unsafe.Add(ref pairs, (int)(v & 0xFFFF)) = (byte)c;
                v >>= 8;
                r++;
            }
        }

        // Byte-order-explicit unaligned access. The wire format and the match finder's packed
        // byte comparisons assume little-endian order; on little-endian hosts the JIT removes the
        // reversal, so these compile to a single load or store.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ushort ReadUInt16LittleEndian(ref byte source)
        {
            ushort value = Unsafe.ReadUnaligned<ushort>(ref source);
            return BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint ReadUInt32LittleEndian(ref byte source)
        {
            uint value = Unsafe.ReadUnaligned<uint>(ref source);
            return BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong ReadUInt64LittleEndian(ref byte source)
        {
            ulong value = Unsafe.ReadUnaligned<ulong>(ref source);
            return BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void WriteUInt32LittleEndian(ref byte destination, uint value)
        {
            Unsafe.WriteUnaligned(
                ref destination,
                BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value));
        }

        /// <summary>
        /// Measures matching bytes between <paramref name="srcPos"/> and <paramref name="curPos"/>
        /// up to <paramref name="maxLen"/>, supporting overlapping forward copies naturally because
        /// both indices read from the contiguous uncompressed buffer.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int MeasureMatchLength(ref byte bufRef, int srcPos, int curPos, int maxLen)
        {
            int len = 0;

            // Compare 8 bytes at a time when possible.
            while (len + 8 <= maxLen)
            {
                ulong a = ReadUInt64LittleEndian(ref Unsafe.Add(ref bufRef, srcPos + len));
                ulong b = ReadUInt64LittleEndian(ref Unsafe.Add(ref bufRef, curPos + len));
                ulong diff = a ^ b;
                if (diff != 0)
                {
                    return len + (BitOperations.TrailingZeroCount(diff) >> 3);
                }

                len += 8;
            }

            while (len < maxLen && Unsafe.Add(ref bufRef, srcPos + len) == Unsafe.Add(ref bufRef, curPos + len))
            {
                len++;
            }

            return len;
        }

        /// <summary>
        /// Compares the exact bit cost of emitting a copy token against emitting its bytes as
        /// ASCII-mode literals, preventing counterproductive short copies (for example a 2-byte
        /// match at a far distance where literals are cheaper).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsMatchWorthEmitting(
            ref byte buf,
            int pos,
            int matchLen,
            int matchDist,
            int dictBits,
            ref uint asciiTokens,
            ref uint copyLenTokens,
            ref uint distHighCodes)
        {
            // Any match of length >= 4 is always cheaper than 4 literals (worst-case copy <= 30 bits;
            // even 4 shortest ASCII spaces are 20 bits). Check exact bit cost for lengths 2..4 so
            // short matches never inflate the stream.
            if (matchLen > 4)
            {
                return true;
            }

            int lowBits = matchLen == 2 ? 2 : dictBits;
            int high = (matchDist - 1) >> lowBits;
            int copyBits = (int)(Unsafe.Add(ref copyLenTokens, matchLen) >> 24)
                + (int)(Unsafe.Add(ref distHighCodes, high) >> 24)
                + lowBits;

            int literalBits = 0;
            for (int i = 0; i < matchLen; i++)
            {
                literalBits += (int)(Unsafe.Add(ref asciiTokens, Unsafe.Add(ref buf, pos + i)) >> 24);
            }

            return copyBits < literalBits;
        }

        /// <summary>
        /// Writes as many whole bytes as fit from the accumulator to the output.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void DrainBits(ref byte outRef, int outLen, ref int outPos, ref ulong bitBuffer, ref int bitCount)
        {
            while (bitCount >= 8 && outPos < outLen)
            {
                Unsafe.Add(ref outRef, outPos++) = (byte)bitBuffer;
                bitBuffer >>= 8;
                bitCount -= 8;
            }
        }

        /// <summary>
        /// Writes as many whole bytes as possible from <c>_bitBuffer</c> to <paramref name="output"/>.
        /// </summary>
        private void DrainBitBuffer(Span<byte> output, ref int outPos)
        {
            int outLen = output.Length;

            // Fast path: flush 4 bytes at once when at least 32 bits are buffered and output has space.
            if (_bitCount >= 32 && outLen - outPos >= 4)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(outPos, 4), (uint)_bitBuffer);
                outPos += 4;
                _bitBuffer >>= 32;
                _bitCount -= 32;
            }

            while (_bitCount >= 8 && outPos < outLen)
            {
                output[outPos++] = (byte)_bitBuffer;
                _bitBuffer >>= 8;
                _bitCount -= 8;
            }
        }
    }
}
