# MCK vNext .NET Runner (`0.1.0-preview.1`)

`Morphir.Conformance` and `Morphir.Mck` implement the `.NET` runner side of the MCK vNext architecture (`finos/morphir` OpenSpec `add-mck-vnext`, companion PR `finos/morphir#1208`). Existing `wasm-host` and `bounded-generation` commands remain unchanged.

## Commands

All MCK vNext commands follow the exit-code and stream contract:

- **`stdout`**: command output only (JSON or path/summary)
- **`stderr`**: diagnostics and progress messages
- **Exit codes**: `0` = qualified success (or valid `check`/`prepare`/`render`), `1` = validation, verification, or runtime failure, `2` = CLI usage error (writes no report)

### `morphir mck check <path>`

Validates `.mck` files, UTF-8 encoding (no BOM), closed `#!` directives, TOML `#!defaults`/`#!meta` blocks, globally unique case IDs, capability vocabulary membership, confined `--ref` fixtures, and `--compare` modes offline without executing any target.

```bash
morphir-mck check spec/mck/vnext/ir/values.mck [--vocab spec/mck/capabilities.toml] [--json]
```

### `morphir mck prepare`

Materializes cases matching an explicit `--claims` file (`claims.toml` with exact `#:schema` or `claims.json` with `$schema` first) into raw input files under `<out>/in/<caseId>/...` plus a path-only `<out>/index.json` (`0.1.0-preview.1`). All `#!expect` blocks and expected fixture paths are stripped. Exits `1` if zero cases match.

```bash
morphir-mck prepare --kit spec/mck/vnext/ir --claims claims.toml --out .mck-work
```

### `morphir mck verify`

Independently reloads the kit, verifies the SHA-256 kit digest (covering `.mck` files, `--ref` fixtures, and `drivers/*.js`), validates `observations.json`, checks complete required-case inventory, rejects any `actual/` path traversal before reading files, grades observations with built-in comparators (`exact`, `json`, `ir-semantic`, `ion`, `diagnostic`), computes per-capability rollups, and writes `report.json` atomically.

```bash
morphir-mck verify --kit spec/mck/vnext/ir --work .mck-work --report report.json [--check-underclaims]
```

### `morphir mck run`

Supports two explicit execution modes (at least one of `--target`, `--wasm`, or `--exec` is required; missing target exits `2` without writing a report):

1. **Embedded JS Driver (`--target` or `--wasm`)**: Runs kit-owned driver scripts (`driver = "..."` or `#!script`) inside the sandboxed Jint engine against an explicit executable or WASM module, then verifies observations independently. For MEP kits without `--claims`, claims are deterministically projected from `morphir.extension.describe`. Process-based suites never initialize `WasmEngine`.
   ```bash
   morphir-mck run --kit spec/mck/vnext/runtime --claim runtime.cli.compile-json --target /abs/path/to/morphir --out .mck-work --report report.json
   morphir-mck run --kit spec/mck/vnext/mep --target /abs/path/to/extension --out .mck-work --report report.json
   ```
2. **Inverted-Control Convenience Wrapper (`--exec`)**: Chains `prepare` → external binding command (`MCK_WORK_DIR` set) → `verify`.
   ```bash
   morphir-mck run --kit spec/mck/vnext/ir --claims claims.toml --out .mck-work --exec "cargo test --test mck" --report report.json
   ```

### `morphir mck render <path> --output <file.html>`

Renders a `.mck` file or kit directory to one standalone, offline HTML document using `Markdig` (`.DisableHtml()`), strict HTML escaping, inline light/dark CSS, payload modifier badges, and a capability cross-reference index. Pass `--report report.json` to overlay capability rollups, case verdicts, diagnostics, and inline diffs (exits `0` on valid failing reports; exits `1` on kit-digest mismatch without writing output; refuses to overwrite any input file or the JSON report).

```bash
morphir-mck render spec/mck/vnext/ir/values.mck --output spec.html
morphir-mck render spec/mck/vnext/ir --report report.json --output report.html
```

