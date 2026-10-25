namespace Dsh.Session.Persistence.Jsonl.Tests;

using System.Text;
using Dsh.Cosmokit;
using Dsh.Session;
using Dsh.Session.Format;

/// <summary>JSONL 物理头 —— 上游 <c>format.ts</c> 100–380 行的对等物。</summary>
/// <remarks>
/// <para>
/// 上游这一段有几条判据**只在顺序里成立**（同一份输入换个顺序就换一句话），所以这里的
/// 断言大多是"整句文案逐字相等"而不是"包含某个词"——文案是用户读的那句话，
/// 也是两个实现能不能并排对照的唯一凭据。
/// </para>
/// <para>
/// 另有一条贯穿全篇的分工：**<see cref="JsonlHeaderLine.IsHeaderLine"/> 的白名单是十个键
/// （含 <c>type</c>），而落盘编码器校验的逻辑头白名单是九个键（不含 <c>type</c>）**。
/// 两者都叫"头"，但一个看物理行、一个看逻辑对象；合成一套会立刻做错一头。
/// </para>
/// </remarks>
public sealed class JsonlHeaderRecordTests
{
    private const string MinimalHeader =
        "{\"type\":\"session\",\"version\":4,\"id\":\"s\",\"createdAt\":0,\"isSeeded\":false,\"delegationDepth\":0}";

    [Fact]
    public void EveryLogicalFieldSurvivesARoundTrip()
    {
        var header = new SessionHeader
        {
            Id = new SessionId("session-1"),
            CreatedAt = 1_700_000_000_000,
            Cwd = "/work/project",
            ParentSession = new SessionId("parent-1"),
            IsSeeded = true,
            IsSubagentOrigin = true,
            DelegationDepth = 2,
            AgentPreset = "review",
        };

        var line = JsonlHeaderLine.ToHeaderLine(header, Optional<long>.Of(7));
        var parsed = JsonlHeaderLine.ParseHeaderRecord(Record(SessionJsonText.Render(line))).Meta;

        Assert.Equal("session-1", parsed.Id.Value);
        Assert.Equal(1_700_000_000_000, parsed.CreatedAt);
        Assert.Equal("/work/project", parsed.Cwd);
        Assert.Equal("parent-1", parsed.ParentSession?.Value);
        Assert.True(parsed.IsSeeded);
        Assert.True(parsed.IsSubagentOrigin);
        Assert.Equal(2L, parsed.DelegationDepth);
        Assert.Equal("review", parsed.AgentPreset);
    }

    /// <summary>物理键序也是契约：编码器按上游的顺序自己重排，调用点喂进去的顺序无关。</summary>
    [Fact]
    public void PhysicalKeyOrderMatchesTheEncoder()
    {
        var header = new SessionHeader { Id = new SessionId("s"), CreatedAt = 1, IsSeeded = true };
        var line = JsonlHeaderLine.ToHeaderLine(header, Optional<long>.Of(3));

        Assert.Equal(
            ["type", "version", "id", "createdAt", "isSeeded", "delegationDepth"],
            line.Entries.Select(entry => entry.Key));
        Assert.Equal(
            "{\"type\":\"session\",\"version\":4,\"id\":\"s\",\"createdAt\":1,\"isSeeded\":true,\"delegationDepth\":0}",
            SessionJsonText.Render(line));
    }

    /// <summary>逻辑头里的 <c>null</c> 深度与"深度 0"在盘上是同一个东西，读回来回不到 null。</summary>
    [Fact]
    public void ALogicalNullDelegationDepthIsWrittenAsZero()
    {
        var header = new SessionHeader { Id = new SessionId("s"), CreatedAt = 1, IsSeeded = false };
        Assert.Null(header.DelegationDepth);

        var parsed = JsonlHeaderLine.ParseHeaderRecord(
            Record(SessionJsonText.Render(JsonlHeaderLine.ToHeaderLine(header, Optional<long>.Unset)))).Meta;

        Assert.Equal(0L, parsed.DelegationDepth);
    }

    [Fact]
    public void ASeededHeaderRequiresACut()
    {
        var header = new SessionHeader { Id = new SessionId("s"), CreatedAt = 1, IsSeeded = true };

        Assert.Equal(
            "seeded session header requires an inherited event count",
            Assert.Throws<SessionFormatException>(
                () => JsonlHeaderLine.ToHeaderLine(header, Optional<long>.Unset)).Message);
    }

