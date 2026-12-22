namespace Dsh.Tools;

/// <summary>子进程侧原生输出流的可写槽（上游 <c>PatchableStream</c>）。</summary>
public interface IProgramOutputStream
{
    bool Write(string text);
}

/// <summary>子程序可见的宿主端口（上游 <c>BootstrapPort</c>）。</summary>
public interface IProgramPort
{
    void PostMessage(PtcJsonValue message);

    void OnReply(Action<PtcJsonValue> listener);
}

/// <summary>程序执行体接缝；上游是 <c>runProgram</c>，本仓由调用方注入。</summary>
/// <remarks>
/// <b>形状差：不内嵌 JS/Python 解释器。</b> 上游子进程里真跑 type-stripped TypeScript；
/// 本仓的 PTC 执行体在宿主侧由 <c>Dsh.Tools</c> 的派发桥承担。这里只钉住「控制通道握手 →
/// 执行体 → 终端帧 → 收口」这条传输编排，执行体本身由接缝注入，下一刀再接真运行时。
/// </remarks>
public interface IProgramEvaluator
{
    Task<PtcJsonValue?> EvaluateAsync(
        PtcJsonValue bootData,
        IProgramPort port,
        IProgramOutputStream stdout,
        IProgramOutputStream stderr);
}

/// <summary>子进程的环境、原生输出流与退出码（上游 <c>ProgramProcess</c>）。</summary>
public sealed record ProgramProcessState
{
    public required Dictionary<string, string?> Env { get; set; }

    public required IProgramOutputStream Stdout { get; init; }

    public required IProgramOutputStream Stderr { get; init; }

    public object? ExitCode { get; set; }
}

/// <summary>
/// PTC 子进程入口：控制通道握手、启动帧校验、宿主回复派发与终端帧收口
/// （上游 <c>ptc-runtime-node/src/process.ts</c> 的 <c>runNodeMain</c> 与
/// <c>environment.ts</c> 的 <c>clearProgramEnvironment</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>先 <c>ready</c>、再 boot、最后 <c>done</c>。</b> 首帧必须是 <c>boot</c>；程序侧任何
/// <c>done</c> 之后的宿主回复都不再派发，但控制通道仍保持打开直到宿主关闭——宿主绑定回复
/// 可以与终端帧在同一条管道上竞速，早关会把迟到的回复误判成传输错误。
/// </para>
/// <para>
/// <b>protocol 失败在终端帧之后仍然要记；I/O 失败不记。</b> 上游 <c>if (!terminalSent || kind === 'protocol')</c>
/// 精确区分两者：终端帧之后坏帧仍是协议违规，而宿主主动断开是正常的收口路径。两条路径都以
/// <c>exitCode = 1</c> 暴露给进程观察者。
/// </para>
/// <para>
/// <b>形状差：host close 由显式信号承接。</b> Node 侧 <c>stream.once('close')</c> 在
/// <see cref="IJsonChannelTransport"/> 上没有对应事件；调用方传 <c>hostClosedSignal</c>，
/// 缺席时视为宿主已关闭（薄入口无需额外等待）。
/// </para>
/// </remarks>
public static class PtcChildProcess
{
    /// <summary>原生子进程启动需要的变量名（大小写不敏感，上游 <c>STARTUP_ENVIRONMENT_NAMES</c>）。</summary>
    public static readonly string[] StartupEnvironmentNames =
        ["PATH", "PATHEXT", "SYSTEMROOT", "WINDIR", "TEMP", "TMP"];

    /// <summary>清掉继承的凭据，只保留原生启动路径，并把程序可见环境换成一张新空表。</summary>
    public static void ClearProgramEnvironment(ProgramProcessState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        foreach (var key in state.Env.Keys
                     .Where(key => !StartupEnvironmentNames.Contains(key.ToUpperInvariant(), StringComparer.Ordinal))
                     .ToArray())
        {
            state.Env.Remove(key);
        }

        state.Env = new Dictionary<string, string?>(StringComparer.Ordinal);
    }

