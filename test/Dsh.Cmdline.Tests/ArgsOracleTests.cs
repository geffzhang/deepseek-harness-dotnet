namespace Dsh.Cmdline.Tests;

using System.Text.Json;

/// <summary>启动器参数解析的语料判据。</summary>
/// <remarks>
/// <para>
/// <b>每条语料一行理论用例。</b> 语料 415 条全部实跑：根命令 383 条、<c>plugin</c> 子命令 32 条。
/// </para>
/// <para>
/// <b>理论参数用行号不用 JSON 行。</b> 传原始行的话，每条用例名会变成一行 76KB 里的某一行；
/// 传行号后用例名是 `MatchesTheUpstreamOracle(row: 42)`，失败消息里再带 argv。
/// </para>
/// <para>
/// <b>语料里有三个字段不是断言，是输入。</b> <c>manage</c> 是上游 <c>parseDshArgs</c> 的第三个实参
/// （是否允许管理 <c>desktop</c> 这个保留 profile），所以同一 argv 会有两条期望值不同的语料
/// （`plugin --profile desktop add x` 在 <c>manage</c> 两种取值下分别是"调用"与"退 1"）。
/// 这不是语料矛盾，是上游行为依赖那个开关。
/// </para>
/// </remarks>
public sealed class ArgsOracleTests
{
    private static readonly IReadOnlyList<Oracle.Case> Cases = Oracle.Load();

    /// <summary>语料行号（跳过元数据首行）。</summary>
    public static TheoryData<int> Rows
    {
        get
        {
            var data = new TheoryData<int>();
            foreach (var item in Cases)
            {
                data.Add(item.Index);
            }

            return data;
        }
    }

    private static Oracle.Case CaseAt(int line) =>
        Cases.First(item => item.Index == line);

    [Theory]
    [MemberData(nameof(Rows))]
    public void MatchesTheUpstreamOracle(int row)
    {
        var item = CaseAt(row);

        using var document = JsonDocument.Parse(item.Raw);
        var expected = document.RootElement;
        var (result, standard, error) = Oracle.Run(item.Argv, item.Manage);

        Assert.False(
            expected.TryGetProperty("crash", out _),
            $"{item.Describe()}: the oracle recorded a thrown error, which this project must now explain");

        if (expected.TryGetProperty("exit", out var exitCode))
        {
            // 读 <c>Value</c> 而不是 <c>result</c> 本身：<see cref="DshParseResult"/> 是联合
            // （值类型），装箱之后类型恒为 <c>DshParseResult</c>，直接 IsType 会红在"包装"上
            // 而不是"哪一支"上。读 Value 才是那条"必须是这一支"的判据。
            var exit = Assert.IsType<DshParseResult.Exit>(result.Value);
            Assert.Equal(exitCode.GetInt32(), exit.Code);
            Assert.Equal(expected.GetProperty("stdout").GetString(), standard);
            Assert.Equal(expected.GetProperty("stderr").GetString(), error);
            return;
        }

        var invocation = Assert.IsType<DshParseResult.Invocation>(result.Value).Value;
        AssertInvocation(invocation, expected.GetProperty("invocation"), item);
        Assert.Equal(string.Empty, standard);
        Assert.Equal(string.Empty, error);
    }

    /// <summary>
    /// 输出通道必须是纯 LF 文本、不含 ANSI——B4 判据⑤。
    /// </summary>
    /// <remarks>
    /// <b>这条是跨语料的，不在任何单条语料里。</b> 没有 CR 的断言是"一次写错就会红"，
    /// 而单条语料只能证明"这一条没写错"。上游的输出通道是 Node 的 <c>process.stdout</c>，
    /// 本仓是 <see cref="TextWriter"/> 接缝——两者的默认值不同（<see cref="StringWriter"/> 的
    /// <c>NewLine</c> 是 CRLF），所以这张网必须自己张。
    /// </remarks>
    [Fact]
    public void TheOutputChannelIsPlainLfTextWithoutAnsi()
    {
        var checkedRows = 0;
        foreach (var item in Cases)
        {
            var (_, standard, error) = Oracle.Run(item.Argv, item.Manage);
            foreach (var text in new[] { standard, error })
            {
                Assert.DoesNotContain('\r', text);
                Assert.DoesNotContain('\u001b', text);
            }

            checkedRows++;
        }

        Assert.True(checkedRows > 400, $"only {checkedRows} rows were checked");
    }

