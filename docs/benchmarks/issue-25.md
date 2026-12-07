# Resumable decoder core benchmarks (#25)

This document compares decompression throughput and heap allocations for the resumable,
table-driven `BlastDecoderCore` (`BlastDecoder.Decompress()`) against the primary baseline
in [`baseline.md`](baseline.md) (`c34e337`) on both `net10.0` and `netstandard2.0` builds.

## Environment

| Property | Value |
| --- | --- |
| Hardware | Raspberry Pi 5 Model B Rev 1.0 (4-core Arm64 Cortex-A76, 8 GB RAM) |
| Operating system | Linux Debian GNU/Linux 12 (bookworm), `aarch64` |
| .NET SDK | 10.0.404 |
| .NET Runtime | .NET 10.0.15 (`10.0.1526.53008`), Arm64 RyuJIT `armv8.0-a`, Concurrent Workstation GC |
| BenchmarkDotNet | 0.15.8 (full `Baseline` job: `WarmupCount=3`, `MinIterationCount=8`, `MaxIterationCount=15`) |
| Baseline commit | `c34e3378af549c791452754a9586b0e1abd043a1` |

## Comparison against baseline (`c34e337`)

All 16 benchmark cases improve substantially on both targets (2.50×–8.78× faster on
`net10.0` and 2.32×–8.80× faster on `netstandard2.0`), with zero regressions.
Per-call managed allocations drop from `24.3 KB` (24,880 B) to `160 B` (99.4% reduction;
consisting solely of the `BlastDecoder` instance and the benchmark harness's two
`MemoryStream` wrappers, with all decoder buffers pooled via `ArrayPool<byte>.Shared`).

| Case | Output | Baseline (`c34e337`) | `net10.0` (vs baseline) | `netstandard2.0` (vs baseline) | Allocated |
| --- | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 685,627 B | 345.17 MB/s | 1,072.49 MB/s (3.11×) | 1,079.05 MB/s (3.13×) | 160 B |
| `lorem-large.ascii-4096` | 1,048,928 B | 84.62 MB/s | 343.58 MB/s (4.06×) | 355.90 MB/s (4.21×) | 160 B |
| `lorem-large.binary-1024` | 1,048,928 B | 73.08 MB/s | 281.08 MB/s (3.85×) | 272.95 MB/s (3.73×) | 160 B |
| `lorem-large.binary-4096` | 1,048,928 B | 89.78 MB/s | 348.53 MB/s (3.88×) | 337.34 MB/s (3.76×) | 160 B |
| `lorem-medium.ascii-1024` | 65,651 B | 66.27 MB/s | 287.93 MB/s (4.34×) | 268.72 MB/s (4.05×) | 160 B |
| `lorem-medium.ascii-2048` | 65,651 B | 77.08 MB/s | 330.17 MB/s (4.28×) | 343.78 MB/s (4.46×) | 160 B |
| `lorem-medium.ascii-4096` | 65,651 B | 83.21 MB/s | 348.53 MB/s (4.19×) | 350.91 MB/s (4.22×) | 160 B |
| `lorem-medium.binary-1024` | 65,651 B | 72.72 MB/s | 294.55 MB/s (4.05×) | 293.05 MB/s (4.03×) | 160 B |
| `lorem-medium.binary-2048` | 65,651 B | 83.34 MB/s | 343.52 MB/s (4.12×) | 332.61 MB/s (3.99×) | 160 B |
| `lorem-medium.binary-4096` | 65,651 B | 89.22 MB/s | 343.89 MB/s (3.85×) | 359.63 MB/s (4.03×) | 160 B |
| `mixed-256k.ascii-4096` | 262,144 B | 55.12 MB/s | 473.52 MB/s (8.59×) | 469.30 MB/s (8.51×) | 160 B |
| `mixed-256k.binary-4096` | 262,144 B | 266.27 MB/s | 748.50 MB/s (2.81×) | 767.26 MB/s (2.88×) | 160 B |
| `random-64k.ascii-4096` | 65,536 B | 19.67 MB/s | 172.62 MB/s (8.78×) | 173.01 MB/s (8.80×) | 160 B |
| `random-64k.binary-4096` | 65,536 B | 114.58 MB/s | 286.10 MB/s (2.50×) | 265.65 MB/s (2.32×) | 160 B |
| `real-world-test-log` | 6,932 B | 192.89 MB/s | 775.71 MB/s (4.02×) | 775.00 MB/s (4.02×) | 160 B |
| `run-100k.binary-4096` | 100,000 B | 2,925.23 MB/s | 8,963.13 MB/s (3.06×) | 8,915.65 MB/s (3.05×) | 160 B |

## Detailed measurements

### `net10.0` (`just bench`)

