// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

#if !BLAST_NETSTANDARD20

using System.Buffers;
using BenchmarkDotNet.Attributes;
using Blast;

namespace BlastBenchmarks;

/// <summary>
/// Measures throughput and heap allocations for the modern <c>net10.0</c> APIs:
/// <see cref="BlastCodec.TryDecompress"/>, <see cref="BlastCodec.Decompress(ReadOnlySpan{byte}, BlastDecompressOptions?)"/>,
/// <see cref="BlastDecompressionStream"/> (sync and async reads), and
/// <see cref="BlastDecoder.DecompressAsync"/>.
/// </summary>
[MemoryDiagnoser]
public class ModernApiBenchmarks
{
    private const int StreamReadChunkSize = 32768;

    private byte[] _compressed = [];
    private byte[] _outputBuffer = [];
    private byte[] _streamReadBuffer = [];

    /// <summary>
    /// Representative corpus cases spanning small, medium, large, binary, ASCII,
    /// incompressible, copy-heavy and real-world payloads.
    /// </summary>
    [Params(
        "real-world-test-log",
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
        var corpusCase = CorpusLoader.LoadCase(CaseId);
        _compressed = corpusCase.CompressedBytes;
        _outputBuffer = new byte[corpusCase.DecompressedBytes];
        _streamReadBuffer = new byte[StreamReadChunkSize];
    }

    /// <summary>
    /// Zero-allocation in-memory decompression into a caller-supplied span.
    /// </summary>
    [Benchmark(Description = "BlastCodec.TryDecompress")]
    public int CodecTryDecompress()
    {
        if (!BlastCodec.TryDecompress(_compressed, _outputBuffer, out int bytesWritten))
        {
            throw new InvalidOperationException("Destination buffer unexpectedly too small.");
        }

        return bytesWritten;
    }

    /// <summary>
    /// Exception-free <see cref="OperationStatus"/> decompression into a caller-supplied span.
    /// </summary>
    [Benchmark(Description = "BlastCodec.Decompress(OperationStatus)")]
    public int CodecOperationStatusDecompress()
    {
        OperationStatus status = BlastCodec.Decompress(_compressed, _outputBuffer, out _, out int bytesWritten);
        if (status != OperationStatus.Done)
        {
            throw new InvalidOperationException($"Unexpected OperationStatus: {status}.");
        }

        return bytesWritten;
    }

    /// <summary>
    /// In-memory decompression allocating the exact output array.
    /// </summary>
    [Benchmark(Description = "BlastCodec.Decompress(span)")]
    public int CodecDecompressArray()
    {
        byte[] result = BlastCodec.Decompress(_compressed);
        return result.Length;
    }

    /// <summary>
    /// Synchronous on-demand streaming decompression via <see cref="BlastDecompressionStream"/>.
    /// Allocates only fixed stream-construction objects regardless of read loop count.
    /// </summary>
    [Benchmark(Description = "BlastDecompressionStream.Read")]
    public long DecompressionStreamRead()
    {
        using var input = new MemoryStream(_compressed, writable: false);
        using var stream = new BlastDecompressionStream(input, leaveOpen: true);

        long total = 0;
        int read;
        while ((read = stream.Read(_streamReadBuffer.AsSpan())) > 0)
        {
            total += read;
        }

        return total;
    }

    /// <summary>
    /// Asynchronous on-demand streaming decompression via <see cref="BlastDecompressionStream"/>
    /// using <see cref="ValueTask{TResult}"/> reads. Steady-state reads allocate zero bytes.
    /// </summary>
    [Benchmark(Description = "BlastDecompressionStream.ReadAsync")]
    public async ValueTask<long> DecompressionStreamReadAsync()
    {
        using var input = new MemoryStream(_compressed, writable: false);
        await using var stream = new BlastDecompressionStream(input, leaveOpen: true);

        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(_streamReadBuffer.AsMemory()).ConfigureAwait(false)) > 0)
        {
            total += read;
        }

        return total;
    }

    /// <summary>
    /// Asynchronous stream-to-stream decompression via <see cref="BlastDecoder.DecompressAsync"/>.
    /// </summary>
    [Benchmark(Description = "BlastDecoder.DecompressAsync")]
    public async ValueTask<long> DecoderDecompressAsync()
    {
        using var input = new MemoryStream(_compressed, writable: false);
        using var output = new MemoryStream(_outputBuffer, writable: true);
        await new BlastDecoder(input, output).DecompressAsync().ConfigureAwait(false);
        return output.Position;
    }
}

#endif
