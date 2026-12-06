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

All 16 benchmark cases improve substantially on both targets (2.40×–8.72× faster on
`net10.0` and 2.67×–8.81× faster on `netstandard2.0`), with zero regressions.
Per-call managed allocations drop from `24.3 KB` (24,880 B) to `160 B` (99.4% reduction;
consisting solely of the `BlastDecoder` instance and the benchmark harness's two
`MemoryStream` wrappers, with all decoder buffers pooled via `ArrayPool<byte>.Shared`).

| Case | Output | Baseline (`c34e337`) | `net10.0` (vs baseline) | `netstandard2.0` (vs baseline) | Allocated |
| --- | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 685,627 B | 345.17 MB/s | 1,139.73 MB/s (3.30×) | 1,133.61 MB/s (3.28×) | 160 B |
| `lorem-large.ascii-4096` | 1,048,928 B | 84.62 MB/s | 350.47 MB/s (4.14×) | 354.79 MB/s (4.19×) | 160 B |
| `lorem-large.binary-1024` | 1,048,928 B | 73.08 MB/s | 280.12 MB/s (3.83×) | 276.14 MB/s (3.78×) | 160 B |
| `lorem-large.binary-4096` | 1,048,928 B | 89.78 MB/s | 342.56 MB/s (3.82×) | 345.71 MB/s (3.85×) | 160 B |
| `lorem-medium.ascii-1024` | 65,651 B | 66.27 MB/s | 283.21 MB/s (4.27×) | 275.51 MB/s (4.16×) | 160 B |
| `lorem-medium.ascii-2048` | 65,651 B | 77.08 MB/s | 344.67 MB/s (4.47×) | 343.52 MB/s (4.46×) | 160 B |
| `lorem-medium.ascii-4096` | 65,651 B | 83.21 MB/s | 365.43 MB/s (4.39×) | 359.48 MB/s (4.32×) | 160 B |
| `lorem-medium.binary-1024` | 65,651 B | 72.72 MB/s | 289.83 MB/s (3.99×) | 291.95 MB/s (4.01×) | 160 B |
| `lorem-medium.binary-2048` | 65,651 B | 83.34 MB/s | 341.55 MB/s (4.10×) | 340.70 MB/s (4.09×) | 160 B |
| `lorem-medium.binary-4096` | 65,651 B | 89.22 MB/s | 362.33 MB/s (4.06×) | 357.65 MB/s (4.01×) | 160 B |
| `mixed-256k.ascii-4096` | 262,144 B | 55.12 MB/s | 475.91 MB/s (8.63×) | 471.05 MB/s (8.55×) | 160 B |
| `mixed-256k.binary-4096` | 262,144 B | 266.27 MB/s | 750.78 MB/s (2.82×) | 734.83 MB/s (2.76×) | 160 B |
| `random-64k.ascii-4096` | 65,536 B | 19.67 MB/s | 171.58 MB/s (8.72×) | 173.22 MB/s (8.81×) | 160 B |
| `random-64k.binary-4096` | 65,536 B | 114.58 MB/s | 274.56 MB/s (2.40×) | 306.04 MB/s (2.67×) | 160 B |
| `real-world-test-log` | 6,932 B | 192.89 MB/s | 778.28 MB/s (4.03×) | 773.39 MB/s (4.01×) | 160 B |
| `run-100k.binary-4096` | 100,000 B | 2,925.23 MB/s | 8,948.89 MB/s (3.06×) | 8,938.06 MB/s (3.06×) | 160 B |

## Detailed measurements

### `net10.0` (`just bench`)

