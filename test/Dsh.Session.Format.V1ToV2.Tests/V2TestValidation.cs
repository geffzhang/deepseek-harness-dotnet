namespace Dsh.Session.Format.V1ToV2.Tests;

using System.Collections.Frozen;
using Dsh.Ai;
using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;
using Dsh.Session.Format.V1ToV2;

/// <summary>已发布 v2 的测试侧全量校验（上游 <c>src/testing/validation.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>上游这一段也是测试脚手架，不在生产还原路径上。</b> 生产侧的
/// <see cref="ReleasedV2Validation.RestoreReleasedV2Artifact"/> 只判信封与跨事件关系；
/// 这里多出来的三件事是"写到磁盘上的那条消息与它自带的流必须讲得通"：
/// 流能不能展开（`invalid embedded stream`）、消息内容是否等于展开后装配出来的块、
/// 用量与重放元数据是否一致。它们能抓的是"写出方算错了"，而不是"日志读不出来"。
/// </para>
/// <para>
/// <b>装配是本仓自己写的 JSON 版，不是 <c>Dsh.Ai.BlockAssembler</c>。</b> 理由与
/// `C131` 同源：把 `stream` 交给类型化装配器要先有 `ContentBlock`/`TokenUsage`/
/// `FinishReason` 的 JSON 桥。这里的装配只覆盖"文本/推理/工具调用 + 原文块 + 用量 + 终态"，
/// 并且<b>不模拟</b> max-token 截断时的工具调用剪裁与重放条目的逐块剪裁——
/// 那两个行为只在"模型因长度截断"时出现，本批夹具不碰，写在这里以免误以为已经覆盖。
/// </para>
/// </remarks>
internal static class V2TestValidation
{
    private static readonly FrozenSet<string> SurfaceTypes =
        new[] { "user/message", "assistant/message", "tool/result" }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> KnownTypes =
        ReleasedV2EventDispositions.Types.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>当前格式头的还原与校验（目录要一个返回头的委托）。</summary>
    /// <param name="header">逻辑头。</param>
    /// <returns>同一个头。</returns>
    internal static SessionFormatHeader AssertReleasedV2Header(SessionFormatHeader header)
    {
        ReleasedV2Validation.AssertReleasedV2Header(header);
        return header;
    }

    /// <summary>还没成型的头也能判一遍（上游 <c>expectRejected</c> 那种用法）。</summary>
    /// <param name="header">任意候选值：非对象、缺成员、类型不对都会在这里被拒。</param>
    internal static void AssertReleasedV2Header(SessionJsonValue header) =>
        ReleasedV2Validation.AssertReleasedV2Header(header);

    /// <summary>按"发出方那一天"的完整口径校验一份 v2 产物。</summary>
    /// <param name="artifact">产物。</param>
    /// <returns>同一个产物。</returns>
    internal static SessionFormatArtifact AssertReleasedV2Artifact(SessionFormatArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ReleasedV2Validation.AssertReleasedV2PhysicalArtifact(artifact);
        for (var index = 0; index < artifact.Events.Count; index++)
        {
            var @event = artifact.Events[index];
            if (!ReleasedV2EventDispositions.All.TryGetValue(@event.Type, out var disposition))
            {
                throw new SessionFormatUnsupportedMigrationException(
                    $"format v2 contains unknown event type {ReleasedV0Js.JsonString(new SessionJsonString(@event.Type))} at seq {index}");
            }

            if (SurfaceTypes.Contains(@event.Type))
            {
                ReleasedV0Validation.AssertReleasedSurfaceMetadata(
                    @event,
                    index,
                    @event.Type,
                    allowEmptyAssistantSources: false);
            }

            AssertPayload(@event, disposition);
        }

        ReleasedV2Validation.RestoreReleasedV2Artifact(artifact, KnownTypes);
        return artifact;
    }

    private static void AssertPayload(SessionFormatEvent @event, ReleasedV0PayloadDisposition disposition)
    {
        var label = $"{@event.Type} {@event.Seq} data";
        var data = ReleasedV2Validation.ReleasedV2Record(@event.Data, label);
        ReleasedV2Validation.AssertReleasedV2Keys(data, disposition.Required, disposition.Optional, label);

        // 上游接着对每个 opaque 成员跑 `snapshotSessionFormatJson`。本仓的值模型是闭类型，
        // 一个 SessionJsonValue 在构造期就已经无损，这段永远为真（与 `C123` 同一条理由）。
        if (@event.Type is "assistant/attempt" or "assistant/message")
        {
            // turn/step 在展开之前单独判——所以它们报的是坐标错误，不是"流读不出来"。
            var turn = SessionFormatJson.Count(data.Get("turn"), $"{@event.Type} {@event.Seq} turn");
            var step = SessionFormatJson.Count(data.Get("step"), $"{@event.Type} {@event.Seq} step");
            var assembly = StreamAssembly.Read(data.Get("stream"), @event.Type, @event.Seq, turn, step);
            if (@event.Type == "assistant/attempt")
            {
                // 失败/无产出的尝试只有流，没有消息可对照。
                return;
            }

            ReleasedV0PayloadValidation.AssertReleasedPayloadSemantics(@event, 2);
            if (assembly.MemberCount == 0)
            {
                return;
            }

            AssertMessageProjection(@event, data, assembly);
            return;
        }

        if (@event.Type == "session/end-seed")
        {
            // 上游在这里只判 `inherited`，然后 **return**——不跑语义分派。
            if (data.Get("inherited") is not null && data.Get("inherited") is not SessionJsonBoolean { Value: true })
            {
                throw new SessionFormatException($"session/end-seed {@event.Seq} inherited must be true when present");
            }

            return;
        }

        // 只跑语义，不再跑 v0/v1 的成员名单：名单已经由上面这张 v2 表判过了。
        ReleasedV0PayloadValidation.AssertReleasedPayloadSemantics(@event, 2);
    }

