using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Morphir.Build.Helpers;
using Fallout.Common;
using Fallout.Common.IO;
using Fallout.Common.Tooling;
using Fallout.Common.Tools.DotNet;
using Fallout.Common.Utilities.Collections;
using SemVersion;
using static Fallout.Common.Tools.DotNet.DotNetTasks;

/// <summary>
/// Morphir .NET build orchestration using Fallout (https://fallout.build/).
/// Migrated from Nuke, which replaced the justfile and C# scripts.
/// </summary>
partial class Build : FalloutBuild
{
    /// Support plugins are available for:
    ///   - JetBrains ReSharper        https://fallout.build/resharper
    ///   - JetBrains Rider            https://fallout.build/rider
    ///   - Microsoft VisualStudio     https://fallout.build/visualstudio
    ///   - Microsoft VSCode           https://fallout.build/vscode

    public static int Main() => Execute<Build>(x => x.Compile);

    [Parameter("Configuration to build - Default is 'Release'")]
    readonly string Configuration = "Release";

    [Parameter("Output directory for packages")]
    readonly AbsolutePath OutputDir = RootDirectory / "artifacts" / "packages";

    [Parameter("Output directory for executables")]
    readonly AbsolutePath ExecutablesDir = RootDirectory / "artifacts" / "executables";

    [Parameter("Output directory for single-file executables")]
    readonly AbsolutePath SingleFileDir = RootDirectory / "artifacts" / "single-file";

    [Parameter("Output directory for untrimmed single-file executables")]
    readonly AbsolutePath SingleFileUntrimmedDir = RootDirectory / "artifacts" / "single-file-untrimmed";

    [Parameter("Output directory for self-contained extension process folders and archives")]
    readonly AbsolutePath ExtensionProcessesDir = RootDirectory / "artifacts" / "extension-processes";

    [Parameter("Output directory for tool DLLs")]
    readonly AbsolutePath ToolDllDir = RootDirectory / "artifacts" / "tool-dll";

    [Parameter("Runtime Identifier (e.g., linux-x64, win-x64, osx-arm64)")]
    readonly string? Rid;

    [Parameter("MSBuild nodes for Restore and Compile; 0 uses one node for each processor - Default is 0")]
    readonly int BuildNodes;

    /// <summary>
    /// The MSBuild arguments of Restore and Compile. The default is one node for each processor; --build-nodes 1
    /// keeps a build small when more than one build runs on the machine at the same time. Shared compilation and
    /// node reuse are off: they keep processes that lock files.
    /// </summary>
    string[] BuildProcessArguments
    {
        get
        {
            if (BuildNodes < 0) throw new Exception($"The build nodes {BuildNodes} is not 0 or more.");
            return [BuildNodes == 0 ? "-m" : $"-m:{BuildNodes}", "-p:UseSharedCompilation=false", "-nodeReuse:false"];
        }
    }

    [Parameter("NuGet source URL")]
    readonly string NuGetSource = "https://api.nuget.org/v3/index.json";

    [Parameter("NuGet API key for publishing")]
    readonly string? ApiKey;

    [Parameter("Local NuGet feed directory")]
    readonly AbsolutePath LocalSource = RootDirectory / "artifacts" / "local-feed";

    [Parameter("Install tool globally (true) or locally (false)")]
    readonly bool Global = false;

    [Parameter("Target of TestE2E, a value of MORPHIR_TEST_TARGET: dev, aot, trimmed, untrimmed, native-aot, self-contained, framework-dependent, dotnet-tool or executable (with MORPHIR_TEST_EXECUTABLE and MORPHIR_TEST_HOST); or tool (the development build with the tool host), all (aot, trimmed, untrimmed and tool) or offerings (the four packaged offerings)")]
    readonly string ExecutableType = "all";

