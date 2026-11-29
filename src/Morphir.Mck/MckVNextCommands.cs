// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
using System.CommandLine;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Morphir.Conformance.MckVNext;

namespace Morphir.Mck;

/// <summary><c>morphir mck check &lt;path&gt;</c>: validates <c>.mck</c> files and kit integrity offline.</summary>
public sealed class MckCheckCommand : Command, IMckParseErrorHandler
{
    private readonly Action<string> _stdout;
    private readonly TextWriter _stderr;
    private readonly Argument<string> _path = new("path") { Description = "Path to a .mck file or kit directory to check" };
    private readonly Option<string?> _vocab = new("--vocab") { Description = "Optional path to a capabilities.toml vocabulary registry" };
    private readonly Option<bool> _json = new("--json") { Description = "Emit structured JSON summary to stdout" };

    public MckCheckCommand(Action<string> stdout, TextWriter stderr)
        : base("check", $"{MckCommandProvider.Experimental} Validate .mck files, directives, capabilities, and fixture references offline")
    {
        _stdout = stdout;
        _stderr = stderr;
        Arguments.Add(_path);
        Options.Add(_vocab);
        Options.Add(_json);
        SetAction(Execute);
    }

    public int HandleParseErrors(ParseResult parsed)
    {
        var message = string.Join(" ", parsed.Errors.Select(e => e.Message));
        _stderr.WriteLine($"Error: mck.usage: {message}");
        return 2;
    }

    private int Execute(ParseResult parsed)
    {
        var path = parsed.GetValue(_path);
        var vocab = parsed.GetValue(_vocab);
        var asJson = parsed.GetValue(_json);

        if (string.IsNullOrWhiteSpace(path))
        {
            _stderr.WriteLine("Error: mck.usage: A .mck file or kit directory path is required.");
            return 2;
        }

        if (!MckVNextApi.TryLoadAndCheckKit(path, vocab, out var kit, out var diagnostics))
        {
            foreach (var d in diagnostics)
                _stderr.WriteLine(d.ToString());
            return 1;
        }

        if (asJson)
        {
            _stdout(MckVNextApi.FormatCheckSummaryJson(kit));
        }
        else
        {
            _stdout($"OK: {kit.FilesList.Count} file(s), {kit.AllCasesList.Count} case(s), 0 errors (digest {kit.KitDigest})");
        }

        return 0;
    }
}

/// <summary><c>morphir mck prepare</c>: materializes claimed cases into raw input files and path-only <c>index.json</c>.</summary>
public sealed class MckPrepareCommand : Command, IMckParseErrorHandler
{
    private readonly Action<string> _stdout;
    private readonly TextWriter _stderr;
    private readonly Option<string?> _kit = new("--kit") { Description = "Required. Path to the .mck kit file or directory" };
    private readonly Option<string?> _claims = new("--claims") { Description = "Required. Path to the claims.toml or claims.json file" };
    private readonly Option<string?> _out = new("--out") { Description = "Required. Output workspace directory for index.json and in/" };
    private readonly Option<string?> _vocab = new("--vocab") { Description = "Optional path to a capabilities.toml vocabulary registry" };

    public MckPrepareCommand(Action<string> stdout, TextWriter stderr)
        : base("prepare", $"{MckCommandProvider.Experimental} Materialize claimed .mck inputs and path-only index.json without expectations")
    {
        _stdout = stdout;
        _stderr = stderr;
        foreach (var opt in new Option[] { _kit, _claims, _out, _vocab }) Options.Add(opt);
        SetAction(Execute);
    }

    public int HandleParseErrors(ParseResult parsed)
    {
        var message = string.Join(" ", parsed.Errors.Select(e => e.Message));
        _stderr.WriteLine($"Error: mck.usage: {message}");
        return 2;
    }