    [Fact]
    public void AnUnseededHeaderCannotCarryACut()
    {
        var header = new SessionHeader { Id = new SessionId("s"), CreatedAt = 1, IsSeeded = false };

        Assert.Equal(
            "unseeded session header inherited event count must be 0",
            Assert.Throws<SessionFormatException>(
                () => JsonlHeaderLine.ToHeaderLine(header, Optional<long>.Of(1))).Message);
    }

    /// <summary>头的记录必须**恰好**是一个换行结尾——多一个换行说明这条记录里夹了正文。</summary>
    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"type\":\"session\"}\n{}")]
    public void AHeaderRecordMustBeOneNewlineTerminatedLine(string text) =>
        Assert.Equal(
            "empty or header-less session log",
            Assert.Throws<SessionFormatException>(
                () => JsonlHeaderLine.ParseHeaderRecord(Encoding.UTF8.GetBytes(text))).Message);

    [Theory]
    [InlineData("[]")]
    [InlineData("1")]
    [InlineData("null")]
    [InlineData("\"header\"")]
    [InlineData("[{\"type\":\"session\"}]")]
    public void TheFirstLineMustBeAJsonObject(string json) =>
        Assert.Equal(
            "corrupt session log: first line is not a JSON object",
            Assert.Throws<SessionFormatException>(
                () => JsonlHeaderLine.ParseHeaderRecord(Record(json))).Message);

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("{\"type\":\"session\",}")]
    public void TheHeaderLineMustBeParsableJson(string json) =>
        Assert.Equal(
            "corrupt session log: header line is not valid JSON",
            Assert.Throws<SessionFormatException>(
                () => JsonlHeaderLine.ParseHeaderRecord(Record(json))).Message);

    /// <summary>
    /// <b>顺序即行为。</b> 一份"版本 5 且形状全错"的头必须报"去升级"，
    /// 因为未来版本根本不需要满足这一份构建的结构判据。
    /// </summary>
    [Fact]
    public void AForeignVersionIsRefusedBeforeAnyShapeCheck()
    {
        var newer = Assert.Throws<SessionFormatUnsupportedException>(
            () => JsonlHeaderLine.ParseHeaderRecord(Record("{\"version\":5,\"junk\":[1,2,3]}")));

        Assert.Equal(SessionFormatRefusals.SessionFormatVersionRefusal("undefined", 5), newer.Message);
        Assert.Contains("upgrade the harness to open it", newer.Message, StringComparison.Ordinal);

        var older = Assert.Throws<SessionFormatUnsupportedException>(
            () => JsonlHeaderLine.ParseHeaderRecord(Record("{\"version\":3,\"id\":\"s\"}")));

        Assert.Equal(SessionFormatRefusals.SessionFormatVersionRefusal("s", 3), older.Message);
        Assert.Contains("ships no upgrade path", older.Message, StringComparison.Ordinal);
    }

    /// <summary>版本号印进文案时走 JS 的数字格式化，非整数与超大值都原样出现。</summary>
    [Theory]
    [InlineData("4.5", "v4.5")]
    [InlineData("1e300", "v1e+300")]
    [InlineData("0", "v0")]
    public void TheRefusalPrintsTheVersionTheWayJsWould(string version, string expected)
    {
        var error = Assert.Throws<SessionFormatUnsupportedException>(
            () => JsonlHeaderLine.ParseHeaderRecord(Record($"{{\"version\":{version},\"id\":\"s\"}}")));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    /// <summary>版本不是数字时那条函数**故意早退**，改由形状校验报"不是会话头"。</summary>
    [Theory]
    [InlineData("\"4\"")]
    [InlineData("null")]
    [InlineData("[4]")]
    public void ANonNumericVersionFallsThroughToTheShapeCheck(string version) =>
        Assert.Equal(
            "corrupt session log: first line is not a session header",
            Assert.Throws<SessionFormatException>(
                () => JsonlHeaderLine.ParseHeaderRecord(Record(
                    $"{{\"type\":\"session\",\"version\":{version},\"id\":\"s\",\"createdAt\":0,\"isSeeded\":false,\"delegationDepth\":0}}"))).Message);

    [Fact]
    public void RetiredPolicyFieldsAreRefusedBeforeTheShapeCheck() =>
        Assert.Equal(
            "session header uses retired policy baseline fields",
            Assert.Throws<SessionFormatException>(
                () => JsonlHeaderLine.ParseHeaderRecord(
                    Record($"{MinimalHeader[..^1]},\"sandboxMode\":\"workspace\"}}"))).Message);

    [Fact]
    public void UnknownKeysBreakTheWhitelist() =>
        Assert.Equal(
            "corrupt session log: first line is not a session header",
            Assert.Throws<SessionFormatException>(
                () => JsonlHeaderLine.ParseHeaderRecord(
                    Record($"{MinimalHeader[..^1]},\"extra\":1}}"))).Message);

    [Theory]
    [InlineData("type")]
    [InlineData("version")]
    [InlineData("id")]
    [InlineData("createdAt")]
    [InlineData("isSeeded")]
    [InlineData("delegationDepth")]
    public void EveryRequiredKeyIsRequired(string key)
    {
        var without = new SessionJsonObject(
            ((SessionJsonObject)SessionJsonText.Parse(MinimalHeader)).Entries.Where(entry => entry.Key != key));

        Assert.False(JsonlHeaderLine.IsHeaderLine(without));
    }

    [Fact]
    public void AMinimalHeaderIsAccepted()
    {
        Assert.True(JsonlHeaderLine.IsHeaderLine(SessionJsonText.Parse(MinimalHeader)));
    }

    [Theory]
    [InlineData("\"type\":\"Session\"")]
    [InlineData("\"type\":null")]
    [InlineData("\"id\":1")]
    [InlineData("\"isSeeded\":\"true\"")]
    [InlineData("\"isSeeded\":null")]
    [InlineData("\"createdAt\":-1")]
    [InlineData("\"createdAt\":1.5")]
    [InlineData("\"createdAt\":9007199254740992")]
    [InlineData("\"delegationDepth\":-1")]
    [InlineData("\"delegationDepth\":0.5")]
    [InlineData("\"cwd\":\"relative/path\"")]
    [InlineData("\"cwd\":null")]
    [InlineData("\"parentSession\":7")]
    [InlineData("\"parentSession\":null")]
    [InlineData("\"origin\":\"parent\"")]
    [InlineData("\"agentPreset\":7")]
    public void HeaderFieldsAreTypeChecked(string overridden)
    {
        var without = Rebuild(overridden);

        Assert.False(JsonlHeaderLine.IsHeaderLine(without));
    }

    /// <summary>四个可选字段：**键缺席**合法，**值是 null** 非法。</summary>
    [Fact]
    public void AbsentOptionalsAreFineButNullOptionalsAreNot()
    {
        Assert.True(JsonlHeaderLine.IsHeaderLine(SessionJsonText.Parse(MinimalHeader)));

        foreach (var key in (string[])["cwd", "parentSession", "origin", "agentPreset"])
        {
            var withNull = Rebuild($"\"{key}\":null");
            Assert.False(JsonlHeaderLine.IsHeaderLine(withNull));
        }
    }

    [Theory]
    [InlineData("\"cwd\":\"/abs\"", true)]
    [InlineData("\"cwd\":\"C:\\\\abs\"", true)]
    [InlineData("\"cwd\":\"c:/abs\"", true)]
    [InlineData("\"cwd\":\"C:relative\"", false)]
    [InlineData("\"cwd\":\"\"", false)]
    [InlineData("\"parentSession\":\"p\"", true)]
    [InlineData("\"origin\":\"subagent\"", true)]
    [InlineData("\"agentPreset\":\"review\"", true)]
    public void OptionalFieldsAcceptOnlyTheirOwnShapes(string overridden, bool accepted) =>
        Assert.Equal(accepted, JsonlHeaderLine.IsHeaderLine(Rebuild(overridden)));

    /// <summary>把 <see cref="MinimalHeader"/> 里某个键改掉之后的对象。</summary>
    /// <param name="overridden">形如 <c>"key":value</c> 的替换段。</param>
    /// <returns>替换后的对象。</returns>
    /// <remarks>
    /// 用 JSON 文本重建而不是手搓 <see cref="SessionJsonObject"/>：手搓的写法会让
    /// "键在不在"与"值是 null"看起来一样，而那正是这一层最容易错的地方。
    /// </remarks>
    private static SessionJsonObject Rebuild(string overridden)
    {
        var key = overridden[1..overridden.IndexOf('"', 1)];
        var entries = ((SessionJsonObject)SessionJsonText.Parse(MinimalHeader)).Entries
            .Where(entry => entry.Key != key)
            .ToList();
        entries.Add(new KeyValuePair<string, SessionJsonValue>(
            key,
            SessionJsonText.Parse(overridden[(overridden.IndexOf(':') + 1)..])));

        return new SessionJsonObject(entries);
    }

    private static byte[] Record(string json) => Encoding.UTF8.GetBytes(json + "\n");
}
