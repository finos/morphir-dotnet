// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Morphir.Conformance.MckVNext;
using Morphir.Extensions.Wasm;
using Morphir.Mep;

namespace Morphir.Mck;

/// <summary>Thrown when a driver script violates sandbox confinement or attempts to access forbidden data.</summary>
public sealed class MckSandboxRefusedException(string message) : Exception(message);

/// <summary>Thrown when a driver script or target subprocess exceeds its execution deadline or resource bound.</summary>
public sealed class MckDriverTimeoutException(string message) : Exception(message);

/// <summary>Bounds applied to one driver execution.</summary>
public sealed record MckDriverLimits(
    int MaxStatements = 100_000,
    TimeSpan? ScriptTimeout = null,
    long MaxMemoryBytes = 32 * 1024 * 1024,
    int MaxRecursionDepth = 64,
    int DefaultProcessTimeoutMs = 30_000,
    int MaxProcessTimeoutMs = 120_000,
    int DefaultMaxStderrBytes = 1024 * 1024,
    int MaxObservedEvents = 1_024,
    int MaxObservedDiagnostics = 1_024,
    int MaxObservationBytes = 4 * 1024 * 1024)
{
    public TimeSpan EffectiveScriptTimeout => ScriptTimeout ?? TimeSpan.FromSeconds(60);
}

/// <summary>Engine-neutral runtime host providing the six bounded MCK vNext primitives for one case execution.</summary>
public sealed class MckCaseHost : IDisposable
{
    private readonly LoadedMckKit _kit;
    private readonly MckCase _case;
    private readonly string _workDir;
    private readonly string _actualCaseRoot;
    private readonly string _sandboxContainerRoot;
    private readonly MckDriverLimits _limits;
    private readonly CancellationToken _ct;
    private CancellationToken _scriptDeadlineCt;
    private readonly List<string> _sandboxRoots = [];
    private readonly List<ManagedProcess> _spawnedProcesses = [];
    private readonly List<IDisposable> _mepSessions = [];
    private readonly List<ObservedEvent> _events = [];
    private readonly List<ObservedDiagnostic> _diagnostics = [];
    private readonly List<string> _writtenActualRelativePaths = [];
    private long _observationBytes;
    private int _sandboxCounter;

    internal long ObservationBytes => _observationBytes;

    public MckCaseHost(
        LoadedMckKit kit,
        MckCase mckCase,
        TargetIdentity target,
        string workDir,
        MckDriverLimits limits,
        CancellationToken ct)
    {
        _kit = kit;
        _case = mckCase;
        Target = target;
        _workDir = Path.GetFullPath(workDir);
        var caseId = mckCase.Id.Value;
        if (!MckVNextApi.IsSafeCaseId(caseId))
            throw new MckSandboxRefusedException($"Case ID '{caseId}' is not a safe portable directory name.");

        var actualRoot = Path.GetFullPath(Path.Combine(_workDir, "actual"));
        _actualCaseRoot = Path.GetFullPath(Path.Combine(actualRoot, caseId));
        var pathCmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!IsConfined(actualRoot, _actualCaseRoot) || string.Equals(_actualCaseRoot, actualRoot, pathCmp))
            throw new MckSandboxRefusedException($"Case ID '{caseId}' escapes actual/ directory.");
        CheckNoSymlinkEscape(actualRoot, _actualCaseRoot, "MckCaseHost");
        if (Directory.Exists(_actualCaseRoot))
            Directory.Delete(_actualCaseRoot, recursive: true);