    private int Execute(ParseResult parsed)
    {
        var kitPath = parsed.GetValue(_kit);
        var claimsPath = parsed.GetValue(_claims);
        var outDir = parsed.GetValue(_out);
        var vocab = parsed.GetValue(_vocab);

        if (string.IsNullOrWhiteSpace(kitPath))
        {
            _stderr.WriteLine("Error: mck.usage: --kit is required.");
            return 2;
        }
        if (string.IsNullOrWhiteSpace(claimsPath))
        {
            _stderr.WriteLine("Error: mck.usage: --claims is required.");
            return 2;
        }
        if (string.IsNullOrWhiteSpace(outDir))
        {
            _stderr.WriteLine("Error: mck.usage: --out is required.");
            return 2;
        }

        if (!MckVNextApi.TryLoadAndCheckKit(kitPath, vocab, out var kit, out var diagnostics))
        {
            foreach (var d in diagnostics)
                _stderr.WriteLine(d.ToString());
            return 1;
        }

        if (!MckVNextApi.TryParseClaimsFile(claimsPath, out var claims, out var claimsErr))
        {
            _stderr.WriteLine($"Error: mck.invalid_claims: {claimsErr}");
            return 1;
        }

        if (!MckVNextApi.TryPrepare(kit, claims, outDir, out var prepared, out var prepErr))
        {
            _stderr.WriteLine($"Error: mck.prepare_failed: {prepErr}");
            return 1;
        }

        _stdout(prepared.IndexPath);
        return 0;
    }
}

/// <summary><c>morphir mck verify</c>: independently reloads a kit and grades observations against <c>#!expect</c>.</summary>
public sealed class MckVerifyCommand : Command, IMckParseErrorHandler
{
    private readonly Action<string> _stdout;
    private readonly TextWriter _stderr;
    private readonly Option<string?> _kit = new("--kit") { Description = "Required. Path to the .mck kit file or directory" };
    private readonly Option<string?> _work = new("--work") { Description = "Required. Workspace directory containing observations.json and actual/" };
    private readonly Option<string?> _report = new("--report") { Description = "Optional path to write report.json" };
    private readonly Option<bool> _checkUnderclaims = new("--check-underclaims") { Description = "Grade observed unclaimed cases and flag passing ones as under-claims" };
    private readonly Option<string?> _vocab = new("--vocab") { Description = "Optional path to a capabilities.toml vocabulary registry" };

    public MckVerifyCommand(Action<string> stdout, TextWriter stderr)
        : base("verify", $"{MckCommandProvider.Experimental} Independently verify raw observations against a hashed .mck kit")
    {
        _stdout = stdout;
        _stderr = stderr;
        foreach (var opt in new Option[] { _kit, _work, _report, _checkUnderclaims, _vocab }) Options.Add(opt);
        SetAction(Execute);
    }

    public int HandleParseErrors(ParseResult parsed)
    {
        var message = string.Join(" ", parsed.Errors.Select(e => e.Message));
        _stderr.WriteLine($"Error: mck.usage: {message}");
        return 2;
    }

    private int Execute(ParseResult parsed)
    {
        var kitPath = parsed.GetValue(_kit);
        var workDir = parsed.GetValue(_work);
        var reportPath = parsed.GetValue(_report);
        var checkUnderclaims = parsed.GetValue(_checkUnderclaims);
        var vocab = parsed.GetValue(_vocab);

        if (string.IsNullOrWhiteSpace(kitPath))
        {
            _stderr.WriteLine("Error: mck.usage: --kit is required.");
            return 2;
        }
        if (string.IsNullOrWhiteSpace(workDir))
        {
            _stderr.WriteLine("Error: mck.usage: --work is required.");
            return 2;
        }

        if (!MckVNextApi.TryLoadAndCheckKit(kitPath, vocab, out var kit, out var diagnostics))
        {
            foreach (var d in diagnostics)
                _stderr.WriteLine(d.ToString());
            return 1;
        }

        if (!MckVNextApi.TryVerify(kit, workDir, checkUnderclaims, reportPath, out var report, out var verifyErr))
        {
            _stderr.WriteLine($"Error: mck.verify_failed: {verifyErr}");
            return 1;
        }

        _stdout(MckVNextApi.FormatReportJson(report));
        return report.Qualified ? 0 : 1;
    }
}

