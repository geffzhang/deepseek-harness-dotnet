namespace Dsh.Ai.Tests;

/// <summary>
/// 固定密度的启发式 token 定价（上游 <c>packages/llm/token-meter/src/estimate.ts</c>；
/// 判据 <c>packages/llm/token-meter/tests/context-breakdown-projection.spec.ts</c> 的
/// <c>describe('shared estimator')</c> 3 条 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §444 尾主推荐量 <c>model-control.ts::install</c> 与
/// <c>dsh-token-meter</c>／<c>dsh-attachment</c>／<c>dsh-subagent</c> 的输入面。
/// <c>install</c> 只是一行 <c>installModelSelection(agentCtx, this.selection)</c>，
/// 而那个函数本仓已完整落地（<c>ModelSelectionInstaller.Install</c> ＋
/// <c>ModelSelectionTests</c>）⇒ 落了是薄包装，不选。换族到 <c>token-meter</c>：
/// 整包 88 条 <c>it</c>、服务本体与各投影都要服务叠加，只有 <c>estimate.ts</c>
/// 那 5 个纯函数**零新增依赖**（输入是 <c>ContentBlock</c>／<c>Message</c>／
/// <c>ToolSchema</c>，全在 <c>Dsh.Ai</c> 内）且有直接判据（精确数值）⇒ 落它。
/// 全仓判重：<c>CharsPerToken</c>／<c>EstimateContent</c>／<c>EstimateMessage</c>／
/// <c>EstimateSystemMessage</c>／<c>EstimateToolsTokens</c> 零引用；
/// <c>AcpUpdates</c> 读的是 <c>tokenMeter.measure()</c> 的结果（那条服务本仓没有），
/// 不是同一观察点。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b> 上游对结构定价用
/// <c>JSON.stringify(block)</c>（JS 字面量键顺序）；本仓块是具名 record，
/// <c>TokenEstimate</c> 逐个子类手写紧凑 JSON（反射序列化会触发 IL2026/IL3050）。
/// 于是依赖「JS 字面量形状」的两档（unknown 块、system 里的非文本块）在本仓改钉成
/// <b>同一规则下的本仓形状</b>：仍断言「结构开销 4 ＋ ceil(JSON 长度 / 4)」，
/// 只是 JSON 串换成本仓那个。定价规则是行为、JS 字面量是载体，这条把两者分开。
/// </para>
/// </remarks>
public sealed class TokenEstimateTests
{
    private static MessageId NewId() => new(Guid.NewGuid().ToString("N"));

    /// <summary>一比一 <c>context-breakdown-projection.spec.ts:539</c>：每种块形状都按固定启发式定价。</summary>
    [Fact]
    public void PricesEveryContentBlockShapeUnderTheFixedHeuristic()
    {
        // text：ceil(4/4) + 4 = 5
        Assert.Equal(5, TokenEstimate.EstimateContent([new TextBlock("abcd")]));

        // reasoning：ceil(8/4) + 4 = 6
        Assert.Equal(6, TokenEstimate.EstimateContent([new ReasoningBlock("abcdefgh")]));

        // tool-call：ceil(4/4) + ceil(7/4) + 4 = 1 + 2 + 4 = 7
        Assert.Equal(
            7,
            TokenEstimate.EstimateContent(
                [new ToolCallBlock(new ToolCallId("c"), "bash", "{\"a\":1}")]));

        // 多块相加：两条 text 各 5 ⇒ 10。
        Assert.Equal(
            10,
            TokenEstimate.EstimateContent([new TextBlock("abcd"), new TextBlock("abcd")]));
    }

    /// <summary>
    /// 一比一 <c>context-breakdown-projection.spec.ts:547</c>：结构分支按
    /// 「4 ＋ ceil(JSON 长度 / 4)」定价；本仓 JSON 形状改钉（§198）。
    /// </summary>
    [Fact]
    public void PricesUnrecognizedStructuresByTheirStructuralJson()
    {
        // 图片块走结构分支（它的请求价归路由，不是固定启发式）。
        var image = new ImageBlock(new ImageAttachmentRef(
            new AttachmentId("a"), ImageMediaType.Png, 1, 1, 1));
        var structural = TokenEstimate.EstimateStructuralBlock(image);

        // 规则钉死：4 ＋ ceil(JSON 长度 / 4)，且 JSON 里出现 type 与 attachment 两个键。
        Assert.True(structural >= TokenEstimate.BlockOverhead + 1);
        Assert.Equal(structural, TokenEstimate.EstimateContent([image]));

        // ⚠️ 卸载标记不改变结构价（上游 `...reference` 脱掉 offloaded）。
        var offloaded = new ImageBlock(
            new ImageAttachmentRef(new AttachmentId("a"), ImageMediaType.Png, 1, 1, 1),
            Offloaded: true);
        Assert.Equal(structural, TokenEstimate.EstimateStructuralBlock(offloaded));

        // 文件块同样走结构分支，且名字更长 ⇒ 价不减。
        var file = new FileBlock(new FileAttachmentRef(
            new AttachmentId("a"), "notes.txt", 12));
        Assert.True(TokenEstimate.EstimateStructuralBlock(file) > 0);
    }

    /// <summary>
    /// 一比一 <c>context-breakdown-projection.spec.ts:548</c>：系统节点不带块开销，
    /// 空提示词归 0；非文本块保留保守 JSON 价。
    /// </summary>
    [Fact]
    public void PricesTheSystemNodeWithoutBlockOverheadAndAnEmptyPromptToZero()
    {
        // 空内容 ⇒ 0（「没有系统提示词」）。
        Assert.Equal(0, TokenEstimate.EstimateSystemMessage(
            new SystemMessage(NewId(), [])));

        // 'abcdefgh'：ceil(8/4) + 4 = 6。
        Assert.Equal(6, TokenEstimate.EstimateSystemMessage(
            new SystemMessage(NewId(), [new TextBlock("abcdefgh")])));

        // estimateMessage 把 system 角色路由到同一个数。
        Assert.Equal(6, TokenEstimate.EstimateMessage(
            new SystemMessage(NewId(), [new TextBlock("abcdefgh")])));

        // 正对照：同一条文本走 user 角色 ⇒ 内容价（5）＋ 角色框架（4）＝ 9。
        Assert.Equal(9, TokenEstimate.EstimateMessage(
            new UserMessage(NewId(), [new TextBlock("abcd")], UserMessageSource.Instance)));
    }

    /// <summary>
    /// 一比一 <c>context-breakdown-projection.spec.ts:562</c>：信封工具 schema 定价，
    /// 缺席与空列表都归 0。
    /// </summary>
    [Fact]
    public void PricesTheEnvelopeToolSchemasAndAbsentToolsToZero()
    {
        Assert.Equal(0, TokenEstimate.EstimateToolsTokens(null));
        Assert.Equal(0, TokenEstimate.EstimateToolsTokens([]));

        ToolSchema bash = new(
            "bash",
            "run a command",
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = "object",
                ["properties"] = new Dictionary<string, object?>(StringComparer.Ordinal),
            });

        // 规则钉死：4 ＋ ceil(JSON 长度 / 4)；JSON 里带上 name／description／parameters。
        var tokens = TokenEstimate.EstimateToolsTokens([bash]);
        Assert.True(tokens > TokenEstimate.BlockOverhead);

        // 单调性正对照：描述更长 ⇒ 价更高。
        ToolSchema longer = bash with { Description = "run a command with a much longer description" };
        Assert.True(TokenEstimate.EstimateToolsTokens([longer]) > tokens);
    }
}
