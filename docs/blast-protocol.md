# Blast compressed stream format

This document specifies the Blast compressed stream format.
It is self-contained and covers everything needed to implement a conforming decoder and encoder.

## Contents

1. [Conventions](#conventions)
2. [Overview](#overview)
3. [Bit packing](#bit-packing)
4. [Stream header](#stream-header)
5. [Symbol stream](#symbol-stream)
6. [Literals](#literals)
7. [Copy lengths](#copy-lengths)
8. [Copy distances](#copy-distances)
9. [End of stream](#end-of-stream)
10. [Prefix code construction](#prefix-code-construction)
11. [Decoding algorithm](#decoding-algorithm)
12. [Decoder behaviour profiles](#decoder-behaviour-profiles)
13. [Error conditions](#error-conditions)
14. [Test vectors](#test-vectors)
15. [Encoder guidance](#encoder-guidance)
16. [Appendix A: ASCII literal codes](#appendix-a-ascii-literal-codes)
17. [Appendix B: Code length lists](#appendix-b-code-length-lists)

## Conventions

The key words MUST, MUST NOT, SHOULD, SHOULD NOT and MAY are used as defined in RFC 2119.

Byte values are written in hexadecimal, for example `0x41` or `41`.
Bit sequences are written in backticks in **transmission order**: the leftmost bit is read from the stream first.
`k` denotes the dictionary size code from the stream header.

## Overview

A Blast stream is an LZ77 stream that uses fixed prefix codes.
It contains a two-byte header followed by a bit stream of symbols.
Each symbol is one of:

- a **literal**: one uncompressed byte;
- a **copy**: a (length, distance) pair that repeats earlier output;
- the **end-of-stream** marker, encoded as a copy length of 519.

The stream has no length field, no checksum and no block structure.
It carries no information about the original data beyond the bytes themselves.
The format transmits no code tables: all codes are fixed and defined in this document.

| Property | Value |
|---|---|
| Header size | 2 bytes |
| Literal modes | Binary (fixed 8-bit) or ASCII (fixed prefix code) |
| Sliding window (dictionary) | 1024, 2048 or 4096 bytes |
| Copy length | 2–518 bytes (519 is reserved for end of stream) |
| Copy distance, length 2 | 1–256 bytes |
| Copy distance, length ≥ 3 | 1 to the dictionary size |
| Bit order | Least-significant bit first |
| Integrity check | None |

## Bit packing

Bits are packed into bytes least-significant bit (LSB) first.
The first bit of the bit stream is bit 0 of stream byte 2.
The ninth bit is bit 0 of stream byte 3, and so on.

The bit stream contains two kinds of field:

- **Plain integers**: literal bytes in binary mode, extra length bits and low distance bits.
  An `n`-bit integer is sent LSB first.
  The `i`th bit read (counting from 0) is bit `i` of the value.
- **Prefix codes**: ASCII literals, length codes and distance codes.
  Each code is a fixed bit sequence, given in transmission order in this document.
  A decoder reads bits one at a time until the bits read match exactly one code.

All three prefix code sets are complete: the Kraft sum of each equals exactly 1.
Every bit sequence therefore decodes to some symbol, and a decoder never meets an unassigned code.

After the last symbol, the final byte is padded with zero bits.

### Example

Stream byte `0x82` is `10000010` in conventional notation (bit 7 on the left).
Its bits in transmission order are `01000001`.

## Stream header

| Offset | Size | Field | Valid values |
|---|---|---|---|
| 0 | 1 byte | Literal mode | `0` = binary, `1` = ASCII |
| 1 | 1 byte | Dictionary size code `k` | `4`, `5` or `6` |
| 2 | — | Bit stream | Symbols, LSB first |

The dictionary size code sets the window size and the number of low distance bits:

| `k` | Dictionary size | Low distance bits (length ≥ 3) |
|---|---|---|
| 4 | 1024 bytes | 4 |
| 5 | 2048 bytes | 5 |
| 6 | 4096 bytes | 6 |

The dictionary size equals `64 << k`.
Equivalently, `k = log2(dictionary size) − 6`.

The literal mode affects literal coding only.
Lengths and distances are coded identically in both modes.

A decoder MUST reject a stream whose mode byte is not 0 or 1.
A decoder MUST reject a stream whose dictionary size code is not 4, 5 or 6.

## Symbol stream

Every symbol starts with a one-bit flag:

| Flag | Meaning | Following fields |
|---|---|---|
| `0` | Literal | Literal byte (mode dependent) |
| `1` | Copy | Length code, extra length bits, distance code, low distance bits |

Grammar:

```text
stream    = mode:u8  k:u8  symbol*  end  padding
symbol    = "0" literal
          | "1" length-code extra-bits distance-code distance-low
end       = "1" "0000000" "11111111"    ; length code 15, extra bits 255
literal   = u8                          ; binary mode, plain integer
          | ascii-code                  ; ASCII mode, prefix code
padding   = "0"*                        ; 0-7 bits, to the next byte boundary
```

## Literals

### Binary mode (mode 0)

A literal is the flag bit `0` followed by the byte value as an 8-bit plain integer.
Every literal costs 9 bits.

### ASCII mode (mode 1)

A literal is the flag bit `0` followed by a prefix code from the fixed ASCII table in [Appendix A](#appendix-a-ascii-literal-codes).
Codes are 4 to 13 bits long, so a literal costs 5 to 14 bits.
Short codes are assigned to bytes common in English text.
For example, space (`0x20`) is `1111` and `e` (`0x65`) is `11011`.
Bytes `0x80`–`0xFF` cost 12 or 13 bits, so ASCII mode compresses non-text data worse than binary mode.

## Copy lengths

A copy starts with the flag bit `1`, then a length code `i`, then `extra(i)` extra bits as a plain integer.

```text
length = base(i) + extra_value + 2
```

| Index `i` | Code | Extra bits | `base(i)` | Lengths |
|---|---|---|---|---|
| 0 | `101` | 0 | 0 | 2 |
| 1 | `11` | 0 | 1 | 3 |
| 2 | `100` | 0 | 2 | 4 |
| 3 | `011` | 0 | 3 | 5 |
| 4 | `0101` | 0 | 4 | 6 |
| 5 | `0100` | 0 | 5 | 7 |
| 6 | `0011` | 0 | 6 | 8 |
| 7 | `00101` | 0 | 7 | 9 |
| 8 | `00100` | 1 | 8 | 10–11 |
| 9 | `00011` | 2 | 10 | 12–15 |
| 10 | `00010` | 3 | 14 | 16–23 |
| 11 | `000011` | 4 | 22 | 24–39 |
| 12 | `000010` | 5 | 38 | 40–71 |
| 13 | `000001` | 6 | 70 | 72–135 |
| 14 | `0000001` | 7 | 134 | 136–263 |
| 15 | `0000000` | 8 | 262 | 264–519 |

Length 519 (index 15, extra value 255) is the [end-of-stream](#end-of-stream) marker and is never a copy.
The largest real copy length is therefore 518.

## Copy distances

The distance follows the length.
It is sent as a high part (a prefix code) followed by a low part (a plain integer).
The number of low bits depends on the copy length:

| Copy length | Low bits | Distance | Range |
|---|---|---|---|
| 2 | 2 | `((high << 2) \| low) + 1` | 1–256 |
| 3 or more | `k` | `((high << k) \| low) + 1` | 1 to `64 << k` |

The distance counts backwards from the current output position.
Distance 1 refers to the most recently output byte.
A decoded distance is never 0.

The high part takes one of 64 values:

| High | Code | High | Code | High | Code | High | Code |
|---|---|---|---|---|---|---|---|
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

### Overlapping copies

A distance smaller than the length is valid.
The copy proceeds one byte at a time, so bytes written early in a copy become sources later in the same copy.
A copy with distance 1 and length `n` repeats the previous byte `n` times, which gives run-length encoding.
A decoder MUST produce the same result as a byte-by-byte forward copy.
A block memory copy that assumes the regions do not overlap is incorrect.

### Distances before the start of output

A distance greater than the number of bytes output so far is invalid, and a conforming encoder MUST NOT produce one.
Decoders differ in how they handle it.
See [Decoder behaviour profiles](#decoder-behaviour-profiles).

After 4096 bytes have been output, every encodable distance is in range, because no distance exceeds 4096.
A decoder therefore only needs to check distances during the first 4096 bytes of output.

## End of stream

The stream ends with the copy flag, length index 15 and an extra value of 255, which together give length 519.
In transmission order this is the 16-bit sequence `1 0000000 11111111`.
No distance follows.
Zero bits then pad the stream to a byte boundary.

Bytes after the padded end-of-stream byte are not part of the stream.

Some producers omit the end-of-stream marker and stop at a byte boundary.
Such a stream is malformed.
See [Decoder behaviour profiles](#decoder-behaviour-profiles) for how decoders treat it.

## Prefix code construction

Each code set is a canonical Huffman code with every bit complemented.
A decoder can use the code tables above directly.
It can also rebuild them from the code lengths alone:

1. Sort the symbols by code length, ascending.
   Break ties by symbol index, ascending.
2. Assign canonical codes: the first symbol gets all zeros.
   Each following symbol gets the previous code plus 1.
   When the length increases, shift the code left to the new length first.
3. Complement every bit of every code.
4. Transmit each code most-significant bit first.
   This is the transmission order used in the tables.

For example, the copy length code lengths are `3 2 3 3 4 4 4 5 5 5 5 6 6 6 7 7`.
Index 1 is the only 2-bit code, so it gets canonical `00`, which complements to `11`.
Indexes 0, 2 and 3 get canonical `010`, `011` and `100`, which complement to `101`, `100` and `011`.

An equivalent decoding method reads code bits one at a time and complements each bit as it arrives.
It then decodes the result as an ordinary canonical Huffman code, most significant bit first.

[Appendix B](#appendix-b-code-length-lists) lists the code lengths for all three code sets.

## Decoding algorithm

`bits(n)` reads an `n`-bit plain integer, LSB first.
`decode(set)` reads one prefix code and returns its symbol index.

```text
mode = byte[0]                       ; MUST be 0 or 1
k    = byte[1]                       ; MUST be 4, 5 or 6
out  = []

loop:
    if bits(1) == 0:                           ; literal
        if mode == 0: out.append(bits(8))
        else:         out.append(decode(ASCII))
    else:                                      ; copy
        i      = decode(LENGTH)
        length = base[i] + bits(extra[i]) + 2
        if length == 519: stop                 ; end of stream
        high    = decode(DISTANCE)
        lowbits = (length == 2) ? 2 : k
        dist    = ((high << lowbits) | bits(lowbits)) + 1
        if dist > len(out): handle per profile
        repeat length times:
            out.append(out[len(out) - dist])
```

### Memory requirements

A decoder needs a history of at least 4096 bytes of output, whatever the dictionary size.
A circular buffer of 4096 bytes is sufficient.
A decoder that writes output in blocks must keep the most recent 4096 bytes available after each block is written.

### Table-driven decoding

Every length code and distance code is 8 bits or shorter.
A 256-entry table, indexed by the next 8 bits of the bit stream, resolves either code in one lookup.
Each entry holds the symbol index and the code length.
The decoder consumes only that many bits.

ASCII codes reach 13 bits.
A two-level table resolves them: the first level is indexed by 8 bits, and longer codes escape to a second-level table.

A table-driven decoder reads up to 8 bits beyond the current symbol.
Near the end of input those bits may not exist.
A decoder MUST NOT treat the absence of look-ahead bits as an error when the symbol itself is complete.

## Decoder behaviour profiles

Existing decoders agree on every well-formed stream longer than 4 bytes.
They differ on malformed streams and on very short streams.
This section defines two profiles that capture those differences.
An implementation SHOULD follow the strict profile unless it needs byte-for-byte compatibility with lenient decoders.

| Case | Strict profile | Lenient profile |
|---|---|---|
| Distance before the start of output | Reject the stream (distance too far back) | Treat history before the start of output as `0x00` bytes and continue |
| Input ends before the end-of-stream marker | Report an input error; output decoded so far has already been delivered | Report an error; output decoded so far has already been delivered, except that the final symbol MAY be lost (see below) |
| Stream of 4 bytes or fewer | Decode normally; `00 04 01 FF` decodes to empty output | Reject as bad data |
| First input block of 4 bytes or fewer | Decode normally | Reject as bad data, even if more input would follow |
| Bytes after the end-of-stream byte | Leave unconsumed and report them (count and position) to the caller | Discard |

### Lost final symbol

A lenient decoder refills its look-ahead before it commits a symbol.
When a stream has no end-of-stream marker, that refill fails after the last symbol is decoded.
The decoder then reports the error without emitting that last symbol.
Test vector V5 shows this: the strict profile delivers `ABCDEFGH`, and the lenient profile delivers `ABCDEFG`.

### Accepting streams without an end marker

Some producers emit streams that end cleanly at a symbol boundary, without an end-of-stream marker.
A decoder MAY offer an option to accept such a stream as complete.
With that option, input that runs out at a symbol boundary is the end of the stream, provided any remaining bits in the final byte are zero.
Input that runs out mid-symbol MUST still be reported as an error.

## Error conditions

A decoder MUST detect the following conditions.
The names are descriptive; numeric codes are implementation-defined.

| Condition | Cause |
|---|---|
| Invalid mode | Header byte 0 is not 0 or 1 |
| Invalid dictionary size | Header byte 1 is not 4, 5 or 6 |
| Distance too far back | A copy refers to history before the start of output (strict profile) |
| Input error | Input ends before the end-of-stream marker |
| Output error | The output sink refuses data |
| Bad data | Stream too short to be valid (lenient profile only) |

On any error, output already delivered to the caller remains delivered.
A decoder MUST NOT deliver output for a symbol it could not decode completely.

## Test vectors

All vectors are complete streams in hexadecimal.
"Strict" and "lenient" refer to the [decoder behaviour profiles](#decoder-behaviour-profiles).

| ID | Stream | Strict result | Lenient result |
|---|---|---|---|
| V1 | `00 04 01 FF` | Empty output | Bad data |
| V2 | `00 04 82 02 FE 01` | `A` | `A` |
| V3 | `00 04 82 04 E5 23 E0 1F` | `AAAAAAAAAA` (10 bytes) | Same |
| V4 | `00 04 82 24 25 8F 80 7F` | `AIAIAIAIAIAIA` (13 bytes) | Same |
| V5 | `00 04 82 08 19 42 A4 88 91 23 48` | `ABCDEFGH`, then input error | `ABCDEFG`, then error |
| V6 | `00 04 1F 02 FE 01` | Distance too far back, no output | `00 00 00`, success |
| V7 | `00 04 82 08 1D` | `AB`, then input error | `A`, then error |
| V8 | `02 04 82 02 FE 01` | Invalid mode | Invalid mode |
| V9 | `00 07 82 02 FE 01` | Invalid dictionary size | Invalid dictionary size |
| V10 | `01 04 14 DB 34 75 DF 57 C0 3F` | `hello hello` | Same |

### V3 breakdown

V3 holds 10 bytes of `A` in binary mode with a 1024-byte dictionary.
The bit stream, written per byte in transmission order, is:

```text
82       04       E5       23       E0       1F
01000001 00100000 10100111 11000100 00000111 11111000
```

| Bits | Field | Value |
|---|---|---|
| `0` | Flag | Literal |
| `10000010` | 8-bit literal | `0x41` (`A`) |
| `0` | Flag | Literal |
| `10000010` | 8-bit literal | `0x41` (`A`) |
| `1` | Flag | Copy |
| `0011` | Length code | Index 6, no extra bits, length 8 |
| `11` | Distance code | High 0 |
| `1000` | 4 low bits | 1, so distance 2 |
| `1` | Flag | Copy |
| `0000000` | Length code | Index 15 |
| `11111111` | 8 extra bits | 255, so length 519: end of stream |
| `000` | Padding | — |

The copy starts 2 bytes back and runs for 8 bytes, overlapping its own output.

### V4 breakdown

V4 holds `AIAIAIAIAIAIA`:

```text
82       24       25       8F       80       7F
01000001 00100100 10100100 11110001 00000001 11111110
```

| Bits | Field | Value |
|---|---|---|
| `0` `10000010` | Literal | `0x41` (`A`) |
| `0` `10010010` | Literal | `0x49` (`I`) |
| `1` | Flag | Copy |
| `00100` | Length code | Index 8, 1 extra bit |
| `1` | Extra bit | 1, so length 8 + 1 + 2 = 11 |
| `11` `1000` | Distance | High 0, low 1, so distance 2 |
| `1` `0000000` `11111111` | End of stream | Length 519 |
| `0` | Padding | — |

### V5–V7 construction

- **V5** is eight binary literals, `A` to `H`, with no end-of-stream marker.
  The 72 bits end exactly on a byte boundary.
- **V6** is a copy of length 3 at distance 1 (`1` `11` `11` `0000`) as the first symbol, followed by the end-of-stream marker.
- **V7** is literals `A` and `B`, then a copy flag and length code `11`, after which input ends mid-symbol.

## Encoder guidance

The format permits many valid encodings of the same input.
This section is non-normative, apart from the constraints listed first.

### Constraints

An encoder MUST:

- write a valid header;
- emit length-2 copies only at distances of 1 to 256;
- emit longer copies only at distances of 1 to `64 << k`;
- never refer to history before the start of output;
- emit copy lengths of 2 to 518 only;
- end with the end-of-stream marker and zero padding.

An encoder SHOULD write the end-of-stream marker even for empty input.
Empty input gives a 4-byte stream: the header followed by `01 FF`, for example `00 04 01 FF`.

### Mode selection

Use ASCII mode for English-like text and binary mode for everything else.
In tests, ASCII mode produced output about 8% smaller on plain prose and about 6% larger on HTML.
Each byte at `0x80` or above costs 4–5 more bits than in binary mode.
When size matters, compress in both modes and keep the smaller result.

### Match finding

A hash of each two-byte pair, chained to earlier positions with the same hash, gives good results.
A practical approach:

1. Process input in blocks of 4096 bytes.
   Keep the preceding `dictionary size` bytes as history, so matches cross block boundaries.
2. For each position, examine candidates from the hash chain within the dictionary window.
   Verify each candidate byte by byte, because the hash is not unique.
3. Keep the longest match.
   Among equal-length matches, prefer the most recent, which gives the shortest distance and the cheapest distance code.
4. Cap match length at 516 or 518 bytes.
   Clip matches that would run past the end of input.

### Match selection

These heuristics produce compact output:

1. Discard a length-2 match at a distance above 256.
   It cannot be encoded.
2. Emit matches of 8 bytes or more immediately.
3. For shorter matches, look one byte ahead.
   If the match at the next position is longer by 2 or more, emit a literal and take the later match.
   Do the same if it is longer by 1 and the current match's distance exceeds 128.
   Otherwise emit the current match.
4. Emit a literal when no usable match exists.

### Code cost

Each symbol's cost in bits, including the flag bit:

| Symbol | Cost |
|---|---|
| Binary literal | 9 |
| ASCII literal | 1 + code length (5–14) |
| Copy, length 2 | 1 + length code + distance code + 2 |
| Copy, length ≥ 3 | 1 + length code + extra bits + distance code + `k` |
| End of stream | 16 |

## Appendix A: ASCII literal codes

Codes are in transmission order.
On the wire each code follows a `0` flag bit.
SP = space, HT = horizontal tab, LF = line feed, CR = carriage return.

| Byte | Char | Bits | Code bits (transmission order) |
|---|---|---|---|
| 0x00 |  | 11 | `00001001001` |
| 0x01 |  | 12 | `000001111111` |
| 0x02 |  | 12 | `000001111110` |
| 0x03 |  | 12 | `000001111101` |
| 0x04 |  | 12 | `000001111100` |
| 0x05 |  | 12 | `000001111011` |
| 0x06 |  | 12 | `000001111010` |
| 0x07 |  | 12 | `000001111001` |
| 0x08 |  | 12 | `000001111000` |
| 0x09 | HT | 8 | `00011101` |
| 0x0A | LF | 7 | `0100011` |
| 0x0B |  | 12 | `000001110111` |
| 0x0C |  | 12 | `000001110110` |
| 0x0D | CR | 7 | `0100010` |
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
| 0x20 | SP | 4 | `1111` |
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

## Appendix B: Code length lists

These lists define each code set completely, using the construction in [Prefix code construction](#prefix-code-construction).

**Copy length codes** (16 symbols, indexes 0–15):

```text
3 2 3 3 4 4 4 5 5 5 5 6 6 6 7 7
```

**Distance high-part codes** (64 symbols, indexes 0–63):

```text
2 4 4 5 5 5 5 6 6 6 6 6 6 6 6 6 6 6 6 6 6 6 7 7 7 7 7 7 7 7 7 7
7 7 7 7 7 7 7 7 7 7 7 7 7 7 7 7 8 8 8 8 8 8 8 8 8 8 8 8 8 8 8 8
```

**ASCII literal codes** (256 symbols, by byte value), as `range:length`:

```text
00:11 01-08:12 09:8 0A:7 0B-0C:12 0D:7 0E-19:12 1A:13
1B-1F:12 20:4 21:10 22:8 23:12 24:10 25:12 26:10
27:8 28-29:7 2A:8 2B:9 2C:7 2D:6 2E:7 2F:8
30:7 31:6 32-35:7 36:8 37-38:7 39-3A:8 3B:12 3C:11
3D:7 3E:9 3F:11 40:12 41:6 42:7 43-44:6 45:5
46:7 47-48:8 49:6 4A:11 4B:9 4C:6 4D:7 4E-4F:6
50:7 51:11 52-54:6 55:7 56:9 57:8 58-59:9 5A:11
5B:8 5C:11 5D:9 5E:12 5F:8 60:12 61:5 62-64:6
65:5 66-68:6 69:5 6A:11 6B:7 6C:5 6D:6 6E-6F:5
70:6 71:10 72-75:5 76:8 77:7 78-79:8 7A:10 7B-7C:11
7D-7F:12 80-AF:13 B0-DF:12 E0:13 E1:12 E2-E4:13 E5:12 E6-E8:13
E9:12 EA-ED:13 EE:12 EF-F1:13 F2-F4:12 F5-FF:13
```
