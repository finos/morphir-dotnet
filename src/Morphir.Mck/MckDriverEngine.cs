// Copyright 2026 FINOS
// SPDX-License-Identifier: Apache-2.0
using System.Text;
using System.Text.Json;
using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;
using Morphir.Conformance.MckVNext;

namespace Morphir.Mck;

/// <summary>Engine-neutral embedded scripting driver interface behind which Jint (or a fallback engine) executes.</summary>
public interface IMckScriptEngine
{
    /// <summary>Executes a kit driver script for one case against the bounded <paramref name="host"/>.</summary>
    ObservationRecord ExecuteCase(string driverSource, string driverName, MckCaseHost host, CancellationToken ct);
}

/// <summary>
/// Sandboxed Jint ES2023+ driver engine (<c>AllowClr</c> strictly disabled; all host primitives bound explicitly
/// via <see cref="JsObject"/> and <see cref="ClrFunction"/>; bounded by statement, memory, recursion, and time limits).
/// </summary>
public sealed class JintScriptEngine : IMckScriptEngine
{
    public ObservationRecord ExecuteCase(string driverSource, string driverName, MckCaseHost host, CancellationToken ct)
    {
        var limits = host.Limits;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(limits.EffectiveScriptTimeout);
        host.BindScriptDeadline(timeoutCts.Token);

        try
        {
            var engine = new Engine(opts => opts
                .Strict()
                .MaxStatements(limits.MaxStatements)
                .TimeoutInterval(limits.EffectiveScriptTimeout)
                .LimitMemory(limits.MaxMemoryBytes)
                .LimitRecursion(limits.MaxRecursionDepth)
                .CancellationToken(timeoutCts.Token));

            var ctx = BuildContextObject(engine, host, timeoutCts.Token);

            // Support both ES module (`export function run(ctx) { ... }`) and classic script (`function run(ctx) { ... }`).
            if (LooksLikeEsModule(driverSource))
            {
                engine.Modules.Add(driverName, driverSource);
                var ns = engine.Modules.Import(driverName);
                var runFn = ns.Get("run");
                if (runFn.IsUndefined() || runFn.IsNull())
                    throw new InvalidOperationException($"Driver '{driverName}' must export a 'run(ctx)' function.");

                engine.Invoke(runFn, ctx);
            }
            else
            {
                engine.Execute(driverSource, driverName);
                var runFn = engine.GetValue("run");
                if (!runFn.IsUndefined() && !runFn.IsNull())
                    engine.Invoke(runFn, ctx);
            }

            return ObservationRecord.Create(
                host.Case.Id.Value,
                ObservationStatus.Ok,
                outputPath: null,
                outputDir: host.OutputDirRelative,
                diagnostics: host.Diagnostics,
                events: host.Events,
                errorMessage: null);
        }
        catch (MckSandboxRefusedException ex)
        {
            return ObservationRecord.Create(
                host.Case.Id.Value,
                ObservationStatus.SandboxRefused,
                outputPath: null,
                outputDir: host.OutputDirRelative,
                diagnostics: host.Diagnostics,
                events: host.Events,
                errorMessage: host.BoundErrorMessage(ex.Message));
        }
        catch (MckDriverTimeoutException ex)
        {
            return ObservationRecord.Create(
                host.Case.Id.Value,
                ObservationStatus.Timeout,
                outputPath: null,
                outputDir: host.OutputDirRelative,
                diagnostics: host.Diagnostics,
                events: host.Events,
                errorMessage: host.BoundErrorMessage(ex.Message));
        }
        catch (Exception ex) when (ex is StatementsCountOverflowException or TimeoutException or ExecutionCanceledException or OperationCanceledException)
        {
            return ObservationRecord.Create(
                host.Case.Id.Value,
                ObservationStatus.Timeout,
                outputPath: null,
                outputDir: host.OutputDirRelative,
                diagnostics: host.Diagnostics,
                events: host.Events,
                errorMessage: host.BoundErrorMessage($"Driver exceeded execution limit: {ex.Message}"));
        }
        catch (Exception ex) when (ex is MemoryLimitExceededException or RecursionDepthOverflowException)
        {
            return ObservationRecord.Create(
                host.Case.Id.Value,
                ObservationStatus.Timeout,
                outputPath: null,
                outputDir: host.OutputDirRelative,
                diagnostics: host.Diagnostics,
                events: host.Events,
                errorMessage: host.BoundErrorMessage($"Driver exceeded resource limit: {ex.Message}"));
        }
        catch (JavaScriptException jsEx)
        {
            // Unwrap sandbox/timeout errors thrown through host callbacks if wrapped by Jint.
            if (jsEx.InnerException is MckSandboxRefusedException sbEx)
            {
                return ObservationRecord.Create(
                    host.Case.Id.Value,
                    ObservationStatus.SandboxRefused,
                    outputPath: null,
                    outputDir: host.OutputDirRelative,
                    diagnostics: host.Diagnostics,
                    events: host.Events,
                    errorMessage: host.BoundErrorMessage(sbEx.Message));
            }

            if (jsEx.InnerException is MckDriverTimeoutException toEx)
            {
                return ObservationRecord.Create(
                    host.Case.Id.Value,
                    ObservationStatus.Timeout,
                    outputPath: null,
                    outputDir: host.OutputDirRelative,
                    diagnostics: host.Diagnostics,
                    events: host.Events,
                    errorMessage: host.BoundErrorMessage(toEx.Message));
            }

            return ObservationRecord.Create(
                host.Case.Id.Value,
                ObservationStatus.Error,
                outputPath: null,
                outputDir: host.OutputDirRelative,
                diagnostics: host.Diagnostics,
                events: host.Events,
                errorMessage: host.BoundErrorMessage($"Driver script error: {jsEx.Message}"));
        }
        catch (Exception ex)
        {
            return ObservationRecord.Create(
                host.Case.Id.Value,
                ObservationStatus.Error,
                outputPath: null,
                outputDir: host.OutputDirRelative,
                diagnostics: host.Diagnostics,
                events: host.Events,
                errorMessage: host.BoundErrorMessage($"Driver execution failed: {ex.Message}"));
        }
    }

