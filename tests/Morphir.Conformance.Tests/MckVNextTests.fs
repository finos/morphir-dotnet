// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
module Morphir.Conformance.Tests.MckVNextTests

open System
open System.IO
open System.Text
open System.Text.Json
open Expecto
open Morphir.Conformance.MckVNext
open Morphir.Conformance.WasmHost
open Morphir.Conformance.Tests.GuestKitFakeGuest
open Morphir.IR
open Morphir.IR.Classic
open Morphir.Json.Classic
open Morphir.Json.V4
open Morphir.TestSupport
open Morphir.TestSupport.Fixtures

module private V4IrNodeMother =
    open Morphir.IR.V4
    let private toUtf8 (v: JsonValue) = Encoding.UTF8.GetBytes(Json.compact v)

    let private parseFqName (raw: string) : FQName =
        match CanonicalNames.parseFQName raw with
        | Ok fq -> fq
        | Error err -> failwith $"Invalid test FQName '{raw}': {err}"

    let private writeTypeNode (t: Type) : byte array =
        match V4JsonWriter.writeType false t with
        | Ok bytes -> bytes
        | Error err -> failwith $"V4JsonWriter.writeType failed: {err}"

    let private writeValueNode (v: Value) : byte array =
        match V4JsonWriter.writeValue false v with
        | Ok bytes -> bytes
        | Error err -> failwith $"V4JsonWriter.writeValue failed: {err}"

    let sdkIntFq = parseFqName "morphir/SDK:basics#int"
    let sdkBoolFq = parseFqName "morphir/SDK:basics#bool"
    let sdkListFq = parseFqName "morphir/SDK:list#list"
    let sdkDictFq = parseFqName "morphir/SDK:dict#dict"

    let bareTypeRef (fq: FQName) =
        writeTypeNode (Type.Reference(TypeAttributes.empty, fq, []))

    let compactTaggedRef (fq: FQName) =
        toUtf8 (obj [ "Reference", str (CanonicalNames.fqNameToString fq) ])

    let expandedTypeRef (fq: FQName) (args: JsonValue list) =
        toUtf8 (obj [ "Reference", obj [ "fqname", str (CanonicalNames.fqNameToString fq); "args", arr args ] ])

    let appliedTypeRefShorthand (fq: FQName) (args: JsonValue list) =
        toUtf8 (obj [ "Reference", arr (str (CanonicalNames.fqNameToString fq) :: args) ])

    let constrainedIntTypeRef (minimum: int) =
        let constraints =
            match OrderedMap.ofList [ "minimum", DocumentValue.DocumentNumber(string minimum) ] with
            | Ok map -> DocumentValue.DocumentObject map
            | Error k -> failwith $"Duplicate key '{k}'"

        let attrs = { TypeAttributes.empty with Constraints = Some constraints }
        writeTypeNode (Type.Reference(attrs, sdkIntFq, []))

    let variableType (name: string) =
        writeTypeNode (Type.Variable(TypeAttributes.empty, Name [ name ]))

    let taggedVariable (name: string) =
        toUtf8 (obj [ "Variable", str name ])

    let inputTypesMap (entries: (string * FQName) list) =
        toUtf8 (obj [ "inputTypes", obj (entries |> List.map (fun (k, fq) -> k, str (CanonicalNames.fqNameToString fq))) ])

    let emptyInputTypesArray = toUtf8 (obj [ "inputTypes", arr [] ])
    let emptyInputTypesObject = toUtf8 (obj [ "inputTypes", obj [] ])

    let documentLiteralObject (fq: FQName) =
        toUtf8 (obj [ "Literal", obj [ "DocumentLiteral", obj [ "Reference", obj [ "fqname", str (CanonicalNames.fqNameToString fq) ] ] ] ])

    let documentLiteralString (fq: FQName) =
        toUtf8 (obj [ "Literal", obj [ "DocumentLiteral", str (CanonicalNames.fqNameToString fq) ] ])

    let typedBoolLiteral (b: bool) = toUtf8 (obj [ "Literal", obj [ "BoolLiteral", JsonValue.Bool b ] ])
    let compactBoolLiteral (b: bool) = toUtf8 (obj [ "Literal", JsonValue.Bool b ])
    let bareBoolLiteral (b: bool) = writeValueNode (Value.Literal(ValueAttributes.empty, Literal.BoolLiteral b))

    let typedStringLiteral (s: string) = toUtf8 (obj [ "Literal", obj [ "StringLiteral", str s ] ])
    let compactStringLiteral (s: string) = toUtf8 (obj [ "Literal", str s ])
    let typedCharLiteral (c: string) = toUtf8 (obj [ "Literal", obj [ "CharLiteral", str c ] ])

    let typedWholeNumberLiteral (n: int64) = toUtf8 (obj [ "Literal", obj [ "WholeNumberLiteral", JsonValue.Number(string n) ] ])
    let compactWholeNumberLiteral (n: int64) = toUtf8 (obj [ "Literal", JsonValue.Number(string n) ])

    let typedFloatLiteral (raw: string) = toUtf8 (obj [ "Literal", obj [ "FloatLiteral", JsonValue.Number raw ] ])
    let compactFloatLiteral (raw: string) = toUtf8 (obj [ "Literal", JsonValue.Number raw ])

    let bareBoolList (items: bool list) =
        writeValueNode (Value.List(ValueAttributes.empty, items |> List.map (fun b -> Value.Literal(ValueAttributes.empty, Literal.BoolLiteral b))))

    let taggedBoolList (items: bool list) =
        toUtf8 (obj [ "List", arr (items |> List.map JsonValue.Bool) ])

    let bareVariableArray (name: string) =
        toUtf8 (arr [ str name ])

    let taggedVariableTuple (name: string) =
        toUtf8 (obj [ "Tuple", arr [ str name ] ])

    let bareNumber (raw: string) =
        toUtf8 (JsonValue.Number raw)

    let v3FloatLiteral (raw: string) =
        toUtf8 (arr [ str "FloatLiteral"; JsonValue.Number raw ])

    let canonicalName (raw: string) =
        toUtf8 (str raw)

    let legacyName (words: string list) =
        toUtf8 (arr (words |> List.map str))

    let canonicalPath (raw: string) =
        toUtf8 (str raw)

    let legacyPath (segments: string list list) =
        toUtf8 (arr (segments |> List.map (fun words -> arr (words |> List.map str))))

    let canonicalFqName (raw: string) =
        toUtf8 (str raw)

    let legacyFqName (pkg: string list list) (modPath: string list list) (local: string list) =
        toUtf8 (
            arr
                [
                    arr (pkg |> List.map (fun words -> arr (words |> List.map str)))
                    arr (modPath |> List.map (fun words -> arr (words |> List.map str)))
                    arr (local |> List.map str)
                ]
        )

    let canonicalQName (raw: string) =
        toUtf8 (str raw)

    let legacyQName (modPath: string list list) (local: string list) =
        toUtf8 (
            arr
                [
                    arr (modPath |> List.map (fun words -> arr (words |> List.map str)))
                    arr (local |> List.map str)
                ]
        )

    let standaloneExpressionBodyWithOutputType (outputTypeFq: string) =
        toUtf8 (
            obj
                [
                    "ExpressionBody",
                    obj
                        [
                            "inputTypes", obj []
                            "outputType", str outputTypeFq
                            "body", JsonValue.Bool true
                        ]
                ]
        )

    let standaloneExpressionBodyWithBody (bodyPayload: JsonValue) =
        toUtf8 (
            obj
                [
                    "ExpressionBody",
                    obj
                        [
                            "inputTypes", obj []
                            "outputType", str (CanonicalNames.fqNameToString sdkIntFq)
                            "body", bodyPayload
                        ]
                ]
        )

    let accessControlledExpressionBody (accessKey: string) (bodyPayload: JsonValue) =
        toUtf8 (
            obj
                [
                    accessKey,
                    obj
                        [
                            "ExpressionBody",
                            obj
                                [
                                    "inputTypes", obj []
                                    "outputType", str (CanonicalNames.fqNameToString sdkIntFq)
                                    "body", bodyPayload
                                ]
                        ]
                ]
        )

    let flatAccessExpressionBody (accessValue: string) (bodyPayload: JsonValue) =
        toUtf8 (
            obj
                [
                    "access", str accessValue
                    "ExpressionBody",
                    obj
                        [
                            "inputTypes", obj []
                            "outputType", str (CanonicalNames.fqNameToString sdkIntFq)
                            "body", bodyPayload
                        ]
                ]
        )

    let standaloneTypeAlias (typeParam: JsonValue) (aliasedType: JsonValue) =
        toUtf8 (
            obj
                [
                    "TypeAliasDefinition",
                    obj
                        [
                            "typeParams", arr [ typeParam ]
                            "typeExp", aliasedType
                        ]
                ]
        )

    let legacyTypeAlias (typeParam: JsonValue) (aliasedType: JsonValue) =
        toUtf8 (arr [ str "TypeAliasDefinition"; arr [ typeParam ]; aliasedType ])

    let syntheticVariableHolder (bodyPayload: JsonValue) =
        toUtf8 (obj [ "syntheticBody", bodyPayload ])

    let standaloneExpressionBodyWithConstraint (attrKey: string) (constraintPayload: JsonValue) =
        toUtf8 (
            obj
                [
                    "ExpressionBody",
                    obj
                        [
                            "inputTypes", obj []
                            "outputType",
                            obj
                                [
                                    "Reference",
                                    obj
                                        [
                                            "fqname", str (CanonicalNames.fqNameToString sdkIntFq)
                                            attrKey, obj [ "constraints", obj [ "x", constraintPayload ] ]
                                        ]
                                ]
                            "body", JsonValue.Number "1"
                        ]
                ]
        )