/// <summary>
/// <c>morphir mck run</c>: executes embedded JS drivers against <c>--target</c> / <c>--wasm</c> or chains
/// <c>prepare</c> -&gt; <c>--exec</c> -&gt; <c>verify</c> for library bindings.
/// </summary>
public sealed class MckRunCommand : Command, IMckParseErrorHandler
{
    private readonly Action<string> _stdout;
    private readonly TextWriter _stderr;
    private readonly IMckScriptEngine _engine;
    private readonly Option<string?> _kit = new("--kit") { Description = "Required. Path to the .mck kit file or directory" };
    private readonly Option<string?> _claims = new("--claims") { Description = "Path to claims.toml or claims.json (optional for MEP targets that answer describe)" };
    private readonly Option<string[]> _claim = new("--claim") { Description = "Explicit included capability ID (repeatable)", AllowMultipleArgumentsPerToken = false };
    private readonly Option<string[]> _excludeClaim = new("--exclude-claim") { Description = "Explicit excluded capability ID (repeatable)", AllowMultipleArgumentsPerToken = false };
    private readonly Option<string?> _target = new("--target") { Description = "Path to target executable for embedded driver execution" };
    private readonly Option<string[]> _targetArgs = new("--target-arg") { Description = "Argument passed to --target (repeatable)", AllowMultipleArgumentsPerToken = false };
    private readonly Option<string?> _wasm = new("--wasm") { Description = "Path to WASM extension module for in-process MEP execution" };
    private readonly Option<string?> _exec = new("--exec") { Description = "Convenience wrapper: run external binding command between prepare and verify" };
    private readonly Option<string?> _out = new("--out") { Description = "Workspace directory for materialized inputs, actual outputs, and observations.json" };
    private readonly Option<string?> _report = new("--report") { Description = "Optional path to write report.json" };
    private readonly Option<bool> _checkUnderclaims = new("--check-underclaims") { Description = "Probe and report passing unclaimed cases as under-claims" };
    private readonly Option<string?> _vocab = new("--vocab") { Description = "Optional path to a capabilities.toml vocabulary registry" };

    public MckRunCommand(Action<string> stdout, TextWriter stderr, IMckScriptEngine? engine = null)
        : base("run", $"{MckCommandProvider.Experimental} Run kit drivers against an explicit target or wrap prepare/exec/verify")
    {
        _stdout = stdout;
        _stderr = stderr;
        _engine = engine ?? new JintScriptEngine();
        foreach (var opt in new Option[] { _kit, _claims, _claim, _excludeClaim, _target, _targetArgs, _wasm, _exec, _out, _report, _checkUnderclaims, _vocab })
            Options.Add(opt);
        SetAction(ExecuteAsync);
    }

    public int HandleParseErrors(ParseResult parsed)
    {
        var message = string.Join(" ", parsed.Errors.Select(e => e.Message));
        _stderr.WriteLine($"Error: mck.usage: {message}");
        return 2;
    }