    /// <summary>The target frameworks from Directory.Build.props. Outputs are below bin/&lt;configuration&gt;/&lt;tfm&gt;/.</summary>
    static readonly Lazy<Morphir.Build.Helpers.RepositoryTargetFrameworks> RepositoryFrameworks =
        new(() => Morphir.Build.Helpers.RepositoryTargetFrameworks.Load(RootDirectory / "Directory.Build.props"));

    /// <summary>The target framework of applications, tools and tests.</summary>
    static string CurrentTargetFramework => RepositoryFrameworks.Value.Current;

    AbsolutePath SourceDirectory => RootDirectory / "src";
    AbsolutePath TestsDirectory => RootDirectory / "tests";
    AbsolutePath ScriptsDirectory => RootDirectory / "scripts";
    AbsolutePath SolutionFile => RootDirectory / "Morphir.slnx";
    AbsolutePath ChangelogFile => RootDirectory / "CHANGELOG.md";

    /// <summary>
    /// Gets the release version: the latest released version in CHANGELOG.md.
    /// Ionide.KeepAChangelog.Tasks stamps it on every src project, so build and pack targets
    /// pass no Version; an explicit Version would win over the changelog (see src/Directory.Build.props).
    /// </summary>
    SemanticVersion Version => new FileInfo(ChangelogFile).GetVersionFromChangelog();

    /// <summary>
    /// Gets the release notes for the latest release from CHANGELOG.md
    /// </summary>
    string ReleaseNotes => new FileInfo(ChangelogFile).GetReleaseNotes();

    // Project paths
    AbsolutePath MorphirCoreProject => SourceDirectory / "Morphir.Core" / "Morphir.Core.csproj";
    AbsolutePath MorphirToolingProject => SourceDirectory / "Morphir.Tooling" / "Morphir.Tooling.csproj";
    AbsolutePath MorphirProject => SourceDirectory / "Morphir" / "Morphir.csproj";
    AbsolutePath MorphirToolProject => SourceDirectory / "Morphir.Tool" / "Morphir.Tool.csproj";
    /// <summary>The F# frontend MEP guest, packed as the dotnet tool morphir-fsharp-frontend.</summary>
    AbsolutePath FSharpFrontendExtensionProject => SourceDirectory / "Morphir.Frontend.FSharp.Extension" / "Morphir.Frontend.FSharp.Extension.fsproj";
    /// <summary>The F# backend MEP guest, packed as the dotnet tool morphir-fsharp-backend.</summary>
    AbsolutePath FSharpBackendExtensionProject => SourceDirectory / "Morphir.CodeGeneration.FSharp.Extension" / "Morphir.CodeGeneration.FSharp.Extension.fsproj";
    /// <summary>The Morphir Compatibility Kit runner, packed as the dotnet tool morphir-mck.</summary>
    AbsolutePath MorphirMckProject => SourceDirectory / "Morphir.Mck" / "Morphir.Mck.csproj";
    AbsolutePath MorphirSDKProject => SourceDirectory / "Morphir.SDK" / "Morphir.SDK.fsproj";
    AbsolutePath MorphirSDKFSharpProject => SourceDirectory / "Morphir.SDK.FSharp" / "Morphir.SDK.FSharp.fsproj";
    AbsolutePath MorphirSDKCSharpProject => SourceDirectory / "Morphir.SDK.CSharp" / "Morphir.SDK.CSharp.csproj";
    AbsolutePath MorphirModelsProject => SourceDirectory / "Morphir.Models" / "Morphir.Models.fsproj";