let private withSandbox (f: TestSandbox -> unit) =
    use sandbox = TestSandbox.Create("mck-vnext-tests-")
    f sandbox

module private ComparatorFixtureMother =
    let ionInt (value: int64) = string value
    let ionFloat (lexeme: string) = lexeme
    let ionDecimal (lexeme: string) = lexeme

    let ionStruct (fields: (string * string) list) : byte array =
        let body =
            fields
            |> List.map (fun (k, v) -> $"{k}: {v}")
            |> String.concat ", "

        Encoding.UTF8.GetBytes("{" + body + "}")

    let jsonNumber (lexeme: string) : byte array = Encoding.UTF8.GetBytes lexeme

    let jsonObjectWithInts (entries: (string * int) list) : byte array =
        use stream = new MemoryStream()

        do
            use writer = new Utf8JsonWriter(stream)
            writer.WriteStartObject()

            for k, v in entries do
                writer.WriteNumber(k, v)

            writer.WriteEndObject()

        stream.ToArray()

    let classicAttrValuesArray (pairs: (string * int) list) : JsonElement =
        use stream = new MemoryStream()

        do
            use writer = new Utf8JsonWriter(stream)
            writer.WriteStartObject()
            writer.WritePropertyName("values")
            writer.WriteStartArray()

            for label, n in pairs do
                writer.WriteStartArray()
                writer.WriteStringValue(label)
                writer.WriteNumberValue(n)
                writer.WriteEndArray()

            writer.WriteEndArray()
            writer.WriteEndObject()

        use doc = JsonDocument.Parse(stream.ToArray())
        doc.RootElement.Clone()

module private MckObservationMother =
    let jsonV4Claims =
        CapabilityClaimSet([ CapabilityId.Create "ir.codec.v4.json" ], [], None)

    let libraryBindingTarget (name: string) : TargetIdentity =
        {
            Kind = TargetKind.LibraryBinding
            Name = name
            Path = None
            Arguments = []
        }

    let okRecord (caseId: string) (outputPath: string) : ObservationRecord =
        {
            CaseId = caseId
            Status = ObservationStatus.Ok
            OutputPath = Some outputPath
            OutputDir = None
            Diagnostics = []
            Events = []
            ErrorMessage = None
        }

    let bomDiagnosticRecord (caseId: string) : ObservationRecord =
        {
            CaseId = caseId
            Status = ObservationStatus.Error
            OutputPath = None
            OutputDir = None
            Diagnostics =
                [
                    {
                        Code = "invalid_utf8_bom"
                        Stage = Some "syntax"
                        Cursor = None
                        Message = "UTF-8 BOM rejected"
                    }
                ]
            Events = []
            ErrorMessage = None
        }

    let observations (kitDigest: string) (target: TargetIdentity) (claims: CapabilityClaimSet) (records: ObservationRecord list) =
        ObservationsDocument(kitDigest, target, claims, records)

    let failingReport (kitDigest: string) : VerificationReport =
        {
            Schema = MckContract.ReportSchemaUrl
            ContractFamilyVersion = MckContract.ContractFamilyVersion
            KitDigest = kitDigest
            Target = libraryBindingTarget "t"
            Claims = jsonV4Claims
            Qualified = false
            Summary =
                {
                    Total = 1
                    Passed = 0
                    Failed = 1
                    NotClaimed = 0
                    Errors = 0
                    UnderClaims = 0
                }
            Capabilities = []
            Results = []
        }

// PlatformSpecific: parser and check tests exercise real filesystem paths, CRLF materialization, and reference confinement.
[<Tests>]
let parserAndCheckTests =
    testLabel "PlatformSpecific"
    <| testList
        "MckVNext.Parser"
        [
            testCase "parses grouped cases, defaults, non-executable markdown, and optional #!end" (fun () ->
                let parsed = MckParser.parseBytes "01-grouped-ir-cases.mck" (FixtureCatalog.ReadBytes FixtureCatalog.MckVNext.GroupedIrCases)

                match parsed with
                | Error errs -> failtest $"Expected Ok, got errors: {errs}"
                | Ok file ->
                    Expect.isSome file.Description "file-level #!markdown is stored"
                    Expect.equal file.Cases.Length 2 "two cases parsed, code fence in markdown ignored"
                    let c1 = file.Cases[0]
                    Expect.equal c1.Id.Value "values-0002" "case 1 id"
                    Expect.equal c1.Title "Variable spelling" "case 1 title"
                    Expect.equal c1.Description (Some "A bare variable reference in v4 IR.") "prose trimmed"
                    Expect.equal c1.Meta.Requires.Length 2 "inherits defaults requires"
                    Expect.equal c1.Meta.Operation (Some "ir.canonical") "inherits op"
                    Expect.equal c1.Inputs.Length 1 "one input"
                    Expect.equal c1.Expectations.Length 1 "one expectation"
                    Expect.equal c1.Expectations[0].Compare (Some CompareMode.Exact) "compare exact"
                    let c2 = file.Cases[1]
                    Expect.equal c2.Id.Value "values-0011" "case 2 id"
                    Expect.equal c2.Expectations[0].Compare (Some CompareMode.Json) "compare json")

            testCase "materializes hex, no-eof-newline, crlf, --ref, and trailing blank line verbatim" (fun () ->
                withSandbox (fun sb ->
                    let assetsDir = Path.Combine(sb.Root, "assets")
                    Directory.CreateDirectory assetsDir |> ignore
                    let binBytes = FixtureCatalog.ReadBytes FixtureCatalog.MckVNext.SampleBinary
                    File.WriteAllBytes(Path.Combine(assetsDir, "sample.bin"), binBytes)
                    let mckPath = Path.Combine(sb.Root, "02-binary-and-exact.mck")
                    File.WriteAllBytes(mckPath, FixtureCatalog.ReadBytes FixtureCatalog.MckVNext.BinaryAndExact)

                    match MckParser.loadAndCheckKit (sb.Root, null) with
                    | Error errs -> failtest $"Expected valid kit, got: {errs}"
                    | Ok kit ->
                        let c = kit.AllCases[0]
                        let mat (block: PayloadBlock) =
                            match MckParser.materializePayloadBytes kit.KitRoot block with
                            | Ok bs -> bs
                            | Error msg -> failtest msg

                        Expect.equal (mat c.Inputs[0]) [| 0xEFuy; 0xBBuy; 0xBFuy; 0x7Buy; 0x7Duy |] "inline hex bytes"
                        Expect.equal (Encoding.UTF8.GetString(mat c.Inputs[1])) "{\"Variable\":\"x\"}" "no-eof-newline"
                        Expect.equal (Encoding.UTF8.GetString(mat c.Inputs[2])) "Variable: x\r\n" "crlf line ending"
                        Expect.equal (mat c.Inputs[3]) binBytes "external ref bytes"
                        Expect.equal (Encoding.UTF8.GetString(mat c.Expectations[0])) "line-1\n\n" "trailing blank line preserved"))

            testCase "preserves Unix shebang and custom --end terminator verbatim" (fun () ->
                match MckParser.parseBytes "03-shebang-and-custom-end.mck" (FixtureCatalog.ReadBytes FixtureCatalog.MckVNext.ShebangAndCustomEnd) with
                | Error errs -> failtest $"Expected Ok, got: {errs}"
                | Ok file ->
                    let c = file.Cases[0]
                    Expect.equal c.Inputs.Length 2 "two inputs"

                    match c.Inputs[0].Source with
                    | PayloadSource.Inline text ->
                        Expect.stringStarts text "#!/usr/bin/env python3\n" "shebang preserved"
                    | PayloadSource.ExternalRef _ -> failtest "expected inline"

                    match c.Inputs[1].Source with
                    | PayloadSource.Inline text ->
                        Expect.equal text "#!in this is literal payload text\n#!expect also literal text\n" "custom end preserves directives"
                    | PayloadSource.ExternalRef _ -> failtest "expected inline")

            testCase "rejects all negative syntax and kit integrity cases with exact codes" (fun () ->
                let expectParseError (name: string) (expectedCode: string) (content: string) =
                    match MckParser.parseBytes name (Encoding.UTF8.GetBytes content) with
                    | Ok _ -> failtest $"Expected failure '{expectedCode}' for {name}"
                    | Error errs ->
                        Expect.isTrue
                            (errs |> List.exists (fun e -> e.Code = expectedCode && e.Line > 0))
                            $"Expected error code '{expectedCode}' with line > 0 in {errs}"

                expectParseError "err-01.mck" "mck.unknown_directive" (MckKitMother.UnknownDirectiveCase())
                expectParseError "err-02.mck" "mck.ref_with_inline_body" (MckKitMother.RefWithInlineBodyCase())
                expectParseError "err-03.mck" "mck.path_confinement" (MckKitMother.EscapingRefPathCase())
                expectParseError "err-05.mck" "mck.stray_text" (MckKitMother.StrayTextAfterEndCase())
                expectParseError "err-06.mck" "mck.invalid_hex" (MckKitMother.InvalidHexPayloadCase())
                expectParseError "err-07.mck" "mck.unclosed_block" (MckKitMother.UnclosedCustomEndCase())
                expectParseError "err-08.mck" "mck.duplicate_path" (MckKitMother.DuplicateInputPathCollisionCase())
                expectParseError "err-09.mck" "mck.duplicate_path" (MckKitMother.DuplicateExpectPathCollisionCase())

                // UTF-8 BOM rejection
                match MckParser.parseBytes "bom.mck" (MckKitMother.Utf8BomPrefixedBytes()) with
                | Error errs -> Expect.isTrue (errs |> List.exists (fun e -> e.Code = "mck.utf8_bom")) "rejects BOM"
                | Ok _ -> failtest "Expected BOM rejection"

                // Duplicate case ID across files & unregistered capability
                withSandbox (fun sb ->
                    File.WriteAllText(
                        Path.Combine(sb.Root, "a.mck"),
                        MckKitMother.MinimalJsonCase("dup-0001", "First", "ir.codec.v4.json.single.value", "a.json")
                    )

                    File.WriteAllText(
                        Path.Combine(sb.Root, "b.mck"),
                        MckKitMother.MinimalJsonCase("dup-0001", "Second", "ir.codec.v4.nonexistent", "b.json")
                    )

                    match MckParser.loadAndCheckKit (sb.Root, null) with
                    | Ok _ -> failtest "Expected duplicate case id and unknown capability errors"
                    | Error errs ->
                        Expect.isTrue (errs |> List.exists (fun e -> e.Code = "mck.duplicate_case_id")) "duplicate id detected"
                        Expect.isTrue (errs |> List.exists (fun e -> e.Code = "mck.unknown_capability")) "unknown capability detected")

                // Drive-qualified / Windows-unsafe case IDs rejected by offline checker
                withSandbox (fun sb ->
                    File.WriteAllText(Path.Combine(sb.Root, "drive.mck"), MckKitMother.DriveQualifiedCaseIdsKit())

                    match MckParser.loadAndCheckKit (sb.Root, null) with
                    | Ok _ -> failtest "Expected drive-qualified case IDs to be rejected"
                    | Error errs ->
                        Expect.equal
                            (errs |> List.filter (fun e -> e.Code = "mck.invalid_case_id") |> List.length)
                            2
                            "both drive-qualified case IDs rejected")

                // Case-only-differing case IDs rejected to prevent filesystem collisions on Windows/macOS
                withSandbox (fun sb ->
                    File.WriteAllText(Path.Combine(sb.Root, "case-collision.mck"), MckKitMother.CaseCollidingIdsKit())

                    match MckParser.loadAndCheckKit (sb.Root, null) with
                    | Ok _ -> failtest "Expected case-colliding case IDs to be rejected"
                    | Error errs ->
                        Expect.isTrue
                            (errs |> List.exists (fun e -> e.Code = "mck.duplicate_case_id"))
                            "case-colliding case IDs detected as duplicate"))
        ]

