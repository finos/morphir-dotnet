// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
using Morphir.TestSupport.Fixtures;

namespace Morphir.BlackBox.Tests.Steps;

/// <summary>The steps of the <c>generate</c> command, of its report and of its output directory.</summary>
[Binding]
public sealed class GenerationSteps(IGenerationDriver generation, IExtensionDriver extensions, IScenarioWorkspace workspace, ScenarioRun run, DriverSet drivers, OtherHostRun other)
{
    // The first moment of the year 2000: a time that no run of the command gives to a file.
    private static readonly DateTime Year2000 = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private IReadOnlyDictionary<string, string>? _remembered;

    private WorkspaceDirectory Output => workspace.Directory("output");

    private GenerationReport Report => GenerationReport.Of(run.Result);

    private async Task Generate(string target, GenerationOptions options) =>
        run.Result = run.ModelTree is { } tree
            ? await generation.GenerateAsync(tree, target, Output, options)
            : await generation.GenerateAsync(run.Model, target, Output, options);

    [When("I generate {string} from the model")]
    public Task GenerateFromTheModel(string target) => Generate(target, new GenerationOptions());

    [When("I generate {string} from the model as text")]
    public Task GenerateFromTheModelAsText(string target) => Generate(target, new GenerationOptions { Json = null });

    [When("I generate {string} from the model with the option {string}")]
    public Task GenerateWithTheOption(string target, string option) => Generate(target, new GenerationOptions { Options = [option] });

    [When("I generate {string} from the model with the options")]
    public Task GenerateWithTheOptions(string target, Table options) =>
        Generate(target, new GenerationOptions { Options = [.. options.Rows.Select(row => row["option"])] });

    private WorkspaceDirectory OtherOutput => workspace.Directory("output-other");

    [When("I generate {string} from the model on the other host")]
    public async Task GenerateOnTheOtherHost(string target) =>
        other.Result = await new GenerationDriver(drivers.CliOf(drivers.OtherHost)).GenerateAsync(run.Model, target, OtherOutput);

    /// <summary>The two output directories have the same files with the same bytes: for the Native AOT host against a JIT host.</summary>
    [Then("the files that both hosts generated are the same")]
    public void TheFilesOfBothHostsAreTheSame()
    {
        other.Result.ShouldExitWith(0);
        var mine = workspace.FilesIn(Output).Where(file => !file.StartsWith('.')).ToArray();
        var theirs = workspace.FilesIn(OtherOutput).Where(file => !file.StartsWith('.')).ToArray();
        Check(mine.Length > 0, "The host generated no file.");
        Check(mine.SequenceEqual(theirs), $"The hosts generated the files {string.Join(", ", mine)} and {string.Join(", ", theirs)}.");

        var different = mine.Where(file => !workspace.ReadBytes(Output.File(file)).AsSpan().SequenceEqual(workspace.ReadBytes(OtherOutput.File(file)))).ToArray();
        Check(different.Length == 0, $"The bytes of these files differ between the hosts: {string.Join(", ", different)}.");
    }

    /// <summary>
    /// The output directory has the files of the fixture directory, with the same bytes, and no other file apart from the
    /// files of the command whose names start with a dot.
    /// </summary>
    [Then("the generated files are the files of the fixture {string}")]
    public void TheGeneratedFilesAreTheFilesOfTheFixture(string fixture)
    {
        var expected = workspace.CopyFixtureDirectory(fixture, "expected");
        var reviewed = workspace.FilesIn(expected).ToArray();
        var generated = workspace.FilesIn(Output).Where(file => !file.StartsWith('.')).ToArray();
        Check(reviewed.Length > 0, $"The fixture {fixture} has no file.");
        Check(generated.SequenceEqual(reviewed), $"The command generated the files {string.Join(", ", generated)}, not the files {string.Join(", ", reviewed)} of the fixture.");

        var different = generated.Where(file => !workspace.ReadBytes(Output.File(file)).AsSpan().SequenceEqual(workspace.ReadBytes(expected.File(file)))).ToArray();
        Check(different.Length == 0, $"These generated files are not the files of the fixture {fixture}: {string.Join(", ", different)}.");
    }

    /// <summary>The exit code, and one generation report on standard output that agrees with it.</summary>
    [Then("generation exits with {int} and one JSON report")]
    public void GenerationExitsWithOneReport(int exitCode) => GenerationReport.Of(run.Result.ShouldExitWith(exitCode));

