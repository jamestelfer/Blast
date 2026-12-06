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
    /// </remarks>
    internal struct BlastEncoderCore
    {
        private const int MaxDictSize = 4096;
        private const int BlockSize = 4096;
        private const int LookaheadMargin = HuffmanEncodeTables.MaxCopyLength + 2; // 520 bytes
        private const int BufferCapacity = MaxDictSize + BlockSize + LookaheadMargin; // 8,712 bytes

        private const int HashBits = 12;
        private const int HashSize = 1 << HashBits;
        private const int HashMask = HashSize - 1;
        private const int ChainCapacity = 16384; // power of two > BufferCapacity, avoiding index collisions within the active buffer
        private const int ChainMask = ChainCapacity - 1;

        // Maximum hash-chain candidates inspected per position.
        // The sliding window is at most 4,096 bytes, so allowing up to 4,096 steps
        // avoids prematurely truncating long chains of repeated pairs (such as spaces
        // in fixed-width DBF records) while remaining O(window) in the worst case.
        private const int MaxChainLength = 4096;

        // Minimum copy length emitted immediately without one-byte lazy lookahead
        // (docs/blast-protocol.md "Match selection").
        private const int ImmediateMatchLength = 8;

        // Minimum copy length that stops searching further in the hash chain.
        private const int NiceMatchLength = 518;

        private const int InvalidPosition = -1;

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

        // Sliding input + history buffer and 2-byte hash chain tables (rented lazily).
        // _buf[0.._bufEnd) holds history [0.._pos) followed by unencoded lookahead [_pos.._bufEnd).
        private byte[]? _buf;
        private int[]? _head;
        private int[]? _prev;
        private int _pos;
        private int _bufEnd;

        // Total bytes logically shifted out of _buf (used to enforce distance <= total emitted
        // and to keep hash chain positions valid without clearing tables on slide).
        private long _baseOffset;

        // Index in _buf up to which pairs have already been inserted into the hash chain.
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

            int[]? head = _head;
            if (head is not null)
            {
                _head = null;
                ArrayPool<int>.Shared.Return(head, clearArray: false);
            }

            int[]? prev = _prev;
            if (prev is not null)
            {
                _prev = null;
                ArrayPool<int>.Shared.Return(prev, clearArray: false);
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

                            // Encode while we have enough lookahead (or until _bufEnd on final block)
                            // and room in the output span.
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
            _head = ArrayPool<int>.Shared.Rent(HashSize);
            _prev = ArrayPool<int>.Shared.Rent(ChainCapacity);

            _head.AsSpan(0, HashSize).Fill(InvalidPosition);
            _prev.AsSpan(0, ChainCapacity).Fill(InvalidPosition);
            _pos = 0;
            _bufEnd = 0;
            _baseOffset = 0;
            _hashedUpTo = 0;
        }

        /// <summary>
        /// Slides the buffer left when the write cursor approaches capacity, retaining the most
        /// recent <c>_dictSize</c> history bytes plus all unencoded lookahead bytes, and rebasing
        /// hash-chain indices accordingly.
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

            int oldHashedUpTo = _hashedUpTo;
            _pos -= shift;
            _bufEnd -= shift;
            _hashedUpTo = Math.Max(0, _hashedUpTo - shift);
            _baseOffset += shift;
            if (_havePendingMatch)
            {
                _pendingMatchPos -= shift;
                if (_pendingMatchPos < 0)
                {
                    _havePendingMatch = false;
                }
            }

            // Rebase hash heads and chain links: because ChainCapacity > BufferCapacity,
            // prev[p] corresponds directly to buffer index p without modulo aliasing, so
            // shifting prev[shift..oldHashedUpTo) down to prev[0..newHashedUpTo) preserves
            // every live chain link exactly.
            int[] head = _head!;
            for (int i = 0; i < HashSize; i++)
            {
                int h = head[i];
                head[i] = h >= shift ? h - shift : InvalidPosition;
            }

            int[] prev = _prev!;
            int newHashedUpTo = _hashedUpTo;
            for (int i = 0; i < newHashedUpTo; i++)
            {
                int p = prev[i + shift];
                prev[i] = p >= shift ? p - shift : InvalidPosition;
            }

            if (oldHashedUpTo > newHashedUpTo)
            {
                prev.AsSpan(newHashedUpTo, oldHashedUpTo - newHashedUpTo).Fill(InvalidPosition);
            }
        }

        /// <summary>
        /// Encodes symbols from <c>_buf[_pos..stopLimit)</c>, pausing cleanly with
        /// <see cref="OperationStatus.DestinationTooSmall"/> when fewer than 4 bytes of output
        /// remain (a single worst-case token is 30 bits plus up to 7 residual bits = 5 bytes;
        /// draining after each symbol keeps the accumulator &lt; 8 bits, so 5 bytes guarantees
        /// space for any complete symbol).
        /// </summary>
        private OperationStatus EncodeBuffered(Span<byte> output, ref int outPos, int stopLimit)
        {
            byte[] buf = _buf!;
            int[] head = _head!;
            int[] prev = _prev!;
            int dictSize = _dictSize;
            int dictBits = _dictBits;
            bool asciiMode = _literalMode != 0;
            int outLen = output.Length;

            // Pre-fetch static tables into local references to avoid repeated static field loads.
            uint[] asciiTokens = HuffmanEncodeTables.AsciiLiteralTokens;
            uint[] copyLenTokens = HuffmanEncodeTables.CopyLengthTokens;
            uint[] distHighCodes = HuffmanEncodeTables.DistanceHighCodes;

            // Pending lazy match cached when looking one byte ahead to avoid searching the same
            // position twice. Restored from fields so DestinationTooSmall pauses preserve it.
            bool haveNextMatch = _havePendingMatch && _pendingMatchPos == _pos;
            int nextMatchLen = _pendingMatchLen;
            int nextMatchDist = _pendingMatchDist;
            _havePendingMatch = false;

            while (_pos < stopLimit)
            {
                // _bitBuffer holds 64 bits and a single worst-case copy token is 30 bits.
                // Drain whole bytes first; if output has no room and _bitCount > 34 we must pause
                // so WriteBits can never overflow _bitBuffer.
                if (outLen - outPos < 5)
                {
                    DrainBitBuffer(output, ref outPos);
                    if (_bitCount > 34 || (outLen - outPos == 0 && _bitCount >= 8))
                    {
                        if (haveNextMatch)
                        {
                            _havePendingMatch = true;
                            _pendingMatchPos = _pos;
                            _pendingMatchLen = nextMatchLen;
                            _pendingMatchDist = nextMatchDist;
                        }

                        return OperationStatus.DestinationTooSmall;
                    }
                }

                int pos = _pos;
                int avail = _bufEnd - pos;

                // Find best match at pos (reusing cached lazy lookahead if valid).
                int matchLen;
                int matchDist;
                if (haveNextMatch)
                {
                    matchLen = nextMatchLen;
                    matchDist = nextMatchDist;
                    haveNextMatch = false;
                }
                else
                {
                    InsertPairIfNeeded(buf, head, prev, pos);
                    FindBestMatch(buf, head, prev, pos, avail, dictSize, out matchLen, out matchDist);
                }

                // Match selection heuristics from docs/blast-protocol.md ("Match selection"):
                // 1. Discard length-2 match at distance > 256 (cannot be encoded; already filtered
                //    in FindBestMatch, double-checked here).
                // 2. Also ensure a length-2 match actually saves bits compared to two literals
                //    in the current mode (especially in ASCII mode where common pairs like "e "
                //    cost 10-12 bits as literals vs 10-16 bits as a length-2 copy).
                bool useMatch = matchLen >= 2 && IsMatchWorthEmitting(
                    buf, pos, matchLen, matchDist, asciiMode, dictBits, asciiTokens, copyLenTokens, distHighCodes);

                if (useMatch && matchLen < ImmediateMatchLength && pos + 1 < stopLimit)
                {
                    // Lazy one-byte lookahead: inspect the match at pos + 1.
                    int nextPos = pos + 1;
                    InsertPairIfNeeded(buf, head, prev, nextPos);
                    FindBestMatch(buf, head, prev, nextPos, _bufEnd - nextPos, dictSize, out nextMatchLen, out nextMatchDist);

                    bool nextUsable = nextMatchLen >= 2 && IsMatchWorthEmitting(
                        buf, nextPos, nextMatchLen, nextMatchDist, asciiMode, dictBits, asciiTokens, copyLenTokens, distHighCodes);

                    // Spec heuristic: defer to nextPos if next match is longer by >= 2, or
                    // longer by 1 when current match distance exceeds 128.
                    if (nextUsable && (nextMatchLen >= matchLen + 2 || (nextMatchLen == matchLen + 1 && matchDist > 128)))
                    {
                        haveNextMatch = true;
                        useMatch = false;
                    }
                    else
                    {
                        haveNextMatch = false;
                    }
                }

                if (useMatch)
                {
                    // Emit copy token.
                    EmitCopy(matchLen, matchDist, dictBits, copyLenTokens, distHighCodes);

                    // Insert skipped positions inside the copy into the hash chain so future
                    // matches can reference substrings starting inside this copy.
                    int endPos = pos + matchLen;
                    for (int p = pos + 1; p < endPos; p++)
                    {
                        if (p + 1 < _bufEnd)
                        {
                            InsertPairIfNeeded(buf, head, prev, p);
                        }
                    }

                    _pos = endPos;
                    haveNextMatch = false;
                }
                else
                {
                    // Emit literal token.
                    byte literal = buf[pos];
                    if (asciiMode)
                    {
                        uint tok = asciiTokens[literal];
                        WriteBits(tok & 0x00FFFFFFu, (int)(tok >> 24));
                    }
                    else
                    {
                        // Flag bit 0 at bit 0, followed by 8-bit plain literal in bits 1..8.
                        WriteBits((uint)literal << 1, 9);
                    }

                    _pos = pos + 1;
                }

                // Flush full bytes from the 64-bit accumulator to output.
                if (!TryDrainBitBuffer(output, ref outPos))
                {
                    // Destination filled before draining all bytes of the emitted token;
                    // _pos has already advanced and the remaining bits stay safely in _bitBuffer
                    // to be drained on the next Encode call.
                    if (haveNextMatch)
                    {
                        _havePendingMatch = true;
                        _pendingMatchPos = _pos;
                        _pendingMatchLen = nextMatchLen;
                        _pendingMatchDist = nextMatchDist;
                    }

                    return OperationStatus.DestinationTooSmall;
                }
            }

            if (haveNextMatch)
            {
                _havePendingMatch = true;
                _pendingMatchPos = _pos;
                _pendingMatchLen = nextMatchLen;
                _pendingMatchDist = nextMatchDist;
            }

            return OperationStatus.Done;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void InsertPairIfNeeded(byte[] buf, int[] head, int[] prev, int pos)
        {
            if (pos < _hashedUpTo || pos + 1 >= _bufEnd)
            {
                return;
            }

            // Fill any gap between _hashedUpTo and pos inclusive.
            for (int p = _hashedUpTo; p <= pos; p++)
            {
                int h = HashPair(buf[p], buf[p + 1]);
                prev[p & ChainMask] = head[h];
                head[h] = p;
            }

            _hashedUpTo = pos + 1;
        }

        /// <summary>
        /// Searches the 2-byte hash chain for the longest valid match starting at
        /// <paramref name="pos"/>, preferring the smallest distance on equal length.
        /// Enforces all distance and length constraints from <c>docs/blast-protocol.md</c>.
        /// </summary>
        private static void FindBestMatch(
            byte[] buf,
            int[] head,
            int[] prev,
            int pos,
            int avail,
            int dictSize,
            out int bestLen,
            out int bestDist)
        {
            bestLen = 0;
            bestDist = 0;

            if (avail < HuffmanEncodeTables.MinCopyLength || pos == 0)
            {
                return;
            }

            int maxLen = avail < HuffmanEncodeTables.MaxCopyLength
                ? avail
                : HuffmanEncodeTables.MaxCopyLength;

            // History before start of stream does not exist; pos is already capped by available
            // bytes in _buf, and _buf[0..pos) only contains real previously emitted bytes.
            int minCandidate = pos - dictSize;
            if (minCandidate < 0)
            {
                minCandidate = 0;
            }

            byte b0 = buf[pos];
            byte b1 = buf[pos + 1];

            // Note: pos was just inserted at head[h], so the first earlier candidate is prev[pos & ChainMask].
            int candidate = prev[pos & ChainMask];
            int chainBudget = MaxChainLength;

            ref byte bufRef = ref MemoryMarshal.GetArrayDataReference(buf);

            // Fast check for run-length repetition at distance 1 (common in zero/constant runs).
            if (b0 == Unsafe.Add(ref bufRef, pos - 1))
            {
                int rleLen = MeasureMatchLength(ref bufRef, pos - 1, pos, maxLen);
                if (rleLen >= 2)
                {
                    bestLen = rleLen;
                    bestDist = 1;
                    if (bestLen == maxLen)
                    {
                        return;
                    }
                }
            }

            byte bestEndByte = bestLen > 0 ? Unsafe.Add(ref bufRef, pos + bestLen) : b1;

            while (candidate >= minCandidate && chainBudget-- > 0)
            {
                int dist = pos - candidate;

                // Quick rejection: compare the byte at bestLen first (or the pair bytes when bestLen == 0)
                // before doing a full match comparison.
                if (bestLen >= 2)
                {
                    if (Unsafe.Add(ref bufRef, candidate + bestLen) == bestEndByte &&
                        Unsafe.Add(ref bufRef, candidate) == b0 &&
                        Unsafe.Add(ref bufRef, candidate + 1) == b1)
                    {
                        int len = MeasureMatchLength(ref bufRef, candidate, pos, maxLen);
                        if (len > bestLen)
                        {
                            bestLen = len;
                            bestDist = dist;
                            if (bestLen >= maxLen || bestLen >= NiceMatchLength)
                            {
                                return;
                            }

                            bestEndByte = Unsafe.Add(ref bufRef, pos + bestLen);
                        }
                    }
                }
                else
                {
                    if (Unsafe.Add(ref bufRef, candidate) == b0 &&
                        Unsafe.Add(ref bufRef, candidate + 1) == b1)
                    {
                        int len = MeasureMatchLength(ref bufRef, candidate, pos, maxLen);

                        // Constraint: length-2 copies MUST only be emitted at distances 1..256.
                        if (len > 2 || (len == 2 && dist <= HuffmanEncodeTables.MaxLength2Distance))
                        {
                            bestLen = len;
                            bestDist = dist;
                            if (bestLen >= maxLen || bestLen >= NiceMatchLength)
                            {
                                return;
                            }

                            bestEndByte = Unsafe.Add(ref bufRef, pos + bestLen);
                        }
                    }
                }

                int next = prev[candidate & ChainMask];
                if (next >= candidate)
                {
                    // Guard against cycle after circular slot reuse.
                    break;
                }

                candidate = next;
            }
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
                ulong a = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref bufRef, srcPos + len));
                ulong b = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref bufRef, curPos + len));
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
        /// literals, preventing counterproductive short copies (for example a 2-byte match at a
        /// far distance in ASCII mode where literals are cheaper).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsMatchWorthEmitting(
            byte[] buf,
            int pos,
            int matchLen,
            int matchDist,
            bool asciiMode,
            int dictBits,
            uint[] asciiTokens,
            uint[] copyLenTokens,
            uint[] distHighCodes)
        {
            if (matchLen == 2 && matchDist > HuffmanEncodeTables.MaxLength2Distance)
            {
                return false;
            }

            // Any match of length >= 4 is always cheaper than 4 literals (worst-case copy <= 30 bits;
            // even 4 shortest ASCII spaces are 20 bits, and 4 binary literals are 36 bits).
            // Check exact bit cost for lengths 2..4 so we never inflate short matches.
            if (matchLen > 4)
            {
                return true;
            }

            int lowBits = matchLen == 2 ? 2 : dictBits;
            int high = (matchDist - 1) >> lowBits;
            int copyBits = (int)(copyLenTokens[matchLen] >> 24)
                + (int)(distHighCodes[high] >> 24)
                + lowBits;

            int literalBits;
            if (!asciiMode)
            {
                literalBits = matchLen * 9;
            }
            else
            {
                literalBits = 0;
                for (int i = 0; i < matchLen; i++)
                {
                    literalBits += (int)(asciiTokens[buf[pos + i]] >> 24);
                }
            }

            return copyBits < literalBits;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void EmitCopy(
            int length,
            int distance,
            int dictBits,
            uint[] copyLenTokens,
            uint[] distHighCodes)
        {
            // Length token: flag bit 1 + length prefix code + extra bits (3..16 bits).
            uint lenTok = copyLenTokens[length];
            WriteBits(lenTok & 0x00FFFFFFu, (int)(lenTok >> 24));

            // Distance token: high prefix code (2..8 bits) + low plain integer (2 bits for len 2, k bits for len >= 3).
            int lowBits = length == 2 ? 2 : dictBits;
            int distMinus1 = distance - 1;
            int high = distMinus1 >> lowBits;
            int low = distMinus1 & ((1 << lowBits) - 1);

            uint distTok = distHighCodes[high];
            int highLen = (int)(distTok >> 24);
            uint combinedDist = (distTok & 0x00FFFFFFu) | ((uint)low << highLen);
            WriteBits(combinedDist, highLen + lowBits);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void WriteBits(ulong bits, int count)
        {
            _bitBuffer |= bits << _bitCount;
            _bitCount += count;
        }

        /// <summary>
        /// Writes as many whole bytes as possible from <c>_bitBuffer</c> to <paramref name="output"/>.
        /// Returns <c>true</c> if fewer than 8 bits remain in <c>_bitBuffer</c>.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool TryDrainBitBuffer(Span<byte> output, ref int outPos)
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

            return _bitCount < 8;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void DrainBitBuffer(Span<byte> output, ref int outPos)
        {
            _ = TryDrainBitBuffer(output, ref outPos);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int HashPair(byte b0, byte b1)
        {
            // Multiply-shift mix of the 16-bit pair into 12 bits (0..4095).
            uint pair = (uint)(b0 | (b1 << 8));
            return (int)(((pair * 0x9E3779B1u) >> (32 - HashBits)) & HashMask);
        }
    }
}