## Inverted-Control Binding Integration Pattern (~25 Lines)

Library bindings integrate without running an RPC daemon:

1. Run `morphir-mck prepare --kit <dir> --claims claims.toml --out .mck-work`.
2. In the language's native test runner (`dotnet test`, `cargo test`, `pytest`, `bun test`), loop over `.mck-work/index.json`:
   - Read raw bytes from `.mck-work/<input.materializedPath>`.
   - Invoke the binding library in-process.
   - Write outputs under `.mck-work/actual/<caseId>/<file>` (or record structured `diagnostics`).
   - Emit `.mck-work/observations.json` with `$schema = "https://morphir.finos.org/schemas/mck/0.1.0-preview.1/observations.schema.json"`, `kitDigest`, `target`, `claims`, and `records`.
3. Run `morphir-mck verify --kit <dir> --work .mck-work --report report.json`.

## Bounded Host Primitives (`ctx`)

Embedded driver scripts export `run(ctx)` and have zero ambient filesystem, network, environment, or `#!expect` access:

- `ctx.meta` / `ctx.kit`: parsed `#!meta` object and `ctx.kit.materializeInputs(destDir)` (never exposes `#!expect`).
- `ctx.sandbox`: `create()` → `{ root, path(rel), readBytes(rel), readText(rel), writeBytes(rel, bytes), writeText(rel, text), treeDigest(rel) }` (confines paths, rejects `..` and symlink escapes).
- `ctx.process`: `spawn(exe, args, { cwd, timeoutMs, maxStderrBytes })` → `writeLine`/`readLine`, `writeFrame`/`readFrame`, `writeBytes`/`readBytes`, `kill()`, `waitExit()` (no shell, cleared env allow-list, full process-tree cleanup).
- `ctx.mep`: `connect(target, { timeoutMs })` → `request(method, params)`, `notify(method, params)`, `close({ graceMs })` (uses `Morphir.Mep` Content-Length framing for executables and lazy `WasmChannel` only for `--wasm`).
- `ctx.target`: `{ kind, name, path, args }`.
- `ctx.observe(name, value)` / `ctx.actual`: `writeBytes(relPath, bytes)`, `writeText(relPath, text)` (confined to `actual/<caseId>/`).

## Embedded Scripting Engine Native AOT Spike (`DRV-1`)

Evaluated on .NET 11 (`linux-x64`, `PublishAot=true`, `StripSymbols=true`):

| Engine | Version | Native AOT Size | Delta vs Baseline (1.3 MB) | Compile Warnings (`TreatWarningsAsErrors=true`) | ILC Notes | Runtime Bounds Verified |
| --- | --- | --- | --- | --- | --- | --- |
| Baseline console | .NET 11 | 1.3 MB | — | 0 | 0 | — |
| **Jint** (primary) | `4.18.1` | 11 MB | +9.7 MB | 0 (our code) | `Jint.Substitutions.xml` stubs `InteropOptions.get_Enabled()=false` and removes `DefaultTypeConverter.BuildDelegate`, eliminating all call-site `IL2026` warnings; leaves only assembly summary `IL2104`/`IL3053` from Jint's unused interop types (matching `FSharp.Core` baseline). Kept inside `Morphir.Mck` so `Morphir.Conformance` stays zero-warning for `conformance-smoke`. | `MaxStatements`, `TimeoutInterval`, `LimitMemory`, `LimitRecursion`, ES module `export function run(ctx)`, explicit `JsObject`/`ClrFunction` with `AllowClr` off. |
| LuaCSharp (fallback) | `0.5.8` | 2.2 MB | +0.9 MB | 0 | 0 | Evaluated behind engine-neutral `IMckScriptEngine`. |

**Decision**: Retain **Jint 4.18.1** inside `Morphir.Mck` behind the engine-neutral `IMckScriptEngine` interface with `AllowClr` disabled and `Jint.Substitutions.xml`, preserving direct execution of `finos/morphir`'s JavaScript drivers (`spec/mck/drivers/*.js`) on all platforms (including Windows x64 and Linux musl) without touching Wasmtime.
