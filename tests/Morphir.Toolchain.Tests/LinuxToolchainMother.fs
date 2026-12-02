// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
namespace Morphir.Toolchain.Tests

open System
open System.Buffers.Binary
open System.Formats.Tar
open System.IO
open System.IO.Compression
open System.Text
open Morphir.Toolchain

/// <summary>
/// Test-data builders for synthetic GNU/Linux local-toolchain candidates, release bundles, ELF64 entry images, and
/// self-contained host closures. Tests start from a named case in <see cref="LinuxToolchainMother"/> and apply small
/// variations here rather than constructing raw JSON, headers, or archive inventories inline.
/// </summary>
module LinuxToolchainBuilder =

    [<Literal>]
    let ElfClass32 = 1uy

    [<Literal>]
    let ElfClass64 = 2uy

    [<Literal>]
    let ElfDataLsb = 1uy

    [<Literal>]
    let ElfDataMsb = 2uy

    [<Literal>]
    let EtRel = 1us

    [<Literal>]
    let EtExec = 2us

    [<Literal>]
    let EtDyn = 3us

    [<Literal>]
    let EtCore = 4us

    [<Literal>]
    let EmX86_64 = 62us

    [<Literal>]
    let EmAarch64 = 183us

    let private parsed =
        function
        | Ok value -> value
        | Error error -> failwithf "Invalid synthetic test builder input: %A" error

    /// Parameters for a synthetic ELF header image.
    type ElfHeaderSpec = {
        Class: byte
        Data: byte
        FileType: uint16
        Machine: uint16
        Length: int
    }

    let elf64 (machine: uint16) : ElfHeaderSpec = {
        Class = ElfClass64
        Data = ElfDataLsb
        FileType = EtDyn
        Machine = machine
        Length = 64
    }

    let withElfClass elfClass (spec: ElfHeaderSpec) = { spec with Class = elfClass }
    let withElfData elfData (spec: ElfHeaderSpec) = { spec with Data = elfData }
    let withElfType fileType (spec: ElfHeaderSpec) = { spec with FileType = fileType }
    let withElfMachine machine (spec: ElfHeaderSpec) = { spec with Machine = machine }
    let truncatedTo length (spec: ElfHeaderSpec) = { spec with Length = length }

    let buildElf (spec: ElfHeaderSpec) : byte array =
        let full = Array.zeroCreate<byte> (max 64 spec.Length)
        full[0] <- 0x7Fuy
        full[1] <- byte 'E'
        full[2] <- byte 'L'
        full[3] <- byte 'F'
        full[4] <- spec.Class
        full[5] <- spec.Data
        full[6] <- 1uy // EV_CURRENT

        if spec.Data = ElfDataLsb then
            BinaryPrimitives.WriteUInt16LittleEndian(full.AsSpan(16, 2), spec.FileType)
            BinaryPrimitives.WriteUInt16LittleEndian(full.AsSpan(18, 2), spec.Machine)
        else
            BinaryPrimitives.WriteUInt16BigEndian(full.AsSpan(16, 2), spec.FileType)
            BinaryPrimitives.WriteUInt16BigEndian(full.AsSpan(18, 2), spec.Machine)

        if spec.Length < full.Length then full[0 .. spec.Length - 1] else full

    /// A synthetic 64-bit ARM64 Mach-O executable header for negative Linux entry-point checks.
    let buildMachOArm64Executable () : byte array =
        let bytes = Array.zeroCreate<byte> 64
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0, 4), 0xFEEDFACFu)
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), 0x0100000Cu)
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12, 4), 2u)
        bytes

    /// A synthetic PE MZ header for negative Linux entry-point checks.
    let buildPeHeader () : byte array =
        let bytes = Array.zeroCreate<byte> 64
        bytes[0] <- byte 'M'
        bytes[1] <- byte 'Z'
        bytes

    /// Parameters for a synthetic composed local-toolchains candidate JSON document.
    type CandidateDocSpec = {
        Family: string
        Origin: string
        Platform: string
        ArchiveFormat: string
        EntryPoint: string
        Version: string
    }

    let candidateDoc (platform: string) : CandidateDocSpec = {
        Family = ReleaseBundleDocument.family
        Origin = "local-developer"
        Platform = platform
        ArchiveFormat = "tar-gzip"
        EntryPoint = "morphir"
        Version = "0.5.0-alpha.7"
    }

    let withFamily family (spec: CandidateDocSpec) = { spec with Family = family }
    let withOrigin origin (spec: CandidateDocSpec) = { spec with Origin = origin }
    let withCandidatePlatform platform (spec: CandidateDocSpec) = { spec with Platform = platform }
    let withArchiveFormat format (spec: CandidateDocSpec) = { spec with ArchiveFormat = format }
    let withCandidateEntryPoint entry (spec: CandidateDocSpec) = { spec with EntryPoint = entry }

    let buildCandidateJson (spec: CandidateDocSpec) : byte array =
        Value.Object [
            "$schema", Value.String $"https://morphir.finos.org/schemas/local-toolchains/{spec.Family}/candidate.schema.json"
            "origin", Value.String spec.Origin
            "implementation", Value.String "dotnet"
            "deployment", Value.String "self-contained"
            "platform", Value.String spec.Platform
            "version", Value.String spec.Version
            "sourceRepository", Value.String "https://github.com/finos/morphir-dotnet"
            "sourceCommit", Value.String(String('c', 40))
            "buildIdentity", Value.String "synthetic-unit-only"
            "archive", Value.Object [ "format", Value.String spec.ArchiveFormat; "sha256", Value.String(String('a', 64)); "bytes", Value.Number "1024" ]
            "entryPoint", Value.Object [ "path", Value.String spec.EntryPoint; "sha256", Value.String(String('a', 64)) ]
            "files", Value.Array [ Value.Object [ "path", Value.String spec.EntryPoint; "sha256", Value.String(String('a', 64)); "bytes", Value.Number "64" ] ]
            "extensions",
            Value.Object [
                "selectionSha256", Value.String(String('d', 64))
                "frontendId", Value.String "org.finos.morphir.fsharp-frontend"
                "backendId", Value.String "org.finos.morphir.fsharp-backend"
            ]
        ]
        |> JsonText.toBytes

    /// Parameters for a synthetic local-toolchains release bundle JSON document.
    type BundleDocSpec = {
        Family: string
        Platform: string
        ArchiveExtension: string
        Version: string
    }

    let bundleDoc (platform: string) : BundleDocSpec = {
        Family = ReleaseBundleDocument.family
        Platform = platform
        ArchiveExtension = ".tar.gz"
        Version = "0.5.0-alpha.7"
    }

    let withBundleFamily family (spec: BundleDocSpec) = { spec with Family = family }
    let withBundleExtension ext (spec: BundleDocSpec) = { spec with ArchiveExtension = ext }

    let buildBundleJson (spec: BundleDocSpec) : byte array =
        let asset role =
            let name =
                match role with
                | "host-candidate" -> $"morphir-host-candidate-{spec.Platform}.json"
                | "selection" -> $"morphir-extensions-{spec.Platform}.json"
                | _ -> $"{role}-{spec.Platform}{spec.ArchiveExtension}"

            Value.Object [
                "name", Value.String name
                "url", Value.String $"{ReleaseBundleDocument.repository}/releases/download/v{spec.Version}/{name}"
                "bytes", Value.Number "3"
                "sha256", Value.String(String('a', 64))
                "role", Value.String role
            ]

        Value.Object [
            "$schema", Value.String $"https://morphir.finos.org/schemas/local-toolchains/{spec.Family}/bundle.schema.json"
            "version", Value.String spec.Version
            "sourceCommit", Value.String(String('b', 40))
            "platform", Value.String spec.Platform
            "assets", Value.Array(List.map asset ReleaseBundleDocument.roles)
        ]
        |> JsonText.toBytes

    /// Builds a valid SHA256SUMS body covering the bundle JSON and every asset it names.
    let buildChecksumsFor (bundleName: string) (rawBundle: byte array) : byte array =
        let bundle = ReleaseBundleDocument.read rawBundle |> parsed

        let body =
            (Sha256.ofBytes rawBundle).Text
            + $"  {bundleName}\n"
            + (bundle.Assets |> List.map (fun asset -> $"{asset.Sha256.Text}  {asset.Name.Text}\n") |> String.concat "")

        Encoding.UTF8.GetBytes body

    [<RequireQualifiedAccess>]
    type ArchivePackaging =
        | TarGz
        | Zip

    type ClosureFile = {
        Path: string
        Bytes: byte array
        Executable: bool
    }

    /// Parameters for a synthetic self-contained Linux host closure and its archive.
    type HostClosureSpec = {
        Platform: Platform
        EntryName: string
        EntryBytes: byte array
        DepsTargetRid: string
        Files: ClosureFile list
        Packaging: ArchivePackaging
    }

    type BuiltHostClosure = {
        Archive: byte array
        Candidate: LocalHostCandidate
        EntryBytes: byte array
    }

    let private depsJson (rid: string) =
        Encoding.UTF8.GetBytes $"{{\"runtimeTarget\":{{\"name\":\".NETCoreApp,Version=v11.0/{rid}\"}}}}"

    let private runtimeConfigJson =
        Encoding.UTF8.GetBytes "{\"runtimeOptions\":{\"includedFrameworks\":[{\"name\":\"Microsoft.NETCore.App\",\"version\":\"11.0.0\"}]}}"

    let hostClosure (platform: Platform) (entryBytes: byte array) : HostClosureSpec =
        let rid = Platform.name platform

        let files = [
            { Path = "morphir"; Bytes = entryBytes; Executable = true }
            { Path = "createdump"; Bytes = Array.create 16 1uy; Executable = true }
            { Path = "morphir.dll"; Bytes = Array.create 16 2uy; Executable = false }
            { Path = "libhostfxr.so"; Bytes = Array.create 16 3uy; Executable = false }
            { Path = "libhostpolicy.so"; Bytes = Array.create 16 4uy; Executable = false }
            { Path = "libcoreclr.so"; Bytes = Array.create 16 5uy; Executable = false }
            { Path = "System.Private.CoreLib.dll"; Bytes = Array.create 16 6uy; Executable = false }
            { Path = "FSharp.Core.dll"; Bytes = Array.create 16 7uy; Executable = false }
            { Path = "FSharp.Compiler.Service.dll"; Bytes = Array.create 16 8uy; Executable = false }
            { Path = "Morphir.CodeGeneration.FSharp.dll"; Bytes = Array.create 16 9uy; Executable = false }
            { Path = "morphir.runtimeconfig.json"; Bytes = runtimeConfigJson; Executable = false }
            { Path = "morphir.deps.json"; Bytes = depsJson rid; Executable = false }
        ]

        {
            Platform = platform
            EntryName = "morphir"
            EntryBytes = entryBytes
            DepsTargetRid = rid
            Files = files
            Packaging = ArchivePackaging.TarGz
        }

    let withEntryBytes (bytes: byte array) (spec: HostClosureSpec) =
        {
            spec with
                EntryBytes = bytes
                Files =
                    spec.Files
                    |> List.map (fun file -> if file.Path = spec.EntryName then { file with Bytes = bytes } else file)
        }

    let withEntryName (name: string) (spec: HostClosureSpec) =
        {
            spec with
                EntryName = name
                Files =
                    spec.Files
                    |> List.map (fun file -> if file.Path = spec.EntryName then { file with Path = name } else file)
        }

    let withoutFile (name: string) (spec: HostClosureSpec) =
        {
            spec with
                Files = spec.Files |> List.filter (fun file -> file.Path <> name)
        }

    let withDepsTargetRid (rid: string) (spec: HostClosureSpec) =
        {
            spec with
                DepsTargetRid = rid
                Files =
                    spec.Files
                    |> List.map (fun file ->
                        if file.Path = "morphir.deps.json" then { file with Bytes = depsJson rid } else file)
        }

    let packagedAs (packaging: ArchivePackaging) (spec: HostClosureSpec) = { spec with Packaging = packaging }

    let private packTarGz (files: ClosureFile list) =
        use output = new MemoryStream()

        do
            use gzip = new GZipStream(output, CompressionLevel.Fastest, true)
            use tar = new TarWriter(gzip, TarEntryFormat.Ustar, false)

            for file in files do
                let entry = UstarTarEntry(TarEntryType.RegularFile, file.Path)
                entry.Mode <- if file.Executable then enum<UnixFileMode> 0o755 else enum<UnixFileMode> 0o644
                entry.DataStream <- new MemoryStream(file.Bytes)
                tar.WriteEntry entry

        output.ToArray()

    let private packZip (files: ClosureFile list) =
        use output = new MemoryStream()

        do
            use archive = new ZipArchive(output, ZipArchiveMode.Create, true)

            for file in files do
                use stream = archive.CreateEntry(file.Path).Open()
                stream.Write file.Bytes

        output.ToArray()

    let buildHostClosure (spec: HostClosureSpec) : BuiltHostClosure =
        let archive =
            match spec.Packaging with
            | ArchivePackaging.TarGz -> packTarGz spec.Files
            | ArchivePackaging.Zip -> packZip spec.Files

        let binding (path: string) (bytes: byte array) : TargetBinding = {
            Target = TargetPath.tryParse path |> parsed
            Sha256 = Sha256.ofBytes bytes
        }

        let candidate: LocalHostCandidate = {
            ManifestSha256 = Sha256.ofBytes [| 1uy |]
            Host = {
                Implementation = Token.tryParse "dotnet" |> parsed
                Deployment = Token.tryParse "self-contained" |> parsed
                Version = SemVer.tryParse "0.5.0-alpha.7" |> parsed
            }
            Platform = spec.Platform
            SourceCommit = NonBlankText.tryParse (String('c', 40)) |> parsed
            BuildIdentity = NonBlankText.tryParse "synthetic-unit-only" |> parsed
            ArchiveSha256 = Sha256.ofBytes archive
            ArchiveBytes = uint64 archive.Length
            EntryPoint = binding spec.EntryName spec.EntryBytes
            Files =
                spec.Files
                |> List.map (fun file -> {
                    Artifact = binding file.Path file.Bytes
                    Bytes = uint64 file.Bytes.Length
                })
        }

        {
            Archive = archive
            Candidate = candidate
            EntryBytes = spec.EntryBytes
        }

