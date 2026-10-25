namespace Dsh.TestSupport.Llm;

using System.Runtime.CompilerServices;
using Dsh.TestSupport.Fixtures;
using Dsh.TestSupport.Json;
using Dsh.TestSupport.Normalization;
using Microsoft.Extensions.AI;

/// <summary>
/// 用录制脚本顶替真实供应商的 <see cref="IChatClient"/>。**全程不需要 API Key。**
/// </summary>
/// <remarks>
/// <para>
/// 对应上游 <c>llm-replay</c> 的 <c>ReplayLlmAdapter</c>，但落点下沉了一层：上游替换的是
/// dsh 自己的 provider 接口，本仓替换的是 <see cref="IChatClient"/>——因为 dsh 迁移之后，
/// "供应商边界"就是 <see cref="IChatClient"/>。判据③要的正是这个。
/// </para>
/// <para>
/// <b>投影纪律（这是本类最要紧的决策）。</b>dsh 的 <c>StreamChunk</c> 与 M.E.AI 的
/// <c>AIContent</c> 不是同构的，硬翻会丢东西。所以每条 chunk **恰好**产出一个
/// <see cref="ChatResponseUpdate"/>，并且：
/// </para>
/// <list type="bullet">
/// <item><description>
/// <c>RawRepresentation</c> 恒为该 chunk 的原始 JSON 对象——**任何**投影都不如它忠实。
/// 想让"回放是否忠实"可验证，锚点必须是它，而不是某个投影结果。
/// </description></item>
/// <item><description>
/// <c>text-delta</c> / <c>reasoning-delta</c> 投影成 <c>TextContent</c> / <c>TextReasoningContent</c>，
/// 一个 delta 一个内容块。**不合并**：合并就把"真增量"（<c>C029</c>）这件事在回放层抹掉了，
/// 于是上游"首个 update 早于流结束"的断言会变成永远通过。
/// </description></item>
/// <item><description>
/// <c>tool-call-delta</c> 投影成 <c>FunctionCallContent</c>，但 <c>Arguments</c> **留空**，
/// 增量原文放在 <c>AdditionalProperties["dsh.argumentsDelta"]</c>。
/// 把半截 JSON 解析成参数字典是错的（半截 JSON 本来就不合法），
/// 而"每次 delta 都完整保留"正是 <c>N005</c> 要求的"不丢 Partial 快照"。
/// </description></item>
/// <item><description>
/// <c>block-start</c> / <c>block-end</c> **不投影标准内容**（只带 <c>RawRepresentation</c> 与
/// <c>dsh.blockType</c> / <c>dsh.blockIndex</c>）。理由是重复计数：
/// 块里的内容已经由前面的 delta 逐段投影过了，再投影一次会让累加型消费者看到两遍。
/// 想要完整块的人读 <c>block-end</c> 的 <c>RawRepresentation</c>。
/// </description></item>
/// </list>
/// <para>
/// <b>永不设置 <c>ConversationId</c>。</b> MAF 的 <c>ChatClientAgentOptions.ThrowOnChatHistoryProviderConflict</c>
/// 默认为 <see langword="true"/>：只要客户端回报了 <c>ConversationId</c>，同时配了 history provider 的
/// Agent 就会直接抛。回放客户端没有会话身份可回报，正好避开这个坑——但这条得写下来，
/// 否则将来有人"顺手补一个 id"就会炸在很远的地方。
/// </para>
/// </remarks>
public sealed class DshReplayChatClient : IChatClient
{
    private readonly List<ScriptCursor> _cursors = [];
    private ScriptCursor? _active;

    /// <summary>单脚本场景：构造即绑定。</summary>
    /// <param name="fixture">录制夹具。</param>
    public DshReplayChatClient(DshSessionFixture fixture)
    {
        ArgumentNullException.ThrowIfNull(fixture);

        _cursors.Add(new ScriptCursor(fixture, fixture.RecordedSessionId, bound: true));
        _active = _cursors[0];
    }

    /// <summary>多脚本场景：必须显式 <see cref="Bind"/> 之后才能调用。</summary>
    /// <param name="fixtures">按 <c>createdAt</c> 升序、父会话在前的录制夹具。</param>
    /// <remarks>
    /// <b>刻意不自动绑定。</b> 多脚本时"下一次调用属于哪个会话"只能由调用方从真实会话关联里给出；
    /// 靠内部猜（比如按顺序轮转）一旦猜错，症状是"某条流对不上"，而它会在离现场很远的地方爆出来。
    /// 宁可要求一次显式 <see cref="Bind"/>。
    /// </remarks>
    public DshReplayChatClient(IReadOnlyList<DshSessionFixture> fixtures)
    {
        ArgumentNullException.ThrowIfNull(fixtures);

        foreach (var fixture in fixtures)
        {
            _cursors.Add(new ScriptCursor(fixture, fixture.RecordedSessionId, bound: false));
        }

        if (_cursors.Count == 1)
        {
            _active = _cursors[0];
        }
    }

