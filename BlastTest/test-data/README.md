# Blast regression corpus

This directory holds pairs of original files and their PKWare DCL "implode" compressed forms.
It also holds malformed streams with the error each one must raise.

The corpus serves two purposes:

1. **Decoder tests.** Decompress each `.blast` file and compare the result with the original.
2. **Round-trip tests** for a future clean-room implode encoder.
   Compress each original, decompress it, and compare with the original.
   The encoder's compressed bytes do not need to match the files here.

The format is specified in [`docs/protocol.md`](../../docs/protocol.md).

## Clean-room boundary

The corpus was generated outside this repository.
Only the resulting data files and this prose description are committed.
No encoder source, encoder wrapper or generator script is part of this repository.
Every generation step below is described in enough detail to reproduce it by hand.

## Layout

| Path | Contents |
|---|---|
| `manifest.json` | One entry per test case. |
| `generated/` | Synthetic originals, each compressed in all six variants. |
| `edge/` | Boundary cases: empty input, one byte, long runs, maximum distances, multiple streams. |
| `errors/` | Malformed streams. Each has an expected error instead of an expected output. |
| `real-world/` | Real-world compressed files (`test.log`, folded in from the legacy test suite) and `datasus/` (one unmodified DATASUS `.dbc` file, its expected output and a `LICENSE` notice). |
| `.gitattributes` | `* -text`, so Git never normalises line endings in these files. |

Compressed files are named `<original>.<mode>-<dictionary size>.blast`.
For example, `generated/lorem-medium.txt.ascii-2048.blast` is `generated/lorem-medium.txt` compressed with ASCII literals and a 2048-byte dictionary.
Multi-stream files use `mixed` in place of the variant.
A hand-built alternative to an encoder-produced file carries an extra suffix, such as `.len518`.

