// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
using System.Text;
using System.Text.Json.Nodes;

namespace Morphir.TestSupport.Fixtures;

/// <summary>
/// Fluent builder for constructing syntactically valid (or deliberately mutated) MCK vNext <c>.mck</c> test kits
/// without pasting hand-written contract files inline in test methods.
/// </summary>
public sealed class MckKitBuilder
{
    private readonly List<string> _sections = [];

    /// <summary>Adds a file-level <c>#!markdown</c> prose header.</summary>
    public MckKitBuilder WithMarkdown(string markdown)
    {
        _sections.Add($"#!markdown\n{markdown.TrimEnd('\r', '\n')}");
        return this;
    }

    /// <summary>Adds a file-level <c>#!defaults</c> TOML block.</summary>
    public MckKitBuilder WithDefaults(
        IReadOnlyList<string>? requires = null,
        string? op = null,
        string? node = null,
        string? driver = null,
        string? irVersion = null)
    {
        var sb = new StringBuilder("#!defaults\n");
        AppendMetaFields(sb, requires, op, node, driver, irVersion);
        _sections.Add(sb.ToString().TrimEnd('\n'));
        return this;
    }

    /// <summary>Adds a case constructed via <see cref="MckCaseBuilder"/>.</summary>
    public MckKitBuilder WithCase(Action<MckCaseBuilder> configure)
    {
        var caseBuilder = new MckCaseBuilder();
        configure(caseBuilder);
        _sections.Add(caseBuilder.Build());
        return this;
    }

    /// <summary>Renders the <c>.mck</c> document with normalized LF line endings.</summary>
    public string Build() => string.Join("\n\n", _sections) + "\n";

    /// <summary>Renders the <c>.mck</c> document as UTF-8 bytes without BOM.</summary>
    public byte[] BuildBytes() => Encoding.UTF8.GetBytes(Build());

    internal static void AppendMetaFields(
        StringBuilder sb,
        IReadOnlyList<string>? requires,
        string? op,
        string? node,
        string? driver,
        string? irVersion)
    {
        if (requires is { Count: > 0 })
        {
            var items = string.Join(", ", requires.Select(r => $"\"{r}\""));
            sb.Append("requires = [").Append(items).Append("]\n");
        }

        if (op is not null)
            sb.Append("op = \"").Append(op).Append("\"\n");

        if (node is not null)
            sb.Append("node = \"").Append(node).Append("\"\n");

        if (driver is not null)
            sb.Append("driver = \"").Append(driver).Append("\"\n");

        if (irVersion is not null)
            sb.Append("ir_version = \"").Append(irVersion).Append("\"\n");
    }
}

/// <summary>
/// Builder for a single <c>#!case</c> section inside an <see cref="MckKitBuilder"/>.
/// </summary>
public sealed class MckCaseBuilder
{
    private string _id = "case-1";
    private string _title = "Sample case";
    private string? _description;
    private IReadOnlyList<string>? _requires;
    private string? _op;
    private string? _node;
    private string? _driver;
    private string? _irVersion;
    private readonly List<string> _blocks = [];

    /// <summary>Sets the case identifier and human-readable title.</summary>
    public MckCaseBuilder Named(string id, string title)
    {
        _id = id;
        _title = title;
        return this;
    }

    /// <summary>Sets optional case prose.</summary>
    public MckCaseBuilder WithDescription(string description)
    {
        _description = description;
        return this;
    }

    /// <summary>Sets <c>#!meta</c> fields for this case.</summary>
    public MckCaseBuilder WithMeta(
        IReadOnlyList<string>? requires = null,
        string? op = null,
        string? node = null,
        string? driver = null,
        string? irVersion = null)
    {
        _requires = requires;
        _op = op;
        _node = node;
        _driver = driver;
        _irVersion = irVersion;
        return this;
    }

    /// <summary>Adds an inline <c>#!in</c> payload block.</summary>
    public MckCaseBuilder WithInput(string path, string content, string? flags = null, bool explicitEnd = false)
    {
        var header = string.IsNullOrWhiteSpace(flags) ? $"#!in {path}" : $"#!in {path} {flags}";
        var block = $"{header}\n{content.TrimEnd('\r', '\n')}";
        if (explicitEnd)
            block += "\n#!end";
        _blocks.Add(block);
        return this;
    }