    private async Task<int> ExecuteAsync(ParseResult parsed, CancellationToken ct)
    {
        var kitPath = parsed.GetValue(_kit);
        var claimsPath = parsed.GetValue(_claims);
        var explicitClaims = parsed.GetValue(_claim) ?? [];
        var explicitExcludes = parsed.GetValue(_excludeClaim) ?? [];
        var targetExe = parsed.GetValue(_target);
        var targetArgs = parsed.GetValue(_targetArgs) ?? [];
        var wasmPath = parsed.GetValue(_wasm);
        var execCmd = parsed.GetValue(_exec);
        var outDir = parsed.GetValue(_out);
        var reportPath = parsed.GetValue(_report);
        var checkUnderclaims = parsed.GetValue(_checkUnderclaims);
        var vocab = parsed.GetValue(_vocab);

        if (string.IsNullOrWhiteSpace(kitPath))
        {
            _stderr.WriteLine("Error: mck.usage: --kit is required.");
            return 2;
        }

        var modeCount =
            (string.IsNullOrWhiteSpace(targetExe) ? 0 : 1)
            + (string.IsNullOrWhiteSpace(wasmPath) ? 0 : 1)
            + (string.IsNullOrWhiteSpace(execCmd) ? 0 : 1);

        if (modeCount == 0)
        {
            _stderr.WriteLine("Error: mck.usage: One of --target, --wasm, or --exec is required.");
            return 2;
        }
        if (modeCount > 1)
        {
            _stderr.WriteLine("Error: mck.usage: Specify only one of --target, --wasm, or --exec.");
            return 2;
        }

        // Validate explicit target file existence BEFORE doing work or writing any report.
        if (!string.IsNullOrWhiteSpace(targetExe) && !File.Exists(Path.GetFullPath(targetExe)))
        {
            _stderr.WriteLine($"Error: mck.usage: Target executable '{targetExe}' does not exist.");
            return 2;
        }
        if (!string.IsNullOrWhiteSpace(wasmPath) && !File.Exists(Path.GetFullPath(wasmPath)))
        {
            _stderr.WriteLine($"Error: mck.usage: WASM module '{wasmPath}' does not exist.");
            return 2;
        }

        var workDir = string.IsNullOrWhiteSpace(outDir)
            ? Path.Combine(Path.GetTempPath(), $"morphir-mck-run-{Guid.NewGuid():N}")
            : Path.GetFullPath(outDir);

        // Mode A: --exec convenience wrapper (prepare -> user command -> verify)
        if (!string.IsNullOrWhiteSpace(execCmd))
            return await RunExecWrapperAsync(kitPath, claimsPath, explicitClaims, explicitExcludes, execCmd, workDir, reportPath, checkUnderclaims, vocab, ct).ConfigureAwait(false);

        // Mode B: Embedded JS driver execution (--target or --wasm)
        if (!MckVNextApi.TryLoadAndCheckKit(kitPath, vocab, out var kit, out var diagnostics))
        {
            foreach (var d in diagnostics)
                _stderr.WriteLine(d.ToString());
            return 1;
        }

        var target = !string.IsNullOrWhiteSpace(wasmPath)
            ? TargetIdentity.Create(TargetKind.WasmModule, Path.GetFileName(wasmPath), Path.GetFullPath(wasmPath), [])
            : TargetIdentity.Create(TargetKind.Executable, Path.GetFileName(targetExe!), Path.GetFullPath(targetExe!), targetArgs);

        CapabilityClaimSet claims;
        if (!string.IsNullOrWhiteSpace(claimsPath))
        {
            if (!MckVNextApi.TryParseClaimsFile(claimsPath, out var parsedClaims, out var claimsErr))
            {
                _stderr.WriteLine($"Error: mck.invalid_claims: {claimsErr}");
                return 1;
            }
            if (!MckVNextApi.TryMergeClaims(parsedClaims, explicitClaims, explicitExcludes, out var mergedClaims, out var mergeErr))
            {
                _stderr.WriteLine($"Error: mck.invalid_claims: {mergeErr}");
                return 1;
            }
            claims = mergedClaims;
        }
        else if (explicitClaims.Length > 0)
        {
            if (!MckVNextApi.TryBuildClaims(explicitClaims, explicitExcludes, out var builtClaims, out var claimsErr))
            {
                _stderr.WriteLine($"Error: mck.invalid_claims: {claimsErr}");
                return 1;
            }
            claims = builtClaims;
        }
        else if (KitHasMepCapabilities(kit))
        {
            // Project claims deterministically from MEP morphir.extension.describe, then apply any explicit CLI exclusions.
            if (!TryProbeMepDescribeClaims(kit, target, workDir, out var probedClaims, out var probeErr, ct))
            {
                _stderr.WriteLine($"Error: mck.mep_describe_failed: {probeErr}");
                return 1;
            }
            if (!MckVNextApi.TryMergeClaims(probedClaims, explicitClaims, explicitExcludes, out var mergedClaims, out var mergeErr))
            {
                _stderr.WriteLine($"Error: mck.invalid_claims: {mergeErr}");
                return 1;
            }
            claims = mergedClaims;
        }
        else
        {
            _stderr.WriteLine("Error: mck.usage: --claims or --claim is required for non-MEP kits.");
            return 2;
        }

        Directory.CreateDirectory(workDir);
        var actualRoot = Path.Combine(workDir, "actual");
        if (Directory.Exists(actualRoot))
            Directory.Delete(actualRoot, recursive: true);
        var obsPath = Path.Combine(workDir, "observations.json");
        if (File.Exists(obsPath))
            File.Delete(obsPath);

        // Keep cumulative observations across the entire run well below the verifier's 16 MiB observations.json cap.
        const long maxRunObservationBytes = 12L * 1024L * 1024L;
        var baseLimits = new MckDriverLimits();
        var cumulativeObservationBytes = 0L;
        var records = new List<ObservationRecord>();

        foreach (var mckCase in kit.AllCasesList)
        {
            var isRequired = MckVNextApi.IsCaseRequired(claims, mckCase);
            if (!isRequired && !checkUnderclaims)
                continue;

            string? driverSource = null;
            string driverName;

            if (!string.IsNullOrWhiteSpace(mckCase.InlineScriptOrNull))
            {
                driverSource = mckCase.InlineScriptOrNull;
                driverName = $"inline:{mckCase.Id.Value}.js";
            }
            else if (!string.IsNullOrWhiteSpace(mckCase.Meta.DriverOrNull))
            {
                var resolved = MckVNextApi.ResolveDriverPathOrNull(kit.KitRoot, mckCase.SourceFile, mckCase.Meta.DriverOrNull);
                if (resolved is null)
                {
                    records.Add(ObservationRecord.Create(
                        mckCase.Id.Value,
                        ObservationStatus.Error,
                        outputPath: null,
                        outputDir: null,
                        diagnostics: [],
                        events: [],
                        errorMessage: $"Driver script '{mckCase.Meta.DriverOrNull}' not found for case '{mckCase.Id.Value}'."));
                    continue;
                }
                driverSource = await File.ReadAllTextAsync(resolved, ct).ConfigureAwait(false);
                driverName = Path.GetFileName(resolved);
            }
            else
            {
                records.Add(ObservationRecord.Create(
                    mckCase.Id.Value,
                    ObservationStatus.Error,
                    outputPath: null,
                    outputDir: null,
                    diagnostics: [],
                    events: [],
                    errorMessage: $"Case '{mckCase.Id.Value}' declares neither 'driver' nor '#!script'."));
                continue;
            }

            _stderr.WriteLine($"mck run: executing {mckCase.Id.Value} ({driverName})");
            var remainingBudget = (int)Math.Min(baseLimits.MaxObservationBytes, Math.Max(0L, maxRunObservationBytes - cumulativeObservationBytes));
            var caseLimits = baseLimits with { MaxObservationBytes = remainingBudget };
            using var host = new MckCaseHost(kit, mckCase, target, workDir, caseLimits, ct);
            var record = _engine.ExecuteCase(driverSource, driverName, host, ct);
            cumulativeObservationBytes += host.ObservationBytes;
            records.Add(record);
        }

        var obsDoc = ObservationsDocument.Create(kit.KitDigest, target, claims, records);
        MckVNextApi.WriteObservationsAtomic(Path.Combine(workDir, "observations.json"), obsDoc);

        return ReloadKitAndVerify(kitPath, vocab, kit.KitDigest, claims, workDir, checkUnderclaims, reportPath);
    }

