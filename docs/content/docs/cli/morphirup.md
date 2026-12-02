---
title: "morphirup"
linkTitle: "morphirup"
weight: 90
description: "Set up the Morphir toolchain with morphirup and run it, then the command reference"
---

# morphirup

`morphirup` installs the Morphir command line, `morphir`, with the F# frontend and backend it uses, and runs them.
It is one executable and needs no .NET. For a walkthrough with real output, see
[Your first model with morphirup]({{< relref "/docs/getting-started/first-model" >}}).

## Acquire the Morphir CLI and set up a toolchain

| Platform | Install `morphirup` | `setup`, `show`, `select` and `run` |
| --- | --- | --- |
| Windows x64 and ARM64 | Yes | Yes |
| macOS on Apple silicon | Yes | Yes |
| Linux x64 and ARM64 (glibc 2.35+) | Yes | Yes |

Intel Macs and musl Linux distributions (such as Alpine) are not supported.

1. Install `morphirup`, as [Installation]({{< relref "/docs/getting-started/installation" >}}) shows.
2. In your project folder, see what setup would install, then install it:

   ```shell
   morphirup setup --dry-run
   morphirup setup --yes
   ```

   The dry run checks the release and installs nothing. `setup --yes` downloads the Morphir CLI, the F# frontend and
   the F# backend from the [Morphir release](https://github.com/finos/morphir/releases) of the same version as
   `morphirup`, checks them against the release's checksums,
   tries them out, and selects them. This is the only step that needs the network.
3. See what is installed:

   ```shell
   morphirup show
   ```

   `"status": "shown"` means a toolchain is set up and selected.
4. Switch to another installed toolchain when you need to:

   ```shell
   morphirup select --generation <generation-sha256> --dry-run
   morphirup select --generation <generation-sha256>
   ```

   Each `setup --yes` installs a new copy, called a generation, and selects it. Older generations stay installed.
   `setup` and `show` print the `generationSha256` of the one they set up or show. `select` checks every file of the
   generation you name, then selects it, for example to go back after a newer setup. `use` is the same command.
5. Run the CLI. Everything after `--` goes to `morphir`:

   ```shell
   morphirup run -- compile
   morphirup run -- generate --target fsharp --output generated
   ```

   `run` uses only what is installed, so it works offline.

`morphirup` keeps everything in one folder, the Home: `MORPHIR_HOME` if it is set, and `.morphir` in your user folder
otherwise. `setup` also takes `--home <dir>`, and `show`, `select` and `run` take `--home <absolute path>`.

When something goes wrong, see [Troubleshooting]({{< relref "/docs/getting-started/troubleshooting" >}}).

## How release setup works

`morphirup` is the standalone Morphir toolchain manager of the approved change `add-deployment-and-acquisition`
(finos/morphir, decisions UP-1, UP-2 and LOCK-1). It is a Native AOT executable. Release setup is experimental.
Historical recipe setup remains plan-only. Explicit local host installation, selection and execution remain
available through the [local candidate instructions]({{< relref "/docs/contributing/local-morphirup-candidate" >}}).
Publisher authentication, portable lock restore, proxy installation and shell setup remain unfinished.

Setup uses its own release version unless `.morphir/toolchain.toml` requests an exact version. It downloads from the
finos/morphir release with the tag `v<version>`: first the release's `SHA256SUMS` and the bundle file of its own platform (`morphir-toolchain-<rid>.json`), then the
runtime-bundled Morphir host and independent F# frontend and backend that the bundle names. It checks their byte
counts and SHA-256 values, installs their complete folders, executes the fixed readiness workflow, and selects the
completed generation last. `--home` is optional and defaults to `MORPHIR_HOME`, then `~/.morphir`. A dry run reads
only `SHA256SUMS` and the bundle, and creates no Home, locks, staging, receipts or selection and runs no guest.
Setup refuses before those effects if the final host or provider executable path would exceed the Windows launch
limit of 259 characters. Choose a shorter `--home` when the diagnostic names this limit.

