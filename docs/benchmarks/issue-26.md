# Modern API benchmarks (#26)

This document records throughput and managed heap allocations for the modern `net10.0`
decompression APIs introduced in issue #26, and confirms that the existing
`BlastDecoder.Decompress()` path has not regressed relative to [`issue-25.md`](issue-25.md).

## Environment

| Property | Value |
| --- | --- |
| Hardware | Raspberry Pi 5 Model B Rev 1.0 (4-core Arm64 Cortex-A76, 8 GB RAM) |
| Operating system | Linux Debian GNU/Linux 12 (bookworm), `aarch64` |
| .NET SDK | 10.0.404 |
| .NET Runtime | .NET 10.0.15 (`10.0.1526.53008`), Arm64 RyuJIT `armv8.0-a`, Concurrent Workstation GC |
| BenchmarkDotNet | 0.15.8 (`ShortRun` job: `WarmupCount=3`, `IterationCount=3`, `LaunchCount=1`) |

## Modern API results (`just bench-quick --filter '*ModernApiBenchmarks*'`)

Key allocation properties verified by `[MemoryDiagnoser]`:

- **`BlastCodec.TryDecompress` and `BlastCodec.Decompress(OperationStatus)`:** **0 B** allocated
  across every payload (from 6.9 KB to 1.05 MB). Both run directly on a stack-allocated
  `BlastDecoderCore` writing into the caller's destination span with no sliding-window allocation.
- **`BlastCodec.Decompress(ReadOnlySpan<byte>)`:** allocates the exact returned `byte[]`
  (plus ~24–197 B of array header / pooled growth overhead); intermediate buffers are rented from
  `ArrayPool<byte>.Shared`.
- **`BlastDecompressionStream.Read` and `BlastDecompressionStream.ReadAsync`:** constant **184 B**
  per full decompression regardless of payload size or read loop iterations (64 B `MemoryStream`
  in the benchmark harness + 120 B `BlastDecompressionStream` instance). Steady-state `Read` and
  `ReadAsync` calls allocate **0 B** per call.
- **`BlastDecoder.DecompressAsync`:** constant **168 B** per full decompression regardless of
  payload size (two 64 B `MemoryStream` wrappers in the harness + 40 B `BlastDecoder` instance).
  Steady-state async chunks allocate **0 B** per chunk.

| Case | Output | `TryDecompress` | `OperationStatus` | `Decompress(span)` | `Stream.Read` | `Stream.ReadAsync` | `DecompressAsync` |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 685,627 B | 1,208.88 MB/s (0 B) | 1,216.28 MB/s (0 B) | 687.30 MB/s (685,815 B) | 1,121.86 MB/s (184 B) | 1,117.00 MB/s (184 B) | 1,079.50 MB/s (168 B) |
| `lorem-large.binary-4096` | 1,048,928 B | 343.15 MB/s (0 B) | 366.87 MB/s (0 B) | 276.42 MB/s (1,049,125 B) | 356.93 MB/s (184 B) | 347.42 MB/s (184 B) | 337.10 MB/s (168 B) |
| `lorem-medium.ascii-4096` | 65,651 B | 377.25 MB/s (0 B) | 319.77 MB/s (0 B) | 343.96 MB/s (65,680 B) | 370.34 MB/s (184 B) | 360.99 MB/s (184 B) | 364.06 MB/s (168 B) |
| `lorem-medium.binary-4096` | 65,651 B | 374.74 MB/s (0 B) | 372.40 MB/s (0 B) | 361.02 MB/s (65,680 B) | 368.14 MB/s (184 B) | 355.74 MB/s (184 B) | 362.88 MB/s (168 B) |
| `mixed-256k.binary-4096` | 262,144 B | 1,023.50 MB/s (0 B) | 983.70 MB/s (0 B) | 665.97 MB/s (262,252 B) | 771.86 MB/s (184 B) | 931.32 MB/s (184 B) | 776.17 MB/s (168 B) |
| `random-64k.ascii-4096` | 65,536 B | 176.26 MB/s (0 B) | 175.42 MB/s (0 B) | 171.51 MB/s (65,560 B) | 173.97 MB/s (184 B) | 171.89 MB/s (184 B) | 172.04 MB/s (168 B) |
| `random-64k.binary-4096` | 65,536 B | 356.09 MB/s (0 B) | 285.70 MB/s (0 B) | 381.61 MB/s (65,560 B) | 281.30 MB/s (184 B) | 383.80 MB/s (184 B) | 281.31 MB/s (168 B) |
| `real-world-test-log` | 6,932 B | 793.52 MB/s (0 B) | 772.14 MB/s (0 B) | 752.05 MB/s (6,960 B) | 785.52 MB/s (184 B) | 772.21 MB/s (184 B) | 761.11 MB/s (168 B) |
| `run-100k.binary-4096` | 100,000 B | 11,298.72 MB/s (0 B) | 11,373.22 MB/s (0 B) | 1,133.99 MB/s (100,055 B) | 12,355.28 MB/s (184 B) | 11,900.64 MB/s (184 B) | 8,858.30 MB/s (168 B) |

