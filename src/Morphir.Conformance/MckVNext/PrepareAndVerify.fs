// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
namespace Morphir.Conformance.MckVNext

open System
open System.Collections.Generic
open System.Globalization
open System.IO
open System.Numerics
open System.Text
open System.Text.Json
open Morphir.Ion
open Morphir.IR
open Morphir.Json.Classic
open Morphir.Json.V4

/// <summary>Built-in comparators (<c>exact</c>, <c>json</c>, <c>ir-semantic</c>, <c>ion</c>, <c>diagnostic</c>).</summary>
[<RequireQualifiedAccess>]
module MckComparators =
    [<Literal>]
    let MaxDiffChars = 4096

    let private strictUtf8 = UTF8Encoding(false, true)

    let private boundDiff (text: string) : string =
        if text.Length <= MaxDiffChars then
            text
        else
            text.Substring(0, MaxDiffChars) + $"\n... (truncated, {text.Length} chars total)"

    let private tryUtf8 (bytes: byte array) : string option =
        try
            Some(strictUtf8.GetString bytes)
        with :? DecoderFallbackException ->
            None

    let private lineDiff (expectedText: string) (actualText: string) : string =
        let expLines = expectedText.Replace("\r\n", "\n").Split('\n')
        let actLines = actualText.Replace("\r\n", "\n").Split('\n')
        let sb = StringBuilder()
        let maxLen = max expLines.Length actLines.Length
        let mutable shown = 0

        for i in 0 .. maxLen - 1 do
            let exp = if i < expLines.Length then Some expLines[i] else None
            let act = if i < actLines.Length then Some actLines[i] else None

            if exp <> act && shown < 40 then
                shown <- shown + 1
                sb.Append($"@@ line {i + 1} @@\n") |> ignore

                match exp with
                | Some e -> sb.Append($"- {e}\n") |> ignore
                | None -> ()

                match act with
                | Some a -> sb.Append($"+ {a}\n") |> ignore
                | None -> ()

        if sb.Length = 0 then
            sb.Append($"Expected {expectedText.Length} chars, got {actualText.Length} chars (line ending or whitespace mismatch).") |> ignore

        boundDiff (sb.ToString().TrimEnd())

    let private hexDiff (expected: byte array) (actual: byte array) : string =
        let preview (bs: byte array) =
            let take = min bs.Length 64
            let hex = Convert.ToHexStringLower(bs, 0, take)
            if bs.Length > take then $"{hex}... ({bs.Length} bytes)" else $"{hex} ({bs.Length} bytes)"

        boundDiff $"Binary mismatch:\n- expected: {preview expected}\n+ actual:   {preview actual}"

    /// <summary>Exact raw-byte comparator.</summary>
    let compareExact (expected: byte array) (actual: byte array) : Result<unit, string> =
        if ReadOnlySpan(expected).SequenceEqual(ReadOnlySpan(actual)) then
            Ok()
        else
            match tryUtf8 expected, tryUtf8 actual with
            | Some eText, Some aText -> Error(lineDiff eText aText)
            | _ -> Error(hexDiff expected actual)

    let private canonicalJsonString (element: JsonElement) (indented: bool) : string =
        let rec writeCanonical (writer: Utf8JsonWriter) (el: JsonElement) =
            match el.ValueKind with
            | JsonValueKind.Object ->
                writer.WriteStartObject()

                let props =
                    el.EnumerateObject()
                    |> Seq.map (fun p -> p.Name, p.Value)
                    |> Seq.sortWith (fun (a, _) (b, _) -> StringComparer.Ordinal.Compare(a, b))

                for name, value in props do
                    writer.WritePropertyName name
                    writeCanonical writer value

                writer.WriteEndObject()
            | JsonValueKind.Array ->
                writer.WriteStartArray()

                for item in el.EnumerateArray() do
                    writeCanonical writer item

                writer.WriteEndArray()
            | _ -> el.WriteTo writer

        use ms = new MemoryStream()
        use writer = new Utf8JsonWriter(ms, JsonWriterOptions(Indented = indented))
        writeCanonical writer element
        writer.Flush()
        Encoding.UTF8.GetString(ms.ToArray())

    /// <summary>Losslessly normalizes a JSON number token to canonical (sign, significand, base-10 exponent) form.</summary>
    let private canonicalJsonNumber (raw: string) : string =
        let s = raw.Trim()
        let isNeg, unsigned =
            if s.StartsWith('-') then true, s.Substring 1
            elif s.StartsWith('+') then false, s.Substring 1
            else false, s

        let expIdx = unsigned.IndexOfAny([| 'e'; 'E' |])
        let mantissaPart, expVal =
            if expIdx < 0 then
                unsigned, BigInteger.Zero
            else
                let eText = unsigned.Substring(expIdx + 1)
                let parsedExp =
                    match BigInteger.TryParse(eText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) with
                    | true, v -> v
                    | false, _ -> BigInteger.Zero

                unsigned.Substring(0, expIdx), parsedExp

        let dotIdx = mantissaPart.IndexOf('.')
        let intPart, fracPart =
            if dotIdx < 0 then
                mantissaPart, ""
            else
                mantissaPart.Substring(0, dotIdx), mantissaPart.Substring(dotIdx + 1)

        let combinedDigits = (intPart + fracPart).TrimStart('0')

        if String.IsNullOrEmpty combinedDigits then
            "0"
        else
            let trimmedDigits = combinedDigits.TrimEnd('0')
            let trailingZeros = BigInteger(combinedDigits.Length - trimmedDigits.Length)
            let adjustedExp = expVal - BigInteger fracPart.Length + trailingZeros
            let signPrefix = if isNeg then "-" else ""

            if adjustedExp.IsZero then
                $"{signPrefix}{trimmedDigits}"
            else
                $"{signPrefix}{trimmedDigits}e{adjustedExp.ToString(CultureInfo.InvariantCulture)}"

    let private compareSortedMemberNames (path: string) (lNames: string list) (rNames: string list) : string option =
        let rec merge (left: string list) (right: string list) (firstExtra: string option) =
            match left, right with
            | [], [] -> firstExtra |> Option.map (fun e -> $"at {path}/{e}: unexpected member '{e}'")
            | l :: _, [] -> Some $"at {path}/{l}: missing expected member '{l}'"
            | [], r :: _ ->
                let e = firstExtra |> Option.defaultValue r
                Some $"at {path}/{e}: unexpected member '{e}'"
            | l :: lRest, r :: rRest ->
                let cmp = StringComparer.Ordinal.Compare(l, r)

                if cmp = 0 then
                    merge lRest rRest firstExtra
                elif cmp < 0 then
                    Some $"at {path}/{l}: missing expected member '{l}'"
                else
                    merge left rRest (firstExtra |> Option.orElse (Some r))

        merge lNames rNames None

    let private jsonEqual (left: JsonElement) (right: JsonElement) : string option =
        let rec cmp (path: string) (l: JsonElement) (r: JsonElement) : string option =
            if l.ValueKind <> r.ValueKind then
                Some $"at {path}: expected {l.ValueKind}, found {r.ValueKind}"
            else
                match l.ValueKind with
                | JsonValueKind.Object ->
                    let readProps (el: JsonElement) =
                        el.EnumerateObject()
                        |> Seq.map (fun p -> p.Name, p.Value)
                        |> Seq.sortWith (fun (a, _) (b, _) -> StringComparer.Ordinal.Compare(a, b))
                        |> Seq.toList

                    let lp = readProps l
                    let rp = readProps r
                    let lNames = lp |> List.map fst
                    let rNames = rp |> List.map fst
                    let findDuplicate (names: string list) =
                        names
                        |> List.pairwise
                        |> List.tryPick (fun (a, b) -> if String.Equals(a, b, StringComparison.Ordinal) then Some a else None)

                    match findDuplicate lNames, findDuplicate rNames with
                    | Some dup, _ -> Some $"at {path}/{dup}: expected object contains duplicate member '{dup}'"
                    | None, Some dup -> Some $"at {path}/{dup}: actual object contains duplicate member '{dup}'"
                    | None, None ->
                        match compareSortedMemberNames path lNames rNames with
                        | Some err -> Some err
                        | None ->
                            List.zip lp rp
                            |> List.tryPick (fun ((name, lv), (_, rv)) ->
                                cmp $"{path}/{name}" lv rv)
                | JsonValueKind.Array ->
                    let lArr = l.EnumerateArray() |> Seq.toList
                    let rArr = r.EnumerateArray() |> Seq.toList

                    if lArr.Length <> rArr.Length then
                        Some $"at {path}: expected array of length {lArr.Length}, found {rArr.Length}"
                    else
                        List.zip lArr rArr
                        |> List.indexed
                        |> List.tryPick (fun (i, (lv, rv)) -> cmp $"{path}[{i}]" lv rv)
                | JsonValueKind.String ->
                    if String.Equals(l.GetString(), r.GetString(), StringComparison.Ordinal) then
                        None
                    else
                        Some $"at {path}: expected \"{l.GetString()}\", found \"{r.GetString()}\""
                | JsonValueKind.Number ->
                    let lRaw = l.GetRawText()
                    let rRaw = r.GetRawText()

                    if lRaw = rRaw || canonicalJsonNumber lRaw = canonicalJsonNumber rRaw then
                        None
                    else
                        Some $"at {path}: expected {lRaw}, found {rRaw}"
                | _ ->
                    if l.GetRawText() = r.GetRawText() then
                        None
                    else
                        Some $"at {path}: expected {l.GetRawText()}, found {r.GetRawText()}"

        cmp "$" left right

    /// <summary>Structural JSON comparator.</summary>
    let compareJson (expected: byte array) (actual: byte array) : Result<unit, string> =
        try
            use expDoc = JsonDocument.Parse expected

            try
                use actDoc = JsonDocument.Parse actual

                match jsonEqual expDoc.RootElement actDoc.RootElement with
                | None -> Ok()
                | Some reason ->
                    let diff =
                        lineDiff (canonicalJsonString expDoc.RootElement true) (canonicalJsonString actDoc.RootElement true)

                    Error(boundDiff $"{reason}\n{diff}")
            with :? JsonException as ex ->
                Error $"Actual output is not valid JSON: {ex.Message}"
        with :? JsonException as ex ->
            Error $"Expected payload is not valid JSON: {ex.Message}"

    // Canonical IR tree for ir-semantic comparison (supports IR v4 and IR v3 rules).
    type private IrJson =
        | JNull
        | JBool of bool
        | JNumber of string
        | JString of string
        | JArray of IrJson list
        | JObject of (string * IrJson) list

    let rec private ofJsonElement (el: JsonElement) : IrJson =
        match el.ValueKind with
        | JsonValueKind.Null
        | JsonValueKind.Undefined -> JNull
        | JsonValueKind.True -> JBool true
        | JsonValueKind.False -> JBool false
        | JsonValueKind.Number -> JNumber(el.GetRawText())
        | JsonValueKind.String -> JString(el.GetString() |> Option.ofObj |> Option.defaultValue "")
        | JsonValueKind.Array -> JArray [ for item in el.EnumerateArray() -> ofJsonElement item ]
        | JsonValueKind.Object ->
            JObject
                [
                    for prop in el.EnumerateObject() -> prop.Name, ofJsonElement prop.Value
                ]
        | _ -> JNull

    let rec private toJsonText (indented: bool) (value: IrJson) : string =
        let rec write (writer: Utf8JsonWriter) (v: IrJson) =
            match v with
            | JNull -> writer.WriteNullValue()
            | JBool b -> writer.WriteBooleanValue b
            | JNumber raw -> writer.WriteRawValue raw
            | JString s -> writer.WriteStringValue s
            | JArray items ->
                writer.WriteStartArray()

                for item in items do
                    write writer item

                writer.WriteEndArray()
            | JObject members ->
                writer.WriteStartObject()

                for k, mv in members do
                    writer.WritePropertyName k
                    write writer mv

                writer.WriteEndObject()

        use ms = new MemoryStream()
        use writer = new Utf8JsonWriter(ms, JsonWriterOptions(Indented = indented))
        write writer value
        writer.Flush()
        Encoding.UTF8.GetString(ms.ToArray())

    let private hasNonEmptyAttributes (fields: (string * IrJson) list) : bool =
        fields
        |> List.exists (fun (k, v) ->
            (k = "attributes" || k = "attrs")
            && match v with
               | JObject []
               | JNull -> false
               | _ -> true)

    let private tryNormalizeV4Reference (value: IrJson) : (string * IrJson list) option =
        match value with
        | JObject [ "Reference", JString fq ] -> Some(fq, [])
        | JObject [ "Reference", JArray(JString fq :: (_ :: _ as args)) ] -> Some(fq, args)
        | JObject [ "Reference", JObject fields ] when not (hasNonEmptyAttributes fields) ->
            let fq =
                fields
                |> List.tryPick (fun (k, v) ->
                    match k, v with
                    | "fqname", JString s -> Some s
                    | "typeName", JString s -> Some s
                    | _ -> None)

            let onlyKnown =
                fields
                |> List.forall (fun (k, _) ->
                    k = "fqname" || k = "typeName" || k = "args" || k = "typeParams" || k = "attributes" || k = "attrs")

            let argsOpt =
                let mutable valid = true
                let mutable extracted: IrJson list = []

                for k, v in fields do
                    match k, v with
                    | ("args" | "typeParams"), JArray items -> extracted <- items
                    | ("args" | "typeParams"), _ -> valid <- false
                    | _ -> ()

                if valid then Some extracted else None

            match onlyKnown, fq, argsOpt with
            | true, Some name, Some args -> Some(name, args)
            | _ -> None
        | JArray [ JString "Reference"; JString fq; JArray [] ] -> Some(fq, [])
        | JArray [ JString "Reference"; JObject []; JString fq; JArray [] ] -> Some(fq, [])
        | _ -> None

    let private normalizeIrFqName (raw: string) : string =
        // Normalize strictly through CanonicalNames so equivalent initialism spellings match while
        // distinct package names (e.g. morphir/SDK vs morphir/sdk) remain distinct.
        match CanonicalNames.parseFQName raw with
        | Ok fq -> CanonicalNames.fqNameToString fq
        | Error _ -> raw

    let private tryUnwrapExpressionBody (value: IrJson) : IrJson =
        match value with
        | JObject [ "ExpressionBody", JObject inner ] when
            inner |> List.exists (fun (k, _) -> k = "body")
            && inner |> List.exists (fun (k, _) -> k = "outputType")
            ->
            JObject inner
        | other -> other

    let private unwrapScalarPayload (v: IrJson) : IrJson =
        match v with
        | JObject [ "value", inner ] -> inner
        | other -> other

    let private isWholeNumberLexeme (raw: string) : bool =
        let s = raw.Trim()
        not (s.Contains('.') || s.Contains('e') || s.Contains('E'))

    let rec private canonicalJsonOnly (value: IrJson) : IrJson =
        match value with
        | JArray items -> JArray(items |> List.map canonicalJsonOnly)
        | JObject members ->
            JObject(
                members
                |> List.map (fun (k, v) -> k, canonicalJsonOnly v)
                |> List.sortWith (fun (a, _) (b, _) -> StringComparer.Ordinal.Compare(a, b))
            )
        | other -> other

    let private tryNormalizeV4Literal (value: IrJson) : IrJson option =
        match value with
        | JObject [ "Literal", payload ] ->
            let canNormalize, unwrapped =
                match payload with
                | JObject fields when hasNonEmptyAttributes fields -> false, payload
                | JObject fields ->
                    let withoutAttrs = fields |> List.filter (fun (k, _) -> k <> "attributes")

                    match withoutAttrs with
                    | [ "literal", lit ] -> true, lit
                    | _ -> true, JObject withoutAttrs
                | other -> true, other

            if not canNormalize then
                None
            else
                let normalized =
                    match unwrapped with
                    | JBool b -> JBool b
                    | JString s -> JObject [ "Literal", JObject [ "StringLiteral", JString s ] ]
                    | JNumber raw ->
                        let tag = if isWholeNumberLexeme raw then "WholeNumberLiteral" else "FloatLiteral"
                        JObject [ "Literal", JObject [ tag, JNumber raw ] ]
                    | JObject [ "BoolLiteral", v ] ->
                        match unwrapScalarPayload v with
                        | JBool b -> JBool b
                        | other -> JObject [ "Literal", JObject [ "BoolLiteral", other ] ]
                    | JObject [ "StringLiteral", v ] ->
                        JObject [ "Literal", JObject [ "StringLiteral", unwrapScalarPayload v ] ]
                    | JObject [ "CharLiteral", v ] ->
                        JObject [ "Literal", JObject [ "CharLiteral", unwrapScalarPayload v ] ]
                    | JObject [ ("WholeNumberLiteral" | "IntegerLiteral"), v ] ->
                        JObject [ "Literal", JObject [ "WholeNumberLiteral", unwrapScalarPayload v ] ]
                    | JObject [ "FloatLiteral", v ] ->
                        JObject [ "Literal", JObject [ "FloatLiteral", unwrapScalarPayload v ] ]
                    | JObject [ "DecimalLiteral", v ] ->
                        JObject [ "Literal", JObject [ "DecimalLiteral", unwrapScalarPayload v ] ]
                    | JObject [ "DocumentLiteral", docPayload ] ->
                        JObject [ "Literal", JObject [ "DocumentLiteral", canonicalJsonOnly docPayload ] ]
                    | other -> JObject [ "Literal", canonicalJsonOnly other ]

                Some normalized
        | _ -> None

    let private tryNormalizeV4Name (value: IrJson) : string option =
        match value with
        | JString s ->
            match CanonicalNames.parseName s with
            | Ok parsed -> Some(CanonicalNames.nameToString parsed)
            | Error _ -> None
        | JArray items ->
            let words =
                items
                |> List.choose (function
                    | JString w -> Some w
                    | _ -> None)

            if words.Length = items.Length then
                match CanonicalNames.parseLegacyName words with
                | Ok parsed -> Some(CanonicalNames.nameToString parsed)
                | Error _ -> None
            else
                None
        | _ -> None

    let private tryNormalizeV4Variable (value: IrJson) : IrJson option =
        match value with
        | JObject [ "Variable", JObject fields ] when not (hasNonEmptyAttributes fields) ->
            let onlyKnown =
                fields
                |> List.forall (fun (k, _) -> k = "name" || k = "attributes" || k = "attrs")

            let nameOpt =
                fields
                |> List.tryPick (fun (k, v) -> if k = "name" then tryNormalizeV4Name v else None)

            match onlyKnown, nameOpt with
            | true, Some name -> Some(JString name)
            | _ -> None
        | JObject [ "Variable", nameNode ] ->
            tryNormalizeV4Name nameNode |> Option.map JString
        | _ -> None

    let private tryNormalizeV4List (canonicalize: IrJson -> IrJson) (value: IrJson) : IrJson option =
        match value with
        | JObject [ "List", JArray items ] -> Some(JArray(items |> List.map canonicalize))
        | JObject [ "List", JObject fields ] when not (hasNonEmptyAttributes fields) ->
            let onlyKnown =
                fields
                |> List.forall (fun (k, _) -> k = "items" || k = "elements" || k = "attributes" || k = "attrs")

            let itemsOpt =
                fields
                |> List.tryPick (fun (k, v) ->
                    match k, v with
                    | ("items" | "elements"), JArray items -> Some items
                    | _ -> None)

            match onlyKnown, itemsOpt with
            | true, Some items -> Some(JArray(items |> List.map canonicalize))
            | _ -> None
        | _ -> None

    let rec private canonicalIr (isV3: bool) (value: IrJson) : IrJson =
        let v4Shorthand =
            if isV3 then
                None
            else
                tryNormalizeV4Literal value
                |> Option.orElseWith (fun () -> tryNormalizeV4Variable value)
                |> Option.orElseWith (fun () -> tryNormalizeV4List (canonicalIr false) value)

        match v4Shorthand with
        | Some normalized -> normalized
        | None ->
            match tryNormalizeV4Reference value with
            | Some(fq, []) when not isV3 -> JString(normalizeIrFqName fq)
            | Some(fq, args) when not isV3 ->
                JObject
                    [
                        "Reference",
                        JObject
                            [
                                "args", JArray(args |> List.map (canonicalIr false))
                                "fqname", JString(normalizeIrFqName fq)
                            ]
                    ]
            | _ ->
                match value with
                | JArray items -> JArray(items |> List.map (canonicalIr isV3))
                | JObject members ->
                    let unwrapped =
                        if not isV3 then
                            tryUnwrapExpressionBody (JObject members)
                        else
                            JObject members

                    match unwrapped with
                    | JObject unwrappedMembers ->
                        let normalized =
                            unwrappedMembers
                            |> List.map (fun (k, v) ->
                                let outKey, cv =
                                    match isV3, k, v with
                                    | false, "outputType", _ ->
                                        let norm =
                                            match v with
                                            | JString s -> JString(normalizeIrFqName s)
                                            | other -> canonicalIr isV3 other

                                        k, norm
                                    | false, "inputTypes", JArray [] -> k, JArray []
                                    | false, "inputTypes", JObject inputs ->
                                        // Preserve v4 parameter order from document member order; never sort parameters alphabetically.
                                        k,
                                        JArray(
                                            inputs
                                            |> List.map (fun (name, tpe) -> JArray [ JString name; canonicalIr isV3 tpe ])
                                        )
                                    | false, "DocumentLiteral", _ ->
                                        // Stop IR-specific rewrites at DocumentLiteral data boundaries.
                                        k, canonicalJsonOnly v
                                    | false, ("attributes" | "attrs"), JObject attrFields when
                                        attrFields
                                        |> List.forall (fun (ak, _) -> ak = "source" || ak = "constraints" || ak = "extensions")
                                        ->
                                        // Stop IR-specific rewrites at v4 node attribute payloads (source/constraints/extensions) under both `attributes` and `attrs`.
                                        "attributes", canonicalJsonOnly v
                                    | true, "distribution", JArray [ JString tag; pkgName; JArray deps; pkgBody ] when
                                        (String.Equals(tag, "Library", StringComparison.OrdinalIgnoreCase)
                                         || String.Equals(tag, "Specs", StringComparison.OrdinalIgnoreCase))
                                        && deps
                                           |> List.forall (function
                                               | JArray [ _; _ ] -> true
                                               | _ -> false)
                                        ->
                                        let sortedDeps =
                                            deps
                                            |> List.map (canonicalIr true)
                                            |> List.sortWith (fun a b ->
                                                let keyOf e =
                                                    match e with
                                                    | JArray [ first; _ ] -> toJsonText false first
                                                    | other -> toJsonText false other

                                                StringComparer.Ordinal.Compare(keyOf a, keyOf b))

                                        k, JArray [ JString tag; canonicalIr true pkgName; JArray sortedDeps; canonicalIr true pkgBody ]
                                    | true, ("modules" | "types" | "values"), JArray entries when
                                        entries
                                        |> List.forall (function
                                            | JArray [ _; _ ] -> true
                                            | _ -> false)
                                        ->
                                        let sorted =
                                            entries
                                            |> List.map (canonicalIr isV3)
                                            |> List.sortWith (fun a b ->
                                                let keyOf e =
                                                    match e with
                                                    | JArray [ first; _ ] -> toJsonText false first
                                                    | other -> toJsonText false other

                                                StringComparer.Ordinal.Compare(keyOf a, keyOf b))

                                        k, JArray sorted
                                    | _ -> k, canonicalIr isV3 v

                                outKey, cv)
                            |> List.sortWith (fun (a, _) (b, _) -> StringComparer.Ordinal.Compare(a, b))

                        JObject normalized
                    | other -> canonicalIr isV3 other
                | other -> other

    let rec private firstIrDiff (isV3: bool) (inTypedNumber: bool) (path: string) (left: IrJson) (right: IrJson) : string option =
        match left, right with
        | JObject lm, JObject rm ->
            let lNames = lm |> List.map fst
            let rNames = rm |> List.map fst
            let findDuplicate (names: string list) =
                names
                |> List.pairwise
                |> List.tryPick (fun (a, b) -> if String.Equals(a, b, StringComparison.Ordinal) then Some a else None)

            match findDuplicate lNames, findDuplicate rNames with
            | Some dup, _ -> Some $"at {path}/{dup}: expected object contains duplicate member '{dup}'"
            | None, Some dup -> Some $"at {path}/{dup}: actual object contains duplicate member '{dup}'"
            | None, None ->
                match compareSortedMemberNames path lNames rNames with
                | Some err -> Some err
                | None ->
                    List.zip lm rm
                    |> List.tryPick (fun ((name, lv), (_, rv)) ->
                        let childTypedNum =
                            inTypedNumber || name = "FloatLiteral" || name = "WholeNumberLiteral"

                        firstIrDiff isV3 childTypedNum $"{path}/{name}" lv rv)
        | JArray la, JArray ra ->
            if la.Length <> ra.Length then
                Some $"at {path}: expected array of length {la.Length}, found {ra.Length}"
            else
                List.zip la ra
                |> List.indexed
                |> List.tryPick (fun (i, (lv, rv)) -> firstIrDiff isV3 inTypedNumber $"{path}[{i}]" lv rv)
        | JString ls, JString rs ->
            if String.Equals(ls, rs, StringComparison.Ordinal) then
                None
            else
                Some $"at {path}: expected \"{ls}\", found \"{rs}\""
        | JNumber ln, JNumber rn ->
            let sameKind = isV3 || inTypedNumber || (isWholeNumberLexeme ln = isWholeNumberLexeme rn)

            if sameKind && String.Equals(canonicalJsonNumber ln, canonicalJsonNumber rn, StringComparison.Ordinal) then
                None
            else
                Some $"at {path}: expected {ln}, found {rn}"
        | _ when left = right -> None
        | _ -> Some $"at {path}: expected {toJsonText false left}, found {toJsonText false right}"

    let private readV4Name (element: JsonElement) : Result<Name, string> =
        match element.ValueKind with
        | JsonValueKind.String ->
            match element.GetString() with
            | null -> Error "Expected a name string."
            | s -> CanonicalNames.parseName s
        | JsonValueKind.Array ->
            let rec readWords acc (items: JsonElement list) =
                match items with
                | [] -> CanonicalNames.parseLegacyName (List.rev acc)
                | item :: rest ->
                    if item.ValueKind <> JsonValueKind.String then
                        Error "Expected a string word in legacy name array."
                    else
                        match item.GetString() with
                        | null -> Error "Expected a string word in legacy name array."
                        | w -> readWords (w :: acc) rest

            readWords [] [ for item in element.EnumerateArray() -> item ]
        | _ -> Error "Expected a canonical name string or legacy word array."

    let private readV4Path (element: JsonElement) : Result<Path, string> =
        match element.ValueKind with
        | JsonValueKind.String ->
            match element.GetString() with
            | null -> Error "Expected a path string."
            | s -> CanonicalNames.parsePath s
        | JsonValueKind.Array ->
            let rec readNames acc (items: JsonElement list) =
                match items with
                | [] ->
                    match List.rev acc with
                    | [] -> Error "A path needs at least one name."
                    | names -> Ok(Path names)
                | item :: rest ->
                    match readV4Name item with
                    | Ok n -> readNames (n :: acc) rest
                    | Error msg -> Error msg

            readNames [] [ for item in element.EnumerateArray() -> item ]
        | _ -> Error "Expected a canonical path string or legacy name array."

    let private readV4FQName (element: JsonElement) : Result<FQName, string> =
        match element.ValueKind with
        | JsonValueKind.String ->
            match element.GetString() with
            | null -> Error "Expected an FQName string."
            | s -> CanonicalNames.parseFQName s
        | JsonValueKind.Array ->
            match [ for item in element.EnumerateArray() -> item ] with
            | [ pkgEl; modEl; nameEl ] ->
                match readV4Path pkgEl, readV4Path modEl, readV4Name nameEl with
                | Ok pkg, Ok modPath, Ok local ->
                    Ok
                        {
                            PackagePath = PackageName pkg
                            ModulePath = ModulePath modPath
                            LocalName = local
                        }
                | Error e, _, _
                | _, Error e, _
                | _, _, Error e -> Error e
            | _ -> Error "A legacy FQName is [package, module, name]."
        | _ -> Error "Expected a canonical FQName string or legacy [package, module, name] array."

    let private readV4QName (element: JsonElement) : Result<Path * Name, string> =
        match element.ValueKind with
        | JsonValueKind.String ->
            match element.GetString() with
            | null -> Error "Expected a QName string."
            | s ->
                let hash = s.IndexOf '#'

                if hash <= 0 || s.LastIndexOf '#' <> hash || s.Contains ':' then
                    Error $"The QName '{s}' must have the form module#name."
                else
                    match CanonicalNames.parsePath (s.Substring(0, hash)), CanonicalNames.parseName (s.Substring(hash + 1)) with
                    | Ok modPath, Ok local -> Ok(modPath, local)
                    | Error e, _
                    | _, Error e -> Error e
        | JsonValueKind.Array ->
            match [ for item in element.EnumerateArray() -> item ] with
            | [ modEl; nameEl ] ->
                match readV4Path modEl, readV4Name nameEl with
                | Ok modPath, Ok local -> Ok(modPath, local)
                | Error e, _
                | _, Error e -> Error e
            | _ -> Error "A legacy QName is [module, name]."
        | _ -> Error "Expected a canonical QName string or legacy [module, name] array."

    let private hasV4AccessControlMember (element: JsonElement) : bool =
        if element.ValueKind <> JsonValueKind.Object then
            false
        else
            let mutable found = false

            for prop in element.EnumerateObject() do
                match prop.Name with
                | "Public"
                | "Private"
                | "public"
                | "private"
                | "pub"
                | "access" -> found <- true
                | _ -> ()

            found

    let private writeObj (writer: Utf8JsonWriter) (body: unit -> unit) =
        writer.WriteStartObject()
        body ()
        writer.WriteEndObject()

    let private writePropObj (writer: Utf8JsonWriter) (name: string) (body: unit -> unit) =
        writer.WritePropertyName(name)
        writeObj writer body

    let private readWrappedV4Node
        (writeBody: Utf8JsonWriter -> JsonElement -> unit)
        (element: JsonElement) =
        use stream = new MemoryStream()

        do
            use writer = new Utf8JsonWriter(stream)

            writeObj writer (fun () ->
                writer.WriteNumber("formatVersion", 4)
                writer.WritePropertyName("distribution")
                writeBody writer element)

        use doc = JsonDocument.Parse(stream.ToArray())
        V4Json.readDistribution doc.RootElement

    let private writeV4AccessControlledElement (wrapPublic: bool) (writer: Utf8JsonWriter) (element: JsonElement) =
        if wrapPublic then
            writeObj writer (fun () ->
                writer.WritePropertyName("Public")
                element.WriteTo writer)
        else
            element.WriteTo writer

    let private writeV4LibraryEnvelope (writer: Utf8JsonWriter) (writeDef: unit -> unit) =
        writeObj writer (fun () ->
            writePropObj writer "Library" (fun () ->
                writer.WriteString("packageName", "p")
                writePropObj writer "dependencies" ignore
                writer.WritePropertyName("def")
                writeDef ()))

    let private writeV4SpecsEnvelope (writer: Utf8JsonWriter) (writeSpec: unit -> unit) =
        writeObj writer (fun () ->
            writePropObj writer "Specs" (fun () ->
                writer.WriteString("packageName", "p")
                writePropObj writer "dependencies" ignore
                writer.WritePropertyName("spec")
                writeSpec ()))

    let private writeV4LibraryModuleEntry
        (section: string)
        (entryKey: string)
        (wrapPublic: bool)
        (writer: Utf8JsonWriter)
        (element: JsonElement) =
        writeV4LibraryEnvelope writer (fun () ->
            writeObj writer (fun () ->
                writePropObj writer "modules" (fun () ->
                    writePropObj writer "m" (fun () ->
                        writePropObj writer "Public" (fun () ->
                            writePropObj writer section (fun () ->
                                writer.WritePropertyName(entryKey)
                                writeV4AccessControlledElement wrapPublic writer element))))))

    let private writeV4LibraryModule (wrapPublic: bool) (writer: Utf8JsonWriter) (element: JsonElement) =
        writeV4LibraryEnvelope writer (fun () ->
            writeObj writer (fun () ->
                writePropObj writer "modules" (fun () ->
                    writer.WritePropertyName("m")
                    writeV4AccessControlledElement wrapPublic writer element)))

    let private writeV4LibraryPackage (writer: Utf8JsonWriter) (element: JsonElement) =
        writeV4LibraryEnvelope writer (fun () -> element.WriteTo writer)

    let private writeV4SpecsModuleEntry
        (section: string)
        (entryKey: string)
        (writer: Utf8JsonWriter)
        (element: JsonElement) =
        writeV4SpecsEnvelope writer (fun () ->
            writeObj writer (fun () ->
                writePropObj writer "modules" (fun () ->
                    writePropObj writer "m" (fun () ->
                        writePropObj writer section (fun () ->
                            writer.WritePropertyName(entryKey)
                            element.WriteTo writer)))))

    let private writeV4SpecsModule (writer: Utf8JsonWriter) (element: JsonElement) =
        writeV4SpecsEnvelope writer (fun () ->
            writeObj writer (fun () ->
                writePropObj writer "modules" (fun () ->
                    writer.WritePropertyName("m")
                    element.WriteTo writer)))

    let private writeV4SpecsPackage (writer: Utf8JsonWriter) (element: JsonElement) =
        writeV4SpecsEnvelope writer (fun () -> element.WriteTo writer)

    let private tryCompareV4Typed (nodeKind: string option) (expRoot: JsonElement) (actRoot: JsonElement) : Result<unit, string> option =
        let formatCanonical (write: 'a -> Result<byte array, V4WriteError>) (fallback: JsonElement) (v: 'a) =
            match write v with
            | Ok bytes -> Encoding.UTF8.GetString bytes
            | Error _ -> canonicalJsonString fallback true

        let writeDistribution (d: V4Document) = V4JsonWriter.writeDistribution true d.Distribution

        let comparePair write exp act =
            if exp = act then
                Ok()
            else
                let expText = formatCanonical write expRoot exp
                let actText = formatCanonical write actRoot act
                Error(boundDiff (lineDiff expText actText))

        let compareNamedStrict label read format =
            match read expRoot with
            | Ok expVal ->
                match read actRoot with
                | Ok actVal ->
                    if expVal = actVal then
                        Some(Ok())
                    else
                        Some(Error(boundDiff (lineDiff (format expVal) (format actVal))))
                | Error err -> Some(Error $"Actual IR v4 {label} is invalid: {err}")
            | Error _ -> None

        let compareNamedIfBothDecode read format =
            match read expRoot, read actRoot with
            | Ok expVal, Ok actVal ->
                if expVal = actVal then
                    Some(Ok())
                else
                    Some(Error(boundDiff (lineDiff (format expVal) (format actVal))))
            | _ -> None

        let compareStrict label read write =
            match read expRoot with
            | Ok expVal ->
                match read actRoot with
                | Ok actVal -> Some(comparePair write expVal actVal)
                | Error err -> Some(Error $"Actual IR v4 {label} is invalid ({err.Rule} at {err.Location}): {err.Message}")
            | Error _ -> None

        let compareIfBothDecode read write =
            match read expRoot, read actRoot with
            | Ok expVal, Ok actVal -> Some(comparePair write expVal actVal)
            | _ -> None

        let wrapAccess = not (hasV4AccessControlMember expRoot)
        let readValueDef = readWrappedV4Node (writeV4LibraryModuleEntry "values" "v" wrapAccess)
        let readTypeDef = readWrappedV4Node (writeV4LibraryModuleEntry "types" "t" wrapAccess)
        let readValueSpec = readWrappedV4Node (writeV4SpecsModuleEntry "values" "v")
        let readTypeSpec = readWrappedV4Node (writeV4SpecsModuleEntry "types" "t")
        let readModuleDef = readWrappedV4Node (writeV4LibraryModule wrapAccess)
        let readModuleSpec = readWrappedV4Node writeV4SpecsModule
        let readPackageDef = readWrappedV4Node writeV4LibraryPackage
        let readPackageSpec = readWrappedV4Node writeV4SpecsPackage

        match nodeKind |> Option.map (fun s -> s.Trim().ToLowerInvariant()) with
        | Some("distribution" | "document" | "library" | "specs" | "package") ->
            compareStrict "distribution" V4Json.readDistribution writeDistribution
        | Some "type" ->
            compareStrict "Type" V4Json.readType (V4JsonWriter.writeType true)
        | Some "value" ->
            compareStrict "Value" V4Json.readValue (V4JsonWriter.writeValue true)
        | Some "pattern" ->
            compareStrict "Pattern" V4Json.readPattern (V4JsonWriter.writePattern true)
        | Some "valuedefinition" ->
            compareStrict "ValueDefinition" readValueDef writeDistribution
        | Some "typedefinition" ->
            compareStrict "TypeDefinition" readTypeDef writeDistribution
        | Some "valuespecification" ->
            compareStrict "ValueSpecification" readValueSpec writeDistribution
        | Some "typespecification" ->
            compareStrict "TypeSpecification" readTypeSpec writeDistribution
        | Some "moduledefinition" ->
            compareStrict "ModuleDefinition" readModuleDef writeDistribution
        | Some "modulespecification" ->
            compareStrict "ModuleSpecification" readModuleSpec writeDistribution
        | Some "packagedefinition" ->
            compareStrict "PackageDefinition" readPackageDef writeDistribution
        | Some "packagespecification" ->
            compareStrict "PackageSpecification" readPackageSpec writeDistribution
        | Some "definition" ->
            let defReaders =
                [
                    readValueDef
                    readTypeDef
                    readValueSpec
                    readTypeSpec
                    readModuleDef
                    readModuleSpec
                    readPackageDef
                    readPackageSpec
                ]

            let defResults =
                defReaders
                |> List.choose (fun reader -> compareIfBothDecode reader writeDistribution)

            match defResults with
            | [] ->
                if defReaders |> List.exists (fun reader -> Result.isOk (reader expRoot)) then
                    Some(Error "Actual IR v4 definition/specification node is invalid for the expected node kind.")
                else
                    None
            | results ->
                match results |> List.tryPick (function Error e -> Some e | Ok() -> None) with
                | Some err -> Some(Error err)
                | None -> Some(Ok())
        | Some "name" ->
            compareNamedStrict "Name" readV4Name CanonicalNames.nameToString
        | Some("path" | "packagename" | "modulename" | "modulepath") ->
            compareNamedStrict "Path" readV4Path CanonicalNames.pathToString
        | Some "fqname" ->
            compareNamedStrict "FQName" readV4FQName CanonicalNames.fqNameToString
        | Some "qname" ->
            compareNamedStrict "QName" readV4QName (fun (m, n) -> $"{CanonicalNames.pathToString m}#{CanonicalNames.nameToString n}")
        | Some "naming" ->
            // Inferred from `.single.name` without an explicit Meta.Node subtype (Name, Path, FQName, QName):
            // evaluate every naming reader that decodes both sides so single-segment paths like `"foo"` vs `[["foo"]]`
            // are resolved by compatible naming readers rather than punctuation alone.
            let namingResults =
                [
                    compareNamedIfBothDecode readV4FQName CanonicalNames.fqNameToString
                    compareNamedIfBothDecode readV4QName (fun (m, n) -> $"{CanonicalNames.pathToString m}#{CanonicalNames.nameToString n}")
                    compareNamedIfBothDecode readV4Path CanonicalNames.pathToString
                    compareNamedIfBothDecode readV4Name CanonicalNames.nameToString
                ]
                |> List.choose id

            match namingResults with
            | [] ->
                let expIsNaming =
                    Result.isOk (readV4FQName expRoot)
                    || Result.isOk (readV4QName expRoot)
                    || Result.isOk (readV4Path expRoot)
                    || Result.isOk (readV4Name expRoot)

                if expIsNaming then
                    Some(Error "Actual IR v4 naming node is invalid for the expected naming kind.")
                else
                    None
            | results ->
                if results |> List.exists Result.isOk then
                    Some(Ok())
                else
                    Some results.Head
        | Some _ ->
            compareStrict "distribution" V4Json.readDistribution writeDistribution
        | None ->
            match compareStrict "distribution" V4Json.readDistribution writeDistribution with
            | Some res -> Some res
            | None ->
                // Without a declared node kind, check every standalone v4 reader that decodes both sides so an
                // ambiguous pair (e.g. `["x"]` vs `{"Tuple":["x"]}`, identical as Type.Tuple but distinct as Value.List
                // vs Value.Tuple) cannot silently pass because one reader was tried first.
                let candidates =
                    [
                        compareIfBothDecode V4Json.readType (V4JsonWriter.writeType true)
                        compareIfBothDecode V4Json.readValue (V4JsonWriter.writeValue true)
                        compareIfBothDecode V4Json.readPattern (V4JsonWriter.writePattern true)
                    ]
                    |> List.choose id

                let effectiveCandidates =
                    if not (List.isEmpty candidates) then
                        candidates
                    else
                        [
                            compareIfBothDecode readValueDef writeDistribution
                            compareIfBothDecode readTypeDef writeDistribution
                            compareIfBothDecode readValueSpec writeDistribution
                            compareIfBothDecode readTypeSpec writeDistribution
                        ]
                        |> List.choose id

                match effectiveCandidates with
                | [] -> None
                | results ->
                    match results |> List.tryPick (function Error e -> Some e | Ok() -> None) with
                    | Some err -> Some(Error err)
                    | None -> Some(Ok())

    let private canonicalizeClassicAttr (el: JsonElement) : IrJson =
        let rec normNums v =
            match v with
            | JNumber raw -> JNumber(canonicalJsonNumber raw)
            | JArray items -> JArray(items |> List.map normNums)
            | JObject members -> JObject(members |> List.map (fun (k, mv) -> k, normNums mv))
            | other -> other

        el |> ofJsonElement |> canonicalJsonOnly |> normNums

    let private tryCompareV3Typed (expRoot: JsonElement) (actRoot: JsonElement) : Result<unit, string> option =
        match ClassicJson.readDistribution expRoot with
        | Ok expDist ->
            match ClassicJson.readDistribution actRoot with
            | Ok actDist ->
                let normExp = Morphir.IR.Classic.Attributes.mapDistribution canonicalizeClassicAttr canonicalizeClassicAttr expDist.Distribution
                let normAct = Morphir.IR.Classic.Attributes.mapDistribution canonicalizeClassicAttr canonicalizeClassicAttr actDist.Distribution

                if normExp = normAct then
                    Some(Ok())
                else
                    Some(Error(boundDiff (lineDiff (canonicalJsonString expRoot true) (canonicalJsonString actRoot true))))
            | Error err ->
                Some(Error $"Actual IR v3 distribution is invalid ({err.Rule} at {err.Location}): {err.Message}")
        | Error _ -> None

    /// <summary>Semantic IR comparator supporting Morphir IR v3 and v4 equivalence rules with an optional declared IR node kind.</summary>
    let compareIrSemanticForNode
        (irVersion: string option)
        (nodeKind: string option)
        (expected: byte array)
        (actual: byte array)
        : Result<unit, string> =
        try
            use expDoc = JsonDocument.Parse expected

            try
                use actDoc = JsonDocument.Parse actual

                let isV3 =
                    match irVersion with
                    | Some v when v.StartsWith("3", StringComparison.Ordinal) -> true
                    | Some v when v.StartsWith("4", StringComparison.Ordinal) -> false
                    | _ ->
                        if expDoc.RootElement.ValueKind = JsonValueKind.Object then
                            match expDoc.RootElement.TryGetProperty "formatVersion" with
                            | true, fv when fv.ValueKind = JsonValueKind.Number ->
                                match fv.TryGetInt32() with
                                | true, 3 -> true
                                | _ -> false
                            | _ -> false
                        else
                            false

                let typedResultOpt =
                    if isV3 then
                        tryCompareV3Typed expDoc.RootElement actDoc.RootElement
                    else
                        tryCompareV4Typed nodeKind expDoc.RootElement actDoc.RootElement

                match typedResultOpt with
                | Some typedResult -> typedResult
                | None ->
                    let cExp = canonicalIr isV3 (ofJsonElement expDoc.RootElement)
                    let cAct = canonicalIr isV3 (ofJsonElement actDoc.RootElement)

                    match firstIrDiff isV3 false "$" cExp cAct with
                    | None -> Ok()
                    | Some reason ->
                        let diff = lineDiff (toJsonText true cExp) (toJsonText true cAct)
                        Error(boundDiff $"{reason}\n{diff}")
            with :? JsonException as ex ->
                Error $"Actual IR output is not valid JSON: {ex.Message}"
        with :? JsonException as ex ->
            Error $"Expected IR payload is not valid JSON: {ex.Message}"

    /// <summary>Semantic IR comparator supporting Morphir IR v3 and v4 equivalence rules.</summary>
    let compareIrSemantic (irVersion: string option) (expected: byte array) (actual: byte array) : Result<unit, string> =
        compareIrSemanticForNode irVersion None expected actual

    let private encodeIonAtom (text: string) : string =
        $"{text.Length}:{text};"

    let private encodeIonSymbol (sym: IonSymbol) : string =
        match sym with
        | IonSymbol.Zero -> "Z;"
        | IonSymbol.Text s -> "T" + encodeIonAtom s

    let rec private canonicalIonKey (value: IonValue) : string =
        let ann =
            $"A{value.Annotations.Length}:"
            + String.Concat(value.Annotations |> List.map encodeIonSymbol)

        let body =
            match value.Data with
            | IonData.Null nt -> $"N:{nt};"
            | IonData.Bool b -> if b then "B:1;" else "B:0;"
            | IonData.Int i -> $"I:{i.ToString(CultureInfo.InvariantCulture)};"
            | IonData.Float f -> $"F:{BitConverter.DoubleToInt64Bits(f.Value).ToString(CultureInfo.InvariantCulture)};"
            | IonData.Decimal d ->
                $"D:{d.Coefficient.ToString(CultureInfo.InvariantCulture)}:{d.Scale.ToString(CultureInfo.InvariantCulture)}:{if d.IsNegativeZero then 1 else 0};"
            | IonData.Timestamp t -> "TS:" + encodeIonAtom t.Text
            | IonData.Symbol s -> "SY:" + encodeIonSymbol s
            | IonData.String s -> "ST:" + encodeIonAtom s
            | IonData.Clob bs -> $"CL:{bs.Length}:{Convert.ToHexStringLower bs};"
            | IonData.Blob bs -> $"BL:{bs.Length}:{Convert.ToHexStringLower bs};"
            | IonData.List items ->
                $"LI:{items.Length}:" + String.Concat(items |> List.map canonicalIonKey) + ";"
            | IonData.Sexp items ->
                $"SE:{items.Length}:" + String.Concat(items |> List.map canonicalIonKey) + ";"
            | IonData.Struct fields ->
                let sorted =
                    fields
                    |> List.map (fun (k, v) -> encodeIonSymbol k, canonicalIonKey v)
                    |> List.sortWith (fun (k1, v1) (k2, v2) ->
                        let c = StringComparer.Ordinal.Compare(k1, k2)
                        if c <> 0 then c else StringComparer.Ordinal.Compare(v1, v2))
                    |> List.map (fun (k, v) -> k + v)

                $"SR:{sorted.Length}:" + String.Concat sorted + ";"

        ann + body

    let rec private canonicalizeIon (value: IonValue) : IonValue =
        let data =
            match value.Data with
            | IonData.List items -> IonData.List(items |> List.map canonicalizeIon)
            | IonData.Sexp items -> IonData.Sexp(items |> List.map canonicalizeIon)
            | IonData.Struct fields ->
                let sorted =
                    fields
                    |> List.map (fun (k, v) -> k, canonicalizeIon v)
                    |> List.sortWith (fun (k1, v1) (k2, v2) ->
                        let c = StringComparer.Ordinal.Compare(encodeIonSymbol k1, encodeIonSymbol k2)

                        if c <> 0 then
                            c
                        else
                            StringComparer.Ordinal.Compare(canonicalIonKey v1, canonicalIonKey v2))

                IonData.Struct sorted
            | other -> other

        { value with Data = data }

    /// <summary>Ion data-model comparator (supports Ion text and binary).</summary>
    let compareIon (expected: byte array) (actual: byte array) : Result<unit, string> =
        match IonReader.read IonReadLimits.defaults (ReadOnlyMemory expected) with
        | Error err -> Error $"Expected Ion payload is invalid: {IonReadError.describe err}"
        | Ok expValues ->
            match IonReader.read IonReadLimits.defaults (ReadOnlyMemory actual) with
            | Error err -> Error $"Actual Ion output is invalid: {IonReadError.describe err}"
            | Ok actValues ->
                let cExp = expValues |> List.map canonicalizeIon
                let cAct = actValues |> List.map canonicalizeIon

                if cExp = cAct then
                    Ok()
                else
                    let expStr = String.Join("\n", cExp |> List.map canonicalIonKey)
                    let actStr = String.Join("\n", cAct |> List.map canonicalIonKey)
                    Error(lineDiff expStr actStr)

    /// <summary>Diagnostic expectation comparator.</summary>
    let compareDiagnostic
        (expectedBytes: byte array)
        (observed: ObservedDiagnostic list)
        (actualFileBytes: byte array option)
        : Result<unit, string> =
        try
            use expDoc = JsonDocument.Parse expectedBytes
            let root = expDoc.RootElement

            if root.ValueKind <> JsonValueKind.Object then
                Error "Expected diagnostic payload must be a JSON object."
            else
                let readOpt (name: string) =
                    match root.TryGetProperty name with
                    | true, v when v.ValueKind = JsonValueKind.String -> Some(v.GetString() |> Option.ofObj |> Option.defaultValue "")
                    | _ -> None

                let expCode = readOpt "code"
                let expStage = readOpt "stage"
                let expCursor = readOpt "cursor"
                let expMessage = readOpt "message"

                let parseDiagsFromBytes (bytes: byte array) : ObservedDiagnostic list =
                    try
                        use d = JsonDocument.Parse bytes

                        let parseOne (el: JsonElement) =
                            if el.ValueKind <> JsonValueKind.Object then
                                None
                            else
                                let getS (n: string) =
                                    match el.TryGetProperty n with
                                    | true, v when v.ValueKind = JsonValueKind.String -> Option.ofObj (v.GetString())
                                    | _ -> None

                                match getS "code" with
                                | Some code ->
                                    Some
                                        {
                                            Code = code
                                            Stage = getS "stage"
                                            Cursor = getS "cursor"
                                            Message = getS "message" |> Option.defaultValue ""
                                        }
                                | None -> None

                        if d.RootElement.ValueKind = JsonValueKind.Array then
                            [
                                for item in d.RootElement.EnumerateArray() do
                                    match parseOne item with
                                    | Some x -> yield x
                                    | None -> ()
                            ]
                        else
                            match parseOne d.RootElement with
                            | Some x -> [ x ]
                            | None -> []
                    with _ ->
                        []

                let candidates =
                    if not (List.isEmpty observed) then
                        observed
                    else
                        match actualFileBytes with
                        | Some bs -> parseDiagsFromBytes bs
                        | None -> []

                let matches (d: ObservedDiagnostic) =
                    let codeOk =
                        match expCode with
                        | None -> true
                        | Some c -> String.Equals(d.Code, c, StringComparison.Ordinal)

                    let stageOk =
                        match expStage with
                        | None -> true
                        | Some s -> d.Stage = Some s

                    let cursorOk =
                        match expCursor with
                        | None -> true
                        | Some c -> d.Cursor = Some c

                    let messageOk =
                        match expMessage with
                        | None -> true
                        | Some m -> d.Message.Contains(m, StringComparison.Ordinal)

                    codeOk && stageOk && cursorOk && messageOk

                if candidates |> List.exists matches then
                    Ok()
                else
                    let expectedSummary = Encoding.UTF8.GetString(expectedBytes).Trim()

                    let actualSummary =
                        if List.isEmpty candidates then
                            "(none)"
                        else
                            candidates
                            |> List.map (fun d ->
                                let stage = d.Stage |> Option.defaultValue "null"
                                let cursor = d.Cursor |> Option.defaultValue "null"
                                $"{{ code=\"{d.Code}\", stage={stage}, cursor={cursor}, message=\"{d.Message}\" }}")
                            |> fun xs -> String.Join("; ", xs)

                    Error(boundDiff $"Diagnostic expectation not satisfied.\n- expected: {expectedSummary}\n+ observed: {actualSummary}")
        with :? JsonException as ex ->
            Error $"Expected diagnostic payload is not valid JSON: {ex.Message}"

