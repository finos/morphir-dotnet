// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
namespace Morphir.Conformance.MckVNext

open System
open System.Collections.Generic
open System.IO
open System.Runtime.InteropServices
open System.Diagnostics.CodeAnalysis
open System.Text.RegularExpressions

/// <summary>Constants for the MCK vNext contract family (<c>0.1.0-preview.1</c>).</summary>
[<RequireQualifiedAccess>]
module MckContract =
    /// <summary>The contract family version shared by all MCK vNext documents.</summary>
    [<Literal>]
    let ContractFamilyVersion = "0.1.0-preview.1"

    /// <summary>Exact <c>$schema</c> URL for <c>claims</c> documents.</summary>
    [<Literal>]
    let ClaimsSchemaUrl = "https://morphir.finos.org/schemas/mck/0.1.0-preview.1/claims.schema.json"

    /// <summary>Exact <c>$schema</c> URL for prepared workspace <c>index.json</c> documents.</summary>
    [<Literal>]
    let IndexSchemaUrl = "https://morphir.finos.org/schemas/mck/0.1.0-preview.1/index.schema.json"

    /// <summary>Exact <c>$schema</c> URL for <c>observations.json</c> documents.</summary>
    [<Literal>]
    let ObservationsSchemaUrl = "https://morphir.finos.org/schemas/mck/0.1.0-preview.1/observations.schema.json"

    /// <summary>Exact <c>$schema</c> URL for <c>report.json</c> documents.</summary>
    [<Literal>]
    let ReportSchemaUrl = "https://morphir.finos.org/schemas/mck/0.1.0-preview.1/report.schema.json"

/// <summary>Top-level namespace of a capability in the unified MCK vocabulary.</summary>
[<RequireQualifiedAccess>]
type CapabilityNamespace =
    | IrCodec
    | IrFeature
    | Mep
    | ExtensionRole
    | Runtime

    /// <summary>Wire spelling used in <c>capabilities.toml</c>.</summary>
    member this.WireValue =
        match this with
        | IrCodec -> "ir-codec"
        | IrFeature -> "ir-feature"
        | Mep -> "mep"
        | ExtensionRole -> "extension-role"
        | Runtime -> "runtime"

    /// <summary>Parses a namespace wire value.</summary>
    static member Parse(raw: string | null) : Result<CapabilityNamespace, string> =
        match raw with
        | "ir-codec" -> Ok IrCodec
        | "ir-feature" -> Ok IrFeature
        | "mep" -> Ok Mep
        | "extension-role" -> Ok ExtensionRole
        | "runtime" -> Ok Runtime
        | null -> Error "Capability namespace cannot be null."
        | other -> Error $"Unknown capability namespace '{other}'."

    override this.ToString() = this.WireValue