    /// <summary>Adds an inline <c>#!expect</c> payload block.</summary>
    public MckCaseBuilder WithExpect(string path, string content, string? compareMode = null, bool explicitEnd = false)
    {
        var header = string.IsNullOrWhiteSpace(compareMode)
            ? $"#!expect {path}"
            : $"#!expect {path} --compare {compareMode}";
        var block = $"{header}\n{content.TrimEnd('\r', '\n')}";
        if (explicitEnd)
            block += "\n#!end";
        _blocks.Add(block);
        return this;
    }

    /// <summary>Adds an external-reference <c>#!expect &lt;path&gt; --ref &lt;refPath&gt;</c> block.</summary>
    public MckCaseBuilder WithExpectRef(string path, string refPath, string? compareMode = null)
    {
        var header = string.IsNullOrWhiteSpace(compareMode)
            ? $"#!expect {path} --ref {refPath}"
            : $"#!expect {path} --compare {compareMode} --ref {refPath}";
        _blocks.Add(header);
        return this;
    }

    /// <summary>Adds an inline <c>#!script</c> block.</summary>
    public MckCaseBuilder WithInlineScript(string script)
    {
        _blocks.Add($"#!script\n{script.TrimEnd('\r', '\n')}\n#!end");
        return this;
    }

    /// <summary>Adds a raw block for deliberate negative-syntax test mutations.</summary>
    public MckCaseBuilder WithRawBlock(string rawDirectiveBlock)
    {
        _blocks.Add(rawDirectiveBlock.TrimEnd('\r', '\n'));
        return this;
    }

    internal string Build()
    {
        var sb = new StringBuilder();
        sb.Append("#!case ").Append(_id).Append(' ').Append(_title).Append('\n');
        if (!string.IsNullOrWhiteSpace(_description))
            sb.Append('\n').Append(_description.TrimEnd('\r', '\n')).Append("\n\n");

        if (_requires is not null || _op is not null || _node is not null || _driver is not null || _irVersion is not null)
        {
            sb.Append("#!meta\n");
            MckKitBuilder.AppendMetaFields(sb, _requires, _op, _node, _driver, _irVersion);
        }

        foreach (var block in _blocks)
            sb.Append(block).Append('\n');

        return sb.ToString().TrimEnd('\n');
    }
}

/// <summary>
/// Named object-mother MCK vNext kits and TOML claims fixtures for command, driver, and verification tests.
/// Contract-sensitive parser files live in <see cref="FixtureCatalog.MckVNext"/>.
/// </summary>
public static class MckKitMother
{
    /// <summary>Single v4 JSON value case (<c>ir.codec.v4.json.single.value</c>) with variable shorthand payload.</summary>
    public static string SingleJsonValueCase(
        string id = "c1",
        string title = "Valid case",
        string inputPath = "value.json",
        string expectPath = "value.json",
        string? markdownHeader = null)
    {
        var builder = new MckKitBuilder();
        if (markdownHeader is not null)
            builder.WithMarkdown(markdownHeader);

        return builder
            .WithCase(c => c
                .Named(id, title)
                .WithMeta(requires: ["ir.codec.v4.json.single.value"], node: "Value")
                .WithInput(inputPath, """{"Variable":"x"}""")
                .WithExpect(expectPath, """{ "Variable": "x" }""", compareMode: "json"))
            .Build();
    }

