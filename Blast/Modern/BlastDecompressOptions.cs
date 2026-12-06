// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

namespace Blast
{
    /// <summary>
    /// Options controlling PKWare DCL implode decompression behaviour.
    /// </summary>
    public sealed class BlastDecompressOptions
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
    }
}
