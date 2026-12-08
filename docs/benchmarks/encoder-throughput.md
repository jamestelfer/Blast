# Encoder throughput benchmarks

This document records the compression throughput of the optimised `BlastEncoderCore`
against the 2.0.0 encoder on `net10.0`. The optimised encoder produces compressed output
byte-identical to 2.0.0 for every input, so the compression ratio tables in
[`encoder.md`](encoder.md) remain valid unchanged.

## Environment

| Property | Value |
| --- | --- |
| Hardware | Raspberry Pi 5 Model B Rev 1.0 (4-core Arm64 Cortex-A76, 8 GB RAM) |
| Operating system | Linux Debian GNU/Linux 12 (bookworm), `aarch64` |
| .NET SDK | 10.0.404 |
| .NET Runtime | .NET 10.0.15 (`10.0.1526.53008`), Arm64 RyuJIT `armv8.0-a` |
| BenchmarkDotNet | 0.15.8 (default `Baseline` job: `WarmupCount=3`, `MinIterationCount=8`, `MaxIterationCount=15`) |
| Command | `just bench --filter '*EncodeBenchmarks*'` |

## Summary

- **`BlastCodec.TryCompress`:** between **1.62x** (`random-64k.binary-4096`) and **2.62x**
  (`datasus-stac2401`) faster on every non-degenerate case, and **28.9x** on the
  single-byte run `run-100k.binary-4096`.
- **`BlastCodec.Compress(span)` and `BlastCompressionStream.Write`:** they share the same
  core, so they gain by the same factor: between **1.59x** and **2.69x** on every
  non-degenerate case. Neither method regresses on any case.