    /// <summary>
    /// Library packages in publish order: each package follows the Morphir packages it depends on,
    /// so every dependency of a published package is itself published.
    /// HasLibrary is false for a dependency-only package with no assemblies of its own.
    /// </summary>
    (string PackageId, AbsolutePath Project, bool HasLibrary)[] LibraryPackages => new[]
    {
        ("Morphir.Core", MorphirCoreProject, true),
        // No dependency: the attributes that F# source uses for the Morphir F# frontend.
        ("Morphir.FSharp.Annotations", SourceDirectory / "Morphir.FSharp.Annotations" / "Morphir.FSharp.Annotations.csproj", true),
        ("Morphir.Configuration", SourceDirectory / "Morphir.Configuration" / "Morphir.Configuration.fsproj", true),
        ("Morphir.Configuration.IO", SourceDirectory / "Morphir.Configuration.IO" / "Morphir.Configuration.IO.csproj", true),
        ("Morphir.Svg", SourceDirectory / "Morphir.Svg" / "Morphir.Svg.fsproj", true),
        // No Morphir dependency: BPMN 2.0.2 documents, which Morphir.Diagrams draws.
        ("Morphir.Bpmn", SourceDirectory / "Morphir.Bpmn" / "Morphir.Bpmn.fsproj", true),
        // Morphir.Diagrams.Query references Morphir.Bpmn for its BPMN adapter.
        ("Morphir.Diagrams.Query", SourceDirectory / "Morphir.Diagrams.Query" / "Morphir.Diagrams.Query.fsproj", true),
        // Morphir.Models references Morphir.Files, so Morphir.Files comes first.
        ("Morphir.Files", SourceDirectory / "Morphir.Files" / "Morphir.Files.fsproj", true),
        ("Morphir.Knowledge", SourceDirectory / "Morphir.Knowledge" / "Morphir.Knowledge.fsproj", true),
        ("Morphir.Knowledge.Okf", SourceDirectory / "Morphir.Knowledge.Okf" / "Morphir.Knowledge.Okf.fsproj", true),
        ("Morphir.Knowledge.Rdf", SourceDirectory / "Morphir.Knowledge.Rdf" / "Morphir.Knowledge.Rdf.fsproj", true),
        // Morphir.Diagrams references Morphir.Svg, Morphir.Bpmn, Morphir.Knowledge and Morphir.Knowledge.Rdf.
        ("Morphir.Diagrams", SourceDirectory / "Morphir.Diagrams" / "Morphir.Diagrams.fsproj", true),
        // Morphir.Diagrams.Raster references Morphir.Diagrams.
        ("Morphir.Diagrams.Raster", SourceDirectory / "Morphir.Diagrams.Raster" / "Morphir.Diagrams.Raster.fsproj", true),
        // Morphir.Diagrams.Canvas references Morphir.Diagrams.
        ("Morphir.Diagrams.Canvas", SourceDirectory / "Morphir.Diagrams.Canvas" / "Morphir.Diagrams.Canvas.fsproj", true),
        // Morphir.Diagrams.Slides references Morphir.Diagrams and Morphir.Diagrams.Raster.
        ("Morphir.Diagrams.Slides", SourceDirectory / "Morphir.Diagrams.Slides" / "Morphir.Diagrams.Slides.fsproj", true),
        ("Morphir.Models", MorphirModelsProject, true),
        ("Morphir.Compilation", SourceDirectory / "Morphir.Compilation" / "Morphir.Compilation.fsproj", true),
        ("Morphir.MiddleEnd", SourceDirectory / "Morphir.MiddleEnd" / "Morphir.MiddleEnd.fsproj", true),
        // One package with the frontend, the middle end passes and the backend for C#. It carries its analyzer and
        // attribute assemblies in lib/, so neither is a package of its own.
        ("Morphir.Lang.CSharp", SourceDirectory / "Morphir.Lang.CSharp" / "Morphir.Lang.CSharp.fsproj", true),
        ("Morphir.IR.Pipeline", SourceDirectory / "Morphir.IR.Pipeline" / "Morphir.IR.Pipeline.fsproj", true),
        ("Morphir.IR.Pipeline.Plugins", SourceDirectory / "Morphir.IR.Pipeline.Plugins" / "Morphir.IR.Pipeline.Plugins.fsproj", true),
        ("Morphir.Ion", SourceDirectory / "Morphir.Ion" / "Morphir.Ion.fsproj", true),
        ("Morphir.CodeGeneration.FSharp", SourceDirectory / "Morphir.CodeGeneration.FSharp" / "Morphir.CodeGeneration.FSharp.fsproj", true),
        // Myriad plugin packages have no lib/; PackLibs checks their layout with ValidateMyriadPluginPackage.
        ("Morphir.Myriad", SourceDirectory / "Morphir.Myriad" / "Morphir.Myriad.fsproj", false),
        ("Morphir.Myriad.SystemTextJson.Annotations", SourceDirectory / "Morphir.Myriad.SystemTextJson.Annotations" / "Morphir.Myriad.SystemTextJson.Annotations.csproj", true),
        ("Morphir.Myriad.SystemTextJson", SourceDirectory / "Morphir.Myriad.SystemTextJson" / "Morphir.Myriad.SystemTextJson.fsproj", false),
        ("Morphir.Mep", SourceDirectory / "Morphir.Mep" / "Morphir.Mep.fsproj", true),
        ("Morphir.Extensions", SourceDirectory / "Morphir.Extensions" / "Morphir.Extensions.fsproj", true),
        ("Morphir.Analyzers", SourceDirectory / "Morphir.Analyzers" / "Morphir.Analyzers.fsproj", true),
        // Product tooling depends on the WASM runtime. Kit runners belong to the separate development entry point.
        ("Morphir.Extensions.Wasm", SourceDirectory / "Morphir.Extensions.Wasm" / "Morphir.Extensions.Wasm.csproj", true),
        // Tooling shares the Windows launch owner in IO, which depends on the pure contracts.
        ("Morphir.Toolchain", SourceDirectory / "Morphir.Toolchain" / "Morphir.Toolchain.fsproj", true),
        ("Morphir.Toolchain.IO", SourceDirectory / "Morphir.Toolchain.IO" / "Morphir.Toolchain.IO.fsproj", true),
        ("Morphir.Compilation.Mep", SourceDirectory / "Morphir.Compilation.Mep" / "Morphir.Compilation.Mep.fsproj", true),
        ("Morphir.Extensions.Installation", SourceDirectory / "Morphir.Extensions.Installation" / "Morphir.Extensions.Installation.fsproj", true),
        ("Morphir.Tooling", MorphirToolingProject, true),
        ("Morphir", MorphirProject, true),
        ("Morphir.SDK.FSharp", MorphirSDKFSharpProject, true),
        ("Morphir.SDK", MorphirSDKProject, false),
        ("Morphir.SDK.CSharp", MorphirSDKCSharpProject, true),
    };

