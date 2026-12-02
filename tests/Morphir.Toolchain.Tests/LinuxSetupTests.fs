// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
/// Controls for morphirup on GNU/Linux (linux-x64 and linux-arm64): the preview.6 documents with tar.gz host
/// archives, the platform gates (refusing musl), ELF64 header validation (x86-64 and ARM64, ET_EXEC and ET_DYN),
/// native .so runtime closure checks, executable modes of an installed host, and admitting preview.5 Homes on setup.
/// Synthetic inputs come from <see cref="LinuxToolchainMother"/> and <see cref="LinuxToolchainBuilder"/>.
/// The real producer output is proven by the native journey, not by these tests.
module Morphir.Toolchain.Tests.LinuxSetupTests

open System
open System.IO
open System.Net.Http
open System.Text
open System.Threading
open Expecto
open Morphir.Toolchain
open Morphir.Toolchain.IO
open Morphir.TestSupport
open Morphirup
open Morphir.Toolchain.Tests.LinuxToolchainBuilder
open Morphir.Toolchain.Tests.LinuxToolchainMother

let private parsed =
    function
    | Ok value -> value
    | Error error -> failtestf "Bad unit input: %A" error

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

let private inspectClosure (closure: BuiltHostClosure) =
    refusal (fun () ->
        use source = new MemoryStream(closure.Archive, false)
        LocalInstallation.validateArchive source closure.Candidate ignore CancellationToken.None)