Setup normally removes its own private staging folders. If the mutation lease stays busy for five seconds,
cleanup leaves that folder and writes one warning on stderr without changing setup's achieved result.
A later setup does not sweep deferred or interrupted stages; that follow-up is tracked in
[#617](https://github.com/finos/morphir-dotnet/issues/617).

This is **release-checksum delivery, not publisher-authenticated**. HTTPS and a matching release checksum do not
authenticate the publisher. The release transport starts only at the exact `finos/morphir` repository and
version tag, `https://github.com/finos/morphir/releases/download/v<version>/`. It permits at most three HTTPS redirects to `github.com`, `release-assets.githubusercontent.com` or
`objects.githubusercontent.com`, without credentials or a downgrade. The generic acquisition transport keeps its
existing no-redirect policy.

For composed generations, `run` selects the installed F# frontend when `compile --language fsharp` is explicit,
and the installed backend for `generate --target fsharp`. Without `--language`, the host resolves project
configuration; the manager does not force F# over another language. Explicit `--extension` or `--extension-id`
selections are passed through unchanged.

After setup succeeds, the same `run` commands use installed folders and retained selected records without network
access or the download cache. The existing explicit local candidate commands remain diagnostic entry points.
This scope does not implement publisher authentication, trust commands, moving release channels or portable lock
restore. The manual `Windows released morphirup journey` workflow validates the actual published executable after
assets are available.

Each generation's receipt, `toolchains/generations/<generation-sha256>/receipt.json` in the Home, names the host's
implementation, deployment, platform, version and entry point. A generation set up from a release records its
repository, `https://github.com/finos/morphir`, and its tag in `generation.json`. `toolchains/default.json` records the selected
generation, and `catalog/extensions.json` lists the installed providers. `select`, `show` and `run` read only the
current local-toolchains family, `0.1.0-preview.6`; in a Home set up by an earlier family, such as the
`0.1.0-preview.5` of `morphirup` 0.5.0-alpha.2 through 0.5.0-alpha.6 or `0.1.0-preview.4` of 0.5.0-alpha.1, they refuse
with `local.setup_required`, and `setup --yes` installs the current family beside the earlier generations.

### On macOS {#set-up-on-macos-arm64-experimental}

On macOS on Apple silicon, the installed host and providers are the `osx-arm64` builds, with the entry points
`morphir`, `morphir-fsharp-frontend` and `morphir-fsharp-backend`. Intel macOS (`osx-x64`) is not supported: an x64
manager under Rosetta refuses setup and run. The executables are not notarized.

- Setup keeps the bytes of each executable as the SDK published them. The SDK signs each apphost ad hoc, and
  ARM64 macOS runs only a signed executable, so the signature stays valid.
- A host file is installed with mode 0755 when its archive mode is executable, as for the entry point and
  `createdump`, and 0644 otherwise. A provider file is installed read-only, 0555 or 0444. Setuid, setgid and
  group or other write bits in an archive are never installed.
- Setup uses the physical path of the parent folders of Home. On macOS, `$TMPDIR` is below the link `/var`, and the
  installed host refuses a source file below a link. A Home that is itself a link is refused.
- `run` starts the host with the same environment as on Windows: `MORPHIR_HOME`, `MORPHIR_ISOLATED=1`, the discovery
  boundary and `DOTNET_MULTILEVEL_LOOKUP=0`, and no `DOTNET_ROOT`, `DOTNET_ROOT_X64`, `DOTNET_ROOT_ARM64`,
  `DOTNET_SHARED_STORE`, `DOTNET_ADDITIONAL_DEPS` or `DOTNET_STARTUP_HOOKS`.
- Process ownership is weaker than on Windows. On Windows the host runs in a kill-on-close job: when the host exits,
  `morphirup` stops each process that is still in the job, and when `morphirup` dies, the job stops them all. On
  macOS the host has no process group of its own. When you cancel `run` (Ctrl+C) or its output fails, `morphirup`
  stops the host and the processes below it that are still its descendants at that time. It does not stop a
  process that the host started and left running when the host exited normally, and it stops nothing when
  `morphirup` itself is killed.

To build and install the macOS ARM64 inputs from a checkout, see
[macOS ARM64 local candidate]({{< relref "/docs/contributing/local-morphirup-candidate#macos-arm64-local-candidate" >}}).

### On GNU/Linux {#set-up-on-linux-experimental}

On GNU/Linux x64 (`linux-x64`) and ARM64 (`linux-arm64`), the installed host and providers are the `linux-x64` or
`linux-arm64` builds in `tar.gz` archives, with the entry points `morphir`, `morphir-fsharp-frontend` and
`morphir-fsharp-backend`.

- `morphirup` requires glibc 2.35 or later. Musl Linux distributions (`linux-musl-x64`, `linux-musl-arm64`, such as
  Alpine) are refused before any download or Home mutation.
- Setup checks the host entry point's 64-bit little-endian ELF header (`ET_EXEC` or `ET_DYN` PIE, `EM_X86_64` for
  `linux-x64` and `EM_AARCH64` for `linux-arm64`) and the bundled native runtime shared libraries (`libhostfxr.so`,
  `libhostpolicy.so`, `libcoreclr.so`).
