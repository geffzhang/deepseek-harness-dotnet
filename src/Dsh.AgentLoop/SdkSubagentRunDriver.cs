namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Sdk.Client;
using Dsh.Session;

/// <summary>
/// SDK 子代理的真子进程执行体（上游 <c>subagent-dsh-sdk/src/run.ts</c> 的
/// <c>startSdkRun</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这条链已经贯通。</b> 从 <see cref="SdkSubagentProvider.StartAsync"/> 拿到
/// <see cref="SdkRunSpec"/> 起：spawn 真子进程 → <c>initialize</c> 握手 → 订阅 <c>session.event</c>
/// → <c>session/working-directory/set</c>／<c>session/prompt</c>／<c>session/wait</c> →
/// 折叠最终助手输出与 <c>turn/end</c> 终局 → 有界的 <c>shutdown</c>＋stdin EOF→信号→强杀拆卸。
/// 传输复用 <see cref="SdkHarnessClient"/>（真 <see cref="System.Diagnostics.Process"/> +
/// NDJSON-RPC），启动参数复用 <see cref="SdkLaunchRules"/>。
/// </para>
/// <para>
/// <b>安全文案只由结构化事实合成。</b> 任何原始异常消息、stderr 尾部、子进程路径与凭据都只经
/// <see cref="SdkRunSpec.OnError"/> 传给宿主，模型可见诊断一律来自
/// <see cref="SdkSubagentFailure.FailureDiagnostic"/>；上游的 <c>settleRunResult</c>
/// 「永不 reject」契约由 <see cref="SettleAsync"/> 兑现。
/// </para>
/// <para>
/// <b>形状差：<c>dshBin</c> 必填。</b> 上游 SDK client 用 <c>import.meta.resolve</c> 找同版本
/// <c>@deepseek-ai/dsh</c>；.NET 宿主没有 Node 包解析，故真启动要求配置给出已存在的
/// <see cref="SdkRunSpec.DshBin"/>（JS 入口经 <c>node</c> 启动，原生可执行文件直接启动）。
/// 判据经 <paramref name="clientFactory"/> 注入脚本化真子进程，走的仍是同一个
/// <see cref="SdkHarnessClient"/> 与真实 stdio 管道。
/// </para>
/// </remarks>
public static class SdkSubagentRunDriver
{
    private const string AbortBeforeStart = "subagent request was aborted before the SDK child started";
    private const string AbortBeforeInitialize = "subagent cancelled before the SDK child initialized";

    /// <summary>把一次启动规格解析成确定的子进程启动参数（真部署入口）。</summary>
    /// <exception cref="SdkSubagentFailure">缺少已存在的 <c>dshBin</c>：<c>initialize/configuration</c>。</exception>
    public static SdkRuntimeLaunch ResolveLaunch(SdkRunSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (string.IsNullOrWhiteSpace(spec.DshBin) || !File.Exists(spec.DshBin))
        {
            throw SdkSubagentFailure.ConfigurationFailure(new FileNotFoundException(
                "subagent-dsh-sdk dshBin must name an existing executable file", spec.DshBin));
        }

        // Node 22 原生类型剥离可直接跑 .ts 入口（上游源码启动也是 node + bin.ts）。
        var isNodeScript = spec.DshBin.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
            || spec.DshBin.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase)
            || spec.DshBin.EndsWith(".cjs", StringComparison.OrdinalIgnoreCase)
            || spec.DshBin.EndsWith(".ts", StringComparison.OrdinalIgnoreCase);
        var command = isNodeScript ? "node" : spec.DshBin;
        var args = new List<string>();
        if (isNodeScript) args.Add(spec.DshBin);
        args.Add("--profile");
        args.Add(spec.Profile);
        foreach (var patch in spec.Patches)
        {
            args.Add("--patch");
            args.Add(patch);
        }