| Case | Output | Mean | Error | StdDev | Throughput | Gen0 | Allocated |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 685,627 B | 601.570 us | 8.2699 us | 3.6719 us | 1,139.73 MB/s | - | 160 B |
| `lorem-large.ascii-4096` | 1,048,928 B | 2,992.918 us | 28.3094 us | 14.8064 us | 350.47 MB/s | - | 160 B |
| `lorem-large.binary-1024` | 1,048,928 B | 3,744.619 us | 9.7995 us | 4.3510 us | 280.12 MB/s | - | 160 B |
| `lorem-large.binary-4096` | 1,048,928 B | 3,061.993 us | 19.7245 us | 10.3163 us | 342.56 MB/s | - | 160 B |
| `lorem-medium.ascii-1024` | 65,651 B | 231.811 us | 1.3651 us | 0.7140 us | 283.21 MB/s | - | 160 B |
| `lorem-medium.ascii-2048` | 65,651 B | 190.477 us | 1.7955 us | 0.9391 us | 344.67 MB/s | - | 160 B |
| `lorem-medium.ascii-4096` | 65,651 B | 179.652 us | 1.9170 us | 1.0026 us | 365.43 MB/s | - | 160 B |
| `lorem-medium.binary-1024` | 65,651 B | 226.517 us | 0.2994 us | 0.1330 us | 289.83 MB/s | - | 160 B |
| `lorem-medium.binary-2048` | 65,651 B | 192.216 us | 1.2294 us | 0.5459 us | 341.55 MB/s | - | 160 B |
| `lorem-medium.binary-4096` | 65,651 B | 181.190 us | 0.5577 us | 0.2476 us | 362.33 MB/s | - | 160 B |
| `mixed-256k.ascii-4096` | 262,144 B | 550.831 us | 0.8979 us | 0.3987 us | 475.91 MB/s | - | 160 B |
| `mixed-256k.binary-4096` | 262,144 B | 349.161 us | 19.5399 us | 18.2776 us | 750.78 MB/s | - | 160 B |
| `random-64k.ascii-4096` | 65,536 B | 381.952 us | 0.8518 us | 0.3782 us | 171.58 MB/s | - | 160 B |
| `random-64k.binary-4096` | 65,536 B | 238.697 us | 12.0676 us | 11.2880 us | 274.56 MB/s | - | 160 B |
| `real-world-test-log` | 6,932 B | 8.907 us | 0.0663 us | 0.0347 us | 778.28 MB/s | 0.1526 | 160 B |
| `run-100k.binary-4096` | 100,000 B | 11.175 us | 0.0354 us | 0.0185 us | 8,948.89 MB/s | 0.1526 | 160 B |

### `netstandard2.0` (`just bench-netstandard`)

| Case | Output | Mean | Error | StdDev | Throughput | Gen0 | Allocated |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 685,627 B | 604.818 us | 3.3478 us | 1.4864 us | 1,133.61 MB/s | - | 160 B |
| `lorem-large.ascii-4096` | 1,048,928 B | 2,956.481 us | 12.3695 us | 4.4111 us | 354.79 MB/s | - | 160 B |
| `lorem-large.binary-1024` | 1,048,928 B | 3,798.496 us | 25.8137 us | 11.4614 us | 276.14 MB/s | - | 160 B |
| `lorem-large.binary-4096` | 1,048,928 B | 3,034.102 us | 38.0554 us | 16.8968 us | 345.71 MB/s | - | 160 B |
| `lorem-medium.ascii-1024` | 65,651 B | 238.286 us | 1.9842 us | 1.0377 us | 275.51 MB/s | - | 160 B |
| `lorem-medium.ascii-2048` | 65,651 B | 191.113 us | 1.5592 us | 0.6923 us | 343.52 MB/s | - | 160 B |
| `lorem-medium.ascii-4096` | 65,651 B | 182.627 us | 1.0570 us | 0.5528 us | 359.48 MB/s | - | 160 B |
| `lorem-medium.binary-1024` | 65,651 B | 224.873 us | 0.7717 us | 0.4036 us | 291.95 MB/s | - | 160 B |
| `lorem-medium.binary-2048` | 65,651 B | 192.693 us | 0.5172 us | 0.2297 us | 340.70 MB/s | - | 160 B |
| `lorem-medium.binary-4096` | 65,651 B | 183.564 us | 0.9993 us | 0.5227 us | 357.65 MB/s | - | 160 B |
| `mixed-256k.ascii-4096` | 262,144 B | 556.512 us | 4.9482 us | 2.5880 us | 471.05 MB/s | - | 160 B |
| `mixed-256k.binary-4096` | 262,144 B | 356.740 us | 15.4477 us | 14.4497 us | 734.83 MB/s | - | 160 B |
| `random-64k.ascii-4096` | 65,536 B | 378.346 us | 0.7877 us | 0.3497 us | 173.22 MB/s | - | 160 B |
| `random-64k.binary-4096` | 65,536 B | 214.144 us | 22.4267 us | 20.9779 us | 306.04 MB/s | - | 160 B |
| `real-world-test-log` | 6,932 B | 8.963 us | 0.1123 us | 0.0587 us | 773.39 MB/s | 0.1526 | 160 B |
| `run-100k.binary-4096` | 100,000 B | 11.188 us | 0.0715 us | 0.0374 us | 8,938.06 MB/s | 0.1526 | 160 B |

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
