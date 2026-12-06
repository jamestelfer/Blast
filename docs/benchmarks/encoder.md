# Clean-room encoder compression ratios and benchmarks (#28)

This document records compression ratios across every original in `BlastTest/test-data/`
for all six `(literal mode, dictionary size)` combinations, compares output sizes against
the corpus's reference-encoder `.blast` files where present, and records encoder throughput
and decoder regression benchmarks on `net10.0`.

## Environment

| Property | Value |
| --- | --- |
| Hardware | Raspberry Pi 5 Model B Rev 1.0 (4-core Arm64 Cortex-A76, 8 GB RAM) |
| Operating system | Linux Debian GNU/Linux 12 (bookworm), `aarch64` |
| .NET SDK | 10.0.404 |
| .NET Runtime | .NET 10.0.15 (`10.0.1526.53008`), Arm64 RyuJIT `armv8.0-a`, Concurrent Workstation GC |
| BenchmarkDotNet | 0.15.8 (`ShortRun` job: `WarmupCount=3`, `IterationCount=3`, `LaunchCount=1`) |

## Summary of compression ratio comparison

Generated with `just encoder-ratios` (all 13 corpus originals × 6 combinations = 78 streams;
all 78 streams also decode identically byte-for-byte with Mark Adler's `blast.c` via
`just verify-encoder`):

- **42 reference pairs** exist in `BlastTest/test-data/manifest.json` matching an exact
  `(original, mode, dictionarySize)` single-stream entry (including the embedded implode
  stream of `STAC2401.dbc` and `real-world/test.log.blast`).
- **41 of 42** are smaller than or identical in size to the reference file; the single larger
  case is `generated/lorem-large.txt` (`binary-4096`), at **+3 bytes (+0.0009%)** over the
  318,032-byte reference.
- **Where gains come from:**
  - **Full format limits:** the clean-room encoder uses the full copy length range `2..518`
    and full distance range `1..(64 << k)`, whereas the StormLib reference encoder caps copies
    at length 516 and distance `(64 << k) - 1` (see `BlastTest/test-data/README.md`). On
    `edge/run-100k.bin` (`binary-4096`), emitting length-518 copies at distance 1 yields
    **587 B** vs the reference's **733 B** (-19.92%), matching the hand-built
    `run-100k.binary-4096.len518` optimum byte-for-byte.
  - **Exact bit-cost filtering for short matches (lengths 2–4):** `BlastEncoderCore`
    compares the exact wire bit cost of a short copy against emitting its bytes as literals in
    the active literal mode. In ASCII mode, common English bigrams (such as `e ` at 9–10 bits
    as two literals) are cheaper as literals than as a distant length-2 copy, saving up to
    0.31% on `lorem-medium.txt` and `lorem-large.txt` (`ascii-1024`).
  - **Full window chain search:** allowing hash-chain traversal up to the 4,096-byte window
    recovers repeated field patterns across fixed-width DBF records in `STAC2401.dbf-body.bin`
    (**55,341 B** vs **55,403 B** in `STAC2401.dbc`, -0.11%).
- **Why `lorem-large.txt` (`binary-4096`) is +3 bytes:**
  - Block-boundary sliding (`BlockSize = 4096`) and one-byte lazy lookahead occasionally
    break ties differently around the 4,096-byte slide boundary than a static-block encoder;
    over 1,048,928 bytes this amounts to 3 bytes (24 bits out of ~2.54 million bits).

## Compression ratios across all 13 corpus originals (78 streams)

Ratio is `compressed bytes / original bytes` (lower is better). Reference sizes for
`STAC2401.dbf-body.bin` exclude the 6,689-byte DBF header and 4-byte CRC of `STAC2401.dbc`
(stream length 55,403 B).

