// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Morphir.Compilation;
using Morphir.IR.Model;
using Morphir.MiddleEnd;
using Morphir.Tooling.Features.Compile.Sources;
using Morphir.Tooling.Features.TaskRecords;
using Morphir.Tooling.Features.Transform;
using Severity = Morphir.Compilation.DiagnosticSeverity;

namespace Morphir.Tooling.Features.Compile;

/// <summary>Runs one compile as a stream of events (STRM-1).</summary>
public interface ICompileRunner
{
    /// <summary>
    /// The events of one compile, as they occur. The last event is always <see cref="CompileEvent.Completed"/>.
    /// Cancellation before publication completes the stream with a cancelled failure.
    /// </summary>
    IAsyncEnumerable<CompileEvent> RunAsync(CompileOverrides overrides, CompileContext context, CancellationToken ct = default);
}

/// <summary>
/// The compile pipeline at its orchestration edge. Each stage returns a <c>Checked</c> value (DIAG-1); the runner
/// reports its diagnostics, grouped by document, when the stage completes, and stops at the first failed stage.
/// The stages are settings, sources, capture, frontend (which builds the requested family), write and publish, and,
/// with <c>--target</c>, generate and generatePublish (CLI-2).
/// </summary>
public sealed class CompileRunner(
    ICompileSettingsResolver settingsResolver,
    WriterRegistry writers,
    IFrontendResolver frontends,
    ISourceSelector selector,
    ISourceCapture capture,
    ICompilePublisher publisher,
    IFrontendExtensionConnector extensions,
    CompileGenerationStages? generation = null,
    ILogger<CompileRunner>? logger = null,
    ModelPasses? passes = null) : ICompileRunner
{
    private readonly ModelPasses _passes = passes ?? ModelPasses.BuiltIn;

    /// <summary>The writer options of the published IR.</summary>
    public static WriteOptions PublishedLayout { get; } = WriteOptions.Compact.WithIndented(true);

    /// <inheritdoc />
    public async IAsyncEnumerable<CompileEvent> RunAsync(CompileOverrides overrides, CompileContext context,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        IFrontend? connected = null;
        ICompilePublication? publication = null;
        try
        {
            // Settings, writer, and the frontends of this run: everything that needs no source.
            yield return new CompileEvent.StageStarted(CompileStage.Settings);
            CompileSettings? partial = null;
            var settingsRun = await Guard(CompileStage.Settings, () => ResolveSettingsAsync(overrides, context, value => partial = value, ct), ct);
            foreach (var e in Report(CompileStage.Settings, settingsRun)) yield return e;
            if (!settingsRun.Passed(out var resolved))
            {
                // The report keeps the resolved settings when a later check of the stage failed.
                yield return Failed(settingsRun, CompileFailureKind.Configuration, partial);
                yield break;
            }
            var (settings, writer, runFrontends) = resolved;
            connected = resolved.Extension;
            publication = resolved.Publication;

            yield return new CompileEvent.StageStarted(CompileStage.Sources);
            var claimed = runFrontends.ClaimedExtensions(settings.Language?.Value);
            var sourcesRun = await Guard(CompileStage.Sources, () => selector.SelectAsync(settings, claimed, ct), ct);
            foreach (var e in Report(CompileStage.Sources, sourcesRun)) yield return e;
            if (!sourcesRun.Passed(out var sources))
            {
                yield return Failed(sourcesRun, CompileFailureKind.Configuration, settings);
                yield break;
            }

            yield return new CompileEvent.StageStarted(CompileStage.Capture);
            var captureRun = await Guard(CompileStage.Capture, () => capture.CaptureAsync(sources, ct), ct);
            foreach (var e in Report(CompileStage.Capture, captureRun)) yield return e;
            if (!captureRun.Passed(out var documents))
            {
                yield return Failed(captureRun, CompileFailureKind.Operational, settings, sources);
                yield break;
            }

            yield return new CompileEvent.StageStarted(CompileStage.Frontend);
            var frontendRun = await Guard(CompileStage.Frontend, () => CompileAsync(runFrontends, settings, writer, sources, documents, ct), ct);
            foreach (var e in Report(CompileStage.Frontend, frontendRun)) yield return e;
            if (!frontendRun.Passed(out var compiled))
            {
                yield return Failed(frontendRun, frontendRun.Kind ?? CompileFailureKind.Source, settings, sources, frontendRun.Frontend);
                yield break;
            }

            // The passes of the stage after a frontend run on the model that the frontend wrote. Without a pass for the stage the
            // stage does not start, so the events of a compile stay as they were.
            PassesReport? passesReport = null;
            ModelLineage? lineage = null;
            if (_passes.HasPasses(PassStage.AfterFrontend))
            {
                yield return new CompileEvent.StageStarted(CompileStage.Transform);
                var passRun = await Guard(CompileStage.Transform, () => Task.FromResult(RunPasses(writer, compiled, settings)), ct);
                foreach (var e in Report(CompileStage.Transform, passRun)) yield return e;
                if (!passRun.Passed(out var passed))
                {
                    yield return Failed(passRun, CompileFailureKind.Source, settings, sources, compiled.Frontend.Label);
                    yield break;
                }

                compiled = passed.Compiled;
                passesReport = passed.Report;
                lineage = passed.Lineage;
            }

            yield return new CompileEvent.StageStarted(CompileStage.Write);
            var hasTarget = overrides.Target is not null;
            var writeRun = await Guard(CompileStage.Write, () => WriteAsync(writer, settings, compiled.Package, hasTarget, ct), ct);
            foreach (var e in Report(CompileStage.Write, writeRun)) yield return e;
            if (!writeRun.Passed(out var written))
            {
                yield return Failed(writeRun, CompileFailureKind.Source, settings, sources, compiled.Frontend.Label);
                yield break;
            }

            yield return new CompileEvent.StageStarted(CompileStage.Publish);
            var publishRun = await Guard(CompileStage.Publish, () => publication.PublishAsync(written.Tree is { } tree
                ? CompilePublishRequest.ForDocumentTree(compiled.Frontend.Language.Value, settings.IrVersion.Value.Version,
                    sources.Selection.ProjectFileOrNull, written.Published, tree.Files, settings.IrFormat.Value, tree.FormatVersion)
                : new CompilePublishRequest(compiled.Frontend.Language.Value, settings.IrVersion.Value.Version,
                    sources.Selection.ProjectFileOrNull, written.Published)
                { Format = settings.IrFormat.Value }, ct), ct);
            foreach (var e in Report(CompileStage.Publish, publishRun)) yield return e;
            if (!publishRun.Passed(out var published))
            {
                yield return Failed(publishRun, CompileFailureKind.Operational, settings, sources, compiled.Frontend.Label);
                yield break;
            }

            var success = new CompileSuccess(compiled.Frontend.Language.Value, compiled.Frontend.Label, settings.IrVersion.Value, sources,
                [.. compiled.Package.Modules], published)
            { Provider = (connected as Morphir.Tooling.Infrastructure.IInstalledProviderObservation)?.Provider, Passes = passesReport, Lineage = lineage };
            if (overrides.Target is not { } target)
            {
                yield return new CompileEvent.Completed(new CompileConclusion.Succeeded(success), settings);
                yield break;
            }
            // CLI-2: the generation stages run after publication, on the exact bytes that the writer wrote. A document tree
            // holds the same model: it is the split of those bytes.
            if (generation is null)
            {
                yield return new CompileEvent.StageStarted(CompileStage.Generate);
                var unavailable = Checked<CompileGeneration>.Fail([Error(CompileCodes.GenerationUnavailable,
                    "This build registers no generation backends, so compile --target cannot run. Use morphir generate.")]);
                foreach (var e in Report(CompileStage.Generate, new StageResult<CompileGeneration>(unavailable))) yield return e;
                yield return new CompileEvent.Completed(new CompileConclusion.Failed(new CompileFailure(CompileFailureKind.Configuration,
                    "This build registers no generation backends.")
                { Sources = sources, Frontend = success.Frontend, Compiled = success }), settings);
                yield break;
            }
            var (input, format) = CompileIrFormats.GenerationInput(settings.IrFormat.Value, written.Json, written.Published);
            await foreach (var e in generation.RunAsync(target, success, settings, input, format, _passes, ct)) yield return e;
        }
        finally
        {
            // The record and any install are written: release the task lock (REC-1).
            publication?.Dispose();
            if (connected is IAsyncDisposable disposable) await disposable.DisposeAsync();
        }
    }

    /// <summary>The settings stage's result: the settings, the writer and the frontends of this run.</summary>
    private sealed record ResolvedRun(CompileSettings Settings, ResolvedWriter Writer, IFrontendResolver Frontends, IFrontend? Extension,
        ICompilePublication Publication)
    {
        public void Deconstruct(out CompileSettings settings, out ResolvedWriter writer, out IFrontendResolver resolver) =>
            (settings, writer, resolver) = (Settings, Writer, Frontends);
    }

    private async Task<Checked<ResolvedRun>> ResolveSettingsAsync(CompileOverrides overrides, CompileContext context,
        Action<CompileSettings> resolved, CancellationToken ct)
    {
        var settings = settingsResolver.Resolve(overrides, context);
        if (!settings.TryGetValue(out var value)) return Checked<ResolvedRun>.Fail(settings.Diagnostics);
        resolved(value);
        var diagnostics = new List<Diagnostic>(settings.Diagnostics);
        // The writer of the JSON that every format starts from. Ion at 3.1.0 starts from the JSON of IR 3.
        var writer = writers.Resolve(CompileIrFormats.WriterVersion(value.IrFormat.Value, value.IrVersion.Value.Version));
        diagnostics.AddRange(writer.Diagnostics);
        if (!writer.TryGetValue(out var resolvedWriter)) return Checked<ResolvedRun>.Fail(diagnostics);

        // A configured extension replaces the registered frontends for this run (FE-2).
        if (value.Extension is not null || value.InstalledExtensionId is not null)
        {
            var extension = value.Extension ?? new Setting<string>(value.InstalledExtensionId!.Value.Value, value.InstalledExtensionId.Origin);
            var connection = await extensions.ConnectAsync(
                new FrontendExtensionRequest(extension, value.Language?.Value, value.WorkingDirectory)
                { InstalledId = value.InstalledExtensionId?.Value, Environment = context.Environment, Home = value.MorphirHome, WasmModule = value.WasmModule, InstructionBudget = value.InstructionBudget }, ct);
            diagnostics.AddRange(connection.Diagnostics);
            if (!connection.TryGetValue(out var frontend)) return Checked<ResolvedRun>.Fail(diagnostics);
            ICompilePublication? started = null;
            try
            {
                started = await BeginAsync(value, diagnostics, ct);
            }
            finally
            {
                // The run does not own the connected extension until the settings stage passes.
                if (started is null && frontend is IAsyncDisposable disposable) await disposable.DisposeAsync();
            }
            return started is null
                ? Checked<ResolvedRun>.Fail(diagnostics)
                : Checked<ResolvedRun>.Of(new ResolvedRun(value, resolvedWriter, frontends.Only(frontend), frontend, started), diagnostics);
        }

        if (value.Language is { } language) diagnostics.AddRange(frontends.CheckAvailable(language.Value).Diagnostics);
        if (diagnostics.Any(diagnostic => diagnostic.IsError)) return Checked<ResolvedRun>.Fail(diagnostics);
        var publication = await BeginAsync(value, diagnostics, ct);
        return publication is null
            ? Checked<ResolvedRun>.Fail(diagnostics)
            : Checked<ResolvedRun>.Of(new ResolvedRun(value, resolvedWriter, frontends, null, publication), diagnostics);
    }

    /// <summary>
    /// Starts the record run when everything that needs no source passed (REC-1): the task lock, the tombstone and
    /// the cleared <c>.dest</c>. A compile that fails later leaves the tombstone. Null when the start failed.
    /// </summary>
    private async Task<ICompilePublication?> BeginAsync(CompileSettings settings, List<Diagnostic> diagnostics, CancellationToken ct)
    {
        var started = await publisher.BeginAsync(settings, ct);
        diagnostics.AddRange(started.Diagnostics);
        return started.TryGetValue(out var publication) ? publication : null;
    }

    private sealed record Compiled(ResolvedFrontend Frontend, CompiledPackage Package);

    /// <summary>The JSON bytes and encoded bytes that the writer wrote, and the document tree for <see cref="IrLayout.DocumentTree"/>.</summary>
    private sealed record WrittenIr(ReadOnlyMemory<byte> Json, ReadOnlyMemory<byte> Published, CompiledDocumentTree? Tree);

    /// <summary>
    /// Writes the model with the writer of the requested version and, for <see cref="IrLayout.DocumentTree"/>, splits the
    /// written bytes into the document tree of the same model in the selected <see cref="IrStorageFormat"/>. The split
    /// runs with a large stack, as the codecs recurse for each level of nesting.
    /// </summary>
    private static async Task<Checked<WrittenIr>> WriteAsync(ResolvedWriter writer, CompileSettings settings, CompiledPackage package,
        bool hasTarget, CancellationToken ct)
    {
        var written = writer.Writer.Write(writer.Target, CompileIrFormats.WriterOptions(settings.IrFormat.Value, PublishedLayout), package.Model);
        if (!written.TryGetValue(out var json)) return Checked<WrittenIr>.Fail(written.Diagnostics);
        if (settings.IrLayout.Value == IrLayout.SingleFile)
        {
            var encoded = CompileIrFormats.Encode(settings.IrFormat.Value, json, settings.IrVersion.Value.Version);
            var singleDiagnostics = written.Diagnostics.Concat(encoded.Diagnostics);
            return encoded.TryGetValue(out var bytes)
                ? Checked<WrittenIr>.Of(new WrittenIr(json, bytes, null), singleDiagnostics)
                : Checked<WrittenIr>.Fail(singleDiagnostics);
        }
        var tree = await Morphir.Tooling.Infrastructure.LargeStack.RunAsync(
            () => CompileDocumentTree.Write(settings.IrFormat.Value, json, settings.IrVersion.Value.Version),
            "morphir compile document tree", ct);
        var diagnostics = written.Diagnostics.Concat(tree.Diagnostics);
        if (!tree.TryGetValue(out var output)) return Checked<WrittenIr>.Fail(diagnostics);
        if (!hasTarget || settings.IrFormat.Value == IrStorageFormat.Json)
            return Checked<WrittenIr>.Of(new WrittenIr(json, json, output), diagnostics);
        var targetBytes = CompileIrFormats.Encode(settings.IrFormat.Value, json, settings.IrVersion.Value.Version);
        diagnostics = diagnostics.Concat(targetBytes.Diagnostics);
        return targetBytes.TryGetValue(out var formatted)
            ? Checked<WrittenIr>.Of(new WrittenIr(json, formatted, output), diagnostics)
            : Checked<WrittenIr>.Fail(diagnostics);
    }

    private sealed record PassedCompiled(Compiled Compiled, PassesReport? Report, ModelLineage? Lineage);

    /// <summary>
    /// Runs the passes of the stage after the frontend on a current-IR model. The digest of the bytes that the writer gives for
    /// the model as the frontend wrote it pins the addresses of the application list.
    /// </summary>
    private Checked<PassedCompiled> RunPasses(ResolvedWriter writer, Compiled compiled, CompileSettings settings)
    {
        if (compiled.Package.Model.V4OrNull is not { } v4)
        {
            var note = PassPipeline.SkipNote(PassStage.AfterFrontend, compiled.Package.Model.Family.ToString(), settings.IrVersion.Value.Text);
            return Checked<PassedCompiled>.Of(new PassedCompiled(compiled, null, null), [note]);
        }

        var written = writer.Writer.Write(writer.Target, PublishedLayout, compiled.Package.Model);
        if (!written.TryGetValue(out var bytes)) return Checked<PassedCompiled>.Fail(written.Diagnostics);

        var model = new VersionedModel(settings.IrVersion.Value, DistributionModel.NewV4(v4));
        var result = _passes.RunAfterFrontend(model, Sha256Digest.OfBytes(System.Security.Cryptography.SHA256.HashData(bytes)));
        if (!result.TryGetValue(out var passedModel)) return Checked<PassedCompiled>.Fail(result.Diagnostics);
        if (passedModel.Model.Distribution.Match<Morphir.IR.V4.Distribution?>(_ => null, distribution => distribution) is not { } changed) return Checked<PassedCompiled>.Pass(new PassedCompiled(compiled, passedModel.Report, passedModel.Lineage));

        var package = new CompiledPackage(FamilyModel.OfV4(changed), compiled.Package.Modules);
        return Checked<PassedCompiled>.Of(new PassedCompiled(compiled with { Package = package }, passedModel.Report, passedModel.Lineage), result.Diagnostics);
    }

    private static async Task<StageResult<Compiled>> CompileAsync(IFrontendResolver resolver, CompileSettings settings, ResolvedWriter writer,
        SelectedSources sources, CapturedSources captured, CancellationToken ct)
    {
        var resolution = resolver.Resolve(settings.Language?.Value, sources.Selection.Documents, writer.Target);
        if (!resolution.TryGetValue(out var frontend))
            return new(Checked<Compiled>.Fail(resolution.Diagnostics), CompileFailureKind.Configuration);

        var request = captured.Documents.Select(document => new SourceDocument(document.Path, frontend.Language, 0UL, document.Text));
        if (!CompileRequest.TryParse(frontend.Language, null, request, settings.Package.Value.Name,
                settings.ExposedModules?.Value, writer.Target, "", out var parsedRequest, out var invalid)
            // The [frontend.<language>] keys of the selected language go to the frontend as extra options (OPT-1).
            || !parsedRequest.TryWithExtraOptions(settings.FrontendOptionsOf(frontend.Language), out var compileRequest, out invalid))
            return new(Checked<Compiled>.Fail([Error(CompileCodes.InvalidSetting, invalid.ToString())]), CompileFailureKind.Invocation, frontend.Label);

        var outcome = await frontend.Frontend.CompileAsync(compileRequest, ct);
        return outcome.Match(
            completed => new StageResult<Compiled>(completed.Match(
                (package, diagnostics) => Checked<Compiled>.Of(new Compiled(frontend, package), diagnostics),
                Checked<Compiled>.Fail), CompileFailureKind.Source, frontend.Label),
            failed => new StageResult<Compiled>(Checked<Compiled>.Fail(failed.Diagnostics.Append(
                Error(CompileCodes.FrontendFailed, $"The frontend {frontend.Label} failed: {failed.Message}"))), CompileFailureKind.Operational, frontend.Label));
    }

    /// <summary>A stage's checked result, the failure kind when it fails, or its cancellation or crash.</summary>
    private readonly record struct StageResult<T>(Checked<T> Result, CompileFailureKind? Kind = null, string? Frontend = null)
    {
        public bool Passed(out T value) => Result.TryGetValue(out value!);
        public static implicit operator StageResult<T>(Checked<T> result) => new(result);
    }

    private async Task<StageResult<T>> Guard<T>(CompileStage stage, Func<Task<Checked<T>>> work, CancellationToken ct) =>
        await Guard(stage, async () => (StageResult<T>)await work(), ct);

    private async Task<StageResult<T>> Guard<T>(CompileStage stage, Func<Task<StageResult<T>>> work, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            return await work();
        }
        catch (OperationCanceledException)
        {
            return new(Checked<T>.Fail([Error(CompileCodes.Cancelled,
                $"The compile was cancelled in the {stage.WireValue()} stage, before publication.")]), CompileFailureKind.Cancelled);
        }
        catch (Exception error) when (error is not (OutOfMemoryException or AccessViolationException))
        {
            logger?.LogError(error, "The compile {Stage} stage failed unexpectedly.", stage.WireValue());
            return new(Checked<T>.Fail([Error(CompileCodes.Failed,
                $"The {stage.WireValue()} stage failed unexpectedly: {error.GetType().Name}: {error.Message}")]), CompileFailureKind.Operational);
        }
    }

    private static IEnumerable<CompileEvent> Report<T>(CompileStage stage, StageResult<T> run)
    {
        foreach (var group in run.Result.Diagnostics.GroupBy(diagnostic => diagnostic.LocationOrNull?.Uri))
            yield return new CompileEvent.DiagnosticsReported(stage, group.Key, [.. group]);
        yield return new CompileEvent.StageCompleted(stage, run.Result.IsPassed);
    }

    private static CompileEvent.Completed Failed<T>(StageResult<T> run, CompileFailureKind kind, CompileSettings? settings,
        SelectedSources? sources = null, string? frontend = null)
    {
        var failure = run.Kind ?? kind;
        var message = run.Result.Diagnostics.FirstOrDefault(diagnostic => diagnostic.IsError)?.Message ?? "The compile failed.";
        return new(new CompileConclusion.Failed(new CompileFailure(failure, message) { Sources = sources, Frontend = frontend }), settings);
    }

    private static Diagnostic Error(DiagnosticCode code, string message) => Diagnostic.Create(Severity.Error, code, message, null);
}
