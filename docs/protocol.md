# Blast decompression protocol

This document specifies the compressed data format accepted by `Blast.BlastDecoder`, and how the decoder processes it.
The format is the PKWare Data Compression Library "implode" format (also called DCL or "explode" on the decompression side).
It is not the same as the "imploding" method in PKZIP (ZIP method 6).

The description follows the C# implementation in `Blast/`.
Where it differs from Mark Adler's `blast.c` reference (`Blast/reference-code/blast.c`), the difference is called out in [Implementation behaviour](#implementation-behaviour).

## Contents

1. [Overview](#overview)
2. [Bit-level conventions](#bit-level-conventions)
3. [Container: one or more streams](#container-one-or-more-streams)
4. [Stream header](#stream-header)
5. [Token sequence](#token-sequence)
6. [Literals](#literals)
7. [Length codes](#length-codes)
8. [Distance codes](#distance-codes)
9. [End-of-stream marker](#end-of-stream-marker)
10. [Copy semantics and the sliding window](#copy-semantics-and-the-sliding-window)
11. [Huffman code construction](#huffman-code-construction)
12. [Huffman decoding procedure](#huffman-decoding-procedure)
13. [Decoder algorithm](#decoder-algorithm)
14. [Errors](#errors)
15. [DATASUS `.dbc` framing (`net10.0`)](#datasus-dbc-framing-net100)
16. [Implementation behaviour](#implementation-behaviour)
17. [Worked example](#worked-example)
18. [Appendix A: literal code table](#appendix-a-literal-code-table)

## Overview

A Blast stream is an LZ77 stream with fixed, predefined Huffman codes.
It contains no dynamic code tables, block structure or checksums.

Each stream consists of:

- a two-byte header, which selects literal coding mode and dictionary size;
- a sequence of tokens, each either a literal byte or a length/distance back-reference;
- an end-of-stream marker, which is a length token with the reserved value 519.

Three fixed Huffman codes are used:

| Code | Symbols | Code lengths (bits) | Used for |
|---|---:|---|---|
| Literal | 256 | 4–13 | Literal bytes, when the header selects coded literals |
| Length | 16 | 2–7 | Copy length (and end of stream) |
| Distance | 64 | 2–8 | High-order bits of the copy distance |

All three codes are complete: every sufficiently long bit sequence decodes to exactly one symbol.

## Bit-level conventions

The decoder treats input as a stream of bits, consumed least significant bit (LSB) first within each byte.
Bytes are consumed in order.

There are two kinds of bit field, and they are read differently.

**Plain integer fields** (header bytes, uncoded literals, length extra bits, distance extra bits) are read LSB first.
The first bit read is bit 0 of the value, the second is bit 1, and so on.
An `n`-bit field that starts on a byte boundary is therefore the low `n` bits of the byte, with no bit reversal.
`BlastDecoderCore` (`Blast/Core/BlastDecoderCore.cs`) reads these fields directly from a 64-bit LSB-first bit buffer.

**Huffman codes** are read one bit at a time, most significant bit (MSB) of the code first.
Each bit is also inverted before it is used (see [Huffman decoding procedure](#huffman-decoding-procedure)).

This document writes every Huffman code as a **stream code**: a string of `0`/`1` characters in the order the bits appear in the input.
The leftmost character is the first bit read.

## Container: one or more streams

The input to `BlastDecoder.Decompress()` is one or more complete Blast streams, placed back to back.

```
input := stream { stream }
stream := header tokens end-of-stream padding
```

After the end-of-stream marker, the remaining bits of the current byte are `padding`.
The next stream, if any, starts at the next byte boundary.
The decoder discards padding bits, whatever their value; see [Implementation behaviour](#implementation-behaviour).

After each stream, the core transitions to `StreamBoundary` and checks for further input (`Blast/Core/BlastDecoderCore.cs`).
If any byte remains, the decoder treats it as the start of another stream header.
Decoding stops cleanly only when the input is exhausted (`isFinalBlock == true`) at a stream boundary.

The PKWare library and `blast.c` handle a single stream only.
Multi-stream support is specific to this implementation.

## Stream header

The header is two bytes, read as two 8-bit plain integer fields.
Because it always starts on a byte boundary, the fields equal the raw byte values.

| Offset | Size | Field | Valid values | Meaning |
|---:|---:|---|---|---|
| 0 | 8 bits | Literal mode | `0`, `1` | `0`: literals are stored as raw 8-bit values. `1`: literals are Huffman coded with the literal code. |
| 1 | 8 bits | Dictionary size `k` | `4`, `5`, `6` | Number of low-order distance bits. Dictionary size is `2^(k+6)` bytes: 1024, 2048 or 4096. |

The decoder validates the literal mode before reading the dictionary size byte (`Blast/Core/BlastDecoderCore.cs`).
A literal mode greater than 1 reports `BlastErrorReason.InvalidLiteralFlag` (translated by `BlastDecoder.Decompress()` to `BlastException` with "Literal flag not zero or one").
A dictionary size outside 4–6 reports `BlastErrorReason.InvalidDictionarySize` ("Dictionary size not in 4..6").

## Token sequence

Immediately after the header, the stream is a sequence of tokens.
Tokens are bit-packed with no alignment between them.

Each token begins with a single flag bit (`Blast/Core/BlastDecoderCore.cs`):

| Flag | Token |
|---:|---|
| `0` | Literal |
| `1` | Length/distance pair, or end-of-stream marker |

```
token := 0 literal
       | 1 length-code length-extra [ distance-code distance-extra ]
```

The distance part is absent only when the decoded length is 519, the end-of-stream marker.

## Literals

The literal encoding depends on the header's literal mode.

**Uncoded (mode 0).**
The literal is the next 8 bits, read as a plain integer field (`Blast/Core/BlastDecoderCore.cs`).
The value is not bit-reversed.
When the literal is not byte aligned, its bits span two input bytes, low bits first.

**Coded (mode 1).**
The literal is a single symbol from the literal Huffman code.
The symbol value (0–255) is the output byte.
[Appendix A](#appendix-a-literal-code-table) lists the full code.
The code favours ASCII text: space is 4 bits, common lower-case letters are 5 bits, and most control and high-bit bytes are 12–13 bits.

Either way, the decoder appends the byte to the output.

## Length codes

A length is encoded as a length-code symbol followed by zero or more extra bits.

```
length = base[symbol] + extra
```

`extra` is a plain integer field of `extraBits[symbol]` bits, read LSB first.
When `extraBits[symbol]` is 0, no bits are read and `extra` is 0.

| Symbol | Stream code | Base | Extra bits | Lengths |
|---:|:---|---:|---:|:---|
| 0 | `11` | 3 | 0 | 3 |
| 1 | `101` | 2 | 0 | 2 |
| 2 | `100` | 4 | 0 | 4 |
| 3 | `011` | 5 | 0 | 5 |
| 4 | `0101` | 6 | 0 | 6 |
| 5 | `0100` | 7 | 0 | 7 |
| 6 | `0011` | 8 | 0 | 8 |
| 7 | `00101` | 9 | 0 | 9 |
| 8 | `00100` | 10 | 1 | 10–11 |
| 9 | `00011` | 12 | 2 | 12–15 |
| 10 | `00010` | 16 | 3 | 16–23 |
| 11 | `000011` | 24 | 4 | 24–39 |
| 12 | `000010` | 40 | 5 | 40–71 |
| 13 | `000001` | 72 | 6 | 72–135 |
| 14 | `0000001` | 136 | 7 | 136–263 |
| 15 | `0000000` | 264 | 8 | 264–518; 519 = end of stream |

Symbol 0 encodes length 3 and symbol 1 encodes length 2.
This ordering gives length 3, the most common match length, the shortest code.

Valid copy lengths are 2–518.
The value 519 (symbol 15 with all 8 extra bits set) is the end-of-stream marker.

The base and extra-bit tables are packed into `HuffmanTables.LengthTable` in `Blast/Core/HuffmanTables.cs`.

## Distance codes

A distance is encoded as a distance-code symbol, followed by a fixed number of low-order extra bits.
It follows the length immediately.

The number of extra bits `e` depends on the length just decoded (`Blast/Core/BlastDecoderCore.cs`):

| Length | `e` |
|---|---|
| 2 | 2 |
| 3–518 | `k` (the header dictionary size: 4, 5 or 6) |

The distance is:

```
distance = (symbol << e) + extra + 1
```

`symbol` is 0–63 from the distance code.
`extra` is an `e`-bit plain integer field, read LSB first.

The resulting ranges are:

| Length | `k` | Distance range |
|---|---:|---|
| 2 | any | 1–256 |
| ≥ 3 | 4 | 1–1024 |
| ≥ 3 | 5 | 1–2048 |
| ≥ 3 | 6 | 1–4096 |

Length-2 matches are limited to 256 bytes back, so their distance costs few bits.

Distance code (stream codes):

| Symbol | Stream code | Symbol | Stream code | Symbol | Stream code | Symbol | Stream code |
|---:|:---|---:|:---|---:|:---|---:|:---|
| 0 | `11` | 16 | `010110` | 32 | `0010111` | 48 | `00001111` |
| 1 | `1011` | 17 | `010101` | 33 | `0010110` | 49 | `00001110` |
| 2 | `1010` | 18 | `010100` | 34 | `0010101` | 50 | `00001101` |
| 3 | `10011` | 19 | `010011` | 35 | `0010100` | 51 | `00001100` |
| 4 | `10010` | 20 | `010010` | 36 | `0010011` | 52 | `00001011` |
| 5 | `10001` | 21 | `010001` | 37 | `0010010` | 53 | `00001010` |
| 6 | `10000` | 22 | `0100001` | 38 | `0010001` | 54 | `00001001` |
| 7 | `011111` | 23 | `0100000` | 39 | `0010000` | 55 | `00001000` |
| 8 | `011110` | 24 | `0011111` | 40 | `0001111` | 56 | `00000111` |
| 9 | `011101` | 25 | `0011110` | 41 | `0001110` | 57 | `00000110` |
| 10 | `011100` | 26 | `0011101` | 42 | `0001101` | 58 | `00000101` |
| 11 | `011011` | 27 | `0011100` | 43 | `0001100` | 59 | `00000100` |
| 12 | `011010` | 28 | `0011011` | 44 | `0001011` | 60 | `00000011` |
| 13 | `011001` | 29 | `0011010` | 45 | `0001010` | 61 | `00000010` |
| 14 | `011000` | 30 | `0011001` | 46 | `0001001` | 62 | `00000001` |
| 15 | `010111` | 31 | `0011000` | 47 | `0001000` | 63 | `00000000` |

A distance must not reach back before the first byte this stream has output.
If it does, the decoder reports `BlastErrorReason.DistanceTooFarBack` ("Distance is too far back", `Blast/Core/BlastDecoderCore.cs`).

The format permits any distance up to the dictionary size.
The decoder does not check that a distance is consistent with the encoder's actual window; the encoding itself caps distances at `2^(k+6)`.

## End-of-stream marker

The end-of-stream marker is a token with:

1. flag bit `1`;
2. length symbol 15, stream code `0000000`;
3. eight extra bits, all `1`, giving `264 + 255 = 519`.

That is 16 bits in total: `1 0000000 11111111` in stream order.
No distance follows.

On reading the marker, the decoder (`Blast/Core/BlastDecoderCore.cs`):

1. leaves all bytes decoded so far in the caller's output span (and `BlastDecoder.Decompress()` writes them to the destination stream);
2. rewinds any whole prefetched bytes back into `bytesConsumed`, then clears the bit buffer and sets the bit count to zero so intra-byte padding bits are discarded and the next stream starts on the exact next byte boundary;
3. resets the sliding window position and per-stream output count, so a following stream cannot reference this stream's data.

A stream that omits the end-of-stream marker is accepted if input ends at a symbol boundary with only zero bits left in the final byte; see [Implementation behaviour](#implementation-behaviour).
A stream truncated mid-symbol, or with non-zero bits remaining in the final byte without completing a symbol, raises "Ran out of input before completing decompression".

## Copy semantics and the sliding window

A length/distance pair instructs the decoder to copy `length` bytes, starting `distance` bytes before the current output position.

The copy proceeds forwards, byte by byte in effect.
Overlapping copies, where `length > distance`, are valid and common.
They repeat the most recent `distance` bytes until `length` bytes are produced.

Examples:

- distance 1, length 518: repeats the last byte 518 times;
- distance 4, length 12: repeats the last four bytes three times;
- distance 2, length 11, after output `AI`: produces `AIAIAIAIAIA`.

`CopyMatch`, `CopyNearMatch`, `CopyToOutput` and `CopyFromWindowAndOutput` (`Blast/Core/BlastDecoderCore.cs`) implement copies with fixed-width chunks: 16-byte moves for distances of at least 16, 8-byte moves for distances 8 to 15, a repeated 8-byte pattern for distance 1, and, for distances 2 to 7, a byte-by-byte head followed by 8-byte moves from a whole multiple of the distance back. Copies that start in the history window use block copies from the window, then continue from the output span.
Because each chunk only reads bytes that are already written, the result equals a byte-by-byte forward copy.

The decoder writes in one of two output modes. In exact mode, used for caller-supplied output spans, no byte beyond `bytesWritten` is ever written. Wrappers that own their output buffer (`BlastDecoder.Decompress()`, `DecompressAsync()` and `BlastCodec.Decompress()`) use scratch mode, in which the final chunk of a copy may write up to 32 bytes past its end, though never past the output span; those bytes are overwritten by later output or never exposed.

### Output buffer and sliding window

`BlastDecoderCore` writes decoded bytes directly into the caller's output `Span<byte>` and maintains a 4,096-byte (`MAX_WIN`) circular history buffer only across chunk boundaries (or when a back-reference reaches before the start of the current output span).
When `Decode` returns or suspends on `NeedMoreInput`, `OutputFull` or `InvalidData`, the tail `min(written, 4096)` bytes are copied into the circular window.

`BlastDecoder.Decompress()` (`Blast/Blast.cs`) rents a 64 KB input buffer, a 64 KB output buffer and the 4 KB history window from `ArrayPool<byte>.Shared`, returning all three in a `finally` block.
If a copy of up to 518 bytes exceeds the remaining output span, the core writes what fits, records the remaining count and distance in `DrainPendingCopy`, and returns `DecodeStatus.OutputFull`; the next call resumes the copy before reading any further bits.

## Huffman code construction

The three codes are canonical Huffman codes.
Each code is fully defined by the bit length of each symbol.

### Compact length encoding

The source code stores symbol bit lengths in run-length form (`HuffmanTables.ExpandLengths`, `Blast/Core/HuffmanTables.cs`).
Each byte describes a run of symbols with equal bit length:

```
count  = (byte >> 4) + 1      // 1–16 symbols
length = byte & 0x0F          // 0–15 bits
```

Runs are expanded in order, starting at symbol 0.
For example, the length code's first byte `2` (`0x02`) gives one symbol of length 2.
The next byte `35` (`0x23`) gives three symbols of length 3.

| Code | Compact form |
|---|---|
| Length | `2, 35, 36, 53, 38, 23` |
| Distance | `2, 20, 53, 230, 247, 151, 248` |
| Literal | `11, 124, 8, 7, 28, 7, 188, 13, 76, 4, 10, 8, 12, 10, 12, 10, 8, 23, 8, 9, 7, 6, 7, 8, 7, 6, 55, 8, 23, 24, 12, 11, 7, 9, 11, 12, 6, 7, 22, 5, 7, 24, 6, 11, 9, 6, 7, 22, 7, 11, 38, 7, 9, 8, 25, 11, 8, 11, 9, 12, 8, 12, 5, 38, 5, 38, 5, 11, 7, 5, 6, 21, 6, 10, 53, 8, 7, 24, 10, 27, 44, 253, 253, 253, 252, 252, 252, 13, 12, 45, 12, 45, 12, 61, 12, 45, 44, 173` |

Expanded, the codes have these length distributions:

| Code | Symbols per bit length |
|---|---|
| Length | 2:1, 3:3, 4:3, 5:4, 6:3, 7:2 |
| Distance | 2:1, 4:2, 5:4, 6:15, 7:26, 8:16 |
| Literal | 4:1, 5:11, 6:20, 7:21, 8:16, 9:7, 10:5, 11:10, 12:91, 13:74 |

Each code satisfies the Kraft equality (sum of `2^-length` is exactly 1), so each is complete.
The maximum code length, `MAX_BITS`, is 13.

### Decoding tables

`HuffmanTables` (`Blast/Core/HuffmanTables.cs`) expands the compact run-length code lengths once during static initialisation, computes the complemented canonical stream code for each symbol, bit-reverses each code into LSB-first transmission order, and replicates each entry across all upper index bits of three flat lookup tables:

- `LengthTable` (128 `uint` entries, 7-bit index): packs Huffman code length, extra-bit count, combined bit count and base copy length into a single read;
- `DistanceTable` (256 `ushort` entries, 8-bit index): packs distance high symbol (`0..63`) and Huffman code length;
- `LiteralDirectTable` (8,192 `ushort` entries, 13-bit index): packs literal byte (`0..255`) and Huffman code length for single-lookup ASCII decoding.

### Canonical assignment

Codes are assigned in the conventional canonical order, as in Deflate:

1. Start with code value 0 at the shortest length.
2. Assign consecutive integer values to the symbols of that length, in symbol order.
3. Moving to the next length, double the next value (append a `0` bit), then continue.

The stream code is the **bitwise complement** of that canonical value, written MSB first.
In the stream's own terms, the first code of the shortest length is all ones.
Each following code of the same length is one less.
For a complete code, the last code of the longest length is all zeros.

Example (length code):

| Symbol | Bit length | Canonical value | Stream code |
|---:|---:|---|---|
| 0 | 2 | `00` | `11` |
| 1 | 3 | `010` | `101` |
| 2 | 3 | `011` | `100` |
| 3 | 3 | `100` | `011` |
| 4 | 4 | `1010` | `0101` |

## Huffman decoding procedure

Because the lookup tables already store bit-reversed, complemented stream codes replicated across all unused upper bits, `BlastDecoderCore` (`Blast/Core/BlastDecoderCore.cs`) decodes each Huffman symbol in a single masked table read with no per-bit loop or inversion.

### Bit buffer handling

`BlastDecoderCore` maintains a 64-bit LSB-first bit buffer (`ulong _bitBuffer`) and valid bit count (`int _bitCount`):

- On the hot path (at least 8 unread input bytes and 518 free output bytes), whenever `_bitCount < 32`, a single unaligned 64-bit little-endian load refills up to 7 bytes, leaving `_bitCount` in `56..63`. That covers the worst-case 30-bit copy token (or multiple consecutive literals) without a second refill.
- Near the end of either span, the tail loop refills byte-by-byte and verifies that the full token fits inside `_bitCount` before consuming any bits, preventing look-ahead from over-consuming input or misclassifying truncated streams.
- When suspending on `OutputFull` or exiting at an end-of-stream marker, any whole prefetched bytes (`_bitCount >> 3`) are rewound into `bytesConsumed`.

### Invalid codes

All three built-in codes are complete, so every valid bit sequence of sufficient length resolves to a symbol.
Running out of input during a code suspends with `DecodeStatus.NeedMoreInput` while `isFinalBlock` is `false`, and reports `BlastErrorReason.UnexpectedEndOfInput` when `isFinalBlock` is `true` (unless the #20 trailing zero-padding rule applies).

## Decoder algorithm

`BlastDecoderCore` is a resumable state machine (`ReadLiteralFlag` → `ReadDictSize` → `TokenLoop` ↔ `DrainPendingCopy` → `StreamBoundary` → `Done` / `Faulted`) that never throws or catches exceptions.
Logically, decoding proceeds as:

```
procedure DecodeStream(input, output):
    window.reset()
    lit = readByte()
    if lit > 1: fault InvalidLiteralFlag
    k = readByte()
    if k < 4 or k > 6: fault InvalidDictionarySize

    loop:
        if bitcount == 0 and input exhausted:
            if not isFinalBlock: return NeedMoreInput
            if allowMissingEndMarker: finish stream
            else: fault UnexpectedEndOfInput
        if peekBit() == 0:
            if lit == 1: byte = tableDecode(LITERAL)
            else:        byte = readBits(8)
            // If insufficient bits remain: NeedMoreInput, or clean Done on 1..7 zero bits at EOF
            emit(byte)
        else:
            (baseLen, extraBits) = tableDecode(LENGTH)
            length = baseLen + readBits(extraBits)
            if length == 519:
                rewindWholePrefetchedBytes()
                clearBitBuffer()
                enter StreamBoundary
            e    = (length == 2) ? 2 : k
            dist = (tableDecode(DISTANCE) << e) + readBits(e) + 1
            if dist > bytes output so far in this stream:
                fault DistanceTooFarBack
            copy(dist, length)    // suspends in DrainPendingCopy if output fills mid-copy
```

`BlastDecoder.Decompress()` drives `BlastDecoderCore.Decode` in a loop using pooled input, output and window buffers, writes every produced byte to the destination stream before handling `InvalidData`, and maps `BlastErrorReason` to `BlastException`.

## Errors

Inside `BlastDecoderCore`, errors are reported via `DecodeStatus.InvalidData` and `BlastErrorReason` without throwing or catching exceptions.
`BlastDecoder.Decompress()` translates `BlastErrorReason` to `Blast.BlastException` with the exact message identifying the cause:

| `BlastErrorReason` | `BlastException` message | Cause | `blast.c` return code |
|---|---|---|---|
| `UnexpectedEndOfInput` | `Ran out of input before completing decompression` | Input ended in the middle of a stream | 2 |
| `InvalidLiteralFlag` | `Literal flag not zero or one` | Header byte 0 is greater than 1 | -1 |
| `InvalidDictionarySize` | `Dictionary size not in 4..6` | Header byte 1 is not 4, 5 or 6 | -2 |
| `DistanceTooFarBack` | `Distance is too far back` | A distance reaches before the start of the current stream's output | -3 |

`BlastException.OutputMessage` is defined but never raised.
Write failures on the destination stream propagate as the stream's own exceptions.

When `Decode` returns `DecodeStatus.InvalidData`, `bytesWritten` includes every complete symbol decoded prior to the error, and `BlastDecoder.Decompress()` writes those bytes to the destination stream before throwing `BlastException`.
The destination therefore holds every byte decoded before the error.

## DATASUS `.dbc` framing (`net10.0`)

In the `net10.0` build, setting `BlastDecompressOptions.InputFormat = BlastInputFormat.DatasusDbc` enables direct conversion of DATASUS `.dbc` containers to complete `.dbf` output through `BlastDecoder` (sync and async), `BlastDecompressionStream` (sync and async), and `BlastCodec` (`Decompress`, `TryDecompress`, and the `OperationStatus` overload).

```
dbc := dbf-header[0..H) crc[0..4) stream [ trailing-bytes ]
dbf := dbf-header[0..H) decoded-body
```

Framing is handled by the internal, resumable, exception-free `DbcHeaderReader` state machine (`Blast/Modern/DbcHeaderReader.cs`):

1. **Read prefix (`ReadPrefix`).** Reads the first 10 bytes and parses the unsigned 16-bit little-endian DBF header length `H = byte[8] | (byte[9] << 8)`. Fewer than 10 bytes before EOF reports a truncated header; `H < 32` reports an invalid header length (32 bytes is the minimum DBF header size).
2. **Copy header (`CopyHeader`).** Copies all `H` unmodified DBF header bytes directly to the output. For `BlastCodec.TryDecompress` and the `OperationStatus` overload, these `H` bytes count towards `bytesWritten`. Reaching EOF before `H` bytes are available reports a truncated header.
3. **Skip CRC (`SkipCrc`).** Consumes and discards the 4-byte CRC immediately following the DBF header without validating it, matching `read.dbc`'s `dbc2dbf`. Reaching EOF before all 4 CRC bytes are read reports a truncated CRC.
4. **Decode payload (`DecodePayload`).** Hands remaining input bytes to `BlastDecoderCore` configured for a single stream (`multiStream = false`, ignoring `AllowConcatenatedStreams`). `AllowMissingEndMarker` continues to apply to the embedded stream. Any trailing bytes after the end of the single implode stream are ignored (matching `dbc2dbf`), and `bytesConsumed` in the `OperationStatus` overload stops at the exact end of the single stream.

Framing errors return `false` with `bytesWritten = 0` from `BlastCodec.TryDecompress`, report `OperationStatus.InvalidData` from the `OperationStatus` overload, and throw `BlastException` from all throwing APIs (`BlastDecoder`, `BlastDecompressionStream`, and `BlastCodec.Decompress(ReadOnlySpan<byte>)`):

| `DbcErrorReason` | `BlastException` message | Cause |
|---|---|---|
| `TruncatedHeader` | `DATASUS .dbc header is truncated` | Fewer than 10 bytes before EOF, or EOF reached before `H` header bytes |
| `InvalidHeaderLength` | `DATASUS .dbc header length is less than 32 bytes` | Little-endian header length `H` at bytes 8–9 is smaller than 32 |
| `TruncatedCrc` | `DATASUS .dbc CRC is truncated` | EOF reached before all 4 CRC bytes following the header |
| `EmptyPayload` | `Ran out of input before completing decompression` | Input ended immediately after the 4-byte CRC with no implode stream |

## Implementation behaviour

These points describe behaviour specific to this implementation, or easily overlooked in the format.

- **Multiple streams.**
  Decoding continues while input remains after an end-of-stream marker.
  This handles files made by concatenating separately compressed streams.
- **Byte alignment between streams.**
  Each new stream header starts on a byte boundary.
  At an end-of-stream marker, whole prefetched bytes are rewound into `bytesConsumed` and the remaining intra-byte padding bits in the bit buffer are cleared.
  The padding bits are discarded and cannot affect the next header.
  Padding is not validated: zero and non-zero padding decode identically.
- **Truncated streams.**
  A stream that omits the end-of-stream marker is accepted as complete when input runs out at a symbol boundary and any remaining bits in the final byte are zero.
  This handles streams from producers that omit the marker, and matches decoders such as BlastNative.
  No complete symbol can be dropped by this check: copy tokens begin with a `1` flag bit, binary literals are 9 bits long, and the only all-zero ASCII literal is `0xFF` (14 zero bits including its `0` flag bit), so no complete symbol can fit inside the 1–7 trailing zero bits of a final byte.
  The trade-off is that a stream truncated mid-symbol cannot be distinguished from clean zero padding if every bit of the truncated symbol before the cut was `0` and fewer than 8 bits of that symbol remained in the final byte (for example, a binary literal `0x00` or ASCII literal `0xFF` cut after 1–7 zero bits).
  Where an all-zero truncated symbol extends into a further byte (8 or more zero bits), unread input remains and the decoder still fails.
  Input that runs out mid-symbol, in the header, or with non-zero bits left in the final byte still raises "Ran out of input before completing decompression".
  Note that a stream without an end-of-stream marker cannot be concatenated with another stream: any following bytes are decoded as tokens of the current stream rather than a new header.
- **Independent windows.**
  Each stream starts with an empty window.
  A distance can never refer to a previous stream's output.
- **Trailing data.**
  Any byte after a stream's final byte is treated as a new header.
  Trailing padding or junk therefore causes an error, and the bytes determine which one.
  A single trailing `0x00` is a valid literal-mode byte, so it raises "Ran out of input before completing decompression".
  The output decoded so far has already been flushed when this happens.
- **Distance check.**
  The check compares the distance with the per-stream output count (clamped at 4096 once the window is full).
  Once 4096 bytes have been produced in the current stream, any encodable distance passes.
  This matches `blast.c`, which checks distances only before its first output flush.
- **Output chunking.**
  Output is written in chunks of variable size, not the fixed 4096-byte chunks of `blast.c`.
  The output bytes are identical.

## Worked example

The test `basic_decompression_from_example` decodes these eight bytes, taken from `blast.c`:

```
00 04 82 24 25 8F 80 7F
```

**Header.**
`00`: uncoded literals.
`04`: `k = 4`, a 1024-byte dictionary.

**Payload bits.**
The remaining six bytes, each expanded LSB first, give this bit sequence:

```
82        24        25        8F        80        7F
01000001  00100100  10100100  11110001  00000001  11111110
```

Concatenated, and split into fields:

| Bits | Field | Value |
|---|---|---|
| `0` | flag | literal |
| `10000010` | uncoded literal, LSB first | `0x41` = `A` |
| `0` | flag | literal |
| `10010010` | uncoded literal, LSB first | `0x49` = `I` |
| `1` | flag | length/distance |
| `00100` | length code | symbol 8: base 10, 1 extra bit |
| `1` | length extra | 1, so length = 11 |
| `11` | distance code | symbol 0 |
| `1000` | distance extra (`e = k = 4`), LSB first | 1, so distance = `(0 << 4) + 1 + 1` = 2 |
| `1` | flag | length/distance |
| `0000000` | length code | symbol 15: base 264, 8 extra bits |
| `11111111` | length extra | 255, so length = 519: end of stream |
| `0` | padding | unused |

**Output.**
Two literals produce `AI`.
The copy of 11 bytes from distance 2 produces `AIAIAIAIAIA`.
The result is `AIAIAIAIAIAIA` (13 bytes).

## Appendix A: literal code table

The literal Huffman code, used when the header literal mode is 1.
Stream codes are in input order: the leftmost bit is read first.

| Symbol | Byte | Bits | Stream code |
|---:|:---:|---:|:---|
| 0x00 |  | 11 | `00001001001` |
| 0x01 |  | 12 | `000001111111` |
| 0x02 |  | 12 | `000001111110` |
| 0x03 |  | 12 | `000001111101` |
| 0x04 |  | 12 | `000001111100` |
| 0x05 |  | 12 | `000001111011` |
| 0x06 |  | 12 | `000001111010` |
| 0x07 |  | 12 | `000001111001` |
| 0x08 |  | 12 | `000001111000` |
| 0x09 |  | 8 | `00011101` |
| 0x0A |  | 7 | `0100011` |
| 0x0B |  | 12 | `000001110111` |
| 0x0C |  | 12 | `000001110110` |
| 0x0D |  | 7 | `0100010` |
| 0x0E |  | 12 | `000001110101` |
| 0x0F |  | 12 | `000001110100` |
| 0x10 |  | 12 | `000001110011` |
| 0x11 |  | 12 | `000001110010` |
| 0x12 |  | 12 | `000001110001` |
| 0x13 |  | 12 | `000001110000` |
| 0x14 |  | 12 | `000001101111` |
| 0x15 |  | 12 | `000001101110` |
| 0x16 |  | 12 | `000001101101` |
| 0x17 |  | 12 | `000001101100` |
| 0x18 |  | 12 | `000001101011` |
| 0x19 |  | 12 | `000001101010` |
| 0x1A |  | 13 | `0000001001001` |
| 0x1B |  | 12 | `000001101001` |
| 0x1C |  | 12 | `000001101000` |
| 0x1D |  | 12 | `000001100111` |
| 0x1E |  | 12 | `000001100110` |
| 0x1F |  | 12 | `000001100101` |
| 0x20 | space | 4 | `1111` |
| 0x21 | `!` | 10 | `0000101001` |
| 0x22 | `"` | 8 | `00011100` |
| 0x23 | `#` | 12 | `000001100100` |
| 0x24 | `$` | 10 | `0000101000` |
| 0x25 | `%` | 12 | `000001100011` |
| 0x26 | `&` | 10 | `0000100111` |
| 0x27 | `'` | 8 | `00011011` |
| 0x28 | `(` | 7 | `0100001` |
| 0x29 | `)` | 7 | `0100000` |
| 0x2A | `*` | 8 | `00011010` |
| 0x2B | `+` | 9 | `000011011` |
| 0x2C | `,` | 7 | `0011111` |
| 0x2D | `-` | 6 | `100101` |
| 0x2E | `.` | 7 | `0011110` |
| 0x2F | `/` | 8 | `00011001` |
| 0x30 | `0` | 7 | `0011101` |
| 0x31 | `1` | 6 | `100100` |
| 0x32 | `2` | 7 | `0011100` |
| 0x33 | `3` | 7 | `0011011` |
| 0x34 | `4` | 7 | `0011010` |
| 0x35 | `5` | 7 | `0011001` |
| 0x36 | `6` | 8 | `00011000` |
| 0x37 | `7` | 7 | `0011000` |
| 0x38 | `8` | 7 | `0010111` |
| 0x39 | `9` | 8 | `00010111` |
| 0x3A | `:` | 8 | `00010110` |
| 0x3B | `;` | 12 | `000001100010` |
| 0x3C | `<` | 11 | `00001001000` |
| 0x3D | `=` | 7 | `0010110` |
| 0x3E | `>` | 9 | `000011010` |
| 0x3F | `?` | 11 | `00001000111` |
| 0x40 | `@` | 12 | `000001100001` |
| 0x41 | `A` | 6 | `100011` |
| 0x42 | `B` | 7 | `0010101` |
| 0x43 | `C` | 6 | `100010` |
| 0x44 | `D` | 6 | `100001` |
| 0x45 | `E` | 5 | `11101` |
| 0x46 | `F` | 7 | `0010100` |
| 0x47 | `G` | 8 | `00010101` |
| 0x48 | `H` | 8 | `00010100` |
| 0x49 | `I` | 6 | `100000` |
| 0x4A | `J` | 11 | `00001000110` |
| 0x4B | `K` | 9 | `000011001` |
| 0x4C | `L` | 6 | `011111` |
| 0x4D | `M` | 7 | `0010011` |
| 0x4E | `N` | 6 | `011110` |
| 0x4F | `O` | 6 | `011101` |
| 0x50 | `P` | 7 | `0010010` |
| 0x51 | `Q` | 11 | `00001000101` |
| 0x52 | `R` | 6 | `011100` |
| 0x53 | `S` | 6 | `011011` |
| 0x54 | `T` | 6 | `011010` |
| 0x55 | `U` | 7 | `0010001` |
| 0x56 | `V` | 9 | `000011000` |
| 0x57 | `W` | 8 | `00010011` |
| 0x58 | `X` | 9 | `000010111` |
| 0x59 | `Y` | 9 | `000010110` |
| 0x5A | `Z` | 11 | `00001000100` |
| 0x5B | `[` | 8 | `00010010` |
| 0x5C | `\` | 11 | `00001000011` |
| 0x5D | `]` | 9 | `000010101` |
| 0x5E | `^` | 12 | `000001100000` |
| 0x5F | `_` | 8 | `00010001` |
| 0x60 | `` ` `` | 12 | `000001011111` |
| 0x61 | `a` | 5 | `11100` |
| 0x62 | `b` | 6 | `011001` |
| 0x63 | `c` | 6 | `011000` |
| 0x64 | `d` | 6 | `010111` |
| 0x65 | `e` | 5 | `11011` |
| 0x66 | `f` | 6 | `010110` |
| 0x67 | `g` | 6 | `010101` |
| 0x68 | `h` | 6 | `010100` |
| 0x69 | `i` | 5 | `11010` |
| 0x6A | `j` | 11 | `00001000010` |
| 0x6B | `k` | 7 | `0010000` |
| 0x6C | `l` | 5 | `11001` |
| 0x6D | `m` | 6 | `010011` |
| 0x6E | `n` | 5 | `11000` |
| 0x6F | `o` | 5 | `10111` |
| 0x70 | `p` | 6 | `010010` |
| 0x71 | `q` | 10 | `0000100110` |
| 0x72 | `r` | 5 | `10110` |
| 0x73 | `s` | 5 | `10101` |
| 0x74 | `t` | 5 | `10100` |
| 0x75 | `u` | 5 | `10011` |
| 0x76 | `v` | 8 | `00010000` |
| 0x77 | `w` | 7 | `0001111` |
| 0x78 | `x` | 8 | `00001111` |
| 0x79 | `y` | 8 | `00001110` |
| 0x7A | `z` | 10 | `0000100101` |
| 0x7B | `{` | 11 | `00001000001` |
| 0x7C | `\|` | 11 | `00001000000` |
| 0x7D | `}` | 12 | `000001011110` |
| 0x7E | `~` | 12 | `000001011101` |
| 0x7F |  | 12 | `000001011100` |
| 0x80 |  | 13 | `0000001001000` |
| 0x81 |  | 13 | `0000001000111` |
| 0x82 |  | 13 | `0000001000110` |
| 0x83 |  | 13 | `0000001000101` |
| 0x84 |  | 13 | `0000001000100` |
| 0x85 |  | 13 | `0000001000011` |
| 0x86 |  | 13 | `0000001000010` |
| 0x87 |  | 13 | `0000001000001` |
| 0x88 |  | 13 | `0000001000000` |
| 0x89 |  | 13 | `0000000111111` |
| 0x8A |  | 13 | `0000000111110` |
| 0x8B |  | 13 | `0000000111101` |
| 0x8C |  | 13 | `0000000111100` |
| 0x8D |  | 13 | `0000000111011` |
| 0x8E |  | 13 | `0000000111010` |
| 0x8F |  | 13 | `0000000111001` |
| 0x90 |  | 13 | `0000000111000` |
| 0x91 |  | 13 | `0000000110111` |
| 0x92 |  | 13 | `0000000110110` |
| 0x93 |  | 13 | `0000000110101` |
| 0x94 |  | 13 | `0000000110100` |
| 0x95 |  | 13 | `0000000110011` |
| 0x96 |  | 13 | `0000000110010` |
| 0x97 |  | 13 | `0000000110001` |
| 0x98 |  | 13 | `0000000110000` |
| 0x99 |  | 13 | `0000000101111` |
| 0x9A |  | 13 | `0000000101110` |
| 0x9B |  | 13 | `0000000101101` |
| 0x9C |  | 13 | `0000000101100` |
| 0x9D |  | 13 | `0000000101011` |
| 0x9E |  | 13 | `0000000101010` |
| 0x9F |  | 13 | `0000000101001` |
| 0xA0 |  | 13 | `0000000101000` |
| 0xA1 |  | 13 | `0000000100111` |
| 0xA2 |  | 13 | `0000000100110` |
| 0xA3 |  | 13 | `0000000100101` |
| 0xA4 |  | 13 | `0000000100100` |
| 0xA5 |  | 13 | `0000000100011` |
| 0xA6 |  | 13 | `0000000100010` |
| 0xA7 |  | 13 | `0000000100001` |
| 0xA8 |  | 13 | `0000000100000` |
| 0xA9 |  | 13 | `0000000011111` |
| 0xAA |  | 13 | `0000000011110` |
| 0xAB |  | 13 | `0000000011101` |
| 0xAC |  | 13 | `0000000011100` |
| 0xAD |  | 13 | `0000000011011` |
| 0xAE |  | 13 | `0000000011010` |
| 0xAF |  | 13 | `0000000011001` |
| 0xB0 |  | 12 | `000001011011` |
| 0xB1 |  | 12 | `000001011010` |
| 0xB2 |  | 12 | `000001011001` |
| 0xB3 |  | 12 | `000001011000` |
| 0xB4 |  | 12 | `000001010111` |
| 0xB5 |  | 12 | `000001010110` |
| 0xB6 |  | 12 | `000001010101` |
| 0xB7 |  | 12 | `000001010100` |
| 0xB8 |  | 12 | `000001010011` |
| 0xB9 |  | 12 | `000001010010` |
| 0xBA |  | 12 | `000001010001` |
| 0xBB |  | 12 | `000001010000` |
| 0xBC |  | 12 | `000001001111` |
| 0xBD |  | 12 | `000001001110` |
| 0xBE |  | 12 | `000001001101` |
| 0xBF |  | 12 | `000001001100` |
| 0xC0 |  | 12 | `000001001011` |
| 0xC1 |  | 12 | `000001001010` |
| 0xC2 |  | 12 | `000001001001` |
| 0xC3 |  | 12 | `000001001000` |
| 0xC4 |  | 12 | `000001000111` |
| 0xC5 |  | 12 | `000001000110` |
| 0xC6 |  | 12 | `000001000101` |
| 0xC7 |  | 12 | `000001000100` |
| 0xC8 |  | 12 | `000001000011` |
| 0xC9 |  | 12 | `000001000010` |
| 0xCA |  | 12 | `000001000001` |
| 0xCB |  | 12 | `000001000000` |
| 0xCC |  | 12 | `000000111111` |
| 0xCD |  | 12 | `000000111110` |
| 0xCE |  | 12 | `000000111101` |
| 0xCF |  | 12 | `000000111100` |
| 0xD0 |  | 12 | `000000111011` |
| 0xD1 |  | 12 | `000000111010` |
| 0xD2 |  | 12 | `000000111001` |
| 0xD3 |  | 12 | `000000111000` |
| 0xD4 |  | 12 | `000000110111` |
| 0xD5 |  | 12 | `000000110110` |
| 0xD6 |  | 12 | `000000110101` |
| 0xD7 |  | 12 | `000000110100` |
| 0xD8 |  | 12 | `000000110011` |
| 0xD9 |  | 12 | `000000110010` |
| 0xDA |  | 12 | `000000110001` |
| 0xDB |  | 12 | `000000110000` |
| 0xDC |  | 12 | `000000101111` |
| 0xDD |  | 12 | `000000101110` |
| 0xDE |  | 12 | `000000101101` |
| 0xDF |  | 12 | `000000101100` |
| 0xE0 |  | 13 | `0000000011000` |
| 0xE1 |  | 12 | `000000101011` |
| 0xE2 |  | 13 | `0000000010111` |
| 0xE3 |  | 13 | `0000000010110` |
| 0xE4 |  | 13 | `0000000010101` |
| 0xE5 |  | 12 | `000000101010` |
| 0xE6 |  | 13 | `0000000010100` |
| 0xE7 |  | 13 | `0000000010011` |
| 0xE8 |  | 13 | `0000000010010` |
| 0xE9 |  | 12 | `000000101001` |
| 0xEA |  | 13 | `0000000010001` |
| 0xEB |  | 13 | `0000000010000` |
| 0xEC |  | 13 | `0000000001111` |
| 0xED |  | 13 | `0000000001110` |
| 0xEE |  | 12 | `000000101000` |
| 0xEF |  | 13 | `0000000001101` |
| 0xF0 |  | 13 | `0000000001100` |
| 0xF1 |  | 13 | `0000000001011` |
| 0xF2 |  | 12 | `000000100111` |
| 0xF3 |  | 12 | `000000100110` |
| 0xF4 |  | 12 | `000000100101` |
| 0xF5 |  | 13 | `0000000001010` |
| 0xF6 |  | 13 | `0000000001001` |
| 0xF7 |  | 13 | `0000000001000` |
| 0xF8 |  | 13 | `0000000000111` |
| 0xF9 |  | 13 | `0000000000110` |
| 0xFA |  | 13 | `0000000000101` |
| 0xFB |  | 13 | `0000000000100` |
| 0xFC |  | 13 | `0000000000011` |
| 0xFD |  | 13 | `0000000000010` |
| 0xFE |  | 13 | `0000000000001` |
| 0xFF |  | 13 | `0000000000000` |