- **Output:** byte-identical to the 2.0.0 encoder, including the points at which the
  resumable core pauses on a full output buffer (see [Byte-identity evidence](#byte-identity-evidence)).
- **Allocation (measured, steady state):** `TryCompress` measured 0 B per operation, and
  `Compress(span)` measured only the returned array. `BlastCompressionStream.Write` measured
  **192 B** per compression instead of 184 B, because the encoder state embedded in the
  stream gains two `int` fields (the position origin and the renormalisation threshold). The
  cost is paid once per stream and does not grow with input size. Working buffers come from
  `ArrayPool<T>.Shared`, so a call that finds no suitable pooled array allocates one; these
  figures describe the warmed-up benchmark loop.
- **Memory:** the match tables request 112 KiB, against 80 KiB in 2.0.0 (see
  [What changed and why](#what-changed-and-why)).

## `BlastCodec.TryCompress` (full run against full run)

Throughput is reported in uncompressed input MB/s (`10^6 bytes/s`). The 2.0.0 column comes
from a full `just bench` run of release 2.0.0 (commit `566f0d9`) on the same machine with
the same job.

| Case | Input | 2.0.0 | Optimised | Mean (optimised) | Speed-up |
| --- | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 685,627 B | 20.27 MB/s | 53.06 MB/s | 12,920.89 μs | 2.62x |
| `lorem-large.binary-4096` | 1,048,928 B | 22.18 MB/s | 57.64 MB/s | 18,197.35 μs | 2.60x |
| `lorem-medium.ascii-4096` | 65,651 B | 22.67 MB/s | 56.58 MB/s | 1,160.24 μs | 2.50x |
| `lorem-medium.binary-1024` | 65,651 B | 35.84 MB/s | 68.72 MB/s | 955.33 μs | 1.92x |
| `lorem-medium.binary-4096` | 65,651 B | 22.78 MB/s | 57.87 MB/s | 1,134.47 μs | 2.54x |
| `mixed-256k.binary-4096` | 262,144 B | 45.35 MB/s | 86.68 MB/s | 3,024.30 μs | 1.91x |
| `random-64k.ascii-4096` | 65,536 B | 26.55 MB/s | 46.96 MB/s | 1,395.59 μs | 1.77x |
| `random-64k.binary-4096` | 65,536 B | 29.72 MB/s | 48.23 MB/s | 1,358.83 μs | 1.62x |
| `real-world-test-log` | 6,932 B | 78.55 MB/s | 152.24 MB/s | 45.53 μs | 1.94x |
| `run-100k.binary-4096` | 100,000 B | 112.35 MB/s | 3,243.48 MB/s | 30.83 μs | 28.87x |

## `BlastCodec.Compress(span)` and `BlastCompressionStream.Write`

No full-job baseline was recorded for these two methods on 2.0.0, so the 2.0.0 columns are
the `ShortRun` figures published in [`encoder.md`](encoder.md) for the same machine. The
2.0.0 `TryCompress` figures from the short and full jobs agree to within 3.1% on every case,
far less than the speed-ups measured here.

| Case | `Compress(span)` 2.0.0 | `Compress(span)` optimised | Speed-up | `Stream.Write` 2.0.0 | `Stream.Write` optimised | Speed-up |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 19.98 MB/s | 53.32 MB/s | 2.67x | 19.74 MB/s | 53.18 MB/s | 2.69x |
| `lorem-large.binary-4096` | 21.85 MB/s | 56.55 MB/s | 2.59x | 22.43 MB/s | 57.00 MB/s | 2.54x |
| `lorem-medium.ascii-4096` | 22.62 MB/s | 56.27 MB/s | 2.49x | 22.69 MB/s | 56.48 MB/s | 2.49x |
| `lorem-medium.binary-1024` | 35.71 MB/s | 69.50 MB/s | 1.95x | 35.79 MB/s | 69.55 MB/s | 1.94x |
| `lorem-medium.binary-4096` | 22.97 MB/s | 57.82 MB/s | 2.52x | 23.12 MB/s | 58.20 MB/s | 2.52x |
| `mixed-256k.binary-4096` | 43.17 MB/s | 85.33 MB/s | 1.98x | 44.15 MB/s | 86.84 MB/s | 1.97x |
| `random-64k.ascii-4096` | 25.49 MB/s | 44.07 MB/s | 1.73x | 25.00 MB/s | 45.97 MB/s | 1.84x |
| `random-64k.binary-4096` | 29.54 MB/s | 47.04 MB/s | 1.59x | 28.90 MB/s | 48.06 MB/s | 1.66x |
| `real-world-test-log` | 80.62 MB/s | 152.16 MB/s | 1.89x | 82.73 MB/s | 153.00 MB/s | 1.85x |
| `run-100k.binary-4096` | 116.75 MB/s | 3,191.04 MB/s | 27.33x | 108.28 MB/s | 3,182.45 MB/s | 29.39x |

Allocations per operation in the optimised run: `Compress(span)` measured the returned
array only (616 B on `run-100k.binary-4096` up to 318,064 B on `lorem-large.binary-4096`).
These figures agree with the 2.0.0 figures in `encoder.md` to within 5 B per case; the
compressed sizes are identical, so the difference is BenchmarkDotNet's allocation
measurement granularity. `BlastCompressionStream.Write` measured 192 B on every case.

## What changed and why

The 2.0.0 encoder spent most of its time walking a hash chain keyed on byte pairs. Every
position with the same two leading bytes shared one chain, so on text and record data the
search visited many candidates that could match only two bytes. The changes below keep the
match-selection contract documented on `BlastEncoderCore` exactly, so the chosen copies,
and therefore the output, are unchanged.

- **Three-byte hash chain plus a pair table:** candidates for copies of length 3 or more
  come from a chain keyed on a hash of three bytes, which skips most dead candidates. A
  separate 65,536-entry table holds the low 8 bits of the most recent position of each byte
  pair, and recovers distances `1..256` exactly. That is all a length-2 copy may use, so the
  length-2 fallback is answered in O(1) without a chain walk.
- **Absolute positions:** the tables store absolute stream positions rather than buffer
  indices, so sliding the buffer no longer rewrites them. The chain link table is the size
  of the 4,096-byte window and is indexed by position modulo the window. Positions are
  renormalised by a multiple of 65,536 once they pass 2^30. This keeps chain slots and
  pair-table low bits valid, and invalidates only positions that have left the window.
- **Table sizes:** 2.0.0 requests 80 KiB of match tables (a 4,096-entry head table and a
  16,384-entry chain, both `int`). The optimised encoder requests 112 KiB: 48 KiB of `int`
  for an 8,192-entry three-byte head table plus a 4,096-entry chain, and a 64 KiB byte pair
  table. `ArrayPool<int>.Shared` rounds the `int` request up to 64 KiB, so the rented arrays
  occupy 128 KiB before headers, 48 KiB more than 2.0.0. An intermediate version of this
  work used a 16-bit pair table and an 8,192-entry chain (192 KiB); storing only the low
  8 bits of each pair position and sizing the chain to the window halved the pair table.
- **Lazy insertion:** positions enter the tables only when a search needs them, and only
  inside the window, so runs covered by long copies cost little.
- **Early exits:** a full-length (518-byte) match at distance 1 ends the search at once,
  which turns the single-byte run case from a full chain walk per position into a constant
  cost. The one-byte lazy lookahead looks only for matches long enough to change the
  decision, so most lookahead searches stop early.
- **No bit-cost check in binary mode:** in binary mode a copy always costs fewer bits than
  the literals it replaces, so the exact bit-cost comparison for short matches runs only in
  ASCII mode.
- **Locals and wider flushing:** the symbol loop keeps hot state in locals, accesses tables
  through `ref`/`Unsafe` without bounds checks, and flushes 32 bits at a time while the
  output has room. Near the end of the output it falls back to the original byte-at-a-time
  drain, so `OperationStatus.DestinationTooSmall` pauses at exactly the same points as
  before. JIT disassembly of the hot methods shows no helper calls.

## Byte-identity evidence

- **Corpus:** all 78 corpus streams (13 originals × 6 `(literal mode, dictionary size)`
  combinations) encoded by the optimised encoder via
  `BlastBenchmarks --encode-corpus` compare byte-for-byte equal (`cmp`) to the 2.0.0
  encoder's output.
- **Differential harness:** `BlastTest/BlastEncoderDifferentialTest.cs` (60 tests) compares
  the production encoder with `BlastTest/Legacy/LegacyBlastEncoderCore.cs`, a frozen copy of
  the 2.0.0 encoder. It covers `TryCompress`, `Compress(span)`, call-for-call chunked core
  encoding (status, bytes consumed and bytes written on every call),
  `BlastCompressionStream`, selected corpus originals and position renormalisation. A
  brute-force oracle also checks the match finder contract at every position, with and
  without lazy-lookahead thresholds.
- **Independent decode:** `just verify-encoder` decodes all 78 encoded streams with Mark
  Adler's `blast.c` and matches the originals byte-for-byte.
- **Test suite:** `just test` passes (909 tests for `net10.0` and 336 for the
  `netstandard2.0` build).
