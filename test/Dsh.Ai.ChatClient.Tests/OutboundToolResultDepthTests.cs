namespace Dsh.Ai.ChatClient.Tests;

using Microsoft.Extensions.AI;

/// <summary>
/// 差异账 <c>C333</c> 的行为判据欠账：**工具结果**那一支出站渲染停在 64 层。
/// 在 <c>ChatRequestProjection</c> 真入口上逐格钉住边界、拒绝文案与两类失败的方向
/// （上游同一棵 5,000 层树在会话侧能派发、能落盘、能写盘读回，见
/// <c>Dsh.Tools.Tests/RunCodeDeepArgumentsTests.cs</c>、
/// <c>Dsh.Session.Json.Tests/ClrJsonTests.cs</c>、
/// <c>Dsh.Session.Tests/SessionEventSnapshotTests.cs</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片（§198 第三十五次回头重判，差异账 <c>gap</c> 逐格复核第七片）。</b>
/// §317 后仍是 <b>404 条 = 361 accepted／29 gap／14 resolved</b>。
/// <c>C333</c> 的 <c>test</c> 停在「规划：test/Dsh.Ai.Tests 加一条（5,000 层工具结果经
/// <c>ContainerJson</c> 渲染）」，但 <c>ContainerJsonTests</c> 的深度边界、
/// <c>RequestProjectionTests</c> 的超深拒绝早就落码 ⇒ 账本自相矛盾。
/// §312 还把 <c>C333</c> 归到「收口要改生产代码，与『<c>src</c> 0 改动』冲突」的一类，
/// 而 §317 刚把同一句对 <c>C361</c> 证伪过。按 §198「旧判断被证伪后回头重判它压住的
/// 其它族」逐格核：<b>消除 64 层上限确实要改生产代码</b>（这一句对 <c>C333</c> 仍成立），
/// 但「<c>test</c> 停在规划」这一半不需要 —— 欠的是真入口判据。
/// </para>
/// <para>
/// <b>⚠️ 判重逐一点名（判据单位＝观察点）。</b>
/// ① <c>Dsh.Ai.Tests/ContainerJsonTests.cs</c> 四条是**单元**判据
/// （<c>TryEncode</c> 的 64/65 边界、循环引用、原子性），从不进 <c>ChatRequestProjection</c>；
/// ② <c>RequestProjectionTests.Project_WhenToolArgumentsNestTooDeeply_…</c> 与
/// <c>…ContainOpaqueType_…</c> 判的是**工具参数**支
/// （<c>FunctionCallContent</c> → <c>"tool-call arguments"</c>），不是
/// <c>ChatRequestProjection.cs:385</c> 的**工具结果**支
/// （<c>FunctionResultContent</c> → <c>"tool result"</c>）；
/// ③ <c>Project_WhenToolMessageHasOneResult_…</c> 只用字符串结果，不碰非字符串渲染；
/// ④ <c>ClrJsonTests</c>／<c>SessionEventSnapshotTests</c> 判的是会话侧「深度不设限」，
/// 与出站侧是两条独立路径（单元判据 ≠ 入口判据、同一条接缝 ≠ 同一格观察点）。
/// <b>全仓没有「5,000 层工具结果经 <c>RenderResult</c> → <c>DshChatClientJson</c> →
/// <c>ContainerJson</c> → provider 请求」这条真入口链。</b>
/// </para>
/// <para>
/// <b>探针先于判据（§305）实测</b>（临时 <c>_Probe318.cs</c>，跑完即删、未进交付 diff）：
/// <c>ContainerJson.MaxDepth = 64</c>；64 层恰好进请求、65 层起（含 100／5,000）
/// 一律 <c>TooDeep</c> ⇒ <c>DSH_CHAT_CLIENT_UNSUPPORTED_REQUEST</c>，
/// 文案逐字 <c>tool result nests deeper than 64 levels (or contains a cycle); refusing
/// rather than overflowing the stack</c>；<c>failure.Depth</c> 实测是 <b>65</b>
/// （守卫在第 65 层短路，不是 5,000，按实测写形状）；循环引用走同一码、
/// 不可序列化类型走 <c>DSH_CHAT_CLIENT_UNSUPPORTED_CONTENT</c>；
/// 工具参数支的文案前缀是 <c>tool-call arguments</c>。
/// ⚠️ 旧 <c>decision</c> 写「<c>TooDeep</c> 映射成 provider 侧的
/// <c>UNSUPPORTED_CONTENT</c>／<c>INVALID_REQUEST</c> 两个不同错误码」与当前代码不符：
/// 本层是 <c>UNSUPPORTED_REQUEST</c>／<c>UNSUPPORTED_CONTENT</c>，
/// <c>DeepSeekWire.WriteTool</c> 的 schema 落点才是 <c>UNSUPPORTED_CONTENT</c>。
/// </para>
/// <para>
/// <b>形状差（写明等价物、改钉等价后果、不新增号）。</b>
/// 上游这一格是 <c>JSON.stringify</c>、深度只受内存限制；本仓
/// <c>ContainerJson</c> 保留 <c>MaxDepth = 64</c>，且它有独立的失败语义
/// （<c>TooDeep</c> 与 <c>OpaqueType</c> 映射成两个不同码）。
/// 上限仍在 ⇒ <c>C333</c> **保持 <c>gap</c>**，本片只收口
/// 「<c>test</c> 停在规划」的行为判据欠账，不虚报形状一比一
/// （<c>C363</c>／<c>C324</c>／<c>C357</c>／<c>C361</c> 同口径）。
/// 期望值用逐字字面量，不拿 <c>ContainerJson.MaxDepth</c>／
/// <c>DshChatClientErrorCodes.*</c> 当 oracle —— 改常量会让期望与实际一起变。
/// </para>
/// </remarks>
public sealed class OutboundToolResultDepthTests
{
    private const string Provider = "deepseek";