    /// <summary>跑一次子进程控制握手与收口。</summary>
    /// <param name="transport">继承的控制端点。</param>
    /// <param name="maxMessageBytes">宿主校验过的帧与排队写上限（本仓用 <see cref="double"/> 表达上游的整数校验面）。</param>
    /// <param name="state">子进程环境、输出流与退出码。</param>
    /// <param name="evaluator">程序执行体。</param>
    /// <param name="hostClosedSignal">宿主关闭信号；缺席时视为已关闭。</param>
    public static async Task RunNodeMainAsync(
        IJsonChannelTransport transport,
        double maxMessageBytes,
        ProgramProcessState state,
        IProgramEvaluator evaluator,
        Func<Task>? hostClosedSignal = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(evaluator);

        if (!double.IsFinite(maxMessageBytes) || maxMessageBytes <= 0 ||
            maxMessageBytes > uint.MaxValue || maxMessageBytes != Math.Floor(maxMessageBytes))
        {
            throw new ArgumentException("invalid control message limit", nameof(maxMessageBytes));
        }

        ClearProgramEnvironment(state);

        var boot = new TaskCompletionSource<PtcJsonValue>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hostClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var listeners = new List<Action<PtcJsonValue>>();
        var pending = new HashSet<Task>();
        var started = false;
        var terminalSent = false;
        var failed = false;
        JsonChannel? channel = null;

        void SettleFailure(Exception error, JsonChannelFailureKind kind)
        {
            if (!terminalSent || kind == JsonChannelFailureKind.Protocol)
            {
                failed = true;
                boot.TrySetException(error);
                channel?.Close();
                state.ExitCode = 1;
            }
            hostClosed.TrySetResult();
        }

        void OnFrame(PtcJsonValue raw, int _)
        {
            if (!started)
            {
                started = true;
                if (raw is not PtcJsonObject obj ||
                    !obj.Entries.TryGetValue("type", out var kind) ||
                    kind is not PtcJsonString { Value: "boot" })
                {
                    boot.TrySetException(new InvalidOperationException("expected program boot frame"));
                    return;
                }

                boot.TrySetResult(obj.Entries.TryGetValue("data", out var data) ? data : new PtcJsonNull());
                return;
            }

            if (terminalSent) return;
            foreach (var listener in listeners.ToArray()) listener(raw);
        }

        void Post(PtcJsonValue message)
        {
            if (terminalSent) return;
            if (IsDone(message)) terminalSent = true;
            var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (pending) pending.Add(settled.Task);
            _ = ObserveAsync(channel!.SendAsync(message), settled);
        }

        async Task ObserveAsync(Task write, TaskCompletionSource settled)
        {
            try
            {
                await write.ConfigureAwait(false);
                settled.TrySetResult();
            }
            catch
            {
                failed = true;
                channel?.Close();
                state.ExitCode = 1;
                hostClosed.TrySetResult();
                settled.TrySetResult();
            }
            finally
            {
                lock (pending) pending.Remove(settled.Task);
            }
        }

        channel = new JsonChannel(transport, (int)maxMessageBytes, OnFrame, SettleFailure);
        var port = new ProgramPort(Post, listener => listeners.Add(listener));
        try
        {
            await channel.SendAsync(new PtcJsonObject(new Dictionary<string, PtcJsonValue>
            {
                ["type"] = new PtcJsonString("ready"),
            })).ConfigureAwait(false);

            var bootData = await boot.Task.ConfigureAwait(false);
            await evaluator.EvaluateAsync(bootData, port, state.Stdout, state.Stderr).ConfigureAwait(false);

            while (true)
            {
                Task[] snapshot;
                lock (pending) snapshot = [.. pending];
                if (snapshot.Length == 0) break;
                await Task.WhenAll(snapshot).ConfigureAwait(false);
            }

            await channel.DrainAsync().ConfigureAwait(false);
            var signal = hostClosedSignal?.Invoke() ?? Task.CompletedTask;
            await signal.ConfigureAwait(false);
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            channel.Close();
            if (failed) state.ExitCode = 1;
        }
    }

    private static bool IsDone(PtcJsonValue message) =>
        message is PtcJsonObject obj &&
        obj.Entries.TryGetValue("type", out var kind) &&
        kind is PtcJsonString { Value: "done" };

    private sealed class ProgramPort(Action<PtcJsonValue> post, Action<Action<PtcJsonValue>> onReply) : IProgramPort
    {
        public void PostMessage(PtcJsonValue message) => post(message);

        public void OnReply(Action<PtcJsonValue> listener) => onReply(listener);
    }
}