    [Then("the generation report says that the generation succeeded")]
    public void TheGenerationSucceeded() => Report.ShouldSucceed();

    [Then("the generation report says that the generation failed with the kind {string}")]
    public void TheGenerationFailedWithTheKind(string kind) => Report.ShouldFail(kind);

    [Then("the generation report has the backend {string}")]
    public void TheReportHasTheBackend(string backend) => Check(Report.Backend == backend, $"The backend of the generation report is {Report.Backend ?? "null"}, not {backend}.");

    [Then("the generation report has the source version {string}")]
    public void TheReportHasTheSourceVersion(string version) =>
        Check(Report.SourceVersion == version, $"The source version of the generation report is {Report.SourceVersion ?? "null"}, not {version}.");

    [Then("the generation report has diagnostics")]
    public void TheReportHasDiagnostics() => Check(Report.Diagnostics.Count > 0, "The generation report has no diagnostic.");

    [Then("the first diagnostic of the generation report has the code {string} and a location")]
    public void TheFirstDiagnosticHasTheCodeAndALocation(string code)
    {
        var diagnostics = Report.Diagnostics;
        Check(diagnostics.Count > 0, "The generation report has no diagnostic.");
        Check(diagnostics[0].Code == code, $"The code of the first diagnostic is {diagnostics[0].Code}, not {code}.");
        Check(!string.IsNullOrEmpty(diagnostics[0].Location), "The first diagnostic has no location.");
    }

    [Then("the generation report has no artifact")]
    public void TheReportHasNoArtifact() => Check(Report.Artifacts.Count == 0, $"The generation report has the artifacts: {string.Join(", ", Report.Artifacts)}.");

    [Then("the generation report has no written file and has unchanged files")]
    public void TheReportHasNoWrittenFileAndHasUnchangedFiles()
    {
        Check(Report.Written.Count == 0, $"The generation report has the written files: {string.Join(", ", Report.Written)}.");
        Check(Report.Unchanged.Count > 0, "The generation report has no unchanged file.");
    }

    [Then("the generation report says that it removed only {string}")]
    public void TheReportRemovedOnly(string file) =>
        Check(Report.Removed.SequenceEqual([file]), $"The generation report removed: {string.Join(", ", Report.Removed)}. Expected only {file}.");

    [Then("each artifact of the generation report is a file of the output")]
    public void EachArtifactIsAFileOfTheOutput()
    {
        var artifacts = Report.Artifacts;
        Check(artifacts.Count > 0, "The generation report has no artifact.");
        var missing = artifacts.Where(artifact => !workspace.Exists(Output.File(artifact))).ToArray();
        Check(missing.Length == 0, $"The output has no file for the artifacts: {string.Join(", ", missing)}.");
    }

    /// <summary>The C# backend writes one polyfill file into each output, beside the files of the modules.</summary>
    private const string PolyfillFile = "Morphir.Polyfill.g.cs";

    [Then("the first module artifact of the generation report contains {string} and not {string}")]
    public void TheFirstModuleArtifactContainsAndNot(string text, string absent)
    {
        var artifacts = Report.Artifacts.Where(artifact => artifact != PolyfillFile).ToArray();
        Check(artifacts.Length > 0, "The generation report has no module artifact.");
        var source = workspace.ReadText(Output.File(artifacts[0]));
        Check(source.Contains(text, StringComparison.Ordinal), $"The artifact {artifacts[0]} does not contain '{text}'.");
        Check(!source.Contains(absent, StringComparison.Ordinal), $"The artifact {artifacts[0]} contains '{absent}'.");
    }

