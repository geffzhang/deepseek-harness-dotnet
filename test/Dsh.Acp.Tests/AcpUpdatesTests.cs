namespace Dsh.Acp.Tests;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 已提交 DSH 会话事件 → ACP 标准更新的投影
/// （上游 <c>packages/acp/acp/tests/updates.spec.ts</c>；<c>Dsh.Acp</c> 第三格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：</b> §431 尾主推荐 <c>updates.ts</c> 的 <c>toolCallUpdate</c>，
/// 但只读探针逐格量完三个导出函数后，结论是「整份 <c>updates.spec.ts</c> 可一比一收」：
/// <c>assistantUpdates</c> 的 usage 门只要「用量 + 容量 + 计量入口」三件事，
/// <c>toolResultUpdate</c> 在判据覆盖的 reasoning／text 块下<b>不碰附件服务</b>
/// （上游 <c>ctx.get: () =&gt; undefined</c>）。本仓真事件类型
/// <c>AssistantMessageEvent</c>／<c>ToolCallEvent</c>／<c>ToolResultEvent</c>
/// 与 <c>RequestContext.ContextWindow</c>／<c>TokenUsage</c> 全都在场
/// ⇒ 判据走真事件，不造假事件 DTO（单元判据 ≠ 入口判据）。
/// 上游 <c>edges.spec.ts:48-85</c> 的端到端序列是另一格观察点（需完整 harness
/// ＋ token-meter ＋ 附件服务），本片不照抄它的序列。
/// </para>
/// <para>
/// <b>⚠️ 判据单位是观察点：</b> 上游 3 条 <c>it</c> 拆成 5 条 ——
/// 空/不支持块省略、usage 门两档 + 齐备正对照、畸形 rawInput、
/// 失败结果隐藏内容、非空 reasoning 的块顺序。第 3 条 <c>it</c> 同时测了两个函数，
/// 按观察点拆开，不硬凑成一条。
/// </para>
/// <para>
/// <b>⚠️ 否定断言必配成功路径正对照：</b> T1 补可见 text 块、T2 补三者齐备、
/// T3 补合法 JSON、T4 补 completed + 可见 text；否则「整条投影被废掉」也全绿。
/// T2 还钉住上游 <c>expect(meter.measure).not.toHaveBeenCalled()</c> 的后果：
/// 门不齐时计量委托零调用，齐备时恰好一次。
/// </para>
/// <para>
/// <b>⚠️ 形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>JSON.parse</c> → 本仓 <c>JsonNode.Parse</c>（临时探针实测抛
/// <c>JsonReaderException : JsonException</c>，生产代码 catch 基类）；
/// 上游 <c>ctx.get('tokenMeter')</c>／<c>session.requestContext()</c> →
/// 本仓 <c>AcpUsageFacts</c>；上游 <c>async</c> 只由 image 分支引入，
/// 那一支属于后续 <c>content.ts</c>／附件片，本片如实写明未落分支、不冒充等价。
/// </para>
/// </remarks>
public sealed class AcpUpdatesTests
{
    /// <summary>
    /// 一比一 <c>updates.spec.ts:33-42</c>：空 reasoning、不支持的 tool-call 块、
    /// 缺席 usage 一概不产出；补可见 text 块的成功正对照。
    /// </summary>
    [Fact]
    public void OmitsEmptyReasoningUnsupportedBlocksAndAbsentUsage()
    {
        var hidden = AssistantEvent(
            [new ReasoningBlock(""), new ToolCallBlock(new ToolCallId("call-hidden"), "hidden", "{}")]);
        Assert.Empty(AcpUpdates.AssistantUpdates(hidden));

        // 正对照：同一个入口换成可见 text 块就真的产出。
        var visible = AssistantEvent([new TextBlock("visible")]);
        var update = Assert.IsType<AcpAgentMessageChunk>(Assert.Single(AcpUpdates.AssistantUpdates(visible)));
        Assert.Equal("agent_message_chunk", update.SessionUpdate);
        Assert.Equal("visible", update.Content.Text);
    }

