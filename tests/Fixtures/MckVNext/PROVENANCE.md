# MCK vNext parser contract fixtures

Hand-authored `.mck` contract fixtures exercising the Morphir Conformance Kit (MCK vNext) file grammar specified in `finos/morphir` (`0.1.0-preview.1`):

- `01-grouped-ir-cases.mck`: grouped `#!case` entries, `#!defaults` inheritance, `#!markdown` prose with blank lines and non-executable code fences, and optional `#!end` markers.
- `02-binary-and-exact.mck`: `--encoding hex`, `--no-eof-newline`, `--eol crlf`, `--ref`, exact trailing blank lines, and `--compare diagnostic`.
- `assets/sample.bin`: four-byte binary payload (`00 01 ff 42`) referenced via `--ref assets/sample.bin` by `02-binary-and-exact.mck`.
- `03-shebang-and-custom-end.mck`: Unix shebang line pass-through inside `#!in` payloads and custom `--end` terminators preserving literal `#!in`/`#!expect` lines.

`FixtureCatalog.MckVNext` in `tests/Morphir.TestSupport` serves these files by intent, and `FixtureOwnershipTests` in `tests/Morphir.Build.Tests` verifies each file's bytes on disk against its SHA-256 below. `.gitattributes` pins their exact bytes across checkouts.

| File | Intent | SHA-256 |
| --- | --- | --- |
| `01-grouped-ir-cases.mck` | grouped MCK vNext cases with defaults and markdown prose | `51311d9808522db21b6587b58396926d09b5155d63beae2feee1e0ada12ee193` |
| `02-binary-and-exact.mck` | MCK vNext hex, no-eof-newline, crlf, ref, and exact-bytes case | `70243a1d79a13d35b9d398b048008a97d9def02ce7d7b016056f8675c359acc2` |
| `assets/sample.bin` | four-byte external binary fixture referenced by 02-binary-and-exact.mck | `a2162351ac0decad9154b87151d5d9c7e1db55cec75914268e2a5b50ae6ea27d` |
| `03-shebang-and-custom-end.mck` | MCK vNext Unix shebang pass-through and custom --end terminator | `508abd212fac87fea696a37fa7f3efc5447f9bb2d3f688fcec11264f2a8112bf` |
