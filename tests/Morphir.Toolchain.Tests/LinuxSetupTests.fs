// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
/// Controls for morphirup on GNU/Linux (linux-x64 and linux-arm64): the preview.6 documents with tar.gz host
/// archives, the platform gates (refusing musl), ELF64 header validation (x86-64 and ARM64, ET_EXEC and ET_DYN),
/// native .so runtime closure checks, executable modes of an installed host, and admitting preview.5 Homes on setup.
/// Synthetic inputs only. The real producer output is proven by the native journey, not by these tests.
module Morphir.Toolchain.Tests.LinuxSetupTests

open System
open System.Buffers.Binary
open System.Formats.Tar
open System.IO
open System.IO.Compression
open System.Net.Http
open System.Text
open System.Threading
open Expecto
open Morphir.Toolchain
open Morphir.Toolchain.IO
open Morphir.TestSupport
open Morphirup

let private parsed =
    function
    | Ok value -> value
    | Error error -> failtestf "Bad unit input: %A" error

let private sha (bytes: byte array) = (Sha256.ofBytes bytes).Text

let private candidateIn (family: string) (platform: string) (format: string) (entry: string) =
    Value.Object [
        "$schema", Value.String $"https://morphir.finos.org/schemas/local-toolchains/{family}/candidate.schema.json"
        "origin", Value.String "local-developer"
        "implementation", Value.String "dotnet"
        "deployment", Value.String "self-contained"
        "platform", Value.String platform
        "version", Value.String "0.5.0-alpha.7"
        "sourceRepository", Value.String "https://github.com/finos/morphir-dotnet"
        "sourceCommit", Value.String(String('c', 40))
        "buildIdentity", Value.String "synthetic-unit-only"
        "archive", Value.Object [ "format", Value.String format; "sha256", Value.String(String('a', 64)); "bytes", Value.Number "1024" ]
        "entryPoint", Value.Object [ "path", Value.String entry; "sha256", Value.String(String('a', 64)) ]
        "files", Value.Array [ Value.Object [ "path", Value.String entry; "sha256", Value.String(String('a', 64)); "bytes", Value.Number "64" ] ]
        "extensions", Value.Object [
            "selectionSha256", Value.String(String('d', 64))
            "frontendId", Value.String "org.finos.morphir.fsharp-frontend"
            "backendId", Value.String "org.finos.morphir.fsharp-backend" ]
    ]
    |> JsonText.toBytes

let private candidateFor platform format entry = candidateIn ReleaseBundleDocument.family platform format entry

let private bundleFor (platform: string) (archiveExtension: string) =
    let asset role =
        let name =
            match role with
            | "host-candidate" -> $"morphir-host-candidate-{platform}.json"
            | "selection" -> $"morphir-extensions-{platform}.json"
            | _ -> $"{role}-{platform}{archiveExtension}"
        Value.Object [
            "name", Value.String name
            "url", Value.String(ReleaseBundleDocument.repository + "/releases/download/v0.5.0-alpha.7/" + name)
            "bytes", Value.Number "3"
            "sha256", Value.String(String('a', 64))
            "role", Value.String role ]
    Value.Object [
        "$schema", Value.String(ReleaseBundleDocument.schema "bundle")
        "version", Value.String "0.5.0-alpha.7"
        "sourceCommit", Value.String(String('b', 40))
        "platform", Value.String platform
        "assets", Value.Array(List.map asset ReleaseBundleDocument.roles) ]
    |> JsonText.toBytes

type private CountingTransport(files: Map<string, byte array>) =
    let mutable calls = 0
    member _.Calls = calls
    interface IAcquisitionTransport with
        member _.OpenAsync(source, ct) = task {
            ct.ThrowIfCancellationRequested()
            calls <- calls + 1
            let bytes =
                files.TryFind(Path.GetFileName source.AbsolutePath)
                |> Option.defaultWith (fun () -> raise (HttpRequestException "Missing scripted asset."))
            let stream = new MemoryStream(bytes, false)
            return {
                new IAcquisitionResponse with
                    member _.Content = stream
                    member _.DeclaredLength = Some(int64 bytes.Length)
                interface IAsyncDisposable with
                    member _.DisposeAsync() = stream.DisposeAsync()
            }
        }

