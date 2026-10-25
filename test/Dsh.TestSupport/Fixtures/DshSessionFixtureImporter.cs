namespace Dsh.TestSupport.Fixtures;

using Dsh.TestSupport.Json;
using Dsh.TestSupport.Normalization;

/// <summary>
/// 从 dsh 的会话 JSONL 派生本仓的回放夹具。
/// </summary>
/// <remarks>
/// <para>
/// 移植自 <c>packages/test-support/llm-replay/src/index.ts</c> 的
/// <c>deriveReplayScript</c> + <c>deriveScriptFromFixture</c>。
/// </para>
/// <para>
/// <b>要先理解的一件事实：上游根本没有"请求／响应"式的录放夹具。</b>
/// 它的回放夹具就是**会话日志本身**——因为日志里每一次 Assistant 结算都原样保存了模型吐出的
/// 完整 chunk 流。所以"录制"= 跑一遍并留下 <c>session.jsonl</c>，"回放"= 从那份日志里把流挖出来
/// 按顺序重放。这个设计的好处是零额外产物、且录的东西一定是真跑过的；代价是日志里没写的东西
/// 永远回放不出来（见下面的拒绝规则）。
/// </para>
/// <para>
/// <b>两条派生规则：</b>
/// </para>
/// <list type="number">
/// <item><description>
/// 每个 <c>assistant/message</c> / <c>assistant/attempt</c> 的 <c>data.stream</c> 展开成一条
/// <see cref="DshReplayEntry.Chunks"/>。同一个 turn/step 可以有多条（循环重试）。
/// <b>流必须以 <c>finish</c> 结尾</b>——没有 <c>finish</c> 说明那次调用抛了，
/// 而"抛"的回放需要显式的错误消息与错误码，日志里没有这些，所以只能拒绝。
/// </description></item>
/// <item><description>
/// 标了 <c>llmStreamCall: true</c> 的 <c>compaction/summary</c> 从它的 <c>rawOutput</c>
/// 合成一条"规范的成功流"：每个内容块是一对 <c>block-start</c> / <c>block-end</c>，
/// 有 <c>usage</c> 就补一条，最后补 <c>finish: stop</c>。
/// 这条是必要的：本地压缩调用也是一次真实的模型往返，不还原它，压缩之后的所有调用都会错位一格。
/// </description></item>
/// </list>
/// <para>
/// 空流（<c>chunks.length === 0</c>）**不产出条目**——上游的 <c>close()</c> 第一句就是这个判断。
/// 它不能省：一个只有空流的 attempt 若产出一条空条目，后续所有调用索引都会整体偏移。
/// </para>
/// </remarks>
public static class DshSessionFixtureImporter
{
    /// <summary>从一份会话 JSONL 派生回放夹具。</summary>
    /// <param name="rawLog">会话 JSONL 内容（持久化或已投影均可）。</param>
    /// <param name="primary">是否为父会话。</param>
    /// <returns>回放夹具。</returns>
    /// <exception cref="SessionLogFixtureException">
    /// 首条记录不是会话头、代次不合法、或有模型调用无法回放（流没以 <c>finish</c> 结尾）。
    /// </exception>
    public static DshSessionFixture Import(string rawLog, bool primary = true)
    {
        ArgumentNullException.ThrowIfNull(rawLog);

        var lines = new List<string>();
        foreach (var line in JsText.SplitOnLineFeed(rawLog))
        {
            if (!JsText.IsBlank(line))
            {
                lines.Add(line);
            }
        }

        if (lines.Count == 0 || JsonValue.Parse(lines[0]) is not JsonObject header
            || header.GetString("type") != "session")
        {
            throw new SessionLogFixtureException("session snapshot must start with a session header");
        }

        // 复用 SessionHeader 的校验而不是就地再写一遍：代次的围栏只能有一处，
        // 两处就会有一天悄悄分叉。
        var version = SessionHeader.SessionHeaderVersion(rawLog, "source Session snapshot");

        var entries = DeriveScript(lines);

        return new DshSessionFixture
        {
            RecordedSessionId = header.GetString("id") ?? string.Empty,
            CreatedAt = header.Get("createdAt") is JsonNumber createdAt
                        && createdAt.TryGetInt64(out var value)
                ? value
                : 0L,
            Primary = primary,
            Entries = entries,
            SourceFormatVersion = version,
        };
    }

