// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

namespace Blast
{
    /// <summary>
    /// Selects the container framing expected by the decompressor.
    /// </summary>
    public enum BlastInputFormat
    {
        /// <summary>
        /// Raw PKWare DCL implode stream (or concatenated streams).
        /// </summary>
        Raw = 0,

        /// <summary>
        /// DATASUS <c>.dbc</c> container: a DBF header of <c>H</c> bytes (little-endian 16-bit
        /// length at bytes 8–9), a 4-byte CRC (skipped), and one PKWare DCL implode stream.
        /// Output begins with the unmodified DBF header followed by the decompressed body.
        /// </summary>
        DatasusDbc = 1
    }

    /// <summary>
    /// Options controlling PKWare DCL implode decompression behaviour.
    /// </summary>
    public sealed partial class BlastDecompressOptions
    {
        /// <summary>
        /// Gets a shared instance configured with the default decompression options.
        /// </summary>
        public static BlastDecompressOptions Default { get; } = new BlastDecompressOptions();

        /// <summary>
        /// Gets the input container framing. Defaults to <see cref="BlastInputFormat.Raw"/>.
        /// </summary>
        public BlastInputFormat InputFormat { get; init; } = BlastInputFormat.Raw;

        /// <summary>
        /// Gets a value indicating whether decoding continues across concatenated implode
        /// streams until input ends. Defaults to <c>true</c>. Ignored (treated as a single
        /// stream) when <see cref="InputFormat"/> is <see cref="BlastInputFormat.DatasusDbc"/>.
        /// </summary>
        public bool AllowConcatenatedStreams { get; init; } = true;

        /// <summary>
        /// Gets a value indicating whether a stream ending cleanly at a symbol boundary with
        /// only zero bits remaining in the final byte succeeds without an end-of-stream marker.
        /// Defaults to <c>true</c>.
        /// </summary>
        public bool AllowMissingEndMarker { get; init; } = true;

        /// <summary>
        /// Validates the options without throwing. A <see langword="null"/> reference represents
        /// <see cref="Default"/> and is always valid.
        /// </summary>
        internal static bool TryValidate(BlastDecompressOptions? options, out BlastDecompressOptions effective)
        {
            if (options is null)
            {
                effective = Default;
                return true;
            }

            if (!options.TryValidate())
            {
                effective = Default;
                return false;
            }

            effective = options;
            return true;
        }

        /// <summary>
        /// Returns <see langword="true"/> when all option values on this instance are valid;
        /// never throws.
        /// </summary>
        internal bool TryValidate()
        {
            return InputFormat == BlastInputFormat.Raw || InputFormat == BlastInputFormat.DatasusDbc;
        }
    }
}