        var env = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in spec.Env) env[key] = value;
        env["DSH_HOME"] = spec.DshHome;

        return new SdkRuntimeLaunch(
            Command: command,
            Args: args,
            // 上游 launch.ts 的 cwd 是父目录（originCwd，仅用于解析相对路径），
            // processCwd 才是孩子进程的真实工作目录；本仓所有路径已在配置期绝对化。
            WorkingDirectory: spec.Cwd,
            Environment: () => env,
            Description: $"dsh profile \"{spec.Profile}\"",
            InitializeTimeoutMs: SdkLaunchRules.DefaultInitializeTimeoutMs,
            RequestTimeoutMs: null,
            ShutdownTimeoutMs: (long)spec.ShutdownTimeoutMs,
            DisposeEofGraceMs: (long)spec.DisposeEofGraceMs,
            DisposeGraceMs: (long)spec.DisposeGraceMs);
    }

    /// <summary>生产客户端工厂：真 <see cref="SystemSdkRuntimeProcessFactory"/> + 真 stdio。</summary>
    public static SdkHarnessClient CreateProductionClient(SdkRunSpec spec) =>
        new(ResolveLaunch(spec));

    /// <summary>单参数入口：直接作为 <see cref="SdkSubagentProvider"/> 的默认启动接缝。</summary>
    public static Task<SubagentRun> StartAsync(SdkRunSpec spec) => StartAsync(spec, null);

    /// <summary>
    /// 启动并发布一个 SDK 子进程运行；握手成功之后才返回句柄，失败时先收干净进程再抛安全事实。
    /// </summary>
    /// <param name="spec">由 <see cref="SdkSubagentProvider"/> 解析出的完整启动规格。</param>
    /// <param name="clientFactory">子进程工厂接缝；缺省用真 <see cref="CreateProductionClient"/>。</param>
    public static async Task<SubagentRun> StartAsync(
        SdkRunSpec spec,
        Func<SdkRunSpec, SdkHarnessClient>? clientFactory = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var cancellation = spec.Request?.CancellationToken ?? CancellationToken.None;
        if (cancellation.IsCancellationRequested)
        {
            throw new InvalidOperationException(AbortBeforeStart);
        }

        SdkHarnessClient client;
        try
        {
            client = (clientFactory ?? CreateProductionClient)(spec);
        }
        catch (SdkSubagentFailure)
        {
            throw;
        }
        catch (Exception error)
        {
            throw SdkSubagentFailure.ConfigurationFailure(error);
        }

        var cancelSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // ⚠️ 注册必须活到 run 拆卸，不能是 `using var`：握手结束之后调用方的
        // CancellationToken 仍会取消在飞会话（上游 request.signal 的 abort 监听）。
        var cancelled = false;
        void MarkCancelled()
        {
            cancelled = true;
            cancelSource.TrySetResult();
        }

        var registration = cancellation.CanBeCanceled
            ? cancellation.Register(MarkCancelled)
            : default;

        void Report(Exception error)
        {
            try
            {
                spec.OnError?.Invoke(error, SubagentStopReason.Error);
            }
            catch
            {
                // 宿主诊断槽不能替代子代理失败（同上游 reportFailure）。
            }
        }

        // 握手前子进程还没有公开：任何失败或取消都必须先把它收干净。
        var handshake = client.InitializeAsync(new SdkInitializeParams(
            spec.Cwd,
            spec.Route.Provider,
            spec.Route.Model,
            spec.Route.ReasoningEffort?.Value,
            spec.Route.MaxTokens));
        var abortedDuringHandshake = false;
        try
        {
            if (!await WaitOrCancelAsync(handshake, cancelSource.Task).ConfigureAwait(false))
            {
                abortedDuringHandshake = true;
                Observe(handshake);
                throw new OperationCanceledException(AbortBeforeInitialize);
            }
        }
        catch (OperationCanceledException) when (abortedDuringHandshake)
        {
            registration.Dispose();
            Exception? cleanupError = null;
            try { await client.CloseAsync().ConfigureAwait(false); }
            catch (Exception error) { cleanupError = error; }
            if (cleanupError is not null)
            {
                throw SdkSubagentOutcome.CancelledStartupRollbackFailure(cleanupError, Report);
            }
            throw new InvalidOperationException(AbortBeforeStart);
        }
        catch (Exception error)
        {
            registration.Dispose();
            Observe(handshake);
            Exception? cleanupError = null;
            try { await client.CloseAsync().ConfigureAwait(false); }
            catch (Exception closeError) { cleanupError = closeError; }
            if (cleanupError is not null)
            {
                throw SdkSubagentOutcome.StartupFailure(new AggregateException(error, cleanupError), Report);
            }
            throw SdkSubagentOutcome.StartupFailure(error, Report);
        }

        var runId = new SessionId(Guid.NewGuid().ToString());
        // 子进程的 wire 会话 id 只在子进程内可见，和父命名空间的 runId 分开。
        var childSessionId = "session-" + Guid.NewGuid().ToString("N");
        var fold = new SdkSubagentWireFold();
        var subscription = client.Subscribe(notification =>
            notification.Method == "session.event"
            && notification.Parameters["sessionId"] is JsonValue owner
            && owner.TryGetValue<string>(out var ownerId)
            && ownerId == childSessionId);

        var accepted = false;
        void Drain()
        {
            while (subscription.TryNext() is { } notification)
            {
                var envelope = SdkRunProjection.ValidatedSessionEvent(notification.Parameters["event"]);
                if (envelope is JsonObject typed)
                {
                    fold.Push(typed);
                }
            }
        }

        async Task RunTurnAsync()
        {
            await client.SetWorkingDirectoryAsync(childSessionId, spec.Cwd).ConfigureAwait(false);
            if (cancelled) return;
            await client.PromptAsync(childSessionId, EncodePrompt(spec.Request?.Prompt ?? [])).ConfigureAwait(false);
            accepted = true;
            await client.RequestAsync(
                "session/wait", new JsonObject { ["sessionId"] = childSessionId }).ConfigureAwait(false);
        }

        async Task<SubagentResult> SettleAsync()
        {
            string? diagnostic = null;
            try
            {
                try
                {
                    var turn = RunTurnAsync();
                    if (!await WaitOrCancelAsync(turn, cancelSource.Task).ConfigureAwait(false))
                    {
                        Observe(turn);
                    }
                }
                finally
                {
                    // wait 响应与已提交通知同管道保序；取消与传输失败也保留已收到的事件。
                    if (accepted) Drain();
                }

                if (cancelled)
                {
                    return new SubagentResult(fold.Collect() ?? [], SubagentStopReason.Aborted);
                }

                var outcome = SdkSubagentOutcome.WireChildOutcome(fold.LastReason);
                diagnostic = outcome.Diagnostic;
                return new SubagentResult(fold.Collect() ?? [], outcome.StopReason, null, diagnostic);
            }
            catch (Exception error)
            {
                var classified = SdkSubagentFailure.Classify(error, SdkFailureStage.SessionRun);
                diagnostic = SdkSubagentFailure.FailureDiagnostic(classified.Stage, classified.Category);
                Report(error);
                return new SubagentResult(fold.Collect() ?? [], SubagentStopReason.Error, null, diagnostic);
            }
            finally
            {
                subscription.Close();
            }
        }

        // 上游没有 wire 级 prompt cancel：先在局部结算结果，再走有界 shutdown + dispose 阶梯。
        return new SubagentRun(new SessionId(runId.Value), SettleAsync(), async () =>
        {
            MarkCancelled();
            try
            {
                await client.CloseAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                Report(error);
                throw new SdkSubagentFailure(SdkFailureStage.Shutdown, SdkFailureCategory.Unknown, error);
            }
            finally
            {
                registration.Dispose();
            }
        });
    }

    /// <summary>把本仓内容块投影成 SDK wire 内容块；不支持的块类型当场拒，绝不静默丢弃。</summary>
    internal static JsonArray EncodePrompt(IReadOnlyList<ContentBlock> prompt)
    {
        var array = new JsonArray();
        foreach (var block in prompt)
        {
            switch (block)
            {
                case TextBlock text:
                    JsonNode textBlock = new JsonObject { ["type"] = ContentBlockTypes.Text, ["text"] = text.Text };
                    array.Add(textBlock);
                    break;
                case ReasoningBlock reasoning:
                    JsonNode reasoningBlock = new JsonObject
                    {
                        ["type"] = ContentBlockTypes.Reasoning,
                        ["text"] = reasoning.Text,
                    };
                    array.Add(reasoningBlock);
                    break;
                default:
                    throw new ArgumentException(
                        $"unsupported content block type for SDK child prompt: {block.Type}", nameof(prompt));
            }
        }
        return array;
    }

    /// <summary>等待任务或取消先到；取消胜出时为失败任务挂异常观察器。</summary>
    private static async Task<bool> WaitOrCancelAsync(Task work, Task cancel)
    {
        if (work.IsCompleted)
        {
            await work.ConfigureAwait(false);
            return true;
        }
        if (cancel.IsCompleted) return false;

        var winner = await Task.WhenAny(work, cancel).ConfigureAwait(false);
        if (winner == work)
        {
            await work.ConfigureAwait(false);
            return true;
        }
        Observe(work);
        return false;
    }

    private static void Observe(Task task) =>
        _ = task.ContinueWith(static finished => _ = finished.Exception,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
}