    /// <summary>
    /// 一比一 <c>updates.spec.ts:44-57</c>：usage 门要求「用量 + 容量 + 计量入口」齐备；
    /// 两档属性组合各自跑完，并补三者齐备的正对照与计量调用计数。
    /// </summary>
    [Fact]
    public void RequiresBothMeasuredUsageAndContextCapacity()
    {
        var calls = 0;
        Func<long> measure = () =>
        {
            calls++;
            return 7;
        };
        var withUsage = AssistantEvent([new TextBlock("done")], new TokenUsage(1, 1));

        var meterOnly = AcpUpdates.AssistantUpdates(withUsage, new AcpUsageFacts(null, measure));
        Assert.Equal("agent_message_chunk", Assert.Single(meterOnly).SessionUpdate);

        var capacityOnly = AcpUpdates.AssistantUpdates(withUsage, new AcpUsageFacts(100, null));
        Assert.Equal("agent_message_chunk", Assert.Single(capacityOnly).SessionUpdate);
        Assert.Equal(0, calls);

        // 正对照：三者齐备才发 usage_update，used/size 逐字、计量恰好调用一次。
        var both = AcpUpdates.AssistantUpdates(withUsage, new AcpUsageFacts(100, measure));
        Assert.Equal(2, both.Count);
        Assert.Equal("agent_message_chunk", both[0].SessionUpdate);
        var usage = Assert.IsType<AcpUsageUpdate>(both[1]);
        Assert.Equal("usage_update", usage.SessionUpdate);
        Assert.Equal(7, usage.Used);
        Assert.Equal(100, usage.Size);
        Assert.Equal(1, calls);

        // 没有 usage 的事件即使事实齐备也不报占用。
        var noUsage = AssistantEvent([new TextBlock("done")]);
        Assert.Equal(
            "agent_message_chunk",
            Assert.Single(AcpUpdates.AssistantUpdates(noUsage, new AcpUsageFacts(100, measure))).SessionUpdate);
        Assert.Equal(1, calls);
    }

    /// <summary>
    /// 一比一 <c>updates.spec.ts:59-65,85</c>：畸形模型输出作为不透明
    /// <c>rawInput</c> 保留；并钉住 <c>tool_call</c> 其余五个字段逐字。
    /// </summary>
    [Fact]
    public void PreservesMalformedToolArgumentsAsOpaqueRawInput()
    {
        var malformed = new ToolCallEvent(1, 1, new ToolCallId("call-bad"), "broken", "{");
        var call = Assert.IsType<AcpToolCall>(AcpUpdates.ToolCallUpdate(malformed));
        Assert.Equal("tool_call", call.SessionUpdate);
        Assert.Equal(new ToolCallId("call-bad"), call.ToolCallId);
        Assert.Equal("broken", call.Title);
        Assert.Equal("other", call.Kind);
        Assert.Equal("in_progress", call.Status);
        Assert.Equal("{", Assert.IsType<string>(call.RawInput));

        // 正对照：合法 JSON 真被解析成对象，不是原字符串。
        var wellFormed = new ToolCallEvent(
            1, 1, new ToolCallId("call-ok"), "search", "{\"query\":\"dsh\"}");
        var parsed = Assert.IsType<AcpToolCall>(AcpUpdates.ToolCallUpdate(wellFormed));
        var node = Assert.IsType<JsonObject>(parsed.RawInput);
        Assert.Equal("dsh", node["query"]!.GetValue<string>());
        Assert.Equal(new ToolCallId("call-ok"), parsed.ToolCallId);
    }

    /// <summary>
    /// 一比一 <c>updates.spec.ts:66-91</c>：失败结果不泄漏 reasoning 内容；
    /// 补 completed + 可见 text 的正对照。
    /// </summary>
    [Fact]
    public async Task ProjectsFailedResultWithoutHiddenReasoningContent()
    {
        var failed = new ToolResultEvent(
            1, 1,
            new ToolResultMessage(
                new MessageId("tool-message"), [new ReasoningBlock("hidden")],
                new ToolCallId("call-bad"), isError: true))
        {
            SurfaceOp = SurfaceOp.Append,
        };
        var update = Assert.IsType<AcpToolCallUpdate>(
            await AcpUpdates.ToolResultUpdateAsync(failed, null));
        Assert.Equal("tool_call_update", update.SessionUpdate);
        Assert.Equal(new ToolCallId("call-bad"), update.ToolCallId);
        Assert.Equal("failed", update.Status);
        Assert.Empty(update.Content);

        // 正对照：completed 且可见 text 真被投影成 content 包装。
        var completed = new ToolResultEvent(
            1, 1,
            new ToolResultMessage(
                new MessageId("tool-message"), [new TextBlock("visible")],
                new ToolCallId("call-ok"), isError: false))
        {
            SurfaceOp = SurfaceOp.Append,
        };
        var ok = Assert.IsType<AcpToolCallUpdate>(
            await AcpUpdates.ToolResultUpdateAsync(completed, null));
        Assert.Equal("completed", ok.Status);
        var content = Assert.Single(ok.Content);
        Assert.Equal("content", content.Type);
        var text = Assert.IsType<AcpTextPromptBlock>(content.Content);
        Assert.Equal("visible", text.Text);
    }

