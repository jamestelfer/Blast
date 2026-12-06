// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

using BenchmarkDotNet.Attributes;
using Blast;

namespace BlastBenchmarks;

/// <summary>
/// Measures decompression throughput and memory allocations across representative
/// corpus inputs spanning sizes, literal modes and dictionary sizes.
/// </summary>
[MemoryDiagnoser]
public class DecompressBenchmarks
{
    private byte[] _compressed = Array.Empty<byte>();
    private byte[] _outputBuffer = Array.Empty<byte>();
    private int _expectedLength;

    /// <summary>
    /// Corpus case identifiers selected from BlastTest/test-data/manifest.json.
    /// </summary>
    [Params(
        // Small real-world log (6,932 B, binary, 1024-byte dictionary)
        "real-world-test-log",
        // Medium text (65,651 B): binary and ASCII across all three dictionary sizes
        "lorem-medium.binary-1024",
        "lorem-medium.binary-2048",
        "lorem-medium.binary-4096",
        "lorem-medium.ascii-1024",
        "lorem-medium.ascii-2048",
        "lorem-medium.ascii-4096",
        // Incompressible data (65,536 B): stresses literal decoding in binary and ASCII modes
        "random-64k.binary-4096",
        "random-64k.ascii-4096",
        // Long copy run (100,000 B): stresses sliding-window copy loops
        "run-100k.binary-4096",
        // Medium-large mixed workload (262,144 B): binary and ASCII
        "mixed-256k.binary-4096",
        "mixed-256k.ascii-4096",
        // Large text (~1 MB): binary and ASCII across dictionary sizes
        "lorem-large.binary-1024",
        "lorem-large.binary-4096",
        "lorem-large.ascii-4096",
        // Real-world DATASUS CNES .dbc payload (685,627 B, binary, 4096-byte dictionary)
        "datasus-stac2401")]
    public string CaseId { get; set; } = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        var corpusCase = CorpusLoader.LoadCase(CaseId);
        _compressed = corpusCase.CompressedBytes;
        _expectedLength = corpusCase.DecompressedBytes;
        _outputBuffer = new byte[_expectedLength];
    }

    /// <summary>
    /// Decompresses via the compatible <see cref="BlastDecoder"/> stream API into a
    /// pre-sized <see cref="MemoryStream"/> so output stream resizing does not mask
    /// decoder allocations.
    /// </summary>
    [Benchmark(Description = "BlastDecoder.Decompress")]
    public long StreamDecompress()
    {
        using var input = new MemoryStream(_compressed, writable: false);
        using var output = new MemoryStream(_outputBuffer, writable: true);
        new BlastDecoder(input, output).Decompress();
        return output.Position;
    }
}