    /// <summary>Deliberate negative mutation containing an unknown <c>#!exepct</c> directive.</summary>
    public static string UnknownDirectiveCase() =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named("c2", "Unknown directive")
                .WithMeta(requires: ["ir.codec.v4.json.single.value"])
                .WithInput("a.json", "{}")
                .WithRawBlock("#!exepct out.json\n{}"))
            .Build();

    /// <summary>Deliberate negative mutation combining <c>--ref</c> with an inline payload body.</summary>
    public static string RefWithInlineBodyCase() =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named("bad-2", "Ref with inline body")
                .WithMeta(requires: ["ir.codec.v4.json.single.value"])
                .WithInput("x.bin", "unexpected", flags: "--ref assets/a.bin", explicitEnd: true))
            .Build();

    /// <summary>Deliberate negative mutation referencing a path outside the kit root.</summary>
    public static string EscapingRefPathCase() =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named("bad-3", "Path confinement escape")
                .WithMeta(requires: ["runtime.wasm.extism-kernel-v1"])
                .WithRawBlock("#!in g.wasm --ref ../outside.wasm"))
            .Build();

    /// <summary>Deliberate negative mutation with stray text after <c>#!end</c>.</summary>
    public static string StrayTextAfterEndCase() =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named("bad-5", "Stray text after end")
                .WithMeta(requires: ["ir.codec.v4.json.single.value"])
                .WithInput("a.json", "{}", explicitEnd: true)
                .WithRawBlock("\nstray text"))
            .Build();

    /// <summary>Deliberate negative mutation with invalid hex bytes under <c>--encoding hex</c>.</summary>
    public static string InvalidHexPayloadCase() =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named("bad-6", "Invalid hex payload")
                .WithMeta(requires: ["ir.codec.v4.json.single.value"])
                .WithInput("a.bin", "ef zz 0", flags: "--encoding hex", explicitEnd: true))
            .Build();

    /// <summary>Deliberate negative mutation leaving a custom <c>--end</c> block unclosed.</summary>
    public static string UnclosedCustomEndCase() =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named("bad-7", "Unclosed custom end block")
                .WithMeta(requires: ["ir.codec.v4.json.single.value"])
                .WithInput("a.txt", "#!in inside", flags: "--end NEVER_CLOSED"))
            .Build();

    /// <summary>Deliberate negative mutation with case-colliding <c>#!in</c> paths (<c>config.json</c> and <c>Config.json</c>).</summary>
    public static string DuplicateInputPathCollisionCase() =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named("bad-8", "Duplicate case-colliding input paths")
                .WithMeta(requires: ["ir.codec.v4.json.single.value"])
                .WithInput("config.json", "{}")
                .WithInput("Config.json", "{}"))
            .Build();

    /// <summary>Deliberate negative mutation with case-colliding <c>#!expect</c> paths (<c>out.json</c> and <c>Out.json</c>).</summary>
    public static string DuplicateExpectPathCollisionCase() =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named("bad-9", "Duplicate case-colliding expect paths")
                .WithMeta(requires: ["ir.codec.v4.json.single.value"])
                .WithInput("a.json", "{}")
                .WithExpect("out.json", "{}")
                .WithExpect("Out.json", "{}"))
            .Build();

    /// <summary>Deliberate negative mutation prefixing a valid <c>.mck</c> document with a UTF-8 BOM.</summary>
    public static byte[] Utf8BomPrefixedBytes()
    {
        var body = Encoding.UTF8.GetBytes(SingleJsonValueCase("bom-1", "BOM prefixed"));
        var prefixed = new byte[3 + body.Length];
        prefixed[0] = 0xEF;
        prefixed[1] = 0xBB;
        prefixed[2] = 0xBF;
        Buffer.BlockCopy(body, 0, prefixed, 3, body.Length);
        return prefixed;
    }

    /// <summary>Minimal single-case kit parameterized by case ID, title, capability, and input filename.</summary>
    public static string MinimalJsonCase(string id, string title, string capability, string inputPath) =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named(id, title)
                .WithMeta(requires: [capability])
                .WithInput(inputPath, "{}"))
            .Build();

    /// <summary>Deliberate negative kit containing drive-qualified / Windows-unsafe case IDs (<c>C:</c> and <c>C:foo</c>).</summary>
    public static string DriveQualifiedCaseIdsKit() =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named("C:", "Drive root")
                .WithMeta(requires: ["ir.codec.v4.json.single.value"])
                .WithInput("a.json", "{}"))
            .WithCase(c => c
                .Named("C:foo", "Drive relative")
                .WithMeta(requires: ["ir.codec.v4.json.single.value"])
                .WithInput("b.json", "{}"))
            .Build();

    /// <summary>Deliberate negative kit containing case-only-differing case IDs (<c>example</c> and <c>Example</c>).</summary>
    public static string CaseCollidingIdsKit() =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named("example", "First")
                .WithMeta(requires: ["ir.codec.v4.json.single.value"])
                .WithInput("a.json", "{}"))
            .WithCase(c => c
                .Named("Example", "Second")
                .WithMeta(requires: ["ir.codec.v4.json.single.value"])
                .WithInput("b.json", "{}"))
            .Build();

    /// <summary>Single <c>runtime.cli.compile-json</c> case with optional driver, inline script, and custom payloads.</summary>
    public static string CliCompileCase(
        string id,
        string title,
        string inputPath = "a.txt",
        string inputContent = "a",
        string? expectPath = "a.txt",
        string? expectContent = "ok",
        string? compareMode = null,
        string? driver = null,
        string? inlineScript = null)
    {
        return new MckKitBuilder()
            .WithCase(c =>
            {
                c.Named(id, title)
                    .WithMeta(requires: ["runtime.cli.compile-json"], driver: driver)
                    .WithInput(inputPath, inputContent);
                if (expectPath is not null && expectContent is not null)
                    c.WithExpect(expectPath, expectContent, compareMode: compareMode);
                if (inlineScript is not null)
                    c.WithInlineScript(inlineScript);
            })
            .Build();
    }

    /// <summary>Three-case hostile-script suite testing forbidden <c>#!expect</c> access, path traversal, and infinite loops.</summary>
    public static string HostileDriverSuite() =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named("h1", "Read expect forbidden")
                .WithMeta(requires: ["runtime.cli.compile-json"])
                .WithInput("a.txt", "a")
                .WithExpect("a.txt", "secret")
                .WithInlineScript("""
                    export function run(ctx) {
                        const x = ctx.kit.expect;
                        ctx.actual.writeText("a.txt", String(x));
                    }
                    """))
            .WithCase(c => c
                .Named("h2", "Path traversal forbidden")
                .WithMeta(requires: ["runtime.cli.compile-json"])
                .WithInput("a.txt", "a")
                .WithExpect("a.txt", "ok")
                .WithInlineScript("""
                    export function run(ctx) {
                        const work = ctx.sandbox.create();
                        work.readBytes("../outside.txt");
                    }
                    """))
            .WithCase(c => c
                .Named("h3", "Infinite loop bounded")
                .WithMeta(requires: ["runtime.cli.compile-json"])
                .WithInput("a.txt", "a")
                .WithExpect("a.txt", "ok")
                .WithInlineScript("""
                    export function run(ctx) {
                        while (true) {}
                    }
                    """))
            .Build();

    /// <summary>Single <c>mep.0_2.lifecycle</c> case for MEP host boundary checks.</summary>
    public static string MepLifecycleCase(string id, string title) =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named(id, title)
                .WithMeta(requires: ["mep.0_2.lifecycle"])
                .WithInput("a.txt", "a")
                .WithExpect("a.txt", "a"))
            .Build();

    /// <summary>Two-case suite combining a JSON value case and a hex-encoded BOM diagnostic case for verify/under-claim tests.</summary>
    public static string VerifyUnderclaimSuite() =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named("c1", "Exact and JSON")
                .WithMeta(requires: ["ir.codec.v4.json.single.value"])
                .WithInput("in.json", """{"Variable":"x"}""")
                .WithExpect("out.json", """{"Variable": "x"}""", compareMode: "json", explicitEnd: true))
            .WithCase(c => c
                .Named("c2", "Diagnostic")
                .WithMeta(requires: ["ir.codec.v4.ion.single.value"])
                .WithInput("bad.json", "ef bb bf 7b 7d", flags: "--encoding hex")
                .WithExpect("diag.json", """{ "code": "invalid_utf8_bom", "stage": "syntax" }""", compareMode: "diagnostic", explicitEnd: true))
            .Build();

    /// <summary>Single case with <c>&lt;script&gt;</c> tags across markdown, input, and expectation blocks for HTML-escaping checks.</summary>
    public static string XssPayloadCase() =>
        new MckKitBuilder()
            .WithMarkdown("""Hello <script>alert("md")</script> world.""")
            .WithCase(c => c
                .Named("xss-1", "Escape payloads")
                .WithMeta(requires: ["ir.codec.v4.json.single.value"])
                .WithInput("payload.txt", """<script>alert("in")</script>""")
                .WithExpect("payload.txt", """<script>alert("expect")</script>""", compareMode: "exact"))
            .Build();

    /// <summary>Single v4 <c>ir-semantic</c> case parameterized by declared <c>node</c> kind (e.g. <c>Value</c> vs <c>Type</c>).</summary>
    public static string V4IrSemanticNodeCase(string id, string nodeKind, string expectedJson) =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named(id, $"IR semantic {nodeKind} case")
                .WithMeta(requires: ["ir.codec.v4.json.single.value"], node: nodeKind, irVersion: "4")
                .WithInput("in.json", expectedJson)
                .WithExpect("out.json", expectedJson, compareMode: "ir-semantic", explicitEnd: true))
            .Build();

    /// <summary>Two-case kit pairing a claimed JSON value case with an unclaimed Ion value case for <c>--exec --check-underclaims</c> probing.</summary>
    public static string ExecUnderclaimProbeSuite() =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named("exec-1", "Claimed echo JSON")
                .WithMeta(requires: ["ir.codec.v4.json.single.value"], node: "Value")
                .WithInput("input.json", """{"Variable":"x"}""")
                .WithExpect("output.json", """{ "Variable": "x" }""", compareMode: "json"))
            .WithCase(c => c
                .Named("exec-unclaimed", "Unclaimed probe case")
                .WithMeta(requires: ["ir.codec.v4.ion.single.value"], node: "Value")
                .WithInput("input.json", """{"Variable":"y"}""")
                .WithExpect("output.json", """{ "Variable": "y" }""", compareMode: "json"))
            .Build();

    /// <summary>Renders a TOML claims document pinned to <paramref name="schemaUrl"/>.</summary>
    public static string ClaimsToml(string schemaUrl, IReadOnlyList<string> include, IReadOnlyList<string>? exclude = null)
    {
        var inc = string.Join(", ", include.Select(c => $"\"{c}\""));
        var exc = string.Join(", ", (exclude ?? []).Select(c => $"\"{c}\""));
        return $"#:schema {schemaUrl}\ninclude = [{inc}]\nexclude = [{exc}]\n";
    }

    /// <summary>Renders a JSON claims document pinned to <paramref name="schemaUrl"/>.</summary>
    public static string ClaimsJson(string schemaUrl, IReadOnlyList<string> include, IReadOnlyList<string>? exclude = null)
    {
        var doc = new JsonObject
        {
            ["$schema"] = schemaUrl,
            ["include"] = new JsonArray(include.Select(c => JsonValue.Create(c)).ToArray<JsonNode?>()),
            ["exclude"] = new JsonArray((exclude ?? []).Select(c => JsonValue.Create(c)).ToArray<JsonNode?>()),
        };
        return doc.ToJsonString();
    }
}

