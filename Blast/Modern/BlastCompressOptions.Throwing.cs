// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

using System;

namespace Blast
{
    public sealed partial class BlastCompressOptions
    {
        /// <summary>
        /// Validates the options and throws an <see cref="ArgumentOutOfRangeException"/> if any
        /// setting is invalid. A <see langword="null"/> reference represents
        /// <see cref="Default"/> and is always valid.
        /// </summary>
        internal static BlastCompressOptions ValidateOrDefault(
            BlastCompressOptions? options,
            string paramName = "options")
        {
            if (TryValidate(options, out BlastCompressOptions effective))
            {
                return effective;
            }

            if (options!.LiteralMode != BlastLiteralMode.Binary &&
                options.LiteralMode != BlastLiteralMode.Ascii)
            {
                throw new ArgumentOutOfRangeException(
                    paramName,
                    options.LiteralMode,
                    "Unsupported BlastLiteralMode value.");
            }

            throw new ArgumentOutOfRangeException(
                paramName,
                options.DictionarySize,
                "Unsupported BlastDictionarySize value.");
        }
    }
}
