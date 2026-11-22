namespace Dsh.Tools.Tests;

/// <summary>
/// 客户端时区名规范化判据（上游 <c>util/time/tests/time.spec.ts</c> 的 4 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 第 2 条（别名 → 规范名）在本仓只能验"语义"，不能验"具体映射"。</b>
/// 上游借运行时的 ICU 数据把 <c>Asia/Chongqing</c> 解析成某个规范名；本仓实测
/// .NET 在 Windows 上不支持任何 IANA 名（见 <see cref="ClientTimeZone"/> 备注），
/// 所以这里用一个桩规范化器验证"**别名不会被原样放行**"这条性质，
/// 而"每个别名组解析到哪个名字"属于 ICU 数据、不是这个库的选择。
/// </para>
/// <para>
/// <b>⚠️ 判据只钉本库的职责：校验与规范化。</b> 它不格式化、不带失败词汇——
/// 每个边界自己决定怎么拒绝。
/// </para>
/// </remarks>
public sealed class ClientTimeZoneTests
{
    /// <summary>把若干个别名映射到同一个规范名的桩（模拟 ICU 的行为）。</summary>
    private sealed class AliasCanonicalizer(IReadOnlyDictionary<string, string> aliases) : ITimeZoneCanonicalizer
    {
        public string? Resolve(string value) => aliases.TryGetValue(value, out var canonical) ? canonical : value;
    }

    /// <summary>对任何名字都回答"平台不支持"的桩。</summary>
    private sealed class RejectingCanonicalizer : ITimeZoneCanonicalizer
    {
        public string? Resolve(string value) => null;
    }

    [Fact]
    public void AcceptsUtcAndAreaLocationNamesUnchanged()
    {
        // 没有规范化器时，纯校验：形状合法的名字原样返回。
        Assert.Equal("UTC", ClientTimeZone.Canonicalize("UTC"));
        Assert.Equal("Asia/Shanghai", ClientTimeZone.Canonicalize("Asia/Shanghai"));
        Assert.Equal("Europe/London", ClientTimeZone.Canonicalize("Europe/London"));
    }

    [Fact]
    public void AnswersThePlatformCanonicalNameRatherThanTheAliasAskedFor()
    {
        // 一个别名组：三个名字指向同一个规范名。
        var canonicalizer = new AliasCanonicalizer(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Asia/Chongqing"] = "Asia/Shanghai",
            ["Asia/Beijing"] = "Asia/Shanghai",
        });

        var canonical = ClientTimeZone.Canonicalize("Asia/Chongqing", canonicalizer);

        // 持久记录要与"读者后来派生的名字"比较，所以别名**不能**存活到边界之外。
        Assert.NotEqual("Asia/Chongqing", canonical);
        Assert.Equal("Asia/Shanghai", canonical);

        // 规范名再走一遍必须是不动点——否则同一记录两次读写会产生两个身份。
        Assert.Equal(canonical, ClientTimeZone.Canonicalize(canonical, canonicalizer));
    }

    [Fact]
    public void RefusesBlankPaddedAbbreviatedAndSingleSegmentNames()
    {
        string?[] refusals = ["", " ", " UTC", "UTC ", "CST", "GMT+8", "Asia", "utc"];
        foreach (var value in refusals)
        {
            Assert.Null(ClientTimeZone.Canonicalize(value));
        }

        // 空与 null 都要拒（上游的 `undefined` 对应本仓的 null）。
        Assert.Null(ClientTimeZone.Canonicalize(null));
    }

    [Fact]
    public void RefusesAWellFormedNameThePlatformDoesNotSupport()
    {
        // 形状合法（两段、字符都合规），但平台不认——由规范化器回答 null。
        Assert.Null(ClientTimeZone.Canonicalize("Not/A_Real_Zone", new RejectingCanonicalizer()));

        // 反证：同一个名字在没有规范化器时只做形状检查，会被原样接受。
        // 这正是"不注入就不声称平台支持性"的含义。
        Assert.Equal("Not/A_Real_Zone", ClientTimeZone.Canonicalize("Not/A_Real_Zone"));
    }

    [Fact]
    public void RefusesACanonicalResultThatIsItselfMalformed()
    {
        // 平台的返回值也要过形状检查：单段名不是时区身份，按"不可用"处理。
        var broken = new AliasCanonicalizer(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Asia/Shanghai"] = "Asia",
        });

        Assert.Null(ClientTimeZone.Canonicalize("Asia/Shanghai", broken));
    }
}
