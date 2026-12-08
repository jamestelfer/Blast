# Changelog

## [2.0.1](https://github.com/jamestelfer/Blast/compare/v2.0.0...v2.0.1) (2026-12-08)


### Bug Fixes

* add net8.0 target to the Blast package ([#50](https://github.com/jamestelfer/Blast/issues/50)) ([906d17d](https://github.com/jamestelfer/Blast/commit/906d17d6c22b467dbbe199cf596e60e922a1619f))


### Performance Improvements

* speed up decompression on net10.0 and netstandard2.0 ([#52](https://github.com/jamestelfer/Blast/issues/52)) ([772ba09](https://github.com/jamestelfer/Blast/commit/772ba0924818da28dabd02643fe050d7b87c0ef8))
* speed up the encoder with byte-identical output ([#53](https://github.com/jamestelfer/Blast/issues/53)) ([015b99e](https://github.com/jamestelfer/Blast/commit/015b99e957c7b53fcfe0b5db73eb76afce665892))

## [2.0.0](https://github.com/jamestelfer/Blast/compare/v1.0.0...v2.0.0) (2026-12-07)


### Features

* add async, stream and in-memory APIs for net10.0 ([#38](https://github.com/jamestelfer/Blast/issues/38)) ([91bbf41](https://github.com/jamestelfer/Blast/commit/91bbf41d197d6a5098abdfa239fd3e232418836d))
* add clean-room PKWare DCL implode encoder for net10.0 ([#40](https://github.com/jamestelfer/Blast/issues/40)) ([af7e055](https://github.com/jamestelfer/Blast/commit/af7e055354a620c6c43968b4340e8a002cd72411))
* decode DATASUS .dbc files directly to .dbf on net10.0 ([#39](https://github.com/jamestelfer/Blast/issues/39)) ([b068f97](https://github.com/jamestelfer/Blast/commit/b068f97a8a601e179031d52b993c9bc14816905a))


### Performance Improvements

* replace decoder internals with resumable, status-based core ([#37](https://github.com/jamestelfer/Blast/issues/37)) ([3fde7c9](https://github.com/jamestelfer/Blast/commit/3fde7c9b43c32fc85cb8d3fd90bf2ac0b4b40514))

## 1.0.0 (2026-12-07)


### Features

* initial NuGet package release (`Blast`) implementing Mark Adler's `blast.c` PKWare DCL implode decompressor in C# with concatenated multi-stream support
* build Blast for netstandard2.0 and net10.0 ([#36](https://github.com/jamestelfer/Blast/issues/36)) ([ec47ee7](https://github.com/jamestelfer/Blast/commit/ec47ee7d0e3b7012194ddfe0dad06d77454e9d70))
* publish `Blast` to NuGet with SourceLink, `.snupkg` symbols, and SLSA build provenance attestations ([#42](https://github.com/jamestelfer/Blast/issues/42)) ([106470b](https://github.com/jamestelfer/Blast/commit/106470b8040f0d738c1b9c5ac16232cfa1758c10))


### Bug Fixes

* accept streams that end cleanly without an end-of-stream marker ([#31](https://github.com/jamestelfer/Blast/issues/31)) ([f982aec](https://github.com/jamestelfer/Blast/commit/f982aecd84b5f7dcdf6f6d9d98e49e6eef854d21))
* discard padding bits between concatenated streams in `FlushBits` ([#17](https://github.com/jamestelfer/Blast/issues/17)) ([d9d025e](https://github.com/jamestelfer/Blast/commit/d9d025e514980310d826b6719cef78e97a011d9b))
* fix output buffer move when insufficient space remained in the sliding window ([60af3ce](https://github.com/jamestelfer/Blast/commit/60af3ce466532aa4d1ac13f87850ffd4059d39a4))


### API & Documentation

* limit public API to `BlastDecoder` and `BlastException` under namespace `Blast` ([#34](https://github.com/jamestelfer/Blast/issues/34)) ([d92e13e](https://github.com/jamestelfer/Blast/commit/d92e13ec9a36ce7280da1e693843899deef96fd7))
* add verified regression corpus (including real-world DATASUS `.dbc` data) and wire full corpus into the test suite ([#18](https://github.com/jamestelfer/Blast/issues/18), [#30](https://github.com/jamestelfer/Blast/issues/30)) ([46e7705](https://github.com/jamestelfer/Blast/commit/46e7705cd7d86552c29397a05529dfac5acae6e9))
* add clean-room Blast wire format specification, decoder protocol documentation, and baseline decompression benchmarks ([#33](https://github.com/jamestelfer/Blast/issues/33)) ([9595b99](https://github.com/jamestelfer/Blast/commit/9595b9957e6fe1964c47a4def0c52ccfc926197d), [3c5730a](https://github.com/jamestelfer/Blast/commit/3c5730a6d469fc99bf1b48628a646324c9d57eee))
