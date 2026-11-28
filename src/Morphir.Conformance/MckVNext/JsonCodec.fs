// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
namespace Morphir.Conformance.MckVNext

open System
open System.Collections.Generic
open System.IO
open System.Text
open System.Text.Json
open System.Text.RegularExpressions

/// <summary>AOT-safe JSON serialization and strict schema-enforcing deserialization for MCK vNext (<c>0.1.0-preview.1</c>).</summary>
[<RequireQualifiedAccess>]
module MckJsonCodec =
    let private digestPattern = Regex("^sha256-[0-9a-f]{64}$", RegexOptions.Compiled ||| RegexOptions.CultureInvariant)

    let private writeClaimsObject (writer: Utf8JsonWriter) (claims: CapabilityClaimSet) =
        writer.WriteStartObject()
        writer.WriteString("$schema", claims.Schema)
        writer.WriteStartArray "include"

        for id in claims.Include do
            writer.WriteStringValue id.Value

        writer.WriteEndArray()
        writer.WriteStartArray "exclude"

        for id in claims.Exclude do
            writer.WriteStringValue id.Value

        writer.WriteEndArray()

        match claims.Critical with
        | Some items ->
            writer.WriteStartArray "critical"

            for item in items do
                writer.WriteStringValue item

            writer.WriteEndArray()
        | None -> ()

        writer.WriteEndObject()

    let private writeTargetObject (writer: Utf8JsonWriter) (target: TargetIdentity) =
        writer.WriteStartObject()
        writer.WriteString("kind", target.Kind.WireValue)
        writer.WriteString("name", target.Name)

        match target.Path with
        | Some p -> writer.WriteString("path", p)
        | None -> writer.WriteNull "path"

        writer.WriteStartArray "arguments"

        for arg in target.Arguments do
            writer.WriteStringValue arg

        writer.WriteEndArray()
        writer.WriteEndObject()

    let private writeDiagnosticObject (writer: Utf8JsonWriter) (diag: ObservedDiagnostic) =
        writer.WriteStartObject()
        writer.WriteString("code", diag.Code)

        match diag.Stage with
        | Some s -> writer.WriteString("stage", s)
        | None -> writer.WriteNull "stage"

        match diag.Cursor with
        | Some c -> writer.WriteString("cursor", c)
        | None -> writer.WriteNull "cursor"

        writer.WriteString("message", diag.Message)
        writer.WriteEndObject()

    /// <summary>Serializes a <see cref="CapabilityClaimSet"/> to UTF-8 JSON bytes.</summary>
    [<CompiledName("SerializeClaims")>]
    let serializeClaims (claims: CapabilityClaimSet) : byte array =
        use ms = new MemoryStream()
        use writer = new Utf8JsonWriter(ms, JsonWriterOptions(Indented = true))
        writeClaimsObject writer claims
        writer.Flush()
        ms.ToArray()

    /// <summary>Serializes a <see cref="PreparedIndex"/> to UTF-8 JSON bytes.</summary>
    [<CompiledName("SerializePreparedIndex")>]
    let serializePreparedIndex (index: PreparedIndex) : byte array =
        use ms = new MemoryStream()
        use writer = new Utf8JsonWriter(ms, JsonWriterOptions(Indented = true))
        writer.WriteStartObject()
        writer.WriteString("$schema", index.Schema)
        writer.WriteString("kitDigest", index.KitDigest)
        writer.WritePropertyName "claims"
        writeClaimsObject writer index.Claims
        writer.WriteStartArray "cases"

        for c in index.Cases do
            writer.WriteStartObject()
            writer.WriteString("caseId", c.CaseId)
            writer.WriteString("title", c.Title)
            writer.WriteStartArray "requires"

            for r in c.Requires do
                writer.WriteStringValue r.Value

            writer.WriteEndArray()

            match c.Operation with
            | Some op -> writer.WriteString("operation", op)
            | None -> writer.WriteNull "operation"

            match c.Driver with
            | Some drv -> writer.WriteString("driver", drv)
            | None -> writer.WriteNull "driver"

            match c.Node with
            | Some n -> writer.WriteString("node", n)
            | None -> writer.WriteNull "node"

            match c.IrVersion with
            | Some v -> writer.WriteString("irVersion", v)
            | None -> writer.WriteNull "irVersion"

            writer.WriteStartArray "parameters"

            for p in c.Parameters do
                writer.WriteStartObject()
                writer.WriteString("key", p.Key)
                writer.WriteString("value", p.Value)
                writer.WriteEndObject()

            writer.WriteEndArray()
            writer.WriteStartArray "inputs"

            for inp in c.Inputs do
                writer.WriteStartObject()
                writer.WriteString("logicalPath", inp.LogicalPath)
                writer.WriteString("materializedPath", inp.MaterializedPath)
                writer.WriteString("encoding", inp.Encoding.WireValue)
                writer.WriteEndObject()

            writer.WriteEndArray()
            writer.WriteEndObject()

        writer.WriteEndArray()
        writer.WriteEndObject()
        writer.Flush()
        ms.ToArray()

    /// <summary>Serializes an <see cref="ObservationsDocument"/> to UTF-8 JSON bytes.</summary>
    [<CompiledName("SerializeObservations")>]
    let serializeObservations (doc: ObservationsDocument) : byte array =
        use ms = new MemoryStream()
        use writer = new Utf8JsonWriter(ms, JsonWriterOptions(Indented = true))
        writer.WriteStartObject()
        writer.WriteString("$schema", doc.Schema)
        writer.WriteString("kitDigest", doc.KitDigest)
        writer.WritePropertyName "target"
        writeTargetObject writer doc.Target
        writer.WritePropertyName "claims"
        writeClaimsObject writer doc.Claims
        writer.WriteStartArray "records"

        for r in doc.Records do
            writer.WriteStartObject()
            writer.WriteString("caseId", r.CaseId)
            writer.WriteString("status", r.Status.WireValue)

            match r.OutputPath with
            | Some p -> writer.WriteString("outputPath", p)
            | None -> writer.WriteNull "outputPath"

            match r.OutputDir with
            | Some d -> writer.WriteString("outputDir", d)
            | None -> writer.WriteNull "outputDir"

            writer.WriteStartArray "diagnostics"

            for d in r.Diagnostics do
                writeDiagnosticObject writer d

            writer.WriteEndArray()
            writer.WriteStartArray "events"

            for ev in r.Events do
                writer.WriteStartObject()
                writer.WriteString("name", ev.Name)
                writer.WriteString("payloadJson", ev.PayloadJson)
                writer.WriteEndObject()

            writer.WriteEndArray()

            match r.ErrorMessage with
            | Some msg -> writer.WriteString("errorMessage", msg)
            | None -> writer.WriteNull "errorMessage"

            writer.WriteEndObject()

        writer.WriteEndArray()
        writer.WriteEndObject()
        writer.Flush()
        ms.ToArray()

    /// <summary>Serializes a <see cref="VerificationReport"/> to UTF-8 JSON bytes.</summary>
    [<CompiledName("SerializeReport")>]
    let serializeReport (report: VerificationReport) : byte array =
        use ms = new MemoryStream()
        use writer = new Utf8JsonWriter(ms, JsonWriterOptions(Indented = true))
        writer.WriteStartObject()
        writer.WriteString("$schema", report.Schema)
        writer.WriteString("contractFamilyVersion", report.ContractFamilyVersion)
        writer.WriteString("kitDigest", report.KitDigest)
        writer.WritePropertyName "target"
        writeTargetObject writer report.Target
        writer.WritePropertyName "claims"
        writeClaimsObject writer report.Claims
        writer.WriteBoolean("qualified", report.Qualified)
        writer.WriteStartObject "summary"
        writer.WriteNumber("total", report.Summary.Total)
        writer.WriteNumber("passed", report.Summary.Passed)
        writer.WriteNumber("failed", report.Summary.Failed)
        writer.WriteNumber("notClaimed", report.Summary.NotClaimed)
        writer.WriteNumber("errors", report.Summary.Errors)
        writer.WriteNumber("underClaims", report.Summary.UnderClaims)
        writer.WriteEndObject()
        writer.WriteStartArray "capabilities"

        for cap in report.Capabilities do
            writer.WriteStartObject()
            writer.WriteString("id", cap.Id.Value)
            writer.WriteBoolean("claimed", cap.Claimed)
            writer.WriteNumber("requiredCount", cap.RequiredCount)
            writer.WriteNumber("passedCount", cap.PassedCount)
            writer.WriteNumber("failedCount", cap.FailedCount)
            writer.WriteNumber("skippedCount", cap.SkippedCount)
            writer.WriteNumber("underClaimCount", cap.UnderClaimCount)
            writer.WriteBoolean("qualified", cap.Qualified)
            writer.WriteEndObject()

        writer.WriteEndArray()
        writer.WriteStartArray "results"

        for res in report.Results do
            writer.WriteStartObject()
            writer.WriteString("caseId", res.CaseId)
            writer.WriteStartArray "requires"

            for r in res.Requires do
                writer.WriteStringValue r.Value

            writer.WriteEndArray()
            writer.WriteString("verdict", res.Verdict.WireValue)

            match res.Message with
            | Some msg -> writer.WriteString("message", msg)
            | None -> writer.WriteNull "message"

            match res.Diff with
            | Some diff -> writer.WriteString("diff", diff)
            | None -> writer.WriteNull "diff"

            writer.WriteStartArray "diagnostics"

            for d in res.Diagnostics do
                writeDiagnosticObject writer d

            writer.WriteEndArray()
            writer.WriteEndObject()

        writer.WriteEndArray()
        writer.WriteEndObject()
        writer.Flush()
        ms.ToArray()

    let private requireFirstSchema (expectedUrl: string) (label: string) (el: JsonElement) : Result<unit, string> =
        if el.ValueKind <> JsonValueKind.Object then
            Error $"{label} must be a JSON object."
        else
            let props = el.EnumerateObject() |> Seq.toList

            match props with
            | [] -> Error $"{label} is missing required first member '$schema'."
            | first :: _ when first.Name <> "$schema" ->
                Error $"{label} must declare '$schema' as its first member."
            | first :: _ when
                first.Value.ValueKind <> JsonValueKind.String
                || first.Value.GetString() <> expectedUrl
                ->
                let actual =
                    if first.Value.ValueKind = JsonValueKind.String then
                        first.Value.GetString()
                    else
                        first.Value.GetRawText()

                Error $"Version mismatch in {label}: '$schema' is '{actual}', expected '{expectedUrl}'."
            | _ -> Ok()

    let private checkAllowedProps (label: string) (allowed: Set<string>) (el: JsonElement) : Result<unit, string> =
        let unknown =
            el.EnumerateObject()
            |> Seq.tryFind (fun p -> not (allowed.Contains p.Name))

        match unknown with
        | Some p -> Error $"{label} contains unknown property '{p.Name}'."
        | None -> Ok()

    let private reqString (label: string) (name: string) (el: JsonElement) : Result<string, string> =
        match el.TryGetProperty name with
        | true, v when v.ValueKind = JsonValueKind.String ->
            match v.GetString() with
            | null -> Error $"{label}.{name} cannot be null."
            | s -> Ok s
        | _ -> Error $"{label} is missing required string property '{name}'."

    let private reqNonEmptyString (label: string) (name: string) (el: JsonElement) : Result<string, string> =
        reqString label name el
        |> Result.bind (fun s ->
            if String.IsNullOrEmpty s then
                Error $"{label}.{name} must be non-empty."
            else
                Ok s)

    let private optString (label: string) (name: string) (el: JsonElement) : Result<string option, string> =
        match el.TryGetProperty name with
        | false, _ -> Ok None
        | true, v when v.ValueKind = JsonValueKind.Null -> Ok None
        | true, v when v.ValueKind = JsonValueKind.String -> Ok(Option.ofObj (v.GetString()))
        | _ -> Error $"{label}.{name} must be a string or null."

    let private reqBool (label: string) (name: string) (el: JsonElement) : Result<bool, string> =
        match el.TryGetProperty name with
        | true, v when v.ValueKind = JsonValueKind.True -> Ok true
        | true, v when v.ValueKind = JsonValueKind.False -> Ok false
        | _ -> Error $"{label} is missing required boolean property '{name}'."

    let private reqInt (label: string) (name: string) (el: JsonElement) : Result<int, string> =
        match el.TryGetProperty name with
        | true, v when v.ValueKind = JsonValueKind.Number ->
            match v.TryGetInt32() with
            | true, n when n >= 0 -> Ok n
            | _ -> Error $"{label}.{name} must be a non-negative integer."
        | _ -> Error $"{label} is missing required integer property '{name}'."

    let private parseDigest (label: string) (el: JsonElement) : Result<string, string> =
        reqString label "kitDigest" el
        |> Result.bind (fun d ->
            if digestPattern.IsMatch d then
                Ok d
            else
                Error $"{label}.kitDigest '{d}' must match '^sha256-[0-9a-f]{{64}}$'.")

    let private parseCapList (label: string) (propName: string) (el: JsonElement) : Result<CapabilityId list, string> =
        match el.TryGetProperty propName with
        | false, _ -> Error $"{label} is missing required array property '{propName}'."
        | true, arr when arr.ValueKind <> JsonValueKind.Array -> Error $"{label}.{propName} must be an array."
        | true, arr ->
            let items = ResizeArray<CapabilityId>()
            let mutable err: string option = None

            for entry in arr.EnumerateArray() do
                if err.IsNone then
                    if entry.ValueKind <> JsonValueKind.String then
                        err <- Some $"{label}.{propName} items must be strings."
                    else
                        match CapabilityId.Parse(entry.GetString()) with
                        | Ok id -> items.Add id
                        | Error msg -> err <- Some $"{label}.{propName}: {msg}"

            match err with
            | Some msg -> Error msg
            | None -> Ok(List.ofSeq items)

    let private parseClaimsElement (label: string) (el: JsonElement) : Result<CapabilityClaimSet, string> =
        requireFirstSchema MckContract.ClaimsSchemaUrl label el
        |> Result.bind (fun () -> checkAllowedProps label (set [ "$schema"; "include"; "exclude"; "critical" ]) el)
        |> Result.bind (fun () ->
            match parseCapList label "include" el, parseCapList label "exclude" el with
            | Error msg, _
            | _, Error msg -> Error msg
            | Ok inc, Ok exc ->
                let critRes =
                    match el.TryGetProperty "critical" with
                    | false, _ -> Ok None
                    | true, arr when arr.ValueKind <> JsonValueKind.Array -> Error $"{label}.critical must be an array."
                    | true, arr ->
                        let list = ResizeArray<string>()
                        let mutable err: string option = None

                        for entry in arr.EnumerateArray() do
                            if err.IsNone then
                                if entry.ValueKind <> JsonValueKind.String then
                                    err <- Some $"{label}.critical items must be strings."
                                else
                                    list.Add(entry.GetString() |> Option.ofObj |> Option.defaultValue "")

                        match err with
                        | Some msg -> Error msg
                        | None -> Ok(Some(List.ofSeq list))

                critRes
                |> Result.map (fun crit ->
                    {
                        Schema = MckContract.ClaimsSchemaUrl
                        Include = inc
                        Exclude = exc
                        Critical = crit
                    }))

    let private parseTargetElement (label: string) (el: JsonElement) : Result<TargetIdentity, string> =
        if el.ValueKind <> JsonValueKind.Object then
            Error $"{label} must be a JSON object."
        else
            checkAllowedProps label (set [ "kind"; "name"; "path"; "arguments" ]) el
            |> Result.bind (fun () ->
                match
                    reqString label "kind" el |> Result.bind TargetKind.Parse,
                    reqNonEmptyString label "name" el,
                    optString label "path" el
                with
                | Error msg, _, _
                | _, Error msg, _
                | _, _, Error msg -> Error msg
                | Ok kind, Ok name, Ok path ->
                    match el.TryGetProperty "arguments" with
                    | false, _ -> Error $"{label} is missing required array 'arguments'."
                    | true, arr when arr.ValueKind <> JsonValueKind.Array -> Error $"{label}.arguments must be an array."
                    | true, arr ->
                        let args = ResizeArray<string>()
                        let mutable err: string option = None

                        for entry in arr.EnumerateArray() do
                            if err.IsNone then
                                if entry.ValueKind <> JsonValueKind.String then
                                    err <- Some $"{label}.arguments items must be strings."
                                else
                                    args.Add(entry.GetString() |> Option.ofObj |> Option.defaultValue "")

                        match err with
                        | Some msg -> Error msg
                        | None ->
                            Ok
                                {
                                    Kind = kind
                                    Name = name
                                    Path = path
                                    Arguments = List.ofSeq args
                                })

    let private parseDiagnosticsArray (label: string) (el: JsonElement) : Result<ObservedDiagnostic list, string> =
        match el.TryGetProperty "diagnostics" with
        | false, _ -> Error $"{label} is missing required array 'diagnostics'."
        | true, arr when arr.ValueKind <> JsonValueKind.Array -> Error $"{label}.diagnostics must be an array."
        | true, arr ->
            let items = ResizeArray<ObservedDiagnostic>()
            let mutable err: string option = None

            for entry in arr.EnumerateArray() do
                if err.IsNone then
                    let itemLabel = $"{label}.diagnostics[]"

                    if entry.ValueKind <> JsonValueKind.Object then
                        err <- Some $"{itemLabel} must be an object."
                    else
                        let parsed =
                            checkAllowedProps itemLabel (set [ "code"; "stage"; "cursor"; "message" ]) entry
                            |> Result.bind (fun () ->
                                match
                                    reqNonEmptyString itemLabel "code" entry,
                                    optString itemLabel "stage" entry,
                                    optString itemLabel "cursor" entry,
                                    reqString itemLabel "message" entry
                                with
                                | Error msg, _, _, _
                                | _, Error msg, _, _
                                | _, _, Error msg, _
                                | _, _, _, Error msg -> Error msg
                                | Ok code, Ok stage, Ok cursor, Ok message ->
                                    Ok
                                        {
                                            Code = code
                                            Stage = stage
                                            Cursor = cursor
                                            Message = message
                                        })

                        match parsed with
                        | Ok d -> items.Add d
                        | Error msg -> err <- Some msg

            match err with
            | Some msg -> Error msg
            | None -> Ok(List.ofSeq items)

    /// <summary>Parses and validates an <c>observations.json</c> document from UTF-8 bytes.</summary>
    [<CompiledName("ParseObservations")>]
    let parseObservations (bytes: byte array) : Result<ObservationsDocument, string> =
        try
            use doc = JsonDocument.Parse bytes
            let root = doc.RootElement
            let label = "observations"

            requireFirstSchema MckContract.ObservationsSchemaUrl label root
            |> Result.bind (fun () -> checkAllowedProps label (set [ "$schema"; "kitDigest"; "target"; "claims"; "records" ]) root)
            |> Result.bind (fun () ->
                let targetRes =
                    match root.TryGetProperty "target" with
                    | true, el -> parseTargetElement "observations.target" el
                    | false, _ -> Error "observations is missing required property 'target'."

                let claimsRes =
                    match root.TryGetProperty "claims" with
                    | true, el -> parseClaimsElement "observations.claims" el
                    | false, _ -> Error "observations is missing required property 'claims'."

                let recordsRes =
                    match root.TryGetProperty "records" with
                    | false, _ -> Error "observations is missing required array 'records'."
                    | true, arr when arr.ValueKind <> JsonValueKind.Array -> Error "observations.records must be an array."
                    | true, arr ->
                        let records = ResizeArray<ObservationRecord>()
                        let mutable err: string option = None

                        for entry in arr.EnumerateArray() do
                            if err.IsNone then
                                let rLabel = "observations.records[]"

                                if entry.ValueKind <> JsonValueKind.Object then
                                    err <- Some $"{rLabel} must be an object."
                                else
                                    let parsed =
                                        checkAllowedProps
                                            rLabel
                                            (set [ "caseId"; "status"; "outputPath"; "outputDir"; "diagnostics"; "events"; "errorMessage" ])
                                            entry
                                        |> Result.bind (fun () ->
                                            let eventsRes =
                                                match entry.TryGetProperty "events" with
                                                | false, _ -> Error $"{rLabel} is missing required array 'events'."
                                                | true, evArr when evArr.ValueKind <> JsonValueKind.Array ->
                                                    Error $"{rLabel}.events must be an array."
                                                | true, evArr ->
                                                    let evs = ResizeArray<ObservedEvent>()
                                                    let mutable evErr: string option = None

                                                    for ev in evArr.EnumerateArray() do
                                                        if evErr.IsNone then
                                                            let evLabel = $"{rLabel}.events[]"

                                                            if ev.ValueKind <> JsonValueKind.Object then
                                                                evErr <- Some $"{evLabel} must be an object."
                                                            else
                                                                match
                                                                    checkAllowedProps evLabel (set [ "name"; "payloadJson" ]) ev,
                                                                    reqNonEmptyString evLabel "name" ev,
                                                                    reqString evLabel "payloadJson" ev
                                                                with
                                                                | Error m, _, _
                                                                | _, Error m, _
                                                                | _, _, Error m -> evErr <- Some m
                                                                | Ok(), Ok name, Ok payload ->
                                                                    evs.Add { Name = name; PayloadJson = payload }

                                                    match evErr with
                                                    | Some m -> Error m
                                                    | None -> Ok(List.ofSeq evs)

                                            match
                                                reqNonEmptyString rLabel "caseId" entry,
                                                reqString rLabel "status" entry |> Result.bind ObservationStatus.Parse,
                                                optString rLabel "outputPath" entry,
                                                optString rLabel "outputDir" entry,
                                                parseDiagnosticsArray rLabel entry,
                                                eventsRes,
                                                optString rLabel "errorMessage" entry
                                            with
                                            | Ok cid, Ok status, Ok outPath, Ok outDir, Ok diags, Ok evs, Ok errMsg ->
                                                Ok
                                                    {
                                                        CaseId = cid
                                                        Status = status
                                                        OutputPath = outPath
                                                        OutputDir = outDir
                                                        Diagnostics = diags
                                                        Events = evs
                                                        ErrorMessage = errMsg
                                                    }
                                            | Error m, _, _, _, _, _, _
                                            | _, Error m, _, _, _, _, _
                                            | _, _, Error m, _, _, _, _
                                            | _, _, _, Error m, _, _, _
                                            | _, _, _, _, Error m, _, _
                                            | _, _, _, _, _, Error m, _
                                            | _, _, _, _, _, _, Error m -> Error m)

                                    match parsed with
                                    | Ok r -> records.Add r
                                    | Error m -> err <- Some m

                        match err with
                        | Some m -> Error m
                        | None -> Ok(List.ofSeq records)

                match parseDigest label root, targetRes, claimsRes, recordsRes with
                | Ok digest, Ok target, Ok claims, Ok records ->
                    Ok
                        {
                            Schema = MckContract.ObservationsSchemaUrl
                            KitDigest = digest
                            Target = target
                            Claims = claims
                            Records = records
                        }
                | Error m, _, _, _
                | _, Error m, _, _
                | _, _, Error m, _
                | _, _, _, Error m -> Error m)
        with :? JsonException as ex ->
            Error $"observations.json is not valid JSON: {ex.Message}"

    /// <summary>Parses and validates a <c>report.json</c> document from UTF-8 bytes.</summary>
    [<CompiledName("ParseReport")>]
    let parseReport (bytes: byte array) : Result<VerificationReport, string> =
        try
            use doc = JsonDocument.Parse bytes
            let root = doc.RootElement
            let label = "report"

            requireFirstSchema MckContract.ReportSchemaUrl label root
            |> Result.bind (fun () ->
                checkAllowedProps
                    label
                    (set
                        [
                            "$schema"
                            "contractFamilyVersion"
                            "kitDigest"
                            "target"
                            "claims"
                            "qualified"
                            "summary"
                            "capabilities"
                            "results"
                        ])
                    root)
            |> Result.bind (fun () ->
                let versionRes =
                    reqString label "contractFamilyVersion" root
                    |> Result.bind (fun v ->
                        if v = MckContract.ContractFamilyVersion then
                            Ok v
                        else
                            Error $"Version mismatch in report: contractFamilyVersion is '{v}', expected '{MckContract.ContractFamilyVersion}'.")

                let targetRes =
                    match root.TryGetProperty "target" with
                    | true, el -> parseTargetElement "report.target" el
                    | false, _ -> Error "report is missing required property 'target'."

                let claimsRes =
                    match root.TryGetProperty "claims" with
                    | true, el -> parseClaimsElement "report.claims" el
                    | false, _ -> Error "report is missing required property 'claims'."

                let summaryRes =
                    match root.TryGetProperty "summary" with
                    | false, _ -> Error "report is missing required object 'summary'."
                    | true, el when el.ValueKind <> JsonValueKind.Object -> Error "report.summary must be an object."
                    | true, el ->
                        checkAllowedProps
                            "report.summary"
                            (set [ "total"; "passed"; "failed"; "notClaimed"; "errors"; "underClaims" ])
                            el
                        |> Result.bind (fun () ->
                            match
                                reqInt "report.summary" "total" el,
                                reqInt "report.summary" "passed" el,
                                reqInt "report.summary" "failed" el,
                                reqInt "report.summary" "notClaimed" el,
                                reqInt "report.summary" "errors" el,
                                reqInt "report.summary" "underClaims" el
                            with
                            | Ok total, Ok passed, Ok failed, Ok notClaimed, Ok errors, Ok underClaims ->
                                Ok
                                    {
                                        Total = total
                                        Passed = passed
                                        Failed = failed
                                        NotClaimed = notClaimed
                                        Errors = errors
                                        UnderClaims = underClaims
                                    }
                            | Error m, _, _, _, _, _
                            | _, Error m, _, _, _, _
                            | _, _, Error m, _, _, _
                            | _, _, _, Error m, _, _
                            | _, _, _, _, Error m, _
                            | _, _, _, _, _, Error m -> Error m)

                let capsRes =
                    match root.TryGetProperty "capabilities" with
                    | false, _ -> Error "report is missing required array 'capabilities'."
                    | true, arr when arr.ValueKind <> JsonValueKind.Array -> Error "report.capabilities must be an array."
                    | true, arr ->
                        let list = ResizeArray<CapabilitySummary>()
                        let mutable err: string option = None

                        for entry in arr.EnumerateArray() do
                            if err.IsNone then
                                let cLabel = "report.capabilities[]"

                                if entry.ValueKind <> JsonValueKind.Object then
                                    err <- Some $"{cLabel} must be an object."
                                else
                                    let parsed =
                                        checkAllowedProps
                                            cLabel
                                            (set
                                                [
                                                    "id"
                                                    "claimed"
                                                    "requiredCount"
                                                    "passedCount"
                                                    "failedCount"
                                                    "skippedCount"
                                                    "underClaimCount"
                                                    "qualified"
                                                ])
                                            entry
                                        |> Result.bind (fun () ->
                                            match
                                                reqString cLabel "id" entry |> Result.bind CapabilityId.Parse,
                                                reqBool cLabel "claimed" entry,
                                                reqInt cLabel "requiredCount" entry,
                                                reqInt cLabel "passedCount" entry,
                                                reqInt cLabel "failedCount" entry,
                                                reqInt cLabel "skippedCount" entry,
                                                reqInt cLabel "underClaimCount" entry,
                                                reqBool cLabel "qualified" entry
                                            with
                                            | Ok id, Ok claimed, Ok reqC, Ok passC, Ok failC, Ok skipC, Ok underC, Ok qual ->
                                                Ok
                                                    {
                                                        Id = id
                                                        Claimed = claimed
                                                        RequiredCount = reqC
                                                        PassedCount = passC
                                                        FailedCount = failC
                                                        SkippedCount = skipC
                                                        UnderClaimCount = underC
                                                        Qualified = qual
                                                    }
                                            | Error m, _, _, _, _, _, _, _
                                            | _, Error m, _, _, _, _, _, _
                                            | _, _, Error m, _, _, _, _, _
                                            | _, _, _, Error m, _, _, _, _
                                            | _, _, _, _, Error m, _, _, _
                                            | _, _, _, _, _, Error m, _, _
                                            | _, _, _, _, _, _, Error m, _
                                            | _, _, _, _, _, _, _, Error m -> Error m)

                                    match parsed with
                                    | Ok cs -> list.Add cs
                                    | Error m -> err <- Some m

                        match err with
                        | Some m -> Error m
                        | None -> Ok(List.ofSeq list)

                let resultsRes =
                    match root.TryGetProperty "results" with
                    | false, _ -> Error "report is missing required array 'results'."
                    | true, arr when arr.ValueKind <> JsonValueKind.Array -> Error "report.results must be an array."
                    | true, arr ->
                        let list = ResizeArray<CaseResult>()
                        let mutable err: string option = None

                        for entry in arr.EnumerateArray() do
                            if err.IsNone then
                                let rLabel = "report.results[]"

                                if entry.ValueKind <> JsonValueKind.Object then
                                    err <- Some $"{rLabel} must be an object."
                                else
                                    let parsed =
                                        checkAllowedProps
                                            rLabel
                                            (set [ "caseId"; "requires"; "verdict"; "message"; "diff"; "diagnostics" ])
                                            entry
                                        |> Result.bind (fun () ->
                                            match
                                                reqNonEmptyString rLabel "caseId" entry,
                                                parseCapList rLabel "requires" entry,
                                                reqString rLabel "verdict" entry |> Result.bind CaseVerdict.Parse,
                                                optString rLabel "message" entry,
                                                optString rLabel "diff" entry,
                                                parseDiagnosticsArray rLabel entry
                                            with
                                            | Ok cid, Ok reqs, Ok verdict, Ok msg, Ok diff, Ok diags ->
                                                if List.isEmpty reqs then
                                                    Error $"{rLabel}.requires must be non-empty."
                                                else
                                                    Ok
                                                        {
                                                            CaseId = cid
                                                            Requires = reqs
                                                            Verdict = verdict
                                                            Message = msg
                                                            Diff = diff
                                                            Diagnostics = diags
                                                        }
                                            | Error m, _, _, _, _, _
                                            | _, Error m, _, _, _, _
                                            | _, _, Error m, _, _, _
                                            | _, _, _, Error m, _, _
                                            | _, _, _, _, Error m, _
                                            | _, _, _, _, _, Error m -> Error m)

                                    match parsed with
                                    | Ok cr -> list.Add cr
                                    | Error m -> err <- Some m

                        match err with
                        | Some m -> Error m
                        | None -> Ok(List.ofSeq list)

                match versionRes, parseDigest label root, targetRes, claimsRes, reqBool label "qualified" root, summaryRes, capsRes, resultsRes with
                | Ok ver, Ok digest, Ok target, Ok claims, Ok qualified, Ok summary, Ok caps, Ok results ->
                    Ok
                        {
                            Schema = MckContract.ReportSchemaUrl
                            ContractFamilyVersion = ver
                            KitDigest = digest
                            Target = target
                            Claims = claims
                            Qualified = qualified
                            Summary = summary
                            Capabilities = caps
                            Results = results
                        }
                | Error m, _, _, _, _, _, _, _
                | _, Error m, _, _, _, _, _, _
                | _, _, Error m, _, _, _, _, _
                | _, _, _, Error m, _, _, _, _
                | _, _, _, _, Error m, _, _, _
                | _, _, _, _, _, Error m, _, _
                | _, _, _, _, _, _, Error m, _
                | _, _, _, _, _, _, _, Error m -> Error m)
        with :? JsonException as ex ->
            Error $"report.json is not valid JSON: {ex.Message}"

    /// <summary>Writes bytes atomically using a sibling temporary file and replace-move.</summary>
    [<CompiledName("WriteFileAtomic")>]
    let writeFileAtomic (path: string, bytes: byte array) : unit =
        let fullPath = Path.GetFullPath path

        match Path.GetDirectoryName fullPath with
        | null -> ()
        | dir when not (String.IsNullOrEmpty dir) -> Directory.CreateDirectory dir |> ignore
        | _ -> ()

        let tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp"

        try
            File.WriteAllBytes(tempPath, bytes)
            File.Move(tempPath, fullPath, overwrite = true)
        with _ ->
            try
                if File.Exists tempPath then
                    File.Delete tempPath
            with _ ->
                ()

            reraise ()
