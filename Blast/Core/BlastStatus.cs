// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

namespace Blast.Core
{
    /// <summary>
    /// Result of a single call to <see cref="BlastDecoderCore.Decode"/>.
    /// </summary>
    internal enum DecodeStatus
    {
        /// <summary>Stream (or all concatenated streams) completed cleanly.</summary>
        Done,

        /// <summary>Caller must supply more input or set <c>isFinalBlock</c> to <c>true</c>.</summary>
        NeedMoreInput,

        /// <summary>Caller must drain output and invoke decode again with fresh output space.</summary>
        OutputFull,

        /// <summary>Malformed compressed input; inspect <see cref="BlastDecoderCore.ErrorReason"/>.</summary>
        InvalidData
    }

    /// <summary>
    /// Reason a stream failed decoding with <see cref="DecodeStatus.InvalidData"/>.
    /// </summary>
    internal enum BlastErrorReason
    {
        /// <summary>No error.</summary>
        None,

        /// <summary>Header byte 0 was greater than 1.</summary>
        InvalidLiteralFlag,

        /// <summary>Header byte 1 was outside 4..6.</summary>
        InvalidDictionarySize,

        /// <summary>A back-reference distance exceeded the bytes produced in the current stream.</summary>
        DistanceTooFarBack,

        /// <summary>The final block ended mid-header, mid-token, or with non-zero trailing bits.</summary>
        UnexpectedEndOfInput
    }
}