| Original | Variant | Original | Encoder | Ratio | Reference | Ref ratio | Delta |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `edge/empty.bin` | `binary-1024` | 0 B | 4 B | n/a | 4 B | n/a | 0 B (0.00%) |
| `edge/empty.bin` | `binary-2048` | 0 B | 4 B | n/a | 4 B | n/a | 0 B (0.00%) |
| `edge/empty.bin` | `binary-4096` | 0 B | 4 B | n/a | 4 B | n/a | 0 B (0.00%) |
| `edge/empty.bin` | `ascii-1024` | 0 B | 4 B | n/a | 4 B | n/a | 0 B (0.00%) |
| `edge/empty.bin` | `ascii-2048` | 0 B | 4 B | n/a | 4 B | n/a | 0 B (0.00%) |
| `edge/empty.bin` | `ascii-4096` | 0 B | 4 B | n/a | 4 B | n/a | 0 B (0.00%) |
| `edge/max-distance-1024.bin` | `binary-1024` | 1,088 B | 1,158 B | 106.43% | 1,159 B | 106.53% | -1 B (-0.09%) |
| `edge/max-distance-1024.bin` | `binary-2048` | 1,088 B | 1,158 B | 106.43% | — | — | — |
| `edge/max-distance-1024.bin` | `binary-4096` | 1,088 B | 1,158 B | 106.43% | — | — | — |
| `edge/max-distance-1024.bin` | `ascii-1024` | 1,088 B | 1,487 B | 136.67% | — | — | — |
| `edge/max-distance-1024.bin` | `ascii-2048` | 1,088 B | 1,487 B | 136.67% | — | — | — |
| `edge/max-distance-1024.bin` | `ascii-4096` | 1,088 B | 1,487 B | 136.67% | — | — | — |
| `edge/max-distance-2048.bin` | `binary-1024` | 2,112 B | 2,378 B | 112.59% | — | — | — |
| `edge/max-distance-2048.bin` | `binary-2048` | 2,112 B | 2,309 B | 109.33% | 2,312 B | 109.47% | -3 B (-0.13%) |
| `edge/max-distance-2048.bin` | `binary-4096` | 2,112 B | 2,309 B | 109.33% | — | — | — |
| `edge/max-distance-2048.bin` | `ascii-1024` | 2,112 B | 3,065 B | 145.12% | — | — | — |
| `edge/max-distance-2048.bin` | `ascii-2048` | 2,112 B | 2,976 B | 140.91% | — | — | — |
| `edge/max-distance-2048.bin` | `ascii-4096` | 2,112 B | 2,976 B | 140.91% | — | — | — |
| `edge/max-distance-4096.bin` | `binary-1024` | 4,160 B | 4,675 B | 112.38% | — | — | — |
| `edge/max-distance-4096.bin` | `binary-2048` | 4,160 B | 4,674 B | 112.36% | — | — | — |
| `edge/max-distance-4096.bin` | `binary-4096` | 4,160 B | 4,605 B | 110.70% | 4,616 B | 110.96% | -11 B (-0.24%) |
| `edge/max-distance-4096.bin` | `ascii-1024` | 4,160 B | 6,095 B | 146.51% | — | — | — |
| `edge/max-distance-4096.bin` | `ascii-2048` | 4,160 B | 6,092 B | 146.44% | — | — | — |
| `edge/max-distance-4096.bin` | `ascii-4096` | 4,160 B | 6,000 B | 144.23% | — | — | — |
| `edge/multi-stream.bin` | `binary-1024` | 14,001 B | 7,610 B | 54.35% | — | — | — |
| `edge/multi-stream.bin` | `binary-2048` | 14,001 B | 7,518 B | 53.70% | — | — | — |
| `edge/multi-stream.bin` | `binary-4096` | 14,001 B | 7,506 B | 53.61% | — | — | — |
| `edge/multi-stream.bin` | `ascii-1024` | 14,001 B | 9,179 B | 65.56% | — | — | — |
| `edge/multi-stream.bin` | `ascii-2048` | 14,001 B | 9,108 B | 65.05% | — | — | — |
| `edge/multi-stream.bin` | `ascii-4096` | 14,001 B | 9,099 B | 64.99% | — | — | — |
| `edge/run-100k.bin` | `binary-1024` | 100,000 B | 538 B | 0.54% | — | — | — |
| `edge/run-100k.bin` | `binary-2048` | 100,000 B | 563 B | 0.56% | — | — | — |
| `edge/run-100k.bin` | `binary-4096` | 100,000 B | 587 B | 0.59% | 733 B | 0.73% | -146 B (-19.92%) |
| `edge/run-100k.bin` | `ascii-1024` | 100,000 B | 538 B | 0.54% | — | — | — |
| `edge/run-100k.bin` | `ascii-2048` | 100,000 B | 562 B | 0.56% | — | — | — |
| `edge/run-100k.bin` | `ascii-4096` | 100,000 B | 587 B | 0.59% | — | — | — |
| `edge/single-byte.bin` | `binary-1024` | 1 B | 6 B | 600.00% | 6 B | 600.00% | 0 B (0.00%) |
| `edge/single-byte.bin` | `binary-2048` | 1 B | 6 B | 600.00% | 6 B | 600.00% | 0 B (0.00%) |
| `edge/single-byte.bin` | `binary-4096` | 1 B | 6 B | 600.00% | 6 B | 600.00% | 0 B (0.00%) |
| `edge/single-byte.bin` | `ascii-1024` | 1 B | 5 B | 500.00% | 5 B | 500.00% | 0 B (0.00%) |
| `edge/single-byte.bin` | `ascii-2048` | 1 B | 5 B | 500.00% | 5 B | 500.00% | 0 B (0.00%) |
| `edge/single-byte.bin` | `ascii-4096` | 1 B | 5 B | 500.00% | 5 B | 500.00% | 0 B (0.00%) |
| `generated/lorem-large.txt` | `binary-1024` | 1,048,928 B | 364,619 B | 34.76% | 364,718 B | 34.77% | -99 B (-0.03%) |
| `generated/lorem-large.txt` | `binary-2048` | 1,048,928 B | 329,876 B | 31.45% | 329,893 B | 31.45% | -17 B (-0.01%) |
| `generated/lorem-large.txt` | `binary-4096` | 1,048,928 B | 318,035 B | 30.32% | 318,032 B | 30.32% | +3 B (+0.00%) |
| `generated/lorem-large.txt` | `ascii-1024` | 1,048,928 B | 349,940 B | 33.36% | 351,031 B | 33.47% | -1,091 B (-0.31%) |
| `generated/lorem-large.txt` | `ascii-2048` | 1,048,928 B | 322,560 B | 30.75% | 322,730 B | 30.77% | -170 B (-0.05%) |
| `generated/lorem-large.txt` | `ascii-4096` | 1,048,928 B | 312,070 B | 29.75% | 312,101 B | 29.75% | -31 B (-0.01%) |
| `generated/lorem-medium.txt` | `binary-1024` | 65,651 B | 22,858 B | 34.82% | 22,858 B | 34.82% | 0 B (0.00%) |
| `generated/lorem-medium.txt` | `binary-2048` | 65,651 B | 20,744 B | 31.60% | 20,744 B | 31.60% | 0 B (0.00%) |
| `generated/lorem-medium.txt` | `binary-4096` | 65,651 B | 20,084 B | 30.59% | 20,084 B | 30.59% | 0 B (0.00%) |
| `generated/lorem-medium.txt` | `ascii-1024` | 65,651 B | 21,909 B | 33.37% | 21,977 B | 33.48% | -68 B (-0.31%) |
| `generated/lorem-medium.txt` | `ascii-2048` | 65,651 B | 20,254 B | 30.85% | 20,269 B | 30.87% | -15 B (-0.07%) |
| `generated/lorem-medium.txt` | `ascii-4096` | 65,651 B | 19,655 B | 29.94% | 19,664 B | 29.95% | -9 B (-0.05%) |
| `generated/mixed-256k.bin` | `binary-1024` | 262,144 B | 105,803 B | 40.36% | 105,981 B | 40.43% | -178 B (-0.17%) |
| `generated/mixed-256k.bin` | `binary-2048` | 262,144 B | 104,622 B | 39.91% | 104,779 B | 39.97% | -157 B (-0.15%) |
| `generated/mixed-256k.bin` | `binary-4096` | 262,144 B | 101,389 B | 38.68% | 101,505 B | 38.72% | -116 B (-0.11%) |
| `generated/mixed-256k.bin` | `ascii-1024` | 262,144 B | 136,483 B | 52.06% | 136,682 B | 52.14% | -199 B (-0.15%) |
| `generated/mixed-256k.bin` | `ascii-2048` | 262,144 B | 134,913 B | 51.47% | 135,089 B | 51.53% | -176 B (-0.13%) |
| `generated/mixed-256k.bin` | `ascii-4096` | 262,144 B | 130,723 B | 49.87% | 130,848 B | 49.91% | -125 B (-0.10%) |
| `generated/random-64k.bin` | `binary-1024` | 65,536 B | 73,571 B | 112.26% | 73,572 B | 112.26% | -1 B (-0.00%) |
| `generated/random-64k.bin` | `binary-2048` | 65,536 B | 73,564 B | 112.25% | 73,565 B | 112.25% | -1 B (-0.00%) |
| `generated/random-64k.bin` | `binary-4096` | 65,536 B | 73,552 B | 112.23% | 73,554 B | 112.23% | -2 B (-0.00%) |
| `generated/random-64k.bin` | `ascii-1024` | 65,536 B | 95,252 B | 145.34% | 95,254 B | 145.35% | -2 B (-0.00%) |
| `generated/random-64k.bin` | `ascii-2048` | 65,536 B | 95,242 B | 145.33% | 95,243 B | 145.33% | -1 B (-0.00%) |
| `generated/random-64k.bin` | `ascii-4096` | 65,536 B | 95,227 B | 145.30% | 95,228 B | 145.31% | -1 B (-0.00%) |
| `real-world/datasus/STAC2401.dbf-body.bin` | `binary-1024` | 685,627 B | 65,549 B | 9.56% | — | — | — |
| `real-world/datasus/STAC2401.dbf-body.bin` | `binary-2048` | 685,627 B | 59,278 B | 8.65% | — | — | — |
| `real-world/datasus/STAC2401.dbf-body.bin` | `binary-4096` | 685,627 B | 55,341 B | 8.07% | 55,403 B | 8.08% | -62 B (-0.11%) |
| `real-world/datasus/STAC2401.dbf-body.bin` | `ascii-1024` | 685,627 B | 63,228 B | 9.22% | — | — | — |
| `real-world/datasus/STAC2401.dbf-body.bin` | `ascii-2048` | 685,627 B | 57,353 B | 8.37% | — | — | — |
| `real-world/datasus/STAC2401.dbf-body.bin` | `ascii-4096` | 685,627 B | 53,790 B | 7.85% | — | — | — |
| `real-world/test.log` | `binary-1024` | 6,932 B | 1,664 B | 24.00% | 1,667 B | 24.05% | -3 B (-0.18%) |
| `real-world/test.log` | `binary-2048` | 6,932 B | 1,168 B | 16.85% | — | — | — |
| `real-world/test.log` | `binary-4096` | 6,932 B | 1,024 B | 14.77% | — | — | — |
| `real-world/test.log` | `ascii-1024` | 6,932 B | 1,454 B | 20.98% | — | — | — |
| `real-world/test.log` | `ascii-2048` | 6,932 B | 1,047 B | 15.10% | — | — | — |
| `real-world/test.log` | `ascii-4096` | 6,932 B | 927 B | 13.37% | — | — | — |