    /// <summary>从一组会话 JSONL 派生一整套夹具，并把父会话排到最前。</summary>
    /// <param name="rawLogs">同一场景的会话日志，顺序任意。</param>
    /// <returns>按 <c>createdAt</c> 升序排列、且只有第一个带 <see cref="DshSessionFixture.Primary"/> 的夹具序列。</returns>
    /// <remarks>
    /// <para>
    /// 排序而不是沿用传入顺序，是因为<b>配对靠顺序</b>：回放时"第 N 个出现的活会话"绑定
    /// "第 N 个录制脚本"。录制时间是唯一可靠依据；传参顺序是调用方随手写的，靠它迟早出错。
    /// </para>
    /// <para>
    /// <see cref="DshSessionFixture.Primary"/> 在排序之后**重新标定**给最早的那个，
    /// 而不是认同调用方传进来的第一个：父会话总先发第一次模型调用，所以"最早"与"父"是同义词。
    /// 若两者冲突，以录制时间为准——时间来自日志，是证据；传参顺序是猜测。
    /// </para>
    /// <para>
    /// <c>createdAt</c> 相等时保留传入顺序（<c>OrderBy</c> 是稳定排序），不会随机化。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<DshSessionFixture> ImportMany(IReadOnlyList<string> rawLogs)
    {
        ArgumentNullException.ThrowIfNull(rawLogs);

        var staged = new List<DshSessionFixture>(rawLogs.Count);
        foreach (var rawLog in rawLogs)
        {
            staged.Add(Import(rawLog, primary: false));
        }

        var ordered = staged.OrderBy(fixture => fixture.CreatedAt).ToList();
        var result = new List<DshSessionFixture>(ordered.Count);
        for (var index = 0; index < ordered.Count; index++)
        {
            result.Add(index == 0 ? ordered[index] with { Primary = true } : ordered[index]);
        }

        return result;
    }

    /// <summary>把会话正文记录派生成一串回放条目。</summary>
    /// <param name="lines">非空行，第 0 条是会话头。</param>
    /// <returns>按录制顺序排列的条目。</returns>
    private static List<DshReplayEntry> DeriveScript(List<string> lines)
    {
        var script = new List<DshReplayEntry>();
        for (var index = 1; index < lines.Count; index++)
        {
            if (JsonValue.Parse(lines[index]) is not JsonObject record)
            {
                continue;
            }

            var type = record.GetString("type");
            if (type == "compaction/summary")
            {
                if (DeriveCompactionStream(record) is { } compacted)
                {
                    // 压缩流**不经过** finish 校验：它是从完整 rawOutput 合成的，
                    // 本来就以上游固定的 finish: stop 收尾。
                    script.Add(new DshReplayEntry.Chunks(compacted));
                }

                continue;
            }

            if (type is not ("assistant/message" or "assistant/attempt"))
            {
                continue;
            }

            if (record.Get("data") is not JsonObject data || data.Get("stream") is not { } stream)
            {
                continue;
            }

            var chunks = AssistantStreamExpander.Expand(stream);
            if (chunks.Count == 0)
            {
                continue;
            }

            if (!EndsWithFinish(chunks[^1]))
            {
                var turn = data.GetNumber("turn")?.RawText ?? "?";
                var step = data.GetNumber("step")?.RawText ?? "?";
                throw new SessionLogFixtureException(
                    $"llm-replay: model call {turn}/{step} ended without a finish chunk "
                    + "(a thrown stream); this scenario needs a replay.override.json sidecar");
            }

            script.Add(new DshReplayEntry.Chunks(chunks));
        }

        return script;
    }

    /// <summary>把一条标记为 LLM 流调用的 <c>compaction/summary</c> 合成成规范成功流。</summary>
    /// <param name="record">该条记录。</param>
    /// <returns>chunk 序列；未标记为 LLM 流调用时返回 <see langword="null"/>。</returns>
    private static List<JsonValue>? DeriveCompactionStream(JsonObject record)
    {
        if (record.Get("data") is not JsonObject data
            || data.Get("llmStreamCall") is not JsonBoolean { Value: true })
        {
            return null;
        }

        if (data.Get("rawOutput") is not JsonArray rawOutput)
        {
            throw new SessionLogFixtureException(
                "llm-replay: compaction/summary marks an LLM stream call without rawOutput");
        }

        var chunks = new List<JsonValue>();
        for (var index = 0; index < rawOutput.Count; index++)
        {
            if (rawOutput[index] is not JsonObject block || block.GetString("type") is not { } blockType)
            {
                throw new SessionLogFixtureException(
                    $"compaction rawOutput[{index}] must be a content block with a type");
            }

            // 一对 block-start / block-end 包住整块，而不是逐 delta：压缩流本来就是
            // "完整输出"而非"增量生成"，把块当原子吐才符合录制意图。
            chunks.Add(JsonObject.Create()
                .Set("type", new JsonString("block-start"))
                .Set("index", JsonNumber.FromInt64(index))
                .Set("blockType", new JsonString(blockType)));
            chunks.Add(JsonObject.Create()
                .Set("type", new JsonString("block-end"))
                .Set("index", JsonNumber.FromInt64(index))
                .Set("block", block));
        }

        if (data.Get("usage") is { } usage)
        {
            chunks.Add(JsonObject.Create()
                .Set("type", new JsonString("usage"))
                .Set("usage", usage));
        }

        chunks.Add(JsonObject.Create()
            .Set("type", new JsonString("finish"))
            .Set("reason", JsonObject.Create().Set("kind", new JsonString("stop"))));

        return chunks;
    }

    private static bool EndsWithFinish(JsonValue chunk) =>
        chunk is JsonObject instance && instance.GetString("type") == "finish";
}
