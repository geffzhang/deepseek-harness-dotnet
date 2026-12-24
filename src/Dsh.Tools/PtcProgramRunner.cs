using System.Globalization;

using Dsh.Ptc.Runtime;

namespace Dsh.Tools;

/// <summary>
/// 子进程侧可替换写槽的流（上游 <c>bootstrap.ts</c> 的 <c>PatchableStream</c>）。
/// </summary>
/// <remarks>
/// <b>形状差：</b> Node 直接覆写 <c>stream.write</c> 并在回调里保留可选编码参数；
/// 本仓用可替换的写入委托表达同一个槽，<c>callback</c> 以异步任务模拟
/// <c>queueMicrotask</c>，即使日志预算丢弃该次写入也照样回调。
/// </remarks>
public sealed class PtcProgramStream
{
    private Func<string, Action?, bool> _write;

    public PtcProgramStream(Func<string, Action?, bool>? write = null) =>
        _write = write ?? ((_, _) => true);

    internal Func<string, Action?, bool> CurrentWriter => _write;

    public bool Write(string text, Action? callback = null) => _write(text, callback);

    internal void Patch(Func<string, Action?, bool> write) => _write = write;

    internal void Restore(Func<string, Action?, bool> original) => _write = original;
}

/// <summary>
/// 子进程侧五方法 console（上游 <c>bootstrap.ts</c> 的 <c>makeConsoleShim</c>）。
/// </summary>
/// <remarks>
/// 只暴露 log/info/warn/error/debug 五级；非字符串参数按有界的 inspect 风格渲染，
/// 与上游 <c>util.inspect({ depth: 4, maxArrayLength: 100, maxStringLength: 10_000 })</c>
/// 的可观察输出对齐。
/// </remarks>
public sealed class PtcProgramConsole
{
    private const int MaxStringLength = 10_000;
    private const int MaxArrayLength = 100;
    private const int MaxDepth = 4;
    private readonly Action<string> _push;

    public PtcProgramConsole(PtcLogBuffer logs)
    {
        ArgumentNullException.ThrowIfNull(logs);
        _push = logs.Push;
    }

    /// <summary>按自定义文本汇入口构造 console（持久 REPL 据此把输出路由到当前活跃求值）。</summary>
    public PtcProgramConsole(Action<string> push)
    {
        ArgumentNullException.ThrowIfNull(push);
        _push = push;
    }

    public void Log(params object?[] args) => Write(args);
    public void Info(params object?[] args) => Write(args);
    public void Warn(params object?[] args) => Write(args);
    public void Error(params object?[] args) => Write(args);
    public void Debug(params object?[] args) => Write(args);

    private void Write(object?[] args) => _push(string.Join(' ', args.Select(RenderArg)));

    private static string RenderArg(object? value, int depth = 0) => value switch
    {
        null => "undefined",
        string text => Bound(text),
        PtcJsonString jsonString => Bound(jsonString.Value),
        PtcJsonNull => "null",
        PtcJsonBool boolean => boolean.Value ? "true" : "false",
        PtcJsonNumber number => number.Value.ToString("R", CultureInfo.InvariantCulture),
        PtcJsonArray array => depth >= MaxDepth ? "[ ... ]"
            : "[ " + string.Join(", ", array.Items.Take(MaxArrayLength).Select(item => RenderArg(item, depth + 1))) + " ]",
        PtcJsonObject obj => depth >= MaxDepth ? "{ ... }"
            : "{ " + string.Join(", ", obj.Entries.Take(MaxArrayLength)
                .Select(entry => $"{entry.Key}: {RenderArg(entry.Value, depth + 1)}")) + " }",
        _ => Bound(value.ToString() ?? string.Empty),
    };

    private static string Bound(string text) =>
        text.Length > MaxStringLength ? text[..MaxStringLength] : text;
}

/// <summary>流写入捕获与恢复（上游 <c>bootstrap.ts</c> 的 <c>captureStreamWrites</c>）。</summary>
public static class PtcProgramCapture
{
    /// <summary>
    /// 把流写入重定向到日志缓冲；返回的句柄可恢复原写槽（子进程内通常不恢复，
    /// patch 在整个 worker 生命周期内保持安装）。
    /// </summary>
    public static IDisposable CaptureStreamWrites(PtcLogBuffer logs, PtcProgramStream stream)
    {
        ArgumentNullException.ThrowIfNull(logs);
        return CaptureStreamWrites(logs.Push, stream);
    }

    /// <summary>把流写入交给自定义文本汇入口（持久 REPL 的汇入口只把文本推给当前活跃求值）。</summary>
    public static IDisposable CaptureStreamWrites(Action<string> sink, PtcProgramStream stream)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(stream);
        var original = stream.CurrentWriter;
        stream.Patch((text, callback) =>
        {
            sink(text);
            if (callback is not null) _ = Task.Run(callback);
            return true;
        });
        return new RestoreHandle(stream, original);
    }

    private sealed class RestoreHandle(PtcProgramStream stream, Func<string, Action?, bool> original) : IDisposable
    {
        public void Dispose() => stream.Restore(original);
    }
}