    /// <summary>
    /// 上游 <c>toolResultUpdate</c> 逐块 <c>await assistantBlockToAcp</c>：空 text／reasoning
    /// 省略，非空 text 与 image 按块序投影；图片经附件服务真实读回，服务缺席或读回失败按
    /// internal 抛（与助手图片同一口径，不静默丢图片）。
    /// </summary>
    [Fact]
    public async Task ProjectsToolResultImageThroughAttachmentAndOmitsUnsupportedBlocks()
    {
        byte[] png = [137, 80, 78, 71];
        var reference = new ImageAttachmentRef(
            new AttachmentId("sha256:" + new string('a', 64)), ImageMediaType.Png, png.LongLength, 1, 1);
        var reads = new List<ImageAttachmentRef>();
        var delivery = new AcpDeliveryServices(true, ref_ =>
        {
            reads.Add(ref_);
            return ValueTask.FromResult(new AcpStoredImage(ref_, png));
        });
        var result = new ToolResultEvent(
            1, 1,
            new ToolResultMessage(
                new MessageId("tool-message"),
                [
                    new TextBlock(""),
                    new ReasoningBlock("hidden"),
                    new TextBlock("ok"),
                    new ImageBlock(reference),
                ],
                new ToolCallId("call-img"), isError: false))
        {
            SurfaceOp = SurfaceOp.Append,
        };

        var update = Assert.IsType<AcpToolCallUpdate>(
            await AcpUpdates.ToolResultUpdateAsync(result, delivery));

        Assert.Equal("completed", update.Status);
        Assert.Equal(2, update.Content.Count);
        Assert.Equal("content", update.Content[0].Type);
        Assert.Equal("ok", Assert.IsType<AcpTextPromptBlock>(update.Content[0].Content).Text);
        Assert.Equal("content", update.Content[1].Type);
        var image = Assert.IsType<AcpImagePromptBlock>(update.Content[1].Content);
        Assert.Equal(Convert.ToBase64String(png), image.Data);
        Assert.Equal("image/png", image.MimeType);
        Assert.Equal(new[] { reference }, reads);

        // 服务缺席：与助手图片同一 internal 口径，不静默丢图片。
        var missing = await Assert.ThrowsAsync<AcpContentException>(
            () => AcpUpdates.ToolResultUpdateAsync(result, null).AsTask());
        Assert.Equal(AcpContentFailureKind.Internal, missing.Kind);
        Assert.Equal("cannot deliver assistant image: no attachment store is mounted", missing.Message);

        // 服务声明未挂载：同样拒绝，且不触碰读回委托。
        var unmounted = await Assert.ThrowsAsync<AcpContentException>(
            () => AcpUpdates.ToolResultUpdateAsync(
                result, new AcpDeliveryServices(false, delivery.ReadImage)).AsTask());
        Assert.Equal(AcpContentFailureKind.Internal, unmounted.Kind);
        Assert.Equal(new[] { reference }, reads);
    }

    /// <summary>
    /// 非空 reasoning 发 <c>agent_thought_chunk</c>、text 发
    /// <c>agent_message_chunk</c>，两者按块顺序排列且共用同一个消息身份
    /// （上游 <c>updates.ts:22-45</c>；<c>edges.spec.ts:50,58</c> 的字面量旁证）。
    /// </summary>
    [Fact]
    public void EmitsThoughtChunksInBlockOrderForNonEmptyReasoning()
    {
        var ordered = AssistantEvent([new ReasoningBlock("thinking"), new TextBlock("done")]);
        var updates = AcpUpdates.AssistantUpdates(ordered);
        Assert.Equal(2, updates.Count);

        var thought = Assert.IsType<AcpAgentThoughtChunk>(updates[0]);
        Assert.Equal("agent_thought_chunk", thought.SessionUpdate);
        Assert.Equal("thinking", thought.Content.Text);
        Assert.Equal(new MessageId("message-1"), thought.MessageId);

        var message = Assert.IsType<AcpAgentMessageChunk>(updates[1]);
        Assert.Equal("agent_message_chunk", message.SessionUpdate);
        Assert.Equal("done", message.Content.Text);
        Assert.Equal(new MessageId("message-1"), message.MessageId);
    }

    /// <summary>上游 <c>assistantEvent()</c> 夹具的本仓真事件等价物。</summary>
    private static AssistantMessageEvent AssistantEvent(
        IReadOnlyList<ContentBlock> content,
        TokenUsage? usage = null) =>
        new(
            1,
            1,
            new AssistantMessage(
                new MessageId("message-1"), content, new ModelMessageSource("mock", "mock")),
            [],
            usage)
        {
            SurfaceOp = SurfaceOp.Append,
        };
}
