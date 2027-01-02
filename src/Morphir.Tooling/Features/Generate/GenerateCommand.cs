using System.CommandLine;
using System.Collections.Immutable;
using Foundatio.Mediator;
using Microsoft.Extensions.DependencyInjection;
using Morphir.CodeGeneration.FSharp;
using Morphir.Tooling.Cli;
using Morphir.Tooling.Features.Extensions;
using Morphir.Tooling.Infrastructure;

namespace Morphir.Tooling.Features.Generate;

/// <summary>CLI binding and presentation only. Target selection belongs to registered providers.</summary>
public sealed class GenerateCommand : Command, IMorphirParseErrorHandler
{
    private readonly Option<string?> _input = new("--input") { Description = "Model file or document tree (JSON, YAML or Ion). Without it, the IR of the most recent morphir compile of the project" };
    private readonly Option<string?> _target = new("--target") { Description = "Registered generation target" };
    private readonly Option<string?> _output = new("--output") { Description = "Owned output directory" };
    private readonly Option<string?> _format = new("--input-format") { Description = "auto, json, yaml or ion" };
    private readonly Option<string[]> _options = new("--option") { Description = "Backend KEY=VALUE option, repeatable", AllowMultipleArgumentsPerToken = false, Arity = ArgumentArity.OneOrMore };
    private readonly Option<string> _json = JsonOutputOption.Create();
    private readonly Option<string?> _project = new("--project") { Description = "Project directory, workspace member path or project name, for input from a prior compile and its configuration" };
    private readonly Option<string?> _config = new("--config") { Description = "Explicit configuration file, for input from a prior compile and [codegen.<target>].extension" };
    private readonly Option<string?> _extension = new("--extension") { Description = "Backend extension; overrides [codegen.<target>].extension" };
    private readonly Option<string?> _extensionId = new("--extension-id") { Description = "Installed backend full extension identity; mutually exclusive with --extension" };
    private readonly Option<string?> _outDir = new("--out-dir") { Description = "Out root that holds the compile record; overrides MORPHIR_OUT_DIR and workspace.out_dir" };

    private readonly Option<string?> _boundedProfile = new("--bounded-profile") { Description = "Opt-in recorded WASM limits: orders-scale. Omit for normal limits" };
    private readonly Option<string?> _instructions = new(InstructionBudget.OptionName) { Description = "Instruction budget of each call of a WASM backend, in Wasmtime fuel units. Omit for the default of the WASM profile contract" };

    public GenerateCommand(IServiceProvider services) : base("generate", "Generate artifacts from a Morphir model")
    {
        Options.Add(_input); Options.Add(_target); Options.Add(_output); Options.Add(_format); Options.Add(_options); Options.Add(_json);
        Options.Add(_extension); Options.Add(_extensionId); Options.Add(_project); Options.Add(_config); Options.Add(_outDir); Options.Add(_boundedProfile); Options.Add(_instructions);
        SetAction(async (result, ct) =>
        {
            var invocation = Bind(result);
            if (invocation.Extension is not null && invocation.ExtensionId is not null)
                return Render(GenerationReport.From(new Outcome<GenerationSuccess>.Failure(GenerationFailure.One(GenerationFailureKind.Invocation, "invalid-arguments", "Choose --extension or --extension-id, not both.")), invocation), JsonOutputOption.ModeOf(result));
            var mediator = services.GetRequiredService<IMediator>();
            var generated = await mediator.InvokeAsync<Outcome<GenerationSuccess>>(new GenerateRequest(invocation, new(Environment.CurrentDirectory)), ct);
            return Render(GenerationReport.From(generated, invocation), JsonOutputOption.ModeOf(result));
        });
    }

    private GenerateOverrides Bind(ParseResult result) => new(result.GetValue(_input), result.GetValue(_target), result.GetValue(_output),
        result.GetValue(_format), result.GetValue(_options))
    {
        Project = result.GetValue(_project),
        Config = result.GetValue(_config),
        OutDir = result.GetValue(_outDir),
        BoundedProfile = result.GetValue(_boundedProfile),
        Instructions = result.GetValue(_instructions),
        Extension = result.GetValue(_extension),
        ExtensionId = result.GetValue(_extensionId),
    };

    public int HandleParseErrors(ParseResult result, IReadOnlyList<string> messages)
    {
        var failure = new GenerationFailure(GenerationFailureKind.Invocation,
            messages.Select(message => new GenerationDiagnostic("invalid-arguments", message)).ToImmutableArray());
        // A parse error has no valid parse result, so the output mode comes from the tokens (JSON-4).
        var mode = JsonOutputOption.ScanTokens([.. result.Tokens.Select(token => token.Value)]);
        return Render(GenerationReport.From(new Outcome<GenerationSuccess>.Failure(failure), new()), mode);
    }

    /// <summary>
    /// The warnings of a report, for stderr only: today one, when the backend was asked to format (the default) but
    /// this host cannot run the formatter, as the Native AOT <c>morphir</c> cannot run Fantomas.
    /// </summary>
    public static IReadOnlyList<string> Warnings(GenerationReport report) => FormattingWarnings(report.Formatting, report.Backend ?? report.Target);

    /// <summary>
    /// The formatting warning of a generation, for stderr only, shared by <c>generate</c> and <c>compile --target</c>:
    /// one when the backend reports <c>unavailable</c>, else none.
    /// </summary>
    public static IReadOnlyList<string> FormattingWarnings(string? formatting, string? backend) =>
        formatting == FSharpFormatting.Unavailable.WireValue
            ? [$"warning: {backend ?? "the backend"} did not format the generated files, because this host cannot run the formatter (Fantomas needs dynamic code, which Native AOT does not have). The files are the generator's unformatted text. Pass --option format=false to ask for that text explicitly, or use dotnet-morphir for formatted files."]
            : [];

    private static int Render(GenerationReport report, JsonOutputMode mode)
    {
        // Warnings go to stderr in every mode; stdout holds only the report or the artifact paths.
        foreach (var warning in Warnings(report)) Console.Error.WriteLine(warning);
        if (mode != JsonOutputMode.None) JsonReportOutput.Write(ConsoleOutputHelper.Stdout, mode, report, GenerationReport.JsonInfo);
        else
        {
            foreach (var artifact in report.Artifacts) ConsoleOutputHelper.WriteLineToStdout(artifact);
            foreach (var diagnostic in report.Diagnostics) Console.Error.WriteLine($"{diagnostic.Path ?? report.Input}: {diagnostic.Code} at {diagnostic.Location ?? "$"}: {diagnostic.Message}");
        }
        return report.ExitCode;
    }
}
