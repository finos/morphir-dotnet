// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
using System.Collections.Immutable;
using FluentAssertions;
using Foundatio.Mediator;
using Microsoft.Extensions.DependencyInjection;
using Morphir.Compilation;
using Morphir.Extensions;
using Morphir.Files;
using Morphir.Frontend.FSharp;
using Morphir.Tooling.Features.Compile;
using Morphir.Tooling.Scenarios;
using Morphir.Tooling.Features.Generate;
using Morphir.Tooling.Features.TaskRecords;
using Morphir.Tooling.Tests.Features.Compile;
using Morphir.Tooling.Tests.Features.TaskRecords;

namespace Morphir.Tooling.Tests.Features.Generate;

/// <summary>
/// Backend selection for <c>generate</c>, as <c>compile</c> selects a frontend: <c>--extension</c>, else
/// <c>[codegen.&lt;target&gt;].extension</c> of the project configuration; with neither, the registered built-in
/// backend of the target runs and the report keeps its members.
/// </summary>
[Category("PlatformSpecific")]
public sealed class GenerationExtensionSelectionTests
{
    private static RecordGenerationSettingsResolver Resolver() =>
        new(new CliGenerationSettingsResolver(), new FileSystemCompileConfigurationLoader(),
            new TaskStoreOptions { Diagnostics = TextWriter.Null, PollInterval = TimeSpan.FromMilliseconds(10) });

    private static InvocationContext Invocation(CompileWorkspace workspace) =>
        new(workspace.Root) { Environment = workspace.Context().Environment };