/// <summary>A validated dot-separated hierarchical capability identifier.</summary>
[<CustomEquality; CustomComparison>]
type CapabilityId =
    private
    | CapabilityId of string

    static member private Pattern =
        Regex("^[a-z][a-z0-9_-]*(\\.[a-z0-9][a-z0-9_-]*)+$", RegexOptions.Compiled ||| RegexOptions.CultureInvariant)

    /// <summary>Raw capability identifier text.</summary>
    member this.Value =
        let (CapabilityId raw) = this
        raw

    /// <summary>Parses a capability identifier according to the contract grammar.</summary>
    static member Parse(raw: string | null) : Result<CapabilityId, string> =
        match raw with
        | null -> Error "Capability identifier cannot be null."
        | text when String.IsNullOrWhiteSpace text -> Error "Capability identifier cannot be empty."
        | text when CapabilityId.Pattern.IsMatch text -> Ok(CapabilityId text)
        | text -> Error $"Invalid capability identifier '{text}'."

    /// <summary>For C# callers: tries to parse a capability identifier.</summary>
    static member TryParse
        (
            raw: string | null,
            [<Out; MaybeNullWhen(false)>] result: byref<CapabilityId>,
            [<Out; MaybeNullWhen(true)>] error: byref<string>
        ) : bool =
        match CapabilityId.Parse raw with
        | Ok id ->
            result <- id
            error <- Unchecked.defaultof<string>
            true
        | Error message ->
            result <- Unchecked.defaultof<CapabilityId>
            error <- message
            false

    /// <summary>Creates a capability identifier from a known-valid literal, throwing on invalid syntax.</summary>
    static member Create(literal: string) : CapabilityId =
        match CapabilityId.Parse literal with
        | Ok id -> id
        | Error message -> invalidArg (nameof literal) message

    /// <summary>Whether this identifier equals or is a dot-segment prefix of <paramref name="candidate"/>.</summary>
    member this.Covers(candidate: CapabilityId) : bool =
        let prefix = this.Value
        let target = candidate.Value

        String.Equals(prefix, target, StringComparison.Ordinal)
        || (target.Length > prefix.Length
            && target.StartsWith(prefix, StringComparison.Ordinal)
            && target[prefix.Length] = '.')

    override this.ToString() = this.Value

    override this.Equals(other: obj | null) =
        match other with
        | :? CapabilityId as that -> String.Equals(this.Value, that.Value, StringComparison.Ordinal)
        | _ -> false

    override this.GetHashCode() =
        StringComparer.Ordinal.GetHashCode this.Value

    interface IEquatable<CapabilityId> with
        member this.Equals(other: CapabilityId | null) =
            match other with
            | null -> false
            | that -> String.Equals(this.Value, that.Value, StringComparison.Ordinal)

    interface IComparable<CapabilityId> with
        member this.CompareTo(other: CapabilityId | null) =
            match other with
            | null -> 1
            | that -> StringComparer.Ordinal.Compare(this.Value, that.Value)

    interface IComparable with
        member this.CompareTo(other: obj | null) =
            match other with
            | null -> 1
            | :? CapabilityId as that -> StringComparer.Ordinal.Compare(this.Value, that.Value)
            | _ -> invalidArg (nameof other) "Expected a CapabilityId."

/// <summary>A validated portable case identifier safe for use as a single directory segment across platforms.</summary>
[<CustomEquality; CustomComparison>]
type CaseId =
    private
    | CaseId of string

    static member private ReservedDeviceNames =
        HashSet<string>(
            [|
                "CON"
                "PRN"
                "AUX"
                "NUL"
                "COM1"
                "COM2"
                "COM3"
                "COM4"
                "COM5"
                "COM6"
                "COM7"
                "COM8"
                "COM9"
                "COM\u00B9"
                "COM\u00B2"
                "COM\u00B3"
                "LPT1"
                "LPT2"
                "LPT3"
                "LPT4"
                "LPT5"
                "LPT6"
                "LPT7"
                "LPT8"
                "LPT9"
                "LPT\u00B9"
                "LPT\u00B2"
                "LPT\u00B3"
            |],
            StringComparer.OrdinalIgnoreCase
        )

    static member private IsReservedDeviceName(segment: string) : bool =
        let dot = segment.IndexOf '.'
        let stem = (if dot < 0 then segment else segment.Substring(0, dot)).TrimEnd ' '
        CaseId.ReservedDeviceNames.Contains stem

    /// <summary>Raw case identifier text.</summary>
    member this.Value =
        let (CaseId raw) = this
        raw

    /// <summary>Checks whether <paramref name="raw"/> is a safe portable single directory segment.</summary>
    static member IsValid(raw: string | null) : bool =
        match raw with
        | null -> false
        | id ->
            not (String.IsNullOrWhiteSpace id)
            && id <> "."
            && id <> ".."
            && not (Path.IsPathRooted id)
            && not (id.EndsWith('.') || id.EndsWith(' '))
            && not (CaseId.IsReservedDeviceName id)
            && (id
                |> Seq.forall (fun ch ->
                    ch >= ' '
                    && ch <> '/'
                    && ch <> '\\'
                    && ch <> ':'
                    && ch <> '<'
                    && ch <> '>'
                    && ch <> '"'
                    && ch <> '|'
                    && ch <> '?'
                    && ch <> '*'))

    /// <summary>Parses a case identifier, rejecting path separators, traversal segments, drive qualifiers, and unsafe filename characters.</summary>
    static member Parse(raw: string | null) : Result<CaseId, string> =
        match raw with
        | null -> Error "Case ID cannot be null."
        | text when CaseId.IsValid text -> Ok(CaseId text)
        | text ->
            Error
                $"Invalid case ID '{text}': must be a safe portable directory name without path separators, drive qualifiers, or traversal segments."

    /// <summary>For C# callers: tries to parse a portable case identifier.</summary>
    static member TryParse
        (
            raw: string | null,
            [<Out; MaybeNullWhen(false)>] result: byref<CaseId>,
            [<Out; MaybeNullWhen(true)>] error: byref<string>
        ) : bool =
        match CaseId.Parse raw with
        | Ok id ->
            result <- id
            error <- Unchecked.defaultof<string>
            true
        | Error message ->
            result <- Unchecked.defaultof<CaseId>
            error <- message
            false

    /// <summary>Creates a case identifier from a known-valid literal, throwing on invalid syntax.</summary>
    static member Create(literal: string) : CaseId =
        match CaseId.Parse literal with
        | Ok id -> id
        | Error message -> invalidArg (nameof literal) message

    override this.ToString() = this.Value

    override this.Equals(other: obj | null) =
        match other with
        | :? CaseId as that -> String.Equals(this.Value, that.Value, StringComparison.Ordinal)
        | _ -> false

    override this.GetHashCode() =
        StringComparer.Ordinal.GetHashCode this.Value

    interface IEquatable<CaseId> with
        member this.Equals(other: CaseId | null) =
            match other with
            | null -> false
            | that -> String.Equals(this.Value, that.Value, StringComparison.Ordinal)

    interface IComparable<CaseId> with
        member this.CompareTo(other: CaseId | null) =
            match other with
            | null -> 1
            | that -> StringComparer.Ordinal.Compare(this.Value, that.Value)

    interface IComparable with
        member this.CompareTo(other: obj | null) =
            match other with
            | null -> 1
            | :? CaseId as that -> StringComparer.Ordinal.Compare(this.Value, that.Value)
            | _ -> invalidArg (nameof other) "Expected a CaseId."