let private refusal (operation: unit -> 'T) =
    try
        operation () |> ignore
        None
    with LocalCandidate.Refused(code, _) -> Some code

// Pure readers and plans over bytes in memory: the same result on each operating system, so no PlatformSpecific marker.
[<Tests>]
let documents =
    testList "morphirup Linux documents" [
        for platform, expected in [ "linux-x64", Platform.LinuxX64; "linux-arm64", Platform.LinuxArm64 ] do
            test $"a preview.6 {platform} candidate with a tar-gzip archive and a morphir entry point is read" {
                let candidate = LocalComposedDocument.readReleaseCandidate (candidateFor platform "tar-gzip" "morphir") |> parsed
                Expect.equal candidate.Host.Platform expected "the platform is the manager platform to match"
                Expect.equal candidate.Host.EntryPoint.Target.Text "morphir" "the Unix entry point has no .exe"
            }
            test $"a preview.6 {platform} candidate that declares a ZIP archive is refused" {
                match LocalComposedDocument.readReleaseCandidate (candidateFor platform "zip" "morphir") with
                | Ok _ -> failtest $"A ZIP archive was accepted for {platform}."
                | Error error -> Expect.equal error.Path (DocumentPath.root.Child("archive").Child "format") "the archive format follows the platform"
            }
            test $"a preview.6 {platform} bundle with tar.gz assets is read" {
                let bundle = ReleaseBundleDocument.read (bundleFor platform ".tar.gz") |> parsed
                Expect.equal bundle.Platform expected "the bundle platform"
            }
            test $"a preview.5 {platform} candidate is refused with no conversion" {
                match LocalComposedDocument.readReleaseCandidate (candidateIn "0.1.0-preview.5" platform "tar-gzip" "morphir") with
                | Ok _ -> failtest $"A preview.5 {platform} candidate was read."
                | Error error -> Expect.equal error.Code ReaderCode.UnsupportedContractVersion "exact $schema match"
            }
        test "musl Linux platforms stay invalid in preview.6 candidates and bundles" {
            for platform in [ "linux-musl-x64"; "linux-musl-arm64" ] do
                Expect.isError (LocalComposedDocument.readReleaseCandidate (candidateFor platform "tar-gzip" "morphir")) $"{platform} candidate"
                Expect.isError (ReleaseBundleDocument.read (bundleFor platform ".tar.gz")) $"{platform} bundle"
        }
        test "Platform.isLocalToolchain accepts glibc Linux and refuses musl Linux and osx-x64" {
            Expect.isTrue (Platform.isLocalToolchain Platform.LinuxX64) "linux-x64"
            Expect.isTrue (Platform.isLocalToolchain Platform.LinuxArm64) "linux-arm64"
            Expect.isFalse (Platform.isLocalToolchain Platform.LinuxMuslX64) "linux-musl-x64"
            Expect.isFalse (Platform.isLocalToolchain Platform.LinuxMuslArm64) "linux-musl-arm64"
            Expect.isFalse (Platform.isLocalToolchain Platform.OsxX64) "osx-x64"
        }
        test "release planning accepts linux-x64 and linux-arm64 on matching managers only" {
            let x64Host = (LocalComposedDocument.readReleaseCandidate (candidateFor "linux-x64" "tar-gzip" "morphir") |> parsed).Host
            let arm64Host = (LocalComposedDocument.readReleaseCandidate (candidateFor "linux-arm64" "tar-gzip" "morphir") |> parsed).Host
            Expect.isOk (LocalCandidatePlanning.planRelease Platform.LinuxX64 (1UL <<< 30) x64Host) "native linux-x64"
            Expect.isOk (LocalCandidatePlanning.planRelease Platform.LinuxArm64 (1UL <<< 30) arm64Host) "native linux-arm64"
            Expect.equal (LocalCandidatePlanning.planRelease Platform.LinuxArm64 (1UL <<< 30) x64Host) (Error LocalCandidateRefusal.PlatformMismatch) "no x64 on arm64"
            Expect.equal (LocalCandidatePlanning.planRelease Platform.LinuxX64 (1UL <<< 30) arm64Host) (Error LocalCandidateRefusal.PlatformMismatch) "no arm64 on x64"
            Expect.equal (LocalCandidatePlanning.planRelease Platform.LinuxMuslX64 (1UL <<< 30) x64Host) (Error LocalCandidateRefusal.PlatformMismatch) "no glibc on musl"
        }
        test "historical preview.1 planning stays win-x64 only for Linux hosts" {
            for platform, name in [ Platform.LinuxX64, "linux-x64"; Platform.LinuxArm64, "linux-arm64" ] do
                let host = (LocalComposedDocument.readReleaseCandidate (candidateFor name "tar-gzip" "morphir") |> parsed).Host
                Expect.isError (LocalCandidatePlanning.plan platform (Some LocalConsent.LocalDeveloper) (1UL <<< 30) host) $"preview.1 rejects {name}"
        }
    ]

[<Tests>]
let gates =
    testList "morphirup Linux platform gates" [
        test "a Linux manager uses its process architecture while preserving musl refusal" {
            Expect.equal
                (Cli.executionPlatform Runtime.InteropServices.OSPlatform.Linux Runtime.InteropServices.Architecture.X64 (Some Platform.LinuxX64) [ "setup"; "--yes" ])
                (Some Platform.LinuxX64) "native linux-x64"
            Expect.equal
                (Cli.executionPlatform Runtime.InteropServices.OSPlatform.Linux Runtime.InteropServices.Architecture.Arm64 (Some Platform.LinuxArm64) [ "setup"; "--yes" ])
                (Some Platform.LinuxArm64) "native linux-arm64"
            Expect.equal
                (Cli.executionPlatform Runtime.InteropServices.OSPlatform.Linux Runtime.InteropServices.Architecture.X64 (Some Platform.LinuxArm64) [ "run"; "--"; "--version" ])
                (Some Platform.LinuxX64) "an x64 process under emulation uses x64"
            Expect.equal
                (Cli.executionPlatform Runtime.InteropServices.OSPlatform.Linux Runtime.InteropServices.Architecture.X64 (Some Platform.LinuxMuslX64) [ "setup"; "--yes" ])
                (Some Platform.LinuxMuslX64) "musl stays musl"
            Expect.equal
                (Cli.executionPlatform Runtime.InteropServices.OSPlatform.Linux Runtime.InteropServices.Architecture.Arm64 (Some Platform.LinuxMuslArm64) [ "setup"; "--yes" ])
                (Some Platform.LinuxMuslArm64) "musl arm64 stays musl arm64"
        }
        for platform, rid in [ Platform.LinuxX64, "linux-x64"; Platform.LinuxArm64, "linux-arm64" ] do
            testCaseTask $"release acquisition reads the {rid} bundle" (fun () -> task {
                let raw = bundleFor rid ".tar.gz"
                let bundle = ReleaseBundleDocument.read raw |> parsed
                let sums =
                    sha raw + $"  morphir-toolchain-{rid}.json\n"
                    + (bundle.Assets |> List.map (fun asset -> asset.Sha256.Text + "  " + asset.Name.Text + "\n") |> String.concat "")
                let transport = CountingTransport(Map.ofList [ $"morphir-toolchain-{rid}.json", raw; "SHA256SUMS", Encoding.UTF8.GetBytes sums ])
                let! inspected, _, _ = AcquisitionDelivery.inspectAsync transport platform "0.5.0-alpha.7" CancellationToken.None
                Expect.equal inspected.Platform platform "the release bundle of this platform"
                Expect.equal transport.Calls 2 "checksums and bundle only"
            })
            testCaseTask $"release setup on a {rid} manager passes the platform gate" (fun () -> task {
                use sandbox = TestSandbox.Create()
                let transport = CountingTransport Map.empty
                use input = new MemoryStream()
                use output = new MemoryStream()
                use errors = new StringWriter()
                let! exit =
                    Cli.runWithTransportAsync
                        { Out = output; Error = errors; CurrentDirectory = sandbox.Work; Platform = Some platform }
                        input [ "setup"; "--dry-run"; "--home"; Path.Combine(sandbox.Work, "home") ] transport CancellationToken.None
                let text = Encoding.UTF8.GetString(output.ToArray())
                Expect.equal exit 1 "the scripted transport has no assets"
                Expect.isFalse (text.Contains "setup.platform_mismatch") text
                Expect.isGreaterThan transport.Calls 0 "acquisition started"
            })
            testCaseTask $"explicit local setup on a {rid} manager passes the platform gate" (fun () -> task {
                use sandbox = TestSandbox.Create()
                let candidate = Path.Combine(sandbox.Work, "candidate.json")
                File.WriteAllBytes(candidate, Encoding.UTF8.GetBytes "{\"$schema\":\"https://morphir.finos.org/schemas/local-toolchains/0.1.0-preview.6/candidate.schema.json\",\"origin\":\"release-checksum\"}")
                use input = new MemoryStream()
                use output = new MemoryStream()
                use errors = new StringWriter()
                let home = Path.Combine(sandbox.Work, "home")
                let! exit =
                    Cli.runAsync
                        { Out = output; Error = errors; CurrentDirectory = sandbox.Work; Platform = Some platform }
                        input
                        [ "setup"; "--candidate"; candidate; "--local-archive"; Path.Combine(sandbox.Work, "host.tar.gz")
                          "--local-bundle"; Path.Combine(sandbox.Work, "bundle.json"); "--local-developer"; "--dry-run"; "--home"; home ]
                        CancellationToken.None
                let text = Encoding.UTF8.GetString(output.ToArray())
                Expect.equal exit 1 "the candidate is a release-checksum candidate"
                Expect.stringContains text "local.origin_mismatch" "the gate is lifted; the next check refuses"
                Expect.isFalse (Directory.Exists home) "no state"
            })
        for musl in [ Platform.LinuxMuslX64; Platform.LinuxMuslArm64 ] do
            testCaseTask $"release acquisition refuses {Platform.name musl} before a request" (fun () -> task {
                let transport = CountingTransport Map.empty
                let! code = task {
                    try
                        let! _ = AcquisitionDelivery.inspectAsync transport musl "0.5.0-alpha.7" CancellationToken.None
                        return None
                    with LocalCandidate.Refused(code, _) -> return Some code
                }
                Expect.equal code (Some "acquisition.platform_mismatch") "musl Linux is not delivered"
                Expect.equal transport.Calls 0 "no request"
            })
            testCaseTask $"release setup and local setup refuse {Platform.name musl}" (fun () -> task {
                use sandbox = TestSandbox.Create()
                let transport = CountingTransport Map.empty
                use input1 = new MemoryStream()
                use output1 = new MemoryStream()
                use errors1 = new StringWriter()
                let! exit1 =
                    Cli.runWithTransportAsync
                        { Out = output1; Error = errors1; CurrentDirectory = sandbox.Work; Platform = Some musl }
                        input1 [ "setup"; "--dry-run"; "--home"; Path.Combine(sandbox.Work, "home") ] transport CancellationToken.None
                Expect.equal exit1 1 "musl release setup refused"
                Expect.stringContains (Encoding.UTF8.GetString(output1.ToArray())) "setup.platform_mismatch" "release gate"
                Expect.equal transport.Calls 0 "no request"

                use input2 = new MemoryStream()
                use output2 = new MemoryStream()
                use errors2 = new StringWriter()
                let! exit2 =
                    Cli.runAsync
                        { Out = output2; Error = errors2; CurrentDirectory = sandbox.Work; Platform = Some musl }
                        input2
                        [ "setup"; "--candidate"; "c.json"; "--local-archive"; "a.tar.gz"; "--local-bundle"; "b.json"; "--local-developer"; "--dry-run"; "--home"; Path.Combine(sandbox.Work, "home") ]
                        CancellationToken.None
                Expect.equal exit2 1 "musl local setup refused"
                Expect.stringContains (Encoding.UTF8.GetString(output2.ToArray())) "local.platform_mismatch" "local gate"
            })
    ]
    |> testLabel "PlatformSpecific"

// Synthetic 64-byte ELF header for testing header validation.
let private elf (elfClass: byte) (elfData: byte) (fileType: uint16) (machine: uint16) =
    let bytes = Array.zeroCreate<byte> 64
    bytes[0] <- 0x7Fuy
    bytes[1] <- byte 'E'
    bytes[2] <- byte 'L'
    bytes[3] <- byte 'F'
    bytes[4] <- elfClass
    bytes[5] <- elfData
    bytes[6] <- 1uy // EV_CURRENT
    if elfData = 1uy then
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(16, 2), fileType)
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(18, 2), machine)
    else
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(16, 2), fileType)
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(18, 2), machine)
    bytes