    private static CompileWorkspace Workspace(string? configuration = null)
    {
        var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml", "[project]\nname = \"car/rental\"\n" + (configuration ?? ""));
        File.Copy(Path.Combine(GenerateSteps.RepositoryRoot(), "tests", "Fixtures", "MorphirIR", "daily-rate-v4.json"), workspace.PathOf("model.json"));
        return workspace;
    }

    private static GenerateOverrides Explicit(CompileWorkspace workspace, string? extension = null) =>
        new(workspace.PathOf("model.json"), "fsharp", workspace.PathOf("gen")) { Extension = extension, Project = workspace.Root };

    private static async Task<GenerationSettings> Settings(CompileWorkspace workspace, GenerateOverrides overrides)
    {
        var resolved = await Resolver().ResolveAsync(overrides, Invocation(workspace), default);
        resolved.Should().BeOfType<Outcome<GenerationSettings>.Success>(resolved.ToString());
        return ((Outcome<GenerationSettings>.Success)resolved).Value;
    }

    [Test]
    public async Task WithoutASelectionTheSettingsNameNoExtension()
    {
        using var workspace = Workspace();
        (await Settings(workspace, Explicit(workspace))).Extension.Should().BeNull();
    }

    [Test]
    public async Task TheExtensionOptionSelectsAnExtensionFromTheCommandLine()
    {
        using var workspace = Workspace();
        var extension = (await Settings(workspace, Explicit(workspace, "backend-guest"))).Extension;
        extension.Should().NotBeNull();
        extension!.Value.Should().Be("backend-guest");
        extension.Origin.Should().Be(new SettingOrigin.CommandLine("--extension"));
    }

    [Test]
    public async Task TheConfigurationKeyOfTheTargetSelectsAnExtension()
    {
        using var workspace = Workspace("\n[codegen.fsharp]\nextension = \"backend-guest\"\n");
        var extension = (await Settings(workspace, Explicit(workspace))).Extension;
        extension.Should().NotBeNull();
        extension!.Value.Should().Be("backend-guest");
        extension.Origin.Should().BeOfType<SettingOrigin.Configuration>();
        ((SettingOrigin.Configuration)extension.Origin).Key.Should().Be("codegen.fsharp.extension");
    }

    [Test]
    public async Task TheExtensionOptionOverridesTheConfigurationKey()
    {
        using var workspace = Workspace("\n[codegen.fsharp]\nextension = \"configured-guest\"\n");
        var extension = (await Settings(workspace, Explicit(workspace, "command-line-guest"))).Extension;
        extension!.Value.Should().Be("command-line-guest");
        extension.Origin.Should().Be(new SettingOrigin.CommandLine("--extension"));
    }

    [Test]
    public async Task TheKeyOfAnotherTargetIsNotRead()
    {
        using var workspace = Workspace("\n[codegen.csharp]\nextension = \"csharp-guest\"\n");
        (await Settings(workspace, Explicit(workspace))).Extension.Should().BeNull();
    }

    [Test]
    public async Task TheKeysOfTheTargetTableAreConfiguredBackendOptionsBesideTheCommandLine()
    {
        using var workspace = Workspace("\n[codegen.fsharp]\nfloat_equality = \"ieee\"\ntail_recursion = \"loop\"\nextension = \"backend-guest\"\n");
        var settings = await Settings(workspace, Explicit(workspace) with { Options = ["float-equality=clr"] });

        // A key of the table is the option with '-' for '_'. extension selects the backend and is not an option.
        settings.Options.Configured.Keys.Should().BeEquivalentTo("float-equality", "tail-recursion");
        settings.Options.Configured["float-equality"].GetString().Should().Be("ieee");
        // The command line stays apart, because the carrier in the model is between the two.
        settings.Options.Values["float-equality"].GetString().Should().Be("clr");
    }

    private const string AvroTable = "\n[codegen.avro]\nextension = \"avro-guest\"\n";

    private static GenerateOverrides Avro(CompileWorkspace workspace) => Explicit(workspace) with { Target = "avro" };

    private static async Task<GenerationFailure> Refusal(CompileWorkspace workspace, GenerateOverrides overrides)
    {
        var resolved = await Resolver().ResolveAsync(overrides, Invocation(workspace), default);
        return resolved.Should().BeOfType<Outcome<GenerationSettings>.Failure>(resolved.ToString()).Subject.Error;
    }

    [Test]
    public async Task TheKeysOfTheTargetTableGoToTheExtensionWithTheirNamesAndValues()
    {
        using var workspace = Workspace(AvroTable
            + "representation = \"idl\"\ndecimal_scale = 4\nstrict = true\nratio = 0.5\nmodules = [\"Quote\", \"Status\"]\n"
            + "\n[codegen.avro.type_mappings]\n\"acme:quote#money\" = { logical_type = \"decimal\", sizes = [1, 2] }\n");

        var values = (await Settings(workspace, Avro(workspace))).Options.Values;
        values.ToDictionary(pair => pair.Key, pair => pair.Value.GetRawText()).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["representation"] = "\"idl\"",
            ["decimal_scale"] = "4",
            ["strict"] = "true",
            ["ratio"] = "0.5",
            ["modules"] = "[\"Quote\",\"Status\"]",
            ["type_mappings"] = "{\"acme:quote#money\":{\"logical_type\":\"decimal\",\"sizes\":[1,2]}}",
        });
    }

    [Test]
    public async Task AnOptionWinsOverTheSameKeyOfTheTargetTable()
    {
        using var workspace = Workspace(AvroTable + "representation = \"idl\"\ndecimal_scale = 4\n");
        var values = (await Settings(workspace, Avro(workspace) with { Options = ["decimal_scale=9"] })).Options.Values;
        values["decimal_scale"].GetInt32().Should().Be(9);
        values["representation"].GetString().Should().Be("idl");
    }

    [Test]
    public async Task TheKeysGoToAnExtensionThatTheCommandLineSelects()
    {
        using var workspace = Workspace("\n[codegen.avro]\ndecimal_scale = 4\n");
        foreach (var overrides in new[]
                 {
                     Avro(workspace) with { Extension = "avro-guest" },
                     Avro(workspace) with { ExtensionId = "org.example.avro" },
                 })
            (await Settings(workspace, overrides)).Options.Values["decimal_scale"].GetInt32().Should().Be(4);
    }

    [Test]
    public async Task TwoKeysThatDifferOnlyInTheSeparatorAreTwoOptionsOfAnExtension()
    {
        using var workspace = Workspace("\n[codegen.avro]\nfoo_bar = 1\nfoo-bar = 2\n");
        foreach (var overrides in new[]
                 {
                     Avro(workspace) with { Extension = "avro-guest" },
                     Avro(workspace) with { ExtensionId = "org.example.avro" },
                 })
        {
            var options = (await Settings(workspace, overrides)).Options;
            options.Values["foo_bar"].GetInt32().Should().Be(1);
            options.Values["foo-bar"].GetInt32().Should().Be(2);
            // A built-in backend has one option for the two spellings, and the option's own spelling wins.
            options.Configured["foo-bar"].GetInt32().Should().Be(2);
        }
    }

    [Test]
    public async Task TheKeysDoNotGoToABuiltInBackendAsCommandLineOptions()
    {
        using var workspace = Workspace("\n[codegen.fsharp]\nsince = 2027-01-02\nformat = false\n");
        (await Settings(workspace, Explicit(workspace))).Options.Values.Should().BeEmpty();
    }

    [Test]
    [Arguments("since = 2027-01-02", "codegen.avro.since", "date or time")]
    [Arguments("ratio = inf", "codegen.avro.ratio", "not finite")]
    [Arguments("dates = [2027-01-02]", "codegen.avro.dates", "date or time")]
    [Arguments("release = { since = 2027-01-02 }", "codegen.avro.release.since", "date or time")]
    [Arguments("token = { env = \"AVRO_TOKEN\" }", "codegen.avro.token", "secret reference")]
    [Arguments("registry = { user = \"me\", token = { file = \"token.txt\" } }", "codegen.avro.registry.token", "secret reference")]
    public async Task AValueThatAnExtensionCannotGetIsRefusedWithItsKeyAndFile(string line, string key, string reason)
    {
        using var workspace = Workspace(AvroTable + line + "\n");
        var failure = await Refusal(workspace, Avro(workspace));
        failure.Kind.Should().Be(GenerationFailureKind.Invocation);
        var diagnostic = failure.Diagnostics.Single();
        diagnostic.Code.Should().Be("invalid-backend-option");
        // The configuration names its files with '/' on each operating system.
        diagnostic.Message.Should().Contain($"{key} ").And.Contain(workspace.PathOf("morphir.toml").Replace('\\', '/')).And.Contain(reason)
            .And.NotContain("AVRO_TOKEN").And.NotContain("token.txt");
    }

    [Test]
    public async Task ATargetTableThatIsASecretReferenceIsRefused()
    {
        // A table whose only key is env, file, command or keyring is a secret reference, also when it is the target table.
        using var workspace = Workspace("\n[codegen.avro]\nfile = \"schema.avsc\"\n");
        var failure = await Refusal(workspace, Avro(workspace) with { Extension = "avro-guest" });
        failure.Diagnostics.Single().Message.Should().Contain("codegen.avro ").And.Contain("secret reference");
    }

    [Test]
    public async Task AnOptionReplacesAKeyThatHasNoJsonForm()
    {
        using var workspace = Workspace(AvroTable + "since = 2027-01-02\n");
        var values = (await Settings(workspace, Avro(workspace) with { Options = ["since=2027-01-03"] })).Options.Values;
        values["since"].GetString().Should().Be("2027-01-03");
    }

    [Test]
    public async Task AMalformedKeyOfTheCSharpTableFailsBeforeGeneration()
    {
        using var workspace = Workspace("\n[codegen.csharp]\nfloat_equality = \"maybe\"\n");
        var resolved = await Resolver().ResolveAsync(Explicit(workspace) with { Target = "csharp" }, Invocation(workspace), default);
        var failure = ((Outcome<GenerationSettings>.Failure)resolved).Error;
        failure.Kind.Should().Be(GenerationFailureKind.Invocation);
        failure.Diagnostics.Should().Contain(d => d.Message.Contains("float_equality", StringComparison.Ordinal));
    }

    [Test]
    public async Task AnEmptyExtensionIsAnInvocationFailure()
    {
        using var workspace = Workspace();
        var resolved = await Resolver().ResolveAsync(Explicit(workspace, " "), Invocation(workspace), default);
        var failure = resolved.Should().BeOfType<Outcome<GenerationSettings>.Failure>().Subject.Error;
        failure.Kind.Should().Be(GenerationFailureKind.Invocation);
        failure.Diagnostics.Single().Code.Should().Be("invalid-extension");
        failure.Diagnostics.Single().Message.Should().Contain("--extension");
    }

    [Test]
    public async Task WithoutAnInputTheKeyIsReadFromTheProjectOfTheCompileRecord()
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml", "[project]\nname = \"acme/car-rental\"\n\n[frontend]\nlanguage = \"fsharp\"\n\n[codegen.fsharp]\nextension = \"backend-guest\"\n");
        workspace.Write("src/Rates.fs", CompileRunnerTests.Rates);
        workspace.Write("src/Pricing.fs", CompileRunnerTests.Pricing);
        var compiled = CompileHandler.Fold(await CompileRunners.Events(CompileRunners.Create([FSharpFrontend.Registration]),
            new CompileOverrides { Inputs = ["src/Rates.fs", "src/Pricing.fs"] }, workspace.Context()));
        compiled.ExitCode.Should().Be(0);

        var resolved = await Resolver().ResolveAsync(new GenerateOverrides(Target: "fsharp", Output: "gen"), Invocation(workspace), default);
        var settings = resolved.Should().BeOfType<Outcome<GenerationSettings>.Success>().Subject.Value;
        using var lease = settings.InputLease;
        settings.Extension!.Value.Should().Be("backend-guest");
    }

    /// <summary>A connected external backend that records the request and returns one file.</summary>
    private sealed class StubExternal(string id = "org.example.stub-backend") : IExternalGenerationBackend
    {
        public bool Generated { get; private set; }
        public bool Disposed { get; private set; }
        public BackendDescriptor Descriptor { get; } = new(ExtensionId.Create(id), ExtensionName.Create("Stub backend"), TargetId.Create("fsharp"),
            [new(Morphir.IR.Model.ModelFamily.V4, Morphir.Extensions.SourceFormatVersions.Create("4", "4.0.0"), Morphir.IR.Model.DistributionKind.Library)]);
        public string ExtensionVersion => "9.9.9";
        public string Transport => "mep";
        public Outcome<ValidatedBackendOptions> ValidateOptions(BackendOptions options) => new Outcome<ValidatedBackendOptions>.Success(new Validated());
        public ValueTask<Outcome<GenerationArtifacts>> GenerateAsync(BackendGenerationRequest request, CancellationToken ct)
        {
            Generated = true;
            var tree = VFileTree.OfFiles([KeyValuePair.Create("Stub.fs", VFileModule.ofText("Stub.fs", "module Stub"))]);
            return ValueTask.FromResult<Outcome<GenerationArtifacts>>(new Outcome<GenerationArtifacts>.Success(new(tree, [])));
        }
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
        private sealed record Validated : ValidatedBackendOptions;
    }

    /// <summary>A connector that records its requests and returns the stub, or a failure.</summary>
    private sealed class StubConnector(Outcome<IExternalGenerationBackend> outcome) : IBackendExtensionConnector
    {
        public List<BackendExtensionRequest> Requests { get; } = [];
        public Task<Outcome<IExternalGenerationBackend>> ConnectAsync(BackendExtensionRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(outcome);
        }
    }

    private static Task<Outcome<GenerationSuccess>> Handle(CompileWorkspace workspace, GenerateOverrides overrides, IBackendExtensionConnector connector) =>
        GenerateHandler.Handle(new GenerateRequest(overrides, Invocation(workspace)), Resolver(), new GenerationModelLoader(new BoundedModelCapture()),
            new RegisteredBackendResolver([new FSharpGenerationBackend()]), new GenerationPublisher(), connector, [new FSharpGenerationBackend()], default);

    [Test]
    public async Task ASelectedExtensionRunsInsteadOfTheBuiltInAndTheResultNamesIt()
    {
        using var workspace = Workspace();
        var stub = new StubExternal();
        var connector = new StubConnector(new Outcome<IExternalGenerationBackend>.Success(stub));

        var outcome = await Handle(workspace, Explicit(workspace, "stub-guest"), connector);
        var success = outcome.Should().BeOfType<Outcome<GenerationSuccess>.Success>(outcome.ToString()).Subject.Value;
        success.Backend.Should().Be("org.example.stub-backend");
        success.BackendTransport.Should().Be("mep");
        success.BackendVersion.Should().Be("9.9.9");
        success.Publication.Artifacts.Should().Equal("Stub.fs");
        stub.Generated.Should().BeTrue();
        stub.Disposed.Should().BeTrue("the run ends the extension's session");
        connector.Requests.Single().Extension.Value.Should().Be("stub-guest");
        connector.Requests.Single().Target.Value.Should().Be("fsharp");
        connector.Requests.Single().WorkingDirectory.Should().Be(workspace.Root);

        var report = GenerationReport.From(outcome, Explicit(workspace, "stub-guest"));
        report.BackendTransport.Should().Be("mep");
        report.ToJson().Should().Contain("\"backendTransport\": \"mep\"").And.Contain("\"backendVersion\": \"9.9.9\"");
    }

    [Test]
    public async Task WithoutASelectionTheBuiltInRunsTheConnectorIsNotCalledAndTheReportKeepsItsMembers()
    {
        using var workspace = Workspace();
        var connector = new StubConnector(new Outcome<IExternalGenerationBackend>.Success(new StubExternal()));

        var outcome = await Handle(workspace, Explicit(workspace), connector);
        var success = outcome.Should().BeOfType<Outcome<GenerationSuccess>.Success>(outcome.ToString()).Subject.Value;
        success.Backend.Should().Be("morphir.fsharp");
        success.BackendTransport.Should().BeNull();
        connector.Requests.Should().BeEmpty();

        using var json = System.Text.Json.JsonDocument.Parse(GenerationReport.From(outcome, Explicit(workspace)).ToJson());
        json.RootElement.EnumerateObject().Select(member => member.Name).Should().Equal(
            "success", "exitCode", "target", "backend", "input", "output", "sourceVersion", "family", "distributionKind",
            "representation", "artifacts", "written", "unchanged", "removed", "diagnostics", "failureKind", "formatting");
    }

    [Test]
    public async Task AConnectionFailureIsTheGenerationFailureAndPublishesNothing()
    {
        using var workspace = Workspace();
        var failure = GenerationFailure.One(GenerationFailureKind.Operational, "extension.unavailable", "Extension no-such-guest did not start.");
        var connector = new StubConnector(new Outcome<IExternalGenerationBackend>.Failure(failure));

        var outcome = await Handle(workspace, Explicit(workspace, "no-such-guest"), connector);
        var error = outcome.Should().BeOfType<Outcome<GenerationSuccess>.Failure>().Subject.Error;
        error.Diagnostics.Single().Code.Should().Be("extension.unavailable");
        GenerationReport.From(outcome, Explicit(workspace, "no-such-guest")).ExitCode.Should().Be(2);
        Directory.Exists(workspace.PathOf("gen")).Should().BeFalse();
    }

    [Test]
    public async Task AnExtensionThatGivesTheIdOfABuiltInIsRefusedAndNothingIsGenerated()
    {
        using var workspace = Workspace();
        var stub = new StubExternal("morphir.fsharp");
        var connector = new StubConnector(new Outcome<IExternalGenerationBackend>.Success(stub));

        var outcome = await Handle(workspace, Explicit(workspace, "impostor-guest"), connector);
        var error = outcome.Should().BeOfType<Outcome<GenerationSuccess>.Failure>(outcome.ToString()).Subject.Error;
        error.Diagnostics.Single().Code.Should().Be("extension.unavailable");
        error.Diagnostics.Single().Message.Should().Contain("morphir.fsharp").And.Contain("built-in");
        stub.Generated.Should().BeFalse();
        stub.Disposed.Should().BeTrue("the refused extension's session ends");
        Directory.Exists(workspace.PathOf("gen")).Should().BeFalse();
    }

    [Test]
    public async Task TheMediatorRunsTheHandlerWithTheRegisteredBuiltInsSoAnImpostorIsRefused()
    {
        using var workspace = Workspace();
        var stub = new StubExternal("morphir.fsharp");
        using var app = MorphirCli.CreateBuilder([])
            .ConfigureServices(services => services.AddSingleton<IBackendExtensionConnector>(
                new StubConnector(new Outcome<IExternalGenerationBackend>.Success(stub))))
            .AddScenario<GenerationScenario>()
            .Build();
        var mediator = app.Services.GetRequiredService<IMediator>();

        var outcome = await mediator.InvokeAsync<Outcome<GenerationSuccess>>(new GenerateRequest(Explicit(workspace, "impostor-guest"), Invocation(workspace)));
        var error = outcome.Should().BeOfType<Outcome<GenerationSuccess>.Failure>(outcome.ToString()).Subject.Error;
        error.Diagnostics.Single().Message.Should().Contain("built-in");
        stub.Generated.Should().BeFalse();
    }

    /// <summary>A workspace whose discovered morphir.toml does not load, and a resolver that writes its warnings.</summary>
    private static (CompileWorkspace Workspace, RecordGenerationSettingsResolver Resolver, StringWriter Warnings) Broken()
    {
        var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml", "[project\nname = broken");
        File.Copy(Path.Combine(GenerateSteps.RepositoryRoot(), "tests", "Fixtures", "MorphirIR", "daily-rate-v4.json"), workspace.PathOf("model.json"));
        var warnings = new StringWriter();
        var resolver = new RecordGenerationSettingsResolver(new CliGenerationSettingsResolver(), new FileSystemCompileConfigurationLoader(),
            new TaskStoreOptions { Diagnostics = TextWriter.Null, PollInterval = TimeSpan.FromMilliseconds(10) }, warnings);
        return (workspace, resolver, warnings);
    }

    [Test]
    public async Task WithOnlyInputABrokenDiscoveredConfigurationIsAWarningAndTheBuiltInRuns()
    {
        var (workspace, resolver, warnings) = Broken();
        using var _ = workspace;
        var overrides = new GenerateOverrides(workspace.PathOf("model.json"), "fsharp", workspace.PathOf("gen"));

        var resolved = await resolver.ResolveAsync(overrides, Invocation(workspace), default);
        var settings = resolved.Should().BeOfType<Outcome<GenerationSettings>.Success>(resolved.ToString()).Subject.Value;
        settings.Extension.Should().BeNull("the built-in backend runs");
        warnings.ToString().Should().StartWith("warning:").And.Contain("morphir.toml").And.Contain("[codegen.fsharp].extension");
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(true, true)]
    public async Task AnExplicitExtensionWithABrokenConfigurationRunsWithAWarningThatItsKeysWereNotRead(bool project, bool installed)
    {
        var (workspace, resolver, warnings) = Broken();
        using var _ = workspace;
        var overrides = new GenerateOverrides(workspace.PathOf("model.json"), "avro", workspace.PathOf("gen"))
        {
            Extension = installed ? null : "avro-guest",
            ExtensionId = installed ? "org.example.avro" : null,
            Project = project ? workspace.Root : null,
        };

        var resolved = await resolver.ResolveAsync(overrides, Invocation(workspace), default);
        resolved.Should().BeOfType<Outcome<GenerationSettings>.Success>(resolved.ToString());
        warnings.ToString().Should().StartWith("warning:").And.Contain("morphir.toml").And.Contain("[codegen.avro]").And.NotContain("built-in");
    }

    [Test]
    public async Task TheWarningNamesTheQuotedTableOfADottedTarget()
    {
        var (workspace, resolver, warnings) = Broken();
        using var _ = workspace;
        var overrides = new GenerateOverrides(workspace.PathOf("model.json"), "acme.codegen", workspace.PathOf("gen"));

        await resolver.ResolveAsync(overrides, Invocation(workspace), default);
        warnings.ToString().Should().Contain("[codegen.\"acme.codegen\"].extension", "a dotted target id is one quoted TOML key");
    }

    [Test]
    public async Task WithProjectOrConfigABrokenConfigurationStillFails()
    {
        var (workspace, resolver, warnings) = Broken();
        using var _ = workspace;
        var model = workspace.PathOf("model.json");

        foreach (var overrides in new[]
                 {
                     new GenerateOverrides(model, "fsharp", workspace.PathOf("gen")) { Project = workspace.Root },
                     new GenerateOverrides(model, "fsharp", workspace.PathOf("gen")) { Config = workspace.PathOf("morphir.toml") },
                 })
        {
            var resolved = await resolver.ResolveAsync(overrides, Invocation(workspace), default);
            resolved.Should().BeOfType<Outcome<GenerationSettings>.Failure>("the user asked for this configuration");
        }
        warnings.ToString().Should().BeEmpty();
    }

    [Test]
    public async Task WithOnlyInputALoadedConfigurationStillSelectsItsExtension()
    {
        using var workspace = Workspace("\n[codegen.fsharp]\nextension = \"configured-guest\"\n");
        var overrides = new GenerateOverrides(workspace.PathOf("model.json"), "fsharp", workspace.PathOf("gen"));
        (await Settings(workspace, overrides)).Extension!.Value.Should().Be("configured-guest");
    }

    [Test]
    public async Task ADottedTargetSelectsTheExtensionOfItsQuotedCodegenTable()
    {
        // TargetId accepts dotted ids. In TOML the id is one quoted key: [codegen."acme.codegen"].
        using var workspace = Workspace("\n[codegen.\"acme.codegen\"]\nextension = \"dotted-guest\"\n");
        var overrides = new GenerateOverrides(workspace.PathOf("model.json"), "acme.codegen", workspace.PathOf("gen")) { Project = workspace.Root };

        var extension = (await Settings(workspace, overrides)).Extension;
        extension.Should().NotBeNull("the configured guest of the dotted target is selected");
        extension!.Value.Should().Be("dotted-guest");
        extension.Origin.Should().BeOfType<SettingOrigin.Configuration>()
            .Which.Key.Should().Be("codegen.\"acme.codegen\".extension", "the key names the target as one quoted segment");
    }

    [Test]
    public async Task ADottedTargetDoesNotReadTheTableOfItsSegments()
    {
        // [codegen.acme.codegen] is the table codegen > acme > codegen, not the target acme.codegen.
        using var workspace = Workspace("\n[codegen.acme.codegen]\nextension = \"segment-guest\"\n");
        var overrides = new GenerateOverrides(workspace.PathOf("model.json"), "acme.codegen", workspace.PathOf("gen")) { Project = workspace.Root };
        (await Settings(workspace, overrides)).Extension.Should().BeNull();
    }
}