/// <summary>
/// Named object-mother MEP <c>describe</c> response documents built programmatically for capability projection tests.
/// </summary>
public static class MepDescribeMother
{
    /// <summary>MEP 0.2 draft.1 describe payload advertising JSON model transport and full frontend type lowering.</summary>
    public static string Draft1FrontendTypesOnly() =>
        Build(
            protocolVersions: ["0.2.0-draft.1"],
            capabilities: new JsonObject
            {
                ["modelTransport"] = new JsonArray(
                    TransportEntry("compileModel", "morphir-json", "4.0.0")),
                ["frontend"] = new JsonObject
                {
                    ["lowers"] = new JsonObject
                    {
                        ["types"] = FeatureSupport("full"),
                        ["values"] = FeatureSupport("none"),
                    },
                },
            });

    /// <summary>Dual-protocol (0.1 + 0.2 draft.1) describe payload with JSON/Ion transport, model access, partial frontend types, and backend values.</summary>
    public static string DualProtocolPartialFrontendAndBackend() =>
        Build(
            protocolVersions: ["0.1", "0.2.0-draft.1"],
            capabilities: new JsonObject
            {
                ["modelTransport"] = new JsonArray(
                    TransportEntry("compileModel", "morphir-json", "4.0.0"),
                    TransportEntry("compileModel", "morphir-ion", "4.0.0")),
                ["modelAccess"] = new JsonObject { ["supported"] = true },
                ["frontend"] = new JsonObject
                {
                    ["lowers"] = new JsonObject
                    {
                        ["types"] = FeatureSupport("partial", without: ["variables"]),
                        ["values"] = FeatureSupport("full"),
                    },
                },
                ["backend"] = new JsonObject
                {
                    ["accepts"] = new JsonObject
                    {
                        ["values"] = FeatureSupport("full"),
                    },
                },
            });