/// <summary>A registered capability entry from <c>capabilities.toml</c>.</summary>
type CapabilityEntry =
    {
        Id: CapabilityId
        Namespace: CapabilityNamespace
        Description: string
    }

    override this.ToString() = $"{this.Id.Value} ({this.Namespace.WireValue})"

/// <summary>Validated hierarchical <c>{ include, exclude }</c> capability claim set.</summary>
/// <remarks>Constructed solely through validated factories so the contract schema URL and critical-list invariants always hold.</remarks>
[<Sealed>]
type CapabilityClaimSet internal (includeIds: CapabilityId list, excludeIds: CapabilityId list, critical: string list option) =
    /// <summary>Exact contract <c>$schema</c> URL for claims documents.</summary>
    member _.Schema: string = MckContract.ClaimsSchemaUrl

    /// <summary>Included capability prefixes.</summary>
    member _.Include: CapabilityId list = includeIds

    /// <summary>Excluded capability prefixes.</summary>
    member _.Exclude: CapabilityId list = excludeIds

    /// <summary>Optional non-empty unique critical feature list.</summary>
    member _.Critical: string list option = critical

    /// <summary>For C# callers: included capability IDs as a read-only list.</summary>
    member _.IncludeList: IReadOnlyList<CapabilityId> = List.toArray includeIds :> IReadOnlyList<CapabilityId>

    /// <summary>For C# callers: excluded capability IDs as a read-only list.</summary>
    member _.ExcludeList: IReadOnlyList<CapabilityId> = List.toArray excludeIds :> IReadOnlyList<CapabilityId>

    /// <summary>For C# callers: optional critical capability list, or null when omitted.</summary>
    member _.CriticalList: IReadOnlyList<string> | null =
        match critical with
        | None -> null
        | Some items -> box (List.toArray items :> IReadOnlyList<string>) :?> IReadOnlyList<string> | null

    /// <summary>For C# callers: creates a validated claim set with the pinned contract schema URL.</summary>
    static member Create(includeIds: IReadOnlyList<CapabilityId>, excludeIds: IReadOnlyList<CapabilityId>) : CapabilityClaimSet =
        CapabilityClaimSet(List.ofSeq includeIds, List.ofSeq excludeIds, None)

    override _.ToString() = $"claims(include={includeIds.Length}, exclude={excludeIds.Length})"

/// <summary>Per-capability verification rollup summary.</summary>
type CapabilitySummary =
    {
        Id: CapabilityId
        Claimed: bool
        RequiredCount: int
        PassedCount: int
        FailedCount: int
        SkippedCount: int
        UnderClaimCount: int
        Qualified: bool
    }

    override this.ToString() =
        $"{this.Id.Value}: claimed={this.Claimed}, qualified={this.Qualified}, passed={this.PassedCount}/{this.RequiredCount}"