// Pure readers and plans over bytes in memory: the same result on each operating system, so no PlatformSpecific marker.
[<Tests>]
let documents =
    testList "morphirup Linux documents" [
        for platform in [ Platform.LinuxX64; Platform.LinuxArm64 ] do
            let rid = Platform.name platform
            let baseCandidate = linuxCandidateDoc platform
            let baseBundle = linuxBundleDoc platform
            test $"a preview.6 {rid} candidate with a tar-gzip archive and a morphir entry point is read" {
                let candidate = baseCandidate |> buildCandidateJson |> LocalComposedDocument.readReleaseCandidate |> parsed
                Expect.equal candidate.Host.Platform platform "the platform is the manager platform to match"
                Expect.equal candidate.Host.EntryPoint.Target.Text "morphir" "the Unix entry point has no .exe"
            }
            test $"a preview.6 {rid} candidate that declares a ZIP archive is refused" {
                match baseCandidate |> withArchiveFormat "zip" |> buildCandidateJson |> LocalComposedDocument.readReleaseCandidate with
                | Ok _ -> failtest $"A ZIP archive was accepted for {rid}."
                | Error error -> Expect.equal error.Path (DocumentPath.root.Child("archive").Child "format") "the archive format follows the platform"
            }
            test $"a preview.6 {rid} bundle with tar.gz assets is read" {
                let bundle = baseBundle |> buildBundleJson |> ReleaseBundleDocument.read |> parsed
                Expect.equal bundle.Platform platform "the bundle platform"
            }
            test $"a preview.5 {rid} candidate is refused with no conversion" {
                match baseCandidate |> withFamily "0.1.0-preview.5" |> buildCandidateJson |> LocalComposedDocument.readReleaseCandidate with
                | Ok _ -> failtest $"A preview.5 {rid} candidate was read."
                | Error error -> Expect.equal error.Code ReaderCode.UnsupportedContractVersion "exact $schema match"
            }
        test "musl Linux platforms stay invalid in preview.6 candidates and bundles" {
            for musl in [ Platform.LinuxMuslX64; Platform.LinuxMuslArm64 ] do
                let rid = Platform.name musl
                Expect.isError (linuxCandidateDoc musl |> buildCandidateJson |> LocalComposedDocument.readReleaseCandidate) $"{rid} candidate"
                Expect.isError (linuxBundleDoc musl |> buildBundleJson |> ReleaseBundleDocument.read) $"{rid} bundle"
        }
        test "Platform.isLocalToolchain accepts glibc Linux and refuses musl Linux and osx-x64" {
            Expect.isTrue (Platform.isLocalToolchain Platform.LinuxX64) "linux-x64"
            Expect.isTrue (Platform.isLocalToolchain Platform.LinuxArm64) "linux-arm64"
            Expect.isFalse (Platform.isLocalToolchain Platform.LinuxMuslX64) "linux-musl-x64"
            Expect.isFalse (Platform.isLocalToolchain Platform.LinuxMuslArm64) "linux-musl-arm64"
            Expect.isFalse (Platform.isLocalToolchain Platform.OsxX64) "osx-x64"
        }
        test "release planning accepts linux-x64 and linux-arm64 on matching managers only" {
            let x64Host = (linuxX64CandidateDoc |> buildCandidateJson |> LocalComposedDocument.readReleaseCandidate |> parsed).Host
            let arm64Host = (linuxArm64CandidateDoc |> buildCandidateJson |> LocalComposedDocument.readReleaseCandidate |> parsed).Host
            Expect.isOk (LocalCandidatePlanning.planRelease Platform.LinuxX64 (1UL <<< 30) x64Host) "native linux-x64"
            Expect.isOk (LocalCandidatePlanning.planRelease Platform.LinuxArm64 (1UL <<< 30) arm64Host) "native linux-arm64"
            Expect.equal (LocalCandidatePlanning.planRelease Platform.LinuxArm64 (1UL <<< 30) x64Host) (Error LocalCandidateRefusal.PlatformMismatch) "no x64 on arm64"
            Expect.equal (LocalCandidatePlanning.planRelease Platform.LinuxX64 (1UL <<< 30) arm64Host) (Error LocalCandidateRefusal.PlatformMismatch) "no arm64 on x64"
            Expect.equal (LocalCandidatePlanning.planRelease Platform.LinuxMuslX64 (1UL <<< 30) x64Host) (Error LocalCandidateRefusal.PlatformMismatch) "no glibc on musl"
        }
        test "historical preview.1 planning stays win-x64 only for Linux hosts" {
            for platform in [ Platform.LinuxX64; Platform.LinuxArm64 ] do
                let host = (linuxCandidateDoc platform |> buildCandidateJson |> LocalComposedDocument.readReleaseCandidate |> parsed).Host
                Expect.isError (LocalCandidatePlanning.plan platform (Some LocalConsent.LocalDeveloper) (1UL <<< 30) host) $"preview.1 rejects {Platform.name platform}"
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
        for platform in [ Platform.LinuxX64; Platform.LinuxArm64 ] do
            let rid = Platform.name platform
            testCaseTask $"release acquisition reads the {rid} bundle" (fun () -> task {
                let bundleName, raw, sums = releaseBundleWithChecksums platform
                let transport = CountingTransport(Map.ofList [ bundleName, raw; "SHA256SUMS", sums ])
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
                File.WriteAllBytes(candidate, releaseChecksumCandidateJson platform)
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

[<Tests>]
let hostArchives =
    testList "morphirup Linux host archives" [
        for baseClosure, pieSpec, execElf, wrongArchElf in
            [ linuxX64HostClosure, linuxX64PieElfSpec, linuxX64ExecElf, linuxArm64PieElf
              linuxArm64HostClosure, linuxArm64PieElfSpec, linuxArm64ExecElf, linuxX64PieElf ] do
            let rid = Platform.name baseClosure.Platform
            test $"a tar.gz closure with a {rid} ET_DYN PIE ELF64 entry point passes inspection" {
                let closure = baseClosure |> buildHostClosure
                Expect.equal (inspectClosure closure) None "the closure is complete and native"
            }
            test $"a tar.gz closure with a {rid} ET_EXEC ELF64 entry point passes inspection" {
                let closure = baseClosure |> withEntryBytes execElf |> buildHostClosure
                Expect.equal (inspectClosure closure) None "the closure is complete and native"
            }
            test $"wrong-architecture ELF entry point is refused on {rid}" {
                let closure = baseClosure |> withEntryBytes wrongArchElf |> buildHostClosure
                Expect.equal (inspectClosure closure) (Some "local.platform_mismatch") "architecture mismatch"
            }
            test $"32-bit ELF entry point is refused on {rid}" {
                let elf32 = pieSpec |> withElfClass ElfClass32 |> buildElf
                let closure = baseClosure |> withEntryBytes elf32 |> buildHostClosure
                Expect.equal (inspectClosure closure) (Some "local.platform_mismatch") "32-bit ELF refused"
            }
            test $"big-endian ELF entry point is refused on {rid}" {
                let bigEndian = pieSpec |> withElfData ElfDataMsb |> buildElf
                let closure = baseClosure |> withEntryBytes bigEndian |> buildHostClosure
                Expect.equal (inspectClosure closure) (Some "local.platform_mismatch") "big-endian ELF refused"
            }
            for nonExec, label in [ EtRel, "ET_REL"; EtCore, "ET_CORE" ] do
                test $"{label} ELF entry point is refused on {rid}" {
                    let invalidElf = pieSpec |> withElfType nonExec |> buildElf
                    let closure = baseClosure |> withEntryBytes invalidElf |> buildHostClosure
                    Expect.equal (inspectClosure closure) (Some "local.platform_mismatch") $"{label} is not executable"
                }
            test $"truncated ELF header is refused on {rid}" {
                let truncated = pieSpec |> truncatedTo 32 |> buildElf
                let closure = baseClosure |> withEntryBytes truncated |> buildHostClosure
                Expect.equal (inspectClosure closure) (Some "local.platform_mismatch") "truncated header"
            }
            test $"Mach-O entry point is refused on {rid}" {
                let closure = baseClosure |> withEntryBytes machOArm64Image |> buildHostClosure
                Expect.equal (inspectClosure closure) (Some "local.platform_mismatch") "Mach-O refused on Linux"
            }
            test $"PE entry point is refused on {rid}" {
                let closure = baseClosure |> withEntryBytes windowsPeImage |> buildHostClosure
                Expect.equal (inspectClosure closure) (Some "local.platform_mismatch") "PE refused on Linux"
            }
            for missingSo in [ "libhostfxr.so"; "libhostpolicy.so"; "libcoreclr.so" ] do
                test $"missing {missingSo} is refused on {rid}" {
                    let closure = baseClosure |> withoutFile missingSo |> buildHostClosure
                    Expect.equal (inspectClosure closure) (Some "local.launch_structure") $"missing {missingSo}"
                }
            test $"an entry point named morphir.exe is refused on {rid}" {
                let closure = baseClosure |> withEntryName "morphir.exe" |> buildHostClosure
                Expect.equal (inspectClosure closure) (Some "local.launch_structure") "the Unix entry point"
            }
            test $"a ZIP archive is refused for a {rid} candidate" {
                let closure = baseClosure |> packagedAs ArchivePackaging.Zip |> buildHostClosure
                Expect.equal (inspectClosure closure) (Some "local.archive_format") "tar.gz required"
            }
        test "wrong runtimeTarget in morphir.deps.json is refused on linux-x64" {
            let closure = linuxX64HostClosure |> withDepsTargetRid "linux-arm64" |> buildHostClosure
            Expect.equal (inspectClosure closure) (Some "local.platform_mismatch") "deps target must match platform"
        }
    ]
    |> testLabel "PlatformSpecific"

[<Tests>]
let installedModes =
    testList "morphirup Linux installed modes" [
        for baseClosure in [ linuxX64HostClosure; linuxArm64HostClosure ] do
            let rid = Platform.name baseClosure.Platform
            test $"extraction keeps executable modes and ELF bytes on {rid} and closure check requires executable entry" {
                if OperatingSystem.IsWindows() then skiptest "Unix file modes."
                use sandbox = TestSandbox.Create()
                let closure = baseClosure |> buildHostClosure
                let folder = Path.Combine(sandbox.Work, "host-" + rid)
                Directory.CreateDirectory folder |> ignore
                do
                    use source = new MemoryStream(closure.Archive, false)
                    use root = Morphir.Extensions.Installation.SafeDirectory.Open(folder, false)
                    LocalInstallation.extractHost source closure.Candidate root CancellationToken.None
                let mode name = File.GetUnixFileMode(Path.Combine(folder, name))
                Expect.isTrue (mode "morphir" &&& UnixFileMode.UserExecute = UnixFileMode.UserExecute) "entry point is executable"
                Expect.isTrue (mode "createdump" &&& UnixFileMode.UserExecute = UnixFileMode.UserExecute) "createdump is executable"
                Expect.equal (mode "libcoreclr.so" &&& (UnixFileMode.UserExecute ||| UnixFileMode.GroupExecute ||| UnixFileMode.OtherExecute)) (enum<UnixFileMode> 0) "shared library is not executable"
                Expect.equal (File.ReadAllBytes(Path.Combine(folder, "morphir"))) closure.EntryBytes "ELF bytes are unchanged"
                let check () =
                    refusal (fun () ->
                        use root = Morphir.Extensions.Installation.SafeDirectory.Open(folder, false)
                        LocalInstallation.checkFolder root closure.Candidate true CancellationToken.None)
                Expect.equal (check ()) None "the installed closure is complete"
                File.SetUnixFileMode(Path.Combine(folder, "morphir"), enum<UnixFileMode> 0o644)
                Expect.equal (check ()) (Some "local.launch_structure") "an entry point without its executable mode is refused"
            }
    ]
    |> testLabel "PlatformSpecific"

[<Tests>]
let preview5HomeAdmission =
    testList "morphirup Linux preview.5 Home admission" [
        for platform in [ Platform.LinuxX64; Platform.LinuxArm64 ] do
            let rid = Platform.name platform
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
