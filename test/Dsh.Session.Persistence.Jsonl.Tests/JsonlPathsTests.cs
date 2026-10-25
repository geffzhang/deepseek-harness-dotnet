namespace Dsh.Session.Persistence.Jsonl.Tests;

using Dsh.Session.Persistence.Jsonl;

/// <summary>路径段编码、项目目录键与目录布局（上游 <c>format.ts</c> 的路径半边）。</summary>
/// <remarks>
/// <b>期望值怎么来的。</b> 每一个转义值都在注释里写出码元的十六进制——<c>~002F</c> 是
/// <c>U+002F</c>（<c>/</c>），不是"大概是这个"。这一层是纯机械映射，但正因为机械，
/// "看着差不多"就会真的差一个字符，而差一个字符的后果是**磁盘上另一个目录**。
/// </remarks>
public sealed class JsonlPathsTests
{
    /// <summary>安全码位原样保留。</summary>
    [Fact]
    public void KeepsSafeCodeUnitsLiteral()
    {
        Assert.Equal("abc", JsonlPaths.EncodeSegment("abc"));
        Assert.Equal("ABC", JsonlPaths.EncodeSegment("ABC"));
        Assert.Equal("0189", JsonlPaths.EncodeSegment("0189"));
        Assert.Equal("-_._-", JsonlPaths.EncodeSegment("-_._-"));
        Assert.Equal("abc-123_X.Y", JsonlPaths.EncodeSegment("abc-123_X.Y"));
    }

    /// <summary>空段与两种目录遍历被拒（或特判），而不是编码成空串。</summary>
    [Fact]
    public void RefusesTheEmptySegmentAndSpecialCasesTheDots()
    {
        Assert.Throws<ArgumentException>(() => JsonlPaths.EncodeSegment(string.Empty));
        Assert.Equal("~002E", JsonlPaths.EncodeSegment("."));
        Assert.Equal("~002E~002E", JsonlPaths.EncodeSegment(".."));
    }

    /// <summary>
    /// <c>..</c> 的特判只对**整个段**成立；出现在中间时依然逐字符编码。
    /// </summary>
    /// <remarks>
    /// <c>"../x"</c> 的四个码元是 <c>.</c> <c>.</c> <c>/</c> <c>x</c>：
    /// 前两个是安全字符（<c>.</c> 在白名单里），<c>/</c> 是 <c>U+002F</c>。
    /// 所以结果是 <c>..~002Fx</c>——**不是** <c>~002E~002E~002Fx</c>。
    /// 这一条容易"顺手统一"，统一了就与上游不一致（虽然两边都不会遍历，但名字不同）。
    /// </remarks>
    [Fact]
    public void TraversalOnlyEncodesAsAWholeSegment()
    {
        Assert.Equal("..~002Fx", JsonlPaths.EncodeSegment("../x"));
        Assert.Equal("a..b", JsonlPaths.EncodeSegment("a..b"));
    }

    /// <summary>转义前缀自己必须转义，否则编码不是单射。</summary>
    [Fact]
    public void EscapesTheEscapePrefix()
    {
        Assert.Equal("~007E", JsonlPaths.EncodeSegment("~"));
        Assert.Equal("a~007Eb", JsonlPaths.EncodeSegment("a~b"));
        // 单射：字面量 "~002E" 与 "." 必须落到不同结果，否则两个会话会写进同一个目录。
        Assert.NotEqual(JsonlPaths.EncodeSegment("."), JsonlPaths.EncodeSegment("~002E"));
    }

    /// <summary>分隔符、驱动符、空白与控制字符都走 <c>~XXXX</c>。</summary>
    /// <param name="raw">原始码元。</param>
    /// <param name="expected">期望编码。</param>
    [Theory]
    [InlineData("a/b", "a~002Fb")]      // U+002F
    [InlineData("a b", "a~0020b")]      // U+0020
    [InlineData("a:b", "a~003Ab")]      // U+003A
    [InlineData("a\0b", "a~0000b")]     // U+0000
    public void EscapesUnsafeCodeUnits(string raw, string expected) =>
        Assert.Equal(expected, JsonlPaths.EncodeSegment(raw));

    /// <summary>
    /// 孤立代理项按**码元**编码，不被替换也不抛。
    /// </summary>
    /// <remarks>
    /// <c>U+D800</c> 单独出现时不是合法码位，但它是合法 JSON（<c>"\ud800"</c>）
    /// 也是合法 .NET 字符串。按码位迭代（<see cref="System.Text.Rune"/>）会得到
    /// <c>U+FFFD</c>——那是**另一个字符串**，于是这个会话 id 在本仓存不下来。
    /// 四位十六进制正好装下一个码元，这就是上游按 <c>charCodeAt</c> 迭代的原因。
    /// </remarks>
    [Fact]
    public void PreservesLoneSurrogatesAsCodeUnits()
    {
        Assert.Equal("~D800", JsonlPaths.EncodeSegment("\uD800"));
        Assert.Equal("~DFFF", JsonlPaths.EncodeSegment("\uDFFF"));
        Assert.Equal("a~D800b", JsonlPaths.EncodeSegment("a\uD800b"));
    }

    /// <summary>项目键把驱动符与分隔符变成 <c>-</c>。</summary>
    [Fact]
    public void ProjectKeyTurnsSeparatorsIntoDashes()
    {
        Assert.Equal("--C-Users-me--", JsonlPaths.ProjectKey("C:\\Users\\me"));
        Assert.Equal("--home-me--", JsonlPaths.ProjectKey("/home/me"));
    }