/// <summary>The closed set of eight <c>#!</c> directives in the <c>.mck</c> format.</summary>
[<RequireQualifiedAccess>]
type DirectiveKind =
    | Defaults
    | Case
    | Markdown
    | Meta
    | In
    | Expect
    | Script
    | End

    /// <summary>Directive keyword text without the leading <c>#!</c>.</summary>
    member this.Keyword =
        match this with
        | Defaults -> "defaults"
        | Case -> "case"
        | Markdown -> "markdown"
        | Meta -> "meta"
        | In -> "in"
        | Expect -> "expect"
        | Script -> "script"
        | End -> "end"

    override this.ToString() = $"#!{this.Keyword}"

/// <summary>Whitespace mode determined by directive kind.</summary>
[<RequireQualifiedAccess>]
type WhitespaceMode =
    | Prose
    | Structured
    | ExactPayload

    override this.ToString() =
        match this with
        | Prose -> "prose"
        | Structured -> "structured"
        | ExactPayload -> "exact-payload"

/// <summary>Payload encoding modifier.</summary>
[<RequireQualifiedAccess>]
type PayloadEncoding =
    | Utf8
    | Hex

    /// <summary>Wire spelling (<c>utf-8</c> or <c>hex</c>).</summary>
    member this.WireValue =
        match this with
        | Utf8 -> "utf-8"
        | Hex -> "hex"

    override this.ToString() = this.WireValue

/// <summary>Line-ending normalization modifier for inline text payloads.</summary>
[<RequireQualifiedAccess>]
type LineEnding =
    | Lf
    | Crlf

    /// <summary>Wire spelling (<c>lf</c> or <c>crlf</c>).</summary>
    member this.WireValue =
        match this with
        | Lf -> "lf"
        | Crlf -> "crlf"

    override this.ToString() = this.WireValue

/// <summary>Built-in verifier comparison mode on <c>#!expect</c>.</summary>
[<RequireQualifiedAccess>]
type CompareMode =
    | Exact
    | Json
    | IrSemantic
    | Ion
    | Diagnostic

    /// <summary>Wire spelling (<c>exact</c>, <c>json</c>, <c>ir-semantic</c>, <c>ion</c>, <c>diagnostic</c>).</summary>
    member this.WireValue =
        match this with
        | Exact -> "exact"
        | Json -> "json"
        | IrSemantic -> "ir-semantic"
        | Ion -> "ion"
        | Diagnostic -> "diagnostic"

    /// <summary>Parses a compare mode wire value.</summary>
    static member Parse(raw: string | null) : Result<CompareMode, string> =
        match raw with
        | "exact" -> Ok Exact
        | "json" -> Ok Json
        | "ir-semantic" -> Ok IrSemantic
        | "ion" -> Ok Ion
        | "diagnostic" -> Ok Diagnostic
        | null -> Error "Compare mode cannot be null."
        | other -> Error $"Unknown compare mode '{other}'. Expected exact, json, ir-semantic, ion, or diagnostic."

    override this.ToString() = this.WireValue

/// <summary>Where a payload block's content comes from.</summary>
[<RequireQualifiedAccess>]
type PayloadSource =
    | Inline of text: string
    | ExternalRef of relativePath: string

    /// <summary>For C# callers: dispatches on inline vs external reference source.</summary>
    member this.Match<'T>(onInline: Func<string, 'T>, onExternalRef: Func<string, 'T>) : 'T =
        match this with
        | Inline text -> onInline.Invoke text
        | ExternalRef path -> onExternalRef.Invoke path

    override this.ToString() =
        match this with
        | Inline text -> $"inline({text.Length} chars)"
        | ExternalRef path -> $"ref({path})"

/// <summary>An <c>#!in</c> or <c>#!expect</c> payload block.</summary>
type PayloadBlock =
    {
        Path: string
        Source: PayloadSource
        Encoding: PayloadEncoding
        LineEnding: LineEnding
        NoEofNewline: bool
        Compare: CompareMode option
        Line: int
    }

    /// <summary>For C# callers: compare mode, or null when absent.</summary>
    member this.CompareOrNull: CompareMode | null = Option.toObj this.Compare

    override this.ToString() = $"{this.Path} ({this.Encoding.WireValue})"

