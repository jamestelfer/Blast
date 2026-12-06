// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

using System;

namespace Blast
{
    /// <summary>
    /// Selects how literal bytes are coded in a PKWare DCL implode stream.
    /// </summary>
    public enum BlastLiteralMode
    {
        /// <summary>
        /// Uncoded binary literals (fixed 8-bit plain integers; 9 bits per literal including flag).
        /// Best suited to binary and general-purpose payloads.
        /// </summary>
        Binary = 0,

        /// <summary>
        /// Huffman-coded ASCII literals using the fixed specification table (5–14 bits per literal
        /// including flag). Best suited to English-like plain text.
        /// </summary>
        Ascii = 1
    }

    /// <summary>
    /// Selects the sliding-window dictionary size (and header code <c>k</c>) for a PKWare DCL
    /// implode stream.
    /// </summary>
    public enum BlastDictionarySize
    {
        /// <summary>1,024-byte sliding window (<c>k = 4</c>).</summary>
        Size1024 = 4,

        /// <summary>2,048-byte sliding window (<c>k = 5</c>).</summary>
        Size2048 = 5,

        /// <summary>4,096-byte sliding window (<c>k = 6</c>).</summary>
        Size4096 = 6
    }

    /// <summary>
    /// Configuration options for PKWare DCL implode compression APIs on <c>net10.0</c>.
    /// </summary>
    public sealed class BlastCompressOptions
    {
        /// <summary>
        /// Default options: binary literal mode with a 4,096-byte sliding dictionary.
        /// </summary>
        public static BlastCompressOptions Default { get; } = new BlastCompressOptions();

        /// <summary>
        /// Literal coding mode written to stream header byte 0. Defaults to
        /// <see cref="BlastLiteralMode.Binary"/>.
        /// </summary>
        public BlastLiteralMode LiteralMode { get; init; } = BlastLiteralMode.Binary;

        /// <summary>
        /// Sliding-window dictionary size written to stream header byte 1. Defaults to
        /// <see cref="BlastDictionarySize.Size4096"/>.
        /// </summary>
        public BlastDictionarySize DictionarySize { get; init; } = BlastDictionarySize.Size4096;

        internal static void Validate(BlastCompressOptions options)
        {
            if (options.LiteralMode != BlastLiteralMode.Binary &&
                options.LiteralMode != BlastLiteralMode.Ascii)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    options.LiteralMode,
                    "Unsupported BlastLiteralMode value.");
            }

            if (options.DictionarySize != BlastDictionarySize.Size1024 &&
                options.DictionarySize != BlastDictionarySize.Size2048 &&
                options.DictionarySize != BlastDictionarySize.Size4096)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    options.DictionarySize,
                    "Unsupported BlastDictionarySize value.");
            }
        }
    }
}