    private async Task<int> RunExecWrapperAsync(
        string kitPath,
        string? claimsPath,
        string[] explicitClaims,
        string[] explicitExcludes,
        string execCmd,
        string workDir,
        string? reportPath,
        bool checkUnderclaims,
        string? vocab,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(claimsPath) && explicitClaims.Length == 0)
        {
            _stderr.WriteLine("Error: mck.usage: --claims or --claim is required with --exec.");
            return 2;
        }

        if (!MckVNextApi.TryLoadAndCheckKit(kitPath, vocab, out var kit, out var diagnostics))
        {
            foreach (var d in diagnostics)
                _stderr.WriteLine(d.ToString());
            return 1;
        }

        CapabilityClaimSet claims;
        if (!string.IsNullOrWhiteSpace(claimsPath))
        {
            if (!MckVNextApi.TryParseClaimsFile(claimsPath, out var parsedClaims, out var claimsErr))
            {
                _stderr.WriteLine($"Error: mck.invalid_claims: {claimsErr}");
                return 1;
            }
            if (!MckVNextApi.TryMergeClaims(parsedClaims, explicitClaims, explicitExcludes, out var mergedClaims, out var mergeErr))
            {
                _stderr.WriteLine($"Error: mck.invalid_claims: {mergeErr}");
                return 1;
            }
            claims = mergedClaims;
        }
        else
        {
            if (!MckVNextApi.TryBuildClaims(explicitClaims, explicitExcludes, out var builtClaims, out var claimsErr))
            {
                _stderr.WriteLine($"Error: mck.invalid_claims: {claimsErr}");
                return 1;
            }
            claims = builtClaims;
        }

