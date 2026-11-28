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
open Morphir.TestSupport
open Morphir.TestSupport.Fixtures

let private withSandbox (f: TestSandbox -> unit) =
    use sandbox = TestSandbox.Create("mck-vnext-tests-")
    f sandbox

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
                    Expect.equal c1.Id "values-0002" "case 1 id"
                    Expect.equal c1.Title "Variable spelling" "case 1 title"
                    Expect.equal c1.Description (Some "A bare variable reference in v4 IR.") "prose trimmed"
                    Expect.equal c1.Meta.Requires.Length 2 "inherits defaults requires"
                    Expect.equal c1.Meta.Operation (Some "ir.canonical") "inherits op"
                    Expect.equal c1.Inputs.Length 1 "one input"
                    Expect.equal c1.Expectations.Length 1 "one expectation"
                    Expect.equal c1.Expectations[0].Compare (Some CompareMode.Exact) "compare exact"
                    let c2 = file.Cases[1]
                    Expect.equal c2.Id "values-0011" "case 2 id"
                    Expect.equal c2.Expectations[0].Compare (Some CompareMode.Json) "compare json")

            testCase "materializes hex, no-eof-newline, crlf, --ref, and trailing blank line verbatim" (fun () ->
                withSandbox (fun sb ->
                    let assetsDir = Path.Combine(sb.Root, "assets")
                    Directory.CreateDirectory assetsDir |> ignore
                    let binBytes = [| 0x00uy; 0x01uy; 0xFFuy; 0x42uy |]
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
                let v1Json =
                    """{
                      "protocolVersions": ["0.2.0-draft.1"],
                      "capabilities": {
                        "modelTransport": [
                          { "operation": "compileModel", "codec": "morphir-json", "irVersion": "4.0.0" }
                        ],
                        "frontend": {
                          "lowers": {
                            "types": { "support": "full" },
                            "values": { "support": "none" }
                          }
                        }
                      }
                    }"""

                use doc1 = JsonDocument.Parse v1Json

                match CapabilityResolution.projectMepDescribe doc1.RootElement with
                | Error msg -> failtest msg
                | Ok claims ->
                    Expect.equal
                        (claims.Include |> List.map (fun c -> c.Value))
                        [ "mep.0_2.lifecycle"; "mep.0_2.model-transport.json"; "ext.frontend.ir.feature.types" ]
                        "vector 1 includes"

                    Expect.equal claims.Exclude [] "vector 1 excludes"

                let v2Json =
                    """{
                      "protocolVersions": ["0.1", "0.2.0-draft.1"],
                      "capabilities": {
                        "modelTransport": [
                          { "operation": "compileModel", "codec": "morphir-json", "irVersion": "4.0.0" },
                          { "operation": "compileModel", "codec": "morphir-ion", "irVersion": "4.0.0" }
                        ],
                        "modelAccess": { "supported": true },
                        "frontend": {
                          "lowers": {
                            "types": { "support": "partial", "without": ["variables"] },
                            "values": { "support": "full" }
                          }
                        },
                        "backend": {
                          "accepts": {
                            "values": { "support": "full" }
                          }
                        }
                      }
                    }"""

                use doc2 = JsonDocument.Parse v2Json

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
                let wireMepJson =
                    """{
                      "claimsVersion": "0.1.0-draft.2",
                      "protocolVersions": ["0.2.0-draft.2", "0.2.0-draft.1"],
                      "capabilities": {
                        "modelTransport": {
                          "tuples": [
                            { "operation": "morphir.frontend.compileModel", "profile": "morphir-ir", "codec": "morphir-json", "envelopeVersion": "0.1.0-draft.1", "irVersion": "4.0.0" },
                            { "operation": "morphir.backend.generateModel", "profile": "morphir-ir", "codec": "ion-binary", "envelopeVersion": "0.1.0-draft.1", "irVersion": "4.0.0" }
                          ],
                          "limits": { "maxEncodedBytes": 1048576, "maxDecodedBytes": 524288, "maxDepth": 64, "maxNodes": 10000 },
                          "guarantees": []
                        },
                        "modelAccess": {
                          "tuples": [
                            { "protocolVersion": "0.2.0-draft.2", "accessVersion": "0.1.0-draft.1", "operation": "morphir.backend.generateModel", "irVersion": "4.0.0", "profile": "morphir-ir", "codec": "morphir-json", "layout": "document-tree", "contextualEncoding": "plain" }
                          ],
                          "limits": { "maxFrameBytes": 32768 }
                        }
                      }
                    }"""

                use wireDoc = JsonDocument.Parse wireMepJson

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
                let emptyTuplesJson =
                    """{
                      "protocolVersions": ["0.2.0-draft.2"],
                      "capabilities": {
                        "modelTransport": { "tuples": [], "limits": { "maxEncodedBytes": 1 } },
                        "modelAccess": { "tuples": [], "limits": { "maxFrameBytes": 1 } }
                      }
                    }"""

                use emptyDoc = JsonDocument.Parse emptyTuplesJson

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
                    File.WriteAllText(badJson, """{"$schema":"https://morphir.finos.org/schemas/mck/0.1.0-preview.2/claims.schema.json","include":[],"exclude":[]}""")
                    Expect.isError (CapabilityResolution.parseClaimsFile badJson) "rejects preview.2"

                    let goodToml = Path.Combine(sb.Root, "good.toml")
                    File.WriteAllText(goodToml, $"#:schema {MckContract.ClaimsSchemaUrl}\ninclude = [\"ir.codec.v4.json\"]\nexclude = []\n")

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

                    let claims =
                        CapabilityClaimSet([ CapabilityId.Create "ir.codec.v4.json" ], [], None)

                    let target: TargetIdentity =
                        {
                            Kind = TargetKind.LibraryBinding
                            Name = "sample-binding"
                            Path = None
                            Arguments = []
                        }

                    let workDir = Path.Combine(sb.Root, "work")
                    Directory.CreateDirectory(Path.Combine(workDir, "actual", "c1")) |> ignore
                    File.WriteAllText(Path.Combine(workDir, "actual", "c1", "out.json"), """{"Variable":"x"}""")

                    // 1. Passing + under-claim probe on c2
                    let passRecords =
                        [
                            {
                                CaseId = "c1"
                                Status = ObservationStatus.Ok
                                OutputPath = Some "actual/c1/out.json"
                                OutputDir = None
                                Diagnostics = []
                                Events = []
                                ErrorMessage = None
                            }
                            {
                                CaseId = "c2"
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
                        ]

                    let obsPass = ObservationsDocument(kit.KitDigest, target, claims, passRecords)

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
                        ObservationsDocument(kit.KitDigest, target, claims, [ { passRecords[0] with OutputPath = Some "../outside.json" } ])

                    MckJsonCodec.writeFileAtomic (Path.Combine(workDir, "observations.json"), MckJsonCodec.serializeObservations obsEscape)
                    Expect.isError (MckWorkspace.verify (kit, workDir, false, null)) "rejects path traversal"

                    // 2b. Ancestor directory symlink escaping actual/ rejected before reading
                    if not (OperatingSystem.IsWindows()) then
                        let outsideDir = Path.Combine(sb.Root, "outside-secret")
                        Directory.CreateDirectory outsideDir |> ignore
                        File.WriteAllText(Path.Combine(outsideDir, "out.json"), """{"Variable":"x"}""")
                        let linkDir = Path.Combine(workDir, "actual", "link")
                        Directory.CreateSymbolicLink(linkDir, outsideDir) |> ignore

                        let obsSymlink =
                            ObservationsDocument(kit.KitDigest, target, claims, [ { passRecords[0] with OutputPath = Some "actual/link/out.json" } ])

                        MckJsonCodec.writeFileAtomic (Path.Combine(workDir, "observations.json"), MckJsonCodec.serializeObservations obsSymlink)
                        Expect.isError (MckWorkspace.verify (kit, workDir, false, null)) "rejects ancestor directory symlink escape"

                    // 3. Tampered kit digest rejected
                    let obsTampered = ObservationsDocument("sha256-" + String.replicate 64 "0", target, claims, passRecords)
                    MckJsonCodec.writeFileAtomic (Path.Combine(workDir, "observations.json"), MckJsonCodec.serializeObservations obsTampered)
                    Expect.isError (MckWorkspace.verify (kit, workDir, false, null)) "rejects tampered kit digest"

                    // 4. Missing required case fails verification
                    let obsMissing = ObservationsDocument(kit.KitDigest, target, claims, [])
                    MckJsonCodec.writeFileAtomic (Path.Combine(workDir, "observations.json"), MckJsonCodec.serializeObservations obsMissing)

                    match MckWorkspace.verify (kit, workDir, false, null) with
                    | Error msg -> failtest msg
                    | Ok rep ->
                        Expect.isFalse rep.Qualified "missing case fails qualification"
                        Expect.equal rep.Summary.Failed 1 "1 failed"))

            testCase "ion and ir-semantic comparators handle structural equivalence and detect real differences" (fun () ->
                Expect.isOk (MckComparators.compareIon (Encoding.UTF8.GetBytes "{a: 1, b: 2}") (Encoding.UTF8.GetBytes "{b: 2, a: 1}")) "Ion struct order ignored"
                Expect.isOk (MckComparators.compareIon (Encoding.UTF8.GetBytes "{a: 0, a: 0e0}") (Encoding.UTF8.GetBytes "{a: 0e0, a: 0}")) "Ion repeated field with distinct types (int 0 vs float 0e0) orders deterministically"
                Expect.isOk (MckComparators.compareIon (Encoding.UTF8.GetBytes "{a: 0, a: 0d0}") (Encoding.UTF8.GetBytes "{a: 0d0, a: 0}")) "Ion repeated field with int 0 vs decimal 0d0 orders deterministically"
                Expect.isError (MckComparators.compareIon (Encoding.UTF8.GetBytes "{a: 1}") (Encoding.UTF8.GetBytes "{a: 2}")) "Ion diff detected"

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
                Expect.isError (MckComparators.compareJson (Encoding.UTF8.GetBytes "1e-30") (Encoding.UTF8.GetBytes "0")) "1e-30 must not equal 0"
                Expect.isOk (MckComparators.compareJson (Encoding.UTF8.GetBytes "1.50") (Encoding.UTF8.GetBytes "15e-1")) "1.50 equals 15e-1"
                Expect.isOk (MckComparators.compareJson (Encoding.UTF8.GetBytes "0.0") (Encoding.UTF8.GetBytes "-0")) "0.0 equals -0"

                // Duplicate JSON object properties return Error instead of throwing during zip
                Expect.isError (MckComparators.compareJson (Encoding.UTF8.GetBytes """{"a":1}""") (Encoding.UTF8.GetBytes """{"a":1,"a":1}""")) "duplicate JSON object member fails cleanly"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes """{"a":1}""") (Encoding.UTF8.GetBytes """{"a":1,"a":1}""")) "duplicate IR object member fails cleanly"

                // Standalone non-object IR v4 node (e.g. FQName string) compares cleanly without throwing, including compact tagged and applied References
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes "\"morphir/SDK:basics#bool\"") (Encoding.UTF8.GetBytes """{"Reference":{"fqname":"morphir/SDK:basics#bool","args":[]}}""")) "standalone string IR node compares cleanly"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes "\"morphir/SDK:basics#bool\"") (Encoding.UTF8.GetBytes """{"Reference":"morphir/SDK:basics#bool"}""")) "compact tagged Reference matches bare FQName"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes """{"Reference":["morphir/SDK:list#list","a"]}""") (Encoding.UTF8.GetBytes """{"Reference":{"fqname":"morphir/SDK:list#list","args":["a"]}}""")) "applied Reference shorthand matches expanded object form"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes """{"Reference":["morphir/SDK:dict#dict","k","v"]}""") (Encoding.UTF8.GetBytes """{"Reference":{"fqname":"morphir/SDK:dict#dict","args":["v","k"]}}""")) "applied Reference preserves type argument order"

                // IR numeric values compare independently of JSON spelling (e.g. v3 FloatLiteral 1.0 vs 1 vs 1e0)
                Expect.isOk (MckComparators.compareIrSemantic (Some "3") (Encoding.UTF8.GetBytes """["FloatLiteral", 1.0]""") (Encoding.UTF8.GetBytes """["FloatLiteral", 1]""")) "IR v3 FloatLiteral 1.0 equals 1"
                Expect.isError (MckComparators.compareIrSemantic (Some "3") (Encoding.UTF8.GetBytes """["FloatLiteral", 1.0]""") (Encoding.UTF8.GetBytes """["FloatLiteral", 1.5]""")) "IR v3 FloatLiteral 1.0 differs from 1.5"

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
                use attrDoc1 = JsonDocument.Parse """{"values":[["x",1],["y",2]]}"""
                use attrDoc2 = JsonDocument.Parse """{"values":[["y",2],["x",1]]}"""
                let attrEl1 = attrDoc1.RootElement.Clone()
                let attrEl2 = attrDoc2.RootElement.Clone()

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
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "Name") (Encoding.UTF8.GetBytes "\"foo-bar\"") (Encoding.UTF8.GetBytes """["foo","bar"]"""))
                    "v4 Name canonical string matches legacy word array"

                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "Name") (Encoding.UTF8.GetBytes "\"value-in-USD\"") (Encoding.UTF8.GetBytes """["value","in","u","s","d"]"""))
                    "v4 Name initialism string matches legacy word array"

                Expect.isError
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "Name") (Encoding.UTF8.GetBytes "\"foo-bar\"") (Encoding.UTF8.GetBytes "\"bar-foo\""))
                    "v4 Name detects distinct names"

                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "Path") (Encoding.UTF8.GetBytes "\"morphir/SDK\"") (Encoding.UTF8.GetBytes """[["morphir"],["s","d","k"]]"""))
                    "v4 Path canonical string matches legacy array"

                Expect.isError
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "Path") (Encoding.UTF8.GetBytes "\"morphir/SDK\"") (Encoding.UTF8.GetBytes "\"morphir/sdk\""))
                    "v4 Path distinguishes SDK initialism from sdk word"

                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "FQName") (Encoding.UTF8.GetBytes "\"morphir/SDK:list#map\"") (Encoding.UTF8.GetBytes """[[["morphir"],["s","d","k"]],[["list"]],["map"]]"""))
                    "v4 FQName canonical string matches legacy [pkg, mod, name] array"

                Expect.isError
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "FQName") (Encoding.UTF8.GetBytes "\"morphir/SDK:list#map\"") (Encoding.UTF8.GetBytes "\"morphir/SDK:list#filter\""))
                    "v4 FQName detects distinct local names"

                Expect.isOk
                    (MckComparators.compareIrSemanticForNode (Some "4") (Some "QName") (Encoding.UTF8.GetBytes "\"list#map\"") (Encoding.UTF8.GetBytes """[[["list"]],["map"]]"""))
                    "v4 QName canonical string matches legacy [mod, name] array"

                // v4 inputTypes must preserve parameter order (x, y != y, x), while empty [] equals empty {}
                let paramsXY = Encoding.UTF8.GetBytes """{"inputTypes":{"x":"morphir/SDK:basics#int","y":"morphir/SDK:basics#bool"}}"""
                let paramsYX = Encoding.UTF8.GetBytes """{"inputTypes":{"y":"morphir/SDK:basics#bool","x":"morphir/SDK:basics#int"}}"""
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") paramsXY paramsXY) "matching parameter order passes"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") paramsXY paramsYX) "reordered v4 inputTypes parameters must fail"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes """{"inputTypes":[]}""") (Encoding.UTF8.GetBytes """{"inputTypes":{}}""")) "empty inputTypes [] equals {}"

                // v4 DocumentLiteral payloads must NOT undergo IR Reference/FQName normalization
                let docLitObj = Encoding.UTF8.GetBytes """{"Literal":{"DocumentLiteral":{"Reference":{"fqname":"morphir/SDK:basics#bool"}}}}"""
                let docLitStr = Encoding.UTF8.GetBytes """{"Literal":{"DocumentLiteral":"morphir/SDK:basics#bool"}}"""
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") docLitObj docLitObj) "identical DocumentLiteral matches"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") docLitObj docLitStr) "DocumentLiteral object payload must not collapse to string"

                // v4 equivalent literal shorthands normalize while preserving literal type distinctions
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes """{"Literal":{"BoolLiteral":true}}""") (Encoding.UTF8.GetBytes """{"Literal":true}""")) "BoolLiteral typed wrapper matches compact Literal bool"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes """{"Literal":{"BoolLiteral":true}}""") (Encoding.UTF8.GetBytes "true")) "BoolLiteral matches bare true"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes """{"Literal":{"StringLiteral":"hi"}}""") (Encoding.UTF8.GetBytes """{"Literal":"hi"}""")) "StringLiteral typed wrapper matches compact Literal string"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes """{"Literal":{"WholeNumberLiteral":42}}""") (Encoding.UTF8.GetBytes """{"Literal":42}""")) "WholeNumberLiteral matches compact Literal int"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes """{"Literal":{"FloatLiteral":1.5}}""") (Encoding.UTF8.GetBytes """{"Literal":1.5}""")) "FloatLiteral matches compact Literal float"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes """{"Literal":{"CharLiteral":"a"}}""") (Encoding.UTF8.GetBytes """{"Literal":"a"}""")) "CharLiteral must not equal StringLiteral"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes """{"Literal":{"WholeNumberLiteral":1}}""") (Encoding.UTF8.GetBytes """{"Literal":{"FloatLiteral":1.0}}""")) "WholeNumberLiteral must not equal FloatLiteral"

                // v4 Variable shorthands normalize ({"Variable":"x"} == "x"), while bare v4 numbers preserve int vs float literal type
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes """{"Variable":"x"}""") (Encoding.UTF8.GetBytes "\"x\"")) "tagged Variable matches bare variable string"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes """{"Reference":["morphir/SDK:list#list",{"Variable":"a"}]}""") (Encoding.UTF8.GetBytes """{"Reference":{"fqname":"morphir/SDK:list#list","args":["a"]}}""")) "nested Variable inside Reference matches bare string"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes "1") (Encoding.UTF8.GetBytes "1.0")) "bare v4 int 1 must not equal bare v4 float 1.0"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes "1.0") (Encoding.UTF8.GetBytes "1e0")) "bare v4 float 1.0 equals 1e0"

                // v4 Reference attributes (constraints/extensions) are preserved, and bare vs tagged List values match
                let refMin1 = Encoding.UTF8.GetBytes """{"Reference":{"fqname":"morphir/SDK:basics#int","attributes":{"constraints":{"minimum":1}}}}"""
                let refMin2 = Encoding.UTF8.GetBytes """{"Reference":{"fqname":"morphir/SDK:basics#int","attributes":{"constraints":{"minimum":2}}}}"""
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") refMin1 refMin1) "attributed Reference matches itself"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") refMin1 refMin2) "attributed References with distinct constraints must differ"
                Expect.isOk (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes "[true]") (Encoding.UTF8.GetBytes """{"List":[true]}""")) "bare v4 list matches tagged List value"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") (Encoding.UTF8.GetBytes "[true,false]") (Encoding.UTF8.GetBytes """{"List":[false,true]}""")) "v4 list preserves element order"

                // Declared node kind disambiguates v4 Value.List `["x"]` vs Value.Tuple `{"Tuple":["x"]}` from Type.Tuple `["x"]`
                let bareArrayX = Encoding.UTF8.GetBytes """["x"]"""
                let taggedTupleX = Encoding.UTF8.GetBytes """{"Tuple":["x"]}"""
                Expect.isError (MckComparators.compareIrSemanticForNode (Some "4") (Some "Value") bareArrayX taggedTupleX) "Value node rejects List vs Tuple mismatch"
                Expect.isOk (MckComparators.compareIrSemanticForNode (Some "4") (Some "Type") bareArrayX taggedTupleX) "Type node accepts shorthand Tuple vs tagged Tuple"
                Expect.isError (MckComparators.compareIrSemantic (Some "4") bareArrayX taggedTupleX) "undeclared node kind must not silently pass ambiguous List/Tuple pair"

                // End-to-end verify honors Meta.Node = "Value" when grading ir-semantic expectations
                withSandbox (fun sb ->
                    let kitDir = Path.Combine(sb.Root, "node-kit")
                    Directory.CreateDirectory kitDir |> ignore
                    File.WriteAllText(Path.Combine(kitDir, "value-node.mck"), MckKitMother.V4IrSemanticNodeCase("val-list-1", "Value", """["x"]"""))

                    let kit =
                        match MckParser.loadAndCheckKit (kitDir, null) with
                        | Ok k -> k
                        | Error e -> failtest $"Kit failed: {e}"

                    let workDir = Path.Combine(sb.Root, "node-work")
                    Directory.CreateDirectory(Path.Combine(workDir, "actual", "val-list-1")) |> ignore
                    File.WriteAllText(Path.Combine(workDir, "actual", "val-list-1", "out.json"), """{"Tuple":["x"]}""")

                    let claims = CapabilityClaimSet([ CapabilityId.Create "ir.codec.v4.json" ], [], None)

                    let target: TargetIdentity =
                        {
                            Kind = TargetKind.LibraryBinding
                            Name = "codec"
                            Path = None
                            Arguments = []
                        }

                    let recItem: ObservationRecord =
                        {
                            CaseId = "val-list-1"
                            Status = ObservationStatus.Ok
                            OutputPath = Some "actual/val-list-1/out.json"
                            OutputDir = None
                            Diagnostics = []
                            Events = []
                            ErrorMessage = None
                        }

                    let obs = ObservationsDocument(kit.KitDigest, target, claims, [ recItem ])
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

                    let badReport: VerificationReport =
                        {
                            Schema = MckContract.ReportSchemaUrl
                            ContractFamilyVersion = MckContract.ContractFamilyVersion
                            KitDigest = "sha256-" + String.replicate 64 "f"
                            Target =
                                {
                                    Kind = TargetKind.LibraryBinding
                                    Name = "t"
                                    Path = None
                                    Arguments = []
                                }
                            Claims = CapabilityClaimSet([ CapabilityId.Create "ir.codec.v4.json" ], [], None)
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

                    MckJsonCodec.writeFileAtomic (badReportPath, MckJsonCodec.serializeReport badReport)
                    let refusedHtml = Path.Combine(sb.Root, "should-not-exist.html")
                    Expect.isError (MckHtmlRenderer.renderToFile (kit, badReportPath, refusedHtml)) "rejects mismatched digest"
                    Expect.isFalse (File.Exists refusedHtml) "does not write output on digest mismatch"

                    // Overwrite refusal against report JSON
                    let goodReportPath = Path.Combine(sb.Root, "good-report.json")
                    let goodReport = { badReport with KitDigest = kit.KitDigest }
                    MckJsonCodec.writeFileAtomic (goodReportPath, MckJsonCodec.serializeReport goodReport)
                    Expect.isError (MckHtmlRenderer.renderToFile (kit, goodReportPath, goodReportPath)) "refuses to overwrite --report"))
        ]
