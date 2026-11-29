// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0

// A child process for the tests of the test support library, so they start a program of the repository and no shell.
// tests/Morphir.TestSupport/build/Morphir.ProcessHelper.targets builds it once with `dotnet build`, into the obj folder
// of Morphir.TestSupport, and copies it into the folder process-helper of each test project's output. The tests start
// it with `dotnet exec`; nothing compiles it while a test runs. It has no package and writes no lock file.
//
// Modes:
//   write-both <n>                writes n times 'a' to stdout and n times 'b' to stderr, then exits 0
//   converse                      reads one line, writes "got <line>", then reads the rest and writes "rest <rest, trimmed>"
//   sleep <ms>                    sleeps <ms> milliseconds without reading stdin or writing stdout, then exits 0
//   line-then-eof-burst <n>       writes "first-line\n", waits for stdin EOF, writes n bytes of 'a' to stdout, exits 0
//   mixed-burst                   writes "greeting\nContent-Length: 9\r\n\r\n{\"ok\":1}\nTAIL" in one write, exits 0
//   flood-no-newline              repeatedly writes 'a' bytes to stdout without any newline until pipe closes
//   mck-echo-binding <template>   reads MCK_WORK_DIR/index.json, copies each case's first input -> actual/<caseId>/output.json, fills the observations template
//   send-ctrl <pid> <0|1>         Windows only: sends CTRL_C_EVENT (0) or CTRL_BREAK_EVENT (1) to the console of <pid>
//                                 and writes "sending <UTC ticks>", then "sent"; or "attach-failed <error>" and exits 2, or
//                                 "generate-failed <error>" and exits 3

#:property RestorePackagesWithLockFile=false
#:property UseAppHost=false
#:property Nullable=enable
#:property TreatWarningsAsErrors=true

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

return args switch
{
    ["write-both", var size] => WriteBoth(int.Parse(size, CultureInfo.InvariantCulture)),
    ["converse"] => Converse(),
    ["sleep", var ms] => SleepMs(int.Parse(ms, CultureInfo.InvariantCulture)),
    ["line-then-eof-burst", var size] => LineThenEofBurst(int.Parse(size, CultureInfo.InvariantCulture)),
    ["mixed-burst"] => MixedBurst(),
    ["flood-no-newline"] => FloodNoNewline(),
    ["mck-echo-binding", var templatePath] => MckEchoBinding(templatePath, null),
    ["mck-echo-binding", var templatePath, var claimsOverridePath] => MckEchoBinding(templatePath, claimsOverridePath),
    ["send-ctrl", var pid, var controlEvent] => OperatingSystem.IsWindows()
        ? ConsoleControl.Send(uint.Parse(pid, CultureInfo.InvariantCulture), uint.Parse(controlEvent, CultureInfo.InvariantCulture))
        : Fail("send-ctrl sends a Windows console control event and runs only on Windows; use kill(pid, SIGINT) elsewhere."),
    _ => Fail($"Unknown process-helper invocation: {string.Join(' ', args)}"),
};

static int WriteBoth(int size)
{
    // Both writes are large, so a caller that reads one stream to its end before the other deadlocks.
    using var stdout = Console.OpenStandardOutput();
    using var stderr = Console.OpenStandardError();
    stdout.Write(Encoding.ASCII.GetBytes(new string('a', size)));
    stdout.Flush();
    stderr.Write(Encoding.ASCII.GetBytes(new string('b', size)));
    stderr.Flush();
    return 0;
}

static int Converse()
{
    var line = Console.In.ReadLine();
    Console.Out.WriteLine("got " + line);
    Console.Out.Flush();
    var rest = Console.In.ReadToEnd();
    Console.Out.WriteLine("rest " + rest.Trim());
    Console.Out.Flush();
    return 0;
}

static int SleepMs(int ms)
{
    Thread.Sleep(Math.Max(0, ms));
    return 0;
}