/// <summary>
/// 对子进程 <c>session.event</c> wire 信封逐条折叠出最终助手输出与最后一个回合终点
/// （上游 <c>AssistantOutputFold</c> + <c>sdkChildOutcome(lastEnd)</c> 的接收端）。
/// </summary>
public sealed class SdkSubagentWireFold
{
    private IReadOnlyList<ContentBlock>? _message;
    private readonly List<string> _partial = [];

    /// <summary>最近一条 <c>turn/end</c> 的 reason 信封；没有回合时为 <see langword="null"/>。</summary>
    public JsonObject? LastReason { get; private set; }

    /// <summary>折叠一条已经过 <see cref="SdkRunProjection.ValidatedSessionEvent"/> 校验的事件。</summary>
    public void Push(JsonObject envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (envelope["type"] is not JsonValue typeValue
            || !typeValue.TryGetValue<string>(out var type))
        {
            return;
        }

        if (type == "assistant/message" && envelope["data"] is JsonObject messageData)
        {
            if ((messageData["message"] as JsonObject)?["content"] is JsonArray content)
            {
                var blocks = DecodeContent(content);
                if (blocks.Count > 0) _message = blocks;
            }
            PushText(JoinWireStreamText(messageData["stream"] as JsonArray));
        }
        else if (type == "assistant/attempt" && envelope["data"] is JsonObject attemptData)
        {
            PushText(JoinWireStreamText(attemptData["stream"] as JsonArray));
        }
        else if (type == "turn/end" && envelope["data"] is JsonObject endData
            && endData["reason"] is JsonObject reason)
        {
            LastReason = reason;
        }
    }