let private elfClass64 = 2uy
let private elfClass32 = 1uy
let private elfDataLsb = 1uy
let private elfDataMsb = 2uy
let private etRel = 1us
let private etExec = 2us
let private etDyn = 3us
let private etCore = 4us
let private emX86_64 = 62us
let private emAarch64 = 183us

let private linuxRuntimeFiles (rid: string) entry (entryBytes: byte array) =
    let text (value: string) = Encoding.UTF8.GetBytes value
    [ entry, entryBytes, true
      "createdump", Array.create 16 1uy, true
      "morphir.dll", Array.create 16 2uy, false
      "libhostfxr.so", Array.create 16 3uy, false
      "libhostpolicy.so", Array.create 16 4uy, false
      "libcoreclr.so", Array.create 16 5uy, false
      "System.Private.CoreLib.dll", Array.create 16 6uy, false
      "FSharp.Core.dll", Array.create 16 7uy, false
      "FSharp.Compiler.Service.dll", Array.create 16 8uy, false
      "Morphir.CodeGeneration.FSharp.dll", Array.create 16 9uy, false
      "morphir.runtimeconfig.json", text "{\"runtimeOptions\":{\"includedFrameworks\":[{\"name\":\"Microsoft.NETCore.App\",\"version\":\"11.0.0\"}]}}", false
      "morphir.deps.json", text $"{{\"runtimeTarget\":{{\"name\":\".NETCoreApp,Version=v11.0/{rid}\"}}}}", false ]

