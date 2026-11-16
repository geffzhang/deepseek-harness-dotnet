namespace Dsh.Acp.Tests;

/// <summary>
/// 会话列表的分页游标、排序与 workspace 校验
/// （上游 <c>packages/acp/acp/src/index.ts</c> 尾部的纯函数段；
/// 对应 <c>bridge.spec.ts</c> 第 348／406／419／950 条 <c>it</c>；
/// <c>Dsh.Acp</c> 第十一格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §439 尾主推荐量 <c>index.ts</c>（540 行）／
/// <c>session.ts</c>（566 行）两个大格。按「每片先量输入面」逐格量完：
/// 两个文件的主体都是完整桥本体／<c>AcpSession</c> 类，需要
/// <c>cordis</c>／<c>agent</c>／<c>mcp-client</c>／<c>token-meter</c> 四个包
/// 叠加；而两文件**尾部**那组纯函数零依赖、有独立观察面 ⇒ 本片只落纯函数段，
/// 桥本体与 <c>AcpSession</c> 类<b>不提供方法、不假装成功</b>。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>src/</c>／<c>test/</c> 里
/// <c>SessionListCursor</c>／<c>nextCursor</c>／<c>base64url</c>／
/// <c>additionalDirectories</c> 零引用；<c>Dsh.Cordis</c> 与
/// <c>Dsh.Session.Persistence</c> 里的 <c>cursor</c> 是事件序号游标，
/// 不是同一观察点；§432–§439 的 ACP 面（update 投影／content 准入／图片
/// 持久化／model 配置投影）均非同一观察点。
/// </para>
/// <para>
/// <b>⚠️ 否定断言必配成功路径正对照：</b> 五档畸形游标每一档都配「合法游标
/// 真能解码」的正对照；非规范编码配「规范编码真能解码」；workspace 拒绝档
/// 配「空额外目录真能放行」。
/// </para>
/// </remarks>
public sealed class AcpSessionListTests
{
    private static string EncodeRaw(string json) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static AcpListedSession Entry(string id, long createdAt) =>
        new(id, "/tmp/work", createdAt);

    /// <summary>
    /// 一比一 <c>bridge.spec.ts:406-417</c>：五档畸形解码游标一律被拒。
    /// </summary>
    [Fact]
    public void RejectsEveryMalformedDecodedListCursor()
    {
        var malformed = new[]
        {
            "null",
            "[]",
            "[\"not-a-number\",\"id\"]",
            "[-1,\"id\"]",
            "[1,\"\"]",
        };

        foreach (var decoded in malformed)
        {
            var cursor = EncodeRaw(decoded);
            var error = Assert.Throws<FormatException>(() => AcpSessionList.DecodeCursor(cursor));
            Assert.Equal("session/list cursor is invalid", error.Message);
        }

        // 正对照：同形状的合法游标真能解码。
        var valid = AcpSessionList.DecodeCursor(EncodeRaw("[3,\"id\"]"));
        Assert.NotNull(valid);
        Assert.Equal(3, valid!.CreatedAt);
        Assert.Equal("id", valid.SessionId);
    }

    /// <summary>
    /// 一比一 <c>bridge.spec.ts:419-431</c>：非法字母表与非规范编码一律被拒。
    /// </summary>
    [Fact]
    public void RejectsInvalidAndNonCanonicalCursorEncodings()
    {
        var invalid = Assert.Throws<FormatException>(() => AcpSessionList.DecodeCursor("*"));
        Assert.Equal("session/list cursor is invalid", invalid.Message);

        // 上游的非规范档：JSON 里有空格，重新编码后与原串不同。
        var nonCanonical = EncodeRaw("[3, \"id\"]");
        var error = Assert.Throws<FormatException>(() => AcpSessionList.DecodeCursor(nonCanonical));
        Assert.Equal("session/list cursor is invalid", error.Message);

        // 上游的正则 ^[A-Za-z0-9_-]+$ 只许 URL-safe 字母表：标准 base64 的
        // '+' 与 '/' 一律拒（.NET 的 Convert.FromBase64String 接受它们，
        // 所以这条门是上游语义的一部分，不是多余的一层）。
        // 载荷取真正含这两个字符的会话 id："0>" → "WzMsIjA+Il0="、
        // "0?" → "WzMsIjA/Il0="（JSON 自身的 base64 通常不含它们）。
        foreach (var sessionId in new[] { "0>", "0?" })
        {
            var standard = Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes("[3,\"" + sessionId + "\"]"))
                .TrimEnd('=');
            var rejected = Assert.Throws<FormatException>(
                () => AcpSessionList.DecodeCursor(standard));
            Assert.Equal("session/list cursor is invalid", rejected.Message);
        }