    /// <summary>The Myriad plugin packages in LibraryPackages, with the file name of their MSBuild task assembly.</summary>
    (string PackageId, string TaskAssembly)[] MyriadPluginPackages => new[]
    {
        ("Morphir.Myriad", "Morphir.Myriad.Build.dll"),
        ("Morphir.Myriad.SystemTextJson", "Morphir.Myriad.SystemTextJson.Build.dll"),
    };

    AbsolutePath MorphirCoreTestsProject => TestsDirectory / "Morphir.Core.Tests" / "Morphir.Core.Tests.csproj";
    AbsolutePath MorphirToolingTestsProject => TestsDirectory / "Morphir.Tooling.Tests" / "Morphir.Tooling.Tests.csproj";
    AbsolutePath MorphirModelsTestsProject => TestsDirectory / "Morphir.Models.Tests" / "Morphir.Models.Tests.fsproj";
    AbsolutePath MorphirIRPipelineTestsProject => TestsDirectory / "Morphir.IR.Pipeline.Tests" / "Morphir.IR.Pipeline.Tests.fsproj";
    AbsolutePath BlackBoxTestsProject => TestsDirectory / "Morphir.BlackBox.Tests" / "Morphir.BlackBox.Tests.csproj";
    AbsolutePath MorphirBuildTestsProject => TestsDirectory / "Morphir.Build.Tests" / "Morphir.Build.Tests.csproj";