    private static void AssertMessageProjection(
        SessionFormatEvent @event,
        SessionJsonObject data,
        StreamAssembly assembly)
    {
        var message = ReleasedV2Validation.ReleasedV2Record(data.Get("message"), $"assistant/message {@event.Seq} message");
        var content = data.Get("interrupted") is SessionJsonBoolean { Value: true }
            ? assembly.InterruptedBlocks()
            : assembly.Blocks();
        if (!message.Get("content")!.DeepEquals(content))
        {
            throw new SessionFormatException(
                $"assistant/message {@event.Seq} message content disagrees with its embedded stream");
        }

        if (!SameValue(data.Get("usage"), assembly.Usage))
        {
            throw new SessionFormatException(
                $"assistant/message {@event.Seq} usage disagrees with its embedded stream");
        }

        var source = ReleasedV2Validation.ReleasedV2Record(message.Get("source"), $"assistant/message {@event.Seq} source");
        if (!SameValue(source.Get("replayState"), assembly.ReplayState))
        {
            throw new SessionFormatException(
                $"assistant/message {@event.Seq} replay state disagrees with its embedded stream");
        }
    }

    private static bool SameValue(SessionJsonValue? left, SessionJsonValue? right) =>
        left is null || right is null ? left is null && right is null : left.DeepEquals(right);
}

/// <summary>把 v2 的 <c>stream</c> 展开并装配成块（测试脚手架，见类注释的覆盖范围）。</summary>
internal sealed class StreamAssembly
{
    private readonly SortedDictionary<int, BlockState> _blocks = [];

    private StreamAssembly()
    {
    }

    /// <summary>展开的成员条数（消息块为空时上游跳过一致性比较，所以这个数有意义）。</summary>
    internal int MemberCount { get; private set; }

    internal SessionJsonValue? Usage { get; private set; }

    internal SessionJsonValue? ReplayState { get; private set; }

    /// <summary>读一段紧凑流，展开并逐条校验。</summary>
    /// <param name="stream">紧凑记录数组。</param>
    /// <param name="type">诊断用的所有者类型。</param>
    /// <param name="seq">诊断用的序号。</param>
    /// <param name="turn">校验 chunk 载荷用的轮次。</param>
    /// <param name="step">校验 chunk 载荷用的步骤。</param>
    /// <returns>装配结果。</returns>
    internal static StreamAssembly Read(SessionJsonValue? stream, string type, long seq, long turn, long step)
    {
        var assembly = new StreamAssembly();
        try
        {
            if (stream is not SessionJsonArray records)
            {
                throw new SessionFormatException("stream must be an array");
            }

            foreach (var record in records.Items)
            {
                if (record is not SessionJsonObject packed)
                {
                    throw new SessionFormatException("stream member must be an object");
                }

                var kind = (packed.Get("type") as SessionJsonString)?.Value;
                if (kind is "text-chunks" or "reasoning-chunks" or "tool-call-chunks")
                {
                    var run = ReleasedAssistantChunkRun.FromPackedStream(kind, 0, turn, step, packed, 0);
                    foreach (var expanded in run.Expand())
                    {
                        var data = ReleasedV0Keys.Record(expanded.Data, "assistant/chunk data");
                        assembly.Feed(ReleasedV0Keys.Record(data.Get("chunk"), "assistant/chunk chunk"),
                            expanded.Seq, expanded.Time, turn, step);
                    }

                    continue;
                }

                if (kind != "chunk")
                {
                    throw new SessionFormatException($"unknown stream record type {ReleasedV0Js.JsonString(packed.Get("type"))}");
                }

                var chunk = ReleasedV0Keys.Record(packed.Get("chunk"), "stream chunk");
                assembly.Feed(
                    chunk,
                    SessionFormatJson.Count(packed.Get("time"), "stream chunk time"),
                    SessionFormatJson.Count(packed.Get("time"), "stream chunk time"),
                    turn,
                    step);
            }
        }
        catch (SessionFormatException failure)
        {
            throw new SessionFormatException($"{type} {seq} has an invalid embedded stream: {failure.Message}");
        }

        return assembly;
    }

