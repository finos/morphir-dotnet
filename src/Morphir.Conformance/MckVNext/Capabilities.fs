// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
namespace Morphir.Conformance.MckVNext

open System
open System.Collections.Generic
open System.IO
open System.Text
open System.Text.Json
open CsToml
open CsToml.Values

/// <summary>Registered capability vocabulary loaded from <c>capabilities.toml</c> or the built-in default registry.</summary>
[<Sealed>]
type CapabilityVocabulary private (entries: CapabilityEntry list) =
    let byId =
        entries
        |> List.map (fun entry -> entry.Id.Value, entry)
        |> dict

    /// <summary>All registered entries.</summary>
    member _.Entries = entries

    /// <summary>Whether <paramref name="id"/> is registered in this vocabulary.</summary>
    member _.Contains(id: CapabilityId) : bool = byId.ContainsKey id.Value

    /// <summary>Looks up a registered entry by identifier.</summary>
    member _.TryFind(id: CapabilityId) : CapabilityEntry option =
        match byId.TryGetValue id.Value with
        | true, entry -> Some entry
        | false, _ -> None

    /// <summary>Default built-in capability vocabulary matching <c>spec/mck/capabilities.toml</c> (<c>0.1.0-preview.1</c>).</summary>
    static member Default: CapabilityVocabulary =
        let mk id ns desc =
            {
                Id = CapabilityId.Create id
                Namespace = ns
                Description = desc
            }

        CapabilityVocabulary
            [
                // IR Codecs
                mk "ir.codec.v3.json" CapabilityNamespace.IrCodec "IR v3 JSON codec support (single-file layout)."
                mk "ir.codec.v3.json.single.distribution" CapabilityNamespace.IrCodec "IR v3 JSON single-file Distribution codec."
                mk "ir.codec.v4.json" CapabilityNamespace.IrCodec "IR v4 JSON codec support across layouts and node kinds."
                mk "ir.codec.v4.json.single.name" CapabilityNamespace.IrCodec "IR v4 JSON single-file Name/Path/FQName codec."
                mk "ir.codec.v4.json.single.type" CapabilityNamespace.IrCodec "IR v4 JSON single-file Type expression codec."
                mk "ir.codec.v4.json.single.value" CapabilityNamespace.IrCodec "IR v4 JSON single-file Value expression codec."
                mk "ir.codec.v4.json.single.definition" CapabilityNamespace.IrCodec "IR v4 JSON single-file Definition and Specification codec."
                mk "ir.codec.v4.json.single.distribution" CapabilityNamespace.IrCodec "IR v4 JSON single-file Distribution and IRFile codec."
                mk "ir.codec.v4.json.tree" CapabilityNamespace.IrCodec "IR v4 JSON document-tree read and write support."
                mk "ir.codec.v4.yaml" CapabilityNamespace.IrCodec "IR v4 YAML codec support across layouts and node kinds."
                mk "ir.codec.v4.yaml.single.value" CapabilityNamespace.IrCodec "IR v4 YAML single-file Value expression codec."
                mk "ir.codec.v4.yaml.tree" CapabilityNamespace.IrCodec "IR v4 YAML document-tree read and write support."
                mk "ir.codec.v4.ion" CapabilityNamespace.IrCodec "IR v4 Ion codec support across layouts and node kinds."
                mk "ir.codec.v4.ion.single.value" CapabilityNamespace.IrCodec "IR v4 Ion single-file Value expression codec."
                mk "ir.codec.v4.ion.single.type" CapabilityNamespace.IrCodec "IR v4 Ion single-file Type expression codec."
                mk "ir.codec.v4.ion.tree" CapabilityNamespace.IrCodec "IR v4 Ion document-tree read and write support."
                // IR Semantic Features
                mk "ir.feature.types" CapabilityNamespace.IrFeature "IR type expressions."
                mk "ir.feature.types.record" CapabilityNamespace.IrFeature "IR record type expressions."
                mk "ir.feature.types.variables" CapabilityNamespace.IrFeature "IR type variables and polymorphism."
                mk "ir.feature.values" CapabilityNamespace.IrFeature "IR value expressions."
                mk "ir.feature.values.bool" CapabilityNamespace.IrFeature "IR Boolean literal and constant value expressions."
                mk "ir.feature.values.pattern-match" CapabilityNamespace.IrFeature "IR pattern matching value expressions."
                mk "ir.feature.definitions.access" CapabilityNamespace.IrFeature "IR access-controlled type and value definitions."
                // MEP Protocol Surfaces
                mk "mep.0_1.lifecycle" CapabilityNamespace.Mep "Legacy MEP 0.1 initialize, compile/generate, shutdown, and exit lifecycle."
                mk "mep.0_2.lifecycle" CapabilityNamespace.Mep "MEP 0.2 describe, initialize, notifications, shutdown, and exit lifecycle."
                mk "mep.0_2.model-transport.json" CapabilityNamespace.Mep "MEP 0.2 compileModel/generateModel with JSON model payloads."
                mk "mep.0_2.model-transport.ion" CapabilityNamespace.Mep "MEP 0.2 compileModel/generateModel with rich Ion model payloads."
                mk "mep.0_2.model-access" CapabilityNamespace.Mep "MEP 0.2 bounded model-access pagination and inspection."
                // Extension Directional IR Role Claims
                mk "ext.frontend.ir.feature.types" CapabilityNamespace.ExtensionRole "Frontend lowers IR type expressions."
                mk "ext.frontend.ir.feature.types.record" CapabilityNamespace.ExtensionRole "Frontend lowers IR record type expressions."
                mk "ext.frontend.ir.feature.types.variables" CapabilityNamespace.ExtensionRole "Frontend lowers IR type variables."
                mk "ext.frontend.ir.feature.values" CapabilityNamespace.ExtensionRole "Frontend lowers IR value expressions."
                mk "ext.frontend.ir.feature.values.bool" CapabilityNamespace.ExtensionRole "Frontend lowers IR Boolean constants and expressions."
                mk "ext.backend.ir.feature.types" CapabilityNamespace.ExtensionRole "Backend accepts IR type expressions."
                mk "ext.backend.ir.feature.values" CapabilityNamespace.ExtensionRole "Backend accepts IR value expressions."
                mk "ext.backend.ir.feature.values.bool" CapabilityNamespace.ExtensionRole "Backend accepts IR Boolean expressions."
                mk "ext.transform.consumes.ir.feature.values.pattern-match" CapabilityNamespace.ExtensionRole "Transform consumes pattern-matching IR value expressions."
                mk "ext.transform.emits.ir.feature.values" CapabilityNamespace.ExtensionRole "Transform emits lowered IR value expressions."
                // Morphir Runtimes
                mk "runtime.wasm.extism-kernel-v1" CapabilityNamespace.Runtime "WASM extension host supporting the extism-kernel-v1 execution profile."
                mk "runtime.wasm.extism-kernel-v1.metering" CapabilityNamespace.Runtime "WASM host enforcing instruction/fuel budgets under extism-kernel-v1."
                mk "runtime.wasm.extism-kernel-v1.notifications" CapabilityNamespace.Runtime "WASM host delivering MEP notifications to opting-in Extism guests."
                mk "runtime.cli.compile-json" CapabilityNamespace.Runtime "Morphir CLI supporting `morphir compile --json` JSON-Lines reporting."
                mk "runtime.eval.v4.values" CapabilityNamespace.Runtime "Morphir runtime evaluator for IR v4 value expressions."
            ]

    static member private TryGetKey(node: TomlDocumentNode, key: string) : TomlDocumentNode option =
        let mutable found: TomlDocumentNode option = None
        let mutable en = node.GetEnumerator()

        while en.MoveNext() && found.IsNone do
            let entry = en.Current

            if String.Equals(entry.Key.GetString(), key, StringComparison.Ordinal) then
                found <- Some entry.Value

        found

    /// <summary>Parses a <c>capabilities.toml</c> registry from UTF-8 bytes.</summary>
    static member ParseToml(bytes: byte array) : Result<CapabilityVocabulary, string> =
        try
            let doc = CsTomlSerializer.Deserialize<TomlDocument>(ReadOnlySpan bytes, null)
            let root = doc.RootNode

            let versionOk =
                match CapabilityVocabulary.TryGetKey(root, "contract_family_version") with
                | Some vNode ->
                    let v = vNode.GetString()

                    if v = MckContract.ContractFamilyVersion then
                        Ok()
                    else
                        Error
                            $"Unsupported capabilities contract_family_version '{v}'; expected '{MckContract.ContractFamilyVersion}'."
                | None -> Ok()

            match versionOk with
            | Error err -> Error err
            | Ok() ->
                match CapabilityVocabulary.TryGetKey(root, "capability") with
                | None -> Error "capabilities.toml must contain [[capability]] entries."
                | Some arrNode when arrNode.ValueType <> TomlValueType.Array ->
                    Error "capabilities.toml 'capability' must be an array of tables."
                | Some arrNode ->
                    let count = arrNode.GetArray().Count
                    let entries = ResizeArray<CapabilityEntry>()
                    let seen = HashSet<string>(StringComparer.Ordinal)
                    let mutable error: string option = None
                    let mutable idx = 0

                    while idx < count && error.IsNone do
                        let item = arrNode[idx]

                        match CapabilityVocabulary.TryGetKey(item, "id"), CapabilityVocabulary.TryGetKey(item, "namespace") with
                        | Some idNode, Some nsNode ->
                            let rawId = idNode.GetString()
                            let rawNs = nsNode.GetString()

                            let desc =
                                match CapabilityVocabulary.TryGetKey(item, "description") with
                                | Some dNode -> dNode.GetString()
                                | None -> ""

                            match CapabilityId.Parse rawId, CapabilityNamespace.Parse rawNs with
                            | Error msg, _ -> error <- Some $"capabilities.toml entry #{idx + 1}: {msg}"
                            | _, Error msg -> error <- Some $"capabilities.toml entry #{idx + 1}: {msg}"
                            | Ok id, Ok ns ->
                                if not (seen.Add id.Value) then
                                    error <- Some $"Duplicate capability id '{id.Value}' in capabilities.toml."
                                else
                                    entries.Add
                                        {
                                            Id = id
                                            Namespace = ns
                                            Description = desc
                                        }
                        | _ ->
                            error <- Some $"capabilities.toml entry #{idx + 1} is missing required 'id' or 'namespace'."

                        idx <- idx + 1

                    match error with
                    | Some err -> Error err
                    | None -> Ok(CapabilityVocabulary(List.ofSeq entries))
        with ex ->
            Error $"Failed to parse capabilities.toml: {ex.Message}"

    /// <summary>Loads a capability vocabulary from a file path, or returns <see cref="Default"/> when null/empty.</summary>
    static member LoadOrDefault(vocabPath: string | null, kitRoot: string | null) : Result<CapabilityVocabulary, string> =
        let explicit =
            match vocabPath with
            | null -> None
            | text when String.IsNullOrWhiteSpace text -> None
            | text -> Some text

        match explicit with
        | Some path ->
            if not (File.Exists path) then
                Error $"Capability vocabulary file '{path}' does not exist."
            else
                CapabilityVocabulary.ParseToml(File.ReadAllBytes path)
        | None ->
            // Look up a sibling/ancestor capabilities.toml starting from kitRoot (if any), else built-in default.
            let rec findUp (dir: DirectoryInfo | null) =
                match dir with
                | null -> None
                | d ->
                    let candidate = Path.Combine(d.FullName, "capabilities.toml")

                    if File.Exists candidate then
                        Some candidate
                    else
                        findUp d.Parent

            let discovered =
                match kitRoot with
                | null -> None
                | text when String.IsNullOrWhiteSpace text -> None
                | text ->
                    let full = Path.GetFullPath text

                    let startDir: DirectoryInfo | null =
                        if Directory.Exists full then
                            DirectoryInfo full
                        else
                            Directory.GetParent full

                    findUp startDir

            match discovered with
            | Some path -> CapabilityVocabulary.ParseToml(File.ReadAllBytes path)
            | None -> Ok CapabilityVocabulary.Default

    override this.ToString() = $"CapabilityVocabulary({entries.Length} entries)"

