# Blast

A C# compressor and decompressor for the PKWare Data Compression Library (DCL) "implode"
format (often distributed as `implode.dll`). The decompressor is ported from
[Mark Adler's](https://github.com/madler/) C implementation (`blast.c`, 2003); the format
was originally reverse-engineered by Ben Rudiak-Gould in 2001. On `net10.0`, Blast also
includes a clean-room implode encoder written from [docs/blast-protocol.md](docs/blast-protocol.md),
a specification derived from PKLib's excellent `implode.c` implementation by Ladislav Zezula (see [LICENSE.md](LICENSE.md)),
and direct DATASUS `.dbc` decoding.

## Quickstart

Install the package from NuGet:

<!-- x-release-please-start-version -->
```bash
dotnet add package Blast --version 2.0.1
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

The `Blast` package multi-targets `netstandard2.0`, `net8.0` and `net10.0`:

- **`net10.0`**: .NET 10 and later (no external dependencies) — includes the compatible
  `BlastDecoder` / `BlastException` API plus asynchronous decoding, `BlastDecompressionStream`,
  `BlastCodec`, `BlastDecompressOptions`, direct DATASUS `.dbc` decoding via
  `BlastInputFormat.DatasusDbc`, and the clean-room implode encoder (`BlastCompressionStream`,
  `BlastCodec.Compress` / `TryCompress`, `BlastCompressOptions`, `BlastLiteralMode`,
  `BlastDictionarySize`)
- **`net8.0`**: .NET 8 and 9, including Godot 4 .NET projects (no external dependencies) — the
  same public API as `net10.0`, built from the same source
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

### DATASUS `.dbc` files (`net10.0`)

DATASUS `.dbc` files wrap a single PKWare DCL implode stream with a standard DBF header
(`H` bytes, where `H` is stored as a little-endian unsigned 16-bit integer at bytes 8–9)
followed by a 4-byte CRC. Setting `InputFormat = BlastInputFormat.DatasusDbc` decodes a
`.dbc` file directly to a complete `.dbf` file with no preprocessing:

```csharp
using Blast;

var dbcOptions = new BlastDecompressOptions
{
    InputFormat = BlastInputFormat.DatasusDbc
};

// Stream-to-stream (sync or async)
await new BlastDecoder(dbcStream, dbfStream, dbcOptions).DecompressAsync(cancellationToken);

// Readable stream
await using (var dbfReader = new BlastDecompressionStream(dbcStream, dbcOptions, leaveOpen: true))
{
    await dbfReader.CopyToAsync(dbfStream, cancellationToken);
}

// In-memory
byte[] dbfBytes = BlastCodec.Decompress(dbcSpan, dbcOptions);
```

When `InputFormat` is `BlastInputFormat.DatasusDbc`:

- The unmodified `H`-byte DBF header is copied to the start of the output, followed by the
  decompressed body. For `BlastCodec.TryDecompress` and the `OperationStatus` overload, the
  copied header bytes count towards `bytesWritten`.
- The 4-byte CRC between the header and payload is skipped without validation, matching
  `read.dbc`'s `dbc2dbf`.
- Exactly one implode stream is decoded (`AllowConcatenatedStreams` is ignored), and any
  trailing bytes after the end of that stream are ignored, matching `dbc2dbf`.
- Malformed or truncated `.dbc` framing (fewer than 10 bytes, `H < 32`, header truncated
  before `H` bytes, or CRC truncated before 4 bytes) throws `BlastException` from the
  throwing APIs (`BlastDecoder`, `BlastDecompressionStream`, and
  `BlastCodec.Decompress(ReadOnlySpan<byte>)`), returns `false` with `bytesWritten = 0`
  from `BlastCodec.TryDecompress`, and returns `OperationStatus.InvalidData` from the
  `OperationStatus` overload. An undefined `BlastInputFormat` value throws
  `ArgumentOutOfRangeException` from the throwing APIs, returns `false` with
  `bytesWritten = 0` from `BlastCodec.TryDecompress`, and returns
  `OperationStatus.InvalidData` with zero counts from the `OperationStatus` overload.

### Clean-room implode encoder (`net10.0`)

`BlastCodec` and `BlastCompressionStream` compress data into PKWare DCL implode streams
using either binary or ASCII literal coding and a 1,024-, 2,048- or 4,096-byte dictionary:

```csharp
using System.Buffers;
using Blast;

var compressOptions = new BlastCompressOptions
{
    LiteralMode = BlastLiteralMode.Binary,
    DictionarySize = BlastDictionarySize.Size4096
};

// In-memory compression returning a newly allocated byte array
byte[] compressed = BlastCodec.Compress(inputSpan, compressOptions);

// Zero-allocation compression into a caller-supplied buffer.
// Never throws: returns false with bytesWritten = 0 when destination is too small
// or when options are invalid.
if (BlastCodec.TryCompress(inputSpan, destinationSpan, out int bytesWritten, compressOptions))
{
    ReadOnlySpan<byte> stream = destinationSpan[..bytesWritten];
}

// Exception-free OperationStatus overload (returns DestinationTooSmall when the buffer
// is too small, and InvalidData with zero counts when options are invalid)
OperationStatus status = BlastCodec.Compress(
    inputSpan,
    destinationSpan,
    out int consumed,
    out int written,
    compressOptions);

// Write-only compressing stream (sync or async; writes the end-of-stream marker on dispose)
await using (var compressor = new BlastCompressionStream(outputStream, compressOptions, leaveOpen: true))
{
    await compressor.WriteAsync(inputMemory, cancellationToken);
}
```

Invalid options (an undefined `BlastLiteralMode` or `BlastDictionarySize`) throw
`ArgumentOutOfRangeException` from the throwing APIs (`BlastCodec.Compress(ReadOnlySpan<byte>)`
and `BlastCompressionStream`), return `false` with `bytesWritten = 0` from
`BlastCodec.TryCompress`, and return `OperationStatus.InvalidData` with zero counts from the
`OperationStatus` `BlastCodec.Compress` overload.

## Variations from `blast.c`

Some legacy formats store multiple compressed streams back to back, each terminated by an end-of-stream marker. Whereas `blast.c` stops after the first stream, `BlastDecoder` checks for remaining input and continues decompressing concatenated streams until the input is exhausted. Streams that end cleanly on a byte boundary without an explicit end-of-stream marker are also accepted. On `net10.0`, both behaviours can be configured via `BlastDecompressOptions`.

## Compression format

- Notes on the Blast/implode format collated from the original code: [docs/format.md](docs/format.md)
- Detailed protocol description of this decoder's behaviour: [docs/protocol.md](docs/protocol.md)
- Standalone wire format specification: [docs/blast-protocol.md](docs/blast-protocol.md)

## Performance

Since v2.0.0, `BlastDecoder.Decompress()` is 2.5×–8.8× faster than v1.0.0 on both `netstandard2.0` and `net10.0`. For example, it decodes the DATASUS `.dbc` sample at 1,142 MB/s against 345 MB/s, and English text at about 350 MB/s against 85 MB/s. Per-call allocation drops from 24.3 KB to 168 B, because decoder buffers are rented from `ArrayPool<byte>.Shared`. On `net10.0`, `BlastCodec.TryDecompress` allocates nothing. Figures come from a Raspberry Pi 5 (Cortex-A76, .NET 10); see [docs/benchmarks/issue-25.md](docs/benchmarks/issue-25.md).

## Benchmarks

Decompression throughput and allocation benchmarks live in `BlastBenchmarks/` and run via `just`:

```bash
just bench          # full baseline configuration
just bench-quick    # short job for rapid comparisons
just bench-compare  # this tree against a baseline commit, on this machine, for both builds
```

The first two recipes forward optional BenchmarkDotNet arguments (for example `just bench --filter '*datasus*'`). Absolute throughput varies widely between machines, so judge a change with `just bench-compare`. It benchmarks a baseline commit (by default the merge base with `origin/main`, or the first argument, as in `just bench-compare v2.0.0`) and the working tree on the same host for `net10.0` and `netstandard2.0`, and prints per-case speedups; further arguments go to BenchmarkDotNet (for example `just bench-compare --job short`). Baseline measurements and methodology are recorded in [docs/benchmarks/baseline.md](docs/benchmarks/baseline.md), resumable core measurements in [docs/benchmarks/issue-25.md](docs/benchmarks/issue-25.md), modern API measurements in [docs/benchmarks/issue-26.md](docs/benchmarks/issue-26.md), decoder throughput work in [docs/benchmarks/decoder-throughput.md](docs/benchmarks/decoder-throughput.md), encoder ratios and throughput in [docs/benchmarks/encoder.md](docs/benchmarks/encoder.md), and optimised encoder throughput in [docs/benchmarks/encoder-throughput.md](docs/benchmarks/encoder-throughput.md).