| Case | Output | Mean | Error | StdDev | Throughput | Gen0 | Allocated |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 685,627 B | 639.285 us | 6.5416 us | 2.9045 us | 1,072.49 MB/s | - | 160 B |
| `lorem-large.ascii-4096` | 1,048,928 B | 3,052.925 us | 40.8481 us | 21.3644 us | 343.58 MB/s | - | 160 B |
| `lorem-large.binary-1024` | 1,048,928 B | 3,731.840 us | 23.6370 us | 12.3626 us | 281.08 MB/s | - | 160 B |
| `lorem-large.binary-4096` | 1,048,928 B | 3,009.580 us | 29.0755 us | 15.2070 us | 348.53 MB/s | - | 160 B |
| `lorem-medium.ascii-1024` | 65,651 B | 228.008 us | 1.5251 us | 0.7976 us | 287.93 MB/s | - | 160 B |
| `lorem-medium.ascii-2048` | 65,651 B | 198.842 us | 1.3004 us | 0.6801 us | 330.17 MB/s | - | 160 B |
| `lorem-medium.ascii-4096` | 65,651 B | 188.364 us | 1.4131 us | 0.7391 us | 348.53 MB/s | - | 160 B |
| `lorem-medium.binary-1024` | 65,651 B | 222.884 us | 1.1368 us | 0.5946 us | 294.55 MB/s | - | 160 B |
| `lorem-medium.binary-2048` | 65,651 B | 191.111 us | 1.2652 us | 0.6617 us | 343.52 MB/s | - | 160 B |
| `lorem-medium.binary-4096` | 65,651 B | 190.905 us | 1.5439 us | 0.8075 us | 343.89 MB/s | - | 160 B |
| `mixed-256k.ascii-4096` | 262,144 B | 553.604 us | 1.0039 us | 0.4457 us | 473.52 MB/s | - | 160 B |
| `mixed-256k.binary-4096` | 262,144 B | 350.225 us | 13.1376 us | 12.2889 us | 748.50 MB/s | - | 160 B |
| `random-64k.ascii-4096` | 65,536 B | 379.661 us | 0.9416 us | 0.4925 us | 172.62 MB/s | - | 160 B |
| `random-64k.binary-4096` | 65,536 B | 229.070 us | 21.4022 us | 20.0196 us | 286.10 MB/s | - | 160 B |
| `real-world-test-log` | 6,932 B | 8.936 us | 0.0413 us | 0.0183 us | 775.71 MB/s | 0.1526 | 160 B |
| `run-100k.binary-4096` | 100,000 B | 11.157 us | 0.0098 us | 0.0035 us | 8,963.13 MB/s | 0.1526 | 160 B |

### `netstandard2.0` (`just bench-netstandard`)

| Case | Output | Mean | Error | StdDev | Throughput | Gen0 | Allocated |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 685,627 B | 635.402 us | 1.3082 us | 0.5808 us | 1,079.05 MB/s | - | 160 B |
| `lorem-large.ascii-4096` | 1,048,928 B | 2,947.279 us | 14.5521 us | 7.6110 us | 355.90 MB/s | - | 160 B |
| `lorem-large.binary-1024` | 1,048,928 B | 3,842.933 us | 24.8475 us | 12.9957 us | 272.95 MB/s | - | 160 B |
| `lorem-large.binary-4096` | 1,048,928 B | 3,109.399 us | 18.6781 us | 9.7690 us | 337.34 MB/s | - | 160 B |
| `lorem-medium.ascii-1024` | 65,651 B | 244.306 us | 40.4230 us | 33.7550 us | 268.72 MB/s | - | 160 B |
| `lorem-medium.ascii-2048` | 65,651 B | 190.966 us | 1.6199 us | 0.7192 us | 343.78 MB/s | - | 160 B |
| `lorem-medium.ascii-4096` | 65,651 B | 187.090 us | 0.9969 us | 0.5214 us | 350.91 MB/s | - | 160 B |
| `lorem-medium.binary-1024` | 65,651 B | 224.029 us | 0.7105 us | 0.3155 us | 293.05 MB/s | - | 160 B |
| `lorem-medium.binary-2048` | 65,651 B | 197.381 us | 0.6303 us | 0.3297 us | 332.61 MB/s | - | 160 B |
| `lorem-medium.binary-4096` | 65,651 B | 182.553 us | 1.2554 us | 0.6566 us | 359.63 MB/s | - | 160 B |
| `mixed-256k.ascii-4096` | 262,144 B | 558.581 us | 2.4037 us | 1.0673 us | 469.30 MB/s | - | 160 B |
| `mixed-256k.binary-4096` | 262,144 B | 341.664 us | 25.7630 us | 24.0987 us | 767.26 MB/s | - | 160 B |
| `random-64k.ascii-4096` | 65,536 B | 378.791 us | 1.6280 us | 0.8515 us | 173.01 MB/s | - | 160 B |
| `random-64k.binary-4096` | 65,536 B | 246.698 us | 4.5912 us | 3.0368 us | 265.65 MB/s | - | 160 B |
| `real-world-test-log` | 6,932 B | 8.944 us | 0.0533 us | 0.0237 us | 775.00 MB/s | 0.1526 | 160 B |
| `run-100k.binary-4096` | 100,000 B | 11.216 us | 0.0448 us | 0.0199 us | 8,915.65 MB/s | 0.1526 | 160 B |

## ASCII literal table layout decision

`docs/design.md` left the choice between a two-level (8 + 5 bit, ~2.5 KB) and a direct
13-bit (8,192-entry, 16 KB) ASCII literal lookup table to benchmark measurements on the
arm64 host. `ShortRun` measurements comparing both layouts on the same core:

| Case | Two-level (8 + 5 bit) | Direct 13-bit (16 KB) | Change |
| --- | ---: | ---: | ---: |
| `lorem-large.ascii-4096` | 346.39 MB/s | 341.57 MB/s | -1.4% (within noise; full run: 350.47 MB/s) |
| `lorem-medium.ascii-4096` | 353.32 MB/s | 349.32 MB/s | -1.1% (within noise; full run: 365.43 MB/s) |
| `mixed-256k.ascii-4096` | 283.44 MB/s | 484.94 MB/s | +71.1% |
| `random-64k.ascii-4096` | 106.30 MB/s | 173.35 MB/s | +63.1% |

The direct 13-bit table fits comfortably in the 64 KB per-core L1 data cache on Cortex-A76,
eliminates the secondary-table branch on 9–13 bit codes, matches prose workloads, and
delivers 63–71% higher throughput on mixed and incompressible ASCII payloads. The direct
13-bit table was therefore selected.
