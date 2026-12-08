/*
Translation to managed C# of blast.c/h, published by Mark Adler. The copyright notice
for the C implementation is included below. This implementation varies from the C
original.

Any part of this implementation that is not covered by the original
notice is Copyright (c) 2012 James Telfer, and is released under the Apache 2.0 license:
see http://www.apache.org/licenses/LICENSE-2.0.html.

It should be noted that this algorithm was originally implemented by
PKWare, and while there was no reference to their implementation
there may be portions that come under patents originating from that
company.

The license terms do not and cannot cover any part of this work that
is covered by patent claims of any other entity.


https://github.com/madler/zlib/blob/master/contrib/blast/
blast.c

Copyright (C) 2003 Mark Adler
version 1.1, 16 Feb 2003

This software is provided 'as-is', without any express or implied
warranty.  In no event will the author be held liable for any damages
arising from the use of this software.

Permission is granted to anyone to use this software for any purpose,
including commercial applications, and to alter it and redistribute it
freely, subject to the following restrictions:

1. The origin of this software must not be misrepresented; you must not
    claim that you wrote the original software. If you use this software
    in a product, an acknowledgment in the product documentation would be
    appreciated but is not required.
2. Altered source versions must be plainly marked as such, and must not be
    misrepresented as being the original software.
3. This notice may not be removed or altered from any source distribution.

Mark Adler    madler@alumni.caltech.edu
 */
using System;
using System.Buffers;
using System.IO;
using Blast.Core;

namespace Blast
{
    public partial class BlastDecoder
    {
        public const int MAX_WIN = 4096;

        private const int InputBufferSize = 65536;
        private const int OutputBufferSize = 65536;

        private readonly Stream _inputStream;
        private readonly Stream _outputStream;
        private readonly bool _allowConcatenatedStreams;
        private readonly bool _allowMissingEndMarker;
#if NET
        private readonly BlastInputFormat _inputFormat;
#endif

        /// <summary>
        /// <para>Initialises a decoder that reads PKWare DCL implode data from
        /// <paramref name="inputStream"/> and writes decompressed bytes to
        /// <paramref name="outputStream"/>.</para>
        /// </summary>
        public BlastDecoder(Stream inputStream, Stream outputStream)
        {
            _inputStream = inputStream;
            _outputStream = outputStream;
            _allowConcatenatedStreams = true;
            _allowMissingEndMarker = true;
        }

        /// <summary>
        /// Decode PKWare Compression Library stream.
        /// </summary>
        public void Decompress()
        {
            byte[] inputBuffer = ArrayPool<byte>.Shared.Rent(InputBufferSize);
            byte[] outputBuffer = ArrayPool<byte>.Shared.Rent(OutputBufferSize);
            byte[] windowBuffer = ArrayPool<byte>.Shared.Rent(MAX_WIN);

            BlastDecoderCore core = BlastDecoderCore.Create(
                window: windowBuffer,
                multiStream: _allowConcatenatedStreams,
                allowMissingEndMarker: _allowMissingEndMarker,
                outputIsScratch: true);
#if NET
            bool useDbc = _inputFormat == BlastInputFormat.DatasusDbc;
            DbcHeaderReader dbc = useDbc ? DbcHeaderReader.Create() : default;
#endif

            try
            {
                int inputOffset = 0;
                int inputCount = 0;
                bool isFinalBlock = false;

                while (true)
                {
                    if (inputCount == 0 && !isFinalBlock)
                    {
                        inputOffset = 0;
                        inputCount = _inputStream.Read(inputBuffer, 0, InputBufferSize);
                        if (inputCount == 0)
                        {
                            isFinalBlock = true;
                        }
                    }

#if NET
                    DecodeStatus status = useDbc
                        ? dbc.Decode(
                            ref core,
                            inputBuffer.AsSpan(inputOffset, inputCount),
                            outputBuffer.AsSpan(0, OutputBufferSize),
                            out int consumed,
                            out int written,
                            isFinalBlock)
                        : core.Decode(
                            inputBuffer.AsSpan(inputOffset, inputCount),
                            outputBuffer.AsSpan(0, OutputBufferSize),
                            out consumed,
                            out written,
                            isFinalBlock);
#else
                    DecodeStatus status = core.Decode(
                        inputBuffer.AsSpan(inputOffset, inputCount),
                        outputBuffer.AsSpan(0, OutputBufferSize),
                        out int consumed,
                        out int written,
                        isFinalBlock);
#endif

                    inputOffset += consumed;
                    inputCount -= consumed;

                    if (written > 0)
                    {
                        _outputStream.Write(outputBuffer, 0, written);
                    }

                    switch (status)
                    {
                        case DecodeStatus.Done:
                            return;

                        case DecodeStatus.OutputFull:
                            continue;

                        case DecodeStatus.NeedMoreInput:
                            CompactInputBuffer(inputBuffer, ref inputOffset, inputCount);

                            int bytesRead = _inputStream.Read(
                                inputBuffer,
                                inputCount,
                                InputBufferSize - inputCount);
                            if (bytesRead == 0)
                            {
                                isFinalBlock = true;
                            }
                            else
                            {
                                inputCount += bytesRead;
                            }

                            continue;

                        case DecodeStatus.InvalidData:
#if NET
                            throw useDbc
                                ? dbc.CreateException(core.ErrorReason)
                                : CreateException(core.ErrorReason);
#else
                            throw CreateException(core.ErrorReason);
#endif
                    }
                }
            }
            finally
            {
                core.Dispose();
                ArrayPool<byte>.Shared.Return(windowBuffer, clearArray: false);
                ArrayPool<byte>.Shared.Return(outputBuffer, clearArray: false);
                ArrayPool<byte>.Shared.Return(inputBuffer, clearArray: false);
            }
        }

        internal static void CompactInputBuffer(byte[] inputBuffer, ref int inputOffset, int inputCount)
        {
            if (inputCount > 0 && inputOffset > 0)
            {
                Buffer.BlockCopy(inputBuffer, inputOffset, inputBuffer, 0, inputCount);
                inputOffset = 0;
            }
            else if (inputCount == 0)
            {
                inputOffset = 0;
            }
        }

        internal static BlastException CreateException(BlastErrorReason reason)
        {
            switch (reason)
            {
                case BlastErrorReason.InvalidLiteralFlag:
                    return new BlastException(BlastException.LiteralFlagMessage);

                case BlastErrorReason.InvalidDictionarySize:
                    return new BlastException(BlastException.DictionarySizeMessage);

                case BlastErrorReason.DistanceTooFarBack:
                    return new BlastException(BlastException.DistanceMessage);

                case BlastErrorReason.UnexpectedEndOfInput:
                default:
                    return new BlastException(BlastException.OutOfInputMessage);
            }
        }
    }
}