    /// <summary>出站编码器拒绝时的逐字文案（上游没有对应物，按实测抄本仓字面量）。</summary>
    private const string TooDeepText = "nests deeper than 64 levels (or contains a cycle)";

    /// <summary>拒绝而不是栈溢出的那一句。</summary>
    private const string RefusalText = "refusing rather than overflowing the stack";

    /// <summary><c>TooDeep</c> 在本层的机器码字面量。</summary>
    private const string UnsupportedRequest = "DSH_CHAT_CLIENT_UNSUPPORTED_REQUEST";

    /// <summary><c>OpaqueType</c> 在本层的机器码字面量。</summary>
    private const string UnsupportedContent = "DSH_CHAT_CLIENT_UNSUPPORTED_CONTENT";

    /// <summary>造一棵指定深度的字典树，叶子是给定值。</summary>
    private static Dictionary<string, object?> Nested(int depth, object? leaf)
    {
        var root = new Dictionary<string, object?>(StringComparer.Ordinal);
        var cursor = root;
        for (var level = 0; level < depth - 1; level++)
        {
            var next = new Dictionary<string, object?>(StringComparer.Ordinal);
            cursor["n"] = next;
            cursor = next;
        }

        cursor["n"] = leaf;
        return root;
    }

    /// <summary>把一份工具结果送过请求投影真入口。</summary>
    private static GenerateOptions Project(object? result) =>
        ChatRequestProjection.Project(
            [new ChatMessage(ChatRole.Tool, [new FunctionResultContent("call-1", result)])],
            new ChatOptions { ModelId = "deepseek-chat" },
            new DshChatClientOptions(),
            Provider,
            CancellationToken.None);

    /// <summary>请求里那条工具结果消息的文本（它真的写进 provider 请求才算数）。</summary>
    private static string ToolText(GenerateOptions request) =>
        Assert.IsType<TextBlock>(
            Assert.Single(
                Assert.IsType<ToolResultMessage>(Assert.Single(request.Messages)).Content)).Text;

    /// <summary>
    /// 5,000 层的工具结果：会话侧那棵合法树到了出站这一层被拒，
    /// 拒绝的位置是第 65 层守卫、不是第 5,000 层；截到 64 层的同一棵树能进请求。
    /// </summary>
    [Fact]
    public void AFiveThousandLevelToolResultIsRejectedOnlyWhenItReachesTheOutboundRequest()
    {
        var deep = Nested(5_000, "leaf");

        // 同一棵 CLR 树：出站编码器在第 65 层短路（按实测，不照抄深度数字）。
        Assert.False(ContainerJson.TryEncode(deep, out var json, out var failure));
        Assert.Equal(string.Empty, json);
        Assert.Equal(ContainerJsonFailureKind.TooDeep, failure!.Kind);
        Assert.Equal(65, failure.Depth);
        Assert.Contains(TooDeepText, failure.Describe(), StringComparison.Ordinal);

        // 真入口：工具结果（不是工具参数）经 RenderResult 落到同一个编码器。
        var error = Assert.Throws<DshChatClientException>(() => Project(deep));
        Assert.Equal(UnsupportedRequest, error.Code);
        Assert.StartsWith("tool result ", error.Message);
        Assert.Contains(TooDeepText, error.Message, StringComparison.Ordinal);
        Assert.Contains(RefusalText, error.Message, StringComparison.Ordinal);
        Assert.False(error.Message.Contains("tool-call arguments", StringComparison.Ordinal));

        // 正对照：不是值坏了、是深度；截到 64 层的同一棵树真的进请求。
        var atLimit = Nested(64, "leaf");
        Assert.True(ContainerJson.TryEncode(atLimit, out _, out _));
        Assert.Contains("leaf", ToolText(Project(atLimit)), StringComparison.Ordinal);
    }