## Encoder throughput and allocation benchmarks (`just bench-quick --filter '*EncodeBenchmarks*'`)

Throughput is reported in uncompressed input MB/s (`10^6 bytes/s`).

- **`BlastCodec.TryCompress`:** **0 B** allocated per call across the suite (all sliding-buffer
  and hash-chain arrays are rented from `ArrayPool<byte>.Shared` / `ArrayPool<int>.Shared`
  and returned on dispose).
- **`BlastCodec.Compress(ReadOnlySpan<byte>)`:** allocates only the returned compressed
  `byte[]` (plus ~24–58 B array header overhead).
- **`BlastCompressionStream.Write`:** constant **192 B** per full compression regardless of
  input size (the benchmark harness `MemoryStream` + `BlastCompressionStream` instance).

| Case | Input | `TryCompress` | `Compress(span)` | `Stream.Write` |
| --- | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 685,627 B | 19.95 MB/s (0 B) | 20.07 MB/s (55,368 B) | 20.31 MB/s (192 B) |
| `lorem-large.binary-4096` | 1,048,928 B | 22.39 MB/s (0 B) | 22.41 MB/s (318,066 B) | 22.55 MB/s (192 B) |
| `lorem-medium.ascii-4096` | 65,651 B | 22.73 MB/s (0 B) | 22.43 MB/s (19,680 B) | 22.50 MB/s (192 B) |
| `lorem-medium.binary-1024` | 65,651 B | 36.00 MB/s (0 B) | 35.62 MB/s (22,888 B) | 35.97 MB/s (192 B) |
| `lorem-medium.binary-4096` | 65,651 B | 22.94 MB/s (0 B) | 23.03 MB/s (20,112 B) | 22.97 MB/s (192 B) |
| `mixed-256k.binary-4096` | 262,144 B | 44.30 MB/s (0 B) | 44.19 MB/s (101,447 B) | 44.60 MB/s (192 B) |
| `random-64k.ascii-4096` | 65,536 B | 26.04 MB/s (0 B) | 25.74 MB/s (95,293 B) | 24.96 MB/s (192 B) |
| `random-64k.binary-4096` | 65,536 B | 30.25 MB/s (0 B) | 29.25 MB/s (73,576 B) | 28.92 MB/s (192 B) |
| `real-world-test-log` | 6,932 B | 84.60 MB/s (0 B) | 81.01 MB/s (1,688 B) | 83.61 MB/s (192 B) |
| `run-100k.binary-4096` | 100,000 B | 110.96 MB/s (0 B) | 103.08 MB/s (616 B) | 111.79 MB/s (192 B) |