/// <summary>子进程启动载荷（上游 <c>ProgramBootData</c> 的端口可见面）。</summary>
public sealed record PtcProgramBoot(
    int MaxOutputBytes,
    IReadOnlyList<PtcNamespaceDeclaration> Namespaces,
    string Code = "");

/// <summary>
/// 程序求值接缝（上游 <c>AsyncFunction</c> 构造与 <c>await fn(...)</c>）。
/// </summary>
/// <remarks>
/// <b>形状差：</b> C# 不内嵌 JS/Python 解释器；程序体由宿主注入的求值器执行，
/// 编排层只负责日志预算、console/流捕获、绑定代理与终局 <c>done</c> 报文。
/// </remarks>
public interface IPtcProgramEvaluator
{
    Task<PtcJsonValue?> EvaluateAsync(
        PtcProgramBoot boot,
        PtcProgramConsole console,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue?, Task<PtcJsonValue>>>> namespaces,
        PtcProgramStream stdout,
        PtcProgramStream stderr);
}

/// <summary>
/// 子进程侧一次运行的完整编排（上游 <c>bootstrap.ts</c> 的 <c>runProgram</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>恰好一条终局 <c>done</c>：</b> 先装日志缓冲与 stdout/stderr 捕获，再接绑定回复路由，
/// 求值成功走 <c>PrepareCompletion</c>、抛错走 <c>PrepareException</c>，两者都按日志之后的
/// 剩余预算裁定并只发一次 <c>done</c>。
/// </para>
/// <para>
/// <b>形状差：</b> 不构造 strict-mode <c>AsyncFunction</c>，程序体由 <see cref="IPtcProgramEvaluator"/>
/// 注入；流捕获按上游语义在 worker 生命周期内保持安装，不作为本方法的清理动作。
/// </para>
/// </remarks>
public static class PtcProgramRunner
{
    public static async Task<PtcJsonObject> RunAsync(
        IPtcProgramPort port,
        PtcProgramBoot boot,
        IPtcProgramEvaluator evaluator,
        PtcProgramStream stdout,
        PtcProgramStream stderr)
    {
        ArgumentNullException.ThrowIfNull(port);
        ArgumentNullException.ThrowIfNull(boot);
        ArgumentNullException.ThrowIfNull(evaluator);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        var logs = new PtcLogBuffer(
            boot.MaxOutputBytes,
            text => port.PostMessage(Frame(("type", new PtcJsonString("log")), ("text", new PtcJsonString(text)))),
            () => port.PostMessage(Frame(("type", new PtcJsonString("output-limit")))));
        PtcProgramCapture.CaptureStreamWrites(logs, stdout);
        PtcProgramCapture.CaptureStreamWrites(logs, stderr);

        var pending = new Dictionary<long, PtcPendingCall>();
        PtcProgramBindings.WireReplies(port, pending);
        var counter = new PtcCallIdCounter();
        var errorClasses = PtcProgramBindings.MakeBindingErrorClasses(boot.Namespaces);
        var namespaces = PtcProgramBindings.MakeNamespaces(boot.Namespaces, port, pending, errorClasses, counter);
        var console = new PtcProgramConsole(logs);

        var entries = new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
        {
            ["type"] = new PtcJsonString("done"),
        };
        try
        {
            var value = await evaluator.EvaluateAsync(boot, console, namespaces, stdout, stderr).ConfigureAwait(false);
            var fragment = PtcProgramOutput.PrepareCompletion(value, logs.RemainingOutputBytes(), boot.MaxOutputBytes);
            if (fragment.Value is not null) entries["value"] = new PtcJsonArray(fragment.Value.ToArray());
            if (fragment.Error is not null) entries["error"] = Failure(fragment.Error);
        }
        catch (Exception error)
        {
            var fragment = PtcProgramOutput.PrepareException(error.Message, logs.RemainingOutputBytes(), boot.MaxOutputBytes);
            if (fragment.Error is not null) entries["error"] = Failure(fragment.Error);
        }

        var done = new PtcJsonObject(entries);
        port.PostMessage(done);
        return done;
    }

    private static PtcJsonObject Failure(PtcRunFailure failure) =>
        Frame(
            ("kind", new PtcJsonString(failure.Kind switch
            {
                PtcFailureKind.Exception => "exception",
                PtcFailureKind.InvalidOutput => "invalid-output",
                _ => "output-limit",
            })),
            ("message", new PtcJsonString(failure.Message)));

    private static PtcJsonObject Frame(params (string Key, PtcJsonValue Value)[] entries)
    {
        var map = new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal);
        foreach (var (key, value) in entries) map[key] = value;
        return new PtcJsonObject(map);
    }
}
