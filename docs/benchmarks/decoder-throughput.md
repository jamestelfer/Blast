# Decoder throughput

This document records the decoder throughput work on `perf/decoder-throughput`. It measures
`BlastDecoder.Decompress()` (`DecompressBenchmarks`) against release 2.0.0 (`566f0d9`) on both
`net10.0` and `netstandard2.0` builds. Later commits on `main` add a `net8.0` target but leave the
decoder unchanged.

## Reproducing on another machine

The figures below come from a Raspberry Pi 5. Absolute throughput, and to a lesser degree the
speedups, depend on the processor: most changes shorten serial dependency chains, whose cost
varies with load latency, shifter and branch predictor design. To measure on any host, run:

```bash
just bench-compare             # full job, baseline = merge base with origin/main
just bench-compare --job short # quicker, noisier
just bench-compare 566f0d9     # explicit baseline commit (release 2.0.0)
```

The recipe checks out the baseline in a temporary worktree, runs the baseline and then the
working tree back to back for each target framework, which limits but does not cancel drift such
as thermal throttling, and writes `comparison.md` plus the raw BenchmarkDotNet reports under `artifacts/bench-compare/`.
The comparison reads BenchmarkDotNet's JSON reports, which do not depend on the host's locale.
A full run took 14 minutes on the Raspberry Pi 5.

## Environment

| Property | Value |
| --- | --- |
| Hardware | Raspberry Pi 5 Model B Rev 1.0 (4-core Arm64 Cortex-A76, 8 GB RAM) |
| Operating system | Linux Debian GNU/Linux 12 (bookworm), `aarch64` |
| .NET SDK | 10.0.404 |
| .NET Runtime | .NET 10.0.15 (`10.0.1526.53008`), Arm64 RyuJIT |
| BenchmarkDotNet | 0.15.8 (full `Baseline` job: `WarmupCount=3`, `MinIterationCount=8`, `MaxIterationCount=15`) |
| Baseline commit | `566f0d9` (release 2.0.0) |
| Command | `just bench-compare 566f0d9` |

## Results