Real-world files keep their original name, and the `.blast` name is built from it.
They are not covered by the repository's Apache-2.0 licence.
See [Real-world files](#real-world-files).

## Manifest

`manifest.json` is an array with one object per case.
Paths are relative to this directory.

| Field | Meaning |
|---|---|
| `id` | Unique case name. |
| `compressed` | Path to the compressed input. |
| `container` | Optional. Absent means `compressed` is a bare stream. `"dbc"` means a DATASUS `.dbc` file: the consumer strips the DBF header and CRC first (see [DATASUS](#extraction)). |
| `expected` | Path to the expected decompressed output, or `null` for an error case. |
| `expectedLength` | Optional. When present, only the first `expectedLength` bytes of `expected` are compared. |
| `expectedError` | The expected `BlastException` message, or `null`. Messages are the constants in `Blast/BlastException.cs`. |
| `mode` | `"binary"` (header byte 0 = 0), `"ascii"` (header byte 0 = 1), or `"mixed"` for multi-stream files. |
| `dictionarySize` | 1024, 2048 or 4096 (header byte 1 = 4, 5 or 6), or `"mixed"`. For error cases it describes the stream before corruption. |
| `streams` | Number of concatenated streams. |
| `source` | `"generated"`, `"edge"`, `"error"`, `"datasus"` or `"legacy"`. |
| `notes` | What the case covers and how it was built. |

The variants map to header bytes as follows.

| Variant | Header byte 0 | Header byte 1 |
|---|---:|---:|
| `binary-1024` | `00` | `04` |
| `binary-2048` | `00` | `05` |
| `binary-4096` | `00` | `06` |
| `ascii-1024` | `01` | `04` |
| `ascii-2048` | `01` | `05` |
| `ascii-4096` | `01` | `06` |

## Encoder

Encoder-produced streams come from `implode.c` in Ladislav Zezula's StormLib (version 1.01, 2003–2010).
StormLib is distributed under the MIT licence.
The copy used is `native/implode.c` in the BlastNative project, unmodified.

The BlastNative command-line runner has known defects.
A corrected copy of the runner was used, built outside both repositories.
The corrections are:

1. **Work buffer size.**
   The original runner allocates the decompression work buffer size for both directions.
   The compression work structure is larger.
   The corrected runner allocates the compression structure size for compression and the decompression structure size for decompression.
   Both buffers are zero-filled.
2. **Input reading.**
   The original read callback requests one byte fewer than `implode()` asks for.
   When `implode()` then asks for the final byte of a block, the callback returns zero, which `implode()` treats as end of input.
   Everything after the first 4095 bytes is silently dropped.
   The corrected callback reads until the requested count is satisfied or the input ends.
   It returns zero only at true end of input.
3. **Options.**
   The original runner hard-codes binary literals and a 1024-byte dictionary.
   The corrected runner takes the literal mode (`CMP_BINARY` or `CMP_ASCII`) and the dictionary size (1024, 2048 or 4096) as arguments.

### Encoder limits

This encoder never emits a copy longer than 516 bytes.
It never emits a copy at a distance equal to the dictionary size; its maximum distance is the dictionary size minus one.
The format allows lengths up to 518 and distances up to the dictionary size.
Cases that need those limits are hand-built, as described below.

## Generated files

All pseudo-random data comes from Python 3's standard `random.Random`, a Mersenne Twister, constructed with an integer seed.
The corpus was generated with Python 3.11.2.
`randint(a, b)` is inclusive at both ends.
`randbytes(n)` returns `n` bytes.
Each file uses its own generator instance.

### `lorem-medium.txt` and `lorem-large.txt`

| File | Seed | Target size | Actual size |
|---|---:|---:|---:|
| `lorem-medium.txt` | 1001 | 65,536 | 65,651 |
| `lorem-large.txt` | 1002 | 1,048,576 | 1,048,928 |

The vocabulary is these 62 words, in this order:
lorem, ipsum, dolor, sit, amet, consectetur, adipiscing, elit, sed, do, eiusmod, tempor, incididunt, ut, labore, et, dolore, magna, aliqua, enim, ad, minim, veniam, quis, nostrud, exercitation, ullamco, laboris, nisi, aliquip, ex, ea, commodo, consequat, duis, aute, irure, in, reprehenderit, voluptate, velit, esse, cillum, fugiat, nulla, pariatur, excepteur, sint, occaecat, cupidatat, non, proident, sunt, culpa, qui, officia, deserunt, mollit, anim, id, est, laborum.

Each paragraph is built with these generator calls, in this order:

1. Draw the sentence count with `randint(3, 8)`.
2. For each sentence, draw the word count with `randint(5, 18)`.
   Then draw each word with `choice(vocabulary)`.
   Then, for each word except the last, call `random()`; a value below 0.1 appends a comma to that word.
   Capitalise the first letter of the first word.
   Join the words with single spaces and append a full stop.
3. Join the sentences with single spaces.
4. Wrap the paragraph greedily at 72 columns, breaking only at spaces, as Python's `textwrap.fill(width=72)` does.
   Terminate each line with LF.

Paragraphs are separated by one empty line.
Generation stops after the first whole paragraph that brings the file to at least the target size.
The file ends with a single LF.
The text is pure ASCII.

### `random-64k.bin`

The output of `randbytes(65536)` from a generator seeded with 1003.

### `mixed-256k.bin`

A generator seeded with 1004 builds segments in a repeating cycle of four kinds:

1. **Zeros:** `randint(1, 2000)` zero bytes.
2. **Pattern:** a pattern of `randbytes(randint(2, 16))`, then a length `randint(100, 4000)`.
   The pattern repeats until it fills exactly that length.
3. **Random:** `randbytes(randint(50, 3000))`.
4. **Copy:** a length `n = randint(3, 600)`, then a distance `d = randint(1, min(current size, 8192))`.
   Append `n` bytes one at a time, each equal to the byte `d` positions before the end of the output so far.

The cycle repeats until the output reaches at least 262,144 bytes.
The output is then truncated to exactly 262,144 bytes.
Copy distances up to 8192 exceed every dictionary size, so some copied blocks are out of the encoder's reach.

Each generated original is compressed in all six variants.

## Edge cases

| Case | Original | Variants | Construction |
|---|---|---|---|
| `empty` | `edge/empty.bin`, 0 bytes | all six | Encoder. Each stream is the header and the end marker, 4 bytes in total. |
| `single-byte` | `edge/single-byte.bin`, `A` (0x41) | all six | Encoder. Covers both literal codings under every header. |
| `run-100k` | `edge/run-100k.bin`, 100,000 × `A` | binary-4096 | Encoder. Two literals, then 516-byte copies, mostly at distance 4095. |
| `run-100k.len518` | `edge/run-100k.bin` | binary-4096 | Hand-built. One literal, 193 copies of length 518 at distance 1, one copy of length 25 at distance 1, end marker. |
| `max-distance-<n>` | `edge/max-distance-<n>.bin` | binary-`<n>` | Hand-built. `n` binary literals, then one 64-byte copy at distance exactly `n`, end marker. |
| `multi-stream` | `edge/multi-stream.bin` | mixed | Encoder. Three streams concatenated. |
| `multi-stream-nonzero-padding` | `edge/multi-stream.bin` | mixed | As `multi-stream`, with all padding bits set to 1. |

### `max-distance-<n>`

For `n` = 1024, 2048 and 4096, a generator seeded with 1010, 1011 and 1012 respectively produces a 64-byte block with `randbytes(64)`.
The same generator then produces `randbytes(n - 64)` of filler.
The original is the block, the filler, then the block again.
The second copy of the block starts exactly `n` bytes after the first.

The encoder cannot produce a copy at distance `n` (see [Encoder limits](#encoder-limits)).
The compressed stream is therefore hand-built from the bit-level rules in `docs/protocol.md`.
It encodes the first `n` bytes as binary literals, then a length-64 copy at distance `n`, then the end marker.

### `multi-stream`

The expected output is the three originals concatenated, 14,001 bytes in total.

| Stream | Variant | Content | Padding bits |
|---:|---|---|---:|
| 1 | ascii-1024 | First 5,001 bytes of `generated/lorem-medium.txt` | 1 |
| 2 | binary-4096 | `randbytes(3000)` from a generator seeded with 1020 | 7 |
| 3 | binary-2048 | First 6,000 bytes of `generated/mixed-256k.bin` | 6 |

Each content length was the smallest at or above a starting length (5,000, 3,000 and 6,000) whose stream ends with at least one padding bit.
This guarantees that the non-zero padding variant changes every stream.

For `multi-stream-nonzero-padding`, the padding bit count of each stream was taken from a decoder.
The `blast.c` decoder was instrumented to report the unused bit count left after each end marker.
The count agrees with the number of zero bits above the highest set bit of each stream's final byte.
Those bits were then set to 1.

## Error cases

The header and truncation cases derive from one base stream.
The base stream is the first 2,000 bytes of `generated/lorem-medium.txt`, compressed as binary-4096 by the encoder.
It is 830 bytes long, and its end marker starts exactly at byte 828.

| Case | Construction | Expected result |
|---|---|---|
| `bad-literal-flag` | Base stream with header byte 0 set to `0x02`. | Error: Literal flag not zero or one |
| `bad-dictionary-size-3` | Base stream with header byte 1 set to `0x03`. | Error: Dictionary size not in 4..6 |
| `bad-dictionary-size-7` | Base stream with header byte 1 set to `0x07`. | Error: Dictionary size not in 4..6 |
| `distance-too-far` | Hand-built: header `00 06`, then a length-3 copy at distance 1 as the first token, then the end marker. Bytes: `00 06 1F 08 F8 07`. | Error: Distance is too far back |
| `truncated-mid-token` | Base stream cut to its first 416 bytes. The cut falls 5 bits into a length-2 copy token that starts at bit 3323. | Error: Ran out of input before completing decompression |
| `no-end-marker` | Base stream with its last two bytes (`01 FF`, the end marker) removed. The input ends cleanly between tokens. | Success: first 2,000 bytes of `generated/lorem-medium.txt` |

Note on `no-end-marker`: the file lives in `errors/` because the format specifies an end-of-stream marker and strict reference decoders (Decoders 1 and 2) reject it with an input error.
`BlastDecoder` accepts a stream that ends cleanly at a symbol boundary with only zero bits remaining, so the manifest expects success and compares the decoded bytes against the 2,000-byte prefix of `generated/lorem-medium.txt` from which the base stream was compressed.
Decoder 2 (`blast.c`) emits those exact 2,000 bytes before reporting its input error.

## Real-world files

### DATASUS: `STAC2401.dbc`

`real-world/datasus/` holds one file published by the Brazilian Ministry of Health (Ministério da Saúde / DATASUS).
It is the CNES (Cadastro Nacional de Estabelecimentos de Saúde) "ST" file for Acre, competência January 2024.
Each row describes a health establishment, not a person.

| Property | Value |
|---|---|
| URL | `ftp://ftp.datasus.gov.br/dissemin/publicos/CNES/200508_/Dados/ST/STAC2401.dbc` |
| Retrieved | 2026-12-06 (UTC) |
| Server `Last-Modified` | 2024-02-15 17:25:15 GMT |
| Size | 62,096 bytes |
| SHA-256 | `b411030223ac367e16a024b0e0233c6d8a80f877a7b493d746cd3a46c82b42ab` |

| File | Contents |
|---|---|
| `STAC2401.dbc` | The downloaded file, byte for byte. Tests decompress its embedded stream directly. |
| `STAC2401.dbf-body.bin` | The expected output: the decompressed DBF body, 685,627 bytes. |
| `LICENSE` | Attribution and licence notice. |

#### Extraction

A `.dbc` file is a DBF header, then a 4-byte CRC, then one DCL implode stream.
The stream offset follows `src/dbc2dbf.c` in [danicat/read.dbc](https://github.com/danicat/read.dbc), at commit [`c3cf21f`](https://github.com/danicat/read.dbc/blob/c3cf21f9cdf6222a21cca74e11d8ab730320e042/src/dbc2dbf.c):

- Lines 77 and 110–128 read a little-endian 16-bit header length `H` from bytes 8–9.
- Lines 133–151 copy the first `H` bytes to the output unchanged.
- Lines 78 and 162–163 seek to `H + 4`, skipping the CRC, and pass the rest of the file to `blast()`.

For `STAC2401.dbc`, `H` is 6,689, so the stream starts at byte 6,693.
The stream is every byte from that offset to the end of the `.dbc`, 55,403 bytes.
Its header is `00 06`: binary literals, 4096-byte dictionary.
No separate copy of the stream is stored.
Tests read `H` from the `.dbc` header and decompress from `H + 4`.

`STAC2401.dbf-body.bin` is the stream's decompressed output only.
It excludes the DBF header that `dbc2dbf` copies in front of it.
To rebuild the full `.dbf`, prepend the first 6,689 bytes of `STAC2401.dbc`.

#### Acceptance

The expected output was accepted only because Decoders 1 and 2 both succeeded and produced identical bytes (`cmp`).
Decoder 2 reported one stream, ending at byte 55,403, the end of the file, with 4 padding bits.
There are no trailing bytes after the end marker.

The rebuilt `.dbf` is structurally consistent:

- The DBF header declares 1,374 records of 499 bytes and 208 field descriptors.
- The field lengths plus the deletion flag sum to 499.
- Header (6,689) plus records (1,374 × 499 = 685,626) plus a final `0x1A` end-of-file byte gives 692,316 bytes, the rebuilt size.
- Every record starts with a space, the "not deleted" flag.

The header's descriptor terminator byte is `0x00`, not the usual `0x0D`.
This is how DATASUS wrote the file; it does not affect the stream.

#### Licence

The Ministry's OpenDataSUS and dados.gov.br pages list CNES data as "Creative Commons Atribuição" (CC BY, version unstated).
Decreto nº 8.777/2016, art. 4, makes published federal open data free to use, with credit to the source as the only condition.
The `.dbc` is redistributed unmodified.
The `.blast` and `.bin` files are mechanical derivatives used only for testing.
Credit goes to Ministério da Saúde / DATASUS, and no endorsement by either is implied.
These files are not covered by the repository's Apache-2.0 licence.
The full notice and its sources are in [`real-world/datasus/LICENSE`](real-world/datasus/LICENSE).

Two caveats apply:

- The CC BY label appears on the CSV and API versions of CNES on the portal, not on the FTP `.dbc` files.
  Applying it to the `.dbc` is an inference, not a stated licence.
- The portal labels were quoted from search-engine snippets, because the pages blocked automated loading.

### Legacy test file: `test.log`

`real-world/test.log` and `real-world/test.log.blast` were folded in from the earlier `BlastTest/test-files/` suite.
The original is a 6,932-byte Windows log file with CRLF line endings, compressed as `binary-1024`.
Both Mark Adler's `blast.c` and `BlastDecoder` produce the exact original bytes.

## Verification

The 50 generated, edge, error and DATASUS cases were checked with three independent decoders; `real-world/test.log` was checked with Decoders 2 and 3.

- **Decoder 1:** `explode.c` from StormLib, through the corrected runner.
- **Decoder 2:** Mark Adler's `blast.c` 1.1 (`Blast/reference-code/blast.c`), through a harness that feeds input one byte at a time.
  The harness restarts the decoder at the next byte after each end marker, so it decodes concatenated streams.
- **Decoder 3:** the C# `BlastDecoder` on `master`, through a console application.

The checks were:

1. Decoders 1 and 2 decode each `.blast` file to exactly the expected bytes.
   For malformed streams (including `no-end-marker`, which strict decoders reject), both fail; for `no-end-marker`, Decoder 2 emits the exact 2,000-byte prefix of `generated/lorem-medium.txt` before reporting error 2.
2. The two header bytes of every stream match the intended variant.
   For multi-stream files, each header is read at the stream offsets reported by Decoder 2.
3. Decoder 3 produces exactly the expected bytes, or raises a `BlastException` with exactly the expected message.

All 51 cases pass checks 2 and 3, and all 50 generated, edge, error and DATASUS cases pass check 1, with these exceptions in Decoder 1:

- `explode()` rejects any input of 4 bytes or fewer with `CMP_BAD_DATA` before decoding.
  The `empty` streams are exactly 4 bytes.
  They were verified with Decoder 1 by appending 4 zero bytes, which follow the end marker and are never read as tokens.
- `explode()` does not check distances against the output so far.
  For `distance-too-far` it succeeds and emits three `0x00` bytes from its zero-filled history.
  Decoders 2 and 3 reject the stream as expected.
- `explode()` handles one stream per call.
  Multi-stream files were checked with Decoder 1 one stream at a time, split at the offsets reported by Decoder 2.

## Original checksums

| File | Bytes | SHA-256 |
|---|---:|---|
| `generated/lorem-medium.txt` | 65,651 | `51c3aca122270087f58eca3daa1ea3e101cc76b6d0e9a293dada5483b90be35e` |
| `generated/lorem-large.txt` | 1,048,928 | `48854598f4099c909758fe8d2adde697b4833df42d9138cf211fc5cd227fe1a7` |
| `generated/random-64k.bin` | 65,536 | `aa3019a6a8e779a939bb17dc47f8ac3bdb6da4dad7ad95a26eff9a6487d431cd` |
| `generated/mixed-256k.bin` | 262,144 | `54cb64363a35980b52fd2707fb87da777023c1562e6e55be13655ebd686f53b3` |
| `edge/empty.bin` | 0 | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| `edge/single-byte.bin` | 1 | `559aead08264d5795d3909718cdd05abd49572e84fe55590eef31a88a08fdffd` |
| `edge/run-100k.bin` | 100,000 | `e6631225e83d23bf67657e85109ad5deb3570e1405d7aaa23a2485ae8582c143` |
| `edge/max-distance-1024.bin` | 1,088 | `f3b1f0c2d6667e32259bc16e8c1d68df6193553bc838ce17c2f954e0f685568e` |
| `edge/max-distance-2048.bin` | 2,112 | `04533b9d667ecec1c6777d69f020984b295562ea9a72af807037d8de8b135a73` |
| `edge/max-distance-4096.bin` | 4,160 | `f1cd34eb11fbdecf718ec9bd56a52797f28f937a83e947e9829e6045988dcdc6` |
| `edge/multi-stream.bin` | 14,001 | `8c96afcc80eccf69b090b0edf311d18df159d42489fc391f38a0f1bee0030e56` |
| `real-world/datasus/STAC2401.dbc` | 62,096 | `b411030223ac367e16a024b0e0233c6d8a80f877a7b493d746cd3a46c82b42ab` |
| `real-world/datasus/STAC2401.dbf-body.bin` | 685,627 | `f7f38c4c6889b0d781859466fab63880ecc198c297f5b03d31ac3bf90388b912` |
| `real-world/test.log` | 6,932 | `3e666321bc3f1640102b8e2fe7c7dc552d5cc3b09494d8142567406d92081f10` |
