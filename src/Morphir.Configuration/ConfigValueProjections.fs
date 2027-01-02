namespace Morphir.Configuration

open System
open System.Collections.Generic
open System.Diagnostics.CodeAnalysis
open System.Globalization
open System.Runtime.InteropServices
open System.Text.Json

/// <summary>Why a configured value cannot be sent as JSON. Its text says what the value is, for messages.</summary>
[<RequireQualifiedAccess>]
type JsonRefusalKind =
    /// <summary>A date, a time or both.</summary>
    | DateOrTime
    /// <summary>A reference to a secret, which the host does not resolve or send.</summary>
    | SecretReference
    /// <summary>An infinite number or not a number.</summary>
    | NumberNotFinite

    override this.ToString() =
        match this with
        | DateOrTime -> "a date or time"
        | SecretReference -> "a secret reference"
        | NumberNotFinite -> "a number that is not finite"

/// <summary>
/// A configured value that cannot be sent as JSON, for C# callers: its key path, one item for each key, and what the value
/// is, for messages. The value itself is not here, because it can be a secret reference.
/// </summary>
[<Sealed>]
type JsonRefusal internal (keyPath: string list, kind: JsonRefusalKind) =

    /// <summary>The key path below the value that was read. An item of an array has the key path of the array.</summary>
    member _.KeyPath: IReadOnlyList<string> = Array.ofList keyPath

    /// <summary>What the value is.</summary>
    member _.Kind: JsonRefusalKind = kind

    override _.ToString() = String.concat "." keyPath + ": " + kind.ToString()

module private JsonForm =

    let rec refusals (path: string list) (value: ConfigValue) : (string list * JsonRefusalKind) list =
        match value with
        | ConfigValue.Null
        | ConfigValue.String _
        | ConfigValue.Boolean _
        | ConfigValue.Integer _
        | ConfigValue.BigInteger _ -> []
        | ConfigValue.Number number -> if Double.IsFinite number then [] else [ path, JsonRefusalKind.NumberNotFinite ]
        | ConfigValue.Temporal _ -> [ path, JsonRefusalKind.DateOrTime ]
        | ConfigValue.SecretReference _ -> [ path, JsonRefusalKind.SecretReference ]
        | ConfigValue.Array items -> items |> List.collect (refusals [] >> List.map (fun (_, kind) -> path, kind)) |> List.distinct
        | ConfigValue.Object members ->
            members
            |> Map.toList
            |> List.collect (fun (key, child) -> refusals (path @ [ key ]) child)

    /// Writes a value that has no refusal.
    let rec write (writer: Utf8JsonWriter) (value: ConfigValue) : unit =
        match value with
        | ConfigValue.Null -> writer.WriteNullValue()
        | ConfigValue.String text -> writer.WriteStringValue text
        | ConfigValue.Boolean flag -> writer.WriteBooleanValue flag
        | ConfigValue.Integer number -> writer.WriteNumberValue number
        | ConfigValue.BigInteger number -> writer.WriteRawValue(number.ToString CultureInfo.InvariantCulture)
        | ConfigValue.Number number -> writer.WriteNumberValue number
        | ConfigValue.Array items ->
            writer.WriteStartArray()
            items |> List.iter (write writer)
            writer.WriteEndArray()
        | ConfigValue.Object members ->
            writer.WriteStartObject()

            members
            |> Map.iter (fun key child ->
                writer.WritePropertyName key
                write writer child)

            writer.WriteEndObject()
        | ConfigValue.Temporal _
        | ConfigValue.SecretReference _ -> invalidOp "The value has no JSON form."

    let element (value: ConfigValue) : JsonElement =
        use stream = new System.IO.MemoryStream()

        do
            use writer = new Utf8JsonWriter(stream)
            write writer value

        use document = JsonDocument.Parse(ReadOnlyMemory(stream.ToArray()))
        document.RootElement.Clone()

