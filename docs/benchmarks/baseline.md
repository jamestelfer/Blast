# Decompression benchmark baseline

This document records the baseline decompression throughput and allocation measurements for `BlastDecoder.Decompress()` prior to any decoder modernisation work.

## Environment

| Property | Value |
| --- | --- |
| Hardware | Raspberry Pi 5 Model B Rev 1.0 (4-core Arm64 Cortex-A76, 8 GB RAM) |
| Operating system | Linux Debian GNU/Linux 12 (bookworm), kernel `6.6.51+rpt-rpi-2712`, `aarch64` |
| .NET SDK | 10.0.404 |
| .NET Runtime | .NET 10.0.15 (`10.0.1526.53008`), Arm64 RyuJIT `armv8.0-a`, Concurrent Workstation GC |
| BenchmarkDotNet | 0.15.8 |
| Library target | `netstandard2.0` (`Blast/Blast.csproj`) |
| Primary baseline commit | `bc1b7d69da4976d5bb16109403c77c9f41b8ee2a` (`issue-20-no-end-marker`, includes the per-symbol end-of-input check from #20) |
| Reference `master` commit | `983d061da380c96003f2712e7ecaae8ac95947ae` (`master`, before #20) |

## Benchmark methodology

- **Inputs:** 16 cases selected from `BlastTest/test-data/manifest.json`, covering small (`real-world-test-log`, 6,932 B), medium (`lorem-medium.*`, 65,651 B; `random-64k.*`, 65,536 B; `run-100k.binary-4096`, 100,000 B), medium-large (`mixed-256k.*`, 262,144 B) and large (`lorem-large.*`, 1,048,928 B; `datasus-stac2401`, 685,627 B) outputs across both binary and ASCII literal modes and all three dictionary sizes (1024, 2048 and 4096 bytes).
- **In-memory setup:** Compressed payloads are read from disk once in `[GlobalSetup]` (with the DATASUS `.dbc` header and CRC stripped before measurement). Each iteration wraps the compressed array in a read-only `MemoryStream` and writes into a pre-sized writable `MemoryStream` backed by a reusable `byte[]`, so file I/O and output-stream resizing are excluded from timing and allocation measurements.
- **Metrics:** Mean elapsed time, 99.9% confidence-interval half-width (`Error`), `StdDev`, decompressed output throughput in decimal MB/s (`10^6` bytes/s, computed as `output bytes / mean seconds`), and managed allocations via `[MemoryDiagnoser]`.
- **Job configuration:** The default `Baseline` job uses `WarmupCount=3`, `MinIterationCount=8` and `MaxIterationCount=15`. On this 4-core arm64 host, a full 16-case run completes in roughly 3 minutes 15 seconds while keeping the 99.9% error margin below 1.7% (typically 0.1–0.6%) across all cases. `just bench-quick` uses BenchmarkDotNet's `ShortRun` job (`WarmupCount=3`, `IterationCount=3`, `LaunchCount=1`) for rapid iteration during development.

## Baseline results (`bc1b7d6`, current decoder)

Raw BenchmarkDotNet exports are committed alongside this document:

- [`baseline-report.md`](baseline-report.md)
- [`baseline-report.csv`](baseline-report.csv)

| Case | Output | Mean | Error | StdDev | Throughput | Gen0 | Allocated |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 685,627 B | 2,037.97 us | 6.918 us | 3.618 us | 336.43 MB/s | 23.4375 | 24.3 KB |
| `lorem-large.ascii-4096` | 1,048,928 B | 12,447.50 us | 83.388 us | 37.025 us | 84.27 MB/s | 15.6250 | 24.3 KB |
| `lorem-large.binary-1024` | 1,048,928 B | 14,752.85 us | 49.029 us | 25.643 us | 71.10 MB/s | 15.6250 | 24.3 KB |
| `lorem-large.binary-4096` | 1,048,928 B | 11,657.78 us | 27.751 us | 14.514 us | 89.98 MB/s | 15.6250 | 24.3 KB |
| `lorem-medium.ascii-1024` | 65,651 B | 1,001.66 us | 5.315 us | 2.780 us | 65.54 MB/s | 23.4375 | 24.3 KB |
| `lorem-medium.ascii-2048` | 65,651 B | 859.92 us | 4.347 us | 2.274 us | 76.35 MB/s | 23.4375 | 24.3 KB |
| `lorem-medium.ascii-4096` | 65,651 B | 788.02 us | 4.523 us | 2.366 us | 83.31 MB/s | 23.4375 | 24.3 KB |
| `lorem-medium.binary-1024` | 65,651 B | 922.29 us | 2.375 us | 1.055 us | 71.18 MB/s | 23.4375 | 24.3 KB |
| `lorem-medium.binary-2048` | 65,651 B | 808.17 us | 2.690 us | 1.407 us | 81.23 MB/s | 23.4375 | 24.3 KB |
| `lorem-medium.binary-4096` | 65,651 B | 737.78 us | 1.484 us | 0.776 us | 88.98 MB/s | 23.4375 | 24.3 KB |
| `mixed-256k.ascii-4096` | 262,144 B | 4,995.30 us | 12.171 us | 5.404 us | 52.48 MB/s | 23.4375 | 24.3 KB |
| `mixed-256k.binary-4096` | 262,144 B | 1,384.26 us | 11.326 us | 5.924 us | 189.37 MB/s | 23.4375 | 24.3 KB |
| `random-64k.ascii-4096` | 65,536 B | 3,496.89 us | 2.800 us | 1.243 us | 18.74 MB/s | 23.4375 | 24.3 KB |
| `random-64k.binary-4096` | 65,536 B | 857.02 us | 3.421 us | 1.789 us | 76.47 MB/s | 23.4375 | 24.3 KB |
| `real-world-test-log` | 6,932 B | 40.46 us | 0.376 us | 0.197 us | 171.33 MB/s | 23.8037 | 24.3 KB |
| `run-100k.binary-4096` | 100,000 B | 34.47 us | 0.583 us | 0.386 us | 2,901.26 MB/s | 23.8037 | 24.3 KB |

### Observations

- **Allocations:** Every call allocates a constant `24.3 KB` (24,880 B) regardless of payload size: the `InputBuffer` 16 KB buffer, the `BlastDecoder` 8 KB sliding window (`MAX_WIN * 2`), the `BlastDecoder`, `InputBuffer`, `BitStream` and `Func<byte>` delegate objects, plus the two `MemoryStream` wrappers constructed in the benchmark method.
- **Dictionary size:** Larger dictionaries produce fewer symbols (longer matches) and correspondingly higher decompression throughput (for `lorem-medium`, binary mode rises from 71.18 MB/s at 1024 B to 88.98 MB/s at 4096 B).
- **ASCII vs binary literals:** Incompressible data in ASCII mode (`random-64k.ascii-4096`, 18.74 MB/s) is over four times slower than binary mode (`random-64k.binary-4096`, 76.47 MB/s) because every byte passes through the bit-by-bit Huffman decoder (`Decode`).

## Comparison with `master` (`983d061`, prior to #20)

Issue #20 added a per-symbol clean end-of-input check (`_bitStream.IsAtCleanEndOfInput()`) to `BlastDecoder.DecompressStream()` so streams without an end-of-stream marker are accepted. The same benchmark suite was run against `master` (`983d061`) in an isolated temporary directory to quantify the cost of that check. Raw exports are recorded in [`master-reference-report.md`](master-reference-report.md) and [`master-reference-report.csv`](master-reference-report.csv).

| Case | `bc1b7d6` Mean | `master` Mean | Time delta | `bc1b7d6` Throughput | `master` Throughput |
| --- | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 2,037.97 us | 2,035.15 us | +0.14% | 336.43 MB/s | 336.89 MB/s |
| `lorem-large.ascii-4096` | 12,447.50 us | 12,341.88 us | +0.86% | 84.27 MB/s | 84.99 MB/s |
| `lorem-large.binary-1024` | 14,752.85 us | 14,639.70 us | +0.77% | 71.10 MB/s | 71.65 MB/s |
| `lorem-large.binary-4096` | 11,657.78 us | 11,621.67 us | +0.31% | 89.98 MB/s | 90.26 MB/s |
| `lorem-medium.ascii-1024` | 1,001.66 us | 1,009.68 us | -0.79% | 65.54 MB/s | 65.02 MB/s |
| `lorem-medium.ascii-2048` | 859.92 us | 859.67 us | +0.03% | 76.35 MB/s | 76.37 MB/s |
| `lorem-medium.ascii-4096` | 788.02 us | 781.13 us | +0.88% | 83.31 MB/s | 84.05 MB/s |
| `lorem-medium.binary-1024` | 922.29 us | 906.78 us | +1.71% | 71.18 MB/s | 72.40 MB/s |
| `lorem-medium.binary-2048` | 808.17 us | 804.68 us | +0.43% | 81.23 MB/s | 81.59 MB/s |
| `lorem-medium.binary-4096` | 737.78 us | 737.49 us | +0.04% | 88.98 MB/s | 89.02 MB/s |
| `mixed-256k.ascii-4096` | 4,995.30 us | 4,737.30 us | +5.45% | 52.48 MB/s | 55.34 MB/s |
| `mixed-256k.binary-4096` | 1,384.26 us | 1,222.66 us | +13.22% | 189.37 MB/s | 214.40 MB/s |
| `random-64k.ascii-4096` | 3,496.89 us | 3,328.43 us | +5.06% | 18.74 MB/s | 19.69 MB/s |
| `random-64k.binary-4096` | 857.02 us | 731.40 us | +17.18% | 76.47 MB/s | 89.60 MB/s |
| `real-world-test-log` | 40.46 us | 39.68 us | +1.97% | 171.33 MB/s | 174.72 MB/s |
| `run-100k.binary-4096` | 34.47 us | 34.42 us | +0.15% | 2,901.26 MB/s | 2,905.32 MB/s |

Allocations are identical (`24.3 KB`) on both commits. On copy-dominated and text workloads (`datasus-stac2401`, `lorem-*`, `run-100k`), the difference is within ~0–1.7%. On literal-heavy streams (`random-64k.binary-4096` at +17.2%, `mixed-256k.binary-4096` at +13.2%, and their ASCII counterparts at +5.1% to +5.5%), the per-symbol `IsAtCleanEndOfInput()` check adds noticeable overhead because each literal is an independent loop iteration and random bytes frequently leave `_bitBuffer == 0`, triggering the `_inputBuffer.IsInputRemaining()` call. Future decoder optimisation work must surpass both baselines.

## Rerunning and comparing

Run the full benchmark suite from the repository root:

```bash
just bench
```

Run a fast comparison using BenchmarkDotNet's `ShortRun` job:

```bash
just bench-quick
```

Pass BenchmarkDotNet arguments directly through either recipe, for example to filter to specific cases or export to a custom directory:

```bash
just bench --filter '*datasus*'
just bench-quick --filter '*lorem-medium*'
just bench --artifacts ./my-results
```

BenchmarkDotNet writes Markdown and CSV reports to `BenchmarkDotNet.Artifacts/results/`. Compare the `Mean`, `Throughput` and `Allocated` columns against `docs/benchmarks/baseline-report.csv` (and `docs/benchmarks/master-reference-report.csv` for pre-#20 reference numbers). When comparing across commits, run both on the same machine and runtime with minimal background load, as absolute timings depend on hardware.