/// <summary>
/// Named object-mother cases for GNU/Linux toolchain tests, backed by <see cref="LinuxToolchainBuilder"/>.
/// </summary>
module LinuxToolchainMother =
    open LinuxToolchainBuilder

    /// Valid preview.6 ELF64 PIE (ET_DYN) header specs for each supported Linux architecture.
    let linuxX64PieElfSpec = elf64 EmX86_64
    let linuxArm64PieElfSpec = elf64 EmAarch64

    /// Valid preview.6 ELF64 non-PIE (ET_EXEC) header specs.
    let linuxX64ExecElfSpec = linuxX64PieElfSpec |> withElfType EtExec
    let linuxArm64ExecElfSpec = linuxArm64PieElfSpec |> withElfType EtExec

    /// Built ELF64 entry images for positive and cross-architecture negative tests.
    let linuxX64PieElf = buildElf linuxX64PieElfSpec
    let linuxX64ExecElf = buildElf linuxX64ExecElfSpec
    let linuxArm64PieElf = buildElf linuxArm64PieElfSpec
    let linuxArm64ExecElf = buildElf linuxArm64ExecElfSpec

    /// Foreign executable headers for negative Linux host-archive checks.
    let machOArm64Image = buildMachOArm64Executable ()
    let windowsPeImage = buildPeHeader ()

    /// Named preview.6 candidate document specs.
    let linuxX64CandidateDoc = candidateDoc "linux-x64"
    let linuxArm64CandidateDoc = candidateDoc "linux-arm64"

    let linuxCandidateDoc platform =
        match platform with
        | Platform.LinuxX64 -> linuxX64CandidateDoc
        | Platform.LinuxArm64 -> linuxArm64CandidateDoc
        | other -> candidateDoc (Platform.name other)

    /// A preview.6 candidate declaring release-checksum origin, for testing local-route origin refusal.
    let releaseChecksumCandidateJson platform =
        linuxCandidateDoc platform |> withOrigin "release-checksum" |> buildCandidateJson

    /// Named preview.6 release bundle specs.
    let linuxX64BundleDoc = bundleDoc "linux-x64"
    let linuxArm64BundleDoc = bundleDoc "linux-arm64"

    let linuxBundleDoc platform =
        match platform with
        | Platform.LinuxX64 -> linuxX64BundleDoc
        | Platform.LinuxArm64 -> linuxArm64BundleDoc
        | other -> bundleDoc (Platform.name other)

    /// A valid preview.6 bundle and its matching SHA256SUMS bytes for release acquisition tests.
    let releaseBundleWithChecksums (platform: Platform) =
        let name = ReleaseBundleDocument.fileName platform
        let raw = linuxBundleDoc platform |> buildBundleJson
        let sums = buildChecksumsFor name raw
        name, raw, sums

    /// Named canonical self-contained Linux host closures (valid PIE ELF64 + .so runtime files + tar.gz).
    let linuxX64HostClosure = hostClosure Platform.LinuxX64 linuxX64PieElf
    let linuxArm64HostClosure = hostClosure Platform.LinuxArm64 linuxArm64PieElf

    let linuxHostClosure platform =
        match platform with
        | Platform.LinuxX64 -> linuxX64HostClosure
        | Platform.LinuxArm64 -> linuxArm64HostClosure
        | other -> invalidArg (nameof platform) $"Not a supported GNU/Linux toolchain platform: {Platform.name other}"