/// <summary>An arbitrary key/value parameter in <c>#!defaults</c> or <c>#!meta</c>.</summary>
type MetaEntry =
    {
        Key: string
        Value: string
    }

    override this.ToString() = $"{this.Key}={this.Value}"

/// <summary>Structured case metadata from <c>#!defaults</c> and <c>#!meta</c>.</summary>
type CaseMeta =
    {
        Requires: CapabilityId list
        Operation: string option
        Driver: string option
        Node: string option
        IrVersion: string option
        Parameters: MetaEntry list
        RawTomlJson: string option
    }

    /// <summary>Empty case metadata.</summary>
    static member Empty =
        {
            Requires = []
            Operation = None
            Driver = None
            Node = None
            IrVersion = None
            Parameters = []
            RawTomlJson = None
        }

    /// <summary>For C# callers: required capabilities.</summary>
    member this.RequiresList: IReadOnlyList<CapabilityId> = List.toArray this.Requires :> IReadOnlyList<CapabilityId>

    /// <summary>For C# callers: operation name, or null.</summary>
    member this.OperationOrNull: string | null = Option.toObj this.Operation

    /// <summary>For C# callers: driver script path, or null.</summary>
    member this.DriverOrNull: string | null = Option.toObj this.Driver

    /// <summary>For C# callers: IR node kind, or null.</summary>
    member this.NodeOrNull: string | null = Option.toObj this.Node

    /// <summary>For C# callers: IR version, or null.</summary>
    member this.IrVersionOrNull: string | null = Option.toObj this.IrVersion

    /// <summary>For C# callers: additional parameters.</summary>
    member this.ParametersList: IReadOnlyList<MetaEntry> = List.toArray this.Parameters :> IReadOnlyList<MetaEntry>

    /// <summary>For C# callers: structured JSON representation of merged TOML metadata, or null.</summary>
    member this.RawTomlJsonOrNull: string | null = Option.toObj this.RawTomlJson

    override this.ToString() = $"meta(requires={this.Requires.Length})"

/// <summary>One validated compatibility case parsed from a <c>.mck</c> file.</summary>
/// <remarks>Constructed solely through the kit parser so portable case-ID and block invariants always hold.</remarks>
[<Sealed>]
type MckCase internal
    (
        id: CaseId,
        title: string,
        description: string option,
        meta: CaseMeta,
        inputs: PayloadBlock list,
        expectations: PayloadBlock list,
        inlineScript: string option,
        sourceFile: string,
        line: int
    ) =
    /// <summary>Validated portable case identifier.</summary>
    member _.Id: CaseId = id

    /// <summary>Human-readable case title.</summary>
    member _.Title: string = title

    /// <summary>Optional Markdown prose description.</summary>
    member _.Description: string option = description

    /// <summary>Merged case metadata.</summary>
    member _.Meta: CaseMeta = meta

    /// <summary>Input payload blocks.</summary>
    member _.Inputs: PayloadBlock list = inputs

    /// <summary>Expectation payload blocks.</summary>
    member _.Expectations: PayloadBlock list = expectations

    /// <summary>Optional inline driver script.</summary>
    member _.InlineScript: string option = inlineScript

    /// <summary>Relative path of the defining <c>.mck</c> file.</summary>
    member _.SourceFile: string = sourceFile

    /// <summary>1-based line number of the <c>#!case</c> directive.</summary>
    member _.Line: int = line

    /// <summary>For C# callers: prose description, or null.</summary>
    member _.DescriptionOrNull: string | null = Option.toObj description

    /// <summary>For C# callers: input payload blocks.</summary>
    member _.InputsList: IReadOnlyList<PayloadBlock> = List.toArray inputs :> IReadOnlyList<PayloadBlock>

    /// <summary>For C# callers: inline script body, or null.</summary>
    member _.InlineScriptOrNull: string | null = Option.toObj inlineScript

    override _.ToString() = $"{id.Value}: {title}"

/// <summary>One parsed <c>.mck</c> file.</summary>
type MckFile =
    {
        Path: string
        Description: string option
        Defaults: CaseMeta option
        Cases: MckCase list
    }

    /// <summary>For C# callers: file-level prose description, or null.</summary>
    member this.DescriptionOrNull: string | null = Option.toObj this.Description

    /// <summary>For C# callers: parsed cases.</summary>
    member this.CasesList: IReadOnlyList<MckCase> = List.toArray this.Cases :> IReadOnlyList<MckCase>

    override this.ToString() = $"{this.Path} ({this.Cases.Length} cases)"

