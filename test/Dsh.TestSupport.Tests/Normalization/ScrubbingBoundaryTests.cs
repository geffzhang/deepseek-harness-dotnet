namespace Dsh.TestSupport.Tests.Normalization;

using Dsh.TestSupport.Json;
using Dsh.TestSupport.Normalization;

/// <summary>
/// 字符串脱敏的边界判定。
/// </summary>
/// <remarks>
/// cwd 替换是归一化里最容易"看起来对"的一步：换掉第一处太容易了，
/// 难的是<b>不换</b>那些只是共享前缀的路径、以及<b>换掉</b>同一个目录的另一种拼写。
/// 这里逐条钉住这些边界，因为它们在真实日志里每天都会出现（<c>/tmp/work</c> 与 <c>/tmp/workspace</c>）。
/// </remarks>
public sealed class ScrubbingBoundaryTests
{
    private static NormalizeContext Context => NormalizeContext.ForCwd("/tmp/work");

    [Theory]
    [InlineData("/tmp/work/file.txt", "{{cwd}}/file.txt")]
    [InlineData("see /tmp/work/.", "see {{cwd}}/.")]
    [InlineData("cd /tmp/work", "cd {{cwd}}")]
    [InlineData("(/tmp/work)", "({{cwd}})")]
    [InlineData("\"/tmp/work\"", "\"{{cwd}}\"")]
    public void Scrub_WhenCwdSitsOnTextBoundary_ShouldTokenize(string value, string expected)
    {
        Assert.Equal(expected, Scrub(value, Context));
    }

    [Theory]
    [InlineData("/tmp/workspace/file.txt")]
    [InlineData("/tmp/work.log/file.txt")]
    [InlineData("x/tmp/work")]
    [InlineData("/tmp/work2")]
    public void Scrub_WhenPathOnlySharesTheCwdPrefix_ShouldLeaveItAlone(string value)
    {
        Assert.Equal(value, Scrub(value, Context));
    }

    [Fact]
    public void Scrub_WhenUriPrefixPrecedesCwd_ShouldStillTokenize()
    {
        // file:// URL 里 cwd 前面是 '/'，既不是空白也不在 PATH_TEXT_BOUNDARY 集合里，
        // 必须靠 FILE_URI 前缀规则单独放行，否则 file URI 永远换不掉。
        Assert.Equal(
            "open file://{{cwd}}/a.txt",
            Scrub("open file:///tmp/work/a.txt", Context));
    }

    [Fact]
    public void Scrub_WhenCwdIsReportedWithMacPrivatePrefix_ShouldCollapse()
    {
        // macOS：会话头里是 /tmp/work，fs 工具解析符号链接后报 /private/tmp/work。
        Assert.Equal("{{cwd}}/a.txt", Scrub("/private/tmp/work/a.txt", Context));
    }

    [Fact]
    public void Scrub_WhenAliasesOverlap_ShouldReplaceLongestSpellingFirst()
    {
        var ctx = new NormalizeContext
        {
            SessionIds = [],
            Cwd = "/tmp/w",
            CwdAliases = ["/tmp/work"],
        };

        // 先换短的 /tmp/w 会把 /tmp/work 撕成 "{{cwd}}ork"，长拼写必须先手。
        Assert.Equal("{{cwd}}/a", Scrub("/tmp/work/a", ctx));
    }

    [Theory]
    [InlineData(CwdPathMode.Canonical, "{{cwd}}/a/b")]
    [InlineData(CwdPathMode.Native, "{{cwd}}\\a\\b")]
    public void Scrub_WhenTokenIsFollowedBySeparators_ShouldHonorCwdPathMode(
        CwdPathMode mode,
        string expected)
    {
        var options = new NormalizeOptions { CwdPathMode = mode };

        Assert.Equal(expected, Scrub("{{cwd}}\\a\\b", Context, options));
    }

    [Fact]
    public void Scrub_WhenBackslashIsOutsideTheToken_ShouldNeverRewriteIt()
    {
        // 全局把 \ 换成 / 会毁掉正则、命令与模型写的正文。只有 cwd 记号之下的路径才规整。
        Assert.Equal("re:\\d+ and {{cwd}}/a", Scrub("re:\\d+ and {{cwd}}\\a", Context));
    }

    [Fact]
    public void Scrub_WhenUsageUpdateCarriesNumericUsed_ShouldTokenizeIt()
    {
        var frame = """{"id":1,"update":{"sessionUpdate":"usage_update","used":1234}}""";

        var output = SessionNormalizer.NormalizeStdout(frame + "\n", Context);

        Assert.Contains("\"used\":\"{{usedTokens}}\"", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Scrub_WhenUsedIsAlreadyTokenized_ShouldStayIdempotent()
    {
        // 幂等的关键：字符串形态的 used 不再被当成数字替换一次。
        var frame = """{"id":1,"update":{"sessionUpdate":"usage_update","used":"{{usedTokens}}"}}""";

        var output = SessionNormalizer.NormalizeStdout(frame + "\n", Context);

        Assert.Contains("\"used\":\"{{usedTokens}}\"", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(IdentityMode.Legacy, "{{messageId}}")]
    [InlineData(IdentityMode.Preserve, "11111111-1111-4111-8111-111111111111")]
    public void Scrub_WhenKeyIsMessageId_ShouldHonorIdentityMode(IdentityMode mode, string expected)
    {
        var frame = """{"id":1,"messageId":"11111111-1111-4111-8111-111111111111"}""";
        var options = new NormalizeOptions { IdentityMode = mode };

        var output = JsonValue.Parse(SessionNormalizer.NormalizeStdout(frame + "\n", Context, options));

        Assert.Equal(expected, ((JsonObject)output).GetString("messageId"));
    }

    [Fact]
    public void Scrub_WhenSnapshotSpillPathAppears_ShouldTokenizeLocatorByName()
    {
        const string Value =
            "/tmp/dsh-acp-snapshot-spill/session-0123456789ab/0123456789ab-payload.txt";

        Assert.Equal("{{spillLocator:payload.txt}}", Scrub(Value, Context));
    }

    [Fact]
    public void Scrub_WhenEventReadEnvelopeCarriesPrettyJson_ShouldZeroTheTargetTimeOnly()
    {
        // 事件读出结果是一段「信封 + 围栏 JSON」。只有围栏里的 time 归零，
        // 信封外的时间必须留着——它是回归信号。
        const string Value =
            "Session s — t\n"
            + "Target event seq 3:\n"
            + "```json\n"
            + "{\n"
            + "  \"type\": \"x\",\n"
            + "  \"time\": 1750000000000,\n"
            + "  \"n\": 1\n"
            + "}\n"
            + "```";

        var scrubbed = Scrub(Value, Context);

        Assert.Contains("\"time\": {{eventTime}},", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("1750000000000", scrubbed, StringComparison.Ordinal);
    }

    /// <summary>把一个字符串塞进 JSON-RPC 帧走一遍 public 归一化，再取回来。</summary>
    private static string Scrub(string value, NormalizeContext ctx, NormalizeOptions? options = null)
    {
        var frame = new JsonObject()
            .Set("id", JsonNumber.FromInt64(1))
            .Set("params", new JsonObject().Set("text", new JsonString(value)));

        var output = SessionNormalizer.NormalizeStdout(frame.ToCompactJson() + "\n", ctx, options);
        var record = (JsonObject)JsonValue.Parse(output.Split('\n')[0]);
        return ((JsonObject)record.Get("params")!).GetString("text")!;
    }
}