    /// <summary>
    /// 边界两档各自跑完并对比：64 层恰好能写进 provider 请求、65 层被拒；
    /// 配浅值成功路径正对照，排除「整条投影被废掉」的假绿。
    /// </summary>
    [Fact]
    public void TheOutboundBoundaryAcceptsExactlySixtyFourLevelsAndRefusesSixtyFive()
    {
        var atLimit = Nested(64, "leaf");
        var overLimit = Nested(65, "leaf");

        Assert.True(ContainerJson.TryEncode(atLimit, out var atJson, out _));
        Assert.Contains("leaf", atJson, StringComparison.Ordinal);
        Assert.False(ContainerJson.TryEncode(overLimit, out _, out var overFailure));
        Assert.Equal(ContainerJsonFailureKind.TooDeep, overFailure!.Kind);

        // 64 层：文本真的落在请求的那条 ToolResultMessage 上（位置也是判据）。
        var accepted = ToolText(Project(atLimit));
        Assert.StartsWith("{\"n\":", accepted);
        // ⚠️ 实测：64 层字典的文本以 64 个右花括号收尾（叶子在中间）。
        // 逐位数钉住「整棵树都写进了 provider 请求」，不是被静默截断。
        Assert.EndsWith(new string('}', 64), accepted);
        Assert.Contains("\"leaf\"", accepted, StringComparison.Ordinal);
        Assert.DoesNotContain(TooDeepText, accepted);

        // 65 层：同一个入口换成明确拒绝。
        var error = Assert.Throws<DshChatClientException>(() => Project(overLimit));
        Assert.Equal(UnsupportedRequest, error.Code);
        Assert.Contains(TooDeepText, error.Message, StringComparison.Ordinal);

        // 成功路径正对照：浅的非字符串结果按 JSON 落文本，逐字可读。
        var plain = new Dictionary<string, object?>(StringComparer.Ordinal) { ["ok"] = true };
        Assert.Equal("{\"ok\":true}", ToolText(Project(plain)));
    }

    /// <summary>
    /// 工具结果支的两类失败保持相反方向：循环引用（<c>TooDeep</c>）与
    /// 不可序列化类型（<c>OpaqueType</c>）落到两个不同的码、两句不同的文案，
    /// 且两支都不冒充工具参数支的 <c>tool-call arguments</c>。
    /// </summary>
    [Fact]
    public void TooDeepAndOpaqueToolResultsKeepOppositeOutboundCodes()
    {
        var cycle = new List<object?>();
        cycle.Add(cycle);
        var cycleError = Assert.Throws<DshChatClientException>(() => Project(cycle));
        Assert.Equal(UnsupportedRequest, cycleError.Code);
        Assert.Contains(TooDeepText, cycleError.Message, StringComparison.Ordinal);
        Assert.Contains(RefusalText, cycleError.Message, StringComparison.Ordinal);

        var opaque = new Dictionary<string, object?>(StringComparer.Ordinal) { ["x"] = new object() };
        var opaqueError = Assert.Throws<DshChatClientException>(() => Project(opaque));
        Assert.Equal(UnsupportedContent, opaqueError.Code);
        Assert.Contains("System.Object", opaqueError.Message, StringComparison.Ordinal);
        Assert.Contains("convert it to a string", opaqueError.Message, StringComparison.Ordinal);
        Assert.False(opaqueError.Message.Contains(TooDeepText, StringComparison.Ordinal));

        Assert.NotEqual(cycleError.Code, opaqueError.Code);
        Assert.StartsWith("tool result ", cycleError.Message);
        Assert.StartsWith("tool result ", opaqueError.Message);
        Assert.False(cycleError.Message.Contains("tool-call arguments", StringComparison.Ordinal));
        Assert.False(opaqueError.Message.Contains("tool-call arguments", StringComparison.Ordinal));

        // 成功路径正对照：同一个投影入口仍然能把字符串结果交给模型。
        Assert.Equal("done", ToolText(Project("done")));
    }
}
