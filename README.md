# Blast

A C# decompressor for the PKWare Data Compression Library (DCL) "implode" format
(often distributed as `implode.dll`), ported from [Mark Adler's](https://github.com/madler/)
C implementation (`blast.c`, 2003). The format was originally reverse-engineered
by Ben Rudiak-Gould in 2001.

## Quickstart

Install the package from NuGet:

<!-- x-release-please-start-version -->
```bash
dotnet add package Blast --version 1.0.0
```
<!-- x-release-please-end -->

Decompress from an input `Stream` to an output `Stream`:

```csharp
using System.IO;
using Blast;

using Stream input = File.OpenRead("compressed.bin");
using Stream output = File.Create("decompressed.bin");

new BlastDecoder(input, output).Decompress();
```

## .NET version support

The `Blast` package multi-targets `netstandard2.0` and `net10.0`:

- **`net10.0`**: .NET 10 and later (no external dependencies) — includes the compatible
  `BlastDecoder` / `BlastException` API plus asynchronous decoding, `BlastDecompressionStream`,
  `BlastCodec`, and `BlastDecompressOptions`
- **`netstandard2.0`**: .NET Framework 4.6.1+, .NET Core 2.0+, and other .NET Standard 2.0-compatible
  runtimes (depends on `System.Memory`) — exposes the compatible `BlastDecoder` / `BlastException` API

## API

### Compatible stream-to-stream decoder (`netstandard2.0` and `net10.0`)

- `BlastDecoder(Stream inputStream, Stream outputStream)` with `Decompress()` (and `MAX_WIN = 4096`)
- `BlastException`, thrown on malformed data or truncated input, with public message constants for each error condition

### Asynchronous stream-to-stream decoder (`net10.0`)

```csharp
using Blast;

var options = new BlastDecompressOptions
{
    AllowConcatenatedStreams = true,
    AllowMissingEndMarker = true
};

await new BlastDecoder(sourceStream, destinationStream, options)
    .DecompressAsync(cancellationToken);
```

### Readable decompressing stream (`net10.0`)

`BlastDecompressionStream` pulls compressed bytes on demand and supports both synchronous
and `ValueTask`-based asynchronous reads:

```csharp
using Blast;

// Synchronous
using (var decompressor = new BlastDecompressionStream(sourceStream, leaveOpen: true))
{
    decompressor.CopyTo(destinationStream);
}

// Asynchronous
await using (var decompressor = new BlastDecompressionStream(sourceStream, leaveOpen: true))
{
    byte[] buffer = new byte[16384];
    int bytesRead;
    while ((bytesRead = await decompressor.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
    {
        await destinationStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
    }
}
```

### In-memory span helpers (`net10.0`)

`BlastCodec` operates directly on spans for compressed data already held in memory:

```csharp
using System.Buffers;
using Blast;

// Allocate and return the decompressed byte array
byte[] decompressed = BlastCodec.Decompress(compressedSpan);

// Zero-allocation decode into a caller-supplied buffer.
// Never throws: returns false with bytesWritten = 0 when destination is too small,
// when the input is invalid or truncated, or when options are invalid.
if (BlastCodec.TryDecompress(compressedSpan, destinationSpan, out int bytesWritten))
{
    ReadOnlySpan<byte> payload = destinationSpan[..bytesWritten];
}

// Exception-free OperationStatus overload (distinguishes DestinationTooSmall from InvalidData)
OperationStatus status = BlastCodec.Decompress(
    compressedSpan,
    destinationSpan,
    out int bytesConsumed,
    out int written);
```

All throwing APIs (`BlastDecoder`, `BlastDecompressionStream`, and
`BlastCodec.Decompress(ReadOnlySpan<byte>)`) report malformed compressed data via
`BlastException`. `BlastCodec.TryDecompress` and the `OperationStatus`-returning
`BlastCodec.Decompress` overload never throw.

## Variations from `blast.c`

Some legacy formats store multiple compressed streams back to back, each terminated by an end-of-stream marker. Whereas `blast.c` stops after the first stream, `BlastDecoder` checks for remaining input and continues decompressing concatenated streams until the input is exhausted. Streams that end cleanly on a byte boundary without an explicit end-of-stream marker are also accepted. On `net10.0`, both behaviours can be configured via `BlastDecompressOptions`.

## Compression format

- Notes on the Blast/implode format collated from the original code: [docs/format.md](docs/format.md)
- Detailed protocol description of this decoder's behaviour: [docs/protocol.md](docs/protocol.md)
- Standalone wire format specification: [docs/blast-protocol.md](docs/blast-protocol.md)

## Benchmarks

Decompression throughput and allocation benchmarks live in `BlastBenchmarks/` and run via `just`:

```bash
just bench        # full baseline configuration
just bench-quick  # short job for rapid comparisons
```

Both recipes forward optional BenchmarkDotNet arguments (for example `just bench --filter '*datasus*'`). Baseline measurements and methodology are recorded in [docs/benchmarks/baseline.md](docs/benchmarks/baseline.md), resumable core measurements in [docs/benchmarks/issue-25.md](docs/benchmarks/issue-25.md), and modern API measurements in [docs/benchmarks/issue-26.md](docs/benchmarks/issue-26.md).