    /// <summary>追加流式文本回退（空段是空操作）。</summary>
    public void PushText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > 0) _partial.Add(text);
    }

    /// <summary>最后一条非空助手消息；否则累积流式文本；都没有时 <see langword="null"/>。</summary>
    public IReadOnlyList<ContentBlock>? Collect()
    {
        if (_message is not null) return _message;
        var text = string.Concat(_partial);
        return text.Length > 0 ? [new TextBlock(text)] : null;
    }

    private static List<ContentBlock> DecodeContent(JsonArray content)
    {
        var blocks = new List<ContentBlock>(content.Count);
        foreach (var node in content)
        {
            if (node is not JsonObject item
                || item["type"] is not JsonValue typeValue
                || !typeValue.TryGetValue<string>(out var kind))
            {
                continue;
            }
            switch (kind)
            {
                case ContentBlockTypes.Text when item["text"] is JsonValue text && text.TryGetValue<string>(out var value):
                    blocks.Add(new TextBlock(value));
                    break;
                case ContentBlockTypes.Reasoning when item["text"] is JsonValue reasoning && reasoning.TryGetValue<string>(out var reasonText):
                    blocks.Add(new ReasoningBlock(reasonText));
                    break;
                case ContentBlockTypes.ToolCall
                    when item["id"] is JsonValue id && id.TryGetValue<string>(out var callId)
                        && item["name"] is JsonValue name && name.TryGetValue<string>(out var toolName)
                        && item["arguments"] is JsonValue args && args.TryGetValue<string>(out var arguments):
                    blocks.Add(new ToolCallBlock(new ToolCallId(callId), toolName, arguments));
                    break;
                case ContentBlockTypes.ToolAddition
                    when item["toolName"] is JsonValue addition && addition.TryGetValue<string>(out var added):
                    blocks.Add(new ToolAdditionBlock(added));
                    break;
                case ContentBlockTypes.ToolRemoval
                    when item["toolName"] is JsonValue removal && removal.TryGetValue<string>(out var removed):
                    blocks.Add(new ToolRemovalBlock(removed));
                    break;
            }
        }
        return blocks;
    }

    /// <summary>从流记录里只取 <c>text-chunks</c> 与 <c>text-delta</c>（对齐 <c>joinAssistantStreamText</c>）。</summary>
    private static string JoinWireStreamText(JsonArray? stream)
    {
        if (stream is null) return string.Empty;
        var parts = new List<string>();
        foreach (var node in stream)
        {
            if (node is not JsonObject record
                || record["type"] is not JsonValue typeValue
                || !typeValue.TryGetValue<string>(out var type))
            {
                continue;
            }
            if (type == "text-chunks" && record["texts"] is JsonArray texts)
            {
                foreach (var text in texts)
                {
                    if (text is JsonValue value && value.TryGetValue<string>(out var chunk)) parts.Add(chunk);
                }
            }
            else if (type == "chunk" && record["chunk"] is JsonObject chunk
                && chunk["type"] is JsonValue chunkType
                && chunkType.TryGetValue<string>(out var chunkKind)
                && chunkKind == "text-delta"
                && chunk["text"] is JsonValue delta
                && delta.TryGetValue<string>(out var deltaText))
            {
                parts.Add(deltaText);
            }
        }
        return string.Concat(parts);
    }
}