/// <summary>Pure hierarchical dot-segment capability claim resolution and MEP describe projection.</summary>
[<RequireQualifiedAccess>]
module CapabilityResolution =
    /// <summary>
    /// Whether capability <paramref name="capability"/> is claimed by <paramref name="claims"/>:
    /// at least one entry in <c>include</c> equals or is a dot-segment prefix of <paramref name="capability"/>,
    /// and no entry in <c>exclude</c> equals or is a dot-segment prefix of <paramref name="capability"/>.
    /// </summary>
    [<CompiledName("IsClaimed")>]
    let isClaimed (claims: CapabilityClaimSet) (capability: CapabilityId) : bool =
        let included = claims.Include |> List.exists (fun prefix -> prefix.Covers capability)
        let excluded = claims.Exclude |> List.exists (fun prefix -> prefix.Covers capability)
        included && not excluded

    /// <summary>
    /// Whether a case with <paramref name="requires"/> is required by <paramref name="claims"/>:
    /// <paramref name="requires"/> is non-empty and every required capability is claimed.
    /// </summary>
    [<CompiledName("IsCaseRequired")>]
    let isCaseRequired (claims: CapabilityClaimSet) (requires: CapabilityId list) : bool =
        not (List.isEmpty requires) && (requires |> List.forall (isClaimed claims))

    /// <summary>For C# callers: whether a case's required capabilities are satisfied by <paramref name="claims"/>.</summary>
    [<CompiledName("IsCaseRequiredList")>]
    let isCaseRequiredList (claims: CapabilityClaimSet, requires: IReadOnlyList<CapabilityId>) : bool =
        isCaseRequired claims (List.ofSeq requires)

    /// <summary>
    /// Deterministically projects a MEP <c>morphir.extension.describe</c> result JSON object into a unified
    /// <see cref="CapabilityClaimSet"/>.
    /// </summary>
    [<CompiledName("ProjectMepDescribe")>]
    let projectMepDescribe (describeElement: JsonElement) : Result<CapabilityClaimSet, string> =
        if describeElement.ValueKind <> JsonValueKind.Object then
            Error "MEP describe payload must be a JSON object."
        else
            let includes = ResizeArray<CapabilityId>()
            let excludes = ResizeArray<CapabilityId>()
            let seenInc = HashSet<string>(StringComparer.Ordinal)
            let seenExc = HashSet<string>(StringComparer.Ordinal)
            let mutable err: string option = None

            let addInclude (raw: string) =
                match CapabilityId.Parse raw with
                | Ok id ->
                    if seenInc.Add id.Value then
                        includes.Add id
                | Error msg -> err <- Some msg

            let addExclude (raw: string) =
                match CapabilityId.Parse raw with
                | Ok id ->
                    if seenExc.Add id.Value then
                        excludes.Add id
                | Error msg -> err <- Some msg

            // 1. protocolVersions
            match describeElement.TryGetProperty "protocolVersions" with
            | true, versions when versions.ValueKind = JsonValueKind.Array ->
                for item in versions.EnumerateArray() do
                    if item.ValueKind = JsonValueKind.String then
                        match item.GetString() with
                        | null -> ()
                        | v when v = "0.1" || v.StartsWith("0.1.", StringComparison.Ordinal) ->
                            addInclude "mep.0_1.lifecycle"
                        | v when v = "0.2" || v.StartsWith("0.2.", StringComparison.Ordinal) ->
                            addInclude "mep.0_2.lifecycle"
                        | _ -> ()
            | _ -> ()

            // 2. capabilities
            match describeElement.TryGetProperty "capabilities" with
            | true, caps when caps.ValueKind = JsonValueKind.Object ->
                // 2a. modelTransport (ModelTransportSupport object with `tuples` array, or flat tuple array)
                let projectTransportTuples (tuples: JsonElement) =
                    for item in tuples.EnumerateArray() do
                        if item.ValueKind = JsonValueKind.Object then
                            match item.TryGetProperty "codec" with
                            | true, codecEl when codecEl.ValueKind = JsonValueKind.String ->
                                match codecEl.GetString() with
                                | "morphir-json" -> addInclude "mep.0_2.model-transport.json"
                                | "ion-binary"
                                | "morphir-ion"
                                | "ion-text" -> addInclude "mep.0_2.model-transport.ion"
                                | _ -> ()
                            | _ -> ()

                match caps.TryGetProperty "modelTransport" with
                | true, transportObj when transportObj.ValueKind = JsonValueKind.Object ->
                    match transportObj.TryGetProperty "tuples" with
                    | true, tuples when tuples.ValueKind = JsonValueKind.Array -> projectTransportTuples tuples
                    | _ -> ()
                | true, transports when transports.ValueKind = JsonValueKind.Array ->
                    projectTransportTuples transports
                | _ -> ()

                // 2b. modelAccess (ModelAccessSupport object with non-empty `tuples` array, or legacy `supported: true`)
                match caps.TryGetProperty "modelAccess" with
                | true, ma when ma.ValueKind = JsonValueKind.Object ->
                    match ma.TryGetProperty "tuples" with
                    | true, tuples when tuples.ValueKind = JsonValueKind.Array ->
                        let hasTupleObject =
                            tuples.EnumerateArray()
                            |> Seq.exists (fun item -> item.ValueKind = JsonValueKind.Object)

                        if hasTupleObject then
                            addInclude "mep.0_2.model-access"
                    | _ ->
                        match ma.TryGetProperty "supported" with
                        | true, sup when sup.ValueKind = JsonValueKind.True -> addInclude "mep.0_2.model-access"
                        | _ -> ()
                | _ -> ()

                let projectFeatureMap (rolePrefix: string) (featureMap: JsonElement) =
                    if featureMap.ValueKind = JsonValueKind.Object then
                        for prop in featureMap.EnumerateObject() do
                            let area = prop.Name
                            let spec = prop.Value

                            if spec.ValueKind = JsonValueKind.Object then
                                let support =
                                    match spec.TryGetProperty "support" with
                                    | true, s when s.ValueKind = JsonValueKind.String -> s.GetString()
                                    | _ -> null

                                match support with
                                | "full" -> addInclude $"{rolePrefix}.ir.feature.{area}"
                                | "partial" ->
                                    let hasOnly =
                                        match spec.TryGetProperty "only" with
                                        | true, arr when arr.ValueKind = JsonValueKind.Array && arr.GetArrayLength() > 0 ->
                                            for item in arr.EnumerateArray() do
                                                if item.ValueKind = JsonValueKind.String then
                                                    match item.GetString() with
                                                    | null -> ()
                                                    | tag -> addInclude $"{rolePrefix}.ir.feature.{area}.{tag}"

                                            true
                                        | _ -> false

                                    if not hasOnly then
                                        addInclude $"{rolePrefix}.ir.feature.{area}"

                                    match spec.TryGetProperty "without" with
                                    | true, arr when arr.ValueKind = JsonValueKind.Array ->
                                        for item in arr.EnumerateArray() do
                                            if item.ValueKind = JsonValueKind.String then
                                                match item.GetString() with
                                                | null -> ()
                                                | tag -> addExclude $"{rolePrefix}.ir.feature.{area}.{tag}"
                                    | _ -> ()
                                | "none"
                                | null -> ()
                                | _ -> ()

                // 2c. frontend.lowers
                match caps.TryGetProperty "frontend" with
                | true, fe when fe.ValueKind = JsonValueKind.Object ->
                    match fe.TryGetProperty "lowers" with
                    | true, lowers -> projectFeatureMap "ext.frontend" lowers
                    | _ -> ()
                | _ -> ()

                // 2d. backend.accepts
                match caps.TryGetProperty "backend" with
                | true, be when be.ValueKind = JsonValueKind.Object ->
                    match be.TryGetProperty "accepts" with
                    | true, accepts -> projectFeatureMap "ext.backend" accepts
                    | _ -> ()
                | _ -> ()

                // 2e. transform.consumes / transform.emits
                match caps.TryGetProperty "transform" with
                | true, tr when tr.ValueKind = JsonValueKind.Object ->
                    match tr.TryGetProperty "consumes" with
                    | true, consumes -> projectFeatureMap "ext.transform.consumes" consumes
                    | _ -> ()

                    match tr.TryGetProperty "emits" with
                    | true, emits -> projectFeatureMap "ext.transform.emits" emits
                    | _ -> ()
                | _ -> ()
            | _ -> ()

            match err with
            | Some msg -> Error msg
            | None ->
                Ok
                    {
                        Schema = MckContract.ClaimsSchemaUrl
                        Include = List.ofSeq includes
                        Exclude = List.ofSeq excludes
                        Critical = None
                    }

    /// <summary>Parses a <c>claims.json</c> or <c>claims.toml</c> document with exact prerelease schema matching.</summary>
    [<CompiledName("ParseClaimsFile")>]
    let parseClaimsFile (path: string) : Result<CapabilityClaimSet, string> =
        if not (File.Exists path) then
            Error $"Claims file '{path}' does not exist."
        else
            let bytes = File.ReadAllBytes path

            let isJson =
                path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                || (let trimmed = Encoding.UTF8.GetString(bytes).TrimStart() in trimmed.StartsWith('{'))

            if isJson then
                try
                    use doc = JsonDocument.Parse bytes
                    let root = doc.RootElement

                    if root.ValueKind <> JsonValueKind.Object then
                        Error $"Claims file '{path}' must be a JSON object."
                    else
                        let props = root.EnumerateObject() |> Seq.toList

                        match props with
                        | [] -> Error $"Claims file '{path}' is missing required first member '$schema'."
                        | first :: _ when first.Name <> "$schema" ->
                            Error $"Claims file '{path}' must have '$schema' as its first member."
                        | first :: _ when
                            first.Value.ValueKind <> JsonValueKind.String
                            || first.Value.GetString() <> MckContract.ClaimsSchemaUrl
                            ->
                            let actual = if first.Value.ValueKind = JsonValueKind.String then first.Value.GetString() else first.Value.GetRawText()
                            Error $"Version mismatch in '{path}': '$schema' is '{actual}', expected '{MckContract.ClaimsSchemaUrl}'."
                        | _ ->
                            let allowed = set [ "$schema"; "include"; "exclude"; "critical" ]
                            let unknown = props |> List.tryFind (fun p -> not (allowed.Contains p.Name))

                            match unknown with
                            | Some p -> Error $"Claims file '{path}' contains unknown property '{p.Name}'."
                            | None ->
                                let parseCapArray (propName: string) =
                                    match root.TryGetProperty propName with
                                    | false, _ -> Error $"Claims file '{path}' is missing required property '{propName}'."
                                    | true, el when el.ValueKind <> JsonValueKind.Array ->
                                        Error $"Claims file '{path}' property '{propName}' must be an array."
                                    | true, el ->
                                        let items = ResizeArray<CapabilityId>()
                                        let mutable err: string option = None

                                        for entry in el.EnumerateArray() do
                                            if err.IsNone then
                                                if entry.ValueKind <> JsonValueKind.String then
                                                    err <- Some $"Claims file '{path}' property '{propName}' entries must be strings."
                                                else
                                                    match CapabilityId.Parse(entry.GetString()) with
                                                    | Ok id -> items.Add id
                                                    | Error msg -> err <- Some $"Claims file '{path}': {msg}"

                                        match err with
                                        | Some msg -> Error msg
                                        | None -> Ok(List.ofSeq items)

                                let parseCritical () =
                                    match root.TryGetProperty "critical" with
                                    | false, _ -> Ok None
                                    | true, el when el.ValueKind <> JsonValueKind.Array ->
                                        Error $"Claims file '{path}' property 'critical' must be an array."
                                    | true, el ->
                                        let items = ResizeArray<string>()
                                        let seen = HashSet<string>(StringComparer.Ordinal)
                                        let mutable err: string option = None

                                        for entry in el.EnumerateArray() do
                                            if err.IsNone then
                                                if entry.ValueKind <> JsonValueKind.String then
                                                    err <- Some $"Claims file '{path}' property 'critical' entries must be strings."
                                                else
                                                    match entry.GetString() with
                                                    | null ->
                                                        err <- Some $"Claims file '{path}' property 'critical' entries must be non-empty."
                                                    | v when String.IsNullOrEmpty v ->
                                                        err <- Some $"Claims file '{path}' property 'critical' entries must be non-empty."
                                                    | v when not (seen.Add v) ->
                                                        err <- Some $"Claims file '{path}' property 'critical' contains duplicate '{v}'."
                                                    | v -> items.Add v

                                        match err with
                                        | Some msg -> Error msg
                                        | None -> Ok(Some(List.ofSeq items))

                                match parseCapArray "include", parseCapArray "exclude", parseCritical () with
                                | Error msg, _, _
                                | _, Error msg, _
                                | _, _, Error msg -> Error msg
                                | Ok inc, Ok exc, Ok crit ->
                                    Ok
                                        {
                                            Schema = MckContract.ClaimsSchemaUrl
                                            Include = inc
                                            Exclude = exc
                                            Critical = crit
                                        }
                with :? JsonException as ex ->
                    Error $"Claims file '{path}' is not valid JSON: {ex.Message}"
            else
                // TOML claims file: requires matching #:schema directive
                let text =
                    try
                        UTF8Encoding(false, true).GetString bytes |> Ok
                    with :? DecoderFallbackException as ex ->
                        Error $"Claims file '{path}' is not valid UTF-8: {ex.Message}"

                match text with
                | Error msg -> Error msg
                | Ok rawText ->
                    let lines = rawText.Replace("\r\n", "\n").Split('\n')

                    let schemaLine =
                        lines
                        |> Array.tryFind (fun l -> l.TrimStart().StartsWith("#:schema", StringComparison.Ordinal))

                    match schemaLine with
                    | None ->
                        Error
                            $"Version mismatch in '{path}': TOML claims file must include '#:schema {MckContract.ClaimsSchemaUrl}'."
                    | Some line ->
                        let url = line.Trim().Substring("#:schema".Length).Trim()

                        if url <> MckContract.ClaimsSchemaUrl then
                            Error $"Version mismatch in '{path}': '#:schema' is '{url}', expected '{MckContract.ClaimsSchemaUrl}'."
                        else
                            try
                                let doc = CsTomlSerializer.Deserialize<TomlDocument>(ReadOnlySpan bytes, null)
                                let root = doc.RootNode
                                let allowed = set [ "include"; "exclude"; "critical" ]
                                let mutable unknownKey: string option = None
                                let mutable en = root.GetEnumerator()

                                while en.MoveNext() && unknownKey.IsNone do
                                    let k = en.Current.Key.GetString()

                                    if not (allowed.Contains k) then
                                        unknownKey <- Some k

                                match unknownKey with
                                | Some k -> Error $"Claims file '{path}' contains unknown property '{k}'."
                                | None ->
                                    let tryKey (n: TomlDocumentNode) (k: string) =
                                        let mutable found: TomlDocumentNode option = None
                                        let mutable e = n.GetEnumerator()

                                        while e.MoveNext() && found.IsNone do
                                            if String.Equals(e.Current.Key.GetString(), k, StringComparison.Ordinal) then
                                                found <- Some e.Current.Value

                                        found

                                    let readCapList (key: string) =
                                        match tryKey root key with
                                        | None -> Error $"Claims file '{path}' is missing required property '{key}'."
                                        | Some node when node.ValueType <> TomlValueType.Array ->
                                            Error $"Claims file '{path}' property '{key}' must be an array."
                                        | Some node ->
                                            let count = node.GetArray().Count
                                            let items = ResizeArray<CapabilityId>()
                                            let mutable err: string option = None
                                            let mutable i = 0

                                            while i < count && err.IsNone do
                                                let item = node[i]

                                                if item.ValueType <> TomlValueType.String then
                                                    err <- Some $"Claims file '{path}' property '{key}' entries must be strings."
                                                else
                                                    match CapabilityId.Parse(item.GetString()) with
                                                    | Ok id -> items.Add id
                                                    | Error msg -> err <- Some $"Claims file '{path}': {msg}"

                                                i <- i + 1

                                            match err with
                                            | Some msg -> Error msg
                                            | None -> Ok(List.ofSeq items)

                                    let readCritical () =
                                        match tryKey root "critical" with
                                        | None -> Ok None
                                        | Some node when node.ValueType <> TomlValueType.Array ->
                                            Error $"Claims file '{path}' property 'critical' must be an array."
                                        | Some node ->
                                            let count = node.GetArray().Count
                                            let items = ResizeArray<string>()
                                            let seen = HashSet<string>(StringComparer.Ordinal)
                                            let mutable err: string option = None
                                            let mutable i = 0

                                            while i < count && err.IsNone do
                                                let item = node[i]

                                                if item.ValueType <> TomlValueType.String then
                                                    err <- Some $"Claims file '{path}' property 'critical' entries must be strings."
                                                else
                                                    let v = item.GetString()

                                                    if String.IsNullOrEmpty v then
                                                        err <- Some $"Claims file '{path}' property 'critical' entries must be non-empty."
                                                    elif not (seen.Add v) then
                                                        err <- Some $"Claims file '{path}' property 'critical' contains duplicate '{v}'."
                                                    else
                                                        items.Add v

                                                i <- i + 1

                                            match err with
                                            | Some msg -> Error msg
                                            | None -> Ok(Some(List.ofSeq items))

                                    match readCapList "include", readCapList "exclude", readCritical () with
                                    | Error msg, _, _
                                    | _, Error msg, _
                                    | _, _, Error msg -> Error msg
                                    | Ok inc, Ok exc, Ok crit ->
                                        Ok
                                            {
                                                Schema = MckContract.ClaimsSchemaUrl
                                                Include = inc
                                                Exclude = exc
                                                Critical = crit
                                            }
                            with ex ->
                                Error $"Claims file '{path}' is not valid TOML: {ex.Message}"

    /// <summary>Builds a claim set from explicit include/exclude capability strings.</summary>
    [<CompiledName("FromStrings")>]
    let fromStrings (includeIds: IReadOnlyList<string>, excludeIds: IReadOnlyList<string>) : Result<CapabilityClaimSet, string> =
        let parseAll (raws: IReadOnlyList<string>) =
            let acc = ResizeArray<CapabilityId>()
            let mutable err: string option = None

            for raw in raws do
                if err.IsNone then
                    match CapabilityId.Parse raw with
                    | Ok id -> acc.Add id
                    | Error msg -> err <- Some msg

            match err with
            | Some msg -> Error msg
            | None -> Ok(List.ofSeq acc)

        match parseAll includeIds, parseAll excludeIds with
        | Error msg, _
        | _, Error msg -> Error msg
        | Ok inc, Ok exc ->
            Ok
                {
                    Schema = MckContract.ClaimsSchemaUrl
                    Include = inc
                    Exclude = exc
                    Critical = None
                }