/// <summary>Result of preparing an isolated workspace for inverted-control bindings.</summary>
type PrepareResult =
    {
        WorkDir: string
        IndexPath: string
        Index: PreparedIndex
    }

    override this.ToString() = $"Prepared {this.Index.Cases.Length} cases in {this.WorkDir}"

/// <summary>Inverted-control <c>prepare</c> and independent <c>verify</c> operations.</summary>
[<RequireQualifiedAccess>]
module MckWorkspace =
    /// <summary>
    /// Prepares an isolated workspace containing a path-only <c>index.json</c> and raw <c>in/&lt;caseId&gt;/...</c>
    /// files for all cases matching <paramref name="claims"/> (or all kit cases when <paramref name="includeUnclaimed"/>
    /// is <c>true</c> for under-claim probing), stripping all <c>#!expect</c> data while keeping <paramref name="claims"/> unchanged.
    /// </summary>
    [<CompiledName("PrepareWithMode")>]
    let prepareWithMode
        (
            kit: LoadedMckKit,
            claims: CapabilityClaimSet,
            outDir: string,
            includeUnclaimed: bool
        ) : Result<PrepareResult, string> =
        let required =
            kit.AllCases
            |> List.filter (fun c -> CapabilityResolution.isCaseRequired claims c.Meta.Requires)

        if List.isEmpty required then
            Error "No cases were selected by the provided capability claims."
        else
            let selected = if includeUnclaimed then kit.AllCases else required
            let fullOut = Path.GetFullPath outDir
            let inRoot = Path.Combine(fullOut, "in")
            let actualRoot = Path.Combine(fullOut, "actual")
            let obsPath = Path.Combine(fullOut, "observations.json")

            if Directory.Exists inRoot then
                Directory.Delete(inRoot, recursive = true)

            if Directory.Exists actualRoot then
                Directory.Delete(actualRoot, recursive = true)

            if File.Exists obsPath then
                File.Delete obsPath

            Directory.CreateDirectory inRoot |> ignore

            let preparedCases = ResizeArray<PreparedCase>()
            let mutable err: string option = None

            for c in selected do
                if err.IsNone then
                    let caseInputs = ResizeArray<PreparedInputFile>()

                    for inp in c.Inputs do
                        if err.IsNone then
                            match MckParser.materializePayloadBytes kit.KitRoot inp with
                            | Error msg -> err <- Some $"Case '{c.Id.Value}' input '{inp.Path}': {msg}"
                            | Ok bytes ->
                                let relMat = $"in/{c.Id.Value}/{inp.Path}"
                                let fullMat = Path.GetFullPath(Path.Combine(fullOut, relMat.Replace('/', Path.DirectorySeparatorChar)))

                                if not (MckParser.isPathConfined inRoot fullMat) then
                                    err <- Some $"Case '{c.Id.Value}' input '{inp.Path}' escapes workspace in/ directory."
                                else
                                    match Path.GetDirectoryName fullMat with
                                    | null -> ()
                                    | dir -> Directory.CreateDirectory dir |> ignore

                                    File.WriteAllBytes(fullMat, bytes)

                                    caseInputs.Add
                                        {
                                            LogicalPath = inp.Path
                                            MaterializedPath = relMat
                                            Encoding = inp.Encoding
                                        }

                    if err.IsNone then
                        preparedCases.Add
                            {
                                CaseId = c.Id.Value
                                Title = c.Title
                                Requires = c.Meta.Requires
                                Operation = c.Meta.Operation
                                Driver = c.Meta.Driver
                                Node = c.Meta.Node
                                IrVersion = c.Meta.IrVersion
                                Parameters = c.Meta.Parameters
                                Inputs = List.ofSeq caseInputs
                            }

            match err with
            | Some msg -> Error msg
            | None ->
                let index: PreparedIndex =
                    {
                        Schema = MckContract.IndexSchemaUrl
                        KitDigest = kit.KitDigest
                        Claims = claims
                        Cases = List.ofSeq preparedCases
                    }

                let indexPath = Path.Combine(fullOut, "index.json")
                MckJsonCodec.writeFileAtomic (indexPath, MckJsonCodec.serializePreparedIndex index)

                Ok
                    {
                        WorkDir = fullOut
                        IndexPath = indexPath
                        Index = index
                    }

    /// <summary>
    /// Prepares an isolated workspace containing a path-only <c>index.json</c> and raw <c>in/&lt;caseId&gt;/...</c>
    /// files for all cases matching <paramref name="claims"/>, stripping all <c>#!expect</c> data.
    /// </summary>
    [<CompiledName("Prepare")>]
    let prepare (kit: LoadedMckKit, claims: CapabilityClaimSet, outDir: string) : Result<PrepareResult, string> =
        prepareWithMode (kit, claims, outDir, false)

    /// <summary>Resolves an observation output path strictly confined under <c>&lt;work&gt;/actual/</c>, walking all ancestors for symlink escapes.</summary>
    let private resolveConfinedActualPath (workDir: string) (relPath: string) : Result<string, string> =
        match MckParser.validateRelativePath relPath with
        | Error msg -> Error $"Path confinement error for '{relPath}': {msg}"
        | Ok clean ->
            if not (clean.StartsWith("actual/", StringComparison.Ordinal)) && clean <> "actual" then
                Error $"Path confinement error: '{relPath}' must reside under 'actual/'."
            else
                let fullWork = Path.GetFullPath workDir
                let actualRoot = Path.GetFullPath(Path.Combine(fullWork, "actual"))
                let fullTarget = Path.GetFullPath(Path.Combine(fullWork, clean.Replace('/', Path.DirectorySeparatorChar)))

                if not (MckParser.isPathConfined actualRoot fullTarget) && fullTarget <> actualRoot then
                    Error $"Path confinement error: '{relPath}' escapes '{actualRoot}'."
                else
                    // Ensure actualRoot itself is not a symlink escaping workDir, and no ancestor/target under actualRoot escapes actualRoot.
                    MckParser.checkNoSymlinkEscape fullWork actualRoot
                    |> Result.bind (fun () -> MckParser.checkNoSymlinkEscape actualRoot fullTarget)
                    |> Result.mapError (fun msg -> $"Path confinement error: {msg}")
                    |> Result.map (fun () -> fullTarget)

    /// <summary>Maximum byte size for structured verifier inputs (observations.json and JSON/IR/Ion/diagnostic actual files).</summary>
    let [<Literal>] private MaxVerifierStructuredBytes = 16L * 1024L * 1024L

    let private readBoundedFileBytes (maxBytes: int64) (label: string) (fullPath: string) : Result<byte array, string> =
        use stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read)

        if stream.CanSeek && stream.Length > maxBytes then
            Error $"{label} is {stream.Length} bytes, exceeding the verifier limit of {maxBytes} bytes."
        else
            let initialCap =
                if stream.CanSeek then
                    int (min stream.Length 65536L)
                else
                    4096

            use buffer = new MemoryStream(initialCap)
            let chunk = Array.zeroCreate<byte> 65536
            let mutable total = 0L
            let mutable exceeded = false
            let mutable reading = true

            while reading do
                let read = stream.Read(chunk, 0, chunk.Length)

                if read = 0 then
                    reading <- false
                else
                    total <- total + int64 read

                    if total > maxBytes then
                        exceeded <- true
                        reading <- false
                    else
                        buffer.Write(chunk, 0, read)

            if exceeded then
                Error $"{label} exceeds the verifier limit of {maxBytes} bytes."
            else
                Ok(buffer.ToArray())

    let private compareExactFile (expected: byte array) (actualPath: string) : Result<unit, string> =
        use stream = new FileStream(actualPath, FileMode.Open, FileAccess.Read, FileShare.Read)

        if stream.CanSeek && stream.Length <> int64 expected.Length then
            if stream.Length <= MaxVerifierStructuredBytes && int64 expected.Length <= MaxVerifierStructuredBytes then
                match readBoundedFileBytes MaxVerifierStructuredBytes "Actual output file" actualPath with
                | Ok actBytes -> MckComparators.compareExact expected actBytes
                | Error msg -> Error msg
            else
                Error
                    $"Actual output file size ({stream.Length} bytes) differs from expected exact size ({expected.Length} bytes)."
        else
            let chunk = Array.zeroCreate<byte> 65536
            let mutable offset = 0
            let mutable mismatchAt: int option = None
            let mutable extraBytes = false
            let mutable reading = true

            while reading do
                let read = stream.Read(chunk, 0, chunk.Length)

                if read = 0 then
                    reading <- false
                elif offset + read > expected.Length then
                    extraBytes <- true
                    reading <- false
                else
                    let expectedSpan = ReadOnlySpan<byte>(expected, offset, read)
                    let actualSpan = ReadOnlySpan<byte>(chunk, 0, read)

                    if not (expectedSpan.SequenceEqual actualSpan) then
                        let mutable i = 0

                        while i < read && expected[offset + i] = chunk[i] do
                            i <- i + 1

                        mismatchAt <- Some(offset + i)
                        reading <- false
                    else
                        offset <- offset + read

            match mismatchAt, extraBytes with
            | None, false when offset = expected.Length -> Ok()
            | None, false ->
                if int64 expected.Length <= MaxVerifierStructuredBytes then
                    match readBoundedFileBytes MaxVerifierStructuredBytes "Actual output file" actualPath with
                    | Ok actBytes -> MckComparators.compareExact expected actBytes
                    | Error msg -> Error msg
                else
                    Error $"Actual output file ended early at {offset} bytes (expected {expected.Length} bytes)."
            | _, true ->
                if int64 expected.Length <= MaxVerifierStructuredBytes then
                    match readBoundedFileBytes MaxVerifierStructuredBytes "Actual output file" actualPath with
                    | Ok actBytes -> MckComparators.compareExact expected actBytes
                    | Error msg -> Error msg
                else
                    Error $"Actual output file exceeds expected exact size ({expected.Length} bytes)."
            | Some pos, false ->
                if int64 expected.Length <= MaxVerifierStructuredBytes then
                    match readBoundedFileBytes MaxVerifierStructuredBytes "Actual output file" actualPath with
                    | Ok actBytes -> MckComparators.compareExact expected actBytes
                    | Error msg -> Error msg
                else
                    Error $"Exact binary mismatch at byte offset {pos} (expected {expected.Length} bytes)."

    let private gradeCase
        (kit: LoadedMckKit)
        (workDir: string)
        (caseItem: MckCase)
        (record: ObservationRecord)
        : Result<unit, string * string option> =
        // Timeout and SandboxRefused are always runner/target errors
        match record.Status with
        | ObservationStatus.Timeout ->
            let msg = record.ErrorMessage |> Option.defaultValue "Case execution timed out."
            Error(msg, None)
        | ObservationStatus.SandboxRefused ->
            let msg = record.ErrorMessage |> Option.defaultValue "Sandbox refused operation."
            Error(msg, None)
        | _ ->
            let hasOnlyDiagnosticExpects =
                not (List.isEmpty caseItem.Expectations)
                && caseItem.Expectations
                   |> List.forall (fun e -> e.Compare = Some CompareMode.Diagnostic)

            if record.Status = ObservationStatus.Error && not hasOnlyDiagnosticExpects then
                let msg = record.ErrorMessage |> Option.defaultValue "Target reported an execution error."
                Error(msg, None)
            elif List.isEmpty caseItem.Expectations then
                Ok()
            else
                let nonDiagCount =
                    caseItem.Expectations
                    |> List.filter (fun e -> e.Compare <> Some CompareMode.Diagnostic)
                    |> List.length

                let rec checkExpects (remaining: PayloadBlock list) : Result<unit, string * string option> =
                    match remaining with
                    | [] -> Ok()
                    | exp :: tail ->
                        match MckParser.materializePayloadBytes kit.KitRoot exp with
                        | Error msg -> Error($"Failed to materialize expectation '{exp.Path}': {msg}", None)
                        | Ok expBytes ->
                            let mode = exp.Compare |> Option.defaultValue CompareMode.Exact

                            let tryResolveActualFile () : Result<string option, string> =
                                // Priority: outputDir/<exp.Path>, then outputPath (if single non-diag expect), then actual/<caseId>/<exp.Path>
                                let rel =
                                    match record.OutputDir with
                                    | Some outDir -> $"{outDir.TrimEnd('/')}/{exp.Path}"
                                    | None ->
                                        match record.OutputPath with
                                        | Some outPath when nonDiagCount <= 1 -> outPath
                                        | _ -> $"actual/{caseItem.Id.Value}/{exp.Path}"

                                resolveConfinedActualPath workDir rel
                                |> Result.map (fun full -> if File.Exists full then Some full else None)

                            let tryReadBoundedActualBytes () : Result<byte array option, string> =
                                match tryResolveActualFile () with
                                | Error msg -> Error msg
                                | Ok None -> Ok None
                                | Ok(Some full) ->
                                    readBoundedFileBytes MaxVerifierStructuredBytes $"Actual output file '{exp.Path}'" full
                                    |> Result.map Some

                            match mode with
                            | CompareMode.Diagnostic ->
                                match tryReadBoundedActualBytes () with
                                | Error msg -> Error(msg, None)
                                | Ok maybeBytes ->
                                    match MckComparators.compareDiagnostic expBytes record.Diagnostics maybeBytes with
                                    | Ok() -> checkExpects tail
                                    | Error diff -> Error($"Diagnostic mismatch for '{exp.Path}'.", Some diff)
                            | CompareMode.Exact ->
                                match tryResolveActualFile () with
                                | Error msg -> Error(msg, None)
                                | Ok None ->
                                    Error($"Missing actual output file for expectation '{exp.Path}'.", None)
                                | Ok(Some fullPath) ->
                                    match compareExactFile expBytes fullPath with
                                    | Ok() -> checkExpects tail
                                    | Error diff ->
                                        Error($"Output mismatch for '{exp.Path}' (compare={mode.WireValue}).", Some diff)
                            | _ ->
                                match tryReadBoundedActualBytes () with
                                | Error msg -> Error(msg, None)
                                | Ok None ->
                                    Error($"Missing actual output file for expectation '{exp.Path}'.", None)
                                | Ok(Some actBytes) ->
                                    let cmpRes =
                                        match mode with
                                        | CompareMode.Json -> MckComparators.compareJson expBytes actBytes
                                        | CompareMode.IrSemantic ->
                                            let effectiveNode =
                                                match caseItem.Meta.Node with
                                                | Some _ as explicit -> explicit
                                                | None ->
                                                    let inferred =
                                                        caseItem.Meta.Requires
                                                        |> List.choose (fun cap ->
                                                            if cap.Value.EndsWith(".single.value", StringComparison.Ordinal) then Some "Value"
                                                            elif cap.Value.EndsWith(".single.type", StringComparison.Ordinal) then Some "Type"
                                                            elif cap.Value.EndsWith(".single.pattern", StringComparison.Ordinal) then Some "Pattern"
                                                            elif cap.Value.EndsWith(".single.name", StringComparison.Ordinal) then Some "Naming"
                                                            elif cap.Value.EndsWith(".single.definition", StringComparison.Ordinal) then Some "Definition"
                                                            elif cap.Value.EndsWith(".single.distribution", StringComparison.Ordinal) then Some "Distribution"
                                                            else None)
                                                        |> List.distinct

                                                    match inferred with
                                                    | [ single ] -> Some single
                                                    | _ -> None

                                            MckComparators.compareIrSemanticForNode caseItem.Meta.IrVersion effectiveNode expBytes actBytes
                                        | CompareMode.Ion -> MckComparators.compareIon expBytes actBytes
                                        | CompareMode.Exact
                                        | CompareMode.Diagnostic -> Ok()

                                    match cmpRes with
                                    | Ok() -> checkExpects tail
                                    | Error diff ->
                                        Error($"Output mismatch for '{exp.Path}' (compare={mode.WireValue}).", Some diff)

                checkExpects caseItem.Expectations

    let private claimsMatch (expected: CapabilityClaimSet) (actual: CapabilityClaimSet) : bool =
        let normalize (ids: CapabilityId list) =
            ids |> List.map (fun c -> c.Value) |> Set.ofList

        normalize expected.Include = normalize actual.Include
        && normalize expected.Exclude = normalize actual.Exclude

    /// <summary>
    /// Independently reloads and verifies <c>&lt;work&gt;/observations.json</c> against <paramref name="kit"/>,
    /// checks digest, optional requested claims, inventory, and path confinement, grades every case, and optionally writes <c>report.json</c>.
    /// </summary>
    [<CompiledName("VerifyWithExpectedClaims")>]
    let verifyWithExpectedClaims
        (
            kit: LoadedMckKit,
            workDir: string,
            checkUnderclaims: bool,
            reportPath: string | null,
            expectedClaims: CapabilityClaimSet option
        ) : Result<VerificationReport, string> =
        let fullWork = Path.GetFullPath workDir
        let obsPath = Path.Combine(fullWork, "observations.json")

        if not (File.Exists obsPath) then
            Error $"Observations file '{obsPath}' does not exist."
        else
            match readBoundedFileBytes MaxVerifierStructuredBytes "Observations file" obsPath |> Result.bind MckJsonCodec.parseObservations with
            | Error msg -> Error msg
            | Ok obs ->
                if obs.KitDigest <> kit.KitDigest then
                    Error $"Kit digest mismatch: observations recorded '{obs.KitDigest}', kit digest is '{kit.KitDigest}'."
                elif
                    match expectedClaims with
                    | Some expected -> not (claimsMatch expected obs.Claims)
                    | None -> false
                then
                    Error "Observations claims do not match the requested capability claims."
                else
                    // Check duplicate case IDs & pre-validate all outputPath / outputDir confinement BEFORE reading any files
                    let byCaseId = Dictionary<string, ObservationRecord>(StringComparer.Ordinal)
                    let mutable preError: string option = None

                    for record in obs.Records do
                        if preError.IsNone then
                            if not (byCaseId.TryAdd(record.CaseId, record)) then
                                preError <- Some $"Duplicate observation record for case '{record.CaseId}'."
                            else
                                match record.OutputPath with
                                | Some p ->
                                    match resolveConfinedActualPath fullWork p with
                                    | Error msg -> preError <- Some msg
                                    | Ok _ -> ()
                                | None -> ()

                                if preError.IsNone then
                                    match record.OutputDir with
                                    | Some d ->
                                        match resolveConfinedActualPath fullWork d with
                                        | Error msg -> preError <- Some msg
                                        | Ok _ -> ()
                                    | None -> ()

                    match preError with
                    | Some msg -> Error msg
                    | None ->
                        let results = ResizeArray<CaseResult>()

                        for c in kit.AllCases do
                            let isRequired = CapabilityResolution.isCaseRequired obs.Claims c.Meta.Requires
                            let caseIdText = c.Id.Value

                            match isRequired, byCaseId.TryGetValue caseIdText with
                            | true, (false, _) ->
                                results.Add
                                    {
                                        CaseId = caseIdText
                                        Requires = c.Meta.Requires
                                        Verdict = CaseVerdict.Fail
                                        Message = Some $"Missing required observation for case '{caseIdText}'."
                                        Diff = None
                                        Diagnostics = []
                                    }
                            | true, (true, record) ->
                                match gradeCase kit fullWork c record with
                                | Ok() ->
                                    results.Add
                                        {
                                            CaseId = caseIdText
                                            Requires = c.Meta.Requires
                                            Verdict = CaseVerdict.Pass
                                            Message = None
                                            Diff = None
                                            Diagnostics = record.Diagnostics
                                        }
                                | Error(msg, diff) ->
                                    let verdict =
                                        match record.Status with
                                        | ObservationStatus.Timeout
                                        | ObservationStatus.SandboxRefused -> CaseVerdict.Error
                                        | ObservationStatus.Error when diff.IsNone -> CaseVerdict.Error
                                        | _ -> CaseVerdict.Fail

                                    results.Add
                                        {
                                            CaseId = caseIdText
                                            Requires = c.Meta.Requires
                                            Verdict = verdict
                                            Message = Some msg
                                            Diff = diff
                                            Diagnostics = record.Diagnostics
                                        }
                            | false, (true, record) when checkUnderclaims ->
                                match gradeCase kit fullWork c record with
                                | Ok() ->
                                    results.Add
                                        {
                                            CaseId = caseIdText
                                            Requires = c.Meta.Requires
                                            Verdict = CaseVerdict.UnderClaim
                                            Message = Some $"Unclaimed case '{caseIdText}' passed; claim exclusion may be stale."
                                            Diff = None
                                            Diagnostics = record.Diagnostics
                                        }
                                | Error _ ->
                                    results.Add
                                        {
                                            CaseId = caseIdText
                                            Requires = c.Meta.Requires
                                            Verdict = CaseVerdict.NotClaimed
                                            Message = None
                                            Diff = None
                                            Diagnostics = record.Diagnostics
                                        }
                            | false, _ ->
                                results.Add
                                    {
                                        CaseId = caseIdText
                                        Requires = c.Meta.Requires
                                        Verdict = CaseVerdict.NotClaimed
                                        Message = None
                                        Diff = None
                                        Diagnostics = []
                                    }

                        let resultList = List.ofSeq results

                        let summary: VerificationSummary =
                            {
                                Total = resultList.Length
                                Passed = resultList |> List.filter (fun r -> r.Verdict = CaseVerdict.Pass) |> List.length
                                Failed = resultList |> List.filter (fun r -> r.Verdict = CaseVerdict.Fail) |> List.length
                                NotClaimed = resultList |> List.filter (fun r -> r.Verdict = CaseVerdict.NotClaimed) |> List.length
                                Errors = resultList |> List.filter (fun r -> r.Verdict = CaseVerdict.Error) |> List.length
                                UnderClaims = resultList |> List.filter (fun r -> r.Verdict = CaseVerdict.UnderClaim) |> List.length
                            }

                        // Capability rollups for all capabilities referenced in the kit
                        let allCapIds =
                            kit.AllCases
                            |> List.collect (fun c -> c.Meta.Requires)
                            |> List.distinct
                            |> List.sort

                        let capabilities =
                            allCapIds
                            |> List.map (fun capId ->
                                let claimed = CapabilityResolution.isClaimed obs.Claims capId
                                let relevant = resultList |> List.filter (fun r -> List.contains capId r.Requires)

                                let reqCases =
                                    relevant
                                    |> List.filter (fun r -> CapabilityResolution.isCaseRequired obs.Claims r.Requires)

                                let passed = reqCases |> List.filter (fun r -> r.Verdict = CaseVerdict.Pass) |> List.length

                                let failed =
                                    reqCases
                                    |> List.filter (fun r -> r.Verdict = CaseVerdict.Fail || r.Verdict = CaseVerdict.Error)
                                    |> List.length

                                let skipped =
                                    relevant
                                    |> List.filter (fun r -> r.Verdict = CaseVerdict.NotClaimed)
                                    |> List.length

                                let underClaims =
                                    relevant
                                    |> List.filter (fun r -> r.Verdict = CaseVerdict.UnderClaim)
                                    |> List.length

                                let capSummary =
                                    {
                                        Id = capId
                                        Claimed = claimed
                                        RequiredCount = reqCases.Length
                                        PassedCount = passed
                                        FailedCount = failed
                                        SkippedCount = if claimed then 0 else skipped
                                        UnderClaimCount = underClaims
                                        Qualified = false
                                    }

                                { capSummary with
                                    Qualified = MckContractRules.isCapabilityQualified capSummary
                                })

                        let qualified = MckContractRules.isReportQualified summary

                        let report: VerificationReport =
                            {
                                Schema = MckContract.ReportSchemaUrl
                                ContractFamilyVersion = MckContract.ContractFamilyVersion
                                KitDigest = kit.KitDigest
                                Target = obs.Target
                                Claims = obs.Claims
                                Qualified = qualified
                                Summary = summary
                                Capabilities = capabilities
                                Results = resultList
                            }

                        match reportPath with
                        | null -> ()
                        | p when String.IsNullOrWhiteSpace p -> ()
                        | p -> MckJsonCodec.writeFileAtomic (p, MckJsonCodec.serializeReport report)

                        Ok report

    /// <summary>
    /// Independently reloads and verifies <c>&lt;work&gt;/observations.json</c> against <paramref name="kit"/>,
    /// checks digest, inventory, and path confinement, grades every case, and optionally writes <c>report.json</c>.
    /// </summary>
    [<CompiledName("Verify")>]
    let verify
        (
            kit: LoadedMckKit,
            workDir: string,
            checkUnderclaims: bool,
            reportPath: string | null
        ) : Result<VerificationReport, string> =
        verifyWithExpectedClaims (kit, workDir, checkUnderclaims, reportPath, None)