        var sandboxRootBase = Path.GetFullPath(Path.Combine(_workDir, ".sandbox"));
        _sandboxContainerRoot = Path.GetFullPath(Path.Combine(sandboxRootBase, $"{caseId}-{Guid.NewGuid():N}"));
        if (!IsConfined(sandboxRootBase, _sandboxContainerRoot) || string.Equals(_sandboxContainerRoot, sandboxRootBase, pathCmp))
            throw new MckSandboxRefusedException($"Case ID '{caseId}' escapes .sandbox/ directory.");
        _limits = limits;
        _ct = ct;
        Directory.CreateDirectory(_sandboxContainerRoot);
    }

    public MckCase Case => _case;
    public TargetIdentity Target { get; }
    public MckDriverLimits Limits => _limits;
    public IReadOnlyList<ObservedEvent> Events => _events;
    public IReadOnlyList<ObservedDiagnostic> Diagnostics => _diagnostics;
    public IReadOnlyList<string> WrittenActualRelativePaths => _writtenActualRelativePaths;

    internal void BindScriptDeadline(CancellationToken scriptDeadlineCt) =>
        _scriptDeadlineCt = scriptDeadlineCt;

    public string? OutputDirRelative =>
        _writtenActualRelativePaths.Count > 0 ? $"actual/{_case.Id.Value}" : null;

    // -------------------------------------------------------------------------
    // Primitive 1: ctx.kit (materializeInputs only; NEVER exposes #!expect)
    // -------------------------------------------------------------------------

    public void MaterializeInputs(string destDir)
    {
        if (string.IsNullOrWhiteSpace(destDir))
            throw new MckSandboxRefusedException("kit.materializeInputs requires a destination directory inside a sandbox.");

        var fullDest = Path.GetFullPath(destDir);
        var sandboxRoot = EnsureInsideAnySandbox(fullDest, "kit.materializeInputs");
        Directory.CreateDirectory(fullDest);

        foreach (var input in _case.InputsList)
        {
            if (!MckVNextApi.TryMaterializePayloadBytes(_kit.KitRoot, input, out var bytes, out var error))
                throw new InvalidOperationException($"Failed to materialize input '{input.Path}': {error}");

            var targetFile = Path.GetFullPath(Path.Combine(fullDest, input.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (!IsConfined(fullDest, targetFile))
                throw new MckSandboxRefusedException($"Input path '{input.Path}' escapes destination directory.");

            CheckNoSymlinkEscape(fullDest, targetFile, "kit.materializeInputs");
            CheckNoSymlinkEscape(sandboxRoot, targetFile, "kit.materializeInputs");

            var parent = Path.GetDirectoryName(targetFile);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            File.WriteAllBytes(targetFile, bytes);
        }
    }

    // -------------------------------------------------------------------------
    // Primitive 2: ctx.sandbox
    // -------------------------------------------------------------------------

    public ConfinedSandbox CreateSandbox()
    {
        var idx = Interlocked.Increment(ref _sandboxCounter);
        var root = Path.GetFullPath(Path.Combine(_sandboxContainerRoot, $"sb-{idx.ToString(CultureInfo.InvariantCulture)}"));
        Directory.CreateDirectory(root);
        _sandboxRoots.Add(root);
        return new ConfinedSandbox(root, _ct, _scriptDeadlineCt);
    }

    // -------------------------------------------------------------------------
    // Primitive 3: ctx.process
    // -------------------------------------------------------------------------

    public ManagedProcess SpawnProcess(string executable, IReadOnlyList<string> args, string? cwd, int? timeoutMs, int? maxStderrBytes)
    {
        if (string.IsNullOrWhiteSpace(executable))
            throw new MckSandboxRefusedException("process.spawn requires an explicit executable path.");

        var fullExe = Path.GetFullPath(executable);
        if (!File.Exists(fullExe))
            throw new InvalidOperationException($"Executable '{fullExe}' does not exist.");

        string workingDir;
        if (!string.IsNullOrWhiteSpace(cwd))
        {
            workingDir = Path.GetFullPath(cwd);
            EnsureInsideAnySandbox(workingDir, "process.spawn cwd");
            Directory.CreateDirectory(workingDir);
        }
        else
        {
            workingDir = CreateSandbox().Root;
        }

        var effectiveTimeout = Math.Clamp(
            timeoutMs ?? _limits.DefaultProcessTimeoutMs,
            50,
            _limits.MaxProcessTimeoutMs);

        var effectiveStderrCap = Math.Clamp(
            maxStderrBytes ?? _limits.DefaultMaxStderrBytes,
            1024,
            16 * 1024 * 1024);

        var psi = new ProcessStartInfo(fullExe)
        {
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        // Cleared environment allow-list: zero ambient secrets, isolated HOME/TEMP inside sandbox.
        psi.Environment.Clear();
        var tempDir = Path.Combine(workingDir, ".mck-tmp");
        Directory.CreateDirectory(tempDir);
        psi.Environment["HOME"] = workingDir;
        psi.Environment["USERPROFILE"] = workingDir;
        psi.Environment["TEMP"] = tempDir;
        psi.Environment["TMP"] = tempDir;
        psi.Environment["TMPDIR"] = tempDir;
        psi.Environment["XDG_CONFIG_HOME"] = Path.Combine(workingDir, ".config");
        psi.Environment["XDG_DATA_HOME"] = Path.Combine(workingDir, ".local", "share");
        psi.Environment["XDG_CACHE_HOME"] = Path.Combine(workingDir, ".cache");
        psi.Environment["DOTNET_CLI_HOME"] = workingDir;
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.Environment["DOTNET_NOLOGO"] = "1";
        psi.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";

        // Allow only essential OS runtime loader variables needed to start native/.NET binaries.
        foreach (var allowedVar in new[] { "DOTNET_ROOT", "DOTNET_HOST_PATH", "SYSTEMROOT", "WINDIR", "LD_LIBRARY_PATH", "DYLD_LIBRARY_PATH", "PATH" })
        {
            var value = Environment.GetEnvironmentVariable(allowedVar);
            if (!string.IsNullOrEmpty(value))
                psi.Environment[allowedVar] = value;
        }

        var proc = new ManagedProcess(psi, effectiveTimeout, effectiveStderrCap, _ct, ManagedProcess.DefaultMaxLineBytes, _scriptDeadlineCt);
        _spawnedProcesses.Add(proc);
        return proc;
    }

    // -------------------------------------------------------------------------
    // Primitive 4: ctx.mep (stdio JSON-RPC 2.0 via Morphir.Mep, or lazy WasmChannel)
    // -------------------------------------------------------------------------

    public IMckMepSession ConnectMep(TargetIdentity target, int? timeoutMs)
    {
        var effectiveTimeout = Math.Clamp(
            timeoutMs ?? _limits.DefaultProcessTimeoutMs,
            50,
            _limits.MaxProcessTimeoutMs);

        return target.Kind.Match<IMckMepSession>(
            onLibraryBinding: () => throw new InvalidOperationException("Cannot open an MEP session against a library-binding target."),
            onExecutable: () =>
            {
                if (string.IsNullOrWhiteSpace(target.PathOrNull))
                    throw new InvalidOperationException("Executable target requires an executable path.");

                var proc = SpawnProcess(target.PathOrNull, target.ArgumentsList, CreateSandbox().Root, effectiveTimeout, _limits.DefaultMaxStderrBytes);
                var stdioSession = new StdioMepDriverSession(proc, effectiveTimeout, _ct);
                _mepSessions.Add(stdioSession);
                return stdioSession;
            },
            onWasmModule: () =>
            {
                if (string.IsNullOrWhiteSpace(target.PathOrNull))
                    throw new InvalidOperationException("WASM target requires a module path.");

                var wasmSession = WasmMepDriverSession.Open(target.PathOrNull, CreateSandbox().Root, effectiveTimeout, _ct, _scriptDeadlineCt);
                _mepSessions.Add(wasmSession);
                return wasmSession;
            });
    }

    // -------------------------------------------------------------------------
    // Primitive 6: ctx.observe / ctx.actual
    // -------------------------------------------------------------------------

    public void Observe(string name, string payloadJson)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Observation event name must be non-empty.", nameof(name));

        if (_events.Count >= _limits.MaxObservedEvents)
            throw new MckDriverTimeoutException($"Observation event count exceeded the limit of {_limits.MaxObservedEvents}.");

        var remaining = _limits.MaxObservationBytes - _observationBytes;
        var entryBytes = MeasureEncodedEventBytes(name, payloadJson, remaining, _limits.MaxObservationBytes);
        _observationBytes += entryBytes;
        _events.Add(ObservedEvent.Create(name, payloadJson));
    }

    public void AddDiagnostic(string code, string message, string? stage = null, string? cursor = null)
    {
        if (_diagnostics.Count >= _limits.MaxObservedDiagnostics)
            throw new MckDriverTimeoutException($"Diagnostic count exceeded the limit of {_limits.MaxObservedDiagnostics}.");

        var remaining = _limits.MaxObservationBytes - _observationBytes;
        var entryBytes = MeasureEncodedDiagnosticBytes(code, message, stage, cursor, remaining, _limits.MaxObservationBytes);
        _observationBytes += entryBytes;
        _diagnostics.Add(ObservedDiagnostic.Create(code, message, stage, cursor));
    }

    internal string BoundErrorMessage(string rawMessage)
    {
        const int maxEncodedBytes = 16 * 1024;
        const string suffix = "... (truncated)";
        const long envelopeSlack = 32L;

        if (string.IsNullOrEmpty(rawMessage))
            return string.Empty;

        // Pre-slice so a multi-megabyte exception string is never copied or encoded in full.
        var truncated = rawMessage.Length > maxEncodedBytes;
        var candidate = truncated ? rawMessage[..maxEncodedBytes] : rawMessage;
        var budgetForValue = maxEncodedBytes - (int)envelopeSlack;

        // Binary-search the longest prefix whose JSON-escaped UTF-8 representation fits within maxEncodedBytes.
        if (TryMeasureEncodedErrorMessage(candidate, budgetForValue, out var exactBytes))
        {
            if (truncated)
            {
                candidate = FitErrorPrefixWithSuffix(candidate, suffix, budgetForValue, out exactBytes);
            }
        }
        else
        {
            candidate = FitErrorPrefixWithSuffix(candidate, suffix, budgetForValue, out exactBytes);
        }

        _observationBytes += exactBytes + envelopeSlack;
        return candidate;
    }

    private static string FitErrorPrefixWithSuffix(string text, string suffix, int budgetBytes, out long exactBytes)
    {
        var lo = 0;
        var hi = text.Length;
        var best = suffix;
        TryMeasureEncodedErrorMessage(suffix, budgetBytes, out exactBytes);

        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) / 2);
            // Avoid splitting a UTF-16 surrogate pair.
            var len = mid;
            if (len > 0 && len < text.Length && char.IsHighSurrogate(text[len - 1]))
                len--;

            var probe = text[..len] + suffix;
            if (TryMeasureEncodedErrorMessage(probe, budgetBytes, out var measured))
            {
                best = probe;
                exactBytes = measured;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return best;
    }

    private static bool TryMeasureEncodedErrorMessage(string message, long maxBytes, out long bytesWritten)
    {
        try
        {
            using var counter = new BoundedByteCounterStream(maxBytes, (int)Math.Min(int.MaxValue, maxBytes));
            using (var writer = new Utf8JsonWriter(counter, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteString("errorMessage", message);
                writer.WriteEndObject();
            }

            bytesWritten = counter.BytesWritten;
            return true;
        }
        catch (MckDriverTimeoutException)
        {
            bytesWritten = maxBytes;
            return false;
        }
    }

    private static long MeasureEncodedEventBytes(string name, string payloadJson, long remainingBytes, int limitBytes)
    {
        if (remainingBytes <= 0)
            throw new MckDriverTimeoutException($"Cumulative observation storage exceeded the limit of {limitBytes} bytes.");

        // Reserve 64 bytes for outer indentation and array separator overhead in observations.json.
        const long envelopeSlack = 64L;
        if (remainingBytes <= envelopeSlack)
            throw new MckDriverTimeoutException($"Cumulative observation storage exceeded the limit of {limitBytes} bytes.");

        using var counter = new BoundedByteCounterStream(remainingBytes - envelopeSlack, limitBytes);
        using (var writer = new Utf8JsonWriter(counter, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("name", name);
            writer.WriteString("payloadJson", payloadJson);
            writer.WriteEndObject();
        }

        return counter.BytesWritten + envelopeSlack;
    }

    private static long MeasureEncodedDiagnosticBytes(
        string code,
        string message,
        string? stage,
        string? cursor,
        long remainingBytes,
        int limitBytes)
    {
        if (remainingBytes <= 0)
            throw new MckDriverTimeoutException($"Cumulative observation storage exceeded the limit of {limitBytes} bytes.");

        const long envelopeSlack = 64L;
        if (remainingBytes <= envelopeSlack)
            throw new MckDriverTimeoutException($"Cumulative observation storage exceeded the limit of {limitBytes} bytes.");

        using var counter = new BoundedByteCounterStream(remainingBytes - envelopeSlack, limitBytes);
        using (var writer = new Utf8JsonWriter(counter, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("code", code);
            if (stage is not null) writer.WriteString("stage", stage);
            if (cursor is not null) writer.WriteString("cursor", cursor);
            writer.WriteString("message", message);
            writer.WriteEndObject();
        }

        return counter.BytesWritten + envelopeSlack;
    }

    private sealed class BoundedByteCounterStream(long remainingBytes, int limitBytes) : Stream
    {
        public long BytesWritten { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => BytesWritten;
        public override long Position { get => BytesWritten; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Advance(count);
        public override void Write(ReadOnlySpan<byte> buffer) => Advance(buffer.Length);

        private void Advance(int count)
        {
            BytesWritten += count;
            if (BytesWritten > remainingBytes)
                throw new MckDriverTimeoutException($"Cumulative observation storage exceeded the limit of {limitBytes} bytes.");
        }
    }

    public void WriteActualBytes(string relPath, byte[] bytes)
    {
        var clean = ValidateRelativeOrRefuse(relPath, "actual.writeBytes");
        var fullTarget = Path.GetFullPath(Path.Combine(_actualCaseRoot, clean.Replace('/', Path.DirectorySeparatorChar)));
        if (!IsConfined(_actualCaseRoot, fullTarget))
            throw new MckSandboxRefusedException($"actual path '{relPath}' escapes actual/{_case.Id}/.");

        CheckNoSymlinkEscape(_actualCaseRoot, fullTarget, "actual.writeBytes");

        var parent = Path.GetDirectoryName(fullTarget);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        File.WriteAllBytes(fullTarget, bytes);
        var relWork = $"actual/{_case.Id}/{clean}";
        if (!_writtenActualRelativePaths.Contains(relWork, StringComparer.Ordinal))
            _writtenActualRelativePaths.Add(relWork);
    }

    public void WriteActualText(string relPath, string text) =>
        WriteActualBytes(relPath, Encoding.UTF8.GetBytes(text));

    // -------------------------------------------------------------------------
    // Confinement & Cleanup Helpers
    // -------------------------------------------------------------------------

    internal static string ValidateRelativeOrRefuse(string relPath, string opName)
    {
        if (string.IsNullOrWhiteSpace(relPath))
            throw new MckSandboxRefusedException($"{opName}: relative path cannot be empty.");

        if (relPath.Contains('\\'))
            throw new MckSandboxRefusedException($"{opName}: path '{relPath}' must not contain backslashes.");

        if (relPath.StartsWith('/') || Path.IsPathRooted(relPath) || relPath.Contains(':'))
            throw new MckSandboxRefusedException($"{opName}: path '{relPath}' must be relative without drive qualifiers.");

        var segments = relPath.Split('/');
        foreach (var seg in segments)
        {
            if (seg is "" or "." or "..")
                throw new MckSandboxRefusedException($"{opName}: path '{relPath}' contains forbidden segment '{seg}'.");
        }

        return relPath;
    }

    internal static bool IsConfined(string root, string candidate)
    {
        var normRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var normCand = Path.GetFullPath(candidate);
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return normCand.StartsWith(normRoot, cmp) || string.Equals(normCand, Path.GetFullPath(root), cmp);
    }

    internal static void CheckNoSymlinkEscape(string root, string candidate, string opName)
    {
        // Walk existing ancestor directories and the target itself (including dangling symlinks) to reject symlink escapes.
        var fullRoot = Path.GetFullPath(root);
        var current = Path.GetFullPath(candidate);
        while (!string.IsNullOrEmpty(current) && current.Length >= fullRoot.Length)
        {
            var fileInfo = new FileInfo(current);
            if (fileInfo.LinkTarget is not null)
            {
                var target = fileInfo.ResolveLinkTarget(returnFinalTarget: true);
                var resolvedPath = target?.FullName
                    ?? Path.GetFullPath(
                        Path.IsPathRooted(fileInfo.LinkTarget)
                            ? fileInfo.LinkTarget
                            : Path.Combine(Path.GetDirectoryName(current) ?? fullRoot, fileInfo.LinkTarget));
                if (!IsConfined(fullRoot, resolvedPath))
                    throw new MckSandboxRefusedException($"{opName}: symlink '{current}' escapes sandbox root.");
            }
            else if (Directory.Exists(current))
            {
                var dirInfo = new DirectoryInfo(current);
                if (dirInfo.LinkTarget is not null)
                {
                    var target = dirInfo.ResolveLinkTarget(returnFinalTarget: true);
                    var resolvedPath = target?.FullName
                        ?? Path.GetFullPath(
                            Path.IsPathRooted(dirInfo.LinkTarget)
                                ? dirInfo.LinkTarget
                                : Path.Combine(Path.GetDirectoryName(current) ?? fullRoot, dirInfo.LinkTarget));
                    if (!IsConfined(fullRoot, resolvedPath))
                        throw new MckSandboxRefusedException($"{opName}: directory symlink '{current}' escapes sandbox root.");
                }
            }

            if (string.Equals(current, fullRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                break;

            current = Path.GetDirectoryName(current) ?? "";
        }
    }

    private string EnsureInsideAnySandbox(string fullPath, string opName)
    {
        foreach (var root in _sandboxRoots)
        {
            if (IsConfined(root, fullPath))
            {
                CheckNoSymlinkEscape(root, fullPath, opName);
                return root;
            }
        }

        throw new MckSandboxRefusedException($"{opName}: path '{fullPath}' is outside all active sandboxes.");
    }

    public void Dispose()
    {
        foreach (var session in _mepSessions)
        {
            try { session.Dispose(); } catch { /* best-effort cleanup */ }
        }
        _mepSessions.Clear();

        foreach (var proc in _spawnedProcesses)
        {
            try { proc.Dispose(); } catch { /* best-effort cleanup */ }
        }
        _spawnedProcesses.Clear();

        try
        {
            if (Directory.Exists(_sandboxContainerRoot))
                Directory.Delete(_sandboxContainerRoot, recursive: true);
        }
        catch
        {
            // best-effort cleanup of temp sandbox
        }
    }
}

/// <summary>One isolated sandbox directory handle exposed to driver scripts via <c>ctx.sandbox.create()</c>.</summary>
public sealed class ConfinedSandbox(
    string root,
    CancellationToken ct = default,
    CancellationToken scriptDeadlineCt = default,
    long maxFileReadBytes = ConfinedSandbox.DefaultMaxFileReadBytes,
    long maxTreeDigestBytes = ConfinedSandbox.DefaultMaxTreeDigestBytes,
    int maxTreeDigestFiles = ConfinedSandbox.DefaultMaxTreeDigestFiles)
{
    public const long DefaultMaxFileReadBytes = 16L * 1024 * 1024;
    public const long DefaultMaxTreeDigestBytes = 64L * 1024 * 1024;
    public const int DefaultMaxTreeDigestFiles = 10_000;

    public string Root { get; } = Path.GetFullPath(root);

    private void CheckDeadline(string opName)
    {
        if (scriptDeadlineCt.IsCancellationRequested)
            throw new MckDriverTimeoutException($"{opName}: exceeded script deadline.");
        ct.ThrowIfCancellationRequested();
    }

    public string ResolvePath(string relPath)
    {
        var clean = MckCaseHost.ValidateRelativeOrRefuse(relPath, "sandbox.path");
        var full = Path.GetFullPath(Path.Combine(Root, clean.Replace('/', Path.DirectorySeparatorChar)));
        if (!MckCaseHost.IsConfined(Root, full))
            throw new MckSandboxRefusedException($"sandbox.path: '{relPath}' escapes sandbox.");

        MckCaseHost.CheckNoSymlinkEscape(Root, full, "sandbox.path");
        return full;
    }

    public byte[] ReadBytes(string relPath)
    {
        CheckDeadline("sandbox.readBytes");
        var full = ResolvePath(relPath);
        if (!File.Exists(full))
            throw new FileNotFoundException($"Sandbox file '{relPath}' does not exist.", relPath);

        using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Length > maxFileReadBytes)
            throw new MckSandboxRefusedException(
                $"sandbox.readBytes: file '{relPath}' ({fs.Length} bytes) exceeds maximum read limit ({maxFileReadBytes} bytes).");

        using var ms = new MemoryStream((int)Math.Min(fs.Length, 65_536));
        var chunk = new byte[65_536];
        long total = 0;
        int read;
        while ((read = fs.Read(chunk, 0, chunk.Length)) > 0)
        {
            CheckDeadline("sandbox.readBytes");
            total += read;
            if (total > maxFileReadBytes)
                throw new MckSandboxRefusedException(
                    $"sandbox.readBytes: file '{relPath}' exceeded maximum read limit ({maxFileReadBytes} bytes).");
            ms.Write(chunk, 0, read);
        }

        return ms.ToArray();
    }

    public string ReadText(string relPath) => Encoding.UTF8.GetString(ReadBytes(relPath));

    public void WriteBytes(string relPath, byte[] bytes)
    {
        CheckDeadline("sandbox.writeBytes");
        var full = ResolvePath(relPath);
        var parent = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        File.WriteAllBytes(full, bytes);
    }

    public void WriteText(string relPath, string text) => WriteBytes(relPath, Encoding.UTF8.GetBytes(text));

    public string TreeDigest(string relPath)
    {
        CheckDeadline("sandbox.treeDigest");
        var dir = string.IsNullOrWhiteSpace(relPath) || relPath == "."
            ? Root
            : ResolvePath(relPath);

        if (!Directory.Exists(dir))
            throw new DirectoryNotFoundException($"Sandbox directory '{relPath}' does not exist.");

        var files = new List<(string Rel, string Full)>();
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            CheckDeadline("sandbox.treeDigest");
            if (files.Count >= maxTreeDigestFiles)
                throw new MckSandboxRefusedException(
                    $"sandbox.treeDigest: file count exceeded maximum limit ({maxTreeDigestFiles}).");
            files.Add((Path.GetRelativePath(dir, file).Replace('\\', '/'), file));
        }

        files.Sort((a, b) => StringComparer.Ordinal.Compare(a.Rel, b.Rel));

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65_536];
        long totalDigested = 0;
        foreach (var (rel, full) in files)
        {
            CheckDeadline("sandbox.treeDigest");
            MckCaseHost.CheckNoSymlinkEscape(Root, full, "sandbox.treeDigest");

            using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length > maxTreeDigestBytes - totalDigested)
                throw new MckSandboxRefusedException(
                    $"sandbox.treeDigest: cumulative file size exceeded maximum limit ({maxTreeDigestBytes} bytes).");

            sha.AppendData(Encoding.UTF8.GetBytes(rel + "\n" + fs.Length.ToString(CultureInfo.InvariantCulture) + "\n"));
            int read;
            while ((read = fs.Read(buffer, 0, buffer.Length)) > 0)
            {
                CheckDeadline("sandbox.treeDigest");
                totalDigested += read;
                if (totalDigested > maxTreeDigestBytes)
                    throw new MckSandboxRefusedException(
                        $"sandbox.treeDigest: cumulative file size exceeded maximum limit ({maxTreeDigestBytes} bytes).");
                sha.AppendData(buffer.AsSpan(0, read));
            }
            sha.AppendData([0x0A]);
        }

        return "sha256-" + Convert.ToHexStringLower(sha.GetHashAndReset());
    }
}

/// <summary>Result of waiting for a spawned child process.</summary>
public sealed record ProcessExitResult(int ExitCode, string Stdout, string Stderr, bool TimedOut);

/// <summary>Single shared buffered reader over a child process stdout pipe for mixed line, frame, byte, and drain reads.</summary>
internal sealed class BufferedPipeStream(Stream inner) : Stream
{
    private readonly byte[] _buffer = new byte[4096];
    private int _pos;
    private int _len;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        if (destination.Length == 0)
            return 0;

        if (_pos < _len)
        {
            var available = Math.Min(destination.Length, _len - _pos);
            _buffer.AsMemory(_pos, available).CopyTo(destination);
            _pos += available;
            return available;
        }

        if (destination.Length >= _buffer.Length)
            return await inner.ReadAsync(destination, cancellationToken).ConfigureAwait(false);

        var read = await inner.ReadAsync(_buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
        if (read == 0)
            return 0;

        _pos = 0;
        _len = read;
        var count = Math.Min(destination.Length, _len);
        _buffer.AsMemory(0, count).CopyTo(destination);
        _pos = count;
        return count;
    }

    public async Task<string?> ReadLineUtf8Async(int maxLineBytes, CancellationToken cancellationToken)
    {
        using var line = new MemoryStream();
        while (true)
        {
            if (_pos == _len)
            {
                var read = await inner.ReadAsync(_buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    if (line.Length == 0)
                        return null;
                    break;
                }

                _pos = 0;
                _len = read;
            }

            var nlIndex = Array.IndexOf(_buffer, (byte)'\n', _pos, _len - _pos);
            if (nlIndex >= 0)
            {
                var chunkLen = nlIndex - _pos;
                if (line.Length + chunkLen > maxLineBytes)
                    throw new MckDriverTimeoutException($"process.readLine exceeded maximum line length of {maxLineBytes} bytes.");
                if (chunkLen > 0)
                    line.Write(_buffer, _pos, chunkLen);
                _pos = nlIndex + 1;
                break;
            }

            var remainingChunk = _len - _pos;
            if (line.Length + remainingChunk > maxLineBytes)
                throw new MckDriverTimeoutException($"process.readLine exceeded maximum line length of {maxLineBytes} bytes.");
            line.Write(_buffer, _pos, remainingChunk);
            _pos = _len;
        }

        var bytes = line.ToArray();
        var effectiveLen = bytes.Length > 0 && bytes[^1] == (byte)'\r' ? bytes.Length - 1 : bytes.Length;
        return Encoding.UTF8.GetString(bytes, 0, effectiveLen);
    }
}

/// <summary>Bounded, no-shell managed subprocess with stderr cap, deadlines, and process-tree cleanup.</summary>
public sealed class ManagedProcess : IDisposable
{
    public const int DefaultMaxLineBytes = 16 * 1024 * 1024;
    private readonly Process _process;
    private readonly BufferedPipeStream _stdout;
    private readonly int _timeoutMs;
    private readonly int _maxStderrBytes;
    private readonly int _maxLineBytes;
    private readonly CancellationToken _ct;
    private readonly CancellationToken _scriptDeadlineCt;
    private readonly MemoryStream _stderrBuffer = new();
    private readonly object _stderrLock = new();
    private readonly Task _stderrPump;
    private bool _disposed;

    public ManagedProcess(
        ProcessStartInfo psi,
        int timeoutMs,
        int maxStderrBytes,
        CancellationToken ct,
        int maxLineBytes = DefaultMaxLineBytes,
        CancellationToken scriptDeadlineCt = default)
    {
        _timeoutMs = Math.Clamp(timeoutMs, 1, 120_000);
        _maxStderrBytes = maxStderrBytes;
        _maxLineBytes = Math.Max(64, maxLineBytes);
        _ct = ct;
        _scriptDeadlineCt = scriptDeadlineCt;
        psi.UseShellExecute = false;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        _process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start process '{psi.FileName}'.");
        try
        {
            _stdout = new BufferedPipeStream(_process.StandardOutput.BaseStream);
            _stderrPump = Task.Run(PumpStderrAsync);
        }
        catch
        {
            KillTree();
            _process.Dispose();
            throw;
        }
    }

    private CancellationTokenSource CreateBoundedTimeoutCts(int effectiveTimeoutMs)
    {
        var cts = _scriptDeadlineCt.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(_ct, _scriptDeadlineCt)
            : CancellationTokenSource.CreateLinkedTokenSource(_ct);
        cts.CancelAfter(effectiveTimeoutMs);
        return cts;
    }

    private int ResolveBoundedTimeout(int? overrideTimeoutMs, string opName)
    {
        if (overrideTimeoutMs is null)
            return _timeoutMs;

        if (overrideTimeoutMs.Value <= 0)
            throw new MckSandboxRefusedException($"{opName}: timeoutMs must be a positive integer (got {overrideTimeoutMs.Value}).");

        return Math.Min(overrideTimeoutMs.Value, _timeoutMs);
    }

    public Stream StdinStream => _process.StandardInput.BaseStream;
    public Stream StdoutStream => _stdout;
    public bool HasExited => _process.HasExited;

    private async Task PumpStderrAsync()
    {
        var buf = new byte[4096];
        var stream = _process.StandardError.BaseStream;
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(buf).ConfigureAwait(false);
                if (read == 0)
                    break;

                lock (_stderrLock)
                {
                    var remaining = _maxStderrBytes - (int)_stderrBuffer.Length;
                    if (remaining > 0)
                        _stderrBuffer.Write(buf, 0, Math.Min(read, remaining));
                }
            }
        }
        catch
        {
            // pipe closed on process termination
        }
    }

    public string GetCapturedStderr()
    {
        lock (_stderrLock)
        {
            return Encoding.UTF8.GetString(_stderrBuffer.ToArray());
        }
    }

    public void WriteLine(string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        WriteBytesWithDeadline(bytes, "process.writeLine");
    }

    public string? ReadLine(int? timeoutMs = null)
    {
        var effectiveTimeout = ResolveBoundedTimeout(timeoutMs, "process.readLine");
        using var cts = CreateBoundedTimeoutCts(effectiveTimeout);
        try
        {
            return _stdout.ReadLineUtf8Async(_maxLineBytes, cts.Token).GetAwaiter().GetResult();
        }
        catch (MckDriverTimeoutException)
        {
            KillTree();
            throw;
        }
        catch (OperationCanceledException) when (!_ct.IsCancellationRequested)
        {
            KillTree();
            throw new MckDriverTimeoutException($"process.readLine exceeded timeout of {effectiveTimeout} ms.");
        }
    }

    public void WriteFrame(byte[] utf8Body)
    {
        using var cts = CreateBoundedTimeoutCts(_timeoutMs);
        try
        {
            ContentLengthFraming.WriteAsync(_process.StandardInput.BaseStream, utf8Body, cts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (!_ct.IsCancellationRequested)
        {
            KillTree();
            throw new MckDriverTimeoutException($"process.writeFrame exceeded timeout of {_timeoutMs} ms.");
        }
    }

    public byte[]? ReadFrame(int? timeoutMs = null)
    {
        var effectiveTimeout = ResolveBoundedTimeout(timeoutMs, "process.readFrame");
        using var cts = CreateBoundedTimeoutCts(effectiveTimeout);
        try
        {
            var frame = ContentLengthFraming.ReadAsync(_stdout, cts.Token).GetAwaiter().GetResult();
            return frame.Match<byte[]?>(
                body => body,
                () => null,
                failure => throw new IOException($"MEP framing error: {failure}"));
        }
        catch (OperationCanceledException) when (!_ct.IsCancellationRequested)
        {
            KillTree();
            throw new MckDriverTimeoutException($"process.readFrame exceeded timeout of {effectiveTimeout} ms.");
        }
    }

    public void WriteBytes(byte[] bytes) =>
        WriteBytesWithDeadline(bytes, "process.writeBytes");

    private void WriteBytesWithDeadline(byte[] bytes, string opName)
    {
        using var cts = CreateBoundedTimeoutCts(_timeoutMs);
        try
        {
            var stdin = _process.StandardInput.BaseStream;
            stdin.WriteAsync(bytes.AsMemory(), cts.Token).AsTask().GetAwaiter().GetResult();
            stdin.FlushAsync(cts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (!_ct.IsCancellationRequested)
        {
            KillTree();
            throw new MckDriverTimeoutException($"{opName} exceeded timeout of {_timeoutMs} ms.");
        }
    }

    public byte[] ReadBytes(int maxBytes)
    {
        var cap = Math.Clamp(maxBytes, 1, 16 * 1024 * 1024);
        var buf = new byte[cap];
        using var cts = CreateBoundedTimeoutCts(_timeoutMs);
        try
        {
            var read = _stdout.ReadAsync(buf.AsMemory(0, cap), cts.Token).AsTask().GetAwaiter().GetResult();
            return read == cap ? buf : buf[..read];
        }
        catch (OperationCanceledException) when (!_ct.IsCancellationRequested)
        {
            KillTree();
            throw new MckDriverTimeoutException($"process.readBytes exceeded timeout of {_timeoutMs} ms.");
        }
    }

    public void KillTree()
    {
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch
        {
            // already exited
        }
    }

    private async Task<string> DrainRemainingStdoutAsync()
    {
        const int MaxCapturedBytes = 16 * 1024 * 1024;
        using var captured = new MemoryStream();
        var buf = new byte[4096];
        try
        {
            while (true)
            {
                var read = await _stdout.ReadAsync(buf.AsMemory(), CancellationToken.None).ConfigureAwait(false);
                if (read == 0)
                    break;

                var remaining = MaxCapturedBytes - (int)captured.Length;
                if (remaining > 0)
                    captured.Write(buf, 0, Math.Min(read, remaining));
            }
        }
        catch
        {
            // pipe closed on process termination
        }

        return Encoding.UTF8.GetString(captured.ToArray());
    }

    public ProcessExitResult WaitExit(int? overrideTimeoutMs = null)
    {
        var limit = ResolveBoundedTimeout(overrideTimeoutMs, "process.waitExit");
        // Always close stdin and drain remaining stdout on exit-wait, even after streaming reads,
        // so targets waiting for EOF or writing past OS pipe capacity do not deadlock.
        try { _process.StandardInput.Close(); } catch { /* ignore */ }
        var stdoutTask = Task.Run(DrainRemainingStdoutAsync);

        using var cts = CreateBoundedTimeoutCts(limit);
        var timedOut = false;

        try
        {
            _process.WaitForExitAsync(cts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (!_ct.IsCancellationRequested)
        {
            timedOut = true;
            KillTree();
            try { _process.WaitForExit(2000); } catch { /* ignore */ }
        }

        try { _stderrPump.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }

        var stdout = "";
        try { stdout = stdoutTask.Wait(TimeSpan.FromSeconds(2)) ? stdoutTask.Result : ""; } catch { /* ignore */ }

        var stderr = GetCapturedStderr();
        if (timedOut)
            throw new MckDriverTimeoutException($"Subprocess exceeded timeout of {limit} ms and was terminated.");

        var exitCode = _process.HasExited ? _process.ExitCode : -1;
        return new ProcessExitResult(exitCode, stdout, stderr, TimedOut: false);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        KillTree();
        try { _process.Dispose(); } catch { /* ignore */ }
    }
}

/// <summary>Result of closing an MEP session.</summary>
public sealed record MepCloseResult(int ExitCode, bool Clean, bool TimedOut, string Stderr);

/// <summary>Engine-neutral MEP JSON-RPC 2.0 session over stdio or in-process WASM channel.</summary>
public interface IMckMepSession : IDisposable
{
    string Request(string method, string paramsJson);
    void Notify(string method, string paramsJson);
    MepCloseResult Close(int graceMs);
}

/// <summary>Content-Length JSON-RPC 2.0 MEP session over a bounded child process (never initializes WasmEngine).</summary>
internal sealed class StdioMepDriverSession(ManagedProcess process, int timeoutMs, CancellationToken ct) : IMckMepSession
{
    private long _nextId;
    private bool _closed;

    public string Request(string method, string paramsJson)
    {
        ct.ThrowIfCancellationRequested();
        var deadlineMs = Environment.TickCount64 + timeoutMs;
        var id = Interlocked.Increment(ref _nextId);
        var body = BuildJsonRpcRequest(id, method, paramsJson);
        process.WriteFrame(body);

        while (true)
        {
            var remainingMs = deadlineMs - Environment.TickCount64;
            if (remainingMs <= 0)
            {
                process.KillTree();
                throw new MckDriverTimeoutException($"MEP request '{method}' exceeded overall deadline of {timeoutMs} ms.");
            }

            var reply = process.ReadFrame((int)Math.Min(remainingMs, int.MaxValue))
                ?? throw new IOException($"MEP target closed stdout before answering '{method}' (id={id}).");

            // Distinguish notifications, server requests, and responses; require matching response id.
            using var doc = JsonDocument.Parse(reply);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new IOException($"MEP target sent non-object JSON-RPC frame while awaiting '{method}' (id={id}).");

            var hasMethod = root.TryGetProperty("method", out var methodEl);
            var hasId = root.TryGetProperty("id", out var idEl);

            if (hasMethod && !hasId)
                continue; // Unsolicited notification — keep waiting within the overall deadline.

            if (hasMethod && hasId)
            {
                var incomingMethod = methodEl.ValueKind == JsonValueKind.String ? methodEl.GetString() : methodEl.GetRawText();
                throw new IOException($"MEP target sent server request '{incomingMethod}' (id={idEl.GetRawText()}) while host awaited response for '{method}' (id={id}).");
            }

            if (!hasId || idEl.ValueKind != JsonValueKind.Number || !idEl.TryGetInt64(out var responseId) || responseId != id)
            {
                var actualId = hasId ? idEl.GetRawText() : "<missing>";
                throw new IOException($"MEP target sent response with mismatched id {actualId} while awaiting '{method}' (id={id}).");
            }

            if (!root.TryGetProperty("result", out _) && !root.TryGetProperty("error", out _))
                throw new IOException($"MEP target sent response for '{method}' (id={id}) with neither 'result' nor 'error'.");

            return Encoding.UTF8.GetString(reply);
        }
    }

    public void Notify(string method, string paramsJson)
    {
        ct.ThrowIfCancellationRequested();
        var body = BuildJsonRpcNotification(method, paramsJson);
        process.WriteFrame(body);
    }

    public MepCloseResult Close(int graceMs)
    {
        if (_closed)
            return new MepCloseResult(0, Clean: true, TimedOut: false, process.GetCapturedStderr());

        _closed = true;
        try
        {
            try { process.StdinStream.Close(); } catch { /* ignore */ }
            var res = process.WaitExit(Math.Clamp(graceMs, 50, 30_000));
            return new MepCloseResult(res.ExitCode, Clean: res.ExitCode == 0, TimedOut: false, res.Stderr);
        }
        catch (MckDriverTimeoutException)
        {
            process.KillTree();
            return new MepCloseResult(-1, Clean: false, TimedOut: true, process.GetCapturedStderr());
        }
    }

    public void Dispose()
    {
        if (!_closed)
        {
            _closed = true;
            process.KillTree();
        }
    }

    internal static byte[] BuildJsonRpcRequest(long id, string method, string paramsJson)
    {
        using var ms = new MemoryStream();
        using var writer = new Utf8JsonWriter(ms);
        writer.WriteStartObject();
        writer.WriteString("jsonrpc", "2.0");
        writer.WriteNumber("id", id);
        writer.WriteString("method", method);
        writer.WritePropertyName("params");
        using (var pDoc = JsonDocument.Parse(string.IsNullOrWhiteSpace(paramsJson) ? "{}" : paramsJson))
            pDoc.RootElement.WriteTo(writer);
        writer.WriteEndObject();
        writer.Flush();
        return ms.ToArray();
    }

    internal static byte[] BuildJsonRpcNotification(string method, string paramsJson)
    {
        using var ms = new MemoryStream();
        using var writer = new Utf8JsonWriter(ms);
        writer.WriteStartObject();
        writer.WriteString("jsonrpc", "2.0");
        writer.WriteString("method", method);
        writer.WritePropertyName("params");
        using (var pDoc = JsonDocument.Parse(string.IsNullOrWhiteSpace(paramsJson) ? "{}" : paramsJson))
            pDoc.RootElement.WriteTo(writer);
        writer.WriteEndObject();
        writer.Flush();
        return ms.ToArray();
    }
}

/// <summary>
/// Isolated lazy WASM MEP session helper. Only touched when <c>--wasm</c> is explicitly selected,
/// guaranteeing process-based suites never initialize <see cref="WasmEngine"/>.
/// </summary>
internal sealed class WasmMepDriverSession : IMckMepSession
{
    private readonly WasmChannel _channel;
    private readonly int _timeoutMs;
    private readonly CancellationToken _ct;
    private readonly CancellationToken _scriptDeadlineCt;
    private long _nextId;
    private bool _closed;

    private WasmMepDriverSession(WasmChannel channel, int timeoutMs, CancellationToken ct, CancellationToken scriptDeadlineCt)
    {
        _channel = channel;
        _timeoutMs = timeoutMs;
        _ct = ct;
        _scriptDeadlineCt = scriptDeadlineCt;
    }

    public static WasmMepDriverSession Open(
        string wasmFilePath,
        string sandboxRoot,
        int timeoutMs,
        CancellationToken ct,
        CancellationToken scriptDeadlineCt = default)
    {
        if (scriptDeadlineCt.IsCancellationRequested)
            throw new MckDriverTimeoutException("WASM MEP session open exceeded script deadline.");
        ct.ThrowIfCancellationRequested();

        var fullPath = Path.GetFullPath(wasmFilePath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"WASM module '{fullPath}' does not exist.", fullPath);

        var bytes = File.ReadAllBytes(fullPath);
        var loaded = WasmEngine.Shared.Load(bytes);
        var compiled = loaded switch
        {
            ModuleLoad.Compiled c => c.Module,
            ModuleLoad.Refused r => throw new InvalidOperationException($"WASM module refused ({r.Refusal.Code}): {r.Refusal.Message}"),
            _ => throw new InvalidOperationException("Unexpected WASM module load outcome."),
        };

        var admitted = WasmHost.Admit(compiled, declared: null);
        var extismModule = admitted switch
        {
            ModuleAdmission.Admitted a => a.Module,
            ModuleAdmission.Refused r => throw new InvalidOperationException($"WASM module refused ({r.Refusal.Code}): {r.Refusal.Message}"),
            _ => throw new InvalidOperationException("Unexpected WASM module admission outcome."),
        };

        var limits = SessionLimits.Default with { CallDeadline = TimeSpan.FromMilliseconds(timeoutMs) };
        var opened = WasmChannel.Open(extismModule, limits, sandboxRoot);
        var channel = opened switch
        {
            WasmChannelOpening.Opened o => o.Channel,
            WasmChannelOpening.Failed f => throw new InvalidOperationException($"Failed to open WASM channel: {f.Failure}"),
            _ => throw new InvalidOperationException("Unexpected WASM channel opening outcome."),
        };

        return new WasmMepDriverSession(channel, timeoutMs, ct, scriptDeadlineCt);
    }

    public string Request(string method, string paramsJson)
    {
        if (_scriptDeadlineCt.IsCancellationRequested)
            throw new MckDriverTimeoutException($"WASM MEP request '{method}' exceeded script deadline.");

        var id = Interlocked.Increment(ref _nextId);
        var body = StdioMepDriverSession.BuildJsonRpcRequest(id, method, paramsJson);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_ct, _scriptDeadlineCt);
        cts.CancelAfter(_timeoutMs);
        try
        {
            var reply = _channel.RequestAsync(method, body, cts.Token).GetAwaiter().GetResult()
                ?? throw new IOException($"WASM guest returned no reply for '{method}'.");
            return Encoding.UTF8.GetString(reply);
        }
        catch (OperationCanceledException) when (!_ct.IsCancellationRequested)
        {
            var reason = _scriptDeadlineCt.IsCancellationRequested ? "script deadline" : $"timeout of {_timeoutMs} ms";
            throw new MckDriverTimeoutException($"WASM MEP request '{method}' exceeded {reason}.");
        }
    }

    public void Notify(string method, string paramsJson)
    {
        if (_scriptDeadlineCt.IsCancellationRequested)
            throw new MckDriverTimeoutException($"WASM MEP notification '{method}' exceeded script deadline.");

        var body = StdioMepDriverSession.BuildJsonRpcNotification(method, paramsJson);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_ct, _scriptDeadlineCt);
        cts.CancelAfter(_timeoutMs);
        try
        {
            _channel.NotifyAsync(method, body, cts.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (!_ct.IsCancellationRequested)
        {
            var reason = _scriptDeadlineCt.IsCancellationRequested ? "script deadline" : $"timeout of {_timeoutMs} ms";
            throw new MckDriverTimeoutException($"WASM MEP notification '{method}' exceeded {reason}.");
        }
    }

    public MepCloseResult Close(int graceMs)
    {
        if (!_closed)
        {
            _closed = true;
            _channel.Dispose();
        }
        return new MepCloseResult(0, Clean: true, TimedOut: false, "");
    }

    public void Dispose() => Close(0);
}