/// <summary>A structured syntax or validation diagnostic with file and 1-based line number.</summary>
type MckDiagnostic =
    {
        Code: string
        Path: string
        Line: int
        Message: string
    }

    override this.ToString() =
        if this.Line > 0 then
            $"{this.Path}:{this.Line}: {this.Code}: {this.Message}"
        elif not (String.IsNullOrEmpty this.Path) then
            $"{this.Path}: {this.Code}: {this.Message}"
        else
            $"{this.Code}: {this.Message}"

/// <summary>A materialized input file entry in <c>index.json</c>.</summary>
type PreparedInputFile =
    {
        LogicalPath: string
        MaterializedPath: string
        Encoding: PayloadEncoding
    }

    override this.ToString() = $"{this.LogicalPath} -> {this.MaterializedPath}"

/// <summary>A selected case entry in <c>index.json</c> (expectations stripped).</summary>
type PreparedCase =
    {
        CaseId: string
        Title: string
        Requires: CapabilityId list
        Operation: string option
        Driver: string option
        Node: string option
        IrVersion: string option
        Parameters: MetaEntry list
        Inputs: PreparedInputFile list
    }

    override this.ToString() = $"{this.CaseId} ({this.Inputs.Length} inputs)"

/// <summary>The path-only prepared workspace index (<c>index.json</c>).</summary>
type PreparedIndex =
    {
        Schema: string
        KitDigest: string
        Claims: CapabilityClaimSet
        Cases: PreparedCase list
    }

    override this.ToString() = $"index({this.Cases.Length} cases, {this.KitDigest})"

/// <summary>Status of an observation record.</summary>
[<RequireQualifiedAccess>]
type ObservationStatus =
    | Ok
    | Error
    | Timeout
    | SandboxRefused

    /// <summary>Wire spelling (<c>ok</c>, <c>error</c>, <c>timeout</c>, <c>sandbox-refused</c>).</summary>
    member this.WireValue =
        match this with
        | Ok -> "ok"
        | Error -> "error"
        | Timeout -> "timeout"
        | SandboxRefused -> "sandbox-refused"

    /// <summary>Parses a wire observation status.</summary>
    static member Parse(raw: string | null) : Result<ObservationStatus, string> =
        match raw with
        | "ok" -> Result.Ok Ok
        | "error" -> Result.Ok Error
        | "timeout" -> Result.Ok Timeout
        | "sandbox-refused" -> Result.Ok SandboxRefused
        | null -> Result.Error "Observation status cannot be null."
        | other -> Result.Error $"Unknown observation status '{other}'."

    override this.ToString() = this.WireValue

/// <summary>A diagnostic reported by a binding or target during execution.</summary>
type ObservedDiagnostic =
    {
        Code: string
        Stage: string option
        Cursor: string option
        Message: string
    }

    /// <summary>For C# callers: creates an observed diagnostic.</summary>
    static member Create(code: string, message: string, stage: string | null, cursor: string | null) =
        {
            Code = code
            Stage = Option.ofObj stage
            Cursor = Option.ofObj cursor
            Message = message
        }

    override this.ToString() = $"{this.Code}: {this.Message}"

/// <summary>A raw structured event observed during execution.</summary>
type ObservedEvent =
    {
        Name: string
        PayloadJson: string
    }

    /// <summary>For C# callers: creates an observed event.</summary>
    static member Create(name: string, payloadJson: string) =
        {
            Name = name
            PayloadJson = payloadJson
        }

    override this.ToString() = this.Name

