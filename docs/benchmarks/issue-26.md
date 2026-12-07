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
| `datasus-stac2401` | 685,627 B | 1,213.35 MB/s (0 B) | 1,204.49 MB/s (0 B) | 744.00 MB/s (685,815 B) | 1,197.18 MB/s (184 B) | 1,098.80 MB/s (184 B) | 1,075.05 MB/s (168 B) |
| `lorem-large.binary-4096` | 1,048,928 B | 325.43 MB/s (0 B) | 367.12 MB/s (0 B) | 274.24 MB/s (1,049,125 B) | 350.84 MB/s (184 B) | 340.92 MB/s (184 B) | 336.45 MB/s (168 B) |
| `lorem-medium.ascii-4096` | 65,651 B | 318.74 MB/s (0 B) | 359.13 MB/s (0 B) | 362.89 MB/s (65,680 B) | 366.98 MB/s (184 B) | 359.96 MB/s (184 B) | 366.10 MB/s (168 B) |
| `lorem-medium.binary-4096` | 65,651 B | 361.87 MB/s (0 B) | 363.70 MB/s (0 B) | 357.07 MB/s (65,680 B) | 358.84 MB/s (184 B) | 362.29 MB/s (184 B) | 365.48 MB/s (168 B) |
| `mixed-256k.binary-4096` | 262,144 B | 1,079.50 MB/s (0 B) | 1,048.42 MB/s (0 B) | 613.18 MB/s (262,252 B) | 750.32 MB/s (184 B) | 804.77 MB/s (184 B) | 796.73 MB/s (168 B) |
| `random-64k.ascii-4096` | 65,536 B | 175.84 MB/s (0 B) | 175.60 MB/s (0 B) | 170.04 MB/s (65,560 B) | 169.15 MB/s (184 B) | 173.51 MB/s (184 B) | 172.01 MB/s (168 B) |
| `random-64k.binary-4096` | 65,536 B | 396.91 MB/s (0 B) | 308.76 MB/s (0 B) | 382.58 MB/s (65,560 B) | 292.28 MB/s (184 B) | 333.81 MB/s (184 B) | 272.15 MB/s (168 B) |
| `real-world-test-log` | 6,932 B | 794.74 MB/s (0 B) | 777.95 MB/s (0 B) | 725.56 MB/s (6,960 B) | 776.77 MB/s (184 B) | 775.57 MB/s (184 B) | 757.31 MB/s (168 B) |
| `run-100k.binary-4096` | 100,000 B | 11,373.64 MB/s (0 B) | 11,309.97 MB/s (0 B) | 1,393.66 MB/s (100,055 B) | 12,251.07 MB/s (184 B) | 11,977.93 MB/s (184 B) | 8,859.26 MB/s (168 B) |

## Regression check: `BlastDecoder.Decompress()` vs #25

Measured with `just bench-quick --filter '*DecompressBenchmarks*'` against the `net10.0`
reference numbers in [`issue-25.md`](issue-25.md). All 16 cases match #25 within normal
short-run measurement variance, with no throughput regression.

The 8 B allocation delta (`160 B` → `168 B`) is solely the two `bool` option fields added to
`BlastDecoder` (`_allowConcatenatedStreams`, `_allowMissingEndMarker`), rounding the object
size from 32 B to 40 B on 64-bit runtimes.

| Case | Output | #25 (`net10.0`) | #26 (`net10.0` quick) | Change | Allocated |
| --- | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 685,627 B | 1,072.49 MB/s | 1,072.27 MB/s | -0.0% | 168 B |
| `lorem-large.ascii-4096` | 1,048,928 B | 343.58 MB/s | 341.70 MB/s | -0.5% | 168 B |
| `lorem-large.binary-1024` | 1,048,928 B | 281.08 MB/s | 274.19 MB/s | -2.5% | 168 B |
| `lorem-large.binary-4096` | 1,048,928 B | 348.53 MB/s | 343.48 MB/s | -1.4% | 168 B |
| `lorem-medium.ascii-1024` | 65,651 B | 287.93 MB/s | 287.50 MB/s | -0.1% | 168 B |
| `lorem-medium.ascii-2048` | 65,651 B | 330.17 MB/s | 345.89 MB/s | +4.8% | 168 B |
| `lorem-medium.ascii-4096` | 65,651 B | 348.53 MB/s | 353.75 MB/s | +1.5% | 168 B |
| `lorem-medium.binary-1024` | 65,651 B | 294.55 MB/s | 290.72 MB/s | -1.3% | 168 B |
| `lorem-medium.binary-2048` | 65,651 B | 343.52 MB/s | 333.94 MB/s | -2.8% | 168 B |
| `lorem-medium.binary-4096` | 65,651 B | 343.89 MB/s | 355.90 MB/s | +3.5% | 168 B |
| `mixed-256k.ascii-4096` | 262,144 B | 473.52 MB/s | 464.57 MB/s | -1.9% | 168 B |
| `mixed-256k.binary-4096` | 262,144 B | 748.50 MB/s | 821.62 MB/s | +9.8% | 168 B |
| `random-64k.ascii-4096` | 65,536 B | 172.62 MB/s | 171.68 MB/s | -0.5% | 168 B |
| `random-64k.binary-4096` | 65,536 B | 286.10 MB/s | 272.94 MB/s | -4.6% | 168 B |
| `real-world-test-log` | 6,932 B | 775.71 MB/s | 759.15 MB/s | -2.1% | 168 B |
| `run-100k.binary-4096` | 100,000 B | 8,963.13 MB/s | 8,971.80 MB/s | +0.1% | 168 B |