let private tarGz (files: (string * byte array * bool) list) =
    use output = new MemoryStream()
    do
        use gzip = new GZipStream(output, CompressionLevel.Fastest, true)
        use tar = new TarWriter(gzip, TarEntryFormat.Ustar, false)
        for name, bytes, executable in files do
            let entry = UstarTarEntry(TarEntryType.RegularFile, name)
            entry.Mode <-
                if executable then enum<UnixFileMode> 0o755 else enum<UnixFileMode> 0o644
            entry.DataStream <- new MemoryStream(bytes)
            tar.WriteEntry entry
    output.ToArray()

let private zip (files: (string * byte array * bool) list) =
    use output = new MemoryStream()
    do
        use archive = new ZipArchive(output, ZipArchiveMode.Create, true)
        for name, bytes, _ in files do
            use stream = archive.CreateEntry(name).Open()
            stream.Write bytes
    output.ToArray()

let private hostCandidate platform entry (files: (string * byte array * bool) list) (archive: byte array) : LocalHostCandidate =
    let binding (path: string) (bytes: byte array) : TargetBinding =
        { Target = TargetPath.tryParse path |> parsed; Sha256 = Sha256.ofBytes bytes }
    let entryBytes = files |> List.pick (fun (name, bytes, _) -> if name = entry then Some bytes else None)
    { ManifestSha256 = Sha256.ofBytes [| 1uy |]
      Host = { Implementation = Token.tryParse "dotnet" |> parsed; Deployment = Token.tryParse "self-contained" |> parsed; Version = SemVer.tryParse "0.5.0-alpha.7" |> parsed }
      Platform = platform
      SourceCommit = NonBlankText.tryParse (String('c', 40)) |> parsed
      BuildIdentity = NonBlankText.tryParse "synthetic-unit-only" |> parsed
      ArchiveSha256 = Sha256.ofBytes archive
      ArchiveBytes = uint64 archive.Length
      EntryPoint = binding entry entryBytes
      Files = files |> List.map (fun (name, bytes, _) -> { Artifact = binding name bytes; Bytes = uint64 bytes.Length }) }

