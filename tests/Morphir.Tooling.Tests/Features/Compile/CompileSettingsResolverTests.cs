// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
using FluentAssertions;
using Morphir.Compilation;
using FormatVersion = Morphir.IR.Versioning.FormatVersion;
using Morphir.Tooling.Features.Compile;
using Morphir.Tooling.Features.Extensions;
using Morphir.Tooling.Features.TaskRecords;

namespace Morphir.Tooling.Tests.Features.Compile;

/// <summary>Task 4.2: compile settings precedence, origins and exact format versions (CLI-1, VER-1, SRC-2).</summary>
[Category("PlatformSpecific")]
public sealed class CompileSettingsResolverTests
{
    private static readonly ProjectCompileSettingsResolver Resolver = new();

    private static CompileSettings Passed(Checked<CompileSettings> result)
    {
        result.TryGetValue(out var settings).Should().BeTrue(string.Join("\n", result.Diagnostics));
        return settings!;
    }

    private static string[] Codes(Checked<CompileSettings> result) =>
        [.. result.Diagnostics.Where(d => d.IsError).Select(d => d.CodeOrNull?.Value ?? "")];

    [Test]
    public void TheCommandLineOverridesTheConfiguration()
    {
        using var workspace = new CompileWorkspace();
        var file = workspace.Write("morphir.toml", "[project]\nname = \"acme/car-rental\"\n\n[ir]\nformat_version = 3\n");
        var settings = Passed(Resolver.Resolve(new CompileOverrides { IrVersion = "4" }, workspace.Context()));
        settings.IrVersion.Value.Text.Should().Be("4");
        settings.IrVersion.Origin.Should().Be(new SettingOrigin.CommandLine("--ir-version"));
        settings.Package.Value.Text.Should().Be("acme/car-rental");
        settings.Package.Origin.Should().BeOfType<SettingOrigin.Configuration>()
            .Which.File.Should().EndWith("morphir.toml");
        Path.GetFullPath(((SettingOrigin.Configuration)settings.Package.Origin).File).Should().Be(Path.GetFullPath(file));
    }