static int LineThenEofBurst(int size)
{
    using var stdout = Console.OpenStandardOutput();
    stdout.Write("first-line\n"u8);
    stdout.Flush();

    using var stdin = Console.OpenStandardInput();
    stdin.CopyTo(Stream.Null);

    var chunk = Encoding.ASCII.GetBytes(new string('a', 4096));
    var remaining = size;
    while (remaining > 0)
    {
        var toWrite = Math.Min(remaining, chunk.Length);
        stdout.Write(chunk, 0, toWrite);
        remaining -= toWrite;
    }
    stdout.Flush();
    return 0;
}

static int MixedBurst()
{
    using var stdout = Console.OpenStandardOutput();
    stdout.Write("greeting\nContent-Length: 9\r\n\r\n{\"ok\":1}\nTAIL"u8);
    stdout.Flush();
    return 0;
}

static int FloodNoNewline()
{
    using var stdout = Console.OpenStandardOutput();
    var chunk = Encoding.ASCII.GetBytes(new string('a', 4096));
    try
    {
        while (true)
        {
            stdout.Write(chunk, 0, chunk.Length);
            stdout.Flush();
        }
    }
    catch (IOException)
    {
        return 0;
    }
}

static int MckEchoBinding(string templatePath, string? claimsOverridePath)
{
    var workDir = Environment.GetEnvironmentVariable("MCK_WORK_DIR");
    if (string.IsNullOrWhiteSpace(workDir))
        return Fail("MCK_WORK_DIR is not set.");

    var indexPath = Path.Combine(workDir, "index.json");
    var index = JsonNode.Parse(File.ReadAllBytes(indexPath))!.AsObject();
    var obs = JsonNode.Parse(File.ReadAllBytes(templatePath))!.AsObject();
    var prototypeRecord = obs["records"]!.AsArray()[0]!.DeepClone().AsObject();

    var records = new JsonArray();
    foreach (var item in index["cases"]!.AsArray())
    {
        var caseObj = item!.AsObject();
        var caseId = caseObj["caseId"]!.GetValue<string>();
        var inputRel = caseObj["inputs"]!.AsArray()[0]!.AsObject()["materializedPath"]!.GetValue<string>();
        var outRel = $"actual/{caseId}/output.json";
        var outFull = Path.Combine(workDir, outRel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(outFull)!);
        File.Copy(
            Path.Combine(workDir, inputRel.Replace('/', Path.DirectorySeparatorChar)),
            outFull,
            overwrite: true);

        var rec = prototypeRecord.DeepClone().AsObject();
        rec["caseId"] = caseId;
        rec["outputPath"] = outRel;
        records.Add((JsonNode)rec);
    }

    obs["kitDigest"] = index["kitDigest"]!.DeepClone();
    obs["claims"] = claimsOverridePath is not null
        ? JsonNode.Parse(File.ReadAllBytes(claimsOverridePath))!
        : index["claims"]!.DeepClone();
    obs["records"] = records;
    File.WriteAllText(Path.Combine(workDir, "observations.json"), obs.ToJsonString(), new UTF8Encoding(false));
    return 0;
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 64;
}

/// <summary>
/// A console control event reaches every process attached to a console, so the test process cannot send one to a
/// child without receiving it too. This helper runs with a console of its own, leaves it, attaches to the console of
/// the target, ignores Ctrl+C itself, and generates the event for every process on that console. A Ctrl+Break also
/// ends the helper, so the time is written just before the event.
/// </summary>
static class ConsoleControl
{
    const int AttachFailed = 2;
    const int GenerateFailed = 3;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool FreeConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AttachConsole(uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GenerateConsoleCtrlEvent(uint controlEvent, uint processGroupId);

    public static int Send(uint pid, uint controlEvent)
    {
        // Open stdout before the console changes: it is the caller's pipe, which stays valid after FreeConsole.
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        FreeConsole();
        if (!AttachConsole(pid))
        {
            output.WriteLine("attach-failed " + Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture));
            return AttachFailed;
        }

        SetConsoleCtrlHandler(IntPtr.Zero, true);
        output.WriteLine("sending " + DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
        if (!GenerateConsoleCtrlEvent(controlEvent, 0))
        {
            output.WriteLine("generate-failed " + Marshal.GetLastPInvokeError().ToString(CultureInfo.InvariantCulture));
            return GenerateFailed;
        }

        output.WriteLine("sent");
        FreeConsole();
        return 0;
    }
}
