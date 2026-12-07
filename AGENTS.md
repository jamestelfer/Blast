# AGENTS.md

C# decompressor for the PKWare DCL "implode" format (a port of Mark Adler's `blast.c`).
The library targets `netstandard2.0` (.NET Framework and older runtimes, compatible API only), `net8.0` (.NET 8 and 9) and `net10.0` (.NET 10 and later); `net8.0` and `net10.0` share the full modern API.
Tests run on the .NET 10 SDK, with `BlastTest` running on both the .NET 8 and .NET 10 runtimes.
Tool versions are pinned in `mise.toml`, and recipes live in the `justfile` (`just --list`).

## Rules

- Run builds and tests through `just` (`just test`), because the recipes use the pinned SDK and the same locked restore as CI.
- Keep `new BlastDecoder(input, output).Decompress()` and `BlastException` source- and binary-compatible, because existing consumers depend on them.
- Keep the `netstandard2.0` build limited to that compatible API, because it serves .NET Framework and older runtimes.
- Never throw or catch exceptions inside the decoder core, because only `Decompress()` throws, for compatibility, and exceptions cost throughput.
- Change lock files only deliberately, because `just restore` and CI run in locked mode and fail on drift.
- Add a `just` recipe for any new repeatable task, because agents and people should share one entry point.
- Treat `BlastTest/test-data/` as the oracle: never edit or regenerate a case to make a test pass, because every pair was verified against two independent decoders.
- Add corpus cases through `manifest.json`, not new test code, because tests are driven by the manifest.
- Never modify `real-world/datasus/STAC2401.dbc` or remove its `LICENSE`, because its licence requires unmodified redistribution with attribution.
- Write the encoder from `docs/blast-protocol.md` only, and never read existing encoder source (StormLib, BlastNative `implode.c`, PKWare), because it must remain a clean-room implementation.
- Never edit `docs/blast-protocol.md` to match the code, because it is the specification; update `docs/protocol.md` when decoder behaviour changes, because that file describes this decoder.
- Leave `Blast/reference-code/` unchanged, because it is the upstream reference the port is checked against.
- Compare decoder changes with the baseline benchmarks, because no build may regress in throughput.
- Deliver work as one PR per sub-issue of #29, because each sub-issue states what must be true when it is done.
- Write docs, comments and commit messages in British English with no first person, because that is the project voice.
