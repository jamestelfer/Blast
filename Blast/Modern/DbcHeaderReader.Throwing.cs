// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#nullable enable

using Blast.Core;

namespace Blast
{
    internal partial struct DbcHeaderReader
    {
        internal const string TruncatedHeaderMessage = "DATASUS .dbc header is truncated";
        internal const string InvalidHeaderLengthMessage = "DATASUS .dbc header length is less than 32 bytes";
        internal const string TruncatedCrcMessage = "DATASUS .dbc CRC is truncated";

        internal BlastException CreateException(BlastErrorReason coreError) =>
            _error switch
            {
                DbcErrorReason.TruncatedHeader => new BlastException(TruncatedHeaderMessage),
                DbcErrorReason.InvalidHeaderLength => new BlastException(InvalidHeaderLengthMessage),
                DbcErrorReason.TruncatedCrc => new BlastException(TruncatedCrcMessage),
                DbcErrorReason.EmptyPayload => new BlastException(BlastException.OutOfInputMessage),
                _ => BlastDecoder.CreateException(coreError)
            };
    }
}