let private inspect (archive: byte array) candidate =
    refusal (fun () ->
        use source = new MemoryStream(archive, false)
        LocalInstallation.validateArchive source candidate ignore CancellationToken.None)

[<Tests>]
let hostArchives =
    testList "morphirup Linux host archives" [
        for platform, rid, machine, wrongMachine in
            [ Platform.LinuxX64, "linux-x64", emX86_64, emAarch64
              Platform.LinuxArm64, "linux-arm64", emAarch64, emX86_64 ] do
            for fileType, kind in [ etExec, "ET_EXEC"; etDyn, "ET_DYN PIE" ] do
                test $"a tar.gz closure with a {rid} {kind} ELF64 entry point passes inspection" {
                    let files = linuxRuntimeFiles rid "morphir" (elf elfClass64 elfDataLsb fileType machine)
                    let archive = tarGz files
                    Expect.equal (inspect archive (hostCandidate platform "morphir" files archive)) None "the closure is complete and native"
                }
            test $"wrong-architecture ELF entry point is refused on {rid}" {
                let files = linuxRuntimeFiles rid "morphir" (elf elfClass64 elfDataLsb etDyn wrongMachine)
                let archive = tarGz files
                Expect.equal (inspect archive (hostCandidate platform "morphir" files archive)) (Some "local.platform_mismatch") "architecture mismatch"
            }
            test $"32-bit ELF entry point is refused on {rid}" {
                let files = linuxRuntimeFiles rid "morphir" (elf elfClass32 elfDataLsb etDyn machine)
                let archive = tarGz files
                Expect.equal (inspect archive (hostCandidate platform "morphir" files archive)) (Some "local.platform_mismatch") "32-bit ELF refused"
            }
            test $"big-endian ELF entry point is refused on {rid}" {
                let files = linuxRuntimeFiles rid "morphir" (elf elfClass64 elfDataMsb etDyn machine)
                let archive = tarGz files
                Expect.equal (inspect archive (hostCandidate platform "morphir" files archive)) (Some "local.platform_mismatch") "big-endian ELF refused"
            }
            for nonExec, label in [ etRel, "ET_REL"; etCore, "ET_CORE" ] do
                test $"{label} ELF entry point is refused on {rid}" {
                    let files = linuxRuntimeFiles rid "morphir" (elf elfClass64 elfDataLsb nonExec machine)
                    let archive = tarGz files
                    Expect.equal (inspect archive (hostCandidate platform "morphir" files archive)) (Some "local.platform_mismatch") $"{label} is not executable"
                }
            test $"truncated ELF header is refused on {rid}" {
                let short = (elf elfClass64 elfDataLsb etDyn machine)[0..31]
                let files = linuxRuntimeFiles rid "morphir" short
                let archive = tarGz files
                Expect.equal (inspect archive (hostCandidate platform "morphir" files archive)) (Some "local.platform_mismatch") "truncated header"
            }
            test $"Mach-O entry point is refused on {rid}" {
                let machO = Array.zeroCreate<byte> 64
                BitConverter.GetBytes(0xFEEDFACFu).CopyTo(machO, 0)
                BitConverter.GetBytes(0x0100000Cu).CopyTo(machO, 4)
                BitConverter.GetBytes(2u).CopyTo(machO, 12)
                let files = linuxRuntimeFiles rid "morphir" machO
                let archive = tarGz files
                Expect.equal (inspect archive (hostCandidate platform "morphir" files archive)) (Some "local.platform_mismatch") "Mach-O refused on Linux"
            }
            test $"PE entry point is refused on {rid}" {
                let pe = Array.zeroCreate<byte> 64
                pe[0] <- byte 'M'
                pe[1] <- byte 'Z'
                let files = linuxRuntimeFiles rid "morphir" pe
                let archive = tarGz files
                Expect.equal (inspect archive (hostCandidate platform "morphir" files archive)) (Some "local.platform_mismatch") "PE refused on Linux"
            }
            for missingSo in [ "libhostfxr.so"; "libhostpolicy.so"; "libcoreclr.so" ] do
                test $"missing {missingSo} is refused on {rid}" {
                    let files =
                        linuxRuntimeFiles rid "morphir" (elf elfClass64 elfDataLsb etDyn machine)
                        |> List.filter (fun (name, _, _) -> name <> missingSo)
                    let archive = tarGz files
                    Expect.equal (inspect archive (hostCandidate platform "morphir" files archive)) (Some "local.launch_structure") $"missing {missingSo}"
                }
            test $"an entry point named morphir.exe is refused on {rid}" {
                let files = linuxRuntimeFiles rid "morphir.exe" (elf elfClass64 elfDataLsb etDyn machine)
                let archive = tarGz files
                Expect.equal (inspect archive (hostCandidate platform "morphir.exe" files archive)) (Some "local.launch_structure") "the Unix entry point"
            }
            test $"a ZIP archive is refused for a {rid} candidate" {
                let files = linuxRuntimeFiles rid "morphir" (elf elfClass64 elfDataLsb etDyn machine)
                let archive = zip files
                Expect.equal (inspect archive (hostCandidate platform "morphir" files archive)) (Some "local.archive_format") "tar.gz required"
            }
        test "wrong runtimeTarget in morphir.deps.json is refused on linux-x64" {
            let files = linuxRuntimeFiles "linux-arm64" "morphir" (elf elfClass64 elfDataLsb etDyn emX86_64)
            let archive = tarGz files
            Expect.equal (inspect archive (hostCandidate Platform.LinuxX64 "morphir" files archive)) (Some "local.platform_mismatch") "deps target must match platform"
        }
    ]
    |> testLabel "PlatformSpecific"