/// <summary>
/// Typed reads of a <see cref="ConfigValue"/> for C# callers. Each member decides on the union case in F#, with an
/// exhaustive match, so a new case cannot silently pass through a C# type test.
/// </summary>
[<AbstractClass; Sealed>]
type ConfigValueProjections =

    /// <summary>
    /// The value at a key path, for C# callers: one item for each key, so a key may contain a dot (a TOML quoted
    /// key such as <c>codegen."acme.codegen"</c> is the path <c>codegen</c>, <c>acme.codegen</c>). False when no value
    /// is there.
    /// </summary>
    static member TryFind(root: ConfigValue, path: IReadOnlyList<string>, [<Out; MaybeNullWhen(false)>] value: byref<ConfigValue>) : bool =
        match ConfigTree.tryFind (List.ofSeq path) root with
        | Some found ->
            value <- found
            true
        | None ->
            value <- Unchecked.defaultof<_>
            false

    /// <summary>The origin of the value at a key path (see <see cref="TryFind"/>), for C# callers. False when none is recorded.</summary>
    static member TryFindOrigin
        (
            origins: Map<string list, ValueOrigin>,
            path: IReadOnlyList<string>,
            [<Out; MaybeNullWhen(false)>] origin: byref<ValueOrigin>
        ) : bool =
        match Map.tryFind (List.ofSeq path) origins with
        | Some found ->
            origin <- found
            true
        | None ->
            origin <- Unchecked.defaultof<_>
            false

    /// <summary>
    /// The origin of a value at a key path that a configuration file of <paramref name="resolution"/> sets, for C#
    /// callers, which pass the resolution and never hold its F# map: the key's own origin, or, for a nonempty table whose
    /// origins are on the keys below it, the first such key in key order. An origin of the defaults is not configured.
    /// False when no file sets the value.
    /// </summary>
    static member TryFindConfiguredOrigin
        (
            resolution: DocumentResolution,
            path: IReadOnlyList<string>,
            [<Out; MaybeNullWhen(false)>] origin: byref<ValueOrigin>
        ) : bool =
        let origins = resolution.Origins
        let key = List.ofSeq path
        let configured (found: ValueOrigin) = found.Source.Role <> SourceRole.Defaults

        let below (candidate: string list) =
            List.length candidate > List.length key
            && List.truncate (List.length key) candidate = key

        let own = Map.tryFind key origins |> Option.filter configured

        let found =
            match own with
            | Some _ -> own
            | None ->
                origins
                |> Map.toSeq
                |> Seq.tryFind (fun (candidate, found) -> below candidate && configured found)
                |> Option.map snd

        match found with
        | Some value ->
            origin <- value
            true
        | None ->
            origin <- Unchecked.defaultof<_>
            false

    /// <summary>
    /// Whether the key path of <paramref name="diagnostic"/> is exactly <paramref name="path"/>, one segment for each key,
    /// for C# callers, so that they do not traverse the F# list.
    /// </summary>
    static member IsAt(diagnostic: ConfigDiagnostic, path: IReadOnlyList<string>) : bool =
        diagnostic.KeyPath = List.ofSeq path

    /// <summary>
    /// A key path as TOML writes it, for messages: the keys joined with dots, and a key that is not a bare key
    /// (letters, digits, <c>-</c> and <c>_</c>) in double quotes, for example <c>codegen."acme.codegen".extension</c>.
    /// </summary>
    static member KeyText(path: IReadOnlyList<string>) : string =
        let bare (key: string) =
            key.Length > 0
            && key |> Seq.forall (fun c -> Char.IsAsciiLetterOrDigit c || c = '-' || c = '_')

        path
        |> Seq.map (fun key -> if bare key then key else "\"" + key.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"")
        |> String.concat "."

    /// <summary>The text of a string value. False for every other case.</summary>
    static member TryText(value: ConfigValue, [<Out; MaybeNullWhen(false)>] text: byref<string>) : bool =
        match value with
        | ConfigValue.String item ->
            text <- item
            true
        | ConfigValue.Null
        | ConfigValue.Boolean _
        | ConfigValue.Integer _
        | ConfigValue.BigInteger _
        | ConfigValue.Number _
        | ConfigValue.Temporal _
        | ConfigValue.Array _
        | ConfigValue.Object _
        | ConfigValue.SecretReference _ ->
            text <- Unchecked.defaultof<_>
            false

    /// <summary>
    /// The text of a version setting: a string as written, or an integer in invariant culture (for example
    /// <c>format_version = 4</c>). False for every other case.
    /// </summary>
    static member TryVersionText(value: ConfigValue, [<Out; MaybeNullWhen(false)>] text: byref<string>) : bool =
        match value with
        | ConfigValue.String item ->
            text <- item
            true
        | ConfigValue.Integer item ->
            text <- item.ToString(CultureInfo.InvariantCulture)
            true
        | ConfigValue.Null
        | ConfigValue.Boolean _
        | ConfigValue.BigInteger _
        | ConfigValue.Number _
        | ConfigValue.Temporal _
        | ConfigValue.Array _
        | ConfigValue.Object _
        | ConfigValue.SecretReference _ ->
            text <- Unchecked.defaultof<_>
            false

    /// <summary>
    /// The string items of an array value, in order; items of other kinds are not text and are left out. False when
    /// the value is not an array.
    /// </summary>
    static member TryTextList(value: ConfigValue, [<Out; MaybeNullWhen(false)>] items: byref<IReadOnlyList<string>>) : bool =
        match value with
        | ConfigValue.Array values ->
            items <-
                values
                |> List.choose (fun item ->
                    let mutable text = Unchecked.defaultof<string>
                    if ConfigValueProjections.TryText(item, &text) then Some text else None)
                |> Array.ofList
                :> IReadOnlyList<string>

            true
        | ConfigValue.Null
        | ConfigValue.String _
        | ConfigValue.Boolean _
        | ConfigValue.Integer _
        | ConfigValue.BigInteger _
        | ConfigValue.Number _
        | ConfigValue.Temporal _
        | ConfigValue.Object _
        | ConfigValue.SecretReference _ ->
            items <- Unchecked.defaultof<_>
            false

    /// <summary>
    /// The names of the child tables of an object value, in ordinal order: <c>csharp</c> and <c>fsharp</c> of
    /// <c>[frontend]</c>. A member that is not a table is left out. Empty when the value is not an object.
    /// </summary>
    static member Tables(value: ConfigValue) : IReadOnlyList<string> =
        match value with
        | ConfigValue.Object members ->
            members
            |> Map.toArray
            |> Array.choose (fun (name, child) ->
                match child with
                | ConfigValue.Object _ -> Some name
                | ConfigValue.Null
                | ConfigValue.String _
                | ConfigValue.Boolean _
                | ConfigValue.Integer _
                | ConfigValue.BigInteger _
                | ConfigValue.Number _
                | ConfigValue.Temporal _
                | ConfigValue.Array _
                | ConfigValue.SecretReference _ -> None)
            |> Array.sortWith (fun left right -> String.CompareOrdinal(left, right))
            :> IReadOnlyList<string>
        | ConfigValue.Null
        | ConfigValue.String _
        | ConfigValue.Boolean _
        | ConfigValue.Integer _
        | ConfigValue.BigInteger _
        | ConfigValue.Number _
        | ConfigValue.Temporal _
        | ConfigValue.Array _
        | ConfigValue.SecretReference _ -> Array.empty :> IReadOnlyList<string>

    /// <summary>
    /// The names of the child tables of an object value that hold <paramref name="key"/>, in ordinal order. Empty
    /// when the value is not an object.
    /// </summary>
    static member TablesWithKey(value: ConfigValue, key: string) : IReadOnlyList<string> =
        let holds (child: ConfigValue) =
            match child with
            | ConfigValue.Object table -> table.ContainsKey key
            | ConfigValue.Null
            | ConfigValue.String _
            | ConfigValue.Boolean _
            | ConfigValue.Integer _
            | ConfigValue.BigInteger _
            | ConfigValue.Number _
            | ConfigValue.Temporal _
            | ConfigValue.Array _
            | ConfigValue.SecretReference _ -> false

        match value with
        | ConfigValue.Object tables ->
            tables
            |> Map.toArray
            |> Array.filter (fun (_, child) -> holds child)
            |> Array.map fst
            |> Array.sortWith (fun left right -> String.CompareOrdinal(left, right))
            :> IReadOnlyList<string>
        | ConfigValue.Null
        | ConfigValue.String _
        | ConfigValue.Boolean _
        | ConfigValue.Integer _
        | ConfigValue.BigInteger _
        | ConfigValue.Number _
        | ConfigValue.Temporal _
        | ConfigValue.Array _
        | ConfigValue.SecretReference _ -> Array.empty :> IReadOnlyList<string>

    /// <summary>
    /// The members of a table whose value is a string, a boolean, an integer or a finite number, each as a JSON value, in
    /// ordinal order of the key: <c>"functional"</c>, <c>false</c>, <c>15</c>, <c>0.5</c>. A member of another kind is left
    /// out, and a value that is not a table gives none. A backend option of <c>[codegen.&lt;target&gt;]</c> is read this way.
    /// The JSON is built with no reflection, so the member is safe under Native AOT.
    /// </summary>
    static member ScalarMembers(value: ConfigValue) : IReadOnlyList<KeyValuePair<string, System.Text.Json.JsonElement>> =
        let json (child: ConfigValue) =
            match child with
            | ConfigValue.String text -> Some("\"" + System.Text.Json.JsonEncodedText.Encode(text).ToString() + "\"")
            | ConfigValue.Boolean flag -> Some(if flag then "true" else "false")
            | ConfigValue.Integer number -> Some(number.ToString(CultureInfo.InvariantCulture))
            | ConfigValue.Number number when Double.IsFinite number -> Some(number.ToString("R", CultureInfo.InvariantCulture))
            | ConfigValue.Number _
            | ConfigValue.Null
            | ConfigValue.BigInteger _
            | ConfigValue.Temporal _
            | ConfigValue.Array _
            | ConfigValue.Object _
            | ConfigValue.SecretReference _ -> None

        let element (text: string) =
            use document = System.Text.Json.JsonDocument.Parse text
            document.RootElement.Clone()

        match value with
        | ConfigValue.Object members ->
            members
            |> Map.toArray
            |> Array.sortWith (fun (left, _) (right, _) -> String.CompareOrdinal(left, right))
            |> Array.choose (fun (key, child) -> json child |> Option.map (fun text -> KeyValuePair(key, element text)))
            :> IReadOnlyList<KeyValuePair<string, System.Text.Json.JsonElement>>
        | ConfigValue.Null
        | ConfigValue.String _
        | ConfigValue.Boolean _
        | ConfigValue.Integer _
        | ConfigValue.BigInteger _
        | ConfigValue.Number _
        | ConfigValue.Temporal _
        | ConfigValue.Array _
        | ConfigValue.SecretReference _ -> Array.empty :> IReadOnlyList<KeyValuePair<string, System.Text.Json.JsonElement>>

    /// <summary>
    /// Every member of a table as a JSON value with the same name, in ordinal order of the key, for C# callers: a list is a
    /// JSON array and a table is a JSON object. A member that <paramref name="except"/> names is left out. False, with each
    /// refusal, when a member is or holds a value with no JSON form (a date, a time or a number that is not finite) or a secret
    /// reference, or when <paramref name="value"/> itself is a secret reference. Another value that is not a table has no members.
    /// </summary>
    static member TryJsonMembers
        (
            value: ConfigValue,
            except: IReadOnlyCollection<string>,
            [<Out; MaybeNullWhen(false)>] members: byref<IReadOnlyList<KeyValuePair<string, JsonElement>>>,
            [<Out; MaybeNullWhen(true)>] refusals: byref<IReadOnlyList<JsonRefusal>>
        ) : bool =
        match value with
        | ConfigValue.Object table ->
            let excluded = Set.ofSeq except
            let sent = table |> Map.filter (fun key _ -> not (excluded.Contains key))

            match JsonForm.refusals [] (ConfigValue.Object sent) with
            | [] ->
                members <-
                    sent
                    |> Map.toArray
                    |> Array.sortWith (fun (left, _) (right, _) -> String.CompareOrdinal(left, right))
                    |> Array.map (fun (key, child) -> KeyValuePair(key, JsonForm.element child))

                refusals <- Unchecked.defaultof<_>
                true
            | found ->
                members <- Unchecked.defaultof<_>
                refusals <- found |> List.map JsonRefusal |> Array.ofList
                false
        | ConfigValue.SecretReference _ ->
            members <- Unchecked.defaultof<_>
            refusals <- JsonForm.refusals [] value |> List.map JsonRefusal |> Array.ofList
            false
        | ConfigValue.Null
        | ConfigValue.String _
        | ConfigValue.Boolean _
        | ConfigValue.Integer _
        | ConfigValue.BigInteger _
        | ConfigValue.Number _
        | ConfigValue.Temporal _
        | ConfigValue.Array _ ->
            members <- Array.empty
            refusals <- Unchecked.defaultof<_>
            true