    [Then("the C# files of the output are the polyfill file and the file of the module {string} of the package {string}")]
    public void TheOutputHasThePolyfillAndTheFileOfTheModule(string module, string package)
    {
        var files = workspace.FilesIn(Output).Where(file => file.EndsWith(".cs", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        var expected = new[] { PolyfillFile, $"p_{package}/m_{char.ToUpperInvariant(module[0])}{module[1..]}Module.g.cs" }.Order(StringComparer.Ordinal).ToArray();
        Check(files.SequenceEqual(expected), $"The output has the C# files: {string.Join(", ", files)}. Expected {string.Join(", ", expected)}.");
    }

    [Given("I remember the files of the output")]
    public void RememberTheFilesOfTheOutput()
    {
        _remembered = Snapshot();
        // With no file, the check that the files are the same would pass for a command that wrote nothing.
        Check(_remembered.Count > 0, $"The output directory {Output.Path} has no file to remember.");
    }

    [Then("the files of the output are the same as I remembered")]
    public void TheFilesOfTheOutputAreTheSame()
    {
        var before = _remembered ?? throw new InvalidOperationException("The scenario did not remember the files of the output.");
        var after = Snapshot();
        var changed = before.Keys.Union(after.Keys)
            .Where(file => !before.TryGetValue(file, out var was) || !after.TryGetValue(file, out var now) || was != now)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Check(changed.Length == 0, $"The command changed the files of the output: {string.Join(", ", changed)}.");
    }

    [Then("the output directory is not there")]
    public void TheOutputDirectoryIsNotThere() => Check(!workspace.Exists(Output), $"The output directory {Output.Path} is there.");

    [Given("the output has the file {string} with the text {string}")]
    public void TheOutputHasTheFileWithTheText(string file, string text) => workspace.WriteText(Output.File(file), text);

    [Then("the output file {string} has the text {string}")]
    public void TheOutputFileHasTheText(string file, string text)
    {
        var actual = workspace.ReadText(Output.File(file));
        Check(actual == text, $"The output file {file} has the text '{actual}', not '{text}'.");
    }

    [Then("the output has no file {string}")]
    public void TheOutputHasNoFile(string file) => Check(!workspace.Exists(Output.File(file)), $"The output has the file {file}.");

    [Given("each file of the output has the time of the year 2000")]
    public void EachFileOfTheOutputHasTheTimeOfTheYear2000()
    {
        foreach (var file in workspace.FilesIn(Output)) workspace.SetLastWriteTimeUtc(Output.File(file), Year2000);
    }

    [Then("each file of the output still has the time of the year 2000")]
    public void EachFileOfTheOutputStillHasTheTimeOfTheYear2000()
    {
        var changed = workspace.FilesIn(Output).Where(file => workspace.LastWriteTimeUtc(Output.File(file)) != Year2000).ToArray();
        Check(changed.Length == 0, $"The command wrote these files of the output again: {string.Join(", ", changed)}.");
    }

    // Each file of the output with its content, so that a file that the command removed or changed is found.
    private Dictionary<string, string> Snapshot() =>
        workspace.FilesIn(Output).ToDictionary(file => file, file => Convert.ToBase64String(workspace.ReadBytes(Output.File(file))));

    [When("I generate {string} from the model without the setting {string}")]
    public async Task GenerateWithoutTheSetting(string target, string setting) =>
        run.Result = await generation.GenerateAsync(new GenerationRequest
        {
            Input = setting == "input" ? null : run.ModelTree?.Path ?? run.Model.Path,
            Target = setting == "target" ? null : target,
            Output = setting == "output" ? null : Output,
        });

    /// <summary>The words of <paramref name="arguments"/> are more arguments of the command, after the others.</summary>
    [When("I generate {string} from the model with the arguments {string}")]
    public Task GenerateWithTheArguments(string target, string arguments) =>
        Generate(target, new GenerationOptions { Arguments = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries) });

    [When("I generate {string} from the model with the input format {string}")]
    public Task GenerateWithTheInputFormat(string target, string format) =>
        Generate(target, new GenerationOptions { InputFormat = format });

    [When("I generate {string} from the model with the input format {string} and the options")]
    public Task GenerateWithTheInputFormatAndTheOptions(string target, string format, Table options) =>
        Generate(target, new GenerationOptions { InputFormat = format, Options = [.. options.Rows.Select(row => row["option"])] });

    [When("I generate {string} from the model with the built F# backend extension")]
    public Task GenerateWithTheBuiltExtension(string target) =>
        Generate(target, new GenerationOptions { Extension = extensions.BuiltExtension(BuiltExtension.FSharpBackend) });

    [When("I generate {string} from the model with the built F# backend extension and the option {string}")]
    public Task GenerateWithTheBuiltExtensionAndTheOption(string target, string option) =>
        Generate(target, new GenerationOptions { Extension = extensions.BuiltExtension(BuiltExtension.FSharpBackend), Options = [option] });

    [Given("a project whose configuration selects the built F# backend extension for {string}")]
    public void AProjectThatSelectsTheBuiltExtension(string target) => AProjectThatSelectsTheBuiltExtensionWithTheSetting(target, "");

    /// <summary><paramref name="setting"/> is one more TOML line of the <c>[codegen.&lt;target&gt;]</c> table.</summary>
    [Given("a project whose configuration selects the built F# backend extension for {string} with the setting {string}")]
    public void AProjectThatSelectsTheBuiltExtensionWithTheSetting(string target, string setting) =>
        workspace.WriteText(workspace.File("morphir.toml"),
            $"[project]\nname = \"car/rental\"\n\n[codegen.{target}]\nextension = '{extensions.BuiltExtension(BuiltExtension.FSharpBackend)}'\n{setting}\n");

    [When("I generate {string} from the model for the project")]
    public Task GenerateForTheProject(string target) => Generate(target, new GenerationOptions { Project = workspace.Work });

    [When("I generate {string} from the model for the project with the extension {string}")]
    public Task GenerateForTheProjectWithTheExtension(string target, string extension) =>
        Generate(target, new GenerationOptions { Project = workspace.Work, Extension = extension });

    [When("I generate {string} from the model for the project with the option {string}")]
    public Task GenerateForTheProjectWithTheOption(string target, string option) =>
        Generate(target, new GenerationOptions { Project = workspace.Work, Options = [option] });

    [Given("a project whose WASM backend for {string} needs more instructions than the default budget")]
    public void AProjectWhoseWasmBackendNeedsMoreInstructions(string target)
    {
        workspace.WriteBytes(workspace.File("busy.wasm"), FixtureCatalog.ReadBytes(FixtureCatalog.InstructionBudget.OverDefault));
        workspace.WriteText(workspace.File("morphir.toml"),
            $"[project]\nname = \"car/rental\"\n\n[extensions.{target}]\npath = \"busy.wasm\"\nabi = \"extism-kernel-v1\"\n");
    }

    [When("I generate {string} from the model with an instruction budget of {string}")]
    public Task GenerateWithTheInstructionBudget(string target, string instructions) =>
        Generate(target, new GenerationOptions { Instructions = instructions });

    [When("I generate {string} from the model for the project with an instruction budget of {string}")]
    public Task GenerateForTheProjectWithTheInstructionBudget(string target, string instructions) =>
        Generate(target, new GenerationOptions { Project = workspace.Work, Instructions = instructions });

    [Then("the generation report names the external F# backend over MEP")]
    public void TheReportNamesTheExternalBackend()
    {
        // The id that the guest states of itself (FSharpGuest.extension.Id of the guest), not morphir.fsharp.
        Check(Report.Backend == "org.finos.morphir.fsharp-backend", $"The backend of the generation report is {Report.Backend ?? "null"}, not the external F# backend.");
        Check(Report.BackendTransport == "mep", $"The backend transport is {Report.BackendTransport ?? "null"}, not mep.");
        Check(!string.IsNullOrEmpty(Text("backendVersion")), "The generation report has no backend version.");
    }

    [Then("the generation report lists the pass {string}")]
    public void TheReportListsThePass(string id)
    {
        var ran = Report.Document.TryGetProperty("passes", out var passes) && passes.TryGetProperty("ran", out var list)
            ? list.EnumerateArray().Select(item => item.GetString()).ToArray()
            : [];
        Check(ran.Contains(id), $"The generation report lists the passes {string.Join(", ", ran)}, not {id}.");
    }

    [Then("the generation report has no member {string}")]
    public void TheReportHasNoMember(string member) => Check(!Report.Document.TryGetProperty(member, out _), $"The generation report has the member {member}.");

    [Then("the generation report has these members in this order")]
    public void TheReportHasTheseMembers(Table members)
    {
        var actual = Report.Document.EnumerateObject().Select(member => member.Name).ToArray();
        var expected = members.Rows.Select(row => row["member"]).ToArray();
        Check(actual.SequenceEqual(expected), $"The generation report has the members {string.Join(", ", actual)}, not {string.Join(", ", expected)}.");
    }

    [Then("the generation report has the diagnostic {string} that names {string}")]
    public void TheReportHasTheDiagnosticThatNames(string code, string text) =>
        Check(Report.Diagnostics.Any(diagnostic => diagnostic.Code == code && diagnostic.Message.Contains(text, StringComparison.Ordinal)),
            $"The generation report has no diagnostic {code} that names {text}.");

    [Then("the first diagnostic of the generation report has the code {string}")]
    public void TheFirstDiagnosticHasTheCode(string code)
    {
        var diagnostics = Report.Diagnostics;
        Check(diagnostics.Count > 0 && diagnostics[0].Code == code, $"The first diagnostic of the generation report is {(diagnostics.Count > 0 ? diagnostics[0].Code : "none")}, not {code}.");
    }

    [Then("the generation report has the target {string}")]
    public void TheReportHasTheTarget(string target) => Check(Text("target") == target, $"The target of the generation report is {Text("target") ?? "null"}, not {target}.");

    [Then("the generation report has artifacts")]
    public void TheReportHasArtifacts() => Check(Report.Artifacts.Count > 0, "The generation report has no artifact.");

    [Then("the generation report has the polyfill file and one C# module artifact that contains {string} and {string}")]
    public void TheReportHasThePolyfillAndOneModuleArtifactThatContains(string first, string second)
    {
        var all = Report.Artifacts;
        var artifacts = all.Where(artifact => artifact != PolyfillFile).ToArray();
        Check(all.Contains(PolyfillFile) && artifacts.Length == 1 && artifacts[0].EndsWith(".g.cs", StringComparison.Ordinal),
            $"The generation report has the artifacts {string.Join(", ", all)}, not the polyfill file and one C# module file.");
        var source = workspace.ReadText(Output.File(artifacts[0]));
        Check(source.Contains(first, StringComparison.Ordinal) && source.Contains(second, StringComparison.Ordinal), $"The artifact {artifacts[0]} does not contain '{first}' and '{second}'.");
    }

    [Then("the generation report lists only the artifact {string}")]
    public void TheReportListsOnlyTheArtifact(string artifact) =>
        Check(Report.Artifacts.SequenceEqual([artifact]), $"The generation report has the artifacts {string.Join(", ", Report.Artifacts)}, not only {artifact}.");

    [Then("the output file {string} has the bytes of the fixture {string}")]
    public void TheOutputFileHasTheBytesOfTheFixture(string file, string fixture)
    {
        var expected = workspace.ReadBytes(workspace.CopyFixture(fixture, "expected/" + fixture));
        Check(workspace.ReadBytes(Output.File(file)).SequenceEqual(expected), $"The output file {file} does not have the bytes of the fixture {fixture}.");
    }

    [Given("I remember the artifacts of the generation report")]
    public void RememberTheArtifacts()
    {
        _artifacts = Artifacts();
        Check(_artifacts.Length > 0, "The generation report has no artifact to remember.");
    }

    [Then("the generation report has the remembered artifacts with the same text in the same order")]
    public void TheReportHasTheRememberedArtifacts()
    {
        var before = _artifacts ?? throw new InvalidOperationException("The scenario did not remember the artifacts of the generation report.");
        Check(Artifacts().SequenceEqual(before), "The generation report does not have the remembered artifacts with the same text in the same order.");
    }

    [Then("standard output lists only the artifacts of the output")]
    public void StandardOutputListsOnlyTheArtifacts()
    {
        var lines = run.Result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var files = workspace.FilesIn(Output).ToHashSet(StringComparer.Ordinal);
        Check(lines.Length > 0 && lines.All(files.Contains), $"Standard output does not list only the files of the output: {string.Join(", ", lines)}.");
    }

    [When("I generate {string} from the model on a host without dynamic code")]
    public Task GenerateWithoutDynamicCode(string target) => Generate(target, new GenerationOptions { WithoutDynamicCode = true });

    [When("I generate {string} from the model as text on a host without dynamic code")]
    public Task GenerateAsTextWithoutDynamicCode(string target) => Generate(target, new GenerationOptions { Json = null, WithoutDynamicCode = true });

    [When("I generate {string} from the model on a host without dynamic code with the option {string}")]
    public Task GenerateWithoutDynamicCodeWithTheOption(string target, string option) =>
        Generate(target, new GenerationOptions { WithoutDynamicCode = true, Options = [option] });

    [Then("the generation report has the formatting {string}")]
    public void TheReportHasTheFormatting(string formatting) =>
        Check(Text("formatting") == formatting, $"The formatting of the generation report is {Text("formatting") ?? "null"}, not {formatting}.");

    private string[]? _artifacts;

    // Each artifact of the report in its order, with its text.
    private string[] Artifacts() => [.. Report.Artifacts.Select(artifact => artifact + "\n" + workspace.ReadText(Output.File(artifact)))];

    private string? Text(string member) =>
        Report.Document.TryGetProperty(member, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : null;

    private void Check(bool condition, string reason)
    {
        if (!condition) throw new CommandAssertionException(reason, run.Result);
    }
}