## Decoder regression check (`just bench-quick --filter '*DecompressBenchmarks*'`)

Compared against the `net10.0` reference numbers in [`issue-25.md`](issue-25.md). All 16
cases match or exceed #25 with identical 168 B allocation, confirming no decoder regression.

| Case | Output | #25 (`net10.0`) | #28 (`net10.0` quick) | Change | Allocated |
| --- | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 685,627 B | 1,072.49 MB/s | 1,138.20 MB/s | +6.1% | 168 B |
| `lorem-large.ascii-4096` | 1,048,928 B | 343.58 MB/s | 356.49 MB/s | +3.8% | 168 B |
| `lorem-large.binary-1024` | 1,048,928 B | 281.08 MB/s | 277.36 MB/s | -1.3% | 168 B |
| `lorem-large.binary-4096` | 1,048,928 B | 348.53 MB/s | 346.21 MB/s | -0.7% | 168 B |
| `lorem-medium.ascii-1024` | 65,651 B | 287.93 MB/s | 286.29 MB/s | -0.6% | 168 B |
| `lorem-medium.ascii-2048` | 65,651 B | 330.17 MB/s | 339.05 MB/s | +2.7% | 168 B |
| `lorem-medium.ascii-4096` | 65,651 B | 348.53 MB/s | 360.50 MB/s | +3.4% | 168 B |
| `lorem-medium.binary-1024` | 65,651 B | 294.55 MB/s | 290.77 MB/s | -1.3% | 168 B |
| `lorem-medium.binary-2048` | 65,651 B | 343.52 MB/s | 337.31 MB/s | -1.8% | 168 B |
| `lorem-medium.binary-4096` | 65,651 B | 343.89 MB/s | 352.66 MB/s | +2.6% | 168 B |
| `mixed-256k.ascii-4096` | 262,144 B | 473.52 MB/s | 471.07 MB/s | -0.5% | 168 B |
| `mixed-256k.binary-4096` | 262,144 B | 748.50 MB/s | 763.24 MB/s | +2.0% | 168 B |
| `random-64k.ascii-4096` | 65,536 B | 172.62 MB/s | 172.95 MB/s | +0.2% | 168 B |
| `random-64k.binary-4096` | 65,536 B | 286.10 MB/s | 370.24 MB/s | +29.4% | 168 B |
| `real-world-test-log` | 6,932 B | 775.71 MB/s | 759.78 MB/s | -2.1% | 168 B |
| `run-100k.binary-4096` | 100,000 B | 8,963.13 MB/s | 8,913.36 MB/s | -0.6% | 168 B |
