# Local toolchain contract schemas

Copied unchanged from finos/morphir. `tests/Morphir.Toolchain.Tests` validates the documents that `morphirup`
reads and writes against these schemas, and checks each file's SHA-256 against the table below. Do not edit these
files by hand; `.gitattributes` keeps their bytes exact. To adopt another family, copy its files from the commit that
publishes it and update this table.

Repository: https://github.com/finos/morphir

Commit: `7b8e6a287437634e67825582cc0b4af2a5dc16df` (finos/morphir#1216, which publishes local-toolchains
`0.1.0-preview.6`).

| Local file | Upstream path | SHA-256 |
| --- | --- | --- |
| `LICENSE` | `LICENSE` | `b40930bbcf80744c86c46a12bc9da056641d722716c378f5659b9e555ef833e1` |
| `NOTICE` | `NOTICE` | `02a20174dd6ff4d866cad7d04ce8d61503306f3266f3c03261418d5011805889` |
| `0.1.0-preview.6/bundle.schema.json` | `website/static/schemas/local-toolchains/0.1.0-preview.6/bundle.schema.json` | `0a056bac4d07ae0322f663ad53186f2a6d9a8888b66dcbf5ced90a308d135902` |
| `0.1.0-preview.6/generation.schema.json` | `website/static/schemas/local-toolchains/0.1.0-preview.6/generation.schema.json` | `5a6be0b8749ffbbea4d08032a2b662ae8f42f101f9dc975b632952c2c935e4f9` |
| `0.1.0-preview.6/result.schema.json` | `website/static/schemas/local-toolchains/0.1.0-preview.6/result.schema.json` | `fb30008f45a66cd407f81d5617c1053947a53a8797b84fdf7e36f2c2703668b9` |
| `references/toolchains/0.1.0-preview.1/receipt.schema.json` | `website/static/schemas/toolchains/0.1.0-preview.1/receipt.schema.json` | `935a0ccc903dfd6bdff097f3a37262779b19187a1be47a3d254e50eca8909e6a` |
| `references/extensions/0.1.0-preview.1/release.schema.json` | `website/static/schemas/extensions/0.1.0-preview.1/release.schema.json` | `e9be40a101ba745689bd7bf769f07ec19f1d19e48703538f0840ff5d4afcdd5a` |
| `references/extensions/0.1.0-preview.1/claims.schema.json` | `website/static/schemas/extensions/0.1.0-preview.1/claims.schema.json` | `9cc87748441e727c766a9a080f3160dbdb1b576e25f14455e199a0f47e07d6ff` |

The files below `references/` are the schemas whose `$defs` the bundle and generation schemas reference, from the
same commit. The tests register them, so no schema is fetched.
