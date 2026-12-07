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
| Primary baseline commit | `c34e3378af549c791452754a9586b0e1abd043a1` (`issue-20-no-end-marker`, end-of-input check on the refill slow path and direct binary/ASCII literal dispatch) |
| Reference `master` commit | `983d061da380c96003f2712e7ecaae8ac95947ae` (`master`, prior to #20) |

## Benchmark methodology

- **Inputs:** 16 cases selected from `BlastTest/test-data/manifest.json`, covering small (`real-world-test-log`, 6,932 B), medium (`lorem-medium.*`, 65,651 B; `random-64k.*`, 65,536 B; `run-100k.binary-4096`, 100,000 B), medium-large (`mixed-256k.*`, 262,144 B) and large (`lorem-large.*`, 1,048,928 B; `datasus-stac2401`, 685,627 B) outputs across both binary and ASCII literal modes and all three dictionary sizes (1024, 2048 and 4096 bytes).
- **In-memory setup:** Compressed payloads are read from disk once in `[GlobalSetup]` (with the DATASUS `.dbc` header and CRC stripped before measurement). Each iteration wraps the compressed array in a read-only `MemoryStream` and writes into a pre-sized writable `MemoryStream` backed by a reusable `byte[]`, so file I/O and output-stream resizing are excluded from timing and allocation measurements.
- **Metrics:** Mean elapsed time, 99.9% confidence-interval half-width (`Error`), `StdDev`, decompressed output throughput in decimal MB/s (`10^6` bytes/s, computed as `output bytes / mean seconds`), and managed allocations via `[MemoryDiagnoser]`.
- **Job configuration:** The default `Baseline` job uses `WarmupCount=3`, `MinIterationCount=8` and `MaxIterationCount=15`. On this 4-core arm64 host, a full 16-case run completes in roughly 3 minutes while keeping the 99.9% error margin below 1.4% (typically 0.2–0.8%) across all cases. `just bench-quick` uses BenchmarkDotNet's `ShortRun` job (`WarmupCount=3`, `IterationCount=3`, `LaunchCount=1`) for rapid iteration during development.

## Primary baseline results (`c34e337`, current decoder — compare later PRs against this table)

This table measures the current decoder at `c34e337` (`issue-20-no-end-marker`), which moves clean end-of-input detection onto the refill slow path and replaces the per-symbol `Func<byte>` literal delegate with a direct branch. Later PRs must compare against these numbers.

Raw BenchmarkDotNet exports are committed alongside this document:

- [`baseline-report.md`](baseline-report.md)
- [`baseline-report.csv`](baseline-report.csv)

| Case | Output | Mean | Error | StdDev | Throughput | Gen0 | Allocated |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 685,627 B | 1,986.36 us | 26.296 us | 13.753 us | 345.17 MB/s | 23.4375 | 24.3 KB |
| `lorem-large.ascii-4096` | 1,048,928 B | 12,395.59 us | 38.725 us | 17.194 us | 84.62 MB/s | 15.6250 | 24.3 KB |
| `lorem-large.binary-1024` | 1,048,928 B | 14,352.18 us | 50.240 us | 26.276 us | 73.08 MB/s | 15.6250 | 24.3 KB |
| `lorem-large.binary-4096` | 1,048,928 B | 11,683.62 us | 48.547 us | 25.391 us | 89.78 MB/s | 15.6250 | 24.3 KB |
| `lorem-medium.ascii-1024` | 65,651 B | 990.62 us | 3.137 us | 1.641 us | 66.27 MB/s | 23.4375 | 24.3 KB |
| `lorem-medium.ascii-2048` | 65,651 B | 851.77 us | 6.938 us | 3.629 us | 77.08 MB/s | 23.4375 | 24.3 KB |
| `lorem-medium.ascii-4096` | 65,651 B | 789.01 us | 1.345 us | 0.703 us | 83.21 MB/s | 23.4375 | 24.3 KB |
| `lorem-medium.binary-1024` | 65,651 B | 902.82 us | 2.308 us | 1.025 us | 72.72 MB/s | 23.4375 | 24.3 KB |
| `lorem-medium.binary-2048` | 65,651 B | 787.74 us | 4.639 us | 2.426 us | 83.34 MB/s | 23.4375 | 24.3 KB |
| `lorem-medium.binary-4096` | 65,651 B | 735.84 us | 2.990 us | 1.564 us | 89.22 MB/s | 23.4375 | 24.3 KB |
| `mixed-256k.ascii-4096` | 262,144 B | 4,755.99 us | 8.734 us | 3.878 us | 55.12 MB/s | 23.4375 | 24.3 KB |
| `mixed-256k.binary-4096` | 262,144 B | 984.50 us | 5.160 us | 2.291 us | 266.27 MB/s | 23.4375 | 24.3 KB |
| `random-64k.ascii-4096` | 65,536 B | 3,331.48 us | 5.917 us | 3.095 us | 19.67 MB/s | 23.4375 | 24.3 KB |
| `random-64k.binary-4096` | 65,536 B | 571.95 us | 1.739 us | 0.772 us | 114.58 MB/s | 23.4375 | 24.3 KB |
| `real-world-test-log` | 6,932 B | 35.94 us | 0.375 us | 0.167 us | 192.89 MB/s | 23.8037 | 24.3 KB |
| `run-100k.binary-4096` | 100,000 B | 34.19 us | 0.117 us | 0.052 us | 2,925.23 MB/s | 23.8037 | 24.3 KB |

### Observations

- **Allocations:** Every call allocates a constant `24.3 KB` (24,880 B) regardless of payload size: the `InputBuffer` 16 KB buffer, the `BlastDecoder` 8 KB sliding window (`MAX_WIN * 2`), the `BlastDecoder`, `InputBuffer` and `BitStream` objects, plus the two `MemoryStream` wrappers constructed in the benchmark method.
- **Dictionary size:** Larger dictionaries produce fewer symbols (longer matches) and correspondingly higher decompression throughput (for `lorem-medium`, binary mode rises from 72.72 MB/s at 1024 B to 89.22 MB/s at 4096 B).
- **ASCII vs binary literals:** Incompressible data in ASCII mode (`random-64k.ascii-4096`, 19.67 MB/s) is almost six times slower than binary mode (`random-64k.binary-4096`, 114.58 MB/s) because every byte passes through the bit-by-bit Huffman decoder (`TryDecodeLiteral`).

## Comparison with `master` (`983d061`, pre-#20 decoder)

This table compares the refreshed primary baseline (`c34e337`, post-#20) against the original `master` decoder (`983d061`, prior to #20), measured with the same `Baseline` job settings on the same host. Raw `master` exports are retained in [`master-reference-report.md`](master-reference-report.md) and [`master-reference-report.csv`](master-reference-report.csv).

| Case | `c34e337` Mean | `master` (`983d061`) Mean | Time delta | `c34e337` Throughput | `master` (`983d061`) Throughput |
| --- | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 1,986.36 us | 2,035.15 us | -2.40% | 345.17 MB/s | 336.89 MB/s |
| `lorem-large.ascii-4096` | 12,395.59 us | 12,341.88 us | +0.44% | 84.62 MB/s | 84.99 MB/s |
| `lorem-large.binary-1024` | 14,352.18 us | 14,639.70 us | -1.96% | 73.08 MB/s | 71.65 MB/s |
| `lorem-large.binary-4096` | 11,683.62 us | 11,621.67 us | +0.53% | 89.78 MB/s | 90.26 MB/s |
| `lorem-medium.ascii-1024` | 990.62 us | 1,009.68 us | -1.89% | 66.27 MB/s | 65.02 MB/s |
| `lorem-medium.ascii-2048` | 851.77 us | 859.67 us | -0.92% | 77.08 MB/s | 76.37 MB/s |
| `lorem-medium.ascii-4096` | 789.01 us | 781.13 us | +1.01% | 83.21 MB/s | 84.05 MB/s |
| `lorem-medium.binary-1024` | 902.82 us | 906.78 us | -0.44% | 72.72 MB/s | 72.40 MB/s |
| `lorem-medium.binary-2048` | 787.74 us | 804.68 us | -2.11% | 83.34 MB/s | 81.59 MB/s |
| `lorem-medium.binary-4096` | 735.84 us | 737.49 us | -0.22% | 89.22 MB/s | 89.02 MB/s |
| `mixed-256k.ascii-4096` | 4,755.99 us | 4,737.30 us | +0.39% | 55.12 MB/s | 55.34 MB/s |
| `mixed-256k.binary-4096` | 984.50 us | 1,222.66 us | -19.48% | 266.27 MB/s | 214.40 MB/s |
| `random-64k.ascii-4096` | 3,331.48 us | 3,328.43 us | +0.09% | 19.67 MB/s | 19.69 MB/s |
| `random-64k.binary-4096` | 571.95 us | 731.40 us | -21.80% | 114.58 MB/s | 89.60 MB/s |
| `real-world-test-log` | 35.94 us | 39.68 us | -9.43% | 192.89 MB/s | 174.72 MB/s |
| `run-100k.binary-4096` | 34.19 us | 34.42 us | -0.67% | 2,925.23 MB/s | 2,905.32 MB/s |

Allocations are `24.3 KB` on both commits (`c34e337` removes the 64-byte `Func<byte>` delegate allocation per stream, leaving the rounded `24.3 KB` total unchanged). Moving clean end-of-input detection off the per-symbol hot path and replacing the per-symbol `Func<byte>` literal delegate with a direct branch in `c34e337` eliminates the earlier #20 overhead and makes binary literal-heavy streams substantially faster than `master` (`random-64k.binary-4096` is 21.8% faster at 114.58 vs 89.60 MB/s; `mixed-256k.binary-4096` is 19.5% faster at 266.27 vs 214.40 MB/s; `real-world-test-log` is 9.4% faster at 192.89 vs 174.72 MB/s), while ASCII and copy-dominated workloads match or slightly exceed `master`. Later PRs must compare against the `c34e337` primary baseline above.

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

BenchmarkDotNet writes Markdown and CSV reports to `BenchmarkDotNet.Artifacts/results/`. Compare the `Mean`, `Throughput` and `Allocated` columns against `docs/benchmarks/baseline-report.csv` (the current `c34e337` baseline; `docs/benchmarks/master-reference-report.csv` preserves the pre-#20 `master` reference). When comparing across commits, run both on the same machine and runtime with minimal background load, as absolute timings depend on hardware.