[<Tests>]
let capabilityTests =
    testList
        "MckVNext.Capabilities"
        [
            testCase "matches all parent capability claim vectors" (fun () ->
                let mkClaims inc exc : CapabilityClaimSet =
                    CapabilityClaimSet(inc |> List.map CapabilityId.Create, exc |> List.map CapabilityId.Create, None)

                // 1. prefix-covers-descendants
                let c1 = mkClaims [ "ir.codec.v4.json" ] []
                Expect.isTrue (CapabilityResolution.isClaimed c1 (CapabilityId.Create "ir.codec.v4.json")) "exact"
                Expect.isTrue (CapabilityResolution.isClaimed c1 (CapabilityId.Create "ir.codec.v4.json.single.value")) "descendant value"
                Expect.isTrue (CapabilityResolution.isClaimed c1 (CapabilityId.Create "ir.codec.v4.json.tree")) "descendant tree"
                Expect.isFalse (CapabilityResolution.isClaimed c1 (CapabilityId.Create "ir.codec.v4.yaml.single.value")) "sibling yaml"

                // 2. exclude-narrows-include-prefix
                let c2 = mkClaims [ "ext.frontend.ir.feature.types" ] [ "ext.frontend.ir.feature.types.variables" ]
                Expect.isTrue (CapabilityResolution.isClaimed c2 (CapabilityId.Create "ext.frontend.ir.feature.types.record")) "included record"
                Expect.isFalse (CapabilityResolution.isClaimed c2 (CapabilityId.Create "ext.frontend.ir.feature.types.variables")) "excluded variables"
                Expect.isFalse (CapabilityResolution.isClaimed c2 (CapabilityId.Create "ext.frontend.ir.feature.values.bool")) "unclaimed values"

                // 3. leaf-narrowing-replaces-profile-limits
                let c3 = mkClaims [ "ir.codec.v4.json"; "ir.codec.v4.ion.single.value" ] []
                Expect.isTrue (CapabilityResolution.isClaimed c3 (CapabilityId.Create "ir.codec.v4.json.single.type")) "json type"
                Expect.isTrue (CapabilityResolution.isClaimed c3 (CapabilityId.Create "ir.codec.v4.ion.single.value")) "ion value"
                Expect.isFalse (CapabilityResolution.isClaimed c3 (CapabilityId.Create "ir.codec.v4.ion.single.type")) "ion type excluded"
                Expect.isFalse (CapabilityResolution.isClaimed c3 (CapabilityId.Create "ir.codec.v4.ion.tree")) "ion tree excluded"

                // 4. segment-boundary-safety
                Expect.isFalse (CapabilityResolution.isClaimed c1 (CapabilityId.Create "ir.codec.v4.jsonld")) "segment boundary safe"

                // 5. case-requires-all-ids
                Expect.isTrue
                    (CapabilityResolution.isCaseRequired c3 [ CapabilityId.Create "ir.codec.v4.json.single.value"; CapabilityId.Create "ir.codec.v4.ion.single.value" ])
                    "all required claimed"

                Expect.isFalse
                    (CapabilityResolution.isCaseRequired c3 [ CapabilityId.Create "ir.codec.v4.json.single.value"; CapabilityId.Create "ir.codec.v4.yaml.single.value" ])
                    "partial required not claimed")

            testCase "projects MEP describe vectors deterministically" (fun () ->
                use doc1 = JsonDocument.Parse(MepDescribeMother.Draft1FrontendTypesOnly())

                match CapabilityResolution.projectMepDescribe doc1.RootElement with
                | Error msg -> failtest msg
                | Ok claims ->
                    Expect.equal
                        (claims.Include |> List.map (fun c -> c.Value))
                        [ "mep.0_2.lifecycle"; "mep.0_2.model-transport.json"; "ext.frontend.ir.feature.types" ]
                        "vector 1 includes"

                    Expect.equal claims.Exclude [] "vector 1 excludes"

                use doc2 = JsonDocument.Parse(MepDescribeMother.DualProtocolPartialFrontendAndBackend())

                match CapabilityResolution.projectMepDescribe doc2.RootElement with
                | Error msg -> failtest msg
                | Ok claims ->
                    Expect.equal
                        (claims.Include |> List.map (fun c -> c.Value))
                        [
                            "mep.0_1.lifecycle"
                            "mep.0_2.lifecycle"
                            "mep.0_2.model-transport.json"
                            "mep.0_2.model-transport.ion"
                            "mep.0_2.model-access"
                            "ext.frontend.ir.feature.types"
                            "ext.frontend.ir.feature.values"
                            "ext.backend.ir.feature.values"
                        ]
                        "vector 2 includes"

                    Expect.equal
                        (claims.Exclude |> List.map (fun c -> c.Value))
                        [ "ext.frontend.ir.feature.types.variables" ]
                        "vector 2 excludes"

                // Wire-accurate MEP ModelTransportSupport + ModelAccessSupport objects with `tuples` and `limits`
                use wireDoc = JsonDocument.Parse(MepDescribeMother.WireDraft2TransportAndAccessTuples())

                match CapabilityResolution.projectMepDescribe wireDoc.RootElement with
                | Error msg -> failtest msg
                | Ok claims ->
                    Expect.equal
                        (claims.Include |> List.map (fun c -> c.Value))
                        [
                            "mep.0_2.lifecycle"
                            "mep.0_2.model-transport.json"
                            "mep.0_2.model-transport.ion"
                            "mep.0_2.model-access"
                        ]
                        "wire MEP support objects project transport and access claims"

                // Empty modelAccess.tuples must NOT project mep.0_2.model-access
                use emptyDoc = JsonDocument.Parse(MepDescribeMother.WireDraft2EmptyTuples())

                match CapabilityResolution.projectMepDescribe emptyDoc.RootElement with
                | Error msg -> failtest msg
                | Ok claims ->
                    Expect.equal
                        (claims.Include |> List.map (fun c -> c.Value))
                        [ "mep.0_2.lifecycle" ]
                        "empty tuples do not project transport or access claims")

            testLabel "PlatformSpecific"
            <| testCase "enforces exact prerelease schema URL on claims files" (fun () ->
                withSandbox (fun sb ->
                    let badJson = Path.Combine(sb.Root, "bad.json")
                    File.WriteAllText(badJson, MckKitMother.ClaimsJson("https://morphir.finos.org/schemas/mck/0.1.0-preview.2/claims.schema.json", [||]))
                    Expect.isError (CapabilityResolution.parseClaimsFile badJson) "rejects preview.2"

                    let goodToml = Path.Combine(sb.Root, "good.toml")
                    File.WriteAllText(goodToml, MckKitMother.ClaimsToml(MckContract.ClaimsSchemaUrl, [| "ir.codec.v4.json" |]))

                    match CapabilityResolution.parseClaimsFile goodToml with
                    | Ok c -> Expect.equal c.Include.Length 1 "parses TOML claims"
                    | Error msg -> failtest msg))
        ]