    [Test]
    public void TheKeysOfEachFrontendTableAreItsExtraOptionsWithADashForAnUnderscore()
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml",
            "[project]\nname = \"acme/car-rental\"\n\n[frontend.csharp]\nextension = \"csharp-guest\"\nproject_file = \"Model.csproj\"\nloop_lowering = \"recursion\"\n\n[frontend.fsharp]\nsome_flag = true\n");
        var settings = Passed(Resolver.Resolve(new CompileOverrides { Inputs = ["Model.cs"] }, workspace.Context()));
        settings.FrontendOptionsOf(LanguageId.Create("csharp")).Select(pair => $"{pair.Key}={pair.Value.GetRawText()}")
            .Should().Equal("loop-lowering=\"recursion\"");
        settings.FrontendOptionsOf(LanguageId.Create("fsharp")).Select(pair => $"{pair.Key}={pair.Value.GetRawText()}")
            .Should().Equal("some-flag=true");
        settings.FrontendOptionsOf(LanguageId.Create("elm")).Should().BeEmpty();
    }

    private static InstructionBudget Budget
    {
        get
        {
            InstructionBudget.TryParse("8000000000", out var budget).Should().BeTrue();
            return budget!;
        }
    }

    [Test]
    public void TheInstructionBudgetGoesToTheConfiguredWasmFrontend()
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml", "[project]\nname = \"acme/demo\"\n\n[extensions.python]\npath = \"python.wasm\"\n");
        var overrides = new CompileOverrides { Language = "python", Inputs = ["add.py"] };
        Passed(Resolver.Resolve(overrides with { InstructionBudget = Budget }, workspace.Context())).InstructionBudget.Should().Be(Budget);
        Passed(Resolver.Resolve(overrides, workspace.Context())).InstructionBudget.Should().BeNull();
    }

    [Test]
    [Arguments(null)]
    [Arguments("python-guest")]
    public void AnInstructionBudgetForABuiltInOrAProcessFrontendIsRefused(string? extension)
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml", "[project]\nname = \"acme/demo\"\n");
        var result = Resolver.Resolve(
            new CompileOverrides { Language = "python", Inputs = ["add.py"], Extension = extension, InstructionBudget = Budget }, workspace.Context());
        Codes(result).Should().Equal("compile.invalid_arguments");
    }

    [Test]
    public void TheConfiguredIntegerVersionAppliesWithoutAFlag()
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml", "[project]\nname = \"acme/car-rental\"\n\n[ir]\nformat_version = 3\n");
        var settings = Passed(Resolver.Resolve(new CompileOverrides(), workspace.Context()));
        settings.IrVersion.Value.Text.Should().Be("3");
        settings.IrVersion.Value.Version.Should().Be(FormatVersion.NewClassic(3));
        settings.IrVersion.Origin.Should().BeOfType<SettingOrigin.Configuration>().Which.Key.Should().Be("ir.format_version");
    }

    [Test]
    public void OutsideAnyProjectTheDefaultsApply()
    {
        using var workspace = new CompileWorkspace();
        var input = workspace.Write("A.fs", "module A\nlet x = 1\n");
        var settings = Passed(Resolver.Resolve(new CompileOverrides
        {
            Language = "fsharp",
            Inputs = ["A.fs"],
            PackageName = "acme/demo"
        }, workspace.Context()));
        settings.ProjectRoot.Should().BeNull();
        settings.IrVersion.Value.Text.Should().Be("4");
        settings.IrVersion.Origin.Should().Be(SettingOrigin.Default.Instance);
        settings.ExposedModules.Should().BeNull("every module is exposed");
        settings.Language!.Value.Value.Should().Be("fsharp");
        settings.Sources.Should().BeOfType<SourceRequest.Inputs>().Which.Paths.Should().Equal(input);
    }

    [Test]
    [Arguments("4.1.0-draft.1")]
    [Arguments("4.0.0")]
    [Arguments("4.0.0+build.5")]
    public void AFormatVersionKeepsItsExactSpelling(string version)
    {
        using var workspace = new CompileWorkspace();
        var settings = Passed(Resolver.Resolve(new CompileOverrides { IrVersion = version, PackageName = "acme/demo" }, workspace.Context()));
        settings.IrVersion.Value.Text.Should().Be(version);
    }

    [Test]
    public void AReleaseSpellingSelectsTheSameWriterAsTheInteger()
    {
        var writers = WriterRegistry.Create([new ClassicIrWriter(), new V4IrWriter()]);
        using var workspace = new CompileWorkspace();
        var release = Passed(Resolver.Resolve(new CompileOverrides { IrVersion = "4.0.0", PackageName = "acme/demo" }, workspace.Context()));
        var integer = Passed(Resolver.Resolve(new CompileOverrides { IrVersion = "4", PackageName = "acme/demo" }, workspace.Context()));
        writers.Resolve(release.IrVersion.Value.Version).TryGetValue(out var fromRelease).Should().BeTrue();
        writers.Resolve(integer.IrVersion.Value.Version).TryGetValue(out var fromInteger).Should().BeTrue();
        fromRelease!.Writer.Should().BeSameAs(fromInteger!.Writer);
        release.IrVersion.Value.Text.Should().Be("4.0.0", "the report records the requested spelling");
    }

    [Test]
    public void AConfiguredPreReleaseVersionIsKept()
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml", "[project]\nname = \"acme/demo\"\n\n[ir]\nformat_version = \"4.1.0-draft.1\"\n");
        var settings = Passed(Resolver.Resolve(new CompileOverrides(), workspace.Context()));
        settings.IrVersion.Value.Text.Should().Be("4.1.0-draft.1");
    }

    [Test]
    public void TheConfiguredProjectFileOfTheSelectedLanguageIsTheSource()
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml",
            "[project]\nname = \"acme/car-rental\"\n\n[frontend]\nlanguage = \"fsharp\"\n\n[frontend.fsharp]\nproject_file = \"src/Acme.CarRental.fsproj\"\n");
        var settings = Passed(Resolver.Resolve(new CompileOverrides(), workspace.Context()));
        var source = settings.Sources.Should().BeOfType<SourceRequest.ProjectFile>().Which;
        source.Path.Should().Be(workspace.PathOf("src/Acme.CarRental.fsproj"));
        source.Origin.Should().BeOfType<SettingOrigin.Configuration>().Which.Key.Should().Be("frontend.fsharp.project_file");
        settings.Language!.Origin.Should().BeOfType<SettingOrigin.Configuration>();
    }

    [Test]
    public void AnotherLanguagesTableIsNotRead()
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml",
            "[project]\nname = \"acme/car-rental\"\nsource_directory = \"lib\"\n\n[frontend]\nlanguage = \"fsharp\"\n\n[frontend.csharp]\nproject_file = \"src/Acme.csproj\"\n");
        var settings = Passed(Resolver.Resolve(new CompileOverrides(), workspace.Context()));
        settings.Sources.Should().BeOfType<SourceRequest.SourceDirectory>().Which.Path.Should().Be(workspace.PathOf("lib"));
    }

    [Test]
    public void CommandLineSourcesReplaceTheConfiguredProjectFile()
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml",
            "[project]\nname = \"acme/car-rental\"\n\n[frontend]\nlanguage = \"fsharp\"\n\n[frontend.fsharp]\nproject_file = \"src/Acme.CarRental.fsproj\"\n");
        var settings = Passed(Resolver.Resolve(new CompileOverrides { Inputs = ["src/Rates.fs", "src/Pricing.fs"] }, workspace.Context()));
        settings.Sources.Should().BeOfType<SourceRequest.Inputs>().Which.Paths
            .Should().Equal(workspace.PathOf("src/Rates.fs"), workspace.PathOf("src/Pricing.fs"));
    }

    [Test]
    public void WithoutALanguageNoProjectFileKeyIsRead()
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml",
            "[project]\nname = \"acme/car-rental\"\n\n[frontend.fsharp]\nproject_file = \"src/Acme.CarRental.fsproj\"\n");
        var settings = Passed(Resolver.Resolve(new CompileOverrides(), workspace.Context()));
        settings.Language.Should().BeNull("the upstream default language is not a selection");
        settings.Sources.Should().BeOfType<SourceRequest.SourceDirectory>().Which.Path.Should().Be(workspace.PathOf("src"));
        settings.UnreadProjectFileKeys.Should().Equal("frontend.fsharp.project_file");
    }

    [Test]
    public void ProjectFileAndInputCannotBeCombined()
    {
        using var workspace = new CompileWorkspace();
        var result = Resolver.Resolve(new CompileOverrides
        {
            ProjectFile = "Acme.CarRental.fsproj",
            Inputs = ["Extra.fs"],
            PackageName = "acme/demo"
        }, workspace.Context());
        Codes(result).Should().Equal("sources.conflicting_source_options");
    }

    [Test]
    public void TheProjectOptionSelectsAProjectDirectory()
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("app/morphir.toml", "[project]\nname = \"acme/app\"\n\n[ir]\nformat_version = 2\n");
        var settings = Passed(Resolver.Resolve(new CompileOverrides { Project = "app" }, workspace.Context()));
        settings.Package.Value.Text.Should().Be("acme/app");
        settings.IrVersion.Value.Text.Should().Be("2");
        settings.ProjectRoot.Should().Be(workspace.PathOf("app"));
        settings.OutDirectory.Should().Be(workspace.PathOf("app/.morphir/out"));
    }

    [Test]
    public void AMissingPackageNameFails()
    {
        using var workspace = new CompileWorkspace();
        Codes(Resolver.Resolve(new CompileOverrides { Inputs = ["A.fs"] }, workspace.Context()))
            .Should().Equal("compile.package_required");
    }

    [Test]
    public void AnInvalidFormatVersionFails()
    {
        using var workspace = new CompileWorkspace();
        Codes(Resolver.Resolve(new CompileOverrides { IrVersion = "four", PackageName = "acme/demo" }, workspace.Context()))
            .Should().Equal("compile.invalid_setting");
    }

    private static Checked<CompileSettings> ResolveWith(ProjectToml toml, CompileOverrides? overrides = null)
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml", toml.Build());
        return Resolver.Resolve(overrides ?? new CompileOverrides(), workspace.Context());
    }

    private static string Listed(Checked<CompileSettings> result) => string.Join("\n", result.Diagnostics);

    [Test]
    public void TheDefaultLayoutIsASingleFile()
    {
        var settings = Passed(ResolveWith(ProjectToml.AProject()));
        settings.IrLayout.Value.Should().Be(IrLayout.SingleFile);
        settings.IrLayout.Origin.Should().Be(SettingOrigin.Default.Instance);
        settings.Origins().Should().Contain(("irLayout", SettingOrigin.Default.Instance));
    }

    [Test]
    public void TheConfiguredDocumentTreeLayoutResolvesWithItsKey()
    {
        var result = ResolveWith(ProjectToml.AProject().WithLayout("document-tree"));
        var settings = Passed(result);
        result.Diagnostics.Should().BeEmpty();
        settings.IrLayout.Value.Should().Be(IrLayout.DocumentTree);
        settings.IrLayout.Origin.Should().BeOfType<SettingOrigin.Configuration>().Which.Key.Should().Be("ir.layout");
    }

    [Test]
    public void TheCommandLineLayoutOverridesTheConfiguredLayout()
    {
        var settings = Passed(ResolveWith(ProjectToml.AProject().WithLayout("document-tree"), new CompileOverrides { IrLayout = "single-file" }));
        settings.IrLayout.Value.Should().Be(IrLayout.SingleFile);
        settings.IrLayout.Origin.Should().Be(new SettingOrigin.CommandLine("--ir-layout"));
    }

    [Test]
    [Arguments("classic", IrLayout.SingleFile)]
    [Arguments("vfs", IrLayout.DocumentTree)]
    public void TheDeprecatedModeGivesTheLayoutWithAWarning(string mode, IrLayout layout)
    {
        var result = ResolveWith(ProjectToml.AProject().WithMode(mode));
        var settings = Passed(result);
        settings.IrLayout.Value.Should().Be(layout);
        settings.IrLayout.Origin.Should().BeOfType<SettingOrigin.Configuration>().Which.Key.Should().Be("ir.mode");
        var warning = result.Diagnostics.Single();
        warning.Severity.Should().Be(DiagnosticSeverity.Warning);
        warning.CodeOrNull!.Value.Should().Be("compile.deprecated_setting");
        warning.Message.Should().Contain("ir.mode").And.Contain("ir.layout").And.Contain("morphir.toml");
    }

    [Test]
    public void AnExplicitLayoutWinsOverTheDeprecatedModeAndTheModeStillWarns()
    {
        var result = ResolveWith(ProjectToml.AProject().WithLayout("single-file").WithMode("vfs"));
        var settings = Passed(result);
        settings.IrLayout.Value.Should().Be(IrLayout.SingleFile);
        settings.IrLayout.Origin.Should().BeOfType<SettingOrigin.Configuration>().Which.Key.Should().Be("ir.layout");
        result.Diagnostics.Single().CodeOrNull!.Value.Should().Be("compile.deprecated_setting");
    }

    /// <summary>
    /// A loader that builds its result with the released positional constructor of <see cref="LoadedCompileConfiguration"/>,
    /// as an injected loader does, so the result has no <see cref="LoadedCompileConfiguration.Resolution"/>.
    /// </summary>
    private sealed class PositionalLoader : ICompileConfigurationLoader
    {
        public LoadedCompileConfiguration Load(CompileOverrides overrides, CompileContext context)
        {
            var loaded = new FileSystemCompileConfigurationLoader().Load(overrides, context);
            return new LoadedCompileConfiguration(loaded.Effective, loaded.Origins, loaded.ProjectRoot, loaded.WorkspaceOutDirectory, loaded.Diagnostics)
            {
                WorkspaceRoot = loaded.WorkspaceRoot,
                MorphirHome = loaded.MorphirHome,
            };
        }
    }

    private static Checked<CompileSettings> ResolvePositional(ProjectToml toml)
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml", toml.Build());
        new PositionalLoader().Load(new CompileOverrides(), workspace.Context()).Resolution.Should().BeNull();
        return new ProjectCompileSettingsResolver(new PositionalLoader()).Resolve(new CompileOverrides(), workspace.Context());
    }

    [Test]
    public void AConfiguredLayoutResolvesFromALoaderWithoutAResolution()
    {
        var result = ResolvePositional(ProjectToml.AProject().WithLayout("document-tree"));
        var settings = Passed(result);
        settings.IrLayout.Value.Should().Be(IrLayout.DocumentTree);
        settings.IrLayout.Origin.Should().BeOfType<SettingOrigin.Configuration>().Which.Key.Should().Be("ir.layout");
    }

    [Test]
    public void AnInvalidLayoutFromALoaderWithoutAResolutionGivesOneDiagnostic()
    {
        var result = ResolvePositional(ProjectToml.AProject().WithLayout("bogus"));
        Codes(result).Should().Equal(["compile.invalid_setting"], Listed(result));
    }

    [Test]
    public void ASchemaErrorThatTheResolverCannotCheckAgainStaysAConfigurationError()
    {
        // Without a resolution, the origin of a nonempty table is not found, so the resolver does not see the value and
        // the configuration's own error of it stands.
        var result = ResolvePositional(ProjectToml.AProject().WithIr("layout", TomlValue.NonemptyTable()));
        result.TryGetValue(out _).Should().BeFalse("a layout that nothing checks again never falls back to single-file");
        Codes(result).Should().Contain("compile.configuration", Listed(result));
    }

    [Test]
    public void ADuplicateLayoutKeyStillRefusesTheConfiguration()
    {
        // A duplicate key makes the whole file invalid: only the schema check of ir.layout and ir.mode is the resolver's.
        using var workspace = new CompileWorkspace();
        var file = workspace.Write(MalformedConfiguration.DuplicateLayoutJson5File, MalformedConfiguration.DuplicateLayoutJson5);
        var result = Resolver.Resolve(new CompileOverrides { Config = file }, workspace.Context());
        result.TryGetValue(out _).Should().BeFalse(Listed(result));
        result.Diagnostics.Should().Contain(d => d.IsError && d.CodeOrNull!.Value == "compile.configuration"
            && d.Message.Contains("config.duplicate_key"), Listed(result));
    }

    [Test]
    public void AnInvalidCommandLineLayoutFails()
    {
        using var workspace = new CompileWorkspace();
        var result = Resolver.Resolve(new CompileOverrides { IrLayout = "folder", PackageName = "acme/demo" }, workspace.Context());
        Codes(result).Should().Equal("compile.invalid_setting");
        result.Diagnostics.Single(d => d.IsError).Message.Should().Contain("folder").And.Contain("--ir-layout")
            .And.Contain("single-file").And.Contain("document-tree");
    }

    [Test]
    [Arguments("layout")]
    [Arguments("mode")]
    public void AnInvalidConfiguredLayoutGivesOneDiagnostic(string key)
    {
        var result = ResolveWith(ProjectToml.AProject().WithIr(key, TomlValue.String("folder")));
        result.TryGetValue(out _).Should().BeFalse();
        var errors = result.Diagnostics.Where(d => d.IsError).ToArray();
        errors.Select(d => d.CodeOrNull?.Value).Should().Equal(["compile.invalid_setting"], Listed(result));
        errors[0].Message.Should().Contain($"ir.{key}").And.Contain("morphir.toml").And.Contain("folder")
            .And.Contain("single-file").And.Contain("document-tree");
        result.Diagnostics.Where(d => !d.IsError).Select(d => d.CodeOrNull?.Value).Should()
            .Equal(key == "mode" ? ["compile.deprecated_setting"] : []);
    }

    [Test]
    [Arguments("layout", "boolean")]
    [Arguments("layout", "integer")]
    [Arguments("layout", "table")]
    [Arguments("mode", "boolean")]
    [Arguments("mode", "integer")]
    [Arguments("mode", "table")]
    public void ASelectedLayoutThatIsNotAStringGivesOneDiagnostic(string key, string type)
    {
        var result = ResolveWith(ProjectToml.AProject().WithIr(key, TomlValue.NotAString(type)));
        result.TryGetValue(out _).Should().BeFalse("a value that is not a string never falls back to another layout");
        var errors = result.Diagnostics.Where(d => d.IsError).ToArray();
        errors.Select(d => d.CodeOrNull?.Value).Should().Equal(["compile.invalid_setting"], Listed(result));
        errors[0].Message.Should().Contain($"ir.{key}").And.Contain("morphir.toml").And.Contain("not a string")
            .And.Contain("single-file").And.Contain("document-tree");
    }

    [Test]
    [Arguments("folder")]
    [Arguments("boolean")]
    [Arguments("integer")]
    [Arguments("table")]
    public void AnInvalidModeThatTheLayoutOverridesIsIgnoredWithAWarning(string value)
    {
        var mode = value == "folder" ? TomlValue.String(value) : TomlValue.NotAString(value);
        var result = ResolveWith(ProjectToml.AProject().WithLayout("document-tree").WithIr("mode", mode));
        Passed(result).IrLayout.Value.Should().Be(IrLayout.DocumentTree);
        result.Diagnostics.Should().OnlyContain(d => !d.IsError, Listed(result));
        result.Diagnostics.Select(d => d.CodeOrNull?.Value).Should().BeEquivalentTo(["compile.deprecated_setting", "compile.invalid_setting"]);
        result.Diagnostics.Single(d => d.CodeOrNull?.Value == "compile.invalid_setting").Message.Should()
            .Contain("ir.mode").And.Contain("ignored").And.Contain("ir.layout");
    }

    [Test]
    [Arguments("folder")]
    [Arguments("boolean")]
    [Arguments("integer")]
    [Arguments("table")]
    public void AnInvalidConfiguredLayoutThatTheCommandLineOverridesIsIgnoredWithAWarning(string value)
    {
        var layout = value == "folder" ? TomlValue.String(value) : TomlValue.NotAString(value);
        var result = ResolveWith(ProjectToml.AProject().WithIr("layout", layout), new CompileOverrides { IrLayout = "document-tree" });
        Passed(result).IrLayout.Value.Should().Be(IrLayout.DocumentTree);
        var warning = result.Diagnostics.Should().ContainSingle(Listed(result)).Subject;
        warning.IsError.Should().BeFalse();
        warning.CodeOrNull!.Value.Should().Be("compile.invalid_setting");
        warning.Message.Should().Contain("ir.layout").And.Contain("ignored").And.Contain("--ir-layout");
    }

    [Test]
    [Arguments("1")]
    [Arguments("2")]
    [Arguments("2.0.0")]
    public void TheDocumentTreeLayoutIsRefusedForClassicIrOneAndTwo(string version)
    {
        using var workspace = new CompileWorkspace();
        var result = Resolver.Resolve(new CompileOverrides { IrVersion = version, IrLayout = "document-tree", PackageName = "acme/demo" },
            workspace.Context());
        Codes(result).Should().Equal("compile.unsupported_setting");
        result.Diagnostics.Single(d => d.IsError).Message.Should().Contain("document-tree").And.Contain(version).And.Contain("--ir-layout");
    }

    [Test]
    [Arguments("3")]
    [Arguments("4")]
    [Arguments("4.0.0")]
    public void TheDocumentTreeLayoutIsAcceptedForIrThreeAndFour(string version)
    {
        using var workspace = new CompileWorkspace();
        var settings = Passed(Resolver.Resolve(new CompileOverrides { IrVersion = version, IrLayout = "document-tree", PackageName = "acme/demo" },
            workspace.Context()));
        settings.IrLayout.Value.Should().Be(IrLayout.DocumentTree);
    }

    [Test]
    [Arguments("json", IrStorageFormat.Json)]
    [Arguments("yaml", IrStorageFormat.Yaml)]
    [Arguments("ion", IrStorageFormat.Ion)]
    public void TheConfiguredIrFormatAppliesWithItsOrigin(string format, IrStorageFormat expected)
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml", $"[project]\nname = \"acme/demo\"\n\n[ir]\nformat = \"{format}\"\n");
        var settings = Passed(Resolver.Resolve(new CompileOverrides(), workspace.Context()));
        settings.IrFormat.Value.Should().Be(expected);
        settings.IrFormat.Origin.Should().BeOfType<SettingOrigin.Configuration>().Which.Key.Should().Be("ir.format");
        settings.Origins().Should().Contain(("irFormat", settings.IrFormat.Origin));
    }

    [Test]
    public void TheIrFormatFlagOverridesTheConfiguration()
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml", "[project]\nname = \"acme/demo\"\n\n[ir]\nformat = \"yaml\"\n");
        var settings = Passed(Resolver.Resolve(new CompileOverrides { IrFormat = "ion" }, workspace.Context()));
        settings.IrFormat.Value.Should().Be(IrStorageFormat.Ion);
        settings.IrFormat.Origin.Should().Be(new SettingOrigin.CommandLine("--ir-format"));
    }

    [Test]
    public void WithoutAFormatTheIrIsJson()
    {
        using var workspace = new CompileWorkspace();
        var settings = Passed(Resolver.Resolve(new CompileOverrides { PackageName = "acme/demo", Inputs = ["A.fs"] }, workspace.Context()));
        settings.IrFormat.Value.Should().Be(IrStorageFormat.Json);
        settings.IrFormat.Origin.Should().Be(SettingOrigin.Default.Instance);
    }

    [Test]
    public void AnUnknownIrFormatFlagIsInvalid()
    {
        using var workspace = new CompileWorkspace();
        var result = Resolver.Resolve(new CompileOverrides { PackageName = "acme/demo", IrFormat = "toml" }, workspace.Context());
        Codes(result).Should().Equal("compile.invalid_setting");
        result.Diagnostics.Single(d => d.IsError).Message.Should().Contain("toml").And.Contain("--ir-format")
            .And.Contain("json").And.Contain("yaml").And.Contain("ion");
    }

    [Test]
    [Arguments(null)]
    [Arguments("ion")]
    public void AnInvalidConfiguredIrFormatGivesOneDiagnostic(string? flag)
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml", "[project]\nname = \"acme/demo\"\n\n[ir]\nformat = \"toml\"\n");
        var result = Resolver.Resolve(new CompileOverrides { IrFormat = flag, Inputs = ["A.fs"] }, workspace.Context());
        var errors = result.Diagnostics.Where(d => d.IsError).ToArray();
        errors.Should().ContainSingle("the configuration check owns ir.format: {0}", string.Join("\n", errors.Select(e => e.Message)));
        errors[0].CodeOrNull?.Value.Should().Be("compile.configuration");
        errors[0].Message.Should().Contain("ir.format").And.Contain("morphir.toml");
    }

    [Test]
    [Arguments("4.1.0-draft.1")]
    [Arguments("3.99.0")]
    public void IonIsRefusedForAVersionTheWriterDoesNotCarry(string version)
    {
        using var workspace = new CompileWorkspace();
        var result = Resolver.Resolve(new CompileOverrides { PackageName = "acme/demo", Inputs = ["A.fs"], IrVersion = version, IrFormat = "ion" },
            workspace.Context());
        Codes(result).Should().Equal("compile.unsupported_setting");
        result.Diagnostics.Single(d => d.IsError).Message.Should().Contain("--ir-format ion").And.Contain($"IR version {version}");
    }

    [Test]
    [Arguments("1")]
    [Arguments("2")]
    public void IonIsRefusedForIrBeforeVersionThree(string version)
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml", $"[project]\nname = \"acme/demo\"\n\n[ir]\nformat = \"ion\"\nformat_version = {version}\n");
        var result = Resolver.Resolve(new CompileOverrides(), workspace.Context());
        Codes(result).Should().Equal("compile.unsupported_setting");
        result.Diagnostics.Single(d => d.IsError).Message.Should().Contain("ir.format = \"ion\"").And.Contain("morphir.toml")
            .And.Contain($"IR version {version}").And.Contain("3").And.Contain("4");
    }

    [Test]
    [Arguments("3", IrStorageFormat.Ion)]
    [Arguments("4.0.0", IrStorageFormat.Ion)]
    [Arguments("1", IrStorageFormat.Yaml)]
    public void AnIrFormatAppliesToTheVersionsItCarries(string version, IrStorageFormat format)
    {
        using var workspace = new CompileWorkspace();
        var settings = Passed(Resolver.Resolve(new CompileOverrides
        {
            PackageName = "acme/demo",
            Inputs = ["A.fs"],
            IrVersion = version,
            IrFormat = format.ToString().ToLowerInvariant(),
        }, workspace.Context()));
        settings.IrFormat.Value.Should().Be(format);
    }

    [Test]
    public void TypesOnlyIsRefused()
    {
        using var workspace = new CompileWorkspace();
        var result = Resolver.Resolve(new CompileOverrides { PackageName = "acme/demo", Inputs = ["A.fs"], TypesOnly = true }, workspace.Context());
        Codes(result).Should().Equal("compile.unsupported_setting");
        result.Diagnostics.Single(d => d.IsError).Message.Should().Contain("--types-only");
    }

    [Test]
    public void TheExtensionComesFromTheFlagElseTheSelectedLanguagesTable()
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml",
            "[project]\nname = \"acme/demo\"\n\n[frontend]\nlanguage = \"fsharp\"\n\n[frontend.fsharp]\nextension = \"morphir-fsharp-frontend\"\n\n[frontend.csharp]\nextension = \"other\"\n");
        var configured = Passed(Resolver.Resolve(new CompileOverrides(), workspace.Context()));
        configured.Extension!.Value.Should().Be("morphir-fsharp-frontend");
        configured.Extension.Origin.Should().BeOfType<SettingOrigin.Configuration>().Which.Key.Should().Be("frontend.fsharp.extension");
        var flagged = Passed(Resolver.Resolve(new CompileOverrides { Extension = "/opt/guest" }, workspace.Context()));
        flagged.Extension!.Value.Should().Be("/opt/guest");
        flagged.Extension.Origin.Should().Be(new SettingOrigin.CommandLine("--extension"));
    }

    [Test]
    public void ADottedLanguageReadsItsExtensionAndProjectFileFromItsQuotedTable()
    {
        // LanguageId accepts dotted ids. In TOML the id is one quoted key: [frontend."acme.lang"].
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml",
            "[project]\nname = \"acme/car-rental\"\n\n[frontend]\nlanguage = \"acme.lang\"\n\n[frontend.\"acme.lang\"]\nextension = \"dotted-frontend\"\nproject_file = \"src/Acme.lang\"\n");
        var settings = Passed(Resolver.Resolve(new CompileOverrides(), workspace.Context()));

        settings.Extension.Should().NotBeNull("the quoted table of the selected language is read");
        settings.Extension!.Value.Should().Be("dotted-frontend");
        settings.Extension.Origin.Should().BeOfType<SettingOrigin.Configuration>().Which.Key.Should().Be("frontend.\"acme.lang\".extension");
        var source = settings.Sources.Should().BeOfType<SourceRequest.ProjectFile>().Which;
        source.Path.Should().Be(workspace.PathOf("src/Acme.lang"));
        source.Origin.Should().BeOfType<SettingOrigin.Configuration>().Which.Key.Should().Be("frontend.\"acme.lang\".project_file");
    }

    [Test]
    public void ADottedLanguageDoesNotReadTheTableOfItsSegments()
    {
        // [frontend.acme.lang] is the table frontend > acme > lang, not the language acme.lang.
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml",
            "[project]\nname = \"acme/car-rental\"\n\n[frontend]\nlanguage = \"acme.lang\"\n\n[frontend.acme.lang]\nextension = \"segment-frontend\"\n");
        var settings = Passed(Resolver.Resolve(new CompileOverrides(), workspace.Context()));
        settings.Extension.Should().BeNull("[frontend.acme.lang] is not the table of the language acme.lang");
    }

    [Test]
    public void WithoutALanguageTheUnreadProjectFileKeyOfADottedLanguageIsQuoted()
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml",
            "[project]\nname = \"acme/car-rental\"\n\n[frontend.\"acme.lang\"]\nproject_file = \"src/Acme.lang\"\n");
        var settings = Passed(Resolver.Resolve(new CompileOverrides(), workspace.Context()));
        settings.UnreadProjectFileKeys.Should().Equal("frontend.\"acme.lang\".project_file");
    }

    [Test]
    public void CompileTargetReadsTheIgnoredExtensionOfADottedTargetFromItsQuotedTable()
    {
        using var workspace = new CompileWorkspace();
        workspace.Write("morphir.toml", "[project]\nname = \"acme/car-rental\"\n\n[codegen.\"acme.codegen\"]\nextension = \"dotted-guest\"\n");
        CompileTarget.Parse("acme.codegen", "gen", [], workspace.Root).TryGetValue(out var target).Should().BeTrue();

        var settings = Passed(Resolver.Resolve(new CompileOverrides { Target = target }, workspace.Context()));
        settings.IgnoredBackendExtension.Should().NotBeNull("compile --target notes the dotted target's configured extension");
        settings.IgnoredBackendExtension!.Value.Should().Be("dotted-guest");
    }
}