    /// <summary>
    /// 连续分隔符**只留一个**，且前导 <c>-</c> 全剥。
    /// </summary>
    /// <remarks>
    /// 这是有损的那一半：<c>"/home/me"</c> 与 <c>"//home//me"</c> 落到同一个键。
    /// 代价是撞键共目录（每份日志自带 <c>cwd</c>，恢复不会认错会话）。
    /// </remarks>
    [Fact]
    public void ProjectKeyCollapsesSeparatorRunsAndStripsLeadingDashes()
    {
        Assert.Equal("--home-me--", JsonlPaths.ProjectKey("//home//me"));
        Assert.Equal("--home-me--", JsonlPaths.ProjectKey("///home/me"));
        Assert.Equal("--a-b--", JsonlPaths.ProjectKey("a//b"));
        Assert.Equal("--a-b--", JsonlPaths.ProjectKey("a\\\\b"));
    }

    /// <summary>剥完是空串时用 <c>root</c>——空目录名在部分平台上非法。</summary>
    [Fact]
    public void ProjectKeyFallsBackToRoot()
    {
        Assert.Equal("--root--", JsonlPaths.ProjectKey("/"));
        Assert.Equal("--root--", JsonlPaths.ProjectKey("//"));
        Assert.Equal("--root--", JsonlPaths.ProjectKey(":"));
    }

    /// <summary>
    /// 剥的是**前导**，不是两端：尾随的 <c>-</c> 留着。
    /// </summary>
    /// <remarks>
    /// <c>"C:"</c> 的码元是 <c>C</c> 与 <c>:</c>：<c>C</c> 安全；<c>:</c> 是分隔符，
    /// 因为尚未进入分隔符连续段，所以补一个 <c>-</c>。于是可读串是 <c>"C-"</c>，
    /// 剥前导（没有）后包成 <c>--C---</c>。写成"两端都 trim"会得到 <c>--C--</c>——
    /// 那是另一个目录，且只在"cwd 恰好以冒号结尾"时暴露。
    /// </remarks>
    [Fact]
    public void ProjectKeyKeepsTrailingDashes()
    {
        Assert.Equal("--C---", JsonlPaths.ProjectKey("C:"));
    }

    /// <summary>不安全码元在项目键里同样走 <c>~XXXX</c>。</summary>
    [Fact]
    public void ProjectKeyEscapesUnsafeCodeUnits()
    {
        // '~' 是 U+007E；中间的 '/' 变成 '-'。
        Assert.Equal("--~007E-x--", JsonlPaths.ProjectKey("~/x"));
    }

    /// <summary>项目键截断到 251 再包两层 <c>-</c>，合计 255。</summary>
    [Fact]
    public void ProjectKeyBoundsTheComponent()
    {
        var key = JsonlPaths.ProjectKey(new string('a', 300));
        Assert.Equal(255, key.Length);
        Assert.Equal("--" + new string('a', 251) + "--", key);
    }

    /// <summary>空路径被拒，不产出空目录名。</summary>
    [Fact]
    public void ProjectKeyRefusesEmptyInput() =>
        Assert.Throws<ArgumentException>(() => JsonlPaths.ProjectKey(string.Empty));

    /// <summary>没有 <c>cwd</c> 时落到 <c>_no-cwd</c>。</summary>
    [Fact]
    public void MissingCwdUsesThePlaceholderDirectory() =>
        Assert.Equal(Path.Combine("root", "_no-cwd"), JsonlPaths.ProjectDir("root", null));

    /// <summary>目录布局：根 → 项目键 → 编码后的会话 id。</summary>
    /// <remarks>
    /// 期望值用 <see cref="Path.Combine(string, string[])"/> 拼，而不是写死分隔符：
    /// 被验的是**分段顺序与段内容**，不是平台分隔符。
    /// </remarks>
    [Fact]
    public void SessionDirectoryNestsUnderTheProjectKey()
    {
        Assert.Equal(
            Path.Combine("root", "--C-Users-me--", "abc"),
            JsonlPaths.SessionDir("root", "C:\\Users\\me", "abc"));
        Assert.Equal(
            Path.Combine("root", "--C-Users-me--", "~002E~002E"),
            JsonlPaths.SessionDir("root", "C:\\Users\\me", ".."));
        Assert.Equal(
            Path.Combine("root", "_no-cwd", "abc"),
            JsonlPaths.SessionDir("root", null, "abc"));
    }

    /// <summary>某一代的路径 = 会话目录 + 带压缩后缀的世代名。</summary>
    [Fact]
    public void GenerationPathAddsTheGenerationFilename()
    {
        var directory = Path.Combine("root", "--p--", "abc");

        Assert.Equal(
            Path.Combine(directory, "session.jsonl"),
            JsonlPaths.GenerationLogPath("root", "/p", "abc", 0, JsonlCompression.None));
        Assert.Equal(
            Path.Combine(directory, "session.v3.jsonl.zstd"),
            JsonlPaths.GenerationLogPath("root", "/p", "abc", 3, JsonlCompression.Zstd));
    }

    /// <summary>
    /// 当前世代的路径用 <see cref="Dsh.Session.SessionFormats.Version"/>，与显式传该版本一致。
    /// </summary>
    /// <remarks>
    /// 这不是循环论证：它钉的是"<c>LogPath</c> 没有自己写死一个数字"。
    /// 若有人把版本改成字面量 4，升到 v5 时这条仍会过——所以另有一条断言直接比版本号来源。
    /// </remarks>
    [Fact]
    public void CurrentGenerationPathUsesTheSessionFormatVersion()
    {
        Assert.Equal(
            JsonlPaths.GenerationLogPath("root", "/p", "abc", Dsh.Session.SessionFormats.Version, JsonlCompression.None),
            JsonlPaths.LogPath("root", "/p", "abc", JsonlCompression.None));
        Assert.Equal(4, Dsh.Session.SessionFormats.Version);
    }
}