    /// <summary>Wire-accurate MEP 0.2 draft.2 describe payload with <c>ModelTransportSupport.tuples</c> (including <c>ion-binary</c>) and <c>ModelAccessSupport.tuples</c>.</summary>
    public static string WireDraft2TransportAndAccessTuples() =>
        Build(
            protocolVersions: ["0.2.0-draft.2", "0.2.0-draft.1"],
            claimsVersion: "0.1.0-draft.2",
            capabilities: new JsonObject
            {
                ["modelTransport"] = new JsonObject
                {
                    ["tuples"] = new JsonArray(
                        WireTransportTuple("morphir.frontend.compileModel", "morphir-json"),
                        WireTransportTuple("morphir.backend.generateModel", "ion-binary")),
                    ["limits"] = new JsonObject
                    {
                        ["maxEncodedBytes"] = 1048576,
                        ["maxDecodedBytes"] = 524288,
                        ["maxDepth"] = 64,
                        ["maxNodes"] = 10000,
                    },
                    ["guarantees"] = new JsonArray(),
                },
                ["modelAccess"] = new JsonObject
                {
                    ["tuples"] = new JsonArray(
                        new JsonObject
                        {
                            ["protocolVersion"] = "0.2.0-draft.2",
                            ["accessVersion"] = "0.1.0-draft.1",
                            ["operation"] = "morphir.backend.generateModel",
                            ["irVersion"] = "4.0.0",
                            ["profile"] = "morphir-ir",
                            ["codec"] = "morphir-json",
                            ["layout"] = "document-tree",
                            ["contextualEncoding"] = "plain",
                        }),
                    ["limits"] = new JsonObject { ["maxFrameBytes"] = 32768 },
                },
            });

