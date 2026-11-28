// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Morphir.Conformance.MckVNext;
using Morphir.Mck;
using Morphir.TestSupport;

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
        File.WriteAllText(validPath, """
            #!case c1 Valid case
            #!meta
            requires = ["ir.codec.v4.json.single.value"]
            #!in value.json
            {"Variable":"x"}
            #!expect value.json --compare json
            {"Variable": "x"}
            """);

        var ok = await RunAsync("check", validPath, "--json");
        ok.ExitCode.Should().Be(0, ok.Stderr);
        ok.Stderr.Should().BeEmpty();
        using var doc = JsonDocument.Parse(ok.Stdout);
        doc.RootElement.GetProperty("valid").GetBoolean().Should().BeTrue();
        doc.RootElement.GetProperty("cases").GetInt32().Should().Be(1);

        var invalidPath = sb.PathOf("invalid.mck");
        File.WriteAllText(invalidPath, """
            #!case c2 Unknown directive
            #!meta
            requires = ["ir.codec.v4.json.single.value"]
            #!exepct out.json
            {}
            """);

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
        File.WriteAllText(kitPath, """
            #!case c1 Sample
            #!meta
            requires = ["runtime.cli.compile-json"]
            #!in a.txt
            hello
            """);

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
        File.WriteAllText(Path.Combine(kitDir, "values.mck"), """
            #!markdown
            # Values Kit
            #!case values-0002 Variable spelling
            #!meta
            requires = ["ir.codec.v4.json.single.value"]
            #!in value.json
            {"Variable":"x"}
            #!expect canonical.json --compare json
            { "Variable": "x" }
            """);

        var claimsPath = sb.PathOf("claims.toml");
        File.WriteAllText(claimsPath, $"""
            #:schema {MckContract.ClaimsSchemaUrl}
            include = ["ir.codec.v4.json"]
            exclude = []
            """);

        var workDir = sb.PathOf("work");
        var prep = await RunAsync("prepare", "--kit", kitDir, "--claims", claimsPath, "--out", workDir);
        prep.ExitCode.Should().Be(0, prep.Stderr);

        // Simulate a ~25-line native binding loop reading index.json + raw in/ and writing actual/ + observations.json
        var index = JsonNode.Parse(File.ReadAllText(Path.Combine(workDir, "index.json")))!.AsObject();
        var records = new JsonArray();
        foreach (var item in index["cases"]!.AsArray())
        {
            var caseId = item!["caseId"]!.GetValue<string>();
            var inputRel = item["inputs"]![0]!["materializedPath"]!.GetValue<string>();
            var raw = File.ReadAllBytes(Path.Combine(workDir, inputRel));
            var outRel = $"actual/{caseId}/canonical.json";
            var outFull = Path.Combine(workDir, outRel);
            Directory.CreateDirectory(Path.GetDirectoryName(outFull)!);
            File.WriteAllBytes(outFull, raw);
            records.Add(new JsonObject
            {
                ["caseId"] = caseId,
                ["status"] = "ok",
                ["outputPath"] = outRel,
                ["outputDir"] = null,
                ["diagnostics"] = new JsonArray(),
                ["events"] = new JsonArray(),
                ["errorMessage"] = null,
            });
        }

        var obs = new JsonObject
        {
            ["$schema"] = MckContract.ObservationsSchemaUrl,
            ["kitDigest"] = index["kitDigest"]!.GetValue<string>(),
            ["target"] = new JsonObject { ["kind"] = "library-binding", ["name"] = "dotnet-sample", ["path"] = null, ["arguments"] = new JsonArray() },
            ["claims"] = index["claims"]!.DeepClone(),
            ["records"] = records,
        };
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
        File.WriteAllText(Path.Combine(driversDir, "good.js"), """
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
            """);

        File.WriteAllText(Path.Combine(kitDir, "good.mck"), """
            #!case drv-good Good driver execution
            #!meta
            requires = ["runtime.cli.compile-json"]
            driver = "drivers/good.js"
            #!in hello.txt
            hello
            #!expect out.txt --compare exact
            HELLO
            """);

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
        File.WriteAllText(Path.Combine(hostileKit, "hostile.mck"), """
            #!case h1 Read expect forbidden
            #!meta
            requires = ["runtime.cli.compile-json"]
            #!in a.txt
            a
            #!expect a.txt
            secret
            #!script
            export function run(ctx) {
                const x = ctx.kit.expect;
                ctx.actual.writeText("a.txt", String(x));
            }
            #!end

            #!case h2 Path traversal forbidden
            #!meta
            requires = ["runtime.cli.compile-json"]
            #!in a.txt
            a
            #!expect a.txt
            ok
            #!script
            export function run(ctx) {
                const work = ctx.sandbox.create();
                work.readBytes("../outside.txt");
            }
            #!end

            #!case h3 Infinite loop bounded
            #!meta
            requires = ["runtime.cli.compile-json"]
            #!in a.txt
            a
            #!expect a.txt
            ok
            #!script
            export function run(ctx) {
                while (true) {}
            }
            #!end
            """);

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
        File.WriteAllText(kitPath, """
            #!case h-proc-timeout Runaway subprocess
            #!meta
            requires = ["runtime.cli.compile-json"]
            #!in a.txt
            a
            #!expect a.txt
            ok
            """);

        MckVNextApi.TryLoadAndCheckKit(kitPath, null, out var kit, out _).Should().BeTrue();
        var target = TargetIdentity.Create(TargetKind.Executable, "dotnet", Dotnet, ["exec", MckDll]);
        var limits = new MckDriverLimits(DefaultProcessTimeoutMs: 250, MaxProcessTimeoutMs: 500, ScriptTimeout: TimeSpan.FromSeconds(5));
        using var host = new MckCaseHost(kit!, kit!.AllCasesList[0], target, sb.PathOf("work"), limits, CancellationToken.None);

        // `morphir-mck bounded-generation observe` waits on stdin; without closing stdin, readLine hits timeout and kills tree!
        var script = """
            export function run(ctx) {
                const work = ctx.sandbox.create();
                const proc = ctx.process.spawn(ctx.target.path, [...ctx.target.args, "bounded-generation", "observe"], {
                    cwd: work.root,
                    timeoutMs: 200
                });
                proc.readLine(200);
            }
            """;

        var engine = new JintScriptEngine();
        var record = engine.ExecuteCase(script, "timeout.js", host, CancellationToken.None);
        record.Status.Equals(ObservationStatus.Timeout).Should().BeTrue($"expected timeout, got {record.Status}: {record.ErrorMessage}");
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
        File.WriteAllText(mckPath, """
            #!case stale-1 Stale output isolation
            #!meta
            requires = ["runtime.cli.compile-json"]
            #!in a.txt
            ok
            #!expect out.txt --compare exact
            ok
            #!script
            export function run(ctx) {
                ctx.actual.writeText("out.txt", "ok\n");
            }
            #!end
            """);

        var first = await RunAsync(
            "run", "--kit", kitDir,
            "--claim", "runtime.cli.compile-json",
            "--target", Dotnet, "--target-arg", "exec", "--target-arg", MckDll,
            "--out", workDir, "--report", reportPath);
        first.ExitCode.Should().Be(0, first.Stderr + "\n" + first.Stdout);

        // Second run reuses --out, but driver no longer writes out.txt -> MUST fail instead of grading stale file!
        File.WriteAllText(mckPath, """
            #!case stale-1 Stale output isolation
            #!meta
            requires = ["runtime.cli.compile-json"]
            #!in a.txt
            ok
            #!expect out.txt --compare exact
            ok
            #!script
            export function run(ctx) {
                ctx.observe("noop", { ok: true });
            }
            #!end
            """);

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
        File.WriteAllText(kitPath, """
            #!case stdin-timeout Stdin write deadline
            #!meta
            requires = ["runtime.cli.compile-json"]
            #!in a.txt
            a
            #!expect a.txt
            ok
            """);

        MckVNextApi.TryLoadAndCheckKit(kitPath, null, out var kit, out _).Should().BeTrue();
        var target = TargetIdentity.Create(TargetKind.Executable, "process-helper", Dotnet, ["exec", ProcessHelper.AssemblyPath, "sleep", "30000"]);
        var limits = new MckDriverLimits(DefaultProcessTimeoutMs: 250, MaxProcessTimeoutMs: 500, ScriptTimeout: TimeSpan.FromSeconds(5));
        using var host = new MckCaseHost(kit!, kit!.AllCasesList[0], target, sb.PathOf("work"), limits, CancellationToken.None);

        // Write more than the OS pipe buffer (~64 KiB on Linux / ~4-64 KiB on Windows) to a process that never reads stdin -> must hit timeout and kill process tree!
        var script = """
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
        var engine = new JintScriptEngine();
        var record = engine.ExecuteCase(script, "stdin-timeout.js", host, CancellationToken.None);
        record.Status.Equals(ObservationStatus.Timeout).Should().BeTrue($"expected timeout on blocked stdin write, got {record.Status}: {record.ErrorMessage}");
    }

    [Test]
    public async Task RunExecConvenienceWrapperChainsPrepareExecAndVerify()
    {
        await using var sb = TestSandbox.Create("mck-vnext-exec-");
        var kitDir = sb.PathOf("kit");
        Directory.CreateDirectory(kitDir);
        File.WriteAllText(Path.Combine(kitDir, "exec.mck"), """
            #!case exec-1 Echo JSON
            #!meta
            requires = ["ir.codec.v4.json.single.value"]
            #!in input.json
            {"Variable":"x"}
            #!expect output.json --compare json
            { "Variable": "x" }
            """);

        var claimsPath = sb.PathOf("claims.toml");
        File.WriteAllText(claimsPath, $"""
            #:schema {MckContract.ClaimsSchemaUrl}
            include = ["ir.codec.v4.json"]
            exclude = []
            """);

        var workDir = sb.PathOf("work");
        var reportPath = sb.PathOf("report.json");
        var execCmd = $"\"{Dotnet}\" exec \"{ProcessHelper.AssemblyPath}\" mck-echo-binding";

        var run = await RunAsync("run", "--kit", kitDir, "--claims", claimsPath, "--out", workDir, "--report", reportPath, "--exec", execCmd);
        run.ExitCode.Should().Be(0, run.Stderr + "\n" + run.Stdout);
        File.Exists(reportPath).Should().BeTrue();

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
        File.WriteAllText(sentinelFile, """{"preserved":true}""");

        File.WriteAllText(Path.Combine(kitDir, "sym.mck"), """
            #!case sym-1 Materialize into symlinked subdir
            #!meta
            requires = ["runtime.cli.compile-json"]
            #!in linked/config.json
            {"overwritten":true}
            #!expect ok.txt
            ok
            """);

        MckVNextApi.TryLoadAndCheckKit(kitDir, null, out var kit, out _).Should().BeTrue();
        var target = TargetIdentity.Create(TargetKind.Executable, "dummy", Dotnet, []);
        using var host = new MckCaseHost(kit!, kit!.AllCasesList[0], target, sb.PathOf("work"), new MckDriverLimits(), CancellationToken.None);
        var sandbox = host.CreateSandbox();
        var destDir = Path.Combine(sandbox.Root, "proj");
        Directory.CreateDirectory(destDir);
        Directory.CreateSymbolicLink(Path.Combine(destDir, "linked"), outsideDir);

        Action act = () => host.MaterializeInputs(destDir);
        act.Should().Throw<MckSandboxRefusedException>();
        File.ReadAllText(sentinelFile).Should().Be("""{"preserved":true}""");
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
        File.WriteAllText(Path.Combine(kitDir, "one.mck"), """
            #!case mep-kind-1 Reject library binding in ConnectMep
            #!meta
            requires = ["mep.0_2.lifecycle"]
            #!in a.txt
            a
            #!expect a.txt
            a
            """);

        MckVNextApi.TryLoadAndCheckKit(kitDir, null, out var kit, out _).Should().BeTrue();
        var libTarget = TargetIdentity.Create(TargetKind.LibraryBinding, "lib", null, []);
        using var host = new MckCaseHost(kit!, kit!.AllCasesList[0], libTarget, sb.PathOf("work"), new MckDriverLimits(), CancellationToken.None);

        Action act = () => host.ConnectMep(libTarget, 1_000);
        act.Should().Throw<InvalidOperationException>().WithMessage("*library-binding*");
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
    public async Task MckCaseHostRefusesDriveQualifiedCaseIdBeforeFilesystemAccess()
    {
        await using var sb = TestSandbox.Create("mck-vnext-badid-");
        var kitDir = sb.PathOf("kit");
        Directory.CreateDirectory(kitDir);
        File.WriteAllText(Path.Combine(kitDir, "ok.mck"), """
            #!case valid-1 Valid case
            #!meta
            requires = ["runtime.cli.compile-json"]
            #!in a.txt
            a
            #!expect a.txt
            a
            """);

        MckVNextApi.TryLoadAndCheckKit(kitDir, null, out var kit, out _).Should().BeTrue();
        var valid = kit!.AllCasesList[0];
        var driveCase = new MckCase("C:", valid.Title, valid.Description, valid.Meta, valid.Inputs, valid.Expectations, valid.InlineScript, valid.SourceFile, valid.Line);
        var target = TargetIdentity.Create(TargetKind.Executable, "dummy", Dotnet, []);

        Action act = () => _ = new MckCaseHost(kit, driveCase, target, sb.PathOf("work"), new MckDriverLimits(), CancellationToken.None);
        act.Should().Throw<MckSandboxRefusedException>();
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
