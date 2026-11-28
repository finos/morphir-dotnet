// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
namespace Morphir.Conformance.MckVNext

open System
open System.Collections.Generic
open System.Globalization
open System.IO
open System.Security.Cryptography
open System.Text
open System.Text.Json
open CsToml
open CsToml.Values

/// <summary>A validated, loaded MCK vNext kit (single file or directory) with its deterministic SHA-256 digest.</summary>
/// <remarks>Constructed solely by <c>MckParser.loadAndCheckKit</c> / <c>MckVNextApi.TryLoadAndCheckKit</c> so callers cannot forge unchecked kits.</remarks>
[<Sealed>]
type LoadedMckKit internal (kitRoot: string, inputPath: string, files: MckFile list, kitDigest: string, vocabulary: CapabilityVocabulary) =
    let allCases = files |> List.collect (fun file -> file.Cases)

    /// <summary>Root directory of the validated kit.</summary>
    member _.KitRoot = kitRoot

    /// <summary>Resolved input path (<c>.mck</c> file or kit directory) passed to the loader.</summary>
    member _.InputPath = inputPath

    /// <summary>Parsed <c>.mck</c> files in deterministic order.</summary>
    member _.Files = files

    /// <summary>Deterministic SHA-256 digest of the validated kit.</summary>
    member _.KitDigest = kitDigest

    /// <summary>Capability vocabulary used to validate the kit.</summary>
    member _.Vocabulary = vocabulary

    /// <summary>All cases across all files in deterministic order.</summary>
    member _.AllCases: MckCase list = allCases

    /// <summary>For C# callers: all cases across all files in deterministic order.</summary>
    member _.AllCasesList: IReadOnlyList<MckCase> =
        List.toArray allCases :> IReadOnlyList<MckCase>

    /// <summary>For C# callers: all parsed files in deterministic order.</summary>
    member _.FilesList: IReadOnlyList<MckFile> =
        List.toArray files :> IReadOnlyList<MckFile>

    override _.ToString() = $"LoadedMckKit({files.Length} files, {allCases.Length} cases, {kitDigest})"