- File modes, physical `--home` parent resolution, environment isolation and Unix process ownership behave the same as
  on macOS above.

## Download and verify

The Morphir releases attach `morphirup` for five platforms, beside the `morphir` assets on the
[releases page](https://github.com/finos/morphir/releases), from `0.5.0-alpha.2` on. The earlier releases there have
no `morphirup`: `0.5.0-alpha.1` has the `morphir` CLI only, and `0.4.0-beta` and older are releases of the earlier Rust
CLI. `morphirup` releases before `0.5.0-alpha.2` are on the
[finos/morphir-dotnet releases page](https://github.com/finos/morphir-dotnet/releases):

| Platform | Executable | Archive |
| --- | --- | --- |
| Linux glibc x64 | `morphirup-linux-x64` | `morphirup-linux-x64-v<version>.tar.gz` |
| Linux glibc ARM64 | `morphirup-linux-arm64` | `morphirup-linux-arm64-v<version>.tar.gz` |
| Windows x64 | `morphirup-win-x64.exe` | `morphirup-win-x64-v<version>.tar.gz` |
| Windows ARM64 | `morphirup-win-arm64.exe` | `morphirup-win-arm64-v<version>.tar.gz` |
| macOS ARM64 | `morphirup-osx-arm64` | `morphirup-osx-arm64-v<version>.tar.gz` |

A Linux executable needs glibc 2.35 or later from the machine, which Ubuntu 22.04, Debian 12 and later releases of both
have, and nothing else: no .NET, no ICU and no OpenSSL. It does not run on musl distributions such as Alpine. The
macOS executable needs macOS 12.0 or later: that is the minimum its `LC_BUILD_VERSION` load command declares, as the
release job logged for `v0.4.0-alpha.4`. The job checks the executable only on the runner's macOS (macOS 26), not on
macOS 12.

The Windows ARM64 executable is built and checked on the GitHub-hosted Windows 11 ARM64 runner, natively, not
cross-built on x64. Releases before the first one that lists it have no `win-arm64` files. The release workflow
publishes the complete release-setup bundle for Windows x64, Windows ARM64, macOS ARM64, Linux x64 and Linux ARM64,
with one `SHA256SUMS` over all five.

Each archive holds the same executable under `<rid>/`, for example `linux-x64/morphirup`, with the repository's
`LICENSE` and `NOTICE` and the executable's `THIRD-PARTY-NOTICES.txt` beside it. The release also carries that file as
`morphirup-v<version>-THIRD-PARTY-NOTICES.txt`, for the bare executables: it lists the packages, the .NET runtime and
the Unicode data that Native AOT compiled in, with their licenses and notices. The file
`morphirup-v<version>.sha256` lists the SHA-256 of every `morphirup` asset of the release, the notices file included,
in the format that `sha256sum -c` reads. It shows that the file you have is the file the release published. It is not a signature:
verifying signed release metadata is later work.

On Linux:

```bash
version=0.5.0-alpha.2   # the release you want
base=https://github.com/finos/morphir/releases/download/v$version
curl -fLO "$base/morphirup-linux-x64"
curl -fLO "$base/morphirup-v$version.sha256"
sha256sum -c --ignore-missing "morphirup-v$version.sha256"
chmod +x morphirup-linux-x64
./morphirup-linux-x64 --version
```

On macOS, compare the digest with its line in the checksum file:

```bash
shasum -a 256 morphirup-osx-arm64
grep ' morphirup-osx-arm64$' "morphirup-v$version.sha256"
```

On Windows, in PowerShell:

```powershell
(Get-FileHash .\morphirup-win-x64.exe -Algorithm SHA256).Hash.ToLowerInvariant()
Select-String -Path ".\morphirup-v$version.sha256" -Pattern ' morphirup-win-x64.exe$'
```

The release job checks each executable on a GitHub-hosted runner of its platform. It runs the published file from a
folder whose path has a space, with `PATH` reduced to the system folders and no `DOTNET_*` variable. The file must
print the release version and make a plan-only setup whose plan digest matches a recorded one.

A Native AOT executable needs the glibc of the machine that linked it, or newer. So the Linux executables are linked
in an `ubuntu:22.04` image pinned by digest, which has glibc 2.35, and not on the runner. The release job reads the
glibc versions each Linux executable needs (`readelf --version-info`) and fails if one is above 2.35. It then runs the
same commands in `debian:12-slim` (glibc 2.36) and in the `ubuntu:22.04` build image (glibc 2.35), after checking that
neither image has .NET, `libicu`, `libssl` or `libcrypto`. `ubuntu:22.04` ships OpenSSL (`libssl3`), so the check
removes that package from a copy of the image first. It also checks that each archive holds exactly the four
files above and that the notices name every package the compiler linked. Nothing more is checked: no other
distribution, glibc version or operating-system version is tested.

The executables are not code-signed, and the macOS executable is not notarized. On macOS, a file that a browser
downloads carries the quarantine attribute, and Gatekeeper refuses to open it because Apple cannot check it for
malicious software; a file that `curl` downloads has no quarantine attribute. After you have checked its digest, you
can remove the attribute with `xattr -d com.apple.quarantine morphirup-osx-arm64`. On Windows, SmartScreen can warn
about an unsigned file that a browser downloads. Neither behavior has been checked for these files on a Mac or a
Windows desktop.

The Windows, macOS ARM64 and GNU/Linux executables also set up and run a toolchain, as
[above](#acquire-the-morphir-cli-and-set-up-a-toolchain). No release verifies signed metadata yet.

## Implementation, deployment and toolset

A request names three things, and the manager never infers one from another:

- the **implementation** is which Morphir host, such as `dotnet`;
- the **deployment** is how that host is delivered: `native-aot`, `self-contained`, `framework-dependent` or `dotnet-tool`. Each is a separate offering with its own artifacts, so `native-aot` is never replaced by `self-contained`;
- the **toolset** is the preset of language operations, such as `fsharp`, which needs F# compilation and F# generation. Each operation gets one provider: the host's built-in, or an independently released `process`, `wasm` or `dotnet-tool` provider.

The project request is `.morphir/toolchain.toml`:

```toml
schemaVersion = "0.1.0-draft.1"
[host]
implementation = "dotnet"
deployment = "native-aot"
channel = "stable"
[toolset]
preset = "fsharp"
```

It is a separate file from `morphir.toml`. The `[toolchain.<name>]` task adapters in `morphir.toml` keep their meaning, and `morphirup` never reads or writes them.

Check in both `.morphir/toolchain.toml` and `.morphir/toolchain.lock.json`. The lock records the exact host and providers for each platform, with no local paths. Its `requestSha256` is the SHA-256 of the request file's exact bytes, so reformatting the request, even adding a blank line, needs a new lock. A colleague on another platform will extend the lock with an explicit setup for that platform; this build does not implement that yet, and `morphirup setup --plan --platform <rid>` only shows the plan. Frozen restore never resolves a channel again.

## Commands

`setup --plan` (or `setup --dry-run`) and `doctor` write one manager result document (`0.1.0-draft.1`, see the [contract](https://github.com/finos/morphir/blob/9e1f853b7ef64c160bd3ec9c238e246d84a23802/docs/spec/toolchain/manager-result.md), a draft in the unmerged [finos/morphir#1147](https://github.com/finos/morphir/pull/1147), at the commit this build is pinned to) to standard output and their progress to standard error. `--version`, `--help` and a command line that cannot be parsed write no result document. JSON is the only output format of this build; `--json` is accepted.

| Exit code | Meaning |
| --- | --- |
| 0 | The result is `planned` or `succeeded` |
| 1 | The result is `failed`: a document was refused or a check failed |
| 2 | `morphirup` did not run the command; see [Exit code 2](#exit-code-2). Nothing is written to standard output; the reason is on standard error |
| 3 | **Provisional.** Internal error. Nothing is written to standard output. The result contract defines exit codes 0, 1 and 2 only |

#### Exit code 2

Exit code 2 means that `morphirup` did not run the command. That happens when:

- no command is given, or the command is not `setup` or `doctor`;
- an option is unknown, given twice, or has no value. A value never starts with `--`, so `--project --plan` is a missing value, not a folder named `--plan`;
- `setup` is run without `--plan` or `--dry-run`, or with `--yes`;
- `--platform` is not one of the eight [platform ids](#platforms-and-prerequisites), or this machine is not one of them and `--platform` is not given;
- the value of `--repository-id`, `--expect-plan`, `--implementation`, `--deployment`, `--preset`, `--channel` or `--version` is not valid;
- `setup` has no `--repository-id` or no `--recipe`, or `doctor` has `--recipe` without `--repository-id`;
- the request is given two ways: `--request` with `--project` or with the selector options, or `--project` with the selector options;
- the selector options are incomplete: `--implementation`, `--deployment` or `--preset` is missing, or not exactly one of `--channel` and `--version` is given;
- the `--artifact-sizes` file cannot be read, is not a JSON object of objects, or has a size that is not a non-negative integer;
- a downloaded artifact has no size in `--artifact-sizes`. `setup` finds this only after it has read the request and recipe and resolved the plan.

A request, lock or recipe that is absent or cannot be read is not exit code 2: the command runs and fails with `document_unavailable` (`unsupported-contract`, naming the document, at the empty path), exit 1.

#### Digests, repository ids and bounds

A plan carries the lock that setup would write, and the lock's `requestSha256` is the SHA-256 of the request file's exact bytes. So a checkout that converts `.morphir/toolchain.toml` to CRLF line endings, or adds a byte order mark, gives another `planSha256`, and `--expect-plan` then fails with `plan_changed`. `plan_changed` names no cause. `morphirup doctor` does: its `request_changed` diagnostic says when line endings or a byte order mark are the likely cause.

In this build, `--repository-id` is copied as given into the plan's `source.repositoryId` values and the lock's `recipe.repositoryId`, and nothing checks it. The plan's `repository-target` and `recipe-digest` sources label where each artifact would come from. They are not verified provenance: this build downloads and authenticates nothing.

A request, lock or recipe nested deeper than 64 levels is refused as `invalid_document`, whether the nesting is in JSON or comes from TOML arrays, inline tables or dotted keys.

A version, in a document, a comparator or `--version`, is at most 256 characters, and each numeric identifier (major, minor, patch, or an all-digit prerelease identifier) has at most 15 digits, as the contract states. A longer one is refused as `invalid_value` at its member before it is parsed. That holds for a MEP version (`protocolVersion`, `protocolVersions`) too: any text that is not a version in canonical SemVer spelling, such as `0.1`, `v0.2.0` or a patch of 16 digits, is `invalid_value`, and only a SemVer version off the supported 0.2 line, such as `0.1.0` or `0.3.0`, is `unsupported_case`.

### Files

`morphirup` reads a request, lock, recipe or sizes file only when it is a regular file. A directory, device, pipe or socket is refused, and so is a symbolic link to one, including a link into `/dev`, `/proc` or `/sys`. A file has five seconds to open, and then thirty seconds for each read: a file that keeps sending data is read in full, and one that sends no data for thirty seconds is refused as "is not a regular file: it sent no data for thirty seconds". A refused request, lock or recipe is `document_unavailable`; an unreadable sizes file, which is this build's own input, is exit 2.

A read error is reported in `morphirup`'s own words, never as a system message: "does not exist", "cannot be read: it is in use by another process", "cannot be read: access is denied", "cannot be read: its path is too long for this system", or "cannot be read: input or output failed" with the error code.

The size bounds are provisional, until the contracts state their own:

| File | Largest size read |
| --- | --- |
| Request (`.morphir/toolchain.toml` or `--request`) | 1 MiB |
| Lock (`.morphir/toolchain.lock.json` or `--lock`) | 1 MiB |
| `--artifact-sizes` | 1 MiB |
| `--recipe` | 16 MiB |

A larger file is refused before it is parsed.

### Finding the project

Without `--request` or the selector options, `morphirup` finds the project request by discovery: the nearest `.morphir/toolchain.toml` in the start directory or one of its parents, up to and including the discovery boundary. Nothing above the boundary is read, and requests are never merged, so a workspace member with its own request uses it and a member without one uses the workspace root's. The start is `--project <dir>`, or the current directory; the boundary is `--boundary <dir>`. A start outside the boundary has no project request. `--project` and `--boundary` are provisional.

Discovery stops at the first level where `.morphir/toolchain.toml` exists in any form: a file, a directory, a link (even one that points nowhere) or an entry that cannot be listed. Anything there that is not a readable regular file is refused as `document_unavailable`, and the request of an ancestor is not read instead.

Without `--boundary`, discovery searches up to the root of the file system: `/` on Linux and macOS, the drive's root on Windows. So when no nearer request exists, a `.morphir/toolchain.toml` in any ancestor of the start directory is used, for example in your home directory, in `/tmp` or at the root of a shared drive. Give `--boundary <dir>` to stop at your workspace. Give `--boundary` in the same letter case as the path you start from: on Windows the comparison ignores case; elsewhere it is exact, even on a case-insensitive volume.

`doctor` reads the lock beside the request: the one it found, or the file given with `--request`, unless `--lock` names another.

### Dry runs

Every `morphirup` command that creates, updates, repairs or removes persistent state has a `--dry-run` option. A dry run takes the same planning and validation path as the command itself. It refuses whatever the command would refuse, with the same codes, paths and exit codes, and it makes no persistent change: it writes no request, lock, receipt, journal, cache, home or activation file, downloads nothing and runs no readiness probe. Its result reports only what is true: an action it would take is `planned`, never `succeeded`, and an action it cannot complete is reported with the diagnostic that blocks it.

In this build, only `setup` could change state, and it only plans, so `setup --dry-run` is `setup --plan` under another name (see below). `doctor` reads and never changes anything, so it has no `--dry-run`. A future `doctor --fix`, and every later command that installs, activates, updates, rolls back, repairs or removes, will come with `--dry-run` from the start; none of them is implemented yet.

### `morphirup --version`

Prints the version and nothing else.

### `morphirup setup --plan` and `--dry-run`

```text
morphirup setup (--plan | --dry-run) --recipe <file> --repository-id <sha256> --artifact-sizes <file>
                [--project <dir> [--boundary <dir>] | --request <file> | <selector options>]
                [--platform <rid>] [--expect-plan <sha256>] [--recipe-target <path>]
```

Reads the request, resolves it against the recipe for every platform the lock would record (the request's `platforms` plus the platform being set up), and prints a `planned` result with the plan and its `planSha256`. The plan names the host artifact, each provider, where each comes from, its sizes, its update owner, the prerequisites that apply on its platform and its probe. It also carries the complete lock setup would write, with every platform's closure, so `planSha256` pins all of it. The host and every `process` or `dotnet-tool` provider are `process-with-user-rights`: setup's readiness checks would run that code with your rights. A built-in or WASM provider is `in-host`. Planning runs nothing.

Plan-only setup is the only setup in this build: without `--plan` or `--dry-run`, or with `--yes`, it exits with code 2 and changes nothing. Installing is not implemented yet.

`--dry-run` is the same request as `--plan`: the same plan and `planSha256`, the same result bytes, the same refusals and the same exit codes. Both may be given together and mean the same; each may be given once. Neither permits `--yes`, so a dry run can never install or activate anything. A dry run reads only the request, recipe and sizes files, and creates, changes or removes nothing in the project or the Morphir home.

| Option | Meaning |
| --- | --- |
| `--project <dir>` | **Provisional.** Where [discovery](#finding-the-project) starts. The default is the current directory |
| `--boundary <dir>` | **Provisional.** The discovery boundary. The default is the root of the start path |
| `--implementation`, `--deployment`, `--preset`, `--channel` or `--version` | The request as options, as in the approved design. The approved example given this way has the approved example file's identity |
| `--platform <rid>` | Plan for this platform instead of the current one |
| `--expect-plan <sha256>` | Refuse with a `failed` result (exit 1) when the plan's digest differs: `plan_changed` at `planSha256`, naming both digests. Nothing is changed |
| `--recipe <file>` | **Provisional.** The recipe document. Later builds take it from authenticated TUF metadata; this build trusts the file you give it |
| `--repository-id <sha256>` | **Provisional.** The repository that publishes the recipe and the host artifacts. A recipe provider bound to another repository is `repository_mismatch`, a `trust-failure` diagnostic whose `document` and `path` name that provider's `repositoryId` |
| `--recipe-target <path>` | **Provisional.** The recipe's target path, by default `toolchains/recipes/<preset>/<version>.json`. A target that is not portable, such as one with a `con` segment, is `non_portable_path` before the recipe is read |
| `--artifact-sizes <file>` | **Provisional.** A JSON object from target path to `{"downloadBytes": n, "installedBytes": n}`. A plan needs both sizes for every downloaded artifact. Later builds take `downloadBytes` from the authenticated target length; the contract has not settled where `installedBytes` comes from |
| `--request <file>` | **Provisional.** Read this request file |

A request the recipe cannot satisfy gives a `failed` result with an `unsupported-artifact` diagnostic, whose `document` (`request`) and `path` name the request member it concerns, such as `toolset.providers[1]`. The manager never substitutes another implementation, deployment, release, platform or WASM ABI. A missing platform lists the recipe's alternatives; a WASM provider whose ABI the host lacks is `abi_unavailable` unless the request chooses another ABI explicitly.

```powershell
morphirup setup --plan --recipe fsharp-1.0.0.json --repository-id <sha256> --artifact-sizes sizes.json
morphirup setup --dry-run --recipe fsharp-1.0.0.json --repository-id <sha256> --artifact-sizes sizes.json
morphirup setup --plan --implementation dotnet --deployment native-aot --preset fsharp --channel stable `
    --recipe fsharp-1.0.0.json --repository-id <sha256> --artifact-sizes sizes.json --expect-plan <sha256>
```

### `morphirup doctor`

```text
morphirup doctor [--project <dir>] [--boundary <dir>] [--request <file>] [--lock <file>] [--platform <rid>]
                 [--recipe <file> --repository-id <sha256>]
```

Checks a project's request and lock without changing anything:

- both documents can be read (`document_unavailable` otherwise) and read as documents;
- the lock binds the exact request bytes, hashed as read (`request_changed` otherwise). When the bytes differ only by CRLF line endings, a UTF-8 byte order mark or both, the diagnostic's `cause` says so and its message names the `.gitattributes` entry, `.morphir/toolchain.toml text eol=lf`, that prevents it. A converted file is never accepted;
- the lock records the current platform (`platform_not_locked` otherwise). An explicit setup for that platform will extend the lock; this build does not implement it yet. The diagnostic says so and names only `morphirup setup --plan --platform <rid>`, which shows the plan;
- with `--recipe` and `--repository-id`, the lock names that repository (`repository_mismatch` otherwise, with `document` `lock` and the `path` of the member that names another one) and every closure is one the recipe allows (`lock_recipe_mismatch`). `--recipe` needs `--repository-id`, because the lock-against-recipe check takes the repository as an input.

A recipe that is refused is reported even when the lock is refused too. The result is `succeeded` with no diagnostics, or `failed` with every diagnostic found. Installed generations are not checked yet. `--project`, `--boundary`, `--request`, `--lock`, `--recipe` and `--repository-id` are provisional.

## Recipe binding checks

`Morphir.Toolchain` can check a recipe's bindings against the repository that authenticated it: every host and provider row of the toolset recipe page's authenticated recipe targets. It reads three documents for this, each at the one version the toolchain contract lists, and no earlier one:

- the tool release metadata v1 release descriptor of a `tool-release` host offering (`schemaVersion` `1`);
- the extension release descriptor a provider binds (`schemaVersion` `2.0.0-draft.2`);
- the capability claim set of each of its artifacts (`claimsVersion` `0.1.0-draft.2`).

It also selects a tool release by the tool release metadata v1 rules for channels, CLI compatibility and platforms.

No `morphirup` command uses any of this yet. Nothing downloads anything, and nothing here verifies repository metadata: the checks take the authenticated targets and their bytes as inputs. **This code has not had a security review. It must not be used to authenticate a production release until it has.**

A provider's claims say what its publisher claims the artifact does. Checking that they name the provider's capability, MEP version, language or target and model tuple is not running the artifact. A recipe digest authenticates the bytes; the descriptor's `claimCheck` says whether anyone ran them to read the claims. The two are kept apart, and a recipe never changes `claimCheck`.
## Platforms and prerequisites

`morphirup` uses the .NET runtime identifiers `win-x64`, `win-arm64`, `osx-x64`, `osx-arm64`, `linux-x64`, `linux-arm64`, `linux-musl-x64` and `linux-musl-arm64`. A musl machine never gets a glibc closure. These are the platforms it can plan for; releases publish the executable for five of them, listed under [Download and verify](#download-and-verify).

The executable needs no .NET runtime, no ICU and no OpenSSL: it is built in invariant globalization mode, it normalizes strings for the plan digest to NFC with its own Unicode 17.0.0 tables, and it computes SHA-256 with BouncyCastle's managed implementation. So it runs on a Linux machine without the `libicu` or `libssl` packages, and a plan digest is the same whatever Unicode version the machine has.

## Common errors

For problems with installing, `setup`, `show` and `run`, see
[Troubleshooting]({{< relref "/docs/getting-started/troubleshooting" >}}). The errors below come from recipe
planning (`setup --plan`) and `doctor`.

- `this build plans only`: pass `--plan` or `--dry-run`, without `--yes`. Installing is not implemented yet.
- `document_unavailable`: the named request, lock or recipe does not exist, is over the bound in [Files](#files), or is not a regular file. Without `--request`, check where [discovery](#finding-the-project) looked.
- `request_changed` with `cause` `crlf-line-endings`: Git converted the request's line endings. Add `.morphir/toolchain.toml text eol=lf` and `.morphir/toolchain.lock.json text eol=lf` to `.gitattributes` and check the files out again.
- `the size of <target> is unknown`: add the target to the `--artifact-sizes` file.
- `unsupported_contract_version` at `schemaVersion`: this build reads `0.1.0-draft.1` documents only, never another draft or the released `0.1.0`.
- `credential_in_document`: no toolchain document may hold a member such as `token`, `password` or `apiKey`, at any depth and in any letter case. The result names the member, never its value.

## Repository metadata verification

`Morphir.Toolchain` has the verification part of a TUF client for the tool release metadata v1 profile: it reads root, timestamp, snapshot and targets metadata, checks Ed25519 signature thresholds, follows root rotation, and checks rollback, links and expiry. No `morphirup` command uses it yet, and nothing in this release downloads or authenticates repository metadata. **This code has not had a security review. It must not be used to authenticate a production release until it has.**

A trust anchor has a purpose, `TestOnly` or `Production`, and every root the client later accepts by rotation must meet the same rules as the anchor. A production anchor must be the repository whose identity the caller names: no root is production on the strength of the checks below alone, and no production identity ships with this build. The production checks then refuse:

- a root threshold below two, at the anchor and at every rotation;
- any of the five public keys of this repository's TEST-ONLY signed fixture, wherever a root lists them.

That deny list stops those five keys and nothing else. It does not stop any other published test seed, of which this repository has several, and it says nothing about which repository is meant. That is why production also needs the repository identity.

## Related

- [Toolchain acquisition contracts](https://github.com/finos/morphir/blob/9e1f853b7ef64c160bd3ec9c238e246d84a23802/docs/spec/toolchain/index.md) in finos/morphir: a draft, in the unmerged [finos/morphir#1147](https://github.com/finos/morphir/pull/1147), at the commit this build is pinned to
- `src/Morphir.Toolchain`, the document readers, resolution and planning this command uses