    private static bool LooksLikeEsModule(string source)
    {
        foreach (var rawLine in source.Split('\n'))
        {
            var trimmed = rawLine.TrimStart();
            if (trimmed.StartsWith("export ", StringComparison.Ordinal)
                || trimmed.StartsWith("import ", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static JsObject BuildContextObject(Engine engine, MckCaseHost host, CancellationToken scriptDeadline)
    {
        var ctx = new JsObject(engine);

        // 1. ctx.meta (parsed #!meta without #!expect)
        var metaObj = BuildMetaObject(engine, host.Case.Meta);
        ctx.FastSetDataProperty("meta", metaObj);

        // Explicitly refuse any direct attempt to read ctx.expect or ctx.expectations
        ctx.DefineOwnProperty("expect", new Jint.Runtime.Descriptors.GetSetPropertyDescriptor(
            new ClrFunction(engine, "get_expect", (_, _) =>
                throw new MckSandboxRefusedException("Driver scripts cannot access #!expect data.")),
            JsValue.Undefined,
            enumerable: false,
            configurable: false));

        // 1b. ctx.kit (materializeInputs only; zero #!expect access)
        var kitObj = new JsObject(engine);
        kitObj.FastSetDataProperty("caseId", JsValue.FromObject(engine, host.Case.Id.Value));
        kitObj.FastSetDataProperty("title", JsValue.FromObject(engine, host.Case.Title));
        kitObj.FastSetDataProperty("materializeInputs", new ClrFunction(engine, "materializeInputs", (_, args) =>
        {
            var destDir = args.At(0).IsString() ? args.At(0).AsString() : "";
            host.MaterializeInputs(destDir);
            return JsValue.Undefined;
        }));
        kitObj.DefineOwnProperty("expect", new Jint.Runtime.Descriptors.GetSetPropertyDescriptor(
            new ClrFunction(engine, "get_kit_expect", (_, _) =>
                throw new MckSandboxRefusedException("Driver scripts cannot access #!expect data.")),
            JsValue.Undefined,
            enumerable: false,
            configurable: false));
        kitObj.DefineOwnProperty("expectations", new Jint.Runtime.Descriptors.GetSetPropertyDescriptor(
            new ClrFunction(engine, "get_kit_expectations", (_, _) =>
                throw new MckSandboxRefusedException("Driver scripts cannot access #!expect data.")),
            JsValue.Undefined,
            enumerable: false,
            configurable: false));
        ctx.FastSetDataProperty("kit", kitObj);

        // 2. ctx.sandbox
        var sandboxNs = new JsObject(engine);
        sandboxNs.FastSetDataProperty("create", new ClrFunction(engine, "create", (_, _) =>
        {
            var sb = host.CreateSandbox();
            return WrapSandbox(engine, sb, scriptDeadline);
        }));
        ctx.FastSetDataProperty("sandbox", sandboxNs);

        // 3. ctx.process
        var processNs = new JsObject(engine);
        processNs.FastSetDataProperty("spawn", new ClrFunction(engine, "spawn", (_, args) =>
        {
            var exe = args.At(0).IsString() ? args.At(0).AsString() : "";
            var argList = ExtractStringList(args.At(1), scriptDeadline);
            var opts = args.At(2);
            string? cwd = null;
            int? timeoutMs = null;
            int? maxStderrBytes = null;

            if (opts.IsObject())
            {
                var obj = opts.AsObject();
                var cwdVal = obj.Get("cwd");
                if (cwdVal.IsString()) cwd = cwdVal.AsString();
                var toVal = obj.Get("timeoutMs");
                if (toVal.IsNumber()) timeoutMs = (int)toVal.AsNumber();
                var capVal = obj.Get("maxStderrBytes");
                if (capVal.IsNumber()) maxStderrBytes = (int)capVal.AsNumber();
            }

            var proc = host.SpawnProcess(exe, argList, cwd, timeoutMs, maxStderrBytes);
            return WrapProcess(engine, proc, scriptDeadline);
        }));
        ctx.FastSetDataProperty("process", processNs);

        // 4. ctx.mep
        var mepNs = new JsObject(engine);
        mepNs.FastSetDataProperty("connect", new ClrFunction(engine, "connect", (_, args) =>
        {
            var targetArg = args.At(0);
            var opts = args.At(1);
            int? timeoutMs = null;
            if (opts.IsObject())
            {
                var toVal = opts.AsObject().Get("timeoutMs");
                if (toVal.IsNumber()) timeoutMs = (int)toVal.AsNumber();
            }

            var target = ExtractTarget(targetArg, host.Target, scriptDeadline);
            var session = host.ConnectMep(target, timeoutMs);
            return WrapMepSession(engine, session, scriptDeadline);
        }));
        ctx.FastSetDataProperty("mep", mepNs);

        // 5. ctx.target
        var targetObj = new JsObject(engine);
        targetObj.FastSetDataProperty("kind", new JsString(host.Target.Kind.WireValue));
        targetObj.FastSetDataProperty("name", new JsString(host.Target.Name));
        targetObj.FastSetDataProperty("path", host.Target.PathOrNull is { } p ? new JsString(p) : JsValue.Null);
        var argsArr = new JsArray(engine, host.Target.ArgumentsList.Select(a => (JsValue)new JsString(a)).ToArray());
        targetObj.FastSetDataProperty("args", argsArr);
        ctx.FastSetDataProperty("target", targetObj);

        // 6. ctx.observe / ctx.actual
        ctx.FastSetDataProperty("observe", new ClrFunction(engine, "observe", (_, args) =>
        {
            var name = args.At(0).IsString() ? args.At(0).AsString() : "";
            var payload = args.At(1);
            var json = SerializeJsValueToJson(payload, scriptDeadline);
            host.Observe(name, json);
            return JsValue.Undefined;
        }));

        var actualObj = new JsObject(engine);
        actualObj.FastSetDataProperty("writeBytes", new ClrFunction(engine, "writeBytes", (_, args) =>
        {
            var relPath = args.At(0).IsString() ? args.At(0).AsString() : "";
            var bytes = ExtractBytes(args.At(1), scriptDeadline);
            host.WriteActualBytes(relPath, bytes);
            return JsValue.Undefined;
        }));
        actualObj.FastSetDataProperty("writeText", new ClrFunction(engine, "writeText", (_, args) =>
        {
            var relPath = args.At(0).IsString() ? args.At(0).AsString() : "";
            var text = args.At(1).IsString() ? args.At(1).AsString() : args.At(1).ToString();
            host.WriteActualText(relPath, text);
            return JsValue.Undefined;
        }));
        ctx.FastSetDataProperty("actual", actualObj);

        return ctx;
    }

    private static JsObject BuildMetaObject(Engine engine, CaseMeta meta)
    {
        if (!string.IsNullOrWhiteSpace(meta.RawTomlJsonOrNull))
        {
            using var doc = JsonDocument.Parse(meta.RawTomlJsonOrNull);
            if (JsonElementToJsValue(engine, doc.RootElement) is JsObject parsed)
                return parsed;
        }

        var obj = new JsObject(engine);
        var reqs = new JsArray(engine, meta.RequiresList.Select(r => (JsValue)new JsString(r.Value)).ToArray());
        obj.FastSetDataProperty("requires", reqs);

        if (meta.OperationOrNull is { } op) obj.FastSetDataProperty("op", new JsString(op));
        if (meta.DriverOrNull is { } drv) obj.FastSetDataProperty("driver", new JsString(drv));
        if (meta.NodeOrNull is { } node) obj.FastSetDataProperty("node", new JsString(node));
        if (meta.IrVersionOrNull is { } irv) obj.FastSetDataProperty("irVersion", new JsString(irv));
        foreach (var entry in meta.ParametersList)
            obj.FastSetDataProperty(entry.Key, new JsString(entry.Value));
        return obj;
    }

    private static JsObject WrapSandbox(Engine engine, ConfinedSandbox sb, CancellationToken scriptDeadline)
    {
        var obj = new JsObject(engine);
        obj.FastSetDataProperty("root", new JsString(sb.Root));
        obj.FastSetDataProperty("path", new ClrFunction(engine, "path", (_, args) =>
        {
            var rel = args.At(0).IsString() ? args.At(0).AsString() : "";
            return new JsString(sb.ResolvePath(rel));
        }));
        obj.FastSetDataProperty("readBytes", new ClrFunction(engine, "readBytes", (_, args) =>
        {
            var rel = args.At(0).IsString() ? args.At(0).AsString() : "";
            var bytes = sb.ReadBytes(rel);
            return engine.Intrinsics.Uint8Array.Construct(bytes);
        }));
        obj.FastSetDataProperty("readText", new ClrFunction(engine, "readText", (_, args) =>
        {
            var rel = args.At(0).IsString() ? args.At(0).AsString() : "";
            return new JsString(sb.ReadText(rel));
        }));
        obj.FastSetDataProperty("writeBytes", new ClrFunction(engine, "writeBytes", (_, args) =>
        {
            var rel = args.At(0).IsString() ? args.At(0).AsString() : "";
            sb.WriteBytes(rel, ExtractBytes(args.At(1), scriptDeadline));
            return JsValue.Undefined;
        }));
        obj.FastSetDataProperty("writeText", new ClrFunction(engine, "writeText", (_, args) =>
        {
            var rel = args.At(0).IsString() ? args.At(0).AsString() : "";
            var text = args.At(1).IsString() ? args.At(1).AsString() : args.At(1).ToString();
            sb.WriteText(rel, text);
            return JsValue.Undefined;
        }));
        obj.FastSetDataProperty("treeDigest", new ClrFunction(engine, "treeDigest", (_, args) =>
        {
            var rel = args.At(0).IsString() ? args.At(0).AsString() : ".";
            return new JsString(sb.TreeDigest(rel));
        }));
        return obj;
    }

    private static JsObject WrapProcess(Engine engine, ManagedProcess proc, CancellationToken scriptDeadline)
    {
        var obj = new JsObject(engine);
        obj.FastSetDataProperty("writeLine", new ClrFunction(engine, "writeLine", (_, args) =>
        {
            proc.WriteLine(args.At(0).IsString() ? args.At(0).AsString() : args.At(0).ToString());
            return JsValue.Undefined;
        }));
        obj.FastSetDataProperty("readLine", new ClrFunction(engine, "readLine", (_, args) =>
        {
            var timeout = ExtractOptionalTimeout(args.At(0), "process.readLine");
            var line = proc.ReadLine(timeout);
            return line is null ? JsValue.Null : new JsString(line);
        }));
        obj.FastSetDataProperty("writeFrame", new ClrFunction(engine, "writeFrame", (_, args) =>
        {
            var payload = args.At(0);
            var bytes = payload.IsString()
                ? Encoding.UTF8.GetBytes(payload.AsString())
                : Encoding.UTF8.GetBytes(SerializeJsValueToJson(payload, scriptDeadline));
            proc.WriteFrame(bytes);
            return JsValue.Undefined;
        }));
        obj.FastSetDataProperty("readFrame", new ClrFunction(engine, "readFrame", (_, args) =>
        {
            var timeout = ExtractOptionalTimeout(args.At(0), "process.readFrame");
            var bytes = proc.ReadFrame(timeout);
            return bytes is null ? JsValue.Null : new JsString(Encoding.UTF8.GetString(bytes));
        }));
        obj.FastSetDataProperty("writeBytes", new ClrFunction(engine, "writeBytes", (_, args) =>
        {
            proc.WriteBytes(ExtractBytes(args.At(0), scriptDeadline));
            return JsValue.Undefined;
        }));
        obj.FastSetDataProperty("readBytes", new ClrFunction(engine, "readBytes", (_, args) =>
        {
            var maxBytes = args.At(0).IsNumber() ? (int)args.At(0).AsNumber() : 65536;
            return engine.Intrinsics.Uint8Array.Construct(proc.ReadBytes(maxBytes));
        }));
        obj.FastSetDataProperty("kill", new ClrFunction(engine, "kill", (_, _) =>
        {
            proc.KillTree();
            return JsValue.Undefined;
        }));
        obj.FastSetDataProperty("waitExit", new ClrFunction(engine, "waitExit", (_, args) =>
        {
            var timeout = ExtractOptionalTimeout(args.At(0), "process.waitExit");
            var res = proc.WaitExit(timeout);
            var jsRes = new JsObject(engine);
            jsRes.FastSetDataProperty("exitCode", new JsNumber(res.ExitCode));
            jsRes.FastSetDataProperty("stdout", new JsString(res.Stdout));
            jsRes.FastSetDataProperty("stderr", new JsString(res.Stderr));
            jsRes.FastSetDataProperty("timedOut", res.TimedOut ? JsBoolean.True : JsBoolean.False);
            return jsRes;
        }));
        return obj;
    }

    private static JsObject WrapMepSession(Engine engine, IMckMepSession session, CancellationToken scriptDeadline)
    {
        var obj = new JsObject(engine);
        obj.FastSetDataProperty("request", new ClrFunction(engine, "request", (_, args) =>
        {
            var method = args.At(0).IsString() ? args.At(0).AsString() : "";
            var paramsJson = args.Length > 1 && !args.At(1).IsUndefined() ? SerializeJsValueToJson(args.At(1), scriptDeadline) : "{}";
            var responseJson = session.Request(method, paramsJson);
            using var doc = JsonDocument.Parse(responseJson);
            return JsonElementToJsValue(engine, doc.RootElement);
        }));
        obj.FastSetDataProperty("notify", new ClrFunction(engine, "notify", (_, args) =>
        {
            var method = args.At(0).IsString() ? args.At(0).AsString() : "";
            var paramsJson = args.Length > 1 && !args.At(1).IsUndefined() ? SerializeJsValueToJson(args.At(1), scriptDeadline) : "{}";
            session.Notify(method, paramsJson);
            return JsValue.Undefined;
        }));
        obj.FastSetDataProperty("close", new ClrFunction(engine, "close", (_, args) =>
        {
            var graceMs = 5000;
            if (args.At(0).IsObject())
            {
                var g = args.At(0).AsObject().Get("graceMs");
                if (g.IsNumber()) graceMs = (int)g.AsNumber();
            }
            var res = session.Close(graceMs);
            var jsRes = new JsObject(engine);
            jsRes.FastSetDataProperty("exitCode", new JsNumber(res.ExitCode));
            jsRes.FastSetDataProperty("clean", res.Clean ? JsBoolean.True : JsBoolean.False);
            jsRes.FastSetDataProperty("timedOut", res.TimedOut ? JsBoolean.True : JsBoolean.False);
            jsRes.FastSetDataProperty("stderr", new JsString(res.Stderr));
            return jsRes;
        }));
        return obj;
    }

    private static int? ExtractOptionalTimeout(JsValue arg, string opName)
    {
        if (arg.IsUndefined() || arg.IsNull())
            return null;

        if (!arg.IsNumber())
            throw new MckSandboxRefusedException($"{opName}: timeoutMs must be a positive finite number.");

        var raw = arg.AsNumber();
        if (!double.IsFinite(raw) || raw <= 0)
            throw new MckSandboxRefusedException($"{opName}: timeoutMs must be a positive finite number (got {raw}).");

        return raw >= int.MaxValue ? int.MaxValue : (int)raw;
    }

    private const int DefaultMaxPayloadBytes = 16 * 1024 * 1024;
    private const int DefaultMaxStringListItems = 4096;
    private const int DefaultMaxStringListChars = 1024 * 1024;

    private static TargetIdentity ExtractTarget(JsValue arg, TargetIdentity fallback, CancellationToken ct)
    {
        if (!arg.IsObject())
            return fallback;

        var obj = arg.AsObject();
        var kindStr = obj.Get("kind").IsString() ? obj.Get("kind").AsString() : fallback.Kind.WireValue;
        var kind = TargetKind.TryParse(kindStr, out var parsedKind, out _) ? parsedKind : fallback.Kind;
        var pathVal = obj.Get("path");
        var path = pathVal.IsString() ? pathVal.AsString() : fallback.PathOrNull;
        var nameVal = obj.Get("name");
        var name = nameVal.IsString() ? nameVal.AsString() : fallback.Name;
        var argsVal = obj.Get("args");
        var args = argsVal.IsArray() ? ExtractStringList(argsVal, ct) : fallback.ArgumentsList;
        return TargetIdentity.Create(kind, name, path, args);
    }

    private static IReadOnlyList<string> ExtractStringList(
        JsValue value,
        CancellationToken ct,
        int maxItems = DefaultMaxStringListItems,
        int maxTotalChars = DefaultMaxStringListChars)
    {
        if (!value.IsArray())
            return [];

        var arr = value.AsArray();
        if (arr.Length > (uint)maxItems)
            throw new MckSandboxRefusedException($"Argument list length ({arr.Length}) exceeds maximum limit ({maxItems}).");

        var length = (int)arr.Length;
        var result = new List<string>(length);
        var totalChars = 0L;
        for (uint i = 0; i < arr.Length; i++)
        {
            if (ct.IsCancellationRequested)
                throw new MckDriverTimeoutException("Argument list conversion exceeded script deadline.");

            var item = arr.Get(i);
            var text = item.IsString() ? item.AsString() : item.ToString();
            totalChars += text.Length;
            if (totalChars > maxTotalChars)
                throw new MckSandboxRefusedException($"Argument list exceeded maximum character budget ({maxTotalChars}).");
            result.Add(text);
        }
        return result;
    }

    private static byte[] ExtractBytes(
        JsValue value,
        CancellationToken ct,
        int maxBytes = DefaultMaxPayloadBytes)
    {
        if (ct.IsCancellationRequested)
            throw new MckDriverTimeoutException("Byte conversion exceeded script deadline.");

        if (value.IsUint8Array())
        {
            var raw = value.AsUint8Array();
            if (raw.Length > maxBytes)
                throw new MckSandboxRefusedException($"Byte payload length ({raw.Length}) exceeds maximum limit ({maxBytes} bytes).");
            return raw;
        }

        if (value.IsString())
        {
            var s = value.AsString();
            if (s.Length > maxBytes || Encoding.UTF8.GetByteCount(s) > maxBytes)
                throw new MckSandboxRefusedException($"String byte payload exceeds maximum limit ({maxBytes} bytes).");
            return Encoding.UTF8.GetBytes(s);
        }

        if (value.IsArray())
        {
            var arr = value.AsArray();
            if (arr.Length > (uint)maxBytes)
                throw new MckSandboxRefusedException($"Byte array length ({arr.Length}) exceeds maximum limit ({maxBytes} bytes).");

            var bytes = new byte[(int)arr.Length];
            for (uint i = 0; i < arr.Length; i++)
            {
                if ((i & 0xFFFu) == 0 && ct.IsCancellationRequested)
                    throw new MckDriverTimeoutException("Byte array conversion exceeded script deadline.");

                var elem = arr.Get(i);
                if (!elem.IsNumber())
                    throw new MckSandboxRefusedException($"Byte array element at index {i} must be a number.");

                var num = elem.AsNumber();
                if (!double.IsFinite(num))
                    throw new MckSandboxRefusedException($"Byte array element at index {i} must be a finite number.");

                bytes[i] = (byte)(int)num;
            }
            return bytes;
        }

        throw new MckSandboxRefusedException("Expected Uint8Array, byte array, or string for bytes.");
    }

    private static JsValue JsonElementToJsValue(Engine engine, JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => JsValue.Null,
            JsonValueKind.True => JsBoolean.True,
            JsonValueKind.False => JsBoolean.False,
            JsonValueKind.Number => new JsNumber(element.GetDouble()),
            JsonValueKind.String => new JsString(element.GetString() ?? ""),
            JsonValueKind.Array => BuildJsArray(engine, element),
            JsonValueKind.Object => BuildJsObject(engine, element),
            _ => JsValue.Null,
        };

    private static JsArray BuildJsArray(Engine engine, JsonElement element)
    {
        var items = new JsValue[element.GetArrayLength()];
        var i = 0;
        foreach (var item in element.EnumerateArray())
            items[i++] = JsonElementToJsValue(engine, item);
        return new JsArray(engine, items);
    }

    private static JsObject BuildJsObject(Engine engine, JsonElement element)
    {
        var obj = new JsObject(engine);
        foreach (var prop in element.EnumerateObject())
            obj.FastSetDataProperty(prop.Name, JsonElementToJsValue(engine, prop.Value));
        return obj;
    }

    private const int DefaultMaxSerializedBytes = 1024 * 1024;
    private const int DefaultMaxSerializedNodes = 16_384;

    private sealed class SerializationBudget(MemoryStream buffer, CancellationToken ct, int maxBytes, int maxNodes)
    {
        public readonly HashSet<object> ActiveAncestors = new(ReferenceEqualityComparer.Instance);
        private int _visitedNodes;

        public void CheckStep(Utf8JsonWriter writer, long additionalBytes = 0)
        {
            if (ct.IsCancellationRequested)
                throw new MckDriverTimeoutException("Driver serialization exceeded script deadline.");

            if (++_visitedNodes > maxNodes)
                throw new MckSandboxRefusedException($"Serialized payload exceeded maximum node limit ({maxNodes}).");

            var projected = buffer.Length + writer.BytesPending + additionalBytes;
            if (projected > maxBytes)
                throw new MckSandboxRefusedException($"Serialized payload exceeded maximum size limit ({maxBytes} bytes).");
        }
    }

    internal static string SerializeJsValueToJson(
        JsValue value,
        CancellationToken ct = default,
        int maxBytes = DefaultMaxSerializedBytes,
        int maxNodes = DefaultMaxSerializedNodes)
    {
        using var ms = new MemoryStream();
        using var writer = new Utf8JsonWriter(ms);
        var budget = new SerializationBudget(ms, ct, maxBytes, maxNodes);
        WriteJsValue(writer, value, depth: 0, budget);
        writer.Flush();
        if (ms.Length > maxBytes)
            throw new MckSandboxRefusedException($"Serialized payload exceeded maximum size limit ({maxBytes} bytes).");
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteJsValue(Utf8JsonWriter writer, JsValue value, int depth, SerializationBudget budget)
    {
        budget.CheckStep(writer);

        if (depth > 64)
            throw new MckSandboxRefusedException("Serialized payload exceeded maximum nesting depth (64).");

        if (value.IsNull() || value.IsUndefined())
        {
            writer.WriteNullValue();
        }
        else if (value.IsBoolean())
        {
            writer.WriteBooleanValue(value.AsBoolean());
        }
        else if (value.IsNumber())
        {
            var n = value.AsNumber();
            if (double.IsNaN(n) || double.IsInfinity(n))
                writer.WriteNullValue();
            else
                writer.WriteNumberValue(n);
        }
        else if (value.IsString())
        {
            var s = value.AsString();
            budget.CheckStep(writer, Encoding.UTF8.GetByteCount(s) + 2);
            writer.WriteStringValue(s);
        }
        else if (value.IsUint8Array())
        {
            var raw = value.AsUint8Array();
            var base64Bytes = ((long)raw.Length + 2L) / 3L * 4L + 2L;
            budget.CheckStep(writer, base64Bytes);
            writer.WriteStringValue(Convert.ToBase64String(raw));
        }
        else if (value.IsArray())
        {
            var arr = value.AsArray();
            if (!budget.ActiveAncestors.Add(arr))
                throw new MckSandboxRefusedException("Cannot serialize cyclic JavaScript array.");
            try
            {
                writer.WriteStartArray();
                for (uint i = 0; i < arr.Length; i++)
                    WriteJsValue(writer, arr.Get(i), depth + 1, budget);
                writer.WriteEndArray();
            }
            finally
            {
                budget.ActiveAncestors.Remove(arr);
            }
        }
        else if (value.IsObject())
        {
            var obj = value.AsObject();
            if (!budget.ActiveAncestors.Add(obj))
                throw new MckSandboxRefusedException("Cannot serialize cyclic JavaScript object.");
            try
            {
                writer.WriteStartObject();
                foreach (var key in obj.GetOwnPropertyKeys(Jint.Runtime.Types.String))
                {
                    var propName = key.AsString();
                    var propVal = obj.Get(propName);
                    if (!propVal.IsUndefined())
                    {
                        budget.CheckStep(writer, Encoding.UTF8.GetByteCount(propName) + 4);
                        writer.WritePropertyName(propName);
                        WriteJsValue(writer, propVal, depth + 1, budget);
                    }
                }
                writer.WriteEndObject();
            }
            finally
            {
                budget.ActiveAncestors.Remove(obj);
            }
        }
        else
        {
            var text = value.ToString();
            budget.CheckStep(writer, Encoding.UTF8.GetByteCount(text) + 2);
            writer.WriteStringValue(text);
        }
    }
}