        if (!MckVNextApi.TryPrepare(kit, claims, workDir, includeUnclaimed: checkUnderclaims, out _, out var prepErr))
        {
            _stderr.WriteLine($"Error: mck.prepare_failed: {prepErr}");
            return 1;
        }

        // Belt-and-suspenders: ensure previous observations/actual outputs cannot survive workspace reuse.
        var actualRoot = Path.Combine(workDir, "actual");
        if (Directory.Exists(actualRoot))
            Directory.Delete(actualRoot, recursive: true);
        var obsPath = Path.Combine(workDir, "observations.json");
        if (File.Exists(obsPath))
            File.Delete(obsPath);

        // Run the user-supplied binding harness command with MCK_WORK_DIR set
        var psi = BuildExecStartInfo(execCmd, workDir, OperatingSystem.IsWindows());

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start --exec command: {execCmd}");
        try
        {
            var stderrTask = proc.StandardError.ReadToEndAsync(ct);
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            var cmdOut = await stdoutTask.ConfigureAwait(false);
            var cmdErr = await stderrTask.ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(cmdOut)) _stderr.WriteLine(cmdOut);
            if (!string.IsNullOrWhiteSpace(cmdErr)) _stderr.WriteLine(cmdErr);
        }
        finally
        {
            if (!proc.HasExited)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* best-effort tree termination */ }
                try { proc.WaitForExit(5_000); } catch { /* best-effort wait */ }
            }
        }

        if (proc.ExitCode != 0)
        {
            _stderr.WriteLine($"Error: mck.exec_failed: --exec command exited with status {proc.ExitCode}.");
            return 1;
        }

        return ReloadKitAndVerify(kitPath, vocab, kit.KitDigest, claims, workDir, checkUnderclaims, reportPath);
    }

    private int ReloadKitAndVerify(
        string kitPath,
        string? vocab,
        string preExecutionKitDigest,
        CapabilityClaimSet expectedClaims,
        string workDir,
        bool checkUnderclaims,
        string? reportPath)
    {
        if (!MckVNextApi.TryLoadAndCheckKit(kitPath, vocab, out var reloadedKit, out var reloadDiagnostics))
        {
            foreach (var d in reloadDiagnostics)
                _stderr.WriteLine(d.ToString());
            return 1;
        }

        if (!string.Equals(reloadedKit.KitDigest, preExecutionKitDigest, StringComparison.Ordinal))
        {
            _stderr.WriteLine(
                $"Error: mck.verify_failed: Kit digest changed during execution (expected '{preExecutionKitDigest}', reloaded '{reloadedKit.KitDigest}').");
            return 1;
        }

        if (!MckVNextApi.TryVerify(reloadedKit, workDir, checkUnderclaims, reportPath, expectedClaims, out var report, out var verifyErr))
        {
            _stderr.WriteLine($"Error: mck.verify_failed: {verifyErr}");
            return 1;
        }

        _stdout(MckVNextApi.FormatReportJson(report));
        return report.Qualified ? 0 : 1;
    }

    internal static ProcessStartInfo BuildExecStartInfo(string execCmd, string workDir, bool isWindows)
    {
        ProcessStartInfo psi;
        if (isWindows)
        {
            // cmd.exe does not parse CommandLineToArgvW backslash-escaped quotes from ProcessStartInfo.ArgumentList;
            // /d disables AutoRun and /s /c "..." strips only the outer quotes while preserving internal quotes verbatim.
            psi = new ProcessStartInfo("cmd.exe")
            {
                Arguments = $"/d /s /c \"{execCmd}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
        }
        else
        {
            psi = new ProcessStartInfo("/bin/sh")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(execCmd);
        }

        psi.Environment["MCK_WORK_DIR"] = workDir;
        return psi;
    }

    private static bool KitHasMepCapabilities(LoadedMckKit kit) =>
        kit.AllCasesList.Any(c =>
            c.Meta.RequiresList.Any(r =>
                r.Value.StartsWith("mep.", StringComparison.Ordinal)
                || r.Value.StartsWith("ext.", StringComparison.Ordinal)));

    private static bool TryProbeMepDescribeClaims(
        LoadedMckKit kit,
        TargetIdentity target,
        string workDir,
        out CapabilityClaimSet claims,
        out string error,
        CancellationToken ct)
    {
        claims = null!;
        error = "";
        var firstCase = kit.AllCasesList[0];
        using var probeHost = new MckCaseHost(kit, firstCase, target, workDir, new MckDriverLimits(), ct);
        try
        {
            using var session = probeHost.ConnectMep(target, timeoutMs: 10_000);
            var responseJson = session.Request("morphir.extension.describe", "{\"protocolVersions\":[\"0.2.0-draft.2\",\"0.2.0-draft.1\",\"0.1\"]}");
            try { session.Notify("morphir.exit", "{}"); } catch { /* ignore */ }
            session.Close(graceMs: 2_000);

            using var doc = JsonDocument.Parse(responseJson);
            if (!doc.RootElement.TryGetProperty("result", out var resultEl))
            {
                error = $"MEP describe response did not contain a 'result' object: {responseJson}";
                return false;
            }

            if (!MckVNextApi.TryProjectMepDescribe(resultEl, out var projected, out var projErr))
            {
                error = projErr;
                return false;
            }

            claims = projected;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}

/// <summary><c>morphir mck render &lt;file-or-dir&gt; [--report report.json] --output &lt;file.html&gt;</c>: offline HTML rendering.</summary>
public sealed class MckRenderCommand : Command, IMckParseErrorHandler
{
    private readonly Action<string> _stdout;
    private readonly TextWriter _stderr;
    private readonly Argument<string> _path = new("path") { Description = "Path to a .mck file or kit directory" };
    private readonly Option<string?> _report = new("--report") { Description = "Optional validated report.json to overlay onto the living specification" };
    private readonly Option<string?> _output = new("--output") { Description = "Required. Destination path for standalone offline HTML" };
    private readonly Option<string?> _vocab = new("--vocab") { Description = "Optional path to a capabilities.toml vocabulary registry" };

    public MckRenderCommand(Action<string> stdout, TextWriter stderr)
        : base("render", $"{MckCommandProvider.Experimental} Render a .mck file or kit directory (and optional report.json) to offline HTML")
    {
        _stdout = stdout;
        _stderr = stderr;
        Arguments.Add(_path);
        foreach (var opt in new Option[] { _report, _output, _vocab }) Options.Add(opt);
        SetAction(Execute);
    }

    public int HandleParseErrors(ParseResult parsed)
    {
        var message = string.Join(" ", parsed.Errors.Select(e => e.Message));
        _stderr.WriteLine($"Error: mck.usage: {message}");
        return 2;
    }

    private int Execute(ParseResult parsed)
    {
        var path = parsed.GetValue(_path);
        var reportPath = parsed.GetValue(_report);
        var outputPath = parsed.GetValue(_output);
        var vocab = parsed.GetValue(_vocab);

        if (string.IsNullOrWhiteSpace(path))
        {
            _stderr.WriteLine("Error: mck.usage: A .mck file or kit directory path is required.");
            return 2;
        }
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            _stderr.WriteLine("Error: mck.usage: --output is required.");
            return 2;
        }

        if (!MckVNextApi.TryLoadAndCheckKit(path, vocab, out var kit, out var diagnostics))
        {
            foreach (var d in diagnostics)
                _stderr.WriteLine(d.ToString());
            return 1;
        }

        if (!MckVNextApi.TryRenderToFile(kit, reportPath, outputPath, out var writtenPath, out var renderErr))
        {
            _stderr.WriteLine($"Error: mck.render_failed: {renderErr}");
            return 1;
        }

        _stdout(writtenPath);
        return 0;
    }
}