/// <summary>One raw observation record in <c>observations.json</c>.</summary>
type ObservationRecord =
    {
        CaseId: string
        Status: ObservationStatus
        OutputPath: string option
        OutputDir: string option
        Diagnostics: ObservedDiagnostic list
        Events: ObservedEvent list
        ErrorMessage: string option
    }

    /// <summary>For C# callers: optional relative actual output file path as a nullable string.</summary>
    member this.OutputPathOrNull: string | null = Option.toObj this.OutputPath

    /// <summary>For C# callers: optional relative actual output directory path as a nullable string.</summary>
    member this.OutputDirOrNull: string | null = Option.toObj this.OutputDir

    /// <summary>For C# callers: optional runner or target error message as a nullable string.</summary>
    member this.ErrorMessageOrNull: string | null = Option.toObj this.ErrorMessage

    /// <summary>For C# callers: diagnostics as a read-only list.</summary>
    member this.DiagnosticsList: IReadOnlyList<ObservedDiagnostic> = this.Diagnostics

    /// <summary>For C# callers: observed events as a read-only list.</summary>
    member this.EventsList: IReadOnlyList<ObservedEvent> = this.Events

    /// <summary>For C# callers: creates an observation record.</summary>
    static member Create
        (
            caseId: string,
            status: ObservationStatus,
            outputPath: string | null,
            outputDir: string | null,
            diagnostics: IReadOnlyList<ObservedDiagnostic>,
            events: IReadOnlyList<ObservedEvent>,
            errorMessage: string | null
        ) =
        {
            CaseId = caseId
            Status = status
            OutputPath = Option.ofObj outputPath
            OutputDir = Option.ofObj outputDir
            Diagnostics = List.ofSeq diagnostics
            Events = List.ofSeq events
            ErrorMessage = Option.ofObj errorMessage
        }

    override this.ToString() = $"{this.CaseId}: {this.Status.WireValue}"

/// <summary>Kind of subject under test.</summary>
[<RequireQualifiedAccess>]
type TargetKind =
    | LibraryBinding
    | Executable
    | WasmModule

    /// <summary>Wire spelling (<c>library-binding</c>, <c>executable</c>, <c>wasm-module</c>).</summary>
    member this.WireValue =
        match this with
        | LibraryBinding -> "library-binding"
        | Executable -> "executable"
        | WasmModule -> "wasm-module"

    /// <summary>Parses a wire target kind.</summary>
    static member Parse(raw: string | null) : Result<TargetKind, string> =
        match raw with
        | "library-binding" -> Ok LibraryBinding
        | "executable" -> Ok Executable
        | "wasm-module" -> Ok WasmModule
        | null -> Error "Target kind cannot be null."
        | other -> Error $"Unknown target kind '{other}'."

    /// <summary>For C# callers: tries to parse a wire target kind.</summary>
    static member TryParse
        (
            raw: string | null,
            [<Out; MaybeNullWhen(false)>] result: byref<TargetKind>,
            [<Out; MaybeNullWhen(true)>] error: byref<string>
        ) : bool =
        match TargetKind.Parse raw with
        | Ok kind ->
            result <- kind
            error <- Unchecked.defaultof<string>
            true
        | Error message ->
            result <- Unchecked.defaultof<TargetKind>
            error <- message
            false

    /// <summary>For C# callers: dispatches exhaustively over every target kind.</summary>
    member this.Match<'T>(onLibraryBinding: Func<'T>, onExecutable: Func<'T>, onWasmModule: Func<'T>) : 'T =
        match this with
        | LibraryBinding -> onLibraryBinding.Invoke()
        | Executable -> onExecutable.Invoke()
        | WasmModule -> onWasmModule.Invoke()

    override this.ToString() = this.WireValue

/// <summary>Identity of the subject under test.</summary>
type TargetIdentity =
    {
        Kind: TargetKind
        Name: string
        Path: string option
        Arguments: string list
    }

    /// <summary>For C# callers: creates a target identity.</summary>
    static member Create(kind: TargetKind, name: string, path: string | null, arguments: IReadOnlyList<string>) =
        {
            Kind = kind
            Name = name
            Path = Option.ofObj path
            Arguments = List.ofSeq arguments
        }

    /// <summary>For C# callers: target path or null.</summary>
    member this.PathOrNull: string | null = Option.toObj this.Path

    /// <summary>For C# callers: target arguments.</summary>
    member this.ArgumentsList: IReadOnlyList<string> = List.toArray this.Arguments :> IReadOnlyList<string>

    override this.ToString() = $"{this.Kind.WireValue}:{this.Name}"

