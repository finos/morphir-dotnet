// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Morphir.Conformance.MckVNext;
using Morphir.Mck;
using Morphir.TestSupport;
using Morphir.TestSupport.Fixtures;

namespace Morphir.Mck.Tests;

[Category("PlatformSpecific")]
public sealed class MckVNextCommandTests
{
    private static readonly string Dotnet = ResolveDotnet();

    private static string ResolveDotnet()
    {
        if (Environment.ProcessPath is { } path && Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return path;

        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { } hostPath && File.Exists(hostPath))
            return hostPath;

        var exeName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, exeName);
            if (File.Exists(candidate))
                return candidate;
        }

        return "dotnet";
    }

    private static readonly string MckDll = Path.Combine(AppContext.BaseDirectory, "morphir-mck.dll");

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await MckApplication.RunAsync(args, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    [Test]
    public async Task CheckCommandExitsZeroOnValidKitAndOneOnInvalidKit()
    {
        await using var sb = TestSandbox.Create("mck-vnext-check-");
        var validPath = sb.PathOf("valid.mck");
        File.WriteAllText(validPath, MckKitMother.SingleJsonValueCase());

        var ok = await RunAsync("check", validPath, "--json");
        ok.ExitCode.Should().Be(0, ok.Stderr);
        ok.Stderr.Should().BeEmpty();
        using var doc = JsonDocument.Parse(ok.Stdout);
        doc.RootElement.GetProperty("valid").GetBoolean().Should().BeTrue();
        doc.RootElement.GetProperty("cases").GetInt32().Should().Be(1);

        var invalidPath = sb.PathOf("invalid.mck");
        File.WriteAllText(invalidPath, MckKitMother.UnknownDirectiveCase());

        var bad = await RunAsync("check", invalidPath);
        bad.ExitCode.Should().Be(1);
        bad.Stderr.Should().Contain("mck.unknown_directive");
    }

    [Test]
    public async Task RunWithoutTargetExitsTwoWithoutWritingReport()
    {
        await using var sb = TestSandbox.Create("mck-vnext-usage-");
        var kitPath = sb.PathOf("suite.mck");
        var reportPath = sb.PathOf("report.json");
        File.WriteAllText(kitPath, MckKitMother.CliCompileCase("c1", "Sample", inputContent: "hello", expectPath: null, expectContent: null));

        var missingTarget = await RunAsync("run", "--kit", kitPath, "--report", reportPath);
        missingTarget.ExitCode.Should().Be(2);
        missingTarget.Stderr.Should().Contain("mck.usage");
        File.Exists(reportPath).Should().BeFalse("usage errors must write no report");

        var nonexistentExe = await RunAsync("run", "--kit", kitPath, "--target", sb.PathOf("does-not-exist"), "--report", reportPath);
        nonexistentExe.ExitCode.Should().Be(2);
        File.Exists(reportPath).Should().BeFalse();
    }

    [Test]
    public async Task PrepareVerifyAndRenderWorkEndToEnd()
    {
        await using var sb = TestSandbox.Create("mck-vnext-prep-ver-");
        var kitDir = sb.PathOf("kit");
        Directory.CreateDirectory(kitDir);
        File.WriteAllText(
            Path.Combine(kitDir, "values.mck"),
            MckKitMother.SingleJsonValueCase("values-0002", "Variable spelling", "value.json", "canonical.json", markdownHeader: "# Values Kit"));

        var claimsPath = sb.PathOf("claims.toml");
        File.WriteAllText(claimsPath, MckKitMother.ClaimsToml(MckContract.ClaimsSchemaUrl, ["ir.codec.v4.json"]));

        var workDir = sb.PathOf("work");
        var prep = await RunAsync("prepare", "--kit", kitDir, "--claims", claimsPath, "--out", workDir);
        prep.ExitCode.Should().Be(0, prep.Stderr);

        // Simulate a ~25-line native binding loop reading index.json + raw in/ and writing actual/ + observations.json
        var index = JsonNode.Parse(File.ReadAllText(Path.Combine(workDir, "index.json")))!.AsObject();
        var records = new List<JsonNode>();
        foreach (var item in index["cases"]!.AsArray())
        {
            var caseId = item!["caseId"]!.GetValue<string>();
            var inputRel = item["inputs"]![0]!["materializedPath"]!.GetValue<string>();
            var raw = File.ReadAllBytes(Path.Combine(workDir, inputRel));
            var outRel = $"actual/{caseId}/canonical.json";
            var outFull = Path.Combine(workDir, outRel);
            Directory.CreateDirectory(Path.GetDirectoryName(outFull)!);
            File.WriteAllBytes(outFull, raw);
            records.Add(MckObservationsMother.OkRecord(caseId, outRel));
        }

        var obs = MckObservationsMother.LibraryBindingDocument(
            MckContract.ObservationsSchemaUrl,
            index["kitDigest"]!.GetValue<string>(),
            "dotnet-sample",
            index["claims"]!,
            records);
        File.WriteAllText(Path.Combine(workDir, "observations.json"), obs.ToJsonString());

        var reportPath = sb.PathOf("report.json");
        var verify = await RunAsync("verify", "--kit", kitDir, "--work", workDir, "--report", reportPath);
        verify.ExitCode.Should().Be(0, verify.Stderr);
        using var repDoc = JsonDocument.Parse(File.ReadAllText(reportPath));
        repDoc.RootElement.GetProperty("qualified").GetBoolean().Should().BeTrue();

        var htmlPath = sb.PathOf("report.html");
        var render = await RunAsync("render", kitDir, "--report", reportPath, "--output", htmlPath);
        render.ExitCode.Should().Be(0, render.Stderr);
        var html = File.ReadAllText(htmlPath);
        html.Should().Contain("QUALIFIED").And.Contain("values-0002");

        // Overwrite refusal on report.json
        var refuse = await RunAsync("render", kitDir, "--report", reportPath, "--output", reportPath);
        refuse.ExitCode.Should().Be(1);
        File.ReadAllText(reportPath).Should().Contain(MckContract.ReportSchemaUrl);
    }

    [Test]
    public async Task EmbeddedJsDriverExecutesHostPrimitivesAndBlocksHostileScripts()
    {
        await using var sb = TestSandbox.Create("mck-vnext-drv-");
        var kitDir = sb.PathOf("kit");
        var driversDir = Path.Combine(kitDir, "drivers");
        Directory.CreateDirectory(driversDir);

        // 1. Legitimate driver using sandbox, kit.materializeInputs, process.spawn, observe, actual.writeText
        File.WriteAllText(Path.Combine(driversDir, "good.js"), MckObservationsMother.GoodCliUppercaseDriver());

        File.WriteAllText(
            Path.Combine(kitDir, "good.mck"),
            MckKitMother.CliCompileCase(
                "drv-good",
                "Good driver execution",
                inputPath: "hello.txt",
                inputContent: "hello",
                expectPath: "out.txt",
                expectContent: "HELLO",
                compareMode: "exact",
                driver: "drivers/good.js"));

        var workGood = sb.PathOf("work-good");
        var reportGood = sb.PathOf("report-good.json");
        var runGood = await RunAsync(
            "run", "--kit", kitDir,
            "--claim", "runtime.cli.compile-json",
            "--target", Dotnet, "--target-arg", "exec", "--target-arg", MckDll,
            "--out", workGood, "--report", reportGood);
        runGood.ExitCode.Should().Be(0, runGood.Stderr + "\n" + runGood.Stdout);

        // 2. Hostile scripts: #!expect access, sandbox escape, infinite loop
        var hostileKit = sb.PathOf("hostile-kit");
        Directory.CreateDirectory(hostileKit);
        File.WriteAllText(Path.Combine(hostileKit, "hostile.mck"), MckKitMother.HostileDriverSuite());

        var workHostile = sb.PathOf("work-hostile");
        var reportHostile = sb.PathOf("report-hostile.json");
        var runHostile = await RunAsync(
            "run", "--kit", hostileKit,
            "--claim", "runtime.cli.compile-json",
            "--target", Dotnet, "--target-arg", "exec", "--target-arg", MckDll,
            "--out", workHostile, "--report", reportHostile);
        runHostile.ExitCode.Should().Be(1);

        using var hostileRep = JsonDocument.Parse(File.ReadAllText(reportHostile));
        hostileRep.RootElement.GetProperty("qualified").GetBoolean().Should().BeFalse();
        var results = hostileRep.RootElement.GetProperty("results").EnumerateArray().ToList();
        results.Should().HaveCount(3);
        results.Should().OnlyContain(r => r.GetProperty("verdict").GetString() == "error");

        // Verify valid failing report renders with exit 0!
        var failingHtml = sb.PathOf("hostile-report.html");
        var renderFailing = await RunAsync("render", hostileKit, "--report", reportHostile, "--output", failingHtml);
        renderFailing.ExitCode.Should().Be(0, renderFailing.Stderr);
        File.ReadAllText(failingHtml).Should().Contain("NOT QUALIFIED");
    }

    [Test]
    public async Task HostileSubprocessTimeoutTerminatesProcessTree()
    {
        await using var sb = TestSandbox.Create("mck-vnext-timeout-");
        var kitPath = sb.PathOf("timeout.mck");
        File.WriteAllText(kitPath, MckKitMother.CliCompileCase("h-proc-timeout", "Runaway subprocess"));

        MckVNextApi.TryLoadAndCheckKit(kitPath, null, out var kit, out _).Should().BeTrue();
        var target = TargetIdentity.Create(TargetKind.Executable, "dotnet", Dotnet, ["exec", MckDll]);
        var limits = new MckDriverLimits(DefaultProcessTimeoutMs: 250, MaxProcessTimeoutMs: 500, ScriptTimeout: TimeSpan.FromSeconds(5));
        using var host = new MckCaseHost(kit!, kit!.AllCasesList[0], target, sb.PathOf("work"), limits, CancellationToken.None);

        // `morphir-mck bounded-generation observe` waits on stdin; without closing stdin, readLine hits timeout and kills tree!
        var engine = new JintScriptEngine();
        var record = engine.ExecuteCase(MckObservationsMother.RunawayReadLineDriver(), "timeout.js", host, CancellationToken.None);
        record.Status.Equals(ObservationStatus.Timeout).Should().BeTrue($"expected timeout, got {record.Status}: {record.ErrorMessageOrNull}");
    }

    [Test]
    public async Task RunClearsStaleActualOutputsWhenReusingOutDirectory()
    {
        await using var sb = TestSandbox.Create("mck-vnext-stale-");
        var kitDir = sb.PathOf("kit");
        Directory.CreateDirectory(kitDir);
        var mckPath = Path.Combine(kitDir, "stale.mck");
        var workDir = sb.PathOf("work");
        var reportPath = sb.PathOf("report.json");

        // First run writes expected file and passes
        File.WriteAllText(
            mckPath,
            MckKitMother.CliCompileCase(
                "stale-1",
                "Stale output isolation",
                inputContent: "ok",
                expectPath: "out.txt",
                expectContent: "ok",
                compareMode: "exact",
                inlineScript: MckObservationsMother.WriteOkOutputDriver()));

        var first = await RunAsync(
            "run", "--kit", kitDir,
            "--claim", "runtime.cli.compile-json",
            "--target", Dotnet, "--target-arg", "exec", "--target-arg", MckDll,
            "--out", workDir, "--report", reportPath);
        first.ExitCode.Should().Be(0, first.Stderr + "\n" + first.Stdout);

        // Second run reuses --out, but driver no longer writes out.txt -> MUST fail instead of grading stale file!
        File.WriteAllText(
            mckPath,
            MckKitMother.CliCompileCase(
                "stale-1",
                "Stale output isolation",
                inputContent: "ok",
                expectPath: "out.txt",
                expectContent: "ok",
                compareMode: "exact",
                inlineScript: MckObservationsMother.NoopObserveDriver()));

        var second = await RunAsync(
            "run", "--kit", kitDir,
            "--claim", "runtime.cli.compile-json",
            "--target", Dotnet, "--target-arg", "exec", "--target-arg", MckDll,
            "--out", workDir, "--report", reportPath);
        second.ExitCode.Should().Be(1, "stale outputs from previous run must be cleared");
    }

    [Test]
    public async Task SubprocessStdinWriteEnforcesDeadline()
    {
        await using var sb = TestSandbox.Create("mck-vnext-stdin-deadline-");
        var kitPath = sb.PathOf("stdin.mck");
        File.WriteAllText(kitPath, MckKitMother.CliCompileCase("stdin-timeout", "Stdin write deadline"));

        MckVNextApi.TryLoadAndCheckKit(kitPath, null, out var kit, out _).Should().BeTrue();
        var target = TargetIdentity.Create(TargetKind.Executable, "process-helper", Dotnet, ["exec", ProcessHelper.AssemblyPath, "sleep", "30000"]);
        var limits = new MckDriverLimits(DefaultProcessTimeoutMs: 250, MaxProcessTimeoutMs: 500, ScriptTimeout: TimeSpan.FromSeconds(5));
        using var host = new MckCaseHost(kit!, kit!.AllCasesList[0], target, sb.PathOf("work"), limits, CancellationToken.None);

        // Write more than the OS pipe buffer (~64 KiB on Linux / ~4-64 KiB on Windows) to a process that never reads stdin -> must hit timeout and kill process tree!
        var engine = new JintScriptEngine();
        var record = engine.ExecuteCase(MckObservationsMother.BlockedStdinWriteDriver(), "stdin-timeout.js", host, CancellationToken.None);
        record.Status.Equals(ObservationStatus.Timeout).Should().BeTrue($"expected timeout on blocked stdin write, got {record.Status}: {record.ErrorMessageOrNull}");
    }

    [Test]
    public async Task RunExecConvenienceWrapperChainsPrepareExecAndVerify()
    {
        await using var sb = TestSandbox.Create("mck-vnext-exec-");
        var kitDir = sb.PathOf("kit");
        Directory.CreateDirectory(kitDir);
        File.WriteAllText(
            Path.Combine(kitDir, "exec.mck"),
            MckKitMother.SingleJsonValueCase("exec-1", "Echo JSON", "input.json", "output.json"));

        var claimsPath = sb.PathOf("claims.toml");
        File.WriteAllText(claimsPath, MckKitMother.ClaimsToml(MckContract.ClaimsSchemaUrl, ["ir.codec.v4.json"]));

        var workDir = sb.PathOf("work");
        var reportPath = sb.PathOf("report.json");
        var templatePath = sb.PathOf("obs-template.json");
        File.WriteAllText(templatePath, MckObservationsMother.BindingTemplate(MckContract.ObservationsSchemaUrl, "helper-sample").ToJsonString());
        var execCmd = $"\"{Dotnet}\" exec \"{ProcessHelper.AssemblyPath}\" mck-echo-binding \"{templatePath}\"";

        var run = await RunAsync("run", "--kit", kitDir, "--claims", claimsPath, "--out", workDir, "--report", reportPath, "--exec", execCmd);
        run.ExitCode.Should().Be(0, run.Stderr + "\n" + run.Stdout);
        File.Exists(reportPath).Should().BeTrue();

        // --exec combined with --check-underclaims materializes unclaimed cases into index.json so bindings can probe them while preserving original claims
        var probeKitDir = sb.PathOf("probe-kit");
        Directory.CreateDirectory(probeKitDir);
        File.WriteAllText(Path.Combine(probeKitDir, "probe.mck"), MckKitMother.ExecUnderclaimProbeSuite());
        var probeWorkDir = sb.PathOf("probe-work");
        var probeReportPath = sb.PathOf("probe-report.json");
        var probeRun = await RunAsync(
            "run", "--kit", probeKitDir,
            "--claims", claimsPath,
            "--check-underclaims",
            "--out", probeWorkDir,
            "--report", probeReportPath,
            "--exec", execCmd);
        probeRun.ExitCode.Should().Be(0, probeRun.Stderr + "\n" + probeRun.Stdout);
        using (var probeRepDoc = JsonDocument.Parse(File.ReadAllText(probeReportPath)))
        {
            probeRepDoc.RootElement.GetProperty("qualified").GetBoolean().Should().BeTrue();
            var summary = probeRepDoc.RootElement.GetProperty("summary");
            summary.GetProperty("passed").GetInt32().Should().Be(1);
            summary.GetProperty("underClaims").GetInt32().Should().Be(1);
        }

        // Reusing --out with a no-op binding command must fail instead of reusing stale observations.json / actual/
        var noopCmd = $"\"{Dotnet}\" exec \"{ProcessHelper.AssemblyPath}\" sleep 0";
        var staleRun = await RunAsync("run", "--kit", kitDir, "--claims", claimsPath, "--out", workDir, "--report", reportPath, "--exec", noopCmd);
        staleRun.ExitCode.Should().Be(1, "reusing --out must clear prior observations.json and actual/");

        // Explicit --exclude-claim combined with --claims file must apply exclusions (leaving 0 selected cases -> refusal)
        var excludedRun = await RunAsync(
            "run", "--kit", kitDir,
            "--claims", claimsPath,
            "--exclude-claim", "ir.codec.v4.json.single.value",
            "--out", workDir,
            "--exec", execCmd);
        excludedRun.ExitCode.Should().Be(1, "--exclude-claim must narrow claims loaded from --claims");
        excludedRun.Stderr.Should().Contain("No cases were selected");

        // External --exec binding that emits narrower claims than requested must be rejected before grading
        var narrowedClaimsPath = sb.PathOf("narrowed-claims.json");
        File.WriteAllText(
            narrowedClaimsPath,
            MckKitMother.ClaimsJson(MckContract.ClaimsSchemaUrl, ["ir.codec.v4.json.single.value"]));
        var narrowedReportPath = sb.PathOf("narrowed-report.json");
        var narrowedExecCmd = $"\"{Dotnet}\" exec \"{ProcessHelper.AssemblyPath}\" mck-echo-binding \"{templatePath}\" \"{narrowedClaimsPath}\"";
        var narrowedRun = await RunAsync(
            "run", "--kit", kitDir,
            "--claims", claimsPath,
            "--out", sb.PathOf("narrowed-work"),
            "--report", narrowedReportPath,
            "--exec", narrowedExecCmd);
        narrowedRun.ExitCode.Should().Be(1, "external --exec binding must not silently narrow requested claims");
        narrowedRun.Stderr.Should().Contain("requested capability claims");
        File.Exists(narrowedReportPath).Should().BeFalse();

        // Cancelling --exec terminates the binding process tree promptly instead of leaving a runaway child behind
        using var cancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var slowCmd = $"\"{Dotnet}\" exec \"{ProcessHelper.AssemblyPath}\" sleep 30000";
        var cancelOut = new StringWriter();
        var cancelErr = new StringWriter();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var exit = await MckApplication.RunAsync(
                ["run", "--kit", kitDir, "--claims", claimsPath, "--out", workDir, "--exec", slowCmd],
                cancelOut,
                cancelErr,
                cancelCts.Token);
            exit.Should().NotBe(0, "cancelled --exec must not succeed");
        }
        catch (OperationCanceledException)
        {
            // Direct cancellation propagation is also valid.
        }
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "cancelled --exec must terminate its process tree promptly");
    }

    [Test]
    public void BuildExecStartInfoPreservesQuotedPathsForWindowsCmdAndUnixShell()
    {
        const string cmd = "\"C:\\Program Files\\dotnet\\dotnet.exe\" exec \"D:\\work dir\\helper.dll\" \"D:\\work dir\\template.json\"";
        const string workDir = "D:\\work dir\\out";

        var winPsi = MckRunCommand.BuildExecStartInfo(cmd, workDir, isWindows: true);
        winPsi.FileName.Should().Be("cmd.exe");
        winPsi.ArgumentList.Should().BeEmpty("Windows cmd.exe must receive raw /d /s /c Arguments rather than backslash-escaped ArgumentList entries");
        winPsi.Arguments.Should().Be($"/d /s /c \"{cmd}\"");
        winPsi.Environment["MCK_WORK_DIR"].Should().Be(workDir);

        var unixPsi = MckRunCommand.BuildExecStartInfo(cmd, workDir, isWindows: false);
        unixPsi.FileName.Should().Be("/bin/sh");
        unixPsi.ArgumentList.Should().Equal("-c", cmd);
        unixPsi.Environment["MCK_WORK_DIR"].Should().Be(workDir);
    }

    [Test]
    public async Task MaterializeInputsRejectsSymlinkEscapeInsideSandbox()
    {
        if (OperatingSystem.IsWindows())
            return;

        await using var sb = TestSandbox.Create("mck-vnext-mat-sym-");
        var kitDir = sb.PathOf("kit");
        var outsideDir = sb.PathOf("outside");
        Directory.CreateDirectory(kitDir);
        Directory.CreateDirectory(outsideDir);
        var sentinelFile = Path.Combine(outsideDir, "config.json");
        var sentinelContent = MckObservationsMother.SymlinkSentinelConfig();
        File.WriteAllText(sentinelFile, sentinelContent);

        File.WriteAllText(
            Path.Combine(kitDir, "sym.mck"),
            MckKitMother.CliCompileCase(
                "sym-1",
                "Materialize into symlinked subdir",
                inputPath: "linked/config.json",
                inputContent: MckObservationsMother.SymlinkReplacementConfig(),
                expectPath: "ok.txt",
                expectContent: "ok"));

        MckVNextApi.TryLoadAndCheckKit(kitDir, null, out var kit, out _).Should().BeTrue();
        var target = TargetIdentity.Create(TargetKind.Executable, "dummy", Dotnet, []);
        using var host = new MckCaseHost(kit!, kit!.AllCasesList[0], target, sb.PathOf("work"), new MckDriverLimits(), CancellationToken.None);
        var sandbox = host.CreateSandbox();
        var destDir = Path.Combine(sandbox.Root, "proj");
        Directory.CreateDirectory(destDir);
        Directory.CreateSymbolicLink(Path.Combine(destDir, "linked"), outsideDir);

        Action act = () => host.MaterializeInputs(destDir);
        act.Should().Throw<MckSandboxRefusedException>();
        File.ReadAllText(sentinelFile).Should().Be(sentinelContent);
    }

    [Test]
    public void ManagedProcessWaitExitDrainsRemainingStdoutAndClosesStdinAfterStreamingRead()
    {
        var psi = ProcessHelper.LineThenEofBurst(262_144);
        using var proc = new ManagedProcess(psi, timeoutMs: 10_000, maxStderrBytes: 65_536, CancellationToken.None);
        var first = proc.ReadLine(5_000);
        first.Should().Be("first-line");

        var result = proc.WaitExit(10_000);
        result.ExitCode.Should().Be(0);
        result.TimedOut.Should().BeFalse();
        result.Stdout.Length.Should().Be(262_144);
    }

    [Test]
    public void ManagedProcessSharesSingleStdoutBufferAcrossReadLineReadFrameAndReadBytes()
    {
        var psi = ProcessHelper.MixedBurst();
        using var proc = new ManagedProcess(psi, timeoutMs: 10_000, maxStderrBytes: 65_536, CancellationToken.None);
        proc.ReadLine(5_000).Should().Be("greeting");

        var frame = proc.ReadFrame(5_000);
        frame.Should().NotBeNull();
        System.Text.Encoding.UTF8.GetString(frame!).Should().Be("{\"ok\":1}\n");

        var tail = proc.ReadBytes(16);
        System.Text.Encoding.UTF8.GetString(tail).Should().Be("TAIL");

        var exit = proc.WaitExit(5_000);
        exit.ExitCode.Should().Be(0);
    }

    [Test]
    public async Task ConnectMepRejectsLibraryBindingTargetExhaustively()
    {
        await using var sb = TestSandbox.Create("mck-vnext-mep-kind-");
        var kitDir = sb.PathOf("kit");
        Directory.CreateDirectory(kitDir);
        File.WriteAllText(Path.Combine(kitDir, "one.mck"), MckKitMother.MepLifecycleCase("mep-kind-1", "Reject library binding in ConnectMep"));

        MckVNextApi.TryLoadAndCheckKit(kitDir, null, out var kit, out _).Should().BeTrue();
        var libTarget = TargetIdentity.Create(TargetKind.LibraryBinding, "lib", null, []);
        using var host = new MckCaseHost(kit!, kit!.AllCasesList[0], libTarget, sb.PathOf("work"), new MckDriverLimits(), CancellationToken.None);

        Action act = () => host.ConnectMep(libTarget, 1_000);
        act.Should().Throw<InvalidOperationException>().WithMessage("*library-binding*");

        // WASM MEP sessions must honor the bound script deadline token even if the caller token is not cancelled
        using var expiredDeadline = new CancellationTokenSource();
        expiredDeadline.Cancel();
        host.BindScriptDeadline(expiredDeadline.Token);
        var wasmTarget = TargetIdentity.Create(TargetKind.WasmModule, "guest", sb.PathOf("guest.wasm"), []);
        Action wasmAct = () => host.ConnectMep(wasmTarget, 60_000);
        wasmAct.Should().Throw<MckDriverTimeoutException>().WithMessage("*script deadline*");
    }

    [Test]
    public void ManagedProcessReadLineBoundsLineLengthAndKillsRunawayTarget()
    {
        var psi = ProcessHelper.FloodNoNewline();
        using var proc = new ManagedProcess(psi, timeoutMs: 10_000, maxStderrBytes: 65_536, CancellationToken.None, maxLineBytes: 1024);
        Action act = () => proc.ReadLine(10_000);
        act.Should().Throw<MckDriverTimeoutException>().WithMessage("*maximum line length*");
    }

    [Test]
    public void ManagedProcessRejectsNegativeAndCapsOversizedTimeoutOverrides()
    {
        var psi = ProcessHelper.Sleep(30_000);
        using var proc = new ManagedProcess(psi, timeoutMs: 250, maxStderrBytes: 65_536, CancellationToken.None);

        // Negative / zero timeout overrides must be rejected rather than disabling CancelAfter (-1 = Timeout.Infinite)
        Action negLine = () => proc.ReadLine(-1);
        negLine.Should().Throw<MckSandboxRefusedException>();

        Action zeroFrame = () => proc.ReadFrame(0);
        zeroFrame.Should().Throw<MckSandboxRefusedException>();

        Action negWait = () => proc.WaitExit(-1);
        negWait.Should().Throw<MckSandboxRefusedException>();

        // Oversized timeout override must be capped to the process's configured timeoutMs (250ms)
        Action cappedRead = () => proc.ReadLine(60_000);
        cappedRead.Should().Throw<MckDriverTimeoutException>().WithMessage("*250 ms*");
    }

    [Test]
    public void CaseIdAndMckCaseEnforcePortableBoundaryInvariants()
    {
        CaseId.TryParse("C:", out _, out _).Should().BeFalse();
        CaseId.TryParse("C:foo", out _, out _).Should().BeFalse();
        CaseId.TryParse("../escape", out _, out _).Should().BeFalse();
        CaseId.TryParse(".", out _, out _).Should().BeFalse();
        CaseId.TryParse("nested/id", out _, out _).Should().BeFalse();
        CaseId.TryParse("NUL", out _, out _).Should().BeFalse();
        CaseId.TryParse("con", out _, out _).Should().BeFalse();
        CaseId.TryParse("COM1.txt", out _, out _).Should().BeFalse();
        CaseId.TryParse("lpt9.json", out _, out _).Should().BeFalse();
        CaseId.TryParse("COM\u00B9", out _, out _).Should().BeFalse();

        CaseId.TryParse("values-0002", out var valid, out var err).Should().BeTrue();
        err.Should().BeNull();
        valid!.Value.Should().Be("values-0002");

        typeof(MckCase).GetConstructors().Should().BeEmpty("MckCase must only be constructed through the validated kit parser");
    }

    [Test]
    public async Task HostileCyclicAndOversizedPayloadsRejectedByDriverHost()
    {
        await using var sb = TestSandbox.Create("mck-vnext-cycle-");
        var kitPath = sb.PathOf("cycle.mck");
        File.WriteAllText(kitPath, MckKitMother.CliCompileCase("cycle-1", "Cyclic observe payload"));

        MckVNextApi.TryLoadAndCheckKit(kitPath, null, out var kit, out _).Should().BeTrue();
        var target = TargetIdentity.Create(TargetKind.Executable, "dummy", Dotnet, []);
        var engine = new JintScriptEngine();

        using (var hostCycle = new MckCaseHost(kit!, kit!.AllCasesList[0], target, sb.PathOf("work-cycle"), new MckDriverLimits(), CancellationToken.None))
        {
            var rec = engine.ExecuteCase(MckObservationsMother.CyclicObserveDriver(), "cycle.js", hostCycle, CancellationToken.None);
            rec.Status.Equals(ObservationStatus.SandboxRefused).Should().BeTrue($"cyclic object must be refused, got {rec.Status}: {rec.ErrorMessageOrNull}");
            rec.ErrorMessageOrNull.Should().Contain("cyclic");
        }

        using (var hostDag = new MckCaseHost(kit!, kit!.AllCasesList[0], target, sb.PathOf("work-dag"), new MckDriverLimits(), CancellationToken.None))
        {
            var rec = engine.ExecuteCase(MckObservationsMother.ExponentialDagObserveDriver(), "dag.js", hostDag, CancellationToken.None);
            rec.Status.Equals(ObservationStatus.SandboxRefused).Should().BeTrue($"exponential DAG must hit serialization budget, got {rec.Status}: {rec.ErrorMessageOrNull}");
        }

        using (var hostSparse = new MckCaseHost(kit!, kit!.AllCasesList[0], target, sb.PathOf("work-sparse"), new MckDriverLimits(), CancellationToken.None))
        {
            var rec = engine.ExecuteCase(MckObservationsMother.OversizedSparseWriteBytesDriver(), "sparse.js", hostSparse, CancellationToken.None);
            rec.Status.Equals(ObservationStatus.SandboxRefused).Should().BeTrue($"oversized sparse byte array must be refused before allocation, got {rec.Status}: {rec.ErrorMessageOrNull}");
        }

        using (var hostArgs = new MckCaseHost(kit!, kit!.AllCasesList[0], target, sb.PathOf("work-args"), new MckDriverLimits(), CancellationToken.None))
        {
            var rec = engine.ExecuteCase(MckObservationsMother.OversizedSpawnArgsDriver(), "args.js", hostArgs, CancellationToken.None);
            rec.Status.Equals(ObservationStatus.SandboxRefused).Should().BeTrue($"oversized process arg array must be refused before allocation, got {rec.Status}: {rec.ErrorMessageOrNull}");
        }

        // Repeated large ctx.observe payloads must hit the cumulative observation storage bound cleanly
        var smallObsLimits = new MckDriverLimits(MaxObservationBytes: 512 * 1024);
        using (var hostObs = new MckCaseHost(kit!, kit!.AllCasesList[0], target, sb.PathOf("work-obs"), smallObsLimits, CancellationToken.None))
        {
            var rec = engine.ExecuteCase(MckObservationsMother.RepeatedLargeObserveDriver(), "repeat-obs.js", hostObs, CancellationToken.None);
            rec.Status.Equals(ObservationStatus.Timeout).Should().BeTrue($"repeated large observations must hit cumulative budget, got {rec.Status}: {rec.ErrorMessageOrNull}");
            rec.ErrorMessageOrNull.Should().Contain("Cumulative observation storage");
            hostObs.ObservationBytes.Should().BeLessThanOrEqualTo(smallObsLimits.MaxObservationBytes);
        }

        // JSON-escaped observation names (e.g. '<' -> '\u003C') must be budgeted by encoded JSON byte size, not raw UTF-8 length
        var escapedObsLimits = new MckDriverLimits(MaxObservationBytes: 256 * 1024);
        using (var hostEscaped = new MckCaseHost(kit!, kit!.AllCasesList[0], target, sb.PathOf("work-escaped"), escapedObsLimits, CancellationToken.None))
        {
            var rec = engine.ExecuteCase(MckObservationsMother.EscapedLargeNameObserveDriver(), "escaped-obs.js", hostEscaped, CancellationToken.None);
            rec.Status.Equals(ObservationStatus.Timeout).Should().BeTrue($"escaped observation name exceeding JSON byte budget must be refused, got {rec.Status}: {rec.ErrorMessageOrNull}");
            rec.ErrorMessageOrNull.Should().Contain("Cumulative observation storage");
        }

        // Quote-heavy structured payloads expand when written as JSON-escaped payloadJson strings and must be budgeted as such
        var quoteHeavyLimits = new MckDriverLimits(MaxObservationBytes: 128 * 1024);
        using (var hostQuoteHeavy = new MckCaseHost(kit!, kit!.AllCasesList[0], target, sb.PathOf("work-quote-heavy"), quoteHeavyLimits, CancellationToken.None))
        {
            var rec = engine.ExecuteCase(MckObservationsMother.QuoteHeavyObserveDriver(), "quote-heavy.js", hostQuoteHeavy, CancellationToken.None);
            rec.Status.Equals(ObservationStatus.Timeout).Should().BeTrue($"quote-heavy payloadJson exceeding JSON byte budget must be refused, got {rec.Status}: {rec.ErrorMessageOrNull}");
            rec.ErrorMessageOrNull.Should().Contain("Cumulative observation storage");
        }

        // Huge exception messages with JSON-escaped characters must be truncated to a bounded encoded size and accounted in ObservationBytes
        using (var hostHugeErr = new MckCaseHost(kit!, kit!.AllCasesList[0], target, sb.PathOf("work-huge-err"), new MckDriverLimits(), CancellationToken.None))
        {
            var rec = engine.ExecuteCase(MckObservationsMother.HugeEscapedErrorDriver(), "huge-err.js", hostHugeErr, CancellationToken.None);
            rec.Status.Equals(ObservationStatus.Error).Should().BeTrue();
            rec.ErrorMessageOrNull.Should().NotBeNull();
            rec.ErrorMessageOrNull!.Should().EndWith("... (truncated)");
            hostHugeErr.ObservationBytes.Should().BeGreaterThan(0).And.BeLessThanOrEqualTo(16 * 1024);
        }

        // Oversized sparse files in a sandbox must be refused before allocation in both ReadBytes and TreeDigest
        var sparseSandbox = new ConfinedSandbox(sb.PathOf("bounded-sb"), maxFileReadBytes: 1024, maxTreeDigestBytes: 2048);
        Directory.CreateDirectory(sparseSandbox.Root);
        var oversizedPath = Path.Combine(sparseSandbox.Root, "huge.bin");
        MckSparseFileMother.WriteSparseOutput(oversizedPath, 4096);

        Action readOversized = () => sparseSandbox.ReadBytes("huge.bin");
        readOversized.Should().Throw<MckSandboxRefusedException>().WithMessage("*maximum read limit*");

        Action digestOversized = () => sparseSandbox.TreeDigest(".");
        digestOversized.Should().Throw<MckSandboxRefusedException>().WithMessage("*maximum limit*");
    }

    [Test]
    public async Task RunRejectsKitModifiedDuringExecutionBeforeVerifying()
    {
        await using var sb = TestSandbox.Create("mck-vnext-tamper-");
        var kitDir = sb.PathOf("kit");
        var assetsDir = Path.Combine(kitDir, "assets");
        Directory.CreateDirectory(assetsDir);

        var expectedAssetPath = Path.Combine(assetsDir, "expected.txt");
        File.WriteAllText(expectedAssetPath, MckObservationsMother.ReferencedExpectAssetOriginal());

        File.WriteAllText(
            Path.Combine(kitDir, "tamper.mck"),
            MckObservationsMother.ReferencedExpectTamperKit("tamper-1", "assets/expected.txt"));

        var workDir = sb.PathOf("work");
        var reportPath = sb.PathOf("report.json");
        var stdout = new System.Text.StringBuilder();
        var stderr = new StringWriter();
        var tamperingEngine = new FixtureTamperingEngine(expectedAssetPath, MckObservationsMother.ReferencedExpectAssetTampered());
        var runCmd = new MckRunCommand(line => stdout.AppendLine(line), stderr, tamperingEngine);
        var root = new System.CommandLine.RootCommand { runCmd };

        var exitCode = await root.Parse(
        [
            "run",
            "--kit", kitDir,
            "--claim", "runtime.cli.compile-json",
            "--target", Dotnet,
            "--out", workDir,
            "--report", reportPath,
        ]).InvokeAsync();

        exitCode.Should().Be(1, "modifying a referenced kit fixture during execution must fail verification");
        stderr.ToString().Should().Contain("Kit digest changed during execution");
        File.Exists(reportPath).Should().BeFalse("no qualified report should be written when the kit changes mid-run");
    }

    private static class MckObservationRecordMother
    {
        public static ObservationRecord OkOutput(string caseId, string outputPath) =>
            ObservationRecord.Create(
                caseId,
                ObservationStatus.Ok,
                outputPath: outputPath,
                outputDir: null,
                diagnostics: [],
                events: [],
                errorMessage: null);
    }

    private sealed class FixtureTamperingEngine(string fixturePath, string replacementText) : IMckScriptEngine
    {
        public ObservationRecord ExecuteCase(string scriptSource, string scriptName, MckCaseHost host, CancellationToken ct)
        {
            File.WriteAllText(fixturePath, replacementText);
            host.WriteActualText("out.txt", replacementText);
            return MckObservationRecordMother.OkOutput(host.Case.Id.Value, $"actual/{host.Case.Id.Value}/out.txt");
        }
    }

    [Test]
    public async Task HelpListsAllVNextSubcommands()
    {
        var help = await RunAsync("--help");
        help.ExitCode.Should().Be(0);
        (help.Stdout + help.Stderr)
            .Should().Contain("check")
            .And.Contain("prepare")
            .And.Contain("verify")
            .And.Contain("run")
            .And.Contain("render")
            .And.Contain("wasm-host")
            .And.Contain("bounded-generation");
    }
}