[<Tests>]
let installedModes =
    testList "morphirup Linux installed modes" [
        for platform, rid, machine in [ Platform.LinuxX64, "linux-x64", emX86_64; Platform.LinuxArm64, "linux-arm64", emAarch64 ] do
            test $"extraction keeps executable modes and ELF bytes on {rid} and closure check requires executable entry" {
                if OperatingSystem.IsWindows() then skiptest "Unix file modes."
                use sandbox = TestSandbox.Create()
                let entryBytes = elf elfClass64 elfDataLsb etDyn machine
                let files = linuxRuntimeFiles rid "morphir" entryBytes
                let archive = tarGz files
                let candidate = hostCandidate platform "morphir" files archive
                let folder = Path.Combine(sandbox.Work, "host-" + rid)
                Directory.CreateDirectory folder |> ignore
                do
                    use source = new MemoryStream(archive, false)
                    use root = Morphir.Extensions.Installation.SafeDirectory.Open(folder, false)
                    LocalInstallation.extractHost source candidate root CancellationToken.None
                let mode name = File.GetUnixFileMode(Path.Combine(folder, name))
                Expect.isTrue (mode "morphir" &&& UnixFileMode.UserExecute = UnixFileMode.UserExecute) "entry point is executable"
                Expect.isTrue (mode "createdump" &&& UnixFileMode.UserExecute = UnixFileMode.UserExecute) "createdump is executable"
                Expect.equal (mode "libcoreclr.so" &&& (UnixFileMode.UserExecute ||| UnixFileMode.GroupExecute ||| UnixFileMode.OtherExecute)) (enum<UnixFileMode> 0) "shared library is not executable"
                Expect.equal (File.ReadAllBytes(Path.Combine(folder, "morphir"))) entryBytes "ELF bytes are unchanged"
                let check () =
                    refusal (fun () ->
                        use root = Morphir.Extensions.Installation.SafeDirectory.Open(folder, false)
                        LocalInstallation.checkFolder root candidate true CancellationToken.None)
                Expect.equal (check ()) None "the installed closure is complete"
                File.SetUnixFileMode(Path.Combine(folder, "morphir"), enum<UnixFileMode> 0o644)
                Expect.equal (check ()) (Some "local.launch_structure") "an entry point without its executable mode is refused"
            }
    ]
    |> testLabel "PlatformSpecific"

