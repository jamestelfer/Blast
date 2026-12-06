// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#if !BLAST_NETSTANDARD20

using System.Buffers;
using BenchmarkDotNet.Attributes;
using Blast;

namespace BlastBenchmarks;

/// <summary>
/// Measures compression throughput and managed heap allocations for the clean-room encoder
/// across representative corpus originals in both literal modes and dictionary sizes.
/// </summary>
[MemoryDiagnoser]
public class EncodeBenchmarks
{
    private byte[] _original = [];
    private byte[] _destinationBuffer = [];
    private BlastCompressOptions _options = BlastCompressOptions.Default;

    /// <summary>
    /// Representative corpus cases matching the decompression benchmark suite.
    /// </summary>
    [Params(
        "real-world-test-log",
        "lorem-medium.binary-1024",
        "lorem-medium.binary-4096",
        "lorem-medium.ascii-4096",
        "random-64k.binary-4096",
        "random-64k.ascii-4096",
        "run-100k.binary-4096",
        "mixed-256k.binary-4096",
        "lorem-large.binary-4096",
        "datasus-stac2401")]
    public string CaseId { get; set; } = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        var encodeCase = CorpusLoader.LoadEncodeCase(CaseId);
        _original = encodeCase.OriginalBytes;
        _options = new BlastCompressOptions
        {
            LiteralMode = encodeCase.Mode,
            DictionarySize = encodeCase.DictionarySize
        };
        // Worst-case incompressible ASCII output is 14/8 = 1.75x plus header/trailer.
        _destinationBuffer = new byte[Math.Max(256, _original.Length * 2 + 64)];
    }

    /// <summary>
    /// Zero-allocation in-memory compression into a caller-supplied span (internal history and
    /// hash tables are rented from <see cref="ArrayPool{T}.Shared"/>).
    /// </summary>
    [Benchmark(Description = "BlastCodec.TryCompress")]
    public int CodecTryCompress()
    {
        if (!BlastCodec.TryCompress(_original, _destinationBuffer, out int bytesWritten, _options))
        {
            throw new InvalidOperationException("Destination buffer unexpectedly too small.");
        }

        return bytesWritten;
    }

    /// <summary>
    /// In-memory compression allocating the exact compressed output array.
    /// </summary>
    [Benchmark(Description = "BlastCodec.Compress(span)")]
    public int CodecCompressArray()
    {
        byte[] result = BlastCodec.Compress(_original, _options);
        return result.Length;
    }

    /// <summary>
    /// Streaming synchronous compression via <see cref="BlastCompressionStream"/>.
    /// </summary>
    [Benchmark(Description = "BlastCompressionStream.Write")]
    public long CompressionStreamWrite()
    {
        using var output = new MemoryStream(_destinationBuffer, writable: true);
        using (var stream = new BlastCompressionStream(output, _options, leaveOpen: true))
        {
            stream.Write(_original);
        }

        return output.Position;
    }
}

#endif
