// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
/// <summary>
/// The release source of morphirup against the published local-toolchains 0.1.0-preview.6 schemas pinned in
/// tests/Fixtures/LocalToolchains: a bundle with finos/morphir release URLs (including Linux x64 and ARM64) and a
/// generation that records the finos/morphir release are valid, and the earlier finos/morphir-dotnet spelling is
/// refused by the schema and by the reader alike.
/// </summary>
module Morphir.Toolchain.Tests.ReleaseSchemaTests

open System
open System.IO
open System.Text.Json
open Expecto
open Json.Schema
open Morphir.Toolchain

let private pins = Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, "..", "Fixtures", "LocalToolchains"))
let private family = Path.Combine(pins, "0.1.0-preview.6")

// The schemas whose $defs the bundle and generation schemas reference, pinned beside them, each after the schemas
// that it references. Nothing is fetched.
let private references =
    [ "extensions/0.1.0-preview.1/claims"; "extensions/0.1.0-preview.1/release"; "toolchains/0.1.0-preview.1/receipt" ]
    |> List.map (fun name -> Path.Combine(pins, "references", $"{name}.schema.json"))

let private schema name =
    let file = Path.Combine(family, $"{name}.schema.json")
    file, lazy (
        let options = BuildOptions(SchemaRegistry = SchemaRegistry(Fetch = fun uri _ -> failwith $"The schema {uri} is not pinned."))
        for reference in references do JsonSchema.FromText(SchemaTests.endAnchored (File.ReadAllText reference), options) |> ignore
        JsonSchema.FromText(SchemaTests.endAnchored (File.ReadAllText file), options))

let private bundleFile, private bundleSchema = schema "bundle"
let private generationFile, private generationSchema = schema "generation"

/// The first failure of <paramref name="bytes"/> against <paramref name="schema"/>, or None when they are valid.
let private failure (schema: Lazy<JsonSchema>) (bytes: byte array) =
    use document = JsonDocument.Parse bytes
    let results = schema.Value.Evaluate(document.RootElement, EvaluationOptions(OutputFormat = OutputFormat.List))
    if results.IsValid then None
    else
        (match results.Details with null -> [] | details -> List.ofSeq details)
        |> List.tryPick (fun detail ->
            match detail.Errors with
            | NonNull errors when not detail.IsValid && errors.Count > 0 -> Some $"{detail.InstanceLocation}: {Seq.head errors.Values}"
            | _ -> None)
        |> Option.orElse (Some "invalid")

let private parsed = function Ok value -> value | Error error -> failtestf "Bad unit input: %A" error

let private bundleFor (platform: string) (repository: string) =
    let ext = if platform.StartsWith("win-", StringComparison.Ordinal) then ".zip" else ".tar.gz"
    let asset role =
        let name =
            match role with
            | "host-candidate" -> $"morphir-host-candidate-{platform}.json"
            | "selection" -> $"morphir-extensions-{platform}.json"
            | _ -> $"{role}-{platform}{ext}"
        Value.Object [
            "name", Value.String name
            "url", Value.String $"{repository}/releases/download/v0.5.0-alpha.7/{name}"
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

let private bundleFrom (repository: string) = bundleFor "win-x64" repository

let private generationFrom (repository: string) =
    let candidate = LocalCandidateTests.preview6Candidate "release-checksum" |> LocalComposedDocument.readReleaseCandidate |> parsed
    let proof = Value.Object [
        "repository", Value.String repository; "tag", Value.String "v0.5.0-alpha.7"
        "bundle", Value.Object [ "path", Value.String "acquisition/bundle.json"; "sha256", Value.String(String('c', 64)) ]
        "checksums", Value.Object [ "path", Value.String "acquisition/SHA256SUMS"; "sha256", Value.String(String('d', 64)) ] ]
    candidate,
    ComposedDocuments.writeManifest ReleaseBundleDocument.family candidate [||]
        [ candidate.FrontendId, [||]; candidate.BackendId, [||] ] [] (LocalCandidateTests.releaseWorkflow candidate) (Some proof)

// Reads the pinned schema files of tests/Fixtures/LocalToolchains, so it is PlatformSpecific (docs/contributing/ci-os-matrix.md).
[<Tests>]
let tests =
    testList "ReleaseSchema" [
        test "the pinned bundle and generation schemas have the bytes of finos/morphir" {
            Expect.equal (Sha256.ofBytes(File.ReadAllBytes bundleFile)).Text "0a056bac4d07ae0322f663ad53186f2a6d9a8888b66dcbf5ced90a308d135902" "PROVENANCE.md"
            Expect.equal (Sha256.ofBytes(File.ReadAllBytes generationFile)).Text "5a6be0b8749ffbbea4d08032a2b662ae8f42f101f9dc975b632952c2c935e4f9" "PROVENANCE.md"
            let digests = references |> List.map (fun file -> (Sha256.ofBytes(File.ReadAllBytes file)).Text)
            Expect.equal digests [
                "9cc87748441e727c766a9a080f3160dbdb1b576e25f14455e199a0f47e07d6ff"
                "e9be40a101ba745689bd7bf769f07ec19f1d19e48703538f0840ff5d4afcdd5a"
                "935a0ccc903dfd6bdff097f3a37262779b19187a1be47a3d254e50eca8909e6a" ] "PROVENANCE.md"
        }
        for platform in [ "win-x64"; "win-arm64"; "osx-arm64"; "linux-x64"; "linux-arm64" ] do
            test $"a {platform} bundle with finos/morphir release URLs is valid and is read" {
                let raw = bundleFor platform ReleaseBundleDocument.repository
                Expect.equal (failure bundleSchema raw) None $"the bundle schema accepts {platform}"
                Expect.isOk (ReleaseBundleDocument.read raw) $"the reader accepts {platform}"
            }
        test "a bundle with finos/morphir-dotnet release URLs is refused by the schema and by the reader" {
            let raw = bundleFrom "https://github.com/finos/morphir-dotnet"
            Expect.isSome (failure bundleSchema raw) "the bundle schema refuses the earlier source"
            Expect.isError (ReleaseBundleDocument.read raw) "the reader refuses the earlier source"
        }
        test "a generation that records the finos/morphir release is valid and is read" {
            let candidate, raw = generationFrom "https://github.com/finos/morphir"
            Expect.equal (failure generationSchema raw) None "the generation schema accepts finos/morphir"
            Expect.isOk (ComposedDocuments.readManifest ReleaseBundleDocument.family candidate raw) "the reader accepts finos/morphir"
        }
        test "a generation that records a finos/morphir-dotnet release is refused by the schema and by the reader" {
            let candidate, raw = generationFrom "https://github.com/finos/morphir-dotnet"
            Expect.isSome (failure generationSchema raw) "the generation schema refuses the earlier source"
            Expect.isError (ComposedDocuments.readManifest ReleaseBundleDocument.family candidate raw) "the reader refuses the earlier source"
        }
    ]
    |> testLabel "PlatformSpecific"