    /// <summary>Wire-accurate MEP 0.2 draft.2 describe payload with empty <c>modelTransport.tuples</c> and <c>modelAccess.tuples</c>.</summary>
    public static string WireDraft2EmptyTuples() =>
        Build(
            protocolVersions: ["0.2.0-draft.2"],
            capabilities: new JsonObject
            {
                ["modelTransport"] = new JsonObject
                {
                    ["tuples"] = new JsonArray(),
                    ["limits"] = new JsonObject { ["maxEncodedBytes"] = 1 },
                },
                ["modelAccess"] = new JsonObject
                {
                    ["tuples"] = new JsonArray(),
                    ["limits"] = new JsonObject { ["maxFrameBytes"] = 1 },
                },
            });

    private static string Build(IReadOnlyList<string> protocolVersions, JsonObject capabilities, string? claimsVersion = null)
    {
        var root = new JsonObject();
        if (claimsVersion is not null)
            root["claimsVersion"] = claimsVersion;
        root["protocolVersions"] = new JsonArray(protocolVersions.Select(v => JsonValue.Create(v)).ToArray<JsonNode?>());
        root["capabilities"] = capabilities;
        return root.ToJsonString();
    }

    private static JsonObject TransportEntry(string operation, string codec, string irVersion) =>
        new()
        {
            ["operation"] = operation,
            ["codec"] = codec,
            ["irVersion"] = irVersion,
        };

    private static JsonObject WireTransportTuple(string operation, string codec) =>
        new()
        {
            ["operation"] = operation,
            ["profile"] = "morphir-ir",
            ["codec"] = codec,
            ["envelopeVersion"] = "0.1.0-draft.1",
            ["irVersion"] = "4.0.0",
        };

    private static JsonObject FeatureSupport(string support, IReadOnlyList<string>? without = null)
    {
        var obj = new JsonObject { ["support"] = support };
        if (without is { Count: > 0 })
            obj["without"] = new JsonArray(without.Select(w => JsonValue.Create(w)).ToArray<JsonNode?>());
        return obj;
    }
}

/// <summary>
/// Shared named object-mother builders for MCK vNext observation JSON documents and embedded driver scripts.
/// </summary>
public static class MckObservationsMother
{
    /// <summary>Creates a passing observation record JSON object for <paramref name="caseId"/> and <paramref name="outputPath"/>.</summary>
    public static JsonObject OkRecord(string caseId, string outputPath) =>
        new()
        {
            ["caseId"] = caseId,
            ["status"] = "ok",
            ["outputPath"] = outputPath,
            ["outputDir"] = null,
            ["diagnostics"] = new JsonArray(),
            ["events"] = new JsonArray(),
            ["errorMessage"] = null,
        };