Every case is at least as fast as the baseline on both targets, and allocations are unchanged at
168 B per call (the `BlastDecoder` instance and the benchmark's two `MemoryStream` wrappers).
Thirteen of sixteen cases reach 1.5× or more on `net10.0`. The exceptions:

- `datasus-stac2401` reaches 1.44× (`net10.0`) and 1.45× (`netstandard2.0`). Its copies have a
  broad length distribution and mostly long distances, so branch mispredictions between literals
  and copies, and in copy loop counts, dominate the remaining cost.
- `lorem-large.binary-1024` reaches 1.47× (`net10.0`) and 1.52× (`netstandard2.0`).
- `run-100k.binary-4096` is unchanged at about 9 GB/s. It consists of 194 copies of about 516
  bytes, so its time goes to memory traffic: writing the output buffer and copying it into the
  output stream. Decoder changes cannot speed that up much.

| Case | Output | Baseline `net10.0` | `net10.0` | Baseline `netstandard2.0` | `netstandard2.0` |
| --- | ---: | ---: | ---: | ---: | ---: |
| `datasus-stac2401` | 685,627 B | 1,137.40 MB/s | 1,633.58 MB/s (1.44×) | 1,141.28 MB/s | 1,653.81 MB/s (1.45×) |
| `lorem-large.ascii-4096` | 1,048,928 B | 355.46 MB/s | 567.56 MB/s (1.60×) | 352.01 MB/s | 566.77 MB/s (1.61×) |
| `lorem-large.binary-1024` | 1,048,928 B | 280.69 MB/s | 413.32 MB/s (1.47×) | 280.41 MB/s | 425.06 MB/s (1.52×) |
| `lorem-large.binary-4096` | 1,048,928 B | 335.22 MB/s | 561.43 MB/s (1.67×) | 347.42 MB/s | 568.61 MB/s (1.64×) |
| `lorem-medium.ascii-1024` | 65,651 B | 287.83 MB/s | 485.06 MB/s (1.69×) | 289.20 MB/s | 481.92 MB/s (1.67×) |
| `lorem-medium.ascii-2048` | 65,651 B | 341.37 MB/s | 587.08 MB/s (1.72×) | 345.25 MB/s | 581.23 MB/s (1.68×) |
| `lorem-medium.ascii-4096` | 65,651 B | 366.25 MB/s | 646.22 MB/s (1.76×) | 356.76 MB/s | 632.72 MB/s (1.77×) |
| `lorem-medium.binary-1024` | 65,651 B | 289.38 MB/s | 493.32 MB/s (1.70×) | 288.88 MB/s | 490.69 MB/s (1.70×) |
| `lorem-medium.binary-2048` | 65,651 B | 340.00 MB/s | 595.76 MB/s (1.75×) | 339.19 MB/s | 592.34 MB/s (1.75×) |
| `lorem-medium.binary-4096` | 65,651 B | 359.11 MB/s | 648.75 MB/s (1.81×) | 350.36 MB/s | 653.14 MB/s (1.86×) |
| `mixed-256k.ascii-4096` | 262,144 B | 471.97 MB/s | 789.70 MB/s (1.67×) | 471.55 MB/s | 791.82 MB/s (1.68×) |
| `mixed-256k.binary-4096` | 262,144 B | 836.74 MB/s | 2,008.37 MB/s (2.40×) | 793.58 MB/s | 2,018.86 MB/s (2.54×) |
| `random-64k.ascii-4096` | 65,536 B | 173.09 MB/s | 313.59 MB/s (1.81×) | 171.38 MB/s | 311.67 MB/s (1.82×) |
| `random-64k.binary-4096` | 65,536 B | 293.32 MB/s | 1,104.83 MB/s (3.77×) | 270.22 MB/s | 1,102.35 MB/s (4.08×) |
| `real-world-test-log` | 6,932 B | 763.74 MB/s | 1,148.26 MB/s (1.50×) | 764.76 MB/s | 1,156.15 MB/s (1.51×) |
| `run-100k.binary-4096` | 100,000 B | 9,009.14 MB/s | 8,977.54 MB/s (1.00×) | 9,025.15 MB/s | 8,990.51 MB/s (1.00×) |

## What changed and why

- **Hot state in registers.** The token loop is split into a fast loop specialised per literal
  mode and output mode. It keeps the bit buffer, bit count and positions in locals, writes them
  back once on exit, and contains no calls, so the JIT does not spill them on every token. Copies
  that reach into the history window leave the fast loop and are completed by the caller.
- **Fixed history base.** A single `histBase` replaces per-token clamping of the history length;
  a distance is valid exactly when it does not exceed `outPos - histBase`.
- **Unconditional refill and literal batches.** The bit buffer is topped up to 56..63 bits at the
  top of every iteration without a branch. Binary mode then decodes six literals at once when
  all six flag bits are clear; ASCII mode decodes up to four coded literals per refill.
- **Branch-free table entries.** Length and distance entries carry shift amounts, masks and
  pre-shifted bases. The whole token width sits in the low six bits, so the decoder shifts the
  bit buffer by the entry itself (64-bit shifts ignore the higher fields). Distance tables are
  per dictionary size, with an upper half for length-2 copies that the length entry selects
  without touching the bit buffer. The length table is indexed by the token including its flag
  bit, which saves a shift.
- **Shorter literal chain.** A coded literal's flag bit is always 0, so masking the token yields
  the byte offset of its two-byte entry. Each literal then costs one `and`, one load and one shift
  on the serial chain. This alone raised `mixed-256k.ascii-4096` by about 12 per cent.
- **Wide copies.** Copies whose source lies in the output span use fixed-width chunks: 32-byte
  steps of two 16-byte moves for distances of at least 16, 8-byte chunks for 8..15, a splatted
  pattern for distance 1 and a stride-based scheme for 2..7. Wrappers that own their output
  buffer (`BlastDecoder.Decompress`, `DecompressAsync` and `BlastCodec.Decompress`) enable
  scratch mode, in which a copy may write up to 32 bytes past its end but never past the span.
  Caller-supplied spans keep exact mode, which never writes beyond `bytesWritten`.
- **Larger stream buffers.** `BlastDecoder` uses pooled 64 KB input and output buffers (from
  16 KB and 32 KB), halving decoder calls and the share of output decoded near a buffer start,
  where copies reach into the history window. 128 KB output measured slower on `run-100k`;
  16 KB and 32 KB measured slower on most cases.

## Measured and dropped

- **64-byte copy steps.** Gains were within noise, so the overshoot stays at 32 bytes.
- **History kept in the output buffer.** Removing history window copies entirely (approximated
  with a 1 MB output buffer) gained only 2–4 per cent, too little to justify a second window mode.

## Tests

Every corpus case is decoded in both exact and scratch mode with output slices either side of
the fast-loop thresholds (517–519, 527, 528, 549–551 and 600 bytes), input slices of 7, 8, 9
and 64 bytes, and random slices of 1..512 input and 512..4,096 output bytes. Guard bytes after
each slice must remain untouched, and in exact mode so must every byte of the slice beyond
`bytesWritten`. Further tests check that a copy in a second concatenated stream cannot reach
into the first stream's output, decode the corpus through `BlastDecoder` from an input stream
that returns short reads, and compare every entry of the packed tables with an independent
bit-at-a-time decoder.
