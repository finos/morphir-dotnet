// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
namespace Morphir.Conformance.MckVNext

open System
open System.Collections.Generic
open System.IO
open System.Net
open System.Text
open Markdig

/// <summary>Standalone offline HTML renderer for <c>.mck</c> living specifications and conformance report overlays.</summary>
[<RequireQualifiedAccess>]
module MckHtmlRenderer =
    let private markdownPipeline =
        MarkdownPipelineBuilder()
            .DisableHtml()
            .UsePipeTables()
            .UseEmphasisExtras()
            .Build()

    let private esc (text: string) : string = WebUtility.HtmlEncode text

    let private slug (text: string) : string =
        let sb = StringBuilder(text.Length)

        for ch in text do
            if Char.IsLetterOrDigit ch || ch = '-' || ch = '_' then
                sb.Append ch |> ignore
            else
                sb.Append '-' |> ignore

        sb.ToString()

    let private renderMarkdown (md: string) : string =
        Markdown.ToHtml(md, markdownPipeline)

    let private canonicalPath (path: string) : string =
        let rec resolveRecursive (depth: int) (p: string) : string =
            let normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath p)

            if depth > 40 then
                normalized
            else
                match Path.GetDirectoryName normalized, Path.GetFileName normalized with
                | null, _ -> normalized
                | "", _ -> normalized
                | _, "" -> normalized
                | parent, name ->
                    let resolvedParent = resolveRecursive (depth + 1) parent
                    let candidate = Path.Combine(resolvedParent, name)

                    try
                        if File.Exists candidate then
                            match FileInfo(candidate).ResolveLinkTarget(returnFinalTarget = true) with
                            | null -> candidate
                            | target -> resolveRecursive (depth + 1) target.FullName
                        elif Directory.Exists candidate then
                            match DirectoryInfo(candidate).ResolveLinkTarget(returnFinalTarget = true) with
                            | null -> candidate
                            | target -> resolveRecursive (depth + 1) target.FullName
                        else
                            match FileInfo(candidate).LinkTarget with
                            | null -> candidate
                            | linkTarget ->
                                let resolved =
                                    if Path.IsPathRooted linkTarget then
                                        linkTarget
                                    else
                                        Path.Combine(resolvedParent, linkTarget)

                                resolveRecursive (depth + 1) resolved
                    with _ ->
                        candidate

        resolveRecursive 0 path

    let private pathsEqual (a: string) (b: string) : bool =
        let cmp =
            if OperatingSystem.IsWindows() then
                StringComparison.OrdinalIgnoreCase
            else
                StringComparison.Ordinal

        String.Equals(canonicalPath a, canonicalPath b, cmp)

    let private inlineCss =
        """
:root {
  color-scheme: light dark;
  --bg: #fafafa;
  --fg: #18212f;
  --muted: #526071;
  --line: #cbd5e1;
  --panel: #eef2f6;
  --code-bg: #f1f5f9;
  --link: #075caa;
  --ok-bg: #dcfce7;
  --ok-fg: #166534;
  --fail-bg: #fee2e2;
  --fail-fg: #991b1b;
  --warn-bg: #fef3c7;
  --warn-fg: #92400e;
  --skip-bg: #e2e8f0;
  --skip-fg: #334155;
}
@media (prefers-color-scheme: dark) {
  :root {
    --bg: #0f172a;
    --fg: #e2e8f0;
    --muted: #94a3b8;
    --line: #334155;
    --panel: #1e293b;
    --code-bg: #0b1220;
    --link: #7dd3fc;
    --ok-bg: #14532d;
    --ok-fg: #bbf7d0;
    --fail-bg: #7f1d1d;
    --fail-fg: #fecaca;
    --warn-bg: #78350f;
    --warn-fg: #fde68a;
    --skip-bg: #334155;
    --skip-fg: #cbd5e1;
  }
}
* { box-sizing: border-box; }
body { margin: 0; background: var(--bg); color: var(--fg); font: 15px/1.6 system-ui, -apple-system, sans-serif; }
main { max-width: 72rem; margin: 0 auto; padding: 2rem 1.5rem 4rem; }
h1, h2, h3, h4 { line-height: 1.25; }
h2 { margin-top: 2.25rem; border-bottom: 1px solid var(--line); padding-bottom: 0.35rem; }
a { color: var(--link); }
code, pre { font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace; font-size: 0.9em; }
pre { background: var(--code-bg); border: 1px solid var(--line); border-radius: 6px; padding: 0.85rem; overflow-x: auto; white-space: pre-wrap; word-break: break-word; }
.panel { background: var(--panel); border: 1px solid var(--line); border-radius: 8px; padding: 1rem 1.25rem; margin: 1rem 0; }
.meta-line { color: var(--muted); font-size: 0.92rem; }
.badge { display: inline-block; font-size: 0.78rem; font-weight: 600; padding: 0.15rem 0.5rem; border-radius: 999px; border: 1px solid var(--line); margin: 0.1rem 0.25rem 0.1rem 0; }
.badge-pass { background: var(--ok-bg); color: var(--ok-fg); border-color: transparent; }
.badge-fail, .badge-error { background: var(--fail-bg); color: var(--fail-fg); border-color: transparent; }
.badge-under-claim { background: var(--warn-bg); color: var(--warn-fg); border-color: transparent; }
.badge-not-claimed { background: var(--skip-bg); color: var(--skip-fg); border-color: transparent; }
.badge-mod { background: var(--code-bg); color: var(--muted); }
.case-card { border: 1px solid var(--line); border-radius: 8px; padding: 1rem 1.25rem; margin: 1.25rem 0; background: var(--panel); }
.case-header { display: flex; flex-wrap: wrap; align-items: baseline; gap: 0.5rem; justify-content: space-between; }
table { border-collapse: collapse; width: 100%; margin: 0.75rem 0; }
th, td { border: 1px solid var(--line); padding: 0.45rem 0.65rem; text-align: left; vertical-align: top; }
th { background: var(--code-bg); }
.banner-ok { border-left: 4px solid var(--ok-fg); }
.banner-fail { border-left: 4px solid var(--fail-fg); }
.diff { background: var(--code-bg); border-left: 3px solid var(--fail-fg); }
"""

    let private appendPayloadSection (sb: StringBuilder) (kitRoot: string) (heading: string) (blocks: PayloadBlock list) =
        if not (List.isEmpty blocks) then
            sb.Append($"<h4>{esc heading}</h4>\n") |> ignore

            for block in blocks do
                sb.Append("<div class=\"payload\">\n<div><code>") |> ignore
                sb.Append(esc block.Path) |> ignore
                sb.Append("</code> ") |> ignore

                if block.Encoding = PayloadEncoding.Hex then
                    sb.Append("<span class=\"badge badge-mod\">encoding: hex</span>") |> ignore

                if block.LineEnding = LineEnding.Crlf then
                    sb.Append("<span class=\"badge badge-mod\">eol: crlf</span>") |> ignore

                if block.NoEofNewline then
                    sb.Append("<span class=\"badge badge-mod\">no-eof-newline</span>") |> ignore

                match block.Source with
                | PayloadSource.ExternalRef rel ->
                    sb.Append($"<span class=\"badge badge-mod\">ref: {esc rel}</span>") |> ignore
                | PayloadSource.Inline _ -> ()

                match block.Compare with
                | Some mode ->
                    sb.Append($"<span class=\"badge badge-mod\">compare: {esc mode.WireValue}</span>") |> ignore
                | None -> ()

                sb.Append("</div>\n") |> ignore

                let bodyText =
                    match block.Source with
                    | PayloadSource.Inline text -> text
                    | PayloadSource.ExternalRef rel ->
                        match MckParser.materializePayloadBytes kitRoot block with
                        | Ok bytes ->
                            let previewLen = min bytes.Length 128
                            let hex = Convert.ToHexStringLower(bytes, 0, previewLen)
                            let suffix = if bytes.Length > previewLen then "..." else ""
                            $"[external fixture '{rel}', {bytes.Length} bytes, hex: {hex}{suffix}]"
                        | Error msg -> $"[unresolved ref '{rel}': {msg}]"

                sb.Append("<pre><code>") |> ignore
                sb.Append(esc bodyText) |> ignore
                sb.Append("</code></pre>\n</div>\n") |> ignore

    /// <summary>Renders a validated kit (and optional validated report) to standalone offline HTML.</summary>
    [<CompiledName("RenderToString")>]
    let renderToString (kit: LoadedMckKit, report: VerificationReport option) : Result<string, string> =
        match report with
        | Some r when r.KitDigest <> kit.KitDigest ->
            Error $"Report kit digest mismatch: report has '{r.KitDigest}', kit has '{kit.KitDigest}'."
        | _ ->
            let sb = StringBuilder(16 * 1024)
            let title =
                match report with
                | Some _ -> "MCK Conformance Report"
                | None -> "MCK Living Specification"

            let resultsById =
                match report with
                | None -> Dictionary<string, CaseResult>(StringComparer.Ordinal)
                | Some r ->
                    let d = Dictionary<string, CaseResult>(StringComparer.Ordinal)

                    for res in r.Results do
                        d[res.CaseId] <- res

                    d

            sb.Append("<!doctype html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n") |> ignore
            sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n") |> ignore
            sb.Append($"<title>{esc title}</title>\n") |> ignore
            sb.Append($"<style>{inlineCss}</style>\n") |> ignore
            sb.Append("</head>\n<body>\n<main>\n") |> ignore
            sb.Append($"<h1>{esc title}</h1>\n") |> ignore
            sb.Append($"<p class=\"meta-line\">Kit digest: <code>{esc kit.KitDigest}</code> · Files: {kit.Files.Length} · Cases: {kit.AllCases.Length}</p>\n") |> ignore

            match report with
            | Some r ->
                let bannerClass = if r.Qualified then "panel banner-ok" else "panel banner-fail"
                let statusBadge = if r.Qualified then "<span class=\"badge badge-pass\">QUALIFIED</span>" else "<span class=\"badge badge-fail\">NOT QUALIFIED</span>"
                sb.Append($"<section class=\"{bannerClass}\">\n") |> ignore
                sb.Append($"<h2>Verification Summary {statusBadge}</h2>\n") |> ignore
                sb.Append($"<p class=\"meta-line\">Target: <code>{esc r.Target.Kind.WireValue}</code> <strong>{esc r.Target.Name}</strong>") |> ignore

                match r.Target.Path with
                | Some p -> sb.Append($" (<code>{esc p}</code>)") |> ignore
                | None -> ()

                sb.Append("</p>\n") |> ignore
                sb.Append("<table><thead><tr><th>Total</th><th>Passed</th><th>Failed</th><th>Errors</th><th>Not Claimed</th><th>Under-Claims</th></tr></thead><tbody><tr>") |> ignore
                sb.Append($"<td>{r.Summary.Total}</td><td>{r.Summary.Passed}</td><td>{r.Summary.Failed}</td><td>{r.Summary.Errors}</td><td>{r.Summary.NotClaimed}</td><td>{r.Summary.UnderClaims}</td>") |> ignore
                sb.Append("</tr></tbody></table>\n") |> ignore

                if not (List.isEmpty r.Capabilities) then
                    sb.Append("<h3>Capability Summary Matrix</h3>\n<table><thead><tr><th>Capability</th><th>Claimed</th><th>Required</th><th>Passed</th><th>Failed</th><th>Skipped</th><th>Under-Claims</th><th>Qualified</th></tr></thead><tbody>\n") |> ignore

                    for cap in r.Capabilities do
                        let claimedText = if cap.Claimed then "yes" else "no"
                        let qualBadge =
                            if cap.Qualified then "<span class=\"badge badge-pass\">yes</span>"
                            elif cap.Claimed then "<span class=\"badge badge-fail\">no</span>"
                            else "<span class=\"badge badge-not-claimed\">n/a</span>"

                        sb.Append($"<tr><td><code>{esc cap.Id.Value}</code></td><td>{claimedText}</td><td>{cap.RequiredCount}</td><td>{cap.PassedCount}</td><td>{cap.FailedCount}</td><td>{cap.SkippedCount}</td><td>{cap.UnderClaimCount}</td><td>{qualBadge}</td></tr>\n") |> ignore

                    sb.Append("</tbody></table>\n") |> ignore

                sb.Append("</section>\n") |> ignore
            | None -> ()

            // Capability cross-reference index
            let capIndex = Dictionary<string, ResizeArray<MckCase>>(StringComparer.Ordinal)

            for c in kit.AllCases do
                for cap in c.Meta.Requires do
                    let bucket =
                        match capIndex.TryGetValue cap.Value with
                        | true, b -> b
                        | false, _ ->
                            let b = ResizeArray<MckCase>()
                            capIndex[cap.Value] <- b
                            b

                    bucket.Add c

            sb.Append("<section class=\"panel\">\n<h2>Capability Index</h2>\n") |> ignore

            if capIndex.Count = 0 then
                sb.Append("<p>No capabilities declared.</p>\n") |> ignore
            else
                sb.Append("<table><thead><tr><th>Capability ID</th><th>Cases</th></tr></thead><tbody>\n") |> ignore

                for capKey in capIndex.Keys |> Seq.sortWith (fun a b -> StringComparer.Ordinal.Compare(a, b)) do
                    sb.Append($"<tr><td><code>{esc capKey}</code></td><td>") |> ignore
                    let links =
                        capIndex[capKey]
                        |> Seq.map (fun c -> $"<a href=\"#case-{esc (slug c.Id.Value)}\"><code>{esc c.Id.Value}</code></a>")
                        |> fun xs -> String.Join(", ", xs)

                    sb.Append(links) |> ignore
                    sb.Append("</td></tr>\n") |> ignore

                sb.Append("</tbody></table>\n") |> ignore

            sb.Append("</section>\n") |> ignore

            // Grouped files and cases
            for file in kit.Files do
                sb.Append($"<section>\n<h2><code>{esc file.Path}</code></h2>\n") |> ignore

                match file.Description with
                | Some desc ->
                    sb.Append("<div class=\"prose\">") |> ignore
                    sb.Append(renderMarkdown desc) |> ignore
                    sb.Append("</div>\n") |> ignore
                | None -> ()

                for c in file.Cases do
                    sb.Append($"<article class=\"case-card\" id=\"case-{esc (slug c.Id.Value)}\">\n") |> ignore
                    sb.Append("<div class=\"case-header\"><h3><code>") |> ignore
                    sb.Append(esc c.Id.Value) |> ignore
                    sb.Append("</code>") |> ignore

                    if not (String.IsNullOrWhiteSpace c.Title) then
                        sb.Append($" — {esc c.Title}") |> ignore

                    sb.Append("</h3><div>") |> ignore

                    match resultsById.TryGetValue c.Id.Value with
                    | true, res ->
                        sb.Append($"<span class=\"badge badge-{esc res.Verdict.WireValue}\">{esc res.Verdict.WireValue}</span>") |> ignore
                    | false, _ -> ()

                    sb.Append("</div></div>\n<div>") |> ignore

                    for cap in c.Meta.Requires do
                        sb.Append($"<span class=\"badge\">{esc cap.Value}</span>") |> ignore

                    sb.Append("</div>\n") |> ignore

                    match c.Description with
                    | Some desc ->
                        sb.Append("<div class=\"prose\">") |> ignore
                        sb.Append(renderMarkdown desc) |> ignore
                        sb.Append("</div>\n") |> ignore
                    | None -> ()

                    // Metadata table
                    let metaRows = ResizeArray<string * string>()

                    match c.Meta.Operation with
                    | Some op -> metaRows.Add("op", op)
                    | None -> ()

                    match c.Meta.Driver with
                    | Some drv -> metaRows.Add("driver", drv)
                    | None -> ()

                    match c.Meta.Node with
                    | Some n -> metaRows.Add("node", n)
                    | None -> ()

                    match c.Meta.IrVersion with
                    | Some v -> metaRows.Add("irVersion", v)
                    | None -> ()

                    for p in c.Meta.Parameters do
                        metaRows.Add(p.Key, p.Value)

                    if metaRows.Count > 0 then
                        sb.Append("<table><thead><tr><th>Metadata Key</th><th>Value</th></tr></thead><tbody>\n") |> ignore

                        for k, v in metaRows do
                            sb.Append($"<tr><td><code>{esc k}</code></td><td><code>{esc v}</code></td></tr>\n") |> ignore

                        sb.Append("</tbody></table>\n") |> ignore

                    appendPayloadSection sb kit.KitRoot "Inputs (#!in)" c.Inputs
                    appendPayloadSection sb kit.KitRoot "Expectations (#!expect)" c.Expectations

                    // Report overlay details for this case
                    match resultsById.TryGetValue c.Id.Value with
                    | true, res ->
                        match res.Message with
                        | Some msg ->
                            sb.Append($"<p><strong>Result message:</strong> {esc msg}</p>\n") |> ignore
                        | None -> ()

                        match res.Diff with
                        | Some diff ->
                            sb.Append("<h4>Diff</h4>\n<pre class=\"diff\"><code>") |> ignore
                            sb.Append(esc diff) |> ignore
                            sb.Append("</code></pre>\n") |> ignore
                        | None -> ()

                        if not (List.isEmpty res.Diagnostics) then
                            sb.Append("<h4>Observed Diagnostics</h4>\n<ul>\n") |> ignore

                            for d in res.Diagnostics do
                                let stage = d.Stage |> Option.map (fun s -> $" [{s}]") |> Option.defaultValue ""
                                sb.Append($"<li><code>{esc d.Code}</code>{esc stage}: {esc d.Message}</li>\n") |> ignore

                            sb.Append("</ul>\n") |> ignore
                    | false, _ -> ()

                    sb.Append("</article>\n") |> ignore

                sb.Append("</section>\n") |> ignore

            sb.Append("</main>\n</body>\n</html>\n") |> ignore
            Ok(sb.ToString())

    /// <summary>
    /// Renders a kit (and optional report file) atomically to <paramref name="outputPath"/>,
    /// refusing to overwrite any input <c>.mck</c> file, fixture, or the <c>--report</c> JSON input.
    /// </summary>
    [<CompiledName("RenderToFile")>]
    let renderToFile (kit: LoadedMckKit, reportPath: string | null, outputPath: string) : Result<string, string> =
        // Check overwrite refusal against every input file and the report input
        let protectedPaths = ResizeArray<string>()

        for file in kit.Files do
            protectedPaths.Add(Path.Combine(kit.KitRoot, file.Path.Replace('/', Path.DirectorySeparatorChar)))

            for c in file.Cases do
                match c.Meta.Driver with
                | Some driverRef when not (String.IsNullOrWhiteSpace driverRef) ->
                    match MckParser.tryResolveDriverPath kit.KitRoot file.Path driverRef with
                    | Some fullDriverPath -> protectedPaths.Add fullDriverPath
                    | None -> protectedPaths.Add(Path.Combine(kit.KitRoot, driverRef.Replace('/', Path.DirectorySeparatorChar)))
                | _ -> ()

                for b in List.append c.Inputs c.Expectations do
                    match b.Source with
                    | PayloadSource.ExternalRef rel ->
                        protectedPaths.Add(Path.Combine(kit.KitRoot, rel.Replace('/', Path.DirectorySeparatorChar)))
                    | PayloadSource.Inline _ -> ()

        // Protect all drivers/*.js included in computeKitDigest
        let driversDir = Path.Combine(kit.KitRoot, "drivers")

        if Directory.Exists driversDir then
            for jsFile in Directory.GetFiles(driversDir, "*.js", SearchOption.AllDirectories) do
                protectedPaths.Add jsFile

        let reportPathOpt =
            match reportPath with
            | null -> None
            | p when String.IsNullOrWhiteSpace p -> None
            | p -> Some p

        match reportPathOpt with
        | Some rp -> protectedPaths.Add rp
        | None -> ()

        let conflict =
            protectedPaths
            |> Seq.tryFind (fun p -> pathsEqual p outputPath)

        match conflict with
        | Some protectedFile ->
            Error $"Refusing to overwrite input file '{protectedFile}' with HTML output '{outputPath}'."
        | None ->
            let reportResult =
                match reportPathOpt with
                | None -> Ok None
                | Some rp ->
                    if not (File.Exists rp) then
                        Error $"Report file '{rp}' does not exist."
                    else
                        MckJsonCodec.parseReport (File.ReadAllBytes rp) |> Result.map Some

            reportResult
            |> Result.bind (fun parsedReport -> renderToString (kit, parsedReport))
            |> Result.map (fun html ->
                let fullOut = Path.GetFullPath outputPath
                MckJsonCodec.writeFileAtomic (fullOut, Encoding.UTF8.GetBytes html)
                fullOut)