    /// <summary>语料的条数与分支分布是判据的一部分：语料被削掉时这条会红。</summary>
    /// <remarks>
    /// <b>为什么要有这条。</b> 其余用例是数据驱动的：语料文件少一行，就少一条用例，而
    /// "少了"本身没有任何用例会红。这条把"语料还在"变成一条断言。
    /// </remarks>
    [Fact]
    public void TheCorpusStillCoversTheWholeBehaviorSurface()
    {
        Assert.Equal(442, Cases.Count);
        Assert.Equal(43, Cases.Count(static item => item.IsPluginBranch));
        Assert.Equal(442 - 43, Cases.Count(static item => !item.IsPluginBranch));

        // `manage` 两种取值都必须有语料：它是上游的第三个实参，只测一种取值就漏掉半边行为。
        Assert.True(
            Cases.Any(static item => item.Manage),
            "no row exercises manageDesktopProfile: true");
        Assert.True(
            Cases.Any(static item => !item.Manage),
            "no row exercises manageDesktopProfile: false");
    }

    private static void AssertInvocation(
        DshInvocation invocation,
        JsonElement expected,
        Oracle.Case item)
    {
        var mode = expected.GetProperty("mode").GetString();
        Assert.True(
            string.Equals(mode, ModeOf(invocation), StringComparison.Ordinal),
            $"{item.Describe()}: mode is {ModeOf(invocation)}, the oracle says {mode}");
        Assert.Equal(expected.GetProperty("profile").GetString(), ProfileOf(invocation));
        Assert.Equal(
            Oracle.OptionalString(expected, "fromDefaultProfile"),
            FromDefaultProfileOf(invocation));

        switch (invocation)
        {
            case DshInvocation.ProfileBoot boot:
                Assert.Equal(Oracle.Strings(expected, "patches"), boot.Patches);
                Assert.Equal(Oracle.Strings(expected, "args"), boot.Args);
                break;

            case DshInvocation.ConfigDump dump:
                Assert.Equal(expected.GetProperty("defaultOnly").GetBoolean(), dump.DefaultOnly);
                Assert.Equal(Oracle.Strings(expected, "patches"), dump.Patches);
                break;

            case DshInvocation.ConfigSchemaDump schema:
                Assert.Equal(Oracle.Strings(expected, "patches"), schema.Patches);
                break;

            case DshInvocation.PluginForward plugin:
                Assert.Equal(Oracle.Strings(expected, "args"), plugin.Args);
                break;

            // 原来这里是 `default:` —— 联合**没有**第五种子类可接，那个分支只是把
            // "以后有人加一支忘了改这里"变成静默跳过。现在漏一支会先在 ModeOf/ProfileOf
            // 那三个 switch **表达式**上报 CS8509（表达式才有穷尽性检查），所以这条臂
            // 只留住唯一还能走的空内容情形。
            case null:
                Assert.Fail($"{item.Describe()}: invocation has no content");
                break;
        }
    }

    private static string ModeOf(DshInvocation invocation) => invocation switch
    {
        DshInvocation.ProfileBoot => "profile",
        DshInvocation.ConfigDump => "dump-config",
        DshInvocation.ConfigSchemaDump => "dump-config-schema",
        DshInvocation.PluginForward => "plugin",
        null => "unknown",
    };

    private static string ProfileOf(DshInvocation invocation) => invocation switch
    {
        DshInvocation.ProfileBoot boot => boot.Profile,
        DshInvocation.ConfigDump dump => dump.Profile,
        DshInvocation.ConfigSchemaDump schema => schema.Profile,
        DshInvocation.PluginForward plugin => plugin.Profile,
        null => string.Empty,
    };

    private static string? FromDefaultProfileOf(DshInvocation invocation) => invocation switch
    {
        DshInvocation.ProfileBoot boot => boot.FromDefaultProfile,
        DshInvocation.ConfigDump dump => dump.FromDefaultProfile,
        DshInvocation.ConfigSchemaDump schema => schema.FromDefaultProfile,
        null => null,
        // `PluginForward` 没有这个字段：它是唯一一支在上游的 `mode` 里不带
        // `fromDefaultProfile` 的形态，因此显式丢弃而不是塞进 `null =>`。
        DshInvocation.PluginForward => null,
    };
}