    /// <summary>已绑定的会话键。</summary>
    public IReadOnlyList<string> BoundSessions =>
        [.. _cursors.Where(cursor => cursor.Bound).Select(cursor => cursor.SessionKey)];

    /// <summary>录制脚本里的调用总数。</summary>
    public int TotalRecordedCalls => _cursors.Sum(cursor => cursor.Fixture.Entries.Count);

    /// <summary>已被消费的录制调用数。</summary>
    public int ConsumedCalls => _cursors.Sum(cursor => cursor.Cursor);

    /// <summary>
    /// 把下一份未绑定脚本绑到给定的**活会话键**上。
    /// </summary>
    /// <param name="liveSessionKey">实际运行中的会话标识（不是录制的 id）。</param>
    /// <returns>自身，便于链式调用。</returns>
    /// <exception cref="SessionLogFixtureException">没有可绑定的脚本，或该键已绑到别的脚本。</exception>
    public DshReplayChatClient Bind(string liveSessionKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(liveSessionKey);

        var existing = _cursors.FirstOrDefault(
            cursor => string.Equals(cursor.SessionKey, liveSessionKey, StringComparison.Ordinal));
        if (existing is not null)
        {
            _active = existing;
            return this;
        }

        var next = _cursors.FirstOrDefault(cursor => !cursor.Bound)
                   ?? throw new SessionLogFixtureException(
                       $"replay: no unbound script left for session '{liveSessionKey}' "
                       + $"({_cursors.Count} script(s) exist, all bound)");

        next.BindTo(liveSessionKey);
        _active = next;
        return this;
    }

    /// <summary>流式回放。</summary>
    /// <param name="messages">请求消息（回放不使用：提示词由场景决定，已录进脚本的是"回复"）。</param>
    /// <param name="options">请求选项（回放不使用）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>逐 chunk 的 update 序列。</returns>
    /// <exception cref="SessionLogFixtureException">未绑定脚本，或实际调用次数超过录制数量。</exception>
    /// <exception cref="DshReplayFailureException">录到的那次调用抛了。</exception>
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var entry = Current.Next();
        var state = new StreamState();

        if (entry is DshReplayEntry.Hang)
        {
            // "挂住"用来演练取消：无限等待，只有取消能把它结束掉。
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            yield break;
        }

        if (entry is DshReplayEntry.Fails fails)
        {
            foreach (var chunk in fails.Stream)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return ToUpdate(chunk, state);
            }