        // 正对照：规范编码真能解码。
        var canonical = AcpSessionList.EncodeCursor(new AcpSessionListCursor(3, "id"));
        var decoded = AcpSessionList.DecodeCursor(canonical);
        Assert.NotNull(decoded);
        Assert.Equal(3, decoded!.CreatedAt);
    }

    /// <summary>
    /// 一比一 <c>index.ts:490-492</c>：<c>createdAt</c> 必须是 JS 安全整数
    /// （非负、上界 2^53−1），超出即拒。
    /// </summary>
    [Fact]
    public void RejectsACreatedAtOutsideTheSafeIntegerRange()
    {
        var tooLarge = EncodeRaw("[" + (AcpSessionList.MaxSafeInteger + 1) + ",\"id\"]");
        var error = Assert.Throws<FormatException>(() => AcpSessionList.DecodeCursor(tooLarge));
        Assert.Equal("session/list cursor is invalid", error.Message);

        // 正对照：正好在安全整数上界上的游标真能解码。
        var atLimit = EncodeRaw("[" + AcpSessionList.MaxSafeInteger + ",\"id\"]");
        var decoded = AcpSessionList.DecodeCursor(atLimit);
        Assert.NotNull(decoded);
        Assert.Equal(AcpSessionList.MaxSafeInteger, decoded!.CreatedAt);
    }

    /// <summary>
    /// 一比一 <c>bridge.spec.ts:348-371</c>：不透明游标分页，第二页续接第一页。
    /// </summary>
    [Fact]
    public void PaginatesResumableSessionsWithAnOpaqueDeterministicCursor()
    {
        var entries = AcpSessionList.Sort(
        [
            Entry("second", 20),
            Entry("first", 10),
            Entry("third", 30),
        ]);

        var (firstPage, firstCursor) = AcpSessionList.Paginate(entries, null, 2);
        Assert.Equal(["third", "second"], firstPage.Select(entry => entry.SessionId));
        Assert.NotNull(firstCursor);

        var (secondPage, secondCursor) = AcpSessionList.Paginate(
            entries, AcpSessionList.DecodeCursor(firstCursor), 2);
        Assert.Equal(["first"], secondPage.Select(entry => entry.SessionId));
        Assert.Null(secondCursor);
    }

    /// <summary>
    /// 一比一 <c>bridge.spec.ts:373-404</c> 的排序档：同刻按会话 id 字节序，
    /// 新到旧。
    /// </summary>
    [Fact]
    public void OrdersNewestFirstAndBreaksTiesBySessionId()
    {
        var entries = AcpSessionList.Sort(
        [
            Entry("valid-b", 3),
            Entry("valid-a", 3),
            Entry("older", 1),
        ]);

        Assert.Equal(["valid-a", "valid-b", "older"], entries.Select(entry => entry.SessionId));
    }

    /// <summary>
    /// 一比一 <c>bridge.spec.ts:950-965</c>：非绝对主目录与额外目录一律被拒，
    /// 空额外目录放行。
    /// </summary>
    [Fact]
    public void RequiresOneAbsolutePrimaryWorkspace()
    {
        var relative = Assert.Throws<ArgumentException>(
            () => AcpSessionList.ValidateWorkspace("relative", null));
        Assert.Contains("cwd must be an absolute path", relative.Message);

        var additional = Assert.Throws<ArgumentException>(
            () => AcpSessionList.ValidateWorkspace(Path.GetFullPath("/tmp/other"), ["/tmp/other"]));
        Assert.Contains("additionalDirectories is not supported", additional.Message);

        // 正对照：空额外目录与缺席都放行。
        AcpSessionList.ValidateWorkspace(Path.GetFullPath("/tmp/work"), []);
        AcpSessionList.ValidateWorkspace(Path.GetFullPath("/tmp/work"), null);
    }

    /// <summary>
    /// 一比一 <c>index.ts:468-476</c>：每页条数必须是正整数，默认 100。
    /// </summary>
    [Fact]
    public void ResolvesOnlyPositivePageSizes()
    {
        Assert.Equal(100, AcpSessionList.ResolvePageSize(null));
        Assert.Equal(1, AcpSessionList.ResolvePageSize(1));

        var invalid = Assert.Throws<ArgumentOutOfRangeException>(
            () => AcpSessionList.ResolvePageSize(0));
        Assert.Contains("positive safe integer", invalid.Message);
    }
}