## Regression check: `BlastDecoder.Decompress()` vs #25

Measured with `just bench-quick --filter '*DecompressBenchmarks*'` against the `net10.0`
reference numbers in [`issue-25.md`](issue-25.md). All 16 cases match #25 within normal
short-run measurement variance, with no throughput regression.

The 8 B allocation delta (`160 B` → `168 B`) is solely the two `bool` option fields added to
`BlastDecoder` (`_allowConcatenatedStreams`, `_allowMissingEndMarker`), rounding the object
size from 32 B to 40 B on 64-bit runtimes.

| Case | Output | #25 (`net10.0`) | #26 (`net10.0` quick) | Change | Allocated |
| --- | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 685,627 B | 1,072.49 MB/s | 1,131.22 MB/s | +5.5% | 168 B |
| `lorem-large.ascii-4096` | 1,048,928 B | 343.58 MB/s | 355.92 MB/s | +3.6% | 168 B |
| `lorem-large.binary-1024` | 1,048,928 B | 281.08 MB/s | 282.22 MB/s | +0.4% | 168 B |
| `lorem-large.binary-4096` | 1,048,928 B | 348.53 MB/s | 344.40 MB/s | -1.2% | 168 B |
| `lorem-medium.ascii-1024` | 65,651 B | 287.93 MB/s | 282.93 MB/s | -1.7% | 168 B |
| `lorem-medium.ascii-2048` | 65,651 B | 330.17 MB/s | 344.08 MB/s | +4.2% | 168 B |
| `lorem-medium.ascii-4096` | 65,651 B | 348.53 MB/s | 360.67 MB/s | +3.5% | 168 B |
| `lorem-medium.binary-1024` | 65,651 B | 294.55 MB/s | 288.92 MB/s | -1.9% | 168 B |
| `lorem-medium.binary-2048` | 65,651 B | 343.52 MB/s | 327.19 MB/s | -4.8% | 168 B |
| `lorem-medium.binary-4096` | 65,651 B | 343.89 MB/s | 356.66 MB/s | +3.7% | 168 B |
| `mixed-256k.ascii-4096` | 262,144 B | 473.52 MB/s | 473.18 MB/s | -0.1% | 168 B |
| `mixed-256k.binary-4096` | 262,144 B | 748.50 MB/s | 744.23 MB/s | -0.6% | 168 B |
| `random-64k.ascii-4096` | 65,536 B | 172.62 MB/s | 173.47 MB/s | +0.5% | 168 B |
| `random-64k.binary-4096` | 65,536 B | 286.10 MB/s | 266.50 MB/s | -6.9% (high variance in #25: StdDev 20.0 μs) | 168 B |
| `real-world-test-log` | 6,932 B | 775.71 MB/s | 770.10 MB/s | -0.7% | 168 B |
| `run-100k.binary-4096` | 100,000 B | 8,963.13 MB/s | 8,909.23 MB/s | -0.6% | 168 B |