    /// <summary>Creates an <c>observations.json</c> document for a library-binding target.</summary>
    public static JsonObject LibraryBindingDocument(
        string schemaUrl,
        string kitDigest,
        string targetName,
        JsonNode claimsNode,
        IEnumerable<JsonNode> records)
    {
        var recordsArray = new JsonArray();
        foreach (var record in records)
            recordsArray.Add(record);

        return new JsonObject
        {
            ["$schema"] = schemaUrl,
            ["kitDigest"] = kitDigest,
            ["target"] = new JsonObject
            {
                ["kind"] = "library-binding",
                ["name"] = targetName,
                ["path"] = null,
                ["arguments"] = new JsonArray(),
            },
            ["claims"] = claimsNode.DeepClone(),
            ["records"] = recordsArray,
        };
    }

    /// <summary>Creates a prototype <c>observations.json</c> template (with one prototype record) for external binding test helpers.</summary>
    public static JsonObject BindingTemplate(string schemaUrl, string targetName) =>
        LibraryBindingDocument(
            schemaUrl,
            kitDigest: "",
            targetName: targetName,
            claimsNode: new JsonObject(),
            records: [OkRecord("__CASE_ID__", "__OUTPUT_PATH__")]);

    /// <summary>Legitimate ES-module driver exercising sandbox, <c>materializeInputs</c>, <c>treeDigest</c>, <c>process.spawn</c>, <c>observe</c>, and <c>actual.writeText</c>.</summary>
    public static string GoodCliUppercaseDriver() => """
        export function run(ctx) {
            const work = ctx.sandbox.create();
            const dir = work.path("proj");
            ctx.kit.materializeInputs(dir);
            const input = work.readText("proj/hello.txt").trim();
            const digest = work.treeDigest("proj");
            ctx.observe("digest", { digest });
            const proc = ctx.process.spawn(ctx.target.path, [...ctx.target.args, "check", "--help"], {
                cwd: dir,
                timeoutMs: 15000
            });
            const res = proc.waitExit();
            ctx.observe("help", { exitCode: res.exitCode });
            if (res.exitCode === 0) {
                ctx.actual.writeText("out.txt", input.toUpperCase() + "\n");
            }
        }
        """;

    /// <summary>Driver that spawns a waiting subprocess and hits a short <c>readLine</c> timeout.</summary>
    public static string RunawayReadLineDriver() => """
        export function run(ctx) {
            const work = ctx.sandbox.create();
            const proc = ctx.process.spawn(ctx.target.path, [...ctx.target.args, "bounded-generation", "observe"], {
                cwd: work.root,
                timeoutMs: 200
            });
            proc.readLine(200);
        }
        """;

    /// <summary>Driver that writes 512 KiB to a subprocess that never reads stdin.</summary>
    public static string BlockedStdinWriteDriver() => """
        export function run(ctx) {
            const work = ctx.sandbox.create();
            const proc = ctx.process.spawn(ctx.target.path, ctx.target.args, {
                cwd: work.root,
                timeoutMs: 250
            });
            const big = new Uint8Array(512 * 1024);
            proc.writeBytes(big);
        }
        """;

    /// <summary>Hostile driver passing a cyclic object to <c>ctx.observe</c>.</summary>
    public static string CyclicObserveDriver() => """
        export function run(ctx) {
            const x = {};
            x.a = x;
            x.b = x;
            ctx.observe("cycle", x);
        }
        """;

    /// <summary>Hostile driver passing an exponential shared-reference DAG to <c>ctx.observe</c>.</summary>
    public static string ExponentialDagObserveDriver() => """
        export function run(ctx) {
            let x = { v: 1 };
            for (let i = 0; i < 30; i++) {
                x = { a: x, b: x };
            }
            ctx.observe("dag", x);
        }
        """;

    /// <summary>Hostile driver passing a 1-billion-element sparse array to <c>ctx.actual.writeBytes</c>.</summary>
    public static string OversizedSparseWriteBytesDriver() => """
        export function run(ctx) {
            ctx.actual.writeBytes("big.bin", new Array(1_000_000_000));
        }
        """;