[<Tests>]
let preview5HomeAdmission =
    testList "morphirup Linux preview.5 Home admission" [
        for platform, rid in [ Platform.LinuxX64, "linux-x64"; Platform.LinuxArm64, "linux-arm64" ] do
            testCaseTask $"setup admits a preview.5 Home on {rid} without reading its generation" (fun () -> task {
                use sandbox = TestSandbox.Create()
                let home, _ = ReleaseSetupTests.earlierHomeAt (Path.Combine(sandbox.Work, "home-preview5")) "0.1.0-preview.5"
                use input = new MemoryStream()
                use output = new MemoryStream()
                use errors = new StringWriter()
                let! exit =
                    Cli.runAsync
                        { Out = output; Error = errors; CurrentDirectory = sandbox.Work; Platform = Some platform }
                        input
                        [ "setup"; "--candidate"; Path.Combine(sandbox.Work, "absent.json"); "--local-archive"; "a.tar.gz"
                          "--local-bundle"; "b.json"; "--local-developer"; "--dry-run"; "--home"; home ]
                        CancellationToken.None
                let text = Encoding.UTF8.GetString(output.ToArray())
                Expect.equal exit 1 text
                Expect.stringContains text "local.io_refused" "the next check after Home admission"
                Expect.isFalse (text.Contains "generation_invalid") "the earlier preview.5 generation is not read"
            })
            testCaseTask $"show, select and run refuse a preview.5 Home on {rid} with local.setup_required" (fun () -> task {
                use sandbox = TestSandbox.Create()
                let home, generation = ReleaseSetupTests.earlierHomeAt (Path.Combine(sandbox.Work, "home-preview5")) "0.1.0-preview.5"
                let runCli args = task {
                    use input = new MemoryStream()
                    use output = new MemoryStream()
                    use errors = new StringWriter()
                    let! exit =
                        Cli.runAsync
                            { Out = output; Error = errors; CurrentDirectory = sandbox.Work; Platform = Some platform }
                            input args CancellationToken.None
                    return exit, Encoding.UTF8.GetString(output.ToArray()), errors.ToString()
                }
                let! exitShow, outShow, _ = runCli [ "show"; "--home"; home ]
                Expect.equal exitShow 1 outShow
                Expect.stringContains outShow "local.setup_required" "show refuses preview.5"
                Expect.stringContains outShow "0.1.0-preview.5" "names preview.5"
                Expect.stringContains outShow "0.1.0-preview.6" "names preview.6"

                let! exitSelect, outSelect, _ = runCli [ "select"; "--generation"; generation; "--home"; home ]
                Expect.equal exitSelect 1 outSelect
                Expect.stringContains outSelect "local.setup_required" "select refuses preview.5"

                let! exitRun, _, errRun = runCli [ "run"; "--home"; home; "--"; "--version" ]
                Expect.equal exitRun 1 errRun
                Expect.stringContains errRun "local.setup_required" "run refuses preview.5"
            })
    ]
    |> testLabel "PlatformSpecific"