/// <summary>The raw observations handoff document (<c>observations.json</c>).</summary>
/// <remarks>Constructed solely through validated factories so the contract schema URL invariant always holds.</remarks>
[<Sealed>]
type ObservationsDocument internal (kitDigest: string, target: TargetIdentity, claims: CapabilityClaimSet, records: ObservationRecord list) =
    /// <summary>Exact contract <c>$schema</c> URL for observations documents.</summary>
    member _.Schema: string = MckContract.ObservationsSchemaUrl

    /// <summary>SHA-256 digest of the kit that produced these observations.</summary>
    member _.KitDigest: string = kitDigest

    /// <summary>Identity of the subject under test.</summary>
    member _.Target: TargetIdentity = target

    /// <summary>Validated capability claim set.</summary>
    member _.Claims: CapabilityClaimSet = claims

    /// <summary>Observed case execution records.</summary>
    member _.Records: ObservationRecord list = records

    /// <summary>For C# callers: creates an observations document with the pinned contract schema URL.</summary>
    static member Create
        (
            kitDigest: string,
            target: TargetIdentity,
            claims: CapabilityClaimSet,
            records: IReadOnlyList<ObservationRecord>
        ) =
        ObservationsDocument(kitDigest, target, claims, List.ofSeq records)

    override _.ToString() = $"observations({records.Length} records, {kitDigest})"

/// <summary>Independent verification verdict for one case.</summary>
[<RequireQualifiedAccess>]
type CaseVerdict =
    | Pass
    | Fail
    | NotClaimed
    | Error
    | UnderClaim

    /// <summary>Wire spelling (<c>pass</c>, <c>fail</c>, <c>not-claimed</c>, <c>error</c>, <c>under-claim</c>).</summary>
    member this.WireValue =
        match this with
        | Pass -> "pass"
        | Fail -> "fail"
        | NotClaimed -> "not-claimed"
        | Error -> "error"
        | UnderClaim -> "under-claim"

    /// <summary>Parses a wire case verdict.</summary>
    static member Parse(raw: string | null) : Result<CaseVerdict, string> =
        match raw with
        | "pass" -> Ok Pass
        | "fail" -> Ok Fail
        | "not-claimed" -> Ok NotClaimed
        | "error" -> Ok Error
        | "under-claim" -> Ok UnderClaim
        | null -> Result.Error "Case verdict cannot be null."
        | other -> Result.Error $"Unknown case verdict '{other}'."

    override this.ToString() = this.WireValue

/// <summary>Graded result for one case in <c>report.json</c>.</summary>
type CaseResult =
    {
        CaseId: string
        Requires: CapabilityId list
        Verdict: CaseVerdict
        Message: string option
        Diff: string option
        Diagnostics: ObservedDiagnostic list
    }

    override this.ToString() = $"{this.CaseId}: {this.Verdict.WireValue}"

/// <summary>Aggregate verification counts.</summary>
type VerificationSummary =
    {
        Total: int
        Passed: int
        Failed: int
        NotClaimed: int
        Errors: int
        UnderClaims: int
    }

    override this.ToString() =
        $"total={this.Total}, passed={this.Passed}, failed={this.Failed}, errors={this.Errors}, notClaimed={this.NotClaimed}, underClaims={this.UnderClaims}"

/// <summary>Consolidated verification report (<c>report.json</c>).</summary>
type VerificationReport =
    {
        Schema: string
        ContractFamilyVersion: string
        KitDigest: string
        Target: TargetIdentity
        Claims: CapabilityClaimSet
        Qualified: bool
        Summary: VerificationSummary
        Capabilities: CapabilitySummary list
        Results: CaseResult list
    }

    override this.ToString() = $"report(qualified={this.Qualified}, {this.Summary})"

/// <summary>Helpers matching the normative Morphir contract functions.</summary>
[<RequireQualifiedAccess>]
module MckContractRules =
    /// <summary>Whitespace mode for a directive kind.</summary>
    let whitespaceModeOf (kind: DirectiveKind) : WhitespaceMode =
        match kind with
        | DirectiveKind.Case
        | DirectiveKind.Markdown -> WhitespaceMode.Prose
        | DirectiveKind.Defaults
        | DirectiveKind.Meta
        | DirectiveKind.Script
        | DirectiveKind.End -> WhitespaceMode.Structured
        | DirectiveKind.In
        | DirectiveKind.Expect -> WhitespaceMode.ExactPayload

    /// <summary>Whether a capability summary qualifies.</summary>
    let isCapabilityQualified (summary: CapabilitySummary) : bool =
        summary.Claimed
        && summary.RequiredCount > 0
        && summary.FailedCount = 0
        && summary.SkippedCount = 0

    /// <summary>Whether a verification summary qualifies.</summary>
    let isReportQualified (summary: VerificationSummary) : bool =
        summary.Passed > 0 && summary.Failed = 0 && summary.Errors = 0