    /// <summary>Hostile driver passing a 1-million-element array to <c>ctx.process.spawn</c>.</summary>
    public static string OversizedSpawnArgsDriver() => """
        export function run(ctx) {
            ctx.process.spawn(ctx.target.path, new Array(1_000_000));
        }
        """;

    /// <summary>Minimal valid ES-module driver exporting an empty <c>run()</c>.</summary>
    public static string NoopDriver() => "export function run() {}\n";

    /// <summary>Minimal JS helper module for kit driver directory overwrite-protection tests.</summary>
    public static string HelperModule() => "export const helper = true;\n";

    /// <summary>Inline driver that writes <c>ok\n</c> to <c>out.txt</c>.</summary>
    public static string WriteOkOutputDriver() => """
        export function run(ctx) {
            ctx.actual.writeText("out.txt", "ok\n");
        }
        """;

    /// <summary>Inline driver that emits an observation without writing any actual output file.</summary>
    public static string NoopObserveDriver() => """
        export function run(ctx) {
            ctx.observe("noop", { ok: true });
        }
        """;

    /// <summary>Hostile driver that repeatedly observes a reused large payload to exceed cumulative observation storage.</summary>
    public static string RepeatedLargeObserveDriver() => """
        export function run(ctx) {
            const chunk = "a".repeat(256 * 1024);
            for (let i = 0; i < 64; i++) {
                ctx.observe("big", chunk);
            }
        }
        """;

    /// <summary>Hostile driver that observes a name full of JSON-escaped characters (<c>&lt;</c>) whose encoded size exceeds the budget.</summary>
    public static string EscapedLargeNameObserveDriver() => """
        export function run(ctx) {
            ctx.observe("<".repeat(60000), null);
        }
        """;

    /// <summary>Hostile driver that observes quote-heavy arrays whose raw JSON fits under the budget but whose string-escaped <c>payloadJson</c> exceeds it.</summary>
    public static string QuoteHeavyObserveDriver() => """
        export function run(ctx) {
            const arr = new Array(2000).fill("");
            for (let i = 0; i < 16; i++) {
                ctx.observe("q", arr);
            }
        }
        """;

    /// <summary>Hostile driver that throws a large exception message full of JSON-escaped characters (<c>&lt;</c>).</summary>
    public static string HugeEscapedErrorDriver() => """
        export function run() {
            throw new Error("<".repeat(300000));
        }
        """;

    /// <summary>Sentinel JSON document placed outside a sandbox to verify symlink materialization refusal.</summary>
    public static string SymlinkSentinelConfig() =>
        new JsonObject { ["preserved"] = true }.ToJsonString();

    /// <summary>Replacement JSON payload inside a symlink-escape test case that must never overwrite the sentinel.</summary>
    public static string SymlinkReplacementConfig() =>
        new JsonObject { ["overwritten"] = true }.ToJsonString();

    /// <summary>Original referenced expectation asset content for mid-run kit-tampering regressions.</summary>
    public static string ReferencedExpectAssetOriginal() => "original\n";

    /// <summary>Tampered replacement content written to a referenced expectation asset mid-run.</summary>
    public static string ReferencedExpectAssetTampered() => "tampered\n";

    /// <summary>Kit with a single external <c>--ref</c> expectation asset used to verify mid-run kit digest reload.</summary>
    public static string ReferencedExpectTamperKit(string id, string refPath) =>
        new MckKitBuilder()
            .WithCase(c => c
                .Named(id, "Referenced fixture tamper check")
                .WithMeta(requires: ["runtime.cli.compile-json"])
                .WithInput("in.txt", "input\n")
                .WithExpectRef("out.txt", refPath)
                .WithInlineScript(WriteOkOutputDriver()))
            .Build();
}

/// <summary>
/// Named fixture provider for oversized sparse output files used by sandbox and verifier boundary tests.
/// </summary>
public static class MckSparseFileMother
{
    /// <summary>Materializes a zero-filled sparse output file of <paramref name="byteLength"/> bytes at <paramref name="fullPath"/>.</summary>
    public static void WriteSparseOutput(string fullPath, long byteLength)
    {
        var parent = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        using var stream = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.SetLength(byteLength);
    }
}