            throw new DshReplayFailureException(fails.Message, fails.Code, fails.Accepted);
        }

        foreach (var chunk in ((DshReplayEntry.Chunks)entry).Stream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return ToUpdate(chunk, state);
        }
    }

    /// <summary>非流式回放：把整条流跑完再按 M.E.AI 惯例聚合成一次响应。</summary>
    /// <param name="messages">请求消息。</param>
    /// <param name="options">请求选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>聚合后的响应。</returns>
    /// <remarks>
    /// 上游没有"非流式回放"这个概念（dsh 只有流）。这里按 M.E.AI 的惯例补上，
    /// 让不关心流式的消费方能直接用；<b>但聚合是有损的</b>——delta 边界会消失。
    /// 想断言 delta 边界必须走流式。
    /// </remarks>
    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in GetStreamingResponseAsync(messages, options, cancellationToken)
                           .ConfigureAwait(false))
        {
            updates.Add(update);
        }

        return updates.ToChatResponse();
    }

    /// <summary>取回自身（供 <c>IChatClient</c> 生态按服务类型探测）。</summary>
    /// <param name="serviceType">服务类型。</param>
    /// <param name="serviceKey">服务键。</param>
    /// <returns>请求 <see cref="IChatClient"/> 时返回自身，否则 <see langword="null"/>。</returns>
    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);

        return serviceKey is null && serviceType == typeof(IChatClient) ? this : null;
    }

    /// <summary>
    /// 断言每个脚本都被绑定、且每条录制调用都被消费过。
    /// </summary>
    /// <remarks>
    /// 这是**收尾**检查，不是运行期检查：录制比实际多（少调了几次）在运行期看不出来，
    /// 而它意味着夹具与场景已经脱节——那种"测试还是绿的、但其实只验了一半"的情况最难发现。
    /// 上游的原话是"把静默欠跑变成收尾时一句明确的话"。
    /// </remarks>
    /// <exception cref="SessionLogFixtureException">存在未绑定脚本或欠跑。</exception>
    public void AssertConsumed()
    {
        var problems = new List<string>();
        foreach (var cursor in _cursors)
        {
            if (!cursor.Bound)
            {
                problems.Add($"script for recorded session '{cursor.Fixture.RecordedSessionId}' was never bound");
                continue;
            }

            var total = cursor.Fixture.Entries.Count;
            if (cursor.Cursor < total)
            {
                problems.Add(
                    $"{cursor.SessionKey} consumed {cursor.Cursor}/{total} recorded call(s)");
            }
        }

        if (problems.Count > 0)
        {
            throw new SessionLogFixtureException(
                "replay fixtures are under-consumed: " + string.Join("; ", problems));
        }
    }

    /// <summary>释放。回放客户端不持有资源，这里只是为了满足接口。</summary>
    public void Dispose()
    {
    }

    private ScriptCursor Current =>
        _active ?? throw new SessionLogFixtureException(
            "replay: no script is bound; multi-session scenarios must call Bind(liveSessionKey) first");

    /// <summary>一条 chunk → 一个 update。</summary>
    /// <param name="raw">chunk 原文。</param>
    /// <param name="state">本流的会话内状态（工具名记忆）。</param>
    private static ChatResponseUpdate ToUpdate(JsonValue raw, StreamState state)
    {
        if (raw is not JsonObject chunk || chunk.GetString("type") is not { } type)
        {
            throw new SessionLogFixtureException("replay chunk must be an object with a type");
        }

        // Role 恒为 assistant：录到的流本来就是 assistant 侧输出。
        var update = new ChatResponseUpdate
        {
            Role = ChatRole.Assistant,
            RawRepresentation = raw,
        };

        update.AdditionalProperties = new AdditionalPropertiesDictionary { ["dsh.chunkType"] = type };

        switch (type)
        {
            case "text-delta":
                update.Contents.Add(new TextContent(chunk.GetString("text") ?? string.Empty));
                break;

            case "reasoning-delta":
                update.Contents.Add(new TextReasoningContent(chunk.GetString("text") ?? string.Empty));
                break;

            case "tool-call-delta":
            {
                var callId = chunk.GetString("id") ?? string.Empty;
                var name = chunk.GetString("name");

                // dsh 只在工具调用的**第一个** delta 上带 name；后续 delta 只有 id 与参数增量。
                // M.E.AI 的 FunctionCallContent 要求 name 非空，所以必须记住同一个 id 见过的名字——
                // 不记就只能填 ""，那会凭空造出一个叫空字符串的工具，比报错更难查。
                if (name is not null)
                {
                    state.ToolCallNames[callId] = name;
                }
                else if (!state.ToolCallNames.TryGetValue(callId, out name))
                {
                    name = string.Empty;
                }

                // 参数保持为空：这一段只是增量，半截 JSON 不是参数。
                var call = new FunctionCallContent(callId, name, arguments: null);
                call.AdditionalProperties = new AdditionalPropertiesDictionary
                {
                    ["dsh.argumentsDelta"] = chunk.GetString("argumentsDelta") ?? string.Empty,
                    ["dsh.index"] = chunk.GetNumber("index")?.RawText,
                };
                update.Contents.Add(call);
                break;
            }

            case "usage":
            {
                // 原始 usage 一并挂上：UsageDetails 是**投影**，dsh 的 cacheWriteTokens 在里面没有位置，
                // 靠这份原始 JSON 才不丢。想要"一分不差"就去读它。
                var content = new UsageContent(MapUsage(chunk.GetObject("usage")))
                {
                    AdditionalProperties = new AdditionalPropertiesDictionary
                    {
                        ["dsh.usage"] = chunk.Get("usage"),
                    },
                };
                update.Contents.Add(content);
                break;
            }

            case "finish":
                update.FinishReason = MapFinishReason(chunk.GetObject("reason"));
                break;

            case "block-start":
                update.AdditionalProperties["dsh.blockType"] = chunk.GetString("blockType");
                update.AdditionalProperties["dsh.index"] = chunk.GetNumber("index")?.RawText;
                break;

            case "block-end":
                // 完整块只挂在 RawRepresentation 上，不重复投影成标准内容（见类注释）。
                update.AdditionalProperties["dsh.index"] = chunk.GetNumber("index")?.RawText;
                break;

            default:
                throw new SessionLogFixtureException($"replay chunk type '{type}' is not known");
        }

        return update;
    }

    /// <summary>
    /// dsh <c>TokenUsage</c> → M.E.AI <see cref="UsageDetails"/>。
    /// </summary>
    /// <remarks>
    /// <b>这里有一处必须讲清的语义差</b>：dsh 的计数是**互斥**的——<c>inputTokens</c> 只含未命中缓存的部分，
    /// 计费输入 = <c>inputTokens</c> + <c>cacheReadTokens</c> + <c>cacheWriteTokens</c>。
    /// 而 M.E.AI 的 <c>InputTokenCount</c> 是"输入总量"、<c>CachedInputTokenCount</c> 只是它的子集。
    /// 所以映射必须做加法，否则每个用过缓存的回合都会少算输入 token，
    /// 症状是"用量统计与上游对不上"——而且只在有缓存命中时才出现。
    /// </remarks>
    private static UsageDetails MapUsage(JsonObject? usage)
    {
        if (usage is null)
        {
            return new UsageDetails();
        }

        var uncached = ReadLong(usage, "inputTokens");
        var output = ReadLong(usage, "outputTokens");
        var cacheRead = ReadLong(usage, "cacheReadTokens");
        var cacheWrite = ReadLong(usage, "cacheWriteTokens");

        var details = new UsageDetails
        {
            InputTokenCount = uncached + cacheRead + cacheWrite,
            OutputTokenCount = output,
            CachedInputTokenCount = usage.ContainsKey("cacheReadTokens") ? cacheRead : (long?)null,
            ReasoningTokenCount = usage.ContainsKey("reasoningTokens")
                ? ReadLong(usage, "reasoningTokens")
                : (long?)null,
        };

        details.TotalTokenCount = usage.ContainsKey("totalTokens")
            ? ReadLong(usage, "totalTokens")
            : details.InputTokenCount + output;

        return details;
    }

    /// <summary>
    /// dsh 的 <c>FinishReason.kind</c> → M.E.AI 的 <see cref="ChatFinishReason"/>。
    /// </summary>
    /// <remarks>
    /// <c>aborted</c> / <c>error</c> 在 M.E.AI 里**没有对应物**。这里返回 <see langword="null"/>
    /// 而不是硬塞一个 <see cref="ChatFinishReason.Stop"/>：把那两种当成正常结束，
    /// 会让"中途被取消"看起来像"正常说完"，是最坏的一种安静错误。
    /// 需要区分这两种的消费方应读 <c>RawRepresentation</c>。
    /// </remarks>
    private static ChatFinishReason? MapFinishReason(JsonObject? reason) =>
        reason?.GetString("kind") switch
        {
            "stop" => ChatFinishReason.Stop,
            "tool-calls" => ChatFinishReason.ToolCalls,
            "max-tokens" => ChatFinishReason.Length,
            _ => null,
        };

    private static long ReadLong(JsonObject usage, string key) =>
        usage.GetNumber(key) is { } number && number.TryGetInt64(out var value) ? value : 0L;

    /// <summary>一次流调用内部的会话状态。</summary>
    /// <remarks>
    /// 只在一次 <c>stream()</c> 内有效：跨调用复用会把上一次的工具名泄漏到下一次，
    /// 而那种错误看起来像"工具名张冠李戴"，极难归因。
    /// </remarks>
    private sealed class StreamState
    {
        public Dictionary<string, string> ToolCallNames { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>一份脚本的消费游标。</summary>
    private sealed class ScriptCursor(DshSessionFixture fixture, string sessionKey, bool bound)
    {
        public DshSessionFixture Fixture { get; } = fixture;

        public string SessionKey { get; private set; } = sessionKey;

        public int Cursor { get; private set; }

        /// <summary>是否已绑定到某个**活**会话。未绑定的脚本不允许出流。</summary>
        public bool Bound { get; private set; } = bound;

        public void BindTo(string liveSessionKey)
        {
            SessionKey = liveSessionKey;
            Bound = true;
        }

        public DshReplayEntry Next()
        {
            if (Cursor >= Fixture.Entries.Count)
            {
                throw new SessionLogFixtureException(
                    $"replay: {SessionKey} asked for call {Cursor + 1} "
                    + $"but its script has only {Fixture.Entries.Count}; re-record the scenario");
            }

            return Fixture.Entries[Cursor++];
        }
    }
}
