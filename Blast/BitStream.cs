namespace Blast
{
    internal class BitStream
    {
        private readonly InputBuffer _inputBuffer;

        private int _bitBuffer = 0; // bit buffer
        private int _bitBufferCount = 0; // number of bits in bit buffer

        public BitStream(InputBuffer inputBuffer)
        {
            _inputBuffer = inputBuffer;
        }

        // FIXME stop allowing internal state to be mutable
        public (int buffer, int bufferCount) State
        {
            get
            {
                return (_bitBuffer, _bitBufferCount);
            }

            set
            {
                _bitBuffer = value.buffer;
                _bitBufferCount = value.bufferCount;
            }
        }

        public int GetBits(int need)
        {
            int val = _bitBuffer;

            while (_bitBufferCount < need)
            {
                val |= ((int)_inputBuffer.ConsumeByte()) << _bitBufferCount;
                _bitBufferCount += 8;
            }

            _bitBuffer = val >> need;
            _bitBufferCount -= need;

            return val & ((1 << need) - 1);
        }

        public void FlushBits()
        {
            _bitBuffer = 0;
            _bitBufferCount = 0;
        }

        /// <summary>
        /// Attempts to read the 1-bit token indicator at a symbol boundary.
        /// Returns false when the bit buffer is empty and no unread input bytes remain,
        /// meaning the stream ended cleanly on a byte boundary without an end-of-stream marker.
        /// </summary>
        internal bool TryGetNextCodeIndicator(out int indicator, out bool startedOnByteBoundary)
        {
            int val = _bitBuffer;
            int count = _bitBufferCount;

            if (count == 0)
            {
                if (!_inputBuffer.TryConsumeByte(out byte nextByte))
                {
                    indicator = 0;
                    startedOnByteBoundary = true;
                    return false;
                }

                val = nextByte;
                count = 8;
                startedOnByteBoundary = true;
            }
            else
            {
                startedOnByteBoundary = false;
            }

            _bitBuffer = val >> 1;
            _bitBufferCount = count - 1;

            indicator = val & 1;
            return true;
        }

        /// <summary>
        /// Attempts to read an 8-bit uncoded literal after a 0 flag bit.
        /// Returns false with <paramref name="cleanEnd"/> set when the flag bit was not
        /// the start of a new byte, input runs out before fetching a further byte, and
        /// all remaining bits in the final byte were zero.
        /// </summary>
        internal bool TryReadUncodedLiteral(bool startedOnByteBoundary, out byte literal, out bool cleanEnd)
        {
            int val = _bitBuffer;
            int count = _bitBufferCount;

            if (count < 8)
            {
                if (!_inputBuffer.TryConsumeByte(out byte nextByte))
                {
                    literal = 0;
                    cleanEnd = !startedOnByteBoundary && val == 0;
                    return false;
                }

                val |= ((int)nextByte) << count;
                count += 8;
            }

            _bitBuffer = val >> 8;
            _bitBufferCount = count - 8;

            literal = (byte)(val & 0xFF);
            cleanEnd = false;
            return true;
        }
    }
}
