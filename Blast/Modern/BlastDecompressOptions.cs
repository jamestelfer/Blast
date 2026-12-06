// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

namespace Blast
{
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
        /// Gets a value indicating whether decoding continues across concatenated implode
        /// streams until input ends. Defaults to <c>true</c>.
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
            // All currently defined options are booleans and therefore valid; future option
            // properties (such as BlastInputFormat) add their non-throwing checks here so
            // ValidateOrDefault and TryValidate stay in lockstep.
            return true;
        }
    }
}
