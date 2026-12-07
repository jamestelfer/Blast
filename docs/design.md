# Design: Resumable Decoder Core, Modern API and Clean-Room Encoder

**Status:** Approved by the orchestrating agent for implementation; pending human review on PR #35.

This document sets out the architecture for modernising the Blast library without breaking existing consumers.
It serves as the technical plan for sub-issues #24 to #28 under #29, keeping implementation detail for the individual pull requests.

## 1. Goals, constraints and measured baseline

### Compatibility and scope

- **Frozen legacy surface.** `Blast.BlastDecoder` (`MAX_WIN = 4096`, `BlastDecoder(Stream, Stream)`, `Decompress()`) and `Blast.BlastException` (its three constructors and five message constants) remain source- and binary-compatible across both target frameworks.
- **Target split.** `netstandard2.0` exposes only that compatible surface, supporting .NET Framework and older runtimes. `net8.0` and `net10.0` both expose the compatible surface plus the modern async, stream, in-memory, DATASUS `.dbc` and encoder APIs, from the same source.
- **Single core.** One internal, resumable, span-based decoder core backs both targets and every decompression entry point. No exception is thrown or caught inside the core.
- **Specification fidelity.** The wire format is governed by `docs/blast-protocol.md`, which is not altered to fit code. The clean-room encoder (#28) is written solely from `docs/blast-protocol.md` without reading any third-party encoder source.
- **No throughput regressions.** Neither target may regress below the baseline recorded in `docs/benchmarks/baseline.md` (`c34e337`).

### Measured baseline facts

Measurements on the arm64 reference host (Raspberry Pi 5, Cortex-A76, .NET 10.0.15) establish two clear bottlenecks in the current decoder (`Blast/Blast.cs`, `Blast/BitStream.cs`, `Blast/InputBuffer.cs`, `Blast/HuffmanTable.cs`):

1. **Per-call heap allocations (24.3 KB constant).** Every `Decompress()` call allocates a 16 KB `InputBuffer._inputBuffer`, an 8 KB `BlastDecoder._outputBuffer` (`MAX_WIN * 2`), the `BlastDecoder`, `InputBuffer` and `BitStream` objects, and (in the benchmark harness) two `MemoryStream` wrappers — 24,880 bytes regardless of payload size.
2. **Bit-by-bit Huffman decoding and byte-at-a-time input.**
   - Binary literal-heavy streams reach **114.58 MB/s** (`random-64k.binary-4096`) and **266.27 MB/s** (`mixed-256k.binary-4096`).
   - ASCII streams drop to **19.67 MB/s** (`random-64k.ascii-4096`, nearly 6× slower than binary) and **55.12 MB/s** (`mixed-256k.ascii-4096`), because every ASCII literal passes through `TryDecodeLiteral` one bit at a time.
   - Typical prose (`lorem-medium`, `lorem-large`) sits at **66–90 MB/s** across both modes and dictionary sizes; copy-dominated runs (`run-100k.binary-4096`) reach **2,925 MB/s**; the real-world DATASUS payload (`datasus-stac2401`, 685,627 B) decodes at **345.17 MB/s**.

## 2. Multi-targeting (`netstandard2.0`, `net8.0` and `net10.0`)

### Project and package layout

`Blast/Blast.csproj` changes from `<TargetFramework>netstandard2.0</TargetFramework>` to `<TargetFrameworks>netstandard2.0;net8.0;net10.0</TargetFrameworks>`.
The NuGet package (`BlastDecompressor`) automatically packs `lib/netstandard2.0/Blast.dll`, `lib/net8.0/Blast.dll` and `lib/net10.0/Blast.dll`.
Consumers on .NET 10+ resolve the `net10.0` asset; consumers on .NET 8 and 9 resolve `net8.0`; consumers on .NET Framework 4.6.1+ or .NET Standard 2.0–compatible runtimes resolve `netstandard2.0`.

```text
Blast/
  Core/                         # Compiled into both TFMs (all internal)
    BlastDecoderCore.cs         # Resumable state machine
    BlastStatus.cs              # Internal status and error-reason enums
    HuffmanTables.cs            # Static lookup tables (length, distance, ASCII literal)
    SlidingWindow.cs            # 4 KB circular window / copy helpers (if separated)
  Blast.cs                      # Public BlastDecoder (all TFMs); net8.0/net10.0 async partial
  BlastException.cs             # Public exception + message constants (both TFMs)
  Modern/                       # Excluded only when $(TargetFramework) == 'netstandard2.0'
    BlastCodec.cs               # Static in-memory helpers
    BlastDecompressionStream.cs # Readable decompressing Stream
    BlastDecompressOptions.cs   # Options (DBC input, multi-stream, end-marker handling)
    BlastDecoder.Async.cs       # DecompressAsync and options constructor on BlastDecoder
    DbcHeaderReader.cs          # Internal DATASUS .dbc framing helper (#27)
    ...                         # Encoder types (#28)
```

Using a conditional `<Compile Remove="Modern\**\*.cs" Condition="'$(TargetFramework)' == 'netstandard2.0'" />` (paired with minimal `#if NET` guards in shared files such as `Blast.cs` and `BlastDecoderCore.cs`) keeps the public surface of `netstandard2.0` strictly isolated.
`PublicApiTest` runs against both assemblies: the `netstandard2.0` assertion continues to verify that only `BlastDecoder` and `BlastException` are exported with exact legacy signatures, while the `net8.0` and `net10.0` runs of the same test pin the expanded public surface, so the two modern builds cannot drift apart.

### Span support and dependencies on `netstandard2.0`

`Blast/Blast.csproj` currently has zero NuGet dependencies, and `just restore` runs in `--locked-mode`.
To compile the shared span-based core on `netstandard2.0`, `Blast.csproj` adds a conditional `<PackageReference Include="System.Memory" ... />` scoped strictly to `Condition="'$(TargetFramework)' == 'netstandard2.0'"` (along with `<LangVersion>latest</LangVersion>` so modern C# syntax such as `ReadOnlySpan<byte>` static data literals compiles cleanly on both TFMs).
`System.Memory` provides `Span<T>`, `ReadOnlySpan<T>`, `Memory<T>`, `ArrayPool<T>` (via its transitive `System.Buffers` dependency) and `MemoryMarshal` on `netstandard2.0`, while `net8.0` and `net10.0` use the inbox runtime types with zero package dependencies.

The alternative — avoiding `System.Memory` and writing a `byte[] + offset + count` core for `netstandard2.0` — would split the decoder into two implementations or force wrappers across every hot-path call, undermining the single-core requirement.
Adding `System.Memory` on `netstandard2.0` is standard across the .NET ecosystem, requires a single deliberate update to `packages.lock.json` in #24, and leaves the `net8.0` and `net10.0` dependency graphs empty.

Any intrinsics or BCL helpers available only on the modern targets (`BinaryPrimitives.ReadUInt64LittleEndian`, `BitOperations`, `MemoryMarshal.GetReference`, `Unsafe.Add`, `Span.Fill`) are either supplied by `System.Memory` or wrapped behind small `#if NET` inline helpers inside `Core/` so the core logic itself stays readable and unified.

## 3. Resumable, span-based decoder core

### Core type and contract

The core is an internal mutable struct named `BlastDecoderCore` that holds all state across calls and never allocates during `Decode`.
Making it a mutable `internal struct` (not a `ref struct`, because `BlastDecompressionStream` and async drivers must store it on the heap across `await` boundaries) lets synchronous in-memory callers keep it entirely on the stack while stream and async callers embed it as a field with zero extra object allocations.

```csharp
internal enum DecodeStatus
{
    Done,           // Stream (or all concatenated streams) completed cleanly
    NeedMoreInput,  // Caller must supply more input or set isFinalBlock = true
    OutputFull,     // Caller must drain output and call again with fresh space
    InvalidData     // Malformed input; inspect BlastErrorReason
}

internal enum BlastErrorReason
{
    None,
    InvalidLiteralFlag,     // Header byte 0 > 1
    InvalidDictionarySize,  // Header byte 1 not in 4..6
    DistanceTooFarBack,     // Copy distance exceeds bytes produced in current stream
    UnexpectedEndOfInput    // Final block ended mid-header, mid-token or with non-zero trailing bits
}

internal struct BlastDecoderCore
{
    // Initialises / resets decoder state, optionally with a caller-supplied 4 KB window buffer
    // (or pooled window rented by the wrapper).
    public DecodeStatus Decode(
        ReadOnlySpan<byte> input,
        Span<byte> output,
        out int bytesConsumed,
        out int bytesWritten,
        bool isFinalBlock);

    public BlastErrorReason ErrorReason { get; }
}
```

Key invariants:

- **No exceptions.** `Decode` never throws or catches. Every failure sets `ErrorReason` and returns `DecodeStatus.InvalidData`.
- **Progress and partial output.** Even when `Decode` returns `NeedMoreInput`, `OutputFull`, or `InvalidData`, `bytesConsumed` and `bytesWritten` reflect exact progress. All bytes written into `output[..bytesWritten]` belong to completely decoded symbols; a symbol that cannot be fully decoded never produces partial output.
- **Window ownership.** The core requires 4,096 bytes of sliding history (`MAX_WIN`), unless the entire output fits in a single contiguous output span (see Section 4). The caller (or `BlastDecoderCore` via an `IDisposable` `Reset`/`Dispose` hook) rents the 4 KB history buffer from `ArrayPool<byte>.Shared` when needed and returns it on completion, so the core struct itself stays compact (~64 bytes).

### Persistent state between calls

Between calls to `Decode`, the core retains only:

| Field | Purpose |
|---|---|
| `ulong _bitBuffer` / `int _bitCount` | Up to 64 buffered input bits (LSB first) and count of valid bits (`0..64`). |
| `DecoderPhase _phase` | Current state machine step (see below). |
| `bool _codedLiterals` / `int _dictBits` | Active stream's literal mode (`0` or `1`) and dictionary code `k` (`4..6`). |
| `byte[]? _window` / `int _windowPos` | Circular 4 KB history buffer and next write cursor (`0..4095`). |
| `int _streamOutputCount` | Bytes emitted in the current stream, clamped at 4,096 once the window is full (used solely for the `distance > _streamOutputCount` check). |
| `int _pendingLength` / `int _pendingDistance` | Remaining bytes and distance of an in-progress LZ77 copy interrupted by `OutputFull`. |
| `int _pendingLengthSymbol` / `int _pendingDistHigh` | Partial copy token fields if a caller feeds 1-byte chunks and input runs out mid-copy (only used on the cold resumption path). |
| `bool _multiStream` / `bool _allowMissingEndMarker` | Behaviour flags controlled by options; both default to `true` to match existing `BlastDecoder` semantics. |
| `BlastErrorReason _error` | Terminal error code when `_phase == Faulted`. |

### State machine phases

```text
ReadLiteralFlag ─► ReadDictSize ─► TokenLoop ──(copy interrupted)──► DrainPendingCopy
      ▲                               │                                      │
      │ (multi-stream:                │ (length == 519: flush remaining      │ (remaining == 0)
      │  next byte available)         │  bits in current byte, reset window) │
      └─────────── StreamBoundary ◄───┴──────────────────────────────────────┘
                         │
                         │ (no more input and isFinalBlock, or !_multiStream)
                         ▼
                        Done
```

- **Header phases (`ReadLiteralFlag`, `ReadDictSize`).** Each consumes 1 byte (or 8 bits when byte-aligned). Values outside `0..1` or `4..6` transition immediately to `Faulted` with `InvalidLiteralFlag` or `InvalidDictionarySize`.
- **Token loop (`TokenLoop`).** Runs the tight hot loop whenever input has enough bytes for safe bulk refill (at least 8 bytes remaining) and output has room for a full copy or literal. When approaching the end of either span, it transitions smoothly to a slow path that checks exact bit availability without over-reading, and suspends with `NeedMoreInput` or `OutputFull` before committing a partial token.
- **Pending copy (`DrainPendingCopy`).** If a copy of length up to 518 bytes exceeds `output.Length`, the core writes as many bytes as fit into `output` (updating the window as it goes), stores the remaining count and distance, and returns `OutputFull`. The next call resumes `DrainPendingCopy` before reading any further bits.
- **Multi-stream boundary (`StreamBoundary`).** When length `519` (end-of-stream marker) is decoded, any remaining intra-byte padding bits (`_bitCount & 7`) are discarded — matching `BitStream.FlushBits()` — while any whole bytes prefetched into `_bitBuffer` are rewound into `bytesConsumed` (`_bitCount >> 3` bytes) and `_bitCount` is cleared to `0`. Rewinding whole prefetched bytes into the caller's unread input ensures `bytesConsumed` stops on the exact final byte of the stream, which also supports single-stream callers that inspect trailing data.
  - When `_multiStream` is `true`, the core resets `_windowPos = 0` and `_streamOutputCount = 0` (independent windows per stream) and checks for another byte: if more bytes exist, it transitions to `ReadLiteralFlag`; if input is exhausted and `isFinalBlock` is `false`, it returns `NeedMoreInput` in `StreamBoundary`; if `isFinalBlock` is `true`, it returns `Done`.
  - When `_multiStream` is `false`, reaching the end-of-stream marker transitions directly to `Done`, leaving any trailing bytes unconsumed.

### Mapping #20 end-of-input rules onto `isFinalBlock`

Issue #20 established that a stream ending cleanly at a symbol boundary without an end-of-stream marker succeeds when only zero bits remain in the final byte, whereas truncation mid-symbol, mid-header, or with non-zero leftover bits fails with `OutOfInputMessage`.

In a resumable core, running out of input in a non-final call (`isFinalBlock == false`) is never an error — the caller simply has not supplied the next chunk yet. The core therefore suspends at the current symbol boundary (without consuming the incomplete symbol's bits from `_bitBuffer`) and returns `NeedMoreInput`.

Only when `isFinalBlock == true` and `input` is exhausted does the core evaluate end-of-input:

1. **In `StreamBoundary`:** clean completion (`Done`).
2. **In `ReadLiteralFlag` (zero bytes seen in the first stream) or `ReadDictSize`:** `InvalidData` (`UnexpectedEndOfInput`). An empty input or single-byte header still fails, matching `stream_truncated_in_header_fails`.
3. **In `TokenLoop` at a symbol boundary with `_bitCount == 0`:** clean completion (`Done`) when `_allowMissingEndMarker` is `true` (otherwise `UnexpectedEndOfInput`).
4. **In `TokenLoop` at a symbol boundary with `1 <= _bitCount <= 7`:**
   - If `_allowMissingEndMarker` is `true` and all remaining `_bitCount` bits in `_bitBuffer` are `0`, clean completion (`Done`). Because a copy starts with `1`, a binary literal requires 9 bits, and the only all-zero ASCII literal (`0xFF`) requires 14 zero bits, no complete symbol can exist in 1–7 zero bits (identical to the proof in `docs/protocol.md`).
   - Otherwise (any remaining bit is `1`, or `_bitCount >= 8` meaning a truncated symbol spanned into another byte, or a partial copy/literal token is mid-decode), return `InvalidData` (`UnexpectedEndOfInput`).

Note that in `TokenLoop`, a symbol boundary with `0` or `1..7` trailing zero bits requires that the bit buffer does not hold unconsumed whole bytes belonging to an incomplete all-zero symbol (for example, a header followed by `0x00`, where `_bitCount == 8`). Because the core never consumes bits from `_bitBuffer` until a symbol's full bit length fits within `_bitCount`, `NeedMoreInput` and `isFinalBlock == true` always observe the exact unconsumed bits at the symbol boundary.

### Compatible `BlastDecoder.Decompress()` wrapper

`BlastDecoder(Stream inputStream, Stream outputStream)` keeps its exact constructor and `Decompress()` signature on both targets:

1. Rents an input buffer (e.g., 16 KB), an output buffer (e.g., 16 KB or 32 KB) and the 4 KB window from `ArrayPool<byte>.Shared` inside a `try / finally` block that always returns them.
2. Drives `BlastDecoderCore.Decode` in a loop:
   - Reads from `_inputStream` into the pooled input buffer whenever `NeedMoreInput` is returned; sets `isFinalBlock = true` once `Stream.Read` returns `0`.
   - Writes `outputBuffer[..written]` to `_outputStream` whenever `written > 0` (including when `InvalidData` is returned, preserving the documented guarantee that all symbols decoded before an error are flushed to the destination stream).
3. Maps `BlastErrorReason` to `BlastException` with the exact existing message constants:

| `BlastErrorReason` | Exception thrown by `Decompress()` |
|---|---|
| `InvalidLiteralFlag` | `new BlastException(BlastException.LiteralFlagMessage)` |
| `InvalidDictionarySize` | `new BlastException(BlastException.DictionarySizeMessage)` |
| `DistanceTooFarBack` | `new BlastException(BlastException.DistanceMessage)` |
| `UnexpectedEndOfInput` | `new BlastException(BlastException.OutOfInputMessage)` |

`BlastException.OutputMessage` remains as a public constant for compatibility, and the new core does not produce it; destination stream write exceptions propagate unaltered, matching current behaviour (`docs/protocol.md`).

## 4. Throughput and allocation architecture

### Table-driven Huffman decoding

All three Blast Huffman code sets are fixed and complete (`docs/blast-protocol.md`, Appendix B), so their lookup tables are computed once at static initialisation (or stored as `static readonly` arrays) and shared across all threads and calls with zero per-call allocation:

- **Length table (128 entries, 256–512 B).** Maximum code length is 7 bits (codes are 2–7 bits). A single 128-entry table indexed by the low 7 bits of `_bitBuffer` resolves every length code in one lookup. Packing `baseLength`, `extraBits`, and `codeBitLength` into a single `uint` (512 B total) collapses Huffman lookup, base lookup and extra-bit lookup into one array read.
- **Distance table (256 entries, 512 B).** Maximum code length is 8 bits (codes are 2–8 bits). A single 256-entry `ushort[]` table indexed by `bitBuffer & 0xFF` resolves every distance high symbol (`0..63`) and its bit length in one lookup.
- **ASCII literal table (two-level or direct 13-bit table).** Maximum code length is 13 bits (`4..13` bits). Two options exist, both static and thread-safe:
  - **Two-level table (preferred default):** an 8-bit primary table (256 entries, 512 B) resolves all 4–8 bit codes (69 symbols, covering the most frequent English characters such as space, `e`, `t`, `a`, `o`, `i`, `n`, `s`, `r`) in one lookup. Entries with code lengths 9–13 encode an escape offset into a compact secondary table (indexed by the next 5 bits, `<= 32` entries per prefix, total secondary table < 2 KB). The whole table stays well inside L1 data cache (~2.5 KB total).
  - **Direct 13-bit table (benchmark alternative):** 8,192 `ushort` entries (16 KB) resolve every ASCII literal — including high bytes `0x80..0xFF` in `random-64k.ascii-4096` — in a single branchless lookup.

Implementation #25 should benchmark both ASCII table layouts against `lorem-large.ascii-4096`, `mixed-256k.ascii-4096` and `random-64k.ascii-4096` on the arm64 host; the design permits either without affecting any interface.

Because the wire bits are LSB-first while Blast prefix codes are sent MSB-first, each table is populated by bit-reversing the transmission-order code into the low `codeLen` bits of the index and replicating the entry across all upper index bits (`index | (pad << codeLen)`).
At decode time, no per-bit inversion or bit-reversal is required: a single mask and table read yields both the symbol and its exact bit length.

### 64-bit bit buffer with bulk refill

The current `BitStream` keeps a 32-bit `int` holding at most 8 bits at a time and calls `InputBuffer.ConsumeByte()` per byte.
Replacing it with a `ulong _bitBuffer` and `int _bitCount` allows branchless bulk refill on the hot path:

- Whenever `input` has at least 8 unread bytes and `_bitCount <= 56`, a single unaligned 64-bit little-endian load (`BinaryPrimitives.ReadUInt64LittleEndian`) refills up to 7 bytes in one operation, leaving `_bitCount` in `56..63`.
- A 56-bit refill covers the worst-case single token without a second refill:
  - Binary literal: `1 + 8 = 9` bits.
  - ASCII literal: `1 + 13 = 14` bits.
  - Copy token: `1 + 7 (len) + 8 (len extra) + 8 (dist) + 6 (dist extra) = 30` bits.
  In practice, 56 bits can decode 2–6 consecutive tokens before refilling again.
- Near the end of the input span (`input.Length - inputPos < 8`), the loop falls back to byte-at-a-time refill, checking `_bitCount` before consuming each symbol so look-ahead never causes a spurious `NeedMoreInput` or `UnexpectedEndOfInput`.

### Sliding window and copy loops

Two output paths cover all callers cleanly:

1. **Direct-output fast path (contiguous buffer).** When `BlastCodec.TryDecompress` or `BlastCodec.Decompress` decodes into a single contiguous destination span (and no prior chunks were written), history already lives in `output[..outputPos]`. Copies read straight from `output[outputPos - distance ..]`, skipping the 4 KB circular window entirely (zero window allocation, zero double-copy).
2. **Windowed streaming path.** For streaming callers (`Decompress()`, `BlastDecompressionStream`, `DecompressAsync`), the core maintains a 4,096-byte circular buffer (`_windowPos & 0xFFF`) rented from `ArrayPool<byte>.Shared`:
   - **Non-overlapping copy (`distance >= length`):** up to two `Span.CopyTo` / `Buffer.MemoryCopy` calls if the source or destination wraps around the 4,096-byte boundary.
   - **Run-length copy (`distance == 1`):** `Span.Fill(prevByte)` into both output and window.
   - **Short overlapping copy (`1 < distance < length`):** seed the first `distance` bytes, then double-copy (`copyCount = min(alreadyWritten, remaining)`) or use a tight small-period loop, avoiding byte-by-byte overhead on repeating patterns while preserving exact forward-copy semantics.

When `output` is a caller-supplied chunk of e.g. 16–32 KB, decoded bytes can be written directly into `output`, and the 4 KB window only needs to be updated with the tail `min(written, 4096)` bytes when `Decode` exits or crosses a stream boundary — eliminating per-byte window writes during the inner loop. Look-back distances within the current `output` span read directly from `output`; only distances reaching before the start of the current `output` span read from the 4 KB history buffer.

### Allocations and low-allocation async

| Path | Current allocation | Target allocation |
|---|---|---|
| `BlastDecoder.Decompress()` | 24,880 B (24.3 KB) | ~120–256 B (wrapper objects only; all buffers pooled via `ArrayPool<byte>.Shared`) |
| `BlastCodec.TryDecompress(ReadOnlySpan<byte>, Span<byte>, out int)` | N/A | **0 B** (stack `BlastDecoderCore`, direct-output path, no window needed) |
| `BlastCodec.Decompress(ReadOnlySpan<byte>)` | N/A | Output `byte[]` only (+ temporary pooled growth buffer if size unknown) |
| `BlastDecompressionStream` steady-state `Read` / `ReadAsync` | N/A | **0 B per call** after stream construction |
| `BlastDecoder.DecompressAsync` steady-state loop | N/A | **0 B per chunk** (single async method using `ValueTask` stream I/O + pooled buffers) |

Low-allocation async patterns on `net8.0` and `net10.0`:

- Use `Stream.ReadAsync(Memory<byte>, CancellationToken)` and `Stream.WriteAsync(ReadOnlyMemory<byte>, CancellationToken)` which return `ValueTask<int>` and `ValueTask` — completing synchronously with zero `Task` allocation when backed by `MemoryStream` or buffered I/O.
- `BlastDecompressionStream.ReadAsync(Memory<byte>, CancellationToken)` returns `ValueTask<int>` directly. When buffered input already holds enough data to fill `buffer`, it decodes synchronously and returns `new ValueTask<int>(written)` without invoking an `async` state machine at all. Only when an underlying `ReadAsync` actually suspends does an `async ValueTask<int>` helper run.
- `BlastDecompressionStream.ReadAsync(byte[], int, int, CancellationToken)` delegates to the `Memory<byte>` path via `AsTask()`, matching `System.IO.Compression.DeflateStream`.
- Buffers rented from `ArrayPool<byte>.Shared` are returned in `Dispose` / `DisposeAsync` (for streams) or `finally` (for `Decompress` / `DecompressAsync`), with `clearArray: false` since decompressed data is plain user payload.

## 5. Modern public API (`net8.0` and `net10.0` only)

All types live in the `Blast` namespace and follow `System.IO.Compression` naming and parameter conventions (`leaveOpen`, `CancellationToken`, `TryDecompress`, `OperationStatus`).
None of these types or members are compiled into `netstandard2.0`.

### Options type

```csharp
namespace Blast
{
    public enum BlastInputFormat
    {
        /// <summary>Raw PKWare DCL implode stream (or concatenated streams).</summary>
        Raw = 0,

        /// <summary>
        /// DATASUS .dbc container: DBF header, 4-byte CRC, then one implode stream.
        /// Output begins with the unmodified DBF header followed by the decompressed body.
        /// </summary>
        DatasusDbc = 1
    }

    public sealed class BlastDecompressOptions
    {
        public static BlastDecompressOptions Default { get; } = new BlastDecompressOptions();

        /// <summary>Input container framing. Defaults to <see cref="BlastInputFormat.Raw"/>.</summary>
        public BlastInputFormat InputFormat { get; init; } = BlastInputFormat.Raw;

        /// <summary>
        /// When true (default for Raw), decoding continues across concatenated streams until input ends.
        /// Ignored (treated as single stream) when <see cref="InputFormat"/> is <see cref="BlastInputFormat.DatasusDbc"/>.
        /// </summary>
        public bool AllowConcatenatedStreams { get; init; } = true;

        /// <summary>
        /// When true (default), a stream ending cleanly at a symbol boundary with only zero bits left
        /// in the final byte succeeds without an end-of-stream marker.
        /// </summary>
        public bool AllowMissingEndMarker { get; init; } = true;
    }
}
```

### Readable decompressing stream

```csharp
namespace Blast
{
    public sealed class BlastDecompressionStream : Stream
    {
        public BlastDecompressionStream(Stream stream, bool leaveOpen = false);
        public BlastDecompressionStream(
            Stream stream,
            BlastDecompressOptions? options,
            bool leaveOpen = false);

        public Stream BaseStream { get; }

        public override bool CanRead { get; }   // true while not disposed
        public override bool CanSeek => false;
        public override bool CanWrite => false;

        public override int Read(byte[] buffer, int offset, int count);
        public override int Read(Span<byte> buffer);
        public override Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken);
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default);
        public override int ReadByte();

        protected override void Dispose(bool disposing);
        public override ValueTask DisposeAsync();
    }
}
```

`BlastDecompressionStream` pulls compressed bytes from `BaseStream` into a pooled input buffer on demand and decodes straight into the caller's destination `Span<byte>` / `Memory<byte>`.
`CanSeek`, `CanWrite`, `Length`, `Position`, `Seek`, `SetLength`, `Write`, and `WriteAsync` follow `DeflateStream` read-mode semantics (`NotSupportedException`), and `Flush`/`FlushAsync` are no-ops.

### Async decoding on `BlastDecoder`

```csharp
namespace Blast
{
    public partial class BlastDecoder
    {
#if NET
        public BlastDecoder(
            Stream inputStream,
            Stream outputStream,
            BlastDecompressOptions? options);

        public ValueTask DecompressAsync(CancellationToken cancellationToken = default);
#endif
    }
}
```

Adding the `options` constructor overload and `DecompressAsync(CancellationToken)` on `BlastDecoder` (guarded by `#if NET`) gives existing `BlastDecoder` users a one-line upgrade to async cancellation and `.dbc` support while leaving the `netstandard2.0` binary untouched.

### In-memory static helpers

Because the library namespace is `Blast`, naming a static class `Blast` inside `namespace Blast` creates C# namespace/type shadowing (`Blast.Decompress(...)` becomes ambiguous in files that import or declare `namespace Blast`).
To avoid that collision, the static entry point is named **`BlastCodec`**, which also provides a symmetric home for the encoder's `Compress` and `TryCompress` methods in #28:

```csharp
namespace Blast
{
    public static class BlastCodec
    {
        /// <summary>Decompresses a complete compressed buffer and returns a newly allocated array.</summary>
        public static byte[] Decompress(
            ReadOnlySpan<byte> source,
            BlastDecompressOptions? options = null);

        /// <summary>
        /// Attempts to decompress <paramref name="source"/> into <paramref name="destination"/>.
        /// Never throws: returns <see langword="false"/> with <paramref name="bytesWritten"/> set to 0
        /// when <paramref name="destination"/> is too small, when <paramref name="source"/> is invalid
        /// or truncated (including malformed DATASUS .dbc framing), or when <paramref name="options"/>
        /// is invalid.
        /// </summary>
        public static bool TryDecompress(
            ReadOnlySpan<byte> source,
            Span<byte> destination,
            out int bytesWritten,
            BlastDecompressOptions? options = null);

        /// <summary>
        /// Low-level, exception-free span decompression matching <see cref="System.Buffers.OperationStatus"/>
        /// conventions (like <c>BrotliDecoder.Decompress</c>). Invalid options return
        /// <see cref="OperationStatus.InvalidData"/> instead of throwing.
        /// </summary>
        public static OperationStatus Decompress(
            ReadOnlySpan<byte> source,
            Span<byte> destination,
            out int bytesConsumed,
            out int bytesWritten,
            BlastDecompressOptions? options = null);
    }
}
```

Stream-to-stream decompression stays on `BlastDecoder` (`Decompress` / `DecompressAsync`) and `BlastDecompressionStream`, keeping `BlastCodec` focused strictly on in-memory spans and arrays.

Matching `BrotliDecoder.TryDecompress`, `BlastCodec.TryDecompress` never throws: it returns `false` with `bytesWritten = 0` in every failure case — a destination that is too small, invalid or truncated compressed data (including malformed DATASUS `.dbc` framing), and invalid options such as an undefined `BlastInputFormat`.
Callers that must distinguish invalid data from a short destination (for example, to grow the destination buffer and retry without looping on corrupt input) use the `OperationStatus`-returning `BlastCodec.Decompress` overload, which is likewise exception-free and returns `OperationStatus.InvalidData` for invalid options as well as malformed input.

### Error reporting in the modern API

All throwing decompression APIs on `net8.0` and `net10.0` (`BlastDecoder.Decompress`, `BlastDecoder.DecompressAsync`, `BlastDecompressionStream.Read`/`ReadAsync`, and `BlastCodec.Decompress(ReadOnlySpan<byte>)`) throw **`BlastException`** for malformed compressed data, using the same `BlastException` message constants where applicable (plus clear messages for malformed `.dbc` headers).

Reasoning:

- **Consistency.** Callers migrating from `BlastDecoder.Decompress()` to `DecompressAsync`, `BlastDecompressionStream`, or `BlastCodec.Decompress(ReadOnlySpan<byte>)` catch one exception type (`BlastException`) rather than juggling `BlastException` in one API and `InvalidDataException` in another.
- **Binary compatibility.** `BlastException` cannot change its base class from `Exception` to `InvalidDataException` without breaking binary/reflection compatibility (`PublicApiTest` pins `typeof(BlastException).BaseType == typeof(Exception)`). Keeping `BlastException` as the boundary error type preserves compatibility while remaining idiomatic.
- **Exception-free `Try` and `OperationStatus` APIs.** A `Try` method never throws: `BlastCodec.TryDecompress` and `BlastCodec.TryCompress` return `false` with `bytesWritten = 0` for every failure, including invalid options. Callers that need to separate invalid data from a short destination without catching exceptions use the `OperationStatus`-returning `BlastCodec.Decompress` and `BlastCodec.Compress` overloads, which return `OperationStatus.InvalidData` for both malformed input and invalid options.
- **Standard non-format exceptions.** On throwing APIs (`BlastDecoder`, `BlastDecompressionStream`, `BlastCompressionStream`, `BlastCodec.Decompress(ReadOnlySpan<byte>)`, and `BlastCodec.Compress(ReadOnlySpan<byte>)`), argument and option validation throws `ArgumentNullException` / `ArgumentOutOfRangeException` / `ArgumentException`, disposed streams throw `ObjectDisposedException`, cancelled async operations throw `OperationCanceledException`, and underlying stream I/O failures propagate as-is.

### DATASUS `.dbc` framing (#27)

A DATASUS `.dbc` file consists of:

1. A standard DBF header of length `H` bytes, where `H` is stored as an unsigned 16-bit little-endian integer at byte offsets `8..9` (`H = header[8] | (header[9] << 8)`). For `STAC2401.dbc`, `H = 6689`.
2. A 4-byte CRC immediately following the DBF header (`bytes[H .. H + 4]`).
3. A single PKWare DCL implode stream starting at offset `H + 4` (`6693` in `STAC2401.dbc`), which decompresses to the DBF record body.

When `BlastDecompressOptions.InputFormat == BlastInputFormat.DatasusDbc`, an internal `DbcHeaderReader` wrapper runs before `BlastDecoderCore`:

- **Validation:** requires at least 10 bytes to read `H`, requires `H >= 32` (minimum valid DBF header prefix size), and verifies that all `H + 4` framing bytes are present before the compressed stream begins; truncated or invalid headers throw `BlastException` on throwing APIs, return `false` with `bytesWritten = 0` on `BlastCodec.TryDecompress`, and return `OperationStatus.InvalidData` on the `OperationStatus` overload.
- **Pass-through:** copies the exact `H` header bytes straight to output (whether `Span<byte>`, `Stream`, or `BlastDecompressionStream`), skips the 4-byte CRC (matching `read.dbc`'s `dbc2dbf`, which skips the 4-byte CRC without blocking on CRC verification), and then hands all remaining input bytes to `BlastDecoderCore` with `_multiStream = false`.
- **Resumability:** `DbcHeaderReader` is itself a tiny state machine (`ReadPrefix` → `CopyHeader` → `SkipCrc` → `DecodePayload`), so `BlastDecompressionStream` and `BlastCodec.TryDecompress` stream `.dbc` inputs cleanly even across small caller buffers with zero buffering of the entire file.

## 6. Clean-room encoder layout (#28)

The encoder is implemented strictly from `docs/blast-protocol.md` (particularly "Stream header", "Symbol stream", "Encoder guidance" and Appendices A and B) with no reference to external encoder implementations.
The encoder is limited to `net8.0` and `net10.0`, keeping the `netstandard2.0` surface frozen to legacy decompression compatibility.

### Architecture and shared layout

The encoder mirrors the decoder's layered architecture under `Blast/Modern/`:

- **Internal core (`BlastEncoderCore`):** an internal span-based, resumable state machine with `Encode(ReadOnlySpan<byte> input, Span<byte> output, out int bytesConsumed, out int bytesWritten, bool isFinalBlock) -> OperationStatus`. It never throws or catches.
- **Static encoding tables (`HuffmanEncodeTables`):** built directly from the code-length lists in `docs/blast-protocol.md` Appendix B (inverted canonical codes, bit-reversed into LSB-first transmission order), containing `(uint bits, byte bitLength)` entries for the 256 ASCII literals, 16 length codes and 64 distance high codes.
- **Bit writer:** a `ulong` bit accumulator that flushes whole bytes (or 64-bit words when room permits) into the output span, ending with the 16-bit end-of-stream marker (`1 0000000 11111111`) and zero-bit padding to a byte boundary.
- **LZ77 match finder:** pooled sliding history buffer (`dictionarySize + blockSize`) with a 2-byte hash chain as outlined in `docs/blast-protocol.md` ("Match finding" and "Match selection"), enforcing all normative MUST constraints:
  - valid 2-byte header (`mode` in `0..1`, `k` in `4..6`);
  - length-2 copies restricted to distances `1..256`;
  - length `>= 3` copies restricted to distances `1..(64 << k)`;
  - no distance exceeding bytes emitted so far;
  - copy lengths strictly in `2..518`;
  - end-of-stream marker emitted even for empty input (`00 04 01 FF` etc.).
- **Public surface (`net8.0` and `net10.0` only):**
  - `BlastLiteralMode` (`Binary = 0`, `Ascii = 1`) and `BlastDictionarySize` (`Size1024 = 4`, `Size2048 = 5`, `Size4096 = 6`);
  - `BlastCompressOptions` (`LiteralMode`, `DictionarySize`);
  - `BlastCompressionStream : Stream` (write-only, sync and async `ValueTask` writes, writes end-of-stream marker on `Dispose`/`DisposeAsync`);
  - `BlastCodec.Compress` and `BlastCodec.TryCompress` static helpers matching the decompression overloads:
    - `BlastCodec.Compress(ReadOnlySpan<byte>, BlastCompressOptions?)` returns a newly allocated `byte[]` and throws `ArgumentException` for invalid options (matching `BlastCompressionStream`).
    - `BlastCodec.TryCompress(ReadOnlySpan<byte>, Span<byte>, out int, BlastCompressOptions?)` never throws: it returns `false` with `bytesWritten = 0` in every failure case, including an undersized destination buffer or invalid options.
    - `BlastCodec.Compress(ReadOnlySpan<byte>, Span<byte>, out int, out int, BlastCompressOptions?)` is exception-free and returns `OperationStatus`, returning `OperationStatus.InvalidData` for invalid options and `OperationStatus.DestinationTooSmall` when the destination buffer is too small.

## 7. Testing and benchmarking for both builds

### Testing every build

Linux/arm64 hosts (and CI on `ubuntu-latest`) have the .NET 10 SDK and the .NET 8 runtime from `mise.toml`, and no .NET Framework runtime.
Executing a `netstandard2.0` library does not require .NET Framework: a `net10.0` test process loads and executes the `netstandard2.0` assembly directly via explicit target-framework selection:

- **`BlastTest` (default):** targets `net8.0;net10.0` and references `Blast.csproj`, so each run resolves the matching Blast target and executes on the matching runtime (the .NET 8 runtime is pinned in `mise.toml` beside the .NET 10 SDK). Runs the full corpus through `BlastDecoder.Decompress`, `BlastDecoder.DecompressAsync`, `BlastDecompressionStream` (sync and async, with 1-byte, prime-sized and large chunk sizes), `BlastCodec.Decompress` / `TryDecompress` / `OperationStatus`, DATASUS `.dbc` conversion, encoder round-trips, and the modern public API tests.
- **`BlastTest.NetStandard20`:** a dedicated test project targeting `net10.0` as the test host and referencing `Blast.csproj` with `SetTargetFramework="TargetFramework=netstandard2.0"`. `Blast.csproj` adds `<InternalsVisibleTo Include="BlastTest.NetStandard20" />` alongside `BlastTest`.
  Using a dedicated project is preferred over conditional MSBuild passes because:
  1. `dotnet test` in the solution runs **both** test projects automatically in one command (`just test` and CI) without extra loops.
  2. `BlastTest.NetStandard20` compiles against `lib/netstandard2.0/Blast.dll`, so any accidental leak of modern-only types into `netstandard2.0` fails `PublicApiTest` immediately, and any broken `netstandard2.0` code path fails the full 51-case corpus suite.
  3. Shared corpus and legacy compatibility test files are linked directly, avoiding duplicated test code.

A `just pack` recipe (also runnable in CI) runs `dotnet pack` and confirms the `.nupkg` contains `lib/netstandard2.0/Blast.dll`, `lib/net8.0/Blast.dll` and `lib/net10.0/Blast.dll`.

### Test coverage matrix

| Area | Coverage |
|---|---|
| Corpus (all 51 manifest cases) | Executed through `BlastDecoder.Decompress` on `netstandard2.0`, `net8.0` and `net10.0`, and through every modern API on `net8.0` and `net10.0` (`DecompressAsync`, `BlastDecompressionStream` sync/async, `BlastCodec.Decompress`, `TryDecompress`, `OperationStatus`). |
| Resumability stress | Unit tests driving `BlastDecoderCore.Decode` directly with 1-byte input slices, 1-byte output slices, and every split point across headers, literals, copies, overlapping copies, multi-stream boundaries and missing-end-marker tails. |
| DATASUS `.dbc` (#27) | `STAC2401.dbc` decoded via every modern API on `net8.0` and `net10.0` with `BlastInputFormat.DatasusDbc`, verifying output equals `STAC2401.dbc[0..6689]` + `STAC2401.dbf-body.bin` byte for byte; malformed/truncated `.dbc` header error cases. |
| Encoder (#28) | Every original in the corpus compressed in all 6 `(mode, dictionarySize)` combinations, round-tripped through `BlastCodec.Decompress` and independently verified with Mark Adler's `blast.c`. |
| Public API | `PublicApiTest` pins exact exported types and signatures for `netstandard2.0` (only `BlastDecoder` + `BlastException`) and for `net8.0` and `net10.0`, which must match. |

### Benchmarking both builds

`BlastBenchmarks` compares both builds against `docs/benchmarks/baseline.md` (`c34e337`):

- **Existing baseline benchmark (`DecompressBenchmarks`):** remains unchanged in inputs (the 16 manifest cases) and setup so numbers are directly comparable to `docs/benchmarks/baseline-report.csv`.
- **Comparing `netstandard2.0` vs `net10.0`:** add a `just bench-netstandard` recipe (or a benchmark configuration/property `SetTargetFramework=TargetFramework=netstandard2.0` on `BlastBenchmarks`) so the exact same 16-case suite measures the `netstandard2.0` build and the `net10.0` build independently against the `c34e337` baseline. Neither build may regress in throughput on any of the 16 cases, and both should drop allocations from 24.3 KB to near zero.
- **Modern API benchmarks (#26):** add dedicated benchmark classes (`ModernApiBenchmarks` or additional `[Benchmark]` methods) covering `BlastCodec.TryDecompress` (verifying 0 B allocation), `BlastDecompressionStream.Read`, `BlastDecompressionStream.ReadAsync`, and `BlastDecoder.DecompressAsync` (verifying steady-state zero-allocation async).
- **Encoder benchmarks (#28):** record throughput and compression ratios across the corpus originals, comparing output sizes against the StormLib reference-compressed files in `BlastTest/test-data/`.

## 8. Delivery plan (mapping to sub-issues #24–#28)

Each sub-issue delivers one focused PR in order:

| Issue | Scope | Key deliverables & acceptance checks |
|---|---|---|
| **#24** | Multi-target `netstandard2.0` and `net10.0` | Update `Blast.csproj` to `<TargetFrameworks>netstandard2.0;net10.0</TargetFrameworks>`, add conditional `System.Memory` for `netstandard2.0` (deliberate lock-file update), add `BlastTest.NetStandard20` running the corpus and `PublicApiTest` against the `netstandard2.0` assembly, add `just pack` / `just bench-netstandard` recipes, update `.github/workflows/test.yml` if needed so CI builds and tests both targets. No decoder algorithm change yet. |
| **#25** | Resumable, status-based decoder core | Implement `Blast/Core/` (`BlastDecoderCore`, `DecodeStatus`, `BlastErrorReason`, static lookup tables, 64-bit bit buffer, pooled 4 KB window) shared by both TFMs. Rewrite `BlastDecoder.Decompress()` to wrap the core with `ArrayPool<byte>.Shared` buffers and exact `BlastException` message mapping. Remove old `BitStream`, `InputBuffer`, `HuffmanTable`. Add core resumability unit tests. Verify all corpus tests pass on both targets, zero exceptions inside core, and benchmarks beat or match `c34e337` with sharply lower allocations on both targets. |
| **#26** | Modern `net10.0` APIs | Add `Blast/Modern/` (excluded from `netstandard2.0`): `BlastDecompressOptions`, `BlastDecompressionStream` (sync + `ValueTask` async), `BlastDecoder.DecompressAsync`, and `BlastCodec` (`Decompress`, `TryDecompress`, `OperationStatus` overloads). Run the full corpus through every new API. Add modern API benchmarks verifying 0 B `TryDecompress` and steady-state 0 B async. Update `PublicApiTest` (both targets) and `README.md`. |
| **#27** | DATASUS `.dbc` direct decoding | Add `BlastInputFormat.DatasusDbc` and internal `DbcHeaderReader` state machine integrated into `BlastDecoder`, `BlastDecompressionStream` and `BlastCodec`. Verify `STAC2401.dbc` produces the exact DBF header + `STAC2401.dbf-body.bin` across all `net10.0` APIs, add malformed `.dbc` header tests, and document behaviour in `README.md` / `docs/protocol.md`. |
| **#28** | Clean-room implode encoder | Implement `BlastEncoderCore`, static encoding tables, `BlastCompressionStream`, `BlastCompressOptions`, and `BlastCodec.Compress` / `TryCompress` on `net10.0` strictly from `docs/blast-protocol.md`. Verify every corpus original round-trips in all 6 `(mode, dictionarySize)` combinations and decodes identically with `blast.c`. Record compression ratios vs the corpus reference files. |

## 9. Risks and open questions

### Risks

1. **Prefetched bytes at multi-stream boundaries.** A 64-bit bit buffer can hold up to 7 bytes read ahead of the end-of-stream marker. Failing to rewind whole prefetched bytes cleanly would corrupt the start of a concatenated stream or over-report `bytesConsumed`. *Mitigation:* rewind whole prefetched bytes (`_bitCount >> 3`) into `bytesConsumed` whenever leaving `TokenLoop` or entering `StreamBoundary`, and test with 1-byte and random-sized input chunks on `multi-stream` and `multi-stream-nonzero-padding`.
2. **Look-ahead near EOF with missing end markers (#20).** Table-driven decoding peeks up to 8–13 bits. If the decoder eagerly flags `NeedMoreInput` or consumes bits before confirming the symbol fits within `_bitCount`, streams without an end marker or short vectors like V1 (`00 04 01 FF`) will break. *Mitigation:* keep a dedicated tail loop whenever fewer than 8 bytes remain in `input`, and never advance `_bitBuffer` until `_bitCount >= symbolBits`.
3. **`netstandard2.0` throughput gap.** `netstandard2.0` lacks some `net10.0` JIT intrinsics and `System.Memory` span indexing can carry slightly higher bounds-check overhead on older runtimes, though when run on .NET 10 RyuJIT still optimises `Span<T>`. *Mitigation:* benchmark the `netstandard2.0` assembly explicitly via `just bench-netstandard` in #25 and verify no regression on any of the 16 baseline cases.
4. **Lock file drift.** Adding `System.Memory` for `netstandard2.0` and a second test project will update `packages.lock.json`. *Mitigation:* regenerate lock files deliberately in #24 only and verify `just restore` (`dotnet restore --locked-mode`) passes cleanly.
5. **Clean-room discipline for #28.** Reading StormLib, `BlastNative`, or PKWare encoder sources would taint the clean-room requirement. *Mitigation:* treat `docs/blast-protocol.md` as the sole encoder specification and verify output independently against `Blast/reference-code/blast.c`.

### Open questions

#### For human review (PR #35)

1. **`BlastCodec.TryDecompress` semantics on invalid data (#26) — Resolved:** the repository owner ruled that a `Try` method must never throw. `BlastCodec.TryDecompress` and `BlastCodec.TryCompress` return `false` with `bytesWritten = 0` in every failure case (short destination, invalid or truncated input including malformed DATASUS `.dbc` framing, and invalid options), matching `BrotliDecoder.TryDecompress`. The `OperationStatus` overloads of `BlastCodec.Decompress` and `BlastCodec.Compress` are likewise exception-free, returning `OperationStatus.InvalidData` for invalid options as well as malformed data so callers can distinguish invalid input from a short destination.
2. **Encoder target framework (#28):** this design keeps the clean-room encoder `net10.0`-only so the `netstandard2.0` public surface remains frozen to legacy decompression compatibility. Confirm whether any `netstandard2.0` consumer needs compression support.
3. **Static helper class name (#26):** `BlastCodec` is proposed to avoid colliding with `namespace Blast`; if another name (such as `BlastConvert` or `BlastOperations`) is preferred, #26 can adopt it with no impact on #24 or #25.

#### To settle in implementing PRs

4. **ASCII literal lookup table layout (#25):** whether a two-level (8 + 5 bit, ~2.5 KB) or flat 13-bit (16 KB) table wins across both `lorem-large.ascii-4096` and `random-64k.ascii-4096` on arm64. Decided by benchmark measurements in #25.
5. **Output buffer sizing in `BlastDecoder` and `BlastDecompressionStream` (#25, #26):** 16 KB vs 32 KB pooled buffers trade L1 cache residency against fewer `Stream.Read`/`Write` calls. Tuned against `just bench` in #25/#26.
6. **DATASUS `.dbc` CRC validation (#27):** `read.dbc`'s `dbc2dbf` skips the 4-byte CRC without validating it. The default behaviour matches `dbc2dbf` by skipping those 4 bytes; whether an optional CRC check is ever useful can be reconsidered only if the exact polynomial used by DATASUS is independently documented and verified.
7. **Encoder compression-level trade-off (#28):** whether `BlastCompressOptions` needs a hash-chain depth / compression-level knob in addition to `LiteralMode` and `DictionarySize`, or whether a single well-tuned default following `docs/blast-protocol.md`'s match-selection heuristics is sufficient.