    /// <summary>按流顺序装配已见过的全部块。</summary>
    /// <returns>块数组。</returns>
    internal SessionJsonArray Blocks() => new([.. _blocks.Select(entry => entry.Value.Assemble())]);

    /// <summary>中断收尾时能保留的块：只有带非空白内容的文本/推理块。</summary>
    /// <returns>块数组。</returns>
    internal SessionJsonArray InterruptedBlocks()
    {
        var kept = new List<SessionJsonValue>();
        foreach (var (_, block) in _blocks)
        {
            if (block.BlockType is not ("text" or "reasoning") || !JsText.HasNonWhitespace(block.Text))
            {
                continue;
            }

            kept.Add(block.Assemble());
        }

        return new SessionJsonArray(kept);
    }

    private void Feed(SessionJsonObject chunk, long time, long timeForPayload, long turn, long step)
    {
        // 与上游逐条一致：展开出来的每个 chunk 都要过一遍"v2 那一代的 chunk 载荷规则"。
        ReleasedV0Validation.AssertReleasedEventPayload(
            new SessionFormatEvent(
            [
                new("type", new SessionJsonString("assistant/chunk")),
                new("seq", SessionJsonNumber.Of(time)),
                new("time", SessionJsonNumber.Of(timeForPayload)),
                new("data", new SessionJsonObject(
                [
                    new("turn", SessionJsonNumber.Of(turn)),
                    new("step", SessionJsonNumber.Of(step)),
                    new("chunk", chunk),
                ])),
            ]),
            2);

        MemberCount++;
        switch (chunk.Get("type"))
        {
            case SessionJsonString { Value: "text-delta" }:
            {
                var block = At(Index(chunk));
                block.BlockType ??= "text";
                block.Text += ((SessionJsonString)chunk.Get("text")!).Value;
                return;
            }

            case SessionJsonString { Value: "reasoning-delta" }:
            {
                var block = At(Index(chunk));
                block.BlockType ??= "reasoning";
                block.Text += ((SessionJsonString)chunk.Get("text")!).Value;
                return;
            }

            case SessionJsonString { Value: "tool-call-delta" }:
            {
                var block = At(Index(chunk));
                block.BlockType ??= "tool-call";
                block.Id ??= ((SessionJsonString)chunk.Get("id")!).Value;
                block.Name ??= (chunk.Get("name") as SessionJsonString)?.Value;
                block.Arguments += ((SessionJsonString)chunk.Get("argumentsDelta")!).Value;
                return;
            }

            case SessionJsonString { Value: "block-start" }:
            {
                var block = At(Index(chunk));
                block.BlockType ??= ((SessionJsonString)chunk.Get("blockType")!).Value;
                return;
            }

            case SessionJsonString { Value: "block-end" }:
            {
                var block = At(Index(chunk));
                block.Closed = (SessionJsonObject)chunk.Get("block")!;
                block.BlockType ??= ((SessionJsonString)block.Closed.Get("type")!).Value;
                return;
            }

            case SessionJsonString { Value: "usage" }:
                Usage = chunk.Get("usage");
                return;

            case SessionJsonString { Value: "finish" }:
                ReplayState = chunk.Get("replayState");
                return;

            default:
                throw new SessionFormatException(
                    $"unknown stream chunk type {ReleasedV0Js.JsonString(chunk.Get("type"))}");
        }
    }

    private static int Index(SessionJsonObject chunk) =>
        (int)SessionFormatJson.Count(chunk.Get("index"), "stream chunk index");

    private BlockState At(int index)
    {
        if (!_blocks.TryGetValue(index, out var block))
        {
            block = new BlockState();
            _blocks[index] = block;
        }

        return block;
    }

    private sealed class BlockState
    {
        internal string? BlockType { get; set; }

        internal string Text { get; set; } = string.Empty;

        internal string? Id { get; set; }

        internal string? Name { get; set; }

        internal string Arguments { get; set; } = string.Empty;

        internal SessionJsonObject? Closed { get; set; }

        internal SessionJsonValue Assemble()
        {
            if (Closed is not null)
            {
                return Closed;
            }

            return BlockType switch
            {
                "text" or "reasoning" => new SessionJsonObject(
                [
                    new("type", new SessionJsonString(BlockType)),
                    new("text", new SessionJsonString(Text)),
                ]),
                "tool-call" => new SessionJsonObject(
                [
                    new("type", new SessionJsonString("tool-call")),
                    new("id", new SessionJsonString(Id ?? string.Empty)),
                    new("name", new SessionJsonString(Name ?? string.Empty)),
                    new("arguments", new SessionJsonString(Arguments)),
                ]),
                _ => throw new SessionFormatException(
                    $"open stream block {BlockType ?? "<unknown>"} cannot be assembled"),
            };
        }
    }
}
