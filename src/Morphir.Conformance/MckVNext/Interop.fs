// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
namespace Morphir.Conformance.MckVNext

open System
open System.Collections.Generic
open System.Diagnostics.CodeAnalysis
open System.IO
open System.Runtime.InteropServices
open System.Text
open System.Text.Json

/// <summary>Result of a CLI command execution for C# callers, separating stdout JSON/output, stderr diagnostics, and exit code.</summary>
[<Sealed>]
type MckVNextCommandResult internal (exitCode: int, output: string, diagnostics: string list) =
    /// <summary>Exit code: 0 on qualified success, 1 on validation/verification/runtime failure, 2 on usage error.</summary>
    member _.ExitCode = exitCode

    /// <summary>Command output written to stdout (empty when no stdout output is produced).</summary>
    member _.Output = output

    /// <summary>Diagnostic lines written to stderr.</summary>
    member _.Diagnostics: IReadOnlyList<string> = List.toArray diagnostics :> IReadOnlyList<string>

    override _.ToString() = $"exit {exitCode}"

/// <summary>C#-friendly boundary API for MCK vNext operations in <c>Morphir.Conformance</c>.</summary>
[<AbstractClass; Sealed>]
type MckVNextApi private () =
    /// <summary>For C# callers: loads and validates a <c>.mck</c> file or kit directory offline.</summary>
    static member TryLoadAndCheckKit
        (
            path: string | null,
            vocabPath: string | null,
            [<Out; MaybeNullWhen(false)>] kit: byref<LoadedMckKit>,
            [<Out; MaybeNullWhen(true)>] diagnostics: byref<IReadOnlyList<MckDiagnostic>>
        ) : bool =
        match path with
        | null ->
            kit <- Unchecked.defaultof<LoadedMckKit>
            diagnostics <- [| { Code = "mck.usage"; Path = ""; Line = 0; Message = "Kit path is required." } |] :> IReadOnlyList<MckDiagnostic>
            false
        | text when String.IsNullOrWhiteSpace text ->
            kit <- Unchecked.defaultof<LoadedMckKit>
            diagnostics <- [| { Code = "mck.usage"; Path = ""; Line = 0; Message = "Kit path is required." } |] :> IReadOnlyList<MckDiagnostic>
            false
        | validPath ->
            match MckParser.loadAndCheckKit (validPath, vocabPath) with
            | Ok loaded ->
                kit <- loaded
                diagnostics <- Unchecked.defaultof<IReadOnlyList<MckDiagnostic>>
                true
            | Error errs ->
                kit <- Unchecked.defaultof<LoadedMckKit>
                diagnostics <- (List.toArray errs :> IReadOnlyList<MckDiagnostic>)
                false

    /// <summary>For C# callers: parses a <c>claims.toml</c> or <c>claims.json</c> file with exact prerelease schema matching.</summary>
    static member TryParseClaimsFile
        (
            path: string | null,
            [<Out; MaybeNullWhen(false)>] claims: byref<CapabilityClaimSet>,
            [<Out; MaybeNullWhen(true)>] error: byref<string>
        ) : bool =
        match path with
        | null ->
            claims <- Unchecked.defaultof<CapabilityClaimSet>
            error <- "Claims file path is required."
            false
        | text when String.IsNullOrWhiteSpace text ->
            claims <- Unchecked.defaultof<CapabilityClaimSet>
            error <- "Claims file path is required."
            false
        | validPath ->
            match CapabilityResolution.parseClaimsFile validPath with
            | Ok parsed ->
                claims <- parsed
                error <- Unchecked.defaultof<string>
                true
            | Error msg ->
                claims <- Unchecked.defaultof<CapabilityClaimSet>
                error <- msg
                false

    /// <summary>For C# callers: builds a claim set from explicit include/exclude capability strings.</summary>
    static member TryBuildClaims
        (
            includeIds: IReadOnlyList<string>,
            excludeIds: IReadOnlyList<string>,
            [<Out; MaybeNullWhen(false)>] claims: byref<CapabilityClaimSet>,
            [<Out; MaybeNullWhen(true)>] error: byref<string>
        ) : bool =
        match CapabilityResolution.fromStrings (includeIds, excludeIds) with
        | Ok parsed ->
            claims <- parsed
            error <- Unchecked.defaultof<string>
            true
        | Error msg ->
            claims <- Unchecked.defaultof<CapabilityClaimSet>
            error <- msg
            false

    /// <summary>For C# callers: merges explicit include/exclude capability strings onto an existing validated claim set.</summary>
    static member TryMergeClaims
        (
            baseClaims: CapabilityClaimSet,
            extraIncludeIds: IReadOnlyList<string>,
            extraExcludeIds: IReadOnlyList<string>,
            [<Out; MaybeNullWhen(false)>] claims: byref<CapabilityClaimSet>,
            [<Out; MaybeNullWhen(true)>] error: byref<string>
        ) : bool =
        match CapabilityResolution.mergeStrings (baseClaims, extraIncludeIds, extraExcludeIds) with
        | Ok merged ->
            claims <- merged
            error <- Unchecked.defaultof<string>
            true
        | Error msg ->
            claims <- Unchecked.defaultof<CapabilityClaimSet>
            error <- msg
            false

    /// <summary>For C# callers: deterministically projects a MEP <c>describe</c> result JSON object into claims.</summary>
    static member TryProjectMepDescribe
        (
            describeElement: JsonElement,
            [<Out; MaybeNullWhen(false)>] claims: byref<CapabilityClaimSet>,
            [<Out; MaybeNullWhen(true)>] error: byref<string>
        ) : bool =
        match CapabilityResolution.projectMepDescribe describeElement with
        | Ok projected ->
            claims <- projected
            error <- Unchecked.defaultof<string>
            true
        | Error msg ->
            claims <- Unchecked.defaultof<CapabilityClaimSet>
            error <- msg
            false

    /// <summary>For C# callers: prepares an isolated workspace for inverted-control bindings.</summary>
    static member TryPrepare
        (
            kit: LoadedMckKit,
            claims: CapabilityClaimSet,
            outDir: string,
            [<Out; MaybeNullWhen(false)>] result: byref<PrepareResult>,
            [<Out; MaybeNullWhen(true)>] error: byref<string>
        ) : bool =
        MckVNextApi.TryPrepare(kit, claims, outDir, includeUnclaimed = false, result = &result, error = &error)

    /// <summary>For C# callers: prepares an isolated workspace for inverted-control bindings, optionally materializing unclaimed cases for under-claim probing.</summary>
    static member TryPrepare
        (
            kit: LoadedMckKit,
            claims: CapabilityClaimSet,
            outDir: string,
            includeUnclaimed: bool,
            [<Out; MaybeNullWhen(false)>] result: byref<PrepareResult>,
            [<Out; MaybeNullWhen(true)>] error: byref<string>
        ) : bool =
        match MckWorkspace.prepareWithMode (kit, claims, outDir, includeUnclaimed) with
        | Ok prepared ->
            result <- prepared
            error <- Unchecked.defaultof<string>
            true
        | Error msg ->
            result <- Unchecked.defaultof<PrepareResult>
            error <- msg
            false

    /// <summary>For C# callers: independently verifies a workspace against a kit and optionally writes <c>report.json</c>.</summary>
    static member TryVerify
        (
            kit: LoadedMckKit,
            workDir: string,
            checkUnderclaims: bool,
            reportPath: string | null,
            [<Out; MaybeNullWhen(false)>] report: byref<VerificationReport>,
            [<Out; MaybeNullWhen(true)>] error: byref<string>
        ) : bool =
        MckVNextApi.TryVerify(kit, workDir, checkUnderclaims, reportPath, null, &report, &error)

    /// <summary>For C# callers: verifies a workspace against a kit and optional requested capability claims, optionally writing <c>report.json</c>.</summary>
    static member TryVerify
        (
            kit: LoadedMckKit,
            workDir: string,
            checkUnderclaims: bool,
            reportPath: string | null,
            expectedClaims: CapabilityClaimSet | null,
            [<Out; MaybeNullWhen(false)>] report: byref<VerificationReport>,
            [<Out; MaybeNullWhen(true)>] error: byref<string>
        ) : bool =
        match MckWorkspace.verifyWithExpectedClaims (kit, workDir, checkUnderclaims, reportPath, Option.ofObj expectedClaims) with
        | Ok verified ->
            report <- verified
            error <- Unchecked.defaultof<string>
            true
        | Error msg ->
            report <- Unchecked.defaultof<VerificationReport>
            error <- msg
            false

    /// <summary>For C# callers: renders a validated kit (and optional report) to an offline HTML file atomically.</summary>
    static member TryRenderToFile
        (
            kit: LoadedMckKit,
            reportPath: string | null,
            outputPath: string,
            [<Out; MaybeNullWhen(false)>] writtenPath: byref<string>,
            [<Out; MaybeNullWhen(true)>] error: byref<string>
        ) : bool =
        match MckHtmlRenderer.renderToFile (kit, reportPath, outputPath) with
        | Ok fullOut ->
            writtenPath <- fullOut
            error <- Unchecked.defaultof<string>
            true
        | Error msg ->
            writtenPath <- Unchecked.defaultof<string>
            error <- msg
            false

    /// <summary>For C# callers: resolves a driver script path relative to a case's source file or kit root, or returns null.</summary>
    static member ResolveDriverPathOrNull(kitRoot: string, caseSourceRelPath: string, driverRef: string) : string | null =
        MckParser.tryResolveDriverPath kitRoot caseSourceRelPath driverRef |> Option.toObj

    /// <summary>For C# callers: materializes one payload block into raw bytes.</summary>
    static member TryMaterializePayloadBytes
        (
            kitRoot: string,
            block: PayloadBlock,
            [<Out; MaybeNullWhen(false)>] bytes: byref<byte array>,
            [<Out; MaybeNullWhen(true)>] error: byref<string>
        ) : bool =
        match MckParser.materializePayloadBytes kitRoot block with
        | Ok raw ->
            bytes <- raw
            error <- Unchecked.defaultof<string>
            true
        | Error msg ->
            bytes <- Unchecked.defaultof<byte array>
            error <- msg
            false

    /// <summary>For C# callers: checks whether a case ID is a safe portable single directory segment.</summary>
    static member IsSafeCaseId(caseId: string | null) : bool =
        match caseId with
        | null -> false
        | id -> MckParser.isSafeCaseId id

    /// <summary>For C# callers: checks whether a case is required by a claim set.</summary>
    static member IsCaseRequired(claims: CapabilityClaimSet, caseItem: MckCase) : bool =
        CapabilityResolution.isCaseRequired claims caseItem.Meta.Requires

    /// <summary>For C# callers: writes an <see cref="ObservationsDocument"/> atomically to disk.</summary>
    static member WriteObservationsAtomic(path: string, document: ObservationsDocument) : unit =
        MckJsonCodec.writeFileAtomic (path, MckJsonCodec.serializeObservations document)

    /// <summary>For C# callers: serializes a <see cref="VerificationReport"/> to UTF-8 JSON text.</summary>
    static member FormatReportJson(report: VerificationReport) : string =
        Encoding.UTF8.GetString(MckJsonCodec.serializeReport report)

    /// <summary>For C# callers: serializes a check summary to JSON.</summary>
    static member FormatCheckSummaryJson(kit: LoadedMckKit) : string =
        use ms = new MemoryStream()
        use writer = new Utf8JsonWriter(ms, JsonWriterOptions(Indented = true))
        writer.WriteStartObject()
        writer.WriteString("command", "mck check")
        writer.WriteBoolean("valid", true)
        writer.WriteString("kitDigest", kit.KitDigest)
        writer.WriteNumber("files", kit.Files.Length)
        writer.WriteNumber("cases", kit.AllCases.Length)
        writer.WriteNumber("errors", 0)
        writer.WriteEndObject()
        writer.Flush()
        Encoding.UTF8.GetString(ms.ToArray())