    /// <summary>
    /// Clean build artifacts and output directories
    /// Removes all bin/ and obj/ folders and recreates output directories
    /// </summary>
    Target Clean => _ => _
        .Before(Restore)
        .Executes(() =>
        {
            SourceDirectory.GlobDirectories("**/bin", "**/obj").ForEach(d => d.DeleteDirectory());
            TestsDirectory.GlobDirectories("**/bin", "**/obj").ForEach(d => d.DeleteDirectory());
            OutputDir.CreateOrCleanDirectory();
            ExecutablesDir.CreateOrCleanDirectory();
            SingleFileDir.CreateOrCleanDirectory();
            SingleFileUntrimmedDir.CreateOrCleanDirectory();
        });

    /// <summary>
    /// Restore NuGet packages for the solution
    /// Uses the .slnx solution file
    /// </summary>
    Target Restore => _ => _
        .Executes(() =>
        {
            // Restore using .slnx solution file
            DotNetRestore(s => s
                .SetProjectFile(SolutionFile)
                .AddProcessAdditionalArguments(BuildProcessArguments));
        });

    /// <summary>
    /// Compile all projects in the solution
    /// Note: VBCSCompiler processes are cleaned up on Windows before build to prevent file locking issues.
    /// Shared compilation is disabled. <see cref="BuildProcessArguments"/> selects the number of MSBuild nodes.
    /// </summary>
    Target Compile => _ => _
        .DependsOn(Restore)
        .Executes(() =>
        {
            // Kill VBCSCompiler on Windows to prevent file locking issues
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                try
                {
                    // Kill any lingering VBCSCompiler processes that might lock DLLs
                    Process.GetProcessesByName("VBCSCompiler").ForEach(p =>
                    {
                        try
                        {
                            Serilog.Log.Debug($"Killing VBCSCompiler process {p.Id}");
                            p.Kill();
                            p.WaitForExit();
                        }
                        catch
                        {
                            // Ignore if process already terminated
                        }
                    });
                }
                catch
                {
                    // Ignore if no processes found
                }
            }

            // Build using .slnx solution file
            // Pass no Version: every src project takes it from CHANGELOG.md, and a Version
            // here would win over the changelog and also rebuild the running build project.
            DotNetBuild(s => s
                .SetProjectFile(SolutionFile)
                .SetConfiguration(Configuration)
                .SetNoRestore(true)
                .AddProcessAdditionalArguments(BuildProcessArguments));
        });

    /// <summary>
    /// Format code using dotnet format (applies formatting changes)
    /// </summary>
    Target Format => _ => _
        .Description("Format code (applies formatting changes)")
        .Executes(() =>
        {
            DotNet($"format");
        });

    /// <summary>
    /// Verify code formatting without making changes (linting)
    /// </summary>
    Target Lint => _ => _
        .Description("Run linting/formatting checks (verifies without making changes)")
        .Executes(() =>
        {
            DotNet($"format --verify-no-changes");
        });

    /// <summary>
    /// Run pre-commit checks (lint)
    /// </summary>
    Target Check => _ => _
        .DependsOn(Lint)
        .Description("Check task that runs lint");

    /// <summary>
    /// Alias for Check target (pre-commit hook)
    /// </summary>
    Target Precommit => _ => _
        .DependsOn(Lint)
        .Description("Pre-commit hook task (runs lint)");

    /// <summary>
    /// Complete CI pipeline: restore, compile, test, and check
    /// </summary>
    Target CI => _ => _
        .DependsOn(Restore, Compile, Test, Check)
        .Description("Full CI pipeline: restore, build, test, and check")
        .Executes(() =>
        {
            Serilog.Log.Information("CI pipeline completed successfully");
        });

    // Publishing targets for executables. Their publish settings come from the release profile model in
    // build/Helpers/ReleaseProfiles.cs. The named release profiles are in Build.ReleaseProfiles.cs; these three
    // targets keep their names and output folders for the workflows and scripts/run-e2e-tests.cs that call them.
    // Note: Packaging and publishing for NuGet packages are in Build.Packaging.cs and Build.Publishing.cs

    /// <summary>
    /// Publish the Native AOT executable (the native-aot profile's settings) for the specified runtime identifier (RID)
    /// Requires: --rid parameter (e.g., linux-x64, win-x64, osx-arm64)
    /// Output: artifacts/executables/{rid}/ (the black-box target "aot", MORPHIR_TEST_TARGET=aot)
    /// </summary>
    Target PublishExecutable => _ => _
        .Description("Publish the Native AOT executable for a specific platform (requires --rid parameter)")
        .Executes(() => PublishLegacyLayout(Morphir.Build.Helpers.Deployment.NativeAot.Project,
            TargetSettings.PublishExecutable, ExecutablesDir, "Native AOT"));

    /// <summary>
    /// Publish the Native AOT executable (PublishExecutable, whose publish fails on a trim or AOT error) and check it with
    /// NativeAotHostGate: no IDE-only assembly in the input of ILC, and a size not above the limit.
    /// Requires: --rid parameter. The Linux test job of development.yml runs it for linux-x64.
    /// </summary>
    Target CheckNativeAotHost => _ => _
        .DependsOn(PublishExecutable)
        .Description("Publish the Native AOT executable and check its closure and its size (requires --rid parameter)")
        .Executes(() =>
        {
            var executable = ExecutablesDir / Rid / (Rid.StartsWith("win-", StringComparison.Ordinal) ? "morphir.exe" : "morphir");
            var response = RootDirectory / "src" / "Morphir" / "obj" / Configuration.ToString() / CurrentTargetFramework / Rid / "native" / "morphir.ilc.rsp";
            if (!File.Exists(response))
            {
                throw new Exception($"The ILC response file of the publish is not at {response}.");
            }

            var bytes = new FileInfo(executable).Length;
            var problems = Morphir.Build.Helpers.NativeAotHostGate.Problems(File.ReadAllLines(response), bytes,
                Morphir.Build.Helpers.NativeAotHostGate.SizeLimitBytes);
            foreach (var problem in problems)
            {
                Serilog.Log.Error(problem);
            }

            if (problems.Count > 0)
            {
                throw new Exception("The Native AOT morphir did not pass its gate. See the errors above.");
            }

            Serilog.Log.Information($"✓ The Native AOT morphir for {Rid} is {bytes:N0} bytes (limit {Morphir.Build.Helpers.NativeAotHostGate.SizeLimitBytes:N0}) and has no IDE-only assembly");
        });

    /// <summary>
    /// Publish the legacy release asset: a single-file executable without AOT (managed .NET runtime) with trimming.
    /// Releases ship this as morphir-{rid}[.exe] and morphir-{rid}-v{version}.tar.gz (LegacyAsset.TrimmedSingleFile).
    /// Requires: --rid parameter (e.g., linux-x64, win-x64, osx-arm64)
    /// Output: artifacts/single-file/{rid}/
    /// Note: Foundatio.Mediator source generators run automatically during build
    /// </summary>
    Target PublishSingleFile => _ => _
        .DependsOn(Compile)
        .Description("Publish the legacy single-file executable (managed, trimmed) that releases ship (requires --rid parameter)")
        .Executes(() => PublishLegacyLayout(Morphir.Build.Helpers.LegacyAsset.TrimmedSingleFile.Project,
            TargetSettings.PublishSingleFile, SingleFileDir, "managed, trimmed"));

    /// <summary>
    /// Publish single-file executable without AOT and without trimming: the manual AOT workflow's baseline, never released
    /// Requires: --rid parameter (e.g., linux-x64, win-x64, osx-arm64)
    /// Output: artifacts/single-file-untrimmed/{rid}/
    /// Note: Foundatio.Mediator source generators run automatically during build
    /// </summary>
    Target PublishSingleFileUntrimmed => _ => _
        .DependsOn(Compile)
        .Description("Publish single-file executable without AOT and without trimming (requires --rid parameter)")
        .Executes(() => PublishLegacyLayout(Morphir.Build.Helpers.LegacyAsset.UntrimmedSingleFile.Project,
            TargetSettings.PublishSingleFileUntrimmed, SingleFileUntrimmedDir, "managed, untrimmed"));

    /// <summary>
    /// Publishes <paramref name="project"/> for <see cref="Rid"/> into <c>{outputRoot}/{rid}</c> with the given MSBuild
    /// properties and the release version, then checks that the <c>morphir</c> executable is there. The publish is
    /// RID-specific, so it writes its NuGet lock files under obj/publish-lock/ (see TargetSettings.RidSpecificPublishProperty).
    /// </summary>
    void PublishLegacyLayout(string project, ImmutableSortedDictionary<string, string> properties, AbsolutePath outputRoot, string kind)
    {
        if (string.IsNullOrEmpty(Rid))
        {
            throw new Exception("RID parameter is required. Use --rid <rid> (e.g., --rid linux-x64)");
        }

        var ridOutputDir = outputRoot / Rid;
        ridOutputDir.CreateOrCleanDirectory();

        var publishSettings = ApplyBuildProperties(new DotNetPublishSettings()
                .SetProject(RootDirectory / project)
                .SetConfiguration(Configuration)
                .SetRuntime(Rid), TargetSettings.ForRidSpecificPublish(properties))
            .SetProperty("Version", Version.ToString())
            .SetOutput(ridOutputDir);

        Serilog.Log.Information($"Publishing executable ({kind}) for {Rid}...");
        DotNetPublish(publishSettings);

        var exePath = ridOutputDir / (Rid.StartsWith("win-", StringComparison.Ordinal) ? "morphir.exe" : "morphir");
        if (!File.Exists(exePath))
        {
            throw new Exception($"✗ Error: Executable not found at {exePath}");
        }

        Serilog.Log.Information($"✓ Created: {exePath}");
        Serilog.Log.Information($"  Size: {GetFileSize(exePath)}");
    }

    /// <summary>
    /// Applies profile properties to a publish. <c>SelfContained</c> goes through the publish option, as the
    /// command-line <c>--self-contained</c> does; every other property is an MSBuild property.
    /// </summary>
    static DotNetPublishSettings ApplyBuildProperties(DotNetPublishSettings settings, IReadOnlyDictionary<string, string> properties)
    {
        foreach (var (key, value) in properties)
        {
            settings = key == "SelfContained"
                ? settings.SetSelfContained(bool.Parse(value))
                : settings.SetProperty(key, value);
        }
        return settings;
    }

    // Helper methods

    int RunCommand(string command, params string[] args)
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = command,
                Arguments = string.Join(" ", args.Select(a => a.Contains(" ") ? $"\"{a}\"" : a)),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        process.OutputDataReceived += (sender, e) =>
        {
            if (e.Data != null) Serilog.Log.Information(e.Data);
        };
        process.ErrorDataReceived += (sender, e) =>
        {
            if (e.Data != null) Serilog.Log.Error(e.Data);
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();

        return process.ExitCode;
    }

    string GetFileSize(string filePath)
    {
        var fileInfo = new FileInfo(filePath);
        var bytes = fileInfo.Length;

        string[] sizes = { "B", "KB", "MB", "GB" };
        double len = bytes;
        int order = 0;
        while (len >= 1024 && order < sizes.Length - 1)
        {
            order++;
            len = len / 1024;
        }

        return $"{len:0.##} {sizes[order]}";
    }

    string GetCurrentRid()
    {
        var os = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "win-x64" :
                              RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "osx-x64" : "linux-x64",
            Architecture.Arm64 => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "win-arm64" :
                                RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "osx-arm64" : "linux-arm64",
            _ => throw new NotSupportedException($"Unsupported architecture: {RuntimeInformation.OSArchitecture}")
        };
        return os;
    }
}