/// <summary>Pure <c>.mck</c> lexer, parser, byte materializer, kit loader, and offline checker.</summary>
[<RequireQualifiedAccess>]
module MckParser =
    let private strictUtf8 = UTF8Encoding(false, true)

    let private diag code path line message : MckDiagnostic =
        {
            Code = code
            Path = path
            Line = line
            Message = message
        }

    /// <summary>Checks whether a case ID is a safe portable single directory segment (no separators, traversal, drive qualifiers, or reserved chars).</summary>
    [<CompiledName("IsSafeCaseId")>]
    let isSafeCaseId (id: string) : bool =
        not (String.IsNullOrWhiteSpace id)
        && id <> "."
        && id <> ".."
        && not (Path.IsPathRooted id)
        && not (id.EndsWith('.') || id.EndsWith(' '))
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

    /// <summary>Validates a relative logical or reference path: slash-separated, no traversal, no backslashes, no leading slash or drive qualifier.</summary>
    let validateRelativePath (raw: string) : Result<string, string> =
        if String.IsNullOrWhiteSpace raw then
            Error "Path cannot be empty."
        elif raw.Contains('\\') then
            Error $"Path '{raw}' must use forward slashes ('/'), not backslashes."
        elif raw.StartsWith('/') || Path.IsPathRooted raw || raw.Contains(':') then
            Error $"Path '{raw}' must be relative without drive qualifiers."
        else
            let segments = raw.Split('/')

            if segments |> Array.exists (fun s -> s = "" || s = "." || s = "..") then
                Error $"Path '{raw}' contains an empty, '.', or '..' segment."
            else
                Ok raw

    /// <summary>Checks whether <paramref name="fullCandidate"/> is strictly contained within <paramref name="fullRoot"/>.</summary>
    let isPathConfined (fullRoot: string) (fullCandidate: string) : bool =
        let normalizedRoot =
            Path.GetFullPath(fullRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + string Path.DirectorySeparatorChar

        let normalizedCandidate = Path.GetFullPath fullCandidate

        let cmp =
            if OperatingSystem.IsWindows() then
                StringComparison.OrdinalIgnoreCase
            else
                StringComparison.Ordinal

        normalizedCandidate.StartsWith(normalizedRoot, cmp)

    /// <summary>Checks that neither <paramref name="fullCandidate"/> nor any existing ancestor up to and including <paramref name="fullRoot"/> escapes via symlink.</summary>
    let checkNoSymlinkEscape (fullRoot: string) (fullCandidate: string) : Result<unit, string> =
        let normalizedRoot = Path.GetFullPath fullRoot
        let cmp =
            if OperatingSystem.IsWindows() then
                StringComparison.OrdinalIgnoreCase
            else
                StringComparison.Ordinal

        let isAtOrInsideRoot (path: string) =
            let full = Path.GetFullPath path
            String.Equals(full, normalizedRoot, cmp) || isPathConfined normalizedRoot full

        let rec walk (current: string) =
            if String.IsNullOrEmpty current || current.Length < normalizedRoot.Length then
                Ok()
            else
                let linkCheck =
                    if File.Exists current then
                        match FileInfo(current).ResolveLinkTarget(returnFinalTarget = true) with
                        | null -> Ok()
                        | resolved when isAtOrInsideRoot resolved.FullName -> Ok()
                        | resolved ->
                            Error $"Path '{current}' resolves via symlink to '{resolved.FullName}' outside '{normalizedRoot}'."
                    elif Directory.Exists current then
                        match DirectoryInfo(current).ResolveLinkTarget(returnFinalTarget = true) with
                        | null -> Ok()
                        | resolved when isAtOrInsideRoot resolved.FullName -> Ok()
                        | resolved ->
                            Error $"Directory '{current}' resolves via symlink to '{resolved.FullName}' outside '{normalizedRoot}'."
                    else
                        Ok()

                match linkCheck with
                | Error msg -> Error msg
                | Ok() ->
                    if String.Equals(current, normalizedRoot, cmp) then
                        Ok()
                    else
                        match Path.GetDirectoryName current with
                        | null -> Ok()
                        | parent -> walk parent

        walk (Path.GetFullPath fullCandidate)

    /// <summary>Resolves a relative reference path under <paramref name="kitRoot"/>, rejecting symlink escapes at any ancestor.</summary>
    let resolveConfinedFile (kitRoot: string) (relativePath: string) : Result<string, string> =
        match validateRelativePath relativePath with
        | Error msg -> Error msg
        | Ok clean ->
            let fullRoot = Path.GetFullPath kitRoot
            let combined = Path.GetFullPath(Path.Combine(fullRoot, clean.Replace('/', Path.DirectorySeparatorChar)))

            if not (isPathConfined fullRoot combined) then
                Error $"Reference path '{relativePath}' escapes kit root '{fullRoot}'."
            elif not (File.Exists combined) then
                Error $"Referenced fixture file '{relativePath}' does not exist under kit root '{fullRoot}'."
            else
                checkNoSymlinkEscape fullRoot combined |> Result.map (fun () -> combined)

    /// <summary>Decodes inline whitespace-separated hex byte pairs.</summary>
    let decodeHexBytes (text: string) : Result<byte array, string> =
        let tokens = text.Split([| ' '; '\t'; '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)
        let bytes = ResizeArray<byte>(tokens.Length)
        let mutable err: string option = None
        let mutable i = 0

        while i < tokens.Length && err.IsNone do
            let token = tokens[i]

            if token.Length % 2 <> 0 then
                err <- Some $"Invalid hex token '{token}': odd number of hex digits."
            else
                let mutable pos = 0

                while pos < token.Length && err.IsNone do
                    let pair = token.Substring(pos, 2)

                    match Byte.TryParse(pair, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) with
                    | true, b -> bytes.Add b
                    | false, _ -> err <- Some $"Invalid hex byte '{pair}' in token '{token}'."

                    pos <- pos + 2

            i <- i + 1

        match err with
        | Some msg -> Error msg
        | None -> Ok(bytes.ToArray())

    /// <summary>Materializes a <see cref="PayloadBlock"/> to exact raw bytes.</summary>
    let materializePayloadBytes (kitRoot: string) (block: PayloadBlock) : Result<byte array, string> =
        match block.Source with
        | PayloadSource.ExternalRef rel ->
            resolveConfinedFile kitRoot rel |> Result.map File.ReadAllBytes
        | PayloadSource.Inline text ->
            match block.Encoding with
            | PayloadEncoding.Hex -> decodeHexBytes text
            | PayloadEncoding.Utf8 -> Ok(Encoding.UTF8.GetBytes text)

    let private trimBlankLines (lines: string list) : string list =
        let isBlank (s: string) = String.IsNullOrWhiteSpace s

        lines
        |> List.skipWhile isBlank
        |> List.rev
        |> List.skipWhile isBlank
        |> List.rev

    let rec private writeTomlNodeAsJson (writer: Utf8JsonWriter) (node: TomlDocumentNode) =
        if
            node.HasNodeOnly
            || node.IsTableHeader
            || node.ValueType = TomlValueType.Empty
            || node.ValueType = TomlValueType.Table
            || node.ValueType = TomlValueType.InlineTable
        then
            writer.WriteStartObject()
            let mutable en = node.GetEnumerator()

            while en.MoveNext() do
                let entry = en.Current
                writer.WritePropertyName(entry.Key.GetString())
                writeTomlNodeAsJson writer entry.Value

            writer.WriteEndObject()
        else
            match node.ValueType with
            | TomlValueType.String -> writer.WriteStringValue(node.GetString())
            | TomlValueType.Integer -> writer.WriteNumberValue(node.GetInt64())
            | TomlValueType.Float -> writer.WriteNumberValue(node.GetDouble())
            | TomlValueType.Boolean -> writer.WriteBooleanValue(node.GetBool())
            | TomlValueType.Array ->
                writer.WriteStartArray()
                let count = node.GetArray().Count

                for i in 0 .. count - 1 do
                    writeTomlNodeAsJson writer node[i]

                writer.WriteEndArray()
            | _ -> writer.WriteStringValue(node.GetString())

    let private tomlNodeToString (node: TomlDocumentNode) : string =
        match node.ValueType with
        | TomlValueType.String -> node.GetString()
        | TomlValueType.Integer -> node.GetInt64().ToString(CultureInfo.InvariantCulture)
        | TomlValueType.Float -> node.GetDouble().ToString("R", CultureInfo.InvariantCulture)
        | TomlValueType.Boolean -> if node.GetBool() then "true" else "false"
        | _ ->
            use ms = new MemoryStream()
            use writer = new Utf8JsonWriter(ms)
            writeTomlNodeAsJson writer node
            writer.Flush()
            Encoding.UTF8.GetString(ms.ToArray())

    let private tomlRootToJson (root: TomlDocumentNode) : string =
        use ms = new MemoryStream()
        use writer = new Utf8JsonWriter(ms)
        writeTomlNodeAsJson writer root
        writer.Flush()
        Encoding.UTF8.GetString(ms.ToArray())

    let private parseTomlMeta (filePath: string) (startLine: int) (lines: string list) : Result<CaseMeta, MckDiagnostic list> =
        let trimmed = trimBlankLines lines

        if List.isEmpty trimmed then
            Ok CaseMeta.Empty
        else
            let body = String.Join("\n", trimmed)

            try
                let doc = CsTomlSerializer.Deserialize<TomlDocument>(ReadOnlySpan(Encoding.UTF8.GetBytes body), null)
                let root = doc.RootNode
                let errors = ResizeArray<MckDiagnostic>()
                let mutable requires: CapabilityId list = []
                let mutable operation: string option = None
                let mutable driver: string option = None
                let mutable nodeKind: string option = None
                let mutable irVersion: string option = None
                let parameters = ResizeArray<MetaEntry>()

                let readStringProp key (valueNode: TomlDocumentNode) =
                    if valueNode.ValueType = TomlValueType.String then
                        Some(valueNode.GetString())
                    else
                        errors.Add(diag "mck.invalid_meta" filePath startLine $"TOML key '{key}' must be a string.")
                        None

                let mutable en = root.GetEnumerator()

                while en.MoveNext() do
                    let key = en.Current.Key.GetString()
                    let value = en.Current.Value

                    match key with
                    | "requires" ->
                        if value.ValueType <> TomlValueType.Array then
                            errors.Add(diag "mck.invalid_meta" filePath startLine "TOML key 'requires' must be an array of capability strings.")
                        else
                            let count = value.GetArray().Count
                            let caps = ResizeArray<CapabilityId>()

                            for i in 0 .. count - 1 do
                                let item = value[i]

                                if item.ValueType <> TomlValueType.String then
                                    errors.Add(diag "mck.invalid_meta" filePath startLine "Each entry in 'requires' must be a string.")
                                else
                                    match CapabilityId.Parse(item.GetString()) with
                                    | Ok id -> caps.Add id
                                    | Error msg -> errors.Add(diag "mck.invalid_capability" filePath startLine msg)

                            requires <- List.ofSeq caps
                    | "op" -> operation <- readStringProp "op" value
                    | "driver" -> driver <- readStringProp "driver" value
                    | "node" -> nodeKind <- readStringProp "node" value
                    | "irVersion" -> irVersion <- readStringProp "irVersion" value
                    | other ->
                        parameters.Add
                            {
                                Key = other
                                Value = tomlNodeToString value
                            }

                if errors.Count > 0 then
                    Error(List.ofSeq errors)
                else
                    Ok
                        {
                            Requires = requires
                            Operation = operation
                            Driver = driver
                            Node = nodeKind
                            IrVersion = irVersion
                            Parameters = List.ofSeq parameters
                            RawTomlJson = Some(tomlRootToJson root)
                        }
            with ex ->
                Error [ diag "mck.invalid_toml" filePath startLine $"Invalid TOML block: {ex.Message}" ]

    let private mergeJsonObjects (baseJson: string option) (overrideJson: string option) : string option =
        match baseJson, overrideJson with
        | None, None -> None
        | Some b, None -> Some b
        | None, Some o -> Some o
        | Some b, Some o ->
            use bDoc = JsonDocument.Parse b
            use oDoc = JsonDocument.Parse o
            let merged = Dictionary<string, JsonElement>(StringComparer.Ordinal)

            for prop in bDoc.RootElement.EnumerateObject() do
                merged[prop.Name] <- prop.Value

            for prop in oDoc.RootElement.EnumerateObject() do
                merged[prop.Name] <- prop.Value

            use ms = new MemoryStream()
            use writer = new Utf8JsonWriter(ms)
            writer.WriteStartObject()

            for kv in merged do
                writer.WritePropertyName kv.Key
                kv.Value.WriteTo writer

            writer.WriteEndObject()
            writer.Flush()
            Some(Encoding.UTF8.GetString(ms.ToArray()))

    let private mergeMeta (defaults: CaseMeta) (caseMeta: CaseMeta) : CaseMeta =
        let paramMap = Dictionary<string, string>(StringComparer.Ordinal)
        let paramOrder = ResizeArray<string>()

        for entry in defaults.Parameters do
            if not (paramMap.ContainsKey entry.Key) then
                paramOrder.Add entry.Key

            paramMap[entry.Key] <- entry.Value

        for entry in caseMeta.Parameters do
            if not (paramMap.ContainsKey entry.Key) then
                paramOrder.Add entry.Key

            paramMap[entry.Key] <- entry.Value

        {
            Requires = if List.isEmpty caseMeta.Requires then defaults.Requires else caseMeta.Requires
            Operation = caseMeta.Operation |> Option.orElse defaults.Operation
            Driver = caseMeta.Driver |> Option.orElse defaults.Driver
            Node = caseMeta.Node |> Option.orElse defaults.Node
            IrVersion = caseMeta.IrVersion |> Option.orElse defaults.IrVersion
            Parameters = [ for k in paramOrder -> { Key = k; Value = paramMap[k] } ]
            RawTomlJson = mergeJsonObjects defaults.RawTomlJson caseMeta.RawTomlJson
        }

    type private ParsedPayloadHeader =
        {
            LogicalPath: string
            Encoding: PayloadEncoding
            HasExplicitEncoding: bool
            RefPath: string option
            LineEnding: LineEnding
            HasExplicitEol: bool
            NoEofNewline: bool
            CustomEnd: string option
            Compare: CompareMode option
        }

    let private splitArgs (text: string) : string list =
        text.Split([| ' '; '\t' |], StringSplitOptions.RemoveEmptyEntries) |> Array.toList

    let private parsePayloadHeader
        (filePath: string)
        (lineNo: int)
        (isExpect: bool)
        (rest: string)
        : Result<ParsedPayloadHeader, MckDiagnostic> =
        let tokens = splitArgs rest

        match tokens with
        | [] ->
            let name = if isExpect then "#!expect" else "#!in"
            Error(diag "mck.missing_path" filePath lineNo $"{name} requires a logical relative path.")
        | pathToken :: modifierTokens ->
            match validateRelativePath pathToken with
            | Error msg -> Error(diag "mck.invalid_path" filePath lineNo msg)
            | Ok cleanPath ->
                let rec loop
                    (acc: ParsedPayloadHeader)
                    (remaining: string list)
                    : Result<ParsedPayloadHeader, MckDiagnostic> =
                    match remaining with
                    | [] -> Ok acc
                    | "--encoding" :: value :: tail ->
                        match value with
                        | "utf-8" ->
                            loop
                                { acc with
                                    Encoding = PayloadEncoding.Utf8
                                    HasExplicitEncoding = true
                                }
                                tail
                        | "hex" ->
                            loop
                                { acc with
                                    Encoding = PayloadEncoding.Hex
                                    HasExplicitEncoding = true
                                }
                                tail
                        | other ->
                            Error(
                                diag
                                    "mck.invalid_modifier"
                                    filePath
                                    lineNo
                                    $"Invalid --encoding value '{other}'. Expected 'utf-8' or 'hex'."
                            )
                    | "--encoding" :: [] ->
                        Error(diag "mck.invalid_modifier" filePath lineNo "--encoding requires a value ('utf-8' or 'hex').")
                    | "--ref" :: value :: tail ->
                        match validateRelativePath value with
                        | Error msg -> Error(diag "mck.path_confinement" filePath lineNo msg)
                        | Ok cleanRef -> loop { acc with RefPath = Some cleanRef } tail
                    | "--ref" :: [] ->
                        Error(diag "mck.invalid_modifier" filePath lineNo "--ref requires a relative path.")
                    | "--eol" :: value :: tail ->
                        match value with
                        | "lf" ->
                            loop
                                { acc with
                                    LineEnding = LineEnding.Lf
                                    HasExplicitEol = true
                                }
                                tail
                        | "crlf" ->
                            loop
                                { acc with
                                    LineEnding = LineEnding.Crlf
                                    HasExplicitEol = true
                                }
                                tail
                        | other ->
                            Error(
                                diag
                                    "mck.invalid_modifier"
                                    filePath
                                    lineNo
                                    $"Invalid --eol value '{other}'. Expected 'lf' or 'crlf'."
                            )
                    | "--eol" :: [] ->
                        Error(diag "mck.invalid_modifier" filePath lineNo "--eol requires a value ('lf' or 'crlf').")
                    | "--no-eof-newline" :: tail -> loop { acc with NoEofNewline = true } tail
                    | "--end" :: marker :: tail ->
                        if String.IsNullOrWhiteSpace marker then
                            Error(diag "mck.invalid_modifier" filePath lineNo "--end requires a non-empty marker.")
                        else
                            loop { acc with CustomEnd = Some marker } tail
                    | "--end" :: [] ->
                        Error(diag "mck.invalid_modifier" filePath lineNo "--end requires a terminator marker.")
                    | "--compare" :: value :: tail ->
                        if not isExpect then
                            Error(diag "mck.invalid_modifier" filePath lineNo "--compare is valid on #!expect only.")
                        else
                            match CompareMode.Parse value with
                            | Ok mode -> loop { acc with Compare = Some mode } tail
                            | Error msg -> Error(diag "mck.invalid_modifier" filePath lineNo msg)
                    | "--compare" :: [] ->
                        Error(diag "mck.invalid_modifier" filePath lineNo "--compare requires a comparator name.")
                    | unknown :: _ ->
                        Error(diag "mck.invalid_modifier" filePath lineNo $"Unknown payload modifier '{unknown}'.")

                let initial =
                    {
                        LogicalPath = cleanPath
                        Encoding = PayloadEncoding.Utf8
                        HasExplicitEncoding = false
                        RefPath = None
                        LineEnding = LineEnding.Lf
                        HasExplicitEol = false
                        NoEofNewline = false
                        CustomEnd = None
                        Compare = if isExpect then Some CompareMode.Exact else None
                    }

                loop initial modifierTokens
                |> Result.bind (fun header ->
                    if (header.Encoding = PayloadEncoding.Hex || header.RefPath.IsSome) && header.HasExplicitEol then
                        Error(
                            diag
                                "mck.invalid_modifier"
                                filePath
                                lineNo
                                "--eol cannot be combined with --encoding hex or --ref."
                        )
                    elif (header.Encoding = PayloadEncoding.Hex || header.RefPath.IsSome) && header.NoEofNewline then
                        Error(
                            diag
                                "mck.invalid_modifier"
                                filePath
                                lineNo
                                "--no-eof-newline cannot be combined with --encoding hex or --ref."
                        )
                    elif header.RefPath.IsSome && header.Encoding = PayloadEncoding.Hex then
                        Error(
                            diag
                                "mck.invalid_modifier"
                                filePath
                                lineNo
                                "--ref cannot be combined with --encoding hex."
                        )
                    else
                        Ok header)

    type private ActiveBlock =
        | NoBlock
        | AfterEnd
        | DefaultsBlock of startLine: int * lines: ResizeArray<string>
        | FileMarkdownBlock of startLine: int * customEnd: string option * lines: ResizeArray<string>
        | CaseProseBlock of startLine: int * lines: ResizeArray<string>
        | CaseMarkdownBlock of startLine: int * customEnd: string option * lines: ResizeArray<string>
        | CaseMetaBlock of startLine: int * lines: ResizeArray<string>
        | CaseScriptBlock of startLine: int * customEnd: string option * lines: ResizeArray<string>
        | PayloadInBlock of startLine: int * header: ParsedPayloadHeader * lines: ResizeArray<string>
        | PayloadExpectBlock of startLine: int * header: ParsedPayloadHeader * lines: ResizeArray<string>

    type private MutableCase =
        {
            Id: string
            Title: string
            Line: int
            Descriptions: ResizeArray<string>
            MetaBlocks: ResizeArray<CaseMeta>
            Inputs: ResizeArray<PayloadBlock>
            Expectations: ResizeArray<PayloadBlock>
            InputPaths: HashSet<string>
            ExpectPaths: HashSet<string>
            mutable InlineScript: string option
        }

    let private parseOptionalCustomEnd (filePath: string) (lineNo: int) (directive: string) (rest: string) : Result<string option, MckDiagnostic> =
        match splitArgs rest with
        | [] -> Ok None
        | [ "--end"; marker ] when not (String.IsNullOrWhiteSpace marker) -> Ok(Some marker)
        | _ -> Error(diag "mck.invalid_modifier" filePath lineNo $"Unsupported arguments on {directive}: '{rest.Trim()}'.")

    let private recognizeDirective (filePath: string) (lineNo: int) (line: string) : Choice<DirectiveKind * string, MckDiagnostic, unit> =
        if not (line.StartsWith("#!", StringComparison.Ordinal)) then
            Choice3Of3()
        elif line.StartsWith("#!/", StringComparison.Ordinal) then
            // Unix shebang passes through verbatim
            Choice3Of3()
        else
            let afterPrefix = line.Substring 2
            let sepIdx = afterPrefix.IndexOfAny([| ' '; '\t' |])

            let keyword, rest =
                if sepIdx < 0 then
                    afterPrefix, ""
                else
                    afterPrefix.Substring(0, sepIdx), afterPrefix.Substring(sepIdx + 1)

            match keyword with
            | "defaults" -> Choice1Of3(DirectiveKind.Defaults, rest)
            | "case" -> Choice1Of3(DirectiveKind.Case, rest)
            | "markdown" -> Choice1Of3(DirectiveKind.Markdown, rest)
            | "meta" -> Choice1Of3(DirectiveKind.Meta, rest)
            | "in" -> Choice1Of3(DirectiveKind.In, rest)
            | "expect" -> Choice1Of3(DirectiveKind.Expect, rest)
            | "script" -> Choice1Of3(DirectiveKind.Script, rest)
            | "end" -> Choice1Of3(DirectiveKind.End, rest)
            | unknown ->
                Choice2Of3(
                    diag
                        "mck.unknown_directive"
                        filePath
                        lineNo
                        $"Unknown directive '#!{unknown}'. Allowed directives: defaults, case, markdown, meta, in, expect, script, end."
                )

    /// <summary>Parses a single <c>.mck</c> file from raw UTF-8 bytes without performing disk I/O.</summary>
    [<CompiledName("ParseBytes")>]
    let parseBytes (filePath: string) (bytes: byte array) : Result<MckFile, MckDiagnostic list> =
        if bytes.Length >= 3 && bytes[0] = 0xEFuy && bytes[1] = 0xBBuy && bytes[2] = 0xBFuy then
            Error [ diag "mck.utf8_bom" filePath 1 "A .mck file must be valid UTF-8 without a byte-order mark (BOM)." ]
        else
            let decoded =
                try
                    Ok(strictUtf8.GetString bytes)
                with :? DecoderFallbackException as ex ->
                    Error [ diag "mck.invalid_utf8" filePath 1 $"File is not valid UTF-8: {ex.Message}" ]

            match decoded with
            | Error errs -> Error errs
            | Ok text ->
                // Normalize CRLF -> LF for line splitting (inline payloads use --eol to choose output line endings).
                let normalized = text.Replace("\r\n", "\n")

                let lines =
                    if normalized.Length = 0 then
                        [||]
                    else
                        let split = normalized.Split('\n')

                        if split.Length > 0 && split[split.Length - 1] = "" && normalized.EndsWith('\n') then
                            split[0 .. split.Length - 2]
                        else
                            split

                let errors = ResizeArray<MckDiagnostic>()
                let fileDescriptions = ResizeArray<string>()
                let mutable fileDefaults: CaseMeta option = None
                let cases = ResizeArray<MutableCase>()
                let mutable currentCase: MutableCase option = None
                let mutable activeBlock = NoBlock

                let finalizePayloadBlock (isExpect: bool) (startLine: int) (header: ParsedPayloadHeader) (bodyLines: ResizeArray<string>) =
                    match currentCase with
                    | None ->
                        let name = if isExpect then "#!expect" else "#!in"
                        errors.Add(diag "mck.directive_outside_case" filePath startLine $"{name} must appear inside a #!case block.")
                    | Some c ->
                        let seenSet = if isExpect then c.ExpectPaths else c.InputPaths

                        if not (seenSet.Add header.LogicalPath) then
                            let kindName = if isExpect then "expectation" else "input"
                            errors.Add(diag "mck.duplicate_path" filePath startLine $"Duplicate {kindName} path '{header.LogicalPath}' in case '{c.Id}'.")
                        else
                            match header.RefPath with
                            | Some refPath ->
                                let hasInline = bodyLines |> Seq.exists (fun l -> not (String.IsNullOrWhiteSpace l))

                                if hasInline then
                                    errors.Add(
                                        diag
                                            "mck.ref_with_inline_body"
                                            filePath
                                            startLine
                                            $"Payload '{header.LogicalPath}' cannot combine --ref '{refPath}' with inline content."
                                    )
                                else
                                    let block: PayloadBlock =
                                        {
                                            Path = header.LogicalPath
                                            Source = PayloadSource.ExternalRef refPath
                                            Encoding = header.Encoding
                                            LineEnding = header.LineEnding
                                            NoEofNewline = header.NoEofNewline
                                            Compare = header.Compare
                                            Line = startLine
                                        }

                                    if isExpect then c.Expectations.Add block else c.Inputs.Add block
                            | None ->
                                let rawLines = List.ofSeq bodyLines

                                match header.Encoding with
                                | PayloadEncoding.Hex ->
                                    let hexBody = String.Join("\n", rawLines)

                                    match decodeHexBytes hexBody with
                                    | Error msg -> errors.Add(diag "mck.invalid_hex" filePath startLine msg)
                                    | Ok _ ->
                                        let block: PayloadBlock =
                                            {
                                                Path = header.LogicalPath
                                                Source = PayloadSource.Inline hexBody
                                                Encoding = PayloadEncoding.Hex
                                                LineEnding = header.LineEnding
                                                NoEofNewline = header.NoEofNewline
                                                Compare = header.Compare
                                                Line = startLine
                                            }

                                        if isExpect then c.Expectations.Add block else c.Inputs.Add block
                                | PayloadEncoding.Utf8 ->
                                    let eol =
                                        match header.LineEnding with
                                        | LineEnding.Lf -> "\n"
                                        | LineEnding.Crlf -> "\r\n"

                                    let content =
                                        if List.isEmpty rawLines then
                                            ""
                                        else
                                            let joined = String.Join(eol, rawLines)
                                            if header.NoEofNewline then joined else joined + eol

                                    let block: PayloadBlock =
                                        {
                                            Path = header.LogicalPath
                                            Source = PayloadSource.Inline content
                                            Encoding = PayloadEncoding.Utf8
                                            LineEnding = header.LineEnding
                                            NoEofNewline = header.NoEofNewline
                                            Compare = header.Compare
                                            Line = startLine
                                        }

                                    if isExpect then c.Expectations.Add block else c.Inputs.Add block

                let closeActiveBlock (atEof: bool) =
                    match activeBlock with
                    | NoBlock
                    | AfterEnd -> ()
                    | DefaultsBlock(startLine, bodyLines) ->
                        match parseTomlMeta filePath startLine (List.ofSeq bodyLines) with
                        | Ok meta ->
                            fileDefaults <-
                                match fileDefaults with
                                | None -> Some meta
                                | Some prev -> Some(mergeMeta prev meta)
                        | Error errs -> errors.AddRange errs
                    | FileMarkdownBlock(startLine, customEnd, bodyLines) ->
                        if atEof && customEnd.IsSome then
                            errors.Add(
                                diag
                                    "mck.unclosed_block"
                                    filePath
                                    startLine
                                    $"Unclosed #!markdown block: missing custom terminator '{customEnd.Value}' before EOF."
                            )
                        else
                            let trimmed = trimBlankLines (List.ofSeq bodyLines)

                            if not (List.isEmpty trimmed) then
                                fileDescriptions.Add(String.Join("\n", trimmed))
                    | CaseProseBlock(_, bodyLines) ->
                        match currentCase with
                        | None -> ()
                        | Some c ->
                            let trimmed = trimBlankLines (List.ofSeq bodyLines)

                            if not (List.isEmpty trimmed) then
                                c.Descriptions.Add(String.Join("\n", trimmed))
                    | CaseMarkdownBlock(startLine, customEnd, bodyLines) ->
                        if atEof && customEnd.IsSome then
                            errors.Add(
                                diag
                                    "mck.unclosed_block"
                                    filePath
                                    startLine
                                    $"Unclosed #!markdown block: missing custom terminator '{customEnd.Value}' before EOF."
                            )
                        else
                            match currentCase with
                            | None -> ()
                            | Some c ->
                                let trimmed = trimBlankLines (List.ofSeq bodyLines)

                                if not (List.isEmpty trimmed) then
                                    c.Descriptions.Add(String.Join("\n", trimmed))
                    | CaseMetaBlock(startLine, bodyLines) ->
                        match currentCase with
                        | None ->
                            errors.Add(diag "mck.directive_outside_case" filePath startLine "#!meta must appear inside a #!case block.")
                        | Some c ->
                            match parseTomlMeta filePath startLine (List.ofSeq bodyLines) with
                            | Ok meta -> c.MetaBlocks.Add meta
                            | Error errs -> errors.AddRange errs
                    | CaseScriptBlock(startLine, customEnd, bodyLines) ->
                        if atEof && customEnd.IsSome then
                            errors.Add(
                                diag
                                    "mck.unclosed_block"
                                    filePath
                                    startLine
                                    $"Unclosed #!script block: missing custom terminator '{customEnd.Value}' before EOF."
                            )
                        else
                            match currentCase with
                            | None ->
                                errors.Add(diag "mck.directive_outside_case" filePath startLine "#!script must appear inside a #!case block.")
                            | Some c ->
                                let trimmed = trimBlankLines (List.ofSeq bodyLines)

                                if not (List.isEmpty trimmed) then
                                    c.InlineScript <- Some(String.Join("\n", trimmed))
                    | PayloadInBlock(startLine, header, bodyLines) ->
                        if atEof && header.CustomEnd.IsSome then
                            errors.Add(
                                diag
                                    "mck.unclosed_block"
                                    filePath
                                    startLine
                                    $"Unclosed #!in '{header.LogicalPath}' block: missing custom terminator '{header.CustomEnd.Value}' before EOF."
                            )
                        else
                            finalizePayloadBlock false startLine header bodyLines
                    | PayloadExpectBlock(startLine, header, bodyLines) ->
                        if atEof && header.CustomEnd.IsSome then
                            errors.Add(
                                diag
                                    "mck.unclosed_block"
                                    filePath
                                    startLine
                                    $"Unclosed #!expect '{header.LogicalPath}' block: missing custom terminator '{header.CustomEnd.Value}' before EOF."
                            )
                        else
                            finalizePayloadBlock true startLine header bodyLines

                    activeBlock <- NoBlock

                let activeCustomEnd () =
                    match activeBlock with
                    | FileMarkdownBlock(_, customEnd, _)
                    | CaseMarkdownBlock(_, customEnd, _)
                    | CaseScriptBlock(_, customEnd, _) -> customEnd
                    | PayloadInBlock(_, header, _)
                    | PayloadExpectBlock(_, header, _) -> header.CustomEnd
                    | _ -> None

                let appendLine (lineNo: int) (line: string) =
                    match activeBlock with
                    | NoBlock ->
                        if not (String.IsNullOrWhiteSpace line) then
                            errors.Add(diag "mck.stray_text" filePath lineNo $"Unexpected non-blank text outside any directive block: '{line}'.")
                    | AfterEnd ->
                        if not (String.IsNullOrWhiteSpace line) then
                            errors.Add(diag "mck.stray_text" filePath lineNo $"Unexpected non-blank text after #!end before next directive: '{line}'.")
                    | DefaultsBlock(_, bodyLines)
                    | FileMarkdownBlock(_, _, bodyLines)
                    | CaseProseBlock(_, bodyLines)
                    | CaseMarkdownBlock(_, _, bodyLines)
                    | CaseMetaBlock(_, bodyLines)
                    | CaseScriptBlock(_, _, bodyLines)
                    | PayloadInBlock(_, _, bodyLines)
                    | PayloadExpectBlock(_, _, bodyLines) -> bodyLines.Add line

                for idx in 0 .. lines.Length - 1 do
                    let lineNo = idx + 1
                    let line = lines[idx]

                    match activeCustomEnd () with
                    | Some marker ->
                        if line = marker then
                            closeActiveBlock false
                            activeBlock <- AfterEnd
                        else
                            appendLine lineNo line
                    | None ->
                        match recognizeDirective filePath lineNo line with
                        | Choice3Of3() -> appendLine lineNo line
                        | Choice2Of3 errDiag -> errors.Add errDiag
                        | Choice1Of3(kind, rest) ->
                            closeActiveBlock false

                            match kind with
                            | DirectiveKind.End ->
                                if not (String.IsNullOrWhiteSpace rest) then
                                    errors.Add(diag "mck.invalid_modifier" filePath lineNo "#!end does not accept arguments.")

                                activeBlock <- AfterEnd
                            | DirectiveKind.Defaults ->
                                if currentCase.IsSome then
                                    errors.Add(diag "mck.defaults_after_case" filePath lineNo "#!defaults must appear before #!case blocks.")
                                elif not (String.IsNullOrWhiteSpace rest) then
                                    errors.Add(diag "mck.invalid_modifier" filePath lineNo "#!defaults does not accept arguments.")
                                else
                                    activeBlock <- DefaultsBlock(lineNo, ResizeArray())
                            | DirectiveKind.Markdown ->
                                match parseOptionalCustomEnd filePath lineNo "#!markdown" rest with
                                | Error d -> errors.Add d
                                | Ok customEnd ->
                                    match currentCase with
                                    | None -> activeBlock <- FileMarkdownBlock(lineNo, customEnd, ResizeArray())
                                    | Some _ -> activeBlock <- CaseMarkdownBlock(lineNo, customEnd, ResizeArray())
                            | DirectiveKind.Case ->
                                let trimmedRest = rest.Trim()

                                if String.IsNullOrEmpty trimmedRest then
                                    errors.Add(diag "mck.missing_case_id" filePath lineNo "#!case requires a case ID.")
                                else
                                    let sep = trimmedRest.IndexOfAny([| ' '; '\t' |])

                                    let caseId, title =
                                        if sep < 0 then
                                            trimmedRest, ""
                                        else
                                            trimmedRest.Substring(0, sep), trimmedRest.Substring(sep + 1).Trim()

                                    let mc: MutableCase =
                                        {
                                            Id = caseId
                                            Title = title
                                            Line = lineNo
                                            Descriptions = ResizeArray()
                                            MetaBlocks = ResizeArray()
                                            Inputs = ResizeArray()
                                            Expectations = ResizeArray()
                                            InputPaths = HashSet<string>(StringComparer.OrdinalIgnoreCase)
                                            ExpectPaths = HashSet<string>(StringComparer.OrdinalIgnoreCase)
                                            InlineScript = None
                                        }

                                    cases.Add mc
                                    currentCase <- Some mc
                                    activeBlock <- CaseProseBlock(lineNo, ResizeArray())
                            | DirectiveKind.Meta ->
                                if currentCase.IsNone then
                                    errors.Add(diag "mck.directive_outside_case" filePath lineNo "#!meta must appear inside a #!case block.")
                                elif not (String.IsNullOrWhiteSpace rest) then
                                    errors.Add(diag "mck.invalid_modifier" filePath lineNo "#!meta does not accept arguments.")
                                else
                                    activeBlock <- CaseMetaBlock(lineNo, ResizeArray())
                            | DirectiveKind.Script ->
                                if currentCase.IsNone then
                                    errors.Add(diag "mck.directive_outside_case" filePath lineNo "#!script must appear inside a #!case block.")
                                else
                                    match parseOptionalCustomEnd filePath lineNo "#!script" rest with
                                    | Error d -> errors.Add d
                                    | Ok customEnd -> activeBlock <- CaseScriptBlock(lineNo, customEnd, ResizeArray())
                            | DirectiveKind.In ->
                                if currentCase.IsNone then
                                    errors.Add(diag "mck.directive_outside_case" filePath lineNo "#!in must appear inside a #!case block.")
                                else
                                    match parsePayloadHeader filePath lineNo false rest with
                                    | Error d -> errors.Add d
                                    | Ok header -> activeBlock <- PayloadInBlock(lineNo, header, ResizeArray())
                            | DirectiveKind.Expect ->
                                if currentCase.IsNone then
                                    errors.Add(diag "mck.directive_outside_case" filePath lineNo "#!expect must appear inside a #!case block.")
                                else
                                    match parsePayloadHeader filePath lineNo true rest with
                                    | Error d -> errors.Add d
                                    | Ok header -> activeBlock <- PayloadExpectBlock(lineNo, header, ResizeArray())

                closeActiveBlock true

                if errors.Count > 0 then
                    Error(List.ofSeq errors)
                else
                    let defaults = fileDefaults |> Option.defaultValue CaseMeta.Empty

                    let builtCases =
                        cases
                        |> Seq.map (fun mc ->
                            let combinedMeta =
                                mc.MetaBlocks
                                |> Seq.fold mergeMeta defaults

                            let description =
                                if mc.Descriptions.Count = 0 then
                                    None
                                else
                                    Some(String.Join("\n\n", mc.Descriptions))

                            {
                                Id = mc.Id
                                Title = mc.Title
                                Description = description
                                Meta = combinedMeta
                                Inputs = List.ofSeq mc.Inputs
                                Expectations = List.ofSeq mc.Expectations
                                InlineScript = mc.InlineScript
                                SourceFile = filePath
                                Line = mc.Line
                            })
                        |> Seq.toList

                    let fileDesc =
                        if fileDescriptions.Count = 0 then
                            None
                        else
                            Some(String.Join("\n\n", fileDescriptions))

                    Ok
                        {
                            Path = filePath
                            Description = fileDesc
                            Defaults = fileDefaults
                            Cases = builtCases
                        }

    /// <summary>Resolves a driver script path relative to the case's <c>.mck</c> file directory (or kit root).</summary>
    [<CompiledName("TryResolveDriverPath")>]
    let tryResolveDriverPath (kitRoot: string) (caseSourceRelPath: string) (driverRef: string) : string option =
        let fileFull = Path.GetFullPath(Path.Combine(kitRoot, caseSourceRelPath.Replace('/', Path.DirectorySeparatorChar)))
        let fileDir = Path.GetDirectoryName fileFull

        let candidateFromFile =
            match fileDir with
            | null -> None
            | dir ->
                let p = Path.GetFullPath(Path.Combine(dir, driverRef.Replace('/', Path.DirectorySeparatorChar)))
                if File.Exists p then Some p else None

        match candidateFromFile with
        | Some p -> Some p
        | None ->
            let candidateFromRoot = Path.GetFullPath(Path.Combine(kitRoot, driverRef.Replace('/', Path.DirectorySeparatorChar)))
            if File.Exists candidateFromRoot then Some candidateFromRoot else None

    /// <summary>Computes the deterministic SHA-256 digest of a kit (<c>sha256-&lt;64 hex&gt;</c>).</summary>
    let computeKitDigest (kitRoot: string) (mckFiles: (string * byte array) list) (parsedFiles: MckFile list) : string =
        let items = Dictionary<string, byte array>(StringComparer.Ordinal)

        for relPath, bytes in mckFiles do
            items[$"mck:{relPath}"] <- bytes

        // Include all referenced --ref fixtures
        for file in parsedFiles do
            for c in file.Cases do
                for block in List.append c.Inputs c.Expectations do
                    match block.Source with
                    | PayloadSource.ExternalRef rel ->
                        match resolveConfinedFile kitRoot rel with
                        | Ok fullPath ->
                            let key = $"ref:{rel}"

                            if not (items.ContainsKey key) then
                                items[key] <- File.ReadAllBytes fullPath
                        | Error _ -> ()
                    | PayloadSource.Inline _ -> ()

                match c.Meta.Driver with
                | Some driverRef ->
                    match tryResolveDriverPath kitRoot file.Path driverRef with
                    | Some fullDriverPath ->
                        let relKey =
                            Path.GetRelativePath(kitRoot, fullDriverPath).Replace('\\', '/')

                        let key = $"driver:{relKey}"

                        if not (items.ContainsKey key) then
                            items[key] <- File.ReadAllBytes fullDriverPath
                    | None -> ()
                | None -> ()

        // Also include any drivers/*.js located inside kitRoot
        let driversDir = Path.Combine(kitRoot, "drivers")

        if Directory.Exists driversDir then
            for jsFile in Directory.GetFiles(driversDir, "*.js", SearchOption.AllDirectories) do
                let rel = Path.GetRelativePath(kitRoot, jsFile).Replace('\\', '/')
                let key = $"driver:{rel}"

                if not (items.ContainsKey key) then
                    items[key] <- File.ReadAllBytes jsFile

        use sha = IncrementalHash.CreateHash HashAlgorithmName.SHA256
        let sortedKeys = items.Keys |> Seq.sortWith (fun a b -> StringComparer.Ordinal.Compare(a, b))

        for key in sortedKeys do
            let keyBytes = Encoding.UTF8.GetBytes(key + "\n")
            let content = items[key]
            let lenBytes = Encoding.UTF8.GetBytes($"{content.Length.ToString(CultureInfo.InvariantCulture)}\n")
            sha.AppendData keyBytes
            sha.AppendData lenBytes
            sha.AppendData content
            sha.AppendData [| 0x0Auy |]

        "sha256-" + Convert.ToHexStringLower(sha.GetHashAndReset())

    /// <summary>Loads and validates a <c>.mck</c> file or kit directory offline.</summary>
    [<CompiledName("LoadAndCheckKit")>]
    let loadAndCheckKit (path: string, vocabPath: string | null) : Result<LoadedMckKit, MckDiagnostic list> =
        let fullInput = Path.GetFullPath path

        let isFile = File.Exists fullInput
        let isDir = Directory.Exists fullInput

        if not isFile && not isDir then
            Error [ diag "mck.not_found" path 0 $"Kit path '{path}' does not exist." ]
        else
            let kitRoot =
                if isDir then
                    fullInput
                else
                    match Path.GetDirectoryName fullInput with
                    | null -> fullInput
                    | d -> d

            match CapabilityVocabulary.LoadOrDefault(vocabPath, kitRoot) with
            | Error msg -> Error [ diag "mck.invalid_vocabulary" (vocabPath |> Option.ofObj |> Option.defaultValue kitRoot) 0 msg ]
            | Ok vocab ->
                let targetFiles =
                    if isFile then
                        [| fullInput |]
                    else
                        Directory.GetFiles(fullInput, "*.mck", SearchOption.AllDirectories)
                        |> Array.sortWith (fun a b ->
                            let ra = Path.GetRelativePath(kitRoot, a).Replace('\\', '/')
                            let rb = Path.GetRelativePath(kitRoot, b).Replace('\\', '/')
                            StringComparer.Ordinal.Compare(ra, rb))

                if targetFiles.Length = 0 then
                    Error [ diag "mck.empty_kit" path 0 $"No .mck files found under '{path}'." ]
                else
                    let errors = ResizeArray<MckDiagnostic>()
                    let parsedFiles = ResizeArray<MckFile>()
                    let rawFiles = ResizeArray<string * byte array>()

                    for file in targetFiles do
                        let rel = Path.GetRelativePath(kitRoot, file).Replace('\\', '/')
                        let bytes = File.ReadAllBytes file
                        rawFiles.Add(rel, bytes)

                        match parseBytes rel bytes with
                        | Error errs -> errors.AddRange errs
                        | Ok parsed -> parsedFiles.Add parsed

                    // Cross-file checks: case-insensitive unique case IDs (safe on case-insensitive filesystems), valid capability IDs in vocabulary, confined & existing --ref files
                    let seenCases = Dictionary<string, string * int>(StringComparer.OrdinalIgnoreCase)

                    for file in parsedFiles do
                        for c in file.Cases do
                            // Case ID safety (no path separators, traversal, drive qualifiers, or reserved filename chars)
                            if not (isSafeCaseId c.Id) then
                                errors.Add(diag "mck.invalid_case_id" file.Path c.Line $"Invalid case ID '{c.Id}': must be a safe portable directory name without path separators, drive qualifiers, or traversal segments.")

                            match seenCases.TryGetValue c.Id with
                            | true, (firstFile, firstLine) ->
                                errors.Add(
                                    diag
                                        "mck.duplicate_case_id"
                                        file.Path
                                        c.Line
                                        $"Duplicate case ID '{c.Id}' (first defined at {firstFile}:{firstLine})."
                                )
                            | false, _ -> seenCases[c.Id] <- (file.Path, c.Line)

                            if List.isEmpty c.Meta.Requires then
                                errors.Add(
                                    diag
                                        "mck.missing_requires"
                                        file.Path
                                        c.Line
                                        $"Case '{c.Id}' must declare at least one capability in 'requires'."
                                )

                            for cap in c.Meta.Requires do
                                if not (vocab.Contains cap) then
                                    errors.Add(
                                        diag
                                            "mck.unknown_capability"
                                            file.Path
                                            c.Line
                                            $"Case '{c.Id}' requires unregistered capability '{cap.Value}'."
                                    )

                            for block in List.append c.Inputs c.Expectations do
                                match block.Source with
                                | PayloadSource.ExternalRef rel ->
                                    match resolveConfinedFile kitRoot rel with
                                    | Ok _ -> ()
                                    | Error msg -> errors.Add(diag "mck.invalid_ref" file.Path block.Line msg)
                                | PayloadSource.Inline _ -> ()

                    if errors.Count > 0 then
                        Error(List.ofSeq errors)
                    else
                        let parsedList = List.ofSeq parsedFiles
                        let digest = computeKitDigest kitRoot (List.ofSeq rawFiles) parsedList

                        Ok(LoadedMckKit(kitRoot, fullInput, parsedList, digest, vocab))