// PlatformSpecific: workspace prepare, verify, symlink confinement, and atomic HTML render tests use the real filesystem.
[<Tests>]
let prepareVerifyAndRenderTests =
    testLabel "PlatformSpecific"
    <| testList
        "MckVNext.PrepareVerifyRender"
        [
            testCase "prepare strips #!expect completely and refuses empty selection" (fun () ->
                withSandbox (fun sb ->
                    let kitDir = Path.Combine(sb.Root, "kit")
                    Directory.CreateDirectory kitDir |> ignore
                    File.WriteAllBytes(Path.Combine(kitDir, "cases.mck"), FixtureCatalog.ReadBytes FixtureCatalog.MckVNext.GroupedIrCases)

                    let kit =
                        match MckParser.loadAndCheckKit (kitDir, null) with
                        | Ok k -> k
                        | Error e -> failtest $"Kit load failed: {e}"

                    let emptyClaims =
                        CapabilityClaimSet([ CapabilityId.Create "runtime.cli.compile-json" ], [], None)

                    Expect.isError (MckWorkspace.prepare (kit, emptyClaims, Path.Combine(sb.Root, "empty-work"))) "empty selection refused"

                    let matchingClaims =
                        CapabilityClaimSet([ CapabilityId.Create "ir.codec.v4.json"; CapabilityId.Create "ir.codec.v4.ion.single.value" ], [], None)

                    let workDir = Path.Combine(sb.Root, "work")

                    match MckWorkspace.prepare (kit, matchingClaims, workDir) with
                    | Error msg -> failtest msg
                    | Ok prep ->
                        Expect.equal prep.Index.Cases.Length 2 "both cases selected"
                        let indexText = File.ReadAllText prep.IndexPath
                        Expect.stringContains indexText MckContract.IndexSchemaUrl "exact index $schema"
                        Expect.isFalse (indexText.Contains "canonical.json") "no #!expect path leaked into index.json"
                        Expect.isFalse (indexText.Contains "BoolLiteral") "no #!expect content leaked into index.json"
                        Expect.isFalse (indexText.Contains "\"Variable\":") "no #!expect payload leaked into index.json"
                        Expect.equal (File.ReadAllText(Path.Combine(workDir, "in", "values-0002", "value.ion"))) "x\n" "exact input bytes"))

            testCase "verify grades passing, over-claim, under-claim, missing case, tampered digest, and path traversal" (fun () ->
                withSandbox (fun sb ->
                    let kitDir = Path.Combine(sb.Root, "kit")
                    Directory.CreateDirectory kitDir |> ignore

                    File.WriteAllText(Path.Combine(kitDir, "suite.mck"), MckKitMother.VerifyUnderclaimSuite())

                    let kit =
                        match MckParser.loadAndCheckKit (kitDir, null) with
                        | Ok k -> k
                        | Error e -> failtest $"Kit failed: {e}"

                    let claims = MckObservationMother.jsonV4Claims
                    let target = MckObservationMother.libraryBindingTarget "sample-binding"

                    let workDir = Path.Combine(sb.Root, "work")
                    Directory.CreateDirectory(Path.Combine(workDir, "actual", "c1")) |> ignore
                    File.WriteAllBytes(Path.Combine(workDir, "actual", "c1", "out.json"), V4IrNodeMother.taggedVariable "x")

                    // 1. Passing + under-claim probe on c2
                    let passRecords =
                        [
                            MckObservationMother.okRecord "c1" "actual/c1/out.json"
                            MckObservationMother.bomDiagnosticRecord "c2"
                        ]

                    let obsPass = MckObservationMother.observations kit.KitDigest target claims passRecords

                    MckJsonCodec.writeFileAtomic (Path.Combine(workDir, "observations.json"), MckJsonCodec.serializeObservations obsPass)
                    let reportPath = Path.Combine(sb.Root, "report.json")

                    match MckWorkspace.verify (kit, workDir, true, reportPath) with
                    | Error msg -> failtest msg
                    | Ok report ->
                        Expect.isTrue report.Qualified "qualified"
                        Expect.equal report.Summary.Passed 1 "1 passed"
                        Expect.equal report.Summary.UnderClaims 1 "1 under-claim flagged"

                    // 2. Path traversal in outputPath rejected before reading
                    let obsEscape =
                        MckObservationMother.observations kit.KitDigest target claims [ { passRecords[0] with OutputPath = Some "../outside.json" } ]

                    MckJsonCodec.writeFileAtomic (Path.Combine(workDir, "observations.json"), MckJsonCodec.serializeObservations obsEscape)
                    Expect.isError (MckWorkspace.verify (kit, workDir, false, null)) "rejects path traversal"

                    // 2b. Ancestor directory symlink escaping actual/ rejected before reading
                    if not (OperatingSystem.IsWindows()) then
                        let outsideDir = Path.Combine(sb.Root, "outside-secret")
                        Directory.CreateDirectory outsideDir |> ignore
                        File.WriteAllBytes(Path.Combine(outsideDir, "out.json"), V4IrNodeMother.taggedVariable "x")
                        let linkDir = Path.Combine(workDir, "actual", "link")
                        Directory.CreateSymbolicLink(linkDir, outsideDir) |> ignore

                        let obsSymlink =
                            MckObservationMother.observations kit.KitDigest target claims [ { passRecords[0] with OutputPath = Some "actual/link/out.json" } ]

                        MckJsonCodec.writeFileAtomic (Path.Combine(workDir, "observations.json"), MckJsonCodec.serializeObservations obsSymlink)
                        Expect.isError (MckWorkspace.verify (kit, workDir, false, null)) "rejects ancestor directory symlink escape"

                    // 3. Tampered kit digest rejected
                    let obsTampered = MckObservationMother.observations ("sha256-" + String.replicate 64 "0") target claims passRecords
                    MckJsonCodec.writeFileAtomic (Path.Combine(workDir, "observations.json"), MckJsonCodec.serializeObservations obsTampered)
                    Expect.isError (MckWorkspace.verify (kit, workDir, false, null)) "rejects tampered kit digest"

                    // 4. Missing required case fails verification
                    let obsMissing = MckObservationMother.observations kit.KitDigest target claims []
                    MckJsonCodec.writeFileAtomic (Path.Combine(workDir, "observations.json"), MckJsonCodec.serializeObservations obsMissing)

                    match MckWorkspace.verify (kit, workDir, false, null) with
                    | Error msg -> failtest msg
                    | Ok rep ->
                        Expect.isFalse rep.Qualified "missing case fails qualification"
                        Expect.equal rep.Summary.Failed 1 "1 failed"))

            testCase "verify bounds oversized actual-output files for structured and exact modes" (fun () ->
                withSandbox (fun sb ->
                    let writeSparseFile (path: string) (length: int64) =
                        Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore
                        use fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None)
                        fs.SetLength length

                    // 1. Oversized (20 MiB sparse) structured JSON output fails verification cleanly with a bounded size error
                    let jsonKitDir = Path.Combine(sb.Root, "json-kit")
                    Directory.CreateDirectory jsonKitDir |> ignore
                    File.WriteAllText(Path.Combine(jsonKitDir, "case.mck"), MckKitMother.SingleJsonValueCase("big-json", "Big JSON", "in.json", "out.json"))

                    let jsonKit =
                        match MckParser.loadAndCheckKit (jsonKitDir, null) with
                        | Ok k -> k
                        | Error e -> failtest $"Kit failed: {e}"

                    let jsonWork = Path.Combine(sb.Root, "json-work")
                    let bigJsonOut = Path.Combine(jsonWork, "actual", "big-json", "out.json")
                    writeSparseFile bigJsonOut (20L * 1024L * 1024L)

                    let jsonObs =
                        MckObservationMother.observations
                            jsonKit.KitDigest
                            (MckObservationMother.libraryBindingTarget "binding")
                            MckObservationMother.jsonV4Claims
                            [ MckObservationMother.okRecord "big-json" "actual/big-json/out.json" ]

                    MckJsonCodec.writeFileAtomic (Path.Combine(jsonWork, "observations.json"), MckJsonCodec.serializeObservations jsonObs)

                    match MckWorkspace.verify (jsonKit, jsonWork, false, null) with
                    | Error msg -> failtest $"Expected bounded failure report, got top-level error: {msg}"
                    | Ok rep ->
                        Expect.isFalse rep.Qualified "oversized JSON output must not qualify"
                        Expect.equal rep.Summary.Failed 1 "1 failed case"
                        let msg = rep.Results[0].Message |> Option.defaultValue ""
                        Expect.stringContains msg "exceeding the verifier limit" "reports bounded verifier limit"

                    // 2. Oversized (20 MiB sparse) exact output fails verification via size check without allocating full file
                    let exactKitDir = Path.Combine(sb.Root, "exact-kit")
                    Directory.CreateDirectory exactKitDir |> ignore

                    let exactKitText =
                        MckKitBuilder()
                            .WithCase(fun c ->
                                c
                                    .Named("big-exact", "Big Exact")
                                    .WithMeta(requires = [| "ir.codec.v4.json.single.value" |])
                                    .WithInput("in.txt", "hello")
                                    .WithExpect("out.txt", "hello", compareMode = "exact")
                                |> ignore)
                            .Build()

                    File.WriteAllText(Path.Combine(exactKitDir, "exact.mck"), exactKitText)

                    let exactKit =
                        match MckParser.loadAndCheckKit (exactKitDir, null) with
                        | Ok k -> k
                        | Error e -> failtest $"Kit failed: {e}"

                    let exactWork = Path.Combine(sb.Root, "exact-work")
                    let bigExactOut = Path.Combine(exactWork, "actual", "big-exact", "out.txt")
                    writeSparseFile bigExactOut (20L * 1024L * 1024L)

                    let exactObs =
                        MckObservationMother.observations
                            exactKit.KitDigest
                            (MckObservationMother.libraryBindingTarget "binding")
                            MckObservationMother.jsonV4Claims
                            [ MckObservationMother.okRecord "big-exact" "actual/big-exact/out.txt" ]

                    MckJsonCodec.writeFileAtomic (Path.Combine(exactWork, "observations.json"), MckJsonCodec.serializeObservations exactObs)

                    match MckWorkspace.verify (exactKit, exactWork, false, null) with
                    | Error msg -> failtest $"Expected bounded failure report, got top-level error: {msg}"
                    | Ok rep ->
                        Expect.isFalse rep.Qualified "oversized exact output must not qualify"
                        Expect.equal rep.Summary.Failed 1 "1 failed case"
                        let diff = rep.Results[0].Diff |> Option.defaultValue ""
                        Expect.stringContains diff "differs from expected exact size" "reports exact size mismatch without allocating"))

            testCase "ion and ir-semantic comparators handle structural equivalence and detect real differences" (fun () ->
                Expect.isOk
                    (MckComparators.compareIon
                        (ComparatorFixtureMother.ionStruct [ "a", ComparatorFixtureMother.ionInt 1L; "b", ComparatorFixtureMother.ionInt 2L ])
                        (ComparatorFixtureMother.ionStruct [ "b", ComparatorFixtureMother.ionInt 2L; "a", ComparatorFixtureMother.ionInt 1L ]))
                    "Ion struct order ignored"

                Expect.isOk
                    (MckComparators.compareIon
                        (ComparatorFixtureMother.ionStruct [ "a", ComparatorFixtureMother.ionInt 0L; "a", ComparatorFixtureMother.ionFloat "0e0" ])
                        (ComparatorFixtureMother.ionStruct [ "a", ComparatorFixtureMother.ionFloat "0e0"; "a", ComparatorFixtureMother.ionInt 0L ]))
                    "Ion repeated field with distinct types (int 0 vs float 0e0) orders deterministically"

                Expect.isOk
                    (MckComparators.compareIon
                        (ComparatorFixtureMother.ionStruct [ "a", ComparatorFixtureMother.ionInt 0L; "a", ComparatorFixtureMother.ionDecimal "0d0" ])
                        (ComparatorFixtureMother.ionStruct [ "a", ComparatorFixtureMother.ionDecimal "0d0"; "a", ComparatorFixtureMother.ionInt 0L ]))
                    "Ion repeated field with int 0 vs decimal 0d0 orders deterministically"

                Expect.isError
                    (MckComparators.compareIon
                        (ComparatorFixtureMother.ionStruct [ "a", ComparatorFixtureMother.ionInt 1L ])
                        (ComparatorFixtureMother.ionStruct [ "a", ComparatorFixtureMother.ionInt 2L ]))
                    "Ion diff detected"

                // Obtain canonical v4 Morphir IR from the shared FixtureCatalog and GuestKitFakeGuest mothers (rule R13).
                let catalogV4Bytes = FixtureCatalog.ReadBytes FixtureCatalog.Models.V4DailyRate
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") catalogV4Bytes catalogV4Bytes) "FixtureCatalog V4DailyRate matches itself"

                let motherV4 = expectedIr "4.0.0"
                let motherV4ExpandedRef =
                    motherV4
                    |> replaceAt
                        [ "distribution"; "Library"; "def"; "modules"; "main"; "Public"; "values"; "ready"; "Public"; "ExpressionBody"; "outputType" ]
                        (obj [ "Reference", obj [ "fqname", str "morphir/SDK:basics#bool"; "args", arr [] ] ])

                let motherV4DifferentBool =
                    motherV4
                    |> replaceAt
                        [ "distribution"; "Library"; "def"; "modules"; "main"; "Public"; "values"; "ready"; "Public"; "ExpressionBody"; "body" ]
                        (obj [ "Literal", obj [ "BoolLiteral", JsonValue.Bool false ] ])

                let toUtf8 (v: JsonValue) = Encoding.UTF8.GetBytes(Json.compact v)
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (toUtf8 motherV4) (toUtf8 motherV4ExpandedRef)) "IR v4 semantic equivalence"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") (toUtf8 motherV4) (toUtf8 motherV4DifferentBool)) "IR v4 semantic diff detected"

                // User-defined value named "attributes" MUST NOT be stripped during IR semantic comparison
                let valuesObj =
                    motherV4
                    |> memberOf "distribution"
                    |> Option.bind (memberOf "Library")
                    |> Option.bind (memberOf "def")
                    |> Option.bind (memberOf "modules")
                    |> Option.bind (memberOf "main")
                    |> Option.bind (memberOf "Public")
                    |> Option.bind (memberOf "values")
                    |> Option.defaultWith (fun () -> failtest "missing values map in motherV4")

                let readyDef =
                    valuesObj
                    |> memberOf "ready"
                    |> Option.defaultWith (fun () -> failtest "missing ready value in motherV4")

                let valuesWithAttributesName =
                    match valuesObj with
                    | JsonValue.Object entries -> JsonValue.Object(entries @ [ "attributes", readyDef ])
                    | _ -> failtest "expected values object"

                let motherV4WithAttributesValue =
                    motherV4
                    |> replaceAt [ "distribution"; "Library"; "def"; "modules"; "main"; "Public"; "values" ] valuesWithAttributesName

                Expect.isError
                    (MckComparators.compareIrSemantic (Some "4") (toUtf8 motherV4WithAttributesValue) (toUtf8 motherV4))
                    "omitting user-defined value named 'attributes' must fail"

                // Exact lossless JSON number comparison (no Decimal rounding of tiny exponents)
                Expect.isError (MckComparators.compareJson (ComparatorFixtureMother.jsonNumber "1e-30") (ComparatorFixtureMother.jsonNumber "0")) "1e-30 must not equal 0"
                Expect.isOk (MckComparators.compareJson (ComparatorFixtureMother.jsonNumber "1.50") (ComparatorFixtureMother.jsonNumber "15e-1")) "1.50 equals 15e-1"
                Expect.isOk (MckComparators.compareJson (ComparatorFixtureMother.jsonNumber "0.0") (ComparatorFixtureMother.jsonNumber "-0")) "0.0 equals -0"

                // Duplicate JSON object properties return Error instead of throwing during zip
                let singleMemberObj = ComparatorFixtureMother.jsonObjectWithInts [ "a", 1 ]
                let duplicateMemberObj = ComparatorFixtureMother.jsonObjectWithInts [ "a", 1; "a", 1 ]
                Expect.isError (MckComparators.compareJson singleMemberObj duplicateMemberObj) "duplicate JSON object member fails cleanly"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") singleMemberObj duplicateMemberObj) "duplicate IR object member fails cleanly"

                // Wide JSON objects compare member inventories in linear time and distinguish missing vs unexpected members
                let wideEntries = [ for i in 1..5000 -> $"k{i:D5}", i ]
                let wideObj = ComparatorFixtureMother.jsonObjectWithInts wideEntries
                let wideMissing = ComparatorFixtureMother.jsonObjectWithInts (wideEntries |> List.tail)
                let wideExtra = ComparatorFixtureMother.jsonObjectWithInts (("k00000", 0) :: wideEntries)
                Expect.isOk (MckComparators.compareJson wideObj wideObj) "wide 5000-member JSON object matches itself"
                Expect.isError (MckComparators.compareJson wideObj wideMissing) "wide JSON object detects missing member"
                Expect.isError (MckComparators.compareJson wideObj wideExtra) "wide JSON object detects unexpected member"

                // Standalone non-object IR v4 node (e.g. FQName string) compares cleanly without throwing, including compact tagged and applied References
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.bareTypeRef V4IrNodeMother.sdkBoolFq) (V4IrNodeMother.expandedTypeRef V4IrNodeMother.sdkBoolFq [])) "standalone string IR node compares cleanly"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.bareTypeRef V4IrNodeMother.sdkBoolFq) (V4IrNodeMother.compactTaggedRef V4IrNodeMother.sdkBoolFq)) "compact tagged Reference matches bare FQName"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.appliedTypeRefShorthand V4IrNodeMother.sdkListFq [ str "a" ]) (V4IrNodeMother.expandedTypeRef V4IrNodeMother.sdkListFq [ str "a" ])) "applied Reference shorthand matches expanded object form"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.appliedTypeRefShorthand V4IrNodeMother.sdkDictFq [ str "k"; str "v" ]) (V4IrNodeMother.expandedTypeRef V4IrNodeMother.sdkDictFq [ str "v"; str "k" ])) "applied Reference preserves type argument order"

                // IR numeric values compare independently of JSON spelling (e.g. v3 FloatLiteral 1.0 vs 1 vs 1e0)
                Expect.isOk (MckComparators.compareIrSemantic (Some "3") (V4IrNodeMother.v3FloatLiteral "1.0") (V4IrNodeMother.v3FloatLiteral "1")) "IR v3 FloatLiteral 1.0 equals 1"
                Expect.isError (MckComparators.compareIrSemantic (Some "3") (V4IrNodeMother.v3FloatLiteral "1.0") (V4IrNodeMother.v3FloatLiteral "1.5")) "IR v3 FloatLiteral 1.0 differs from 1.5"

                // Derive two-dependency v3 Libraries from FixtureCatalog.Models.V3DailyRate via ClassicJson + ClassicJsonWriter (no handwritten IR JSON)
                use v3DailyDoc = JsonDocument.Parse(FixtureCatalog.ReadBytes FixtureCatalog.Models.V3DailyRate)

                let baseClassicDist =
                    match ClassicJson.readDistribution v3DailyDoc.RootElement with
                    | Ok doc -> doc.Distribution
                    | Error err -> failtest $"Failed to read V3DailyRate: {err}"

                let withTwoDeps =
                    match baseClassicDist with
                    | Distribution.Library(pkgName, _, pkgDef) ->
                        let depAlpha = PackageName(Path [ Name [ "dep" ]; Name [ "alpha" ] ])
                        let depBeta = PackageName(Path [ Name [ "dep" ]; Name [ "beta" ] ])
                        let emptySpec: Package.PackageSpecification<JsonElement> = { Modules = Map.empty }
                        Distribution.Library(pkgName, Map.ofList [ depAlpha, emptySpec; depBeta, emptySpec ], pkgDef)
                    | other -> failtest $"Expected Library distribution, got {other}"

                let v3WrittenBytes =
                    match ClassicJsonWriter.writeJsonAttributes ClassicWireProfile.v3 false withTwoDeps with
                    | Ok bytes -> bytes
                    | Error err -> failtest $"ClassicJsonWriter failed: {err}"

                let v3SwappedNode = System.Text.Json.Nodes.JsonNode.Parse(v3WrittenBytes)
                let distArr = v3SwappedNode["distribution"].AsArray()
                let depsArr = distArr[2].AsArray()
                let firstDep = depsArr[0].DeepClone()
                depsArr.RemoveAt 0
                depsArr.Add firstDep

                Expect.isOk
                    (MckComparators.compareIrSemantic
                        (Some "3")
                        v3WrittenBytes
                        (Encoding.UTF8.GetBytes(v3SwappedNode.ToJsonString())))
                    "IR v3 Library dependencies compare independently of wire order"

                // Classic v3 node attributes use JSON-only canonicalization and MUST preserve nested array order (even under a "values" property)
                let attrEl1 = ComparatorFixtureMother.classicAttrValuesArray [ "x", 1; "y", 2 ]
                let attrEl2 = ComparatorFixtureMother.classicAttrValuesArray [ "y", 2; "x", 1 ]

                let writeWithAttr attrEl =
                    let mapped = Attributes.mapDistribution (fun _ -> attrEl) (fun _ -> attrEl) baseClassicDist

                    match ClassicJsonWriter.writeJsonAttributes ClassicWireProfile.v3 false mapped with
                    | Ok bytes -> bytes
                    | Error err -> failtest $"ClassicJsonWriter failed: {err}"

                Expect.isError
                    (MckComparators.compareIrSemantic (Some "3") (writeWithAttr attrEl1) (writeWithAttr attrEl2))
                    "classic attributes must preserve array order under 'values' key"

                // Standalone v4 naming nodes (Name, Path, FQName, QName) normalize canonical strings vs legacy arrays when node kind is declared
                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "Name") (V4IrNodeMother.canonicalName "foo-bar") (V4IrNodeMother.legacyName [ "foo"; "bar" ]))
                    "v4 Name canonical string matches legacy word array"

                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "Name") (V4IrNodeMother.canonicalName "value-in-USD") (V4IrNodeMother.legacyName [ "value"; "in"; "u"; "s"; "d" ]))
                    "v4 Name initialism string matches legacy word array"

                Expect.isError
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "Name") (V4IrNodeMother.canonicalName "foo-bar") (V4IrNodeMother.canonicalName "bar-foo"))
                    "v4 Name detects distinct names"

                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "Path") (V4IrNodeMother.canonicalPath "morphir/SDK") (V4IrNodeMother.legacyPath [ [ "morphir" ]; [ "s"; "d"; "k" ] ]))
                    "v4 Path canonical string matches legacy array"

                Expect.isError
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "Path") (V4IrNodeMother.canonicalPath "morphir/SDK") (V4IrNodeMother.canonicalPath "morphir/sdk"))
                    "v4 Path distinguishes SDK initialism from sdk word"

                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "FQName") (V4IrNodeMother.canonicalFqName "morphir/SDK:list#map") (V4IrNodeMother.legacyFqName [ [ "morphir" ]; [ "s"; "d"; "k" ] ] [ [ "list" ] ] [ "map" ]))
                    "v4 FQName canonical string matches legacy [pkg, mod, name] array"

                Expect.isError
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "FQName") (V4IrNodeMother.canonicalFqName "morphir/SDK:list#map") (V4IrNodeMother.canonicalFqName "morphir/SDK:list#filter"))
                    "v4 FQName detects distinct local names"

                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "QName") (V4IrNodeMother.canonicalQName "list#map") (V4IrNodeMother.legacyQName [ [ "list" ] ] [ "map" ]))
                    "v4 QName canonical string matches legacy [mod, name] array"

                // Inferred Naming mode (.single.name without explicit Meta.Node) handles single-segment paths like "foo" vs [["foo"]]
                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "Naming") (V4IrNodeMother.canonicalPath "foo") (V4IrNodeMother.legacyPath [ [ "foo" ] ]))
                    "inferred Naming accepts single-segment Path string vs legacy nested array"

                Expect.isError
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "Naming") (V4IrNodeMother.canonicalPath "foo") (V4IrNodeMother.legacyPath [ [ "bar" ] ]))
                    "inferred Naming rejects distinct single-segment Path"

                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "Naming") (V4IrNodeMother.canonicalName "foo-bar") (V4IrNodeMother.legacyName [ "foo"; "bar" ]))
                    "inferred Naming accepts canonical Name string vs legacy word array"

                Expect.isError
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "Path") (V4IrNodeMother.canonicalPath "foo-bar") (V4IrNodeMother.legacyName [ "foo"; "bar" ]))
                    "explicit Path node strictly rejects 1-segment vs 2-segment path"

                // Standalone v4 ValueDefinition preserves arbitrary attribute constraint data under both `attributes` and `attrs`
                let defConstraintObj =
                    V4IrNodeMother.standaloneExpressionBodyWithConstraint "attributes" (obj [ "Reference", str (CanonicalNames.fqNameToString V4IrNodeMother.sdkBoolFq) ])

                let defConstraintStr =
                    V4IrNodeMother.standaloneExpressionBodyWithConstraint "attributes" (str (CanonicalNames.fqNameToString V4IrNodeMother.sdkBoolFq))

                let defAttrsAliasObj =
                    V4IrNodeMother.standaloneExpressionBodyWithConstraint "attrs" (obj [ "Reference", str (CanonicalNames.fqNameToString V4IrNodeMother.sdkBoolFq) ])

                let defAttrsAliasStr =
                    V4IrNodeMother.standaloneExpressionBodyWithConstraint "attrs" (str (CanonicalNames.fqNameToString V4IrNodeMother.sdkBoolFq))

                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "ValueDefinition") defConstraintObj defConstraintObj)
                    "standalone ValueDefinition matches itself"

                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "ValueDefinition") defConstraintObj defAttrsAliasObj)
                    "standalone ValueDefinition treats attrs alias equivalently to attributes"

                Expect.isError
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "ValueDefinition") defConstraintObj defConstraintStr)
                    "standalone ValueDefinition must not rewrite Reference objects inside attributes.constraints"

                Expect.isError
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "ValueDefinition") defAttrsAliasObj defAttrsAliasStr)
                    "standalone ValueDefinition must not rewrite Reference objects inside attrs.constraints"

                // Standalone v4 ValueDefinition preserves distinct canonical package names (morphir/SDK vs morphir/sdk)
                Expect.isError
                    (MckComparators.compareIrSemanticForNode
                        (Some "4")
                        (Some "ValueDefinition")
                        (V4IrNodeMother.standaloneExpressionBodyWithOutputType "morphir/SDK:basics#bool")
                        (V4IrNodeMother.standaloneExpressionBodyWithOutputType "morphir/sdk:basics#bool"))
                    "standalone ValueDefinition must distinguish morphir/SDK from morphir/sdk"

                // Standalone v4 ValueDefinition decodes through authoritative V4Json reader, normalizing legacy Variable arrays
                let valDefStrVar = V4IrNodeMother.standaloneExpressionBodyWithBody (str "foo-bar")
                let valDefLegacyVar = V4IrNodeMother.standaloneExpressionBodyWithBody (obj [ "Variable", arr [ str "foo"; str "bar" ] ])
                let valDefOtherVar = V4IrNodeMother.standaloneExpressionBodyWithBody (obj [ "Variable", arr [ str "bar"; str "foo" ] ])
                let valDefInitialismStr = V4IrNodeMother.standaloneExpressionBodyWithBody (str "value-in-USD")
                let valDefInitialismLegacy = V4IrNodeMother.standaloneExpressionBodyWithBody (obj [ "Variable", arr [ str "value"; str "in"; str "u"; str "s"; str "d" ] ])

                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "ValueDefinition") valDefStrVar valDefLegacyVar)
                    "standalone ValueDefinition normalizes canonical variable string vs legacy Variable array"

                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "ValueDefinition") valDefInitialismStr valDefInitialismLegacy)
                    "standalone ValueDefinition normalizes initialism variable string vs legacy Variable array"

                Expect.isError
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "ValueDefinition") valDefStrVar valDefOtherVar)
                    "standalone ValueDefinition rejects distinct variable names"

                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "Definition") valDefStrVar valDefLegacyVar)
                    "inferred Definition mode normalizes standalone ValueDefinition legacy Variable arrays"

                // AccessControlled ValueDefinition preserves access control distinctions and equivalent spellings
                let pubKeyDef = V4IrNodeMother.accessControlledExpressionBody "Public" (str "foo-bar")
                let pubFlatDef = V4IrNodeMother.flatAccessExpressionBody "Public" (obj [ "Variable", arr [ str "foo"; str "bar" ] ])
                let privKeyDef = V4IrNodeMother.accessControlledExpressionBody "Private" (str "foo-bar")

                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "ValueDefinition") pubKeyDef pubFlatDef)
                    "access-controlled ValueDefinition accepts equivalent Public spellings"

                Expect.isError
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "ValueDefinition") pubKeyDef privKeyDef)
                    "access-controlled ValueDefinition distinguishes Public from Private"

                Expect.isError
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "ValueDefinition") valDefStrVar pubKeyDef)
                    "bare ValueDefinition does not match access-controlled ValueDefinition"

                // Standalone v4 TypeDefinition normalizes canonical object vs legacy tagged array
                let typeAliasObj = V4IrNodeMother.standaloneTypeAlias (str "item-type") (str "item-type")
                let typeAliasLegacy = V4IrNodeMother.legacyTypeAlias (arr [ str "item"; str "type" ]) (obj [ "Variable", arr [ str "item"; str "type" ] ])

                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "TypeDefinition") typeAliasObj typeAliasLegacy)
                    "standalone TypeDefinition normalizes canonical object vs legacy tagged array"

                // Fallback canonicalIr also normalizes legacy Variable arrays inside non-standard shapes
                Expect.isOk
                    (MckComparators.compareIrSemantic
                        (Some "4")
                        (V4IrNodeMother.syntheticVariableHolder (str "foo-bar"))
                        (V4IrNodeMother.syntheticVariableHolder (obj [ "Variable", arr [ str "foo"; str "bar" ] ])))
                    "fallback canonicalIr normalizes legacy Variable name array"

                // v4 inputTypes must preserve parameter order (x, y != y, x), while empty [] equals empty {}
                let paramsXY = V4IrNodeMother.inputTypesMap [ "x", V4IrNodeMother.sdkIntFq; "y", V4IrNodeMother.sdkBoolFq ]
                let paramsYX = V4IrNodeMother.inputTypesMap [ "y", V4IrNodeMother.sdkBoolFq; "x", V4IrNodeMother.sdkIntFq ]
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") paramsXY paramsXY) "matching parameter order passes"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") paramsXY paramsYX) "reordered v4 inputTypes parameters must fail"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") V4IrNodeMother.emptyInputTypesArray V4IrNodeMother.emptyInputTypesObject) "empty inputTypes [] equals {}"

                // v4 DocumentLiteral payloads must NOT undergo IR Reference/FQName normalization
                let docLitObj = V4IrNodeMother.documentLiteralObject V4IrNodeMother.sdkBoolFq
                let docLitStr = V4IrNodeMother.documentLiteralString V4IrNodeMother.sdkBoolFq
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") docLitObj docLitObj) "identical DocumentLiteral matches"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") docLitObj docLitStr) "DocumentLiteral object payload must not collapse to string"

                // v4 equivalent literal shorthands normalize while preserving literal type distinctions
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.typedBoolLiteral true) (V4IrNodeMother.compactBoolLiteral true)) "BoolLiteral typed wrapper matches compact Literal bool"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.typedBoolLiteral true) (V4IrNodeMother.bareBoolLiteral true)) "BoolLiteral matches bare true"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.typedStringLiteral "hi") (V4IrNodeMother.compactStringLiteral "hi")) "StringLiteral typed wrapper matches compact Literal string"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.typedWholeNumberLiteral 42L) (V4IrNodeMother.compactWholeNumberLiteral 42L)) "WholeNumberLiteral matches compact Literal int"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.typedFloatLiteral "1.5") (V4IrNodeMother.compactFloatLiteral "1.5")) "FloatLiteral matches compact Literal float"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.typedCharLiteral "a") (V4IrNodeMother.compactStringLiteral "a")) "CharLiteral must not equal StringLiteral"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.typedWholeNumberLiteral 1L) (V4IrNodeMother.typedFloatLiteral "1.0")) "WholeNumberLiteral must not equal FloatLiteral"

                // v4 Variable shorthands normalize ({"Variable":"x"} == "x"), while bare v4 numbers preserve int vs float literal type
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.taggedVariable "x") (V4IrNodeMother.variableType "x")) "tagged Variable matches bare variable string"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.appliedTypeRefShorthand V4IrNodeMother.sdkListFq [ obj [ "Variable", str "a" ] ]) (V4IrNodeMother.expandedTypeRef V4IrNodeMother.sdkListFq [ str "a" ])) "nested Variable inside Reference matches bare string"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.bareNumber "1") (V4IrNodeMother.bareNumber "1.0")) "bare v4 int 1 must not equal bare v4 float 1.0"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.bareNumber "1.0") (V4IrNodeMother.bareNumber "1e0")) "bare v4 float 1.0 equals 1e0"

                // v4 Reference attributes (constraints/extensions) are preserved, and bare vs tagged List values match
                let refMin1 = V4IrNodeMother.constrainedIntTypeRef 1
                let refMin2 = V4IrNodeMother.constrainedIntTypeRef 2
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") refMin1 refMin1) "attributed Reference matches itself"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") refMin1 refMin2) "attributed References with distinct constraints must differ"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.bareBoolList [ true ]) (V4IrNodeMother.taggedBoolList [ true ])) "bare v4 list matches tagged List value"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") (V4IrNodeMother.bareBoolList [ true; false ]) (V4IrNodeMother.taggedBoolList [ false; true ])) "v4 list preserves element order"

                // Declared node kind disambiguates v4 Value.List `["x"]` vs Value.Tuple `{"Tuple":["x"]}` from Type.Tuple `["x"]`
                let bareArrayX = V4IrNodeMother.bareVariableArray "x"
                let taggedTupleX = V4IrNodeMother.taggedVariableTuple "x"
                Expect.isError (MckComparators.compareIrSemanticForNode (Some "4") (Some "Value") bareArrayX taggedTupleX) "Value node rejects List vs Tuple mismatch"
                Expect.isOk (MckComparators.compareIrSemanticForNode (Some "4") (Some "Type") bareArrayX taggedTupleX) "Type node accepts shorthand Tuple vs tagged Tuple"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") bareArrayX taggedTupleX) "undeclared node kind must not silently pass ambiguous List/Tuple pair"

                // End-to-end verify honors Meta.Node = "Value" when grading ir-semantic expectations
                withSandbox (fun sb ->
                    let kitDir = Path.Combine(sb.Root, "node-kit")
                    Directory.CreateDirectory kitDir |> ignore
                    File.WriteAllText(Path.Combine(kitDir, "value-node.mck"), MckKitMother.V4IrSemanticNodeCase("val-list-1", "Value", Encoding.UTF8.GetString bareArrayX))

                    let kit =
                        match MckParser.loadAndCheckKit (kitDir, null) with
                        | Ok k -> k
                        | Error e -> failtest $"Kit failed: {e}"

                    let workDir = Path.Combine(sb.Root, "node-work")
                    Directory.CreateDirectory(Path.Combine(workDir, "actual", "val-list-1")) |> ignore
                    File.WriteAllBytes(Path.Combine(workDir, "actual", "val-list-1", "out.json"), taggedTupleX)

                    let obs =
                        MckObservationMother.observations
                            kit.KitDigest
                            (MckObservationMother.libraryBindingTarget "codec")
                            MckObservationMother.jsonV4Claims
                            [ MckObservationMother.okRecord "val-list-1" "actual/val-list-1/out.json" ]

                    MckJsonCodec.writeFileAtomic (Path.Combine(workDir, "observations.json"), MckJsonCodec.serializeObservations obs)

                    match MckWorkspace.verify (kit, workDir, false, null) with
                    | Error msg -> failtest msg
                    | Ok rep ->
                        Expect.isFalse rep.Qualified "Value case must reject Tuple output for List expectation"
                        Expect.equal rep.Summary.Failed 1 "1 failed case"))

            testCase "html renderer escapes script tags, stays offline, checks report digest, and refuses overwrites" (fun () ->
                withSandbox (fun sb ->
                    let mckPath = Path.Combine(sb.Root, "xss.mck")
                    File.WriteAllText(mckPath, MckKitMother.XssPayloadCase())

                    let kit =
                        match MckParser.loadAndCheckKit (mckPath, null) with
                        | Ok k -> k
                        | Error e -> failtest $"Kit failed: {e}"

                    let htmlOut = Path.Combine(sb.Root, "spec.html")

                    match MckHtmlRenderer.renderToFile (kit, null, htmlOut) with
                    | Error msg -> failtest msg
                    | Ok written ->
                        let html = File.ReadAllText written
                        Expect.isFalse (html.Contains "<script>") "no raw script element injected"
                        Expect.isFalse (html.Contains "http://") "no http asset URL"
                        Expect.isFalse (html.Contains "https://") "no https asset URL"
                        Expect.stringContains html "Capability Index" "includes capability index"
                        Expect.stringContains html "ir.codec.v4.json.single.value" "includes capability tag"

                    // Invariant-bearing boundary types must not expose public constructors (Rule 2: parse, don't validate)
                    Expect.isEmpty (typeof<LoadedMckKit>.GetConstructors()) "LoadedMckKit has no public constructor"
                    Expect.isEmpty (typeof<MckCase>.GetConstructors()) "MckCase has no public constructor"
                    Expect.isEmpty (typeof<CapabilityClaimSet>.GetConstructors()) "CapabilityClaimSet has no public constructor"
                    Expect.isEmpty (typeof<ObservationsDocument>.GetConstructors()) "ObservationsDocument has no public constructor"

                    // Overwrite refusal against input .mck
                    Expect.isError (MckHtmlRenderer.renderToFile (kit, null, mckPath)) "refuses to overwrite .mck input"

                    // Overwrite refusal through a symlinked directory alias pointing to the kit directory
                    if not (OperatingSystem.IsWindows()) then
                        let aliasDir = Path.Combine(sb.Root, "kit-alias")
                        Directory.CreateSymbolicLink(aliasDir, sb.Root) |> ignore
                        let aliasedMck = Path.Combine(aliasDir, "xss.mck")
                        Expect.isError (MckHtmlRenderer.renderToFile (kit, null, aliasedMck)) "refuses to overwrite .mck via symlinked directory alias"
                        Expect.stringContains (File.ReadAllText mckPath) "#!case xss-1" "original .mck preserved"

                    // Digest mismatch report refused without writing output
                    let badReportPath = Path.Combine(sb.Root, "bad-report.json")
                    let badReport = MckObservationMother.failingReport ("sha256-" + String.replicate 64 "f")

                    MckJsonCodec.writeFileAtomic (badReportPath, MckJsonCodec.serializeReport badReport)
                    let refusedHtml = Path.Combine(sb.Root, "should-not-exist.html")
                    Expect.isError (MckHtmlRenderer.renderToFile (kit, badReportPath, refusedHtml)) "rejects mismatched digest"
                    Expect.isFalse (File.Exists refusedHtml) "does not write output on digest mismatch"

                    // Overwrite refusal against report JSON
                    let goodReportPath = Path.Combine(sb.Root, "good-report.json")
                    let goodReport = { badReport with KitDigest = kit.KitDigest }
                    MckJsonCodec.writeFileAtomic (goodReportPath, MckJsonCodec.serializeReport goodReport)
                    Expect.isError (MckHtmlRenderer.renderToFile (kit, goodReportPath, goodReportPath)) "refuses to overwrite --report"

                    // Overwrite refusal against kit driver JS files (both referenced via driver= and under drivers/*.js)
                    let drvKitDir = Path.Combine(sb.Root, "drv-kit")
                    let driversDir = Path.Combine(drvKitDir, "drivers")
                    Directory.CreateDirectory driversDir |> ignore
                    let refDriverPath = Path.Combine(driversDir, "custom.js")
                    let extraDriverPath = Path.Combine(driversDir, "helper.js")
                    File.WriteAllText(refDriverPath, MckObservationsMother.NoopDriver())
                    File.WriteAllText(extraDriverPath, MckObservationsMother.HelperModule())
                    File.WriteAllText(Path.Combine(drvKitDir, "suite.mck"), MckKitMother.CliCompileCase("drv-1", "Driver test", driver = "drivers/custom.js"))

                    let drvKit =
                        match MckParser.loadAndCheckKit (drvKitDir, null) with
                        | Ok k -> k
                        | Error e -> failtest $"Driver kit failed: {e}"

                    Expect.isError (MckHtmlRenderer.renderToFile (drvKit, null, refDriverPath)) "refuses to overwrite referenced driver file"
                    Expect.isError (MckHtmlRenderer.renderToFile (drvKit, null, extraDriverPath)) "refuses to overwrite drivers/*.js file"
                    Expect.stringContains (File.ReadAllText refDriverPath) "export function run()" "referenced driver content preserved"))
        ]
