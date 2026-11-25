namespace Dsh.Cli.Tests;

using Dsh.Boot.Cmdline;

/// <summary>
/// <see cref="DshArgs"/> 的行为测试（上游 <c>apps/cli/tests/args.spec.ts</c> 的 18 条用例）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 判据是从上游逐条搬过来的，不是按本仓实现反写的。</b> 这一条很重要：
/// 上游的 <c>parseDshArgs</c> 用 commander 配置出解析行为，本仓禁用 commander 之后
/// **自己写了解析器**（见 <see cref="DshArgs"/> 的类文档）。若按实现写判据，
/// 「自己写的解析器」与「commander」之间那些微妙差异就一条也抓不到 ——
/// 而那正是这一片唯一的风险。
/// </para>
/// <para>
/// <b>⚠️ 未移植的四条，理由统一：<c>plugin</c> 转发那一档本仓是 fail-loud 的</b>（<c>N032</c>）。
/// 对应上游：
/// <c>routes the plugin pnpm forwarder</c>、
/// <c>prints the plugin forwarder help for %j</c>、
/// <c>permits installed Desktop plugin commands for %s</c>、
/// 以及 <c>reserves leading plugin for management</c> 的前三条 plugin 断言。
/// 本仓改用一条 <see cref="ALeadingPluginTokenFailsLoud"/> 钉住"它是显式失败而不是静默退化"。
/// </para>
/// <para>
/// <b>⚠️ 不要用 record 的相等去断言整个 invocation。</b>
/// <see cref="DshInvocation.ProfileInvocation"/> 里的 <c>Patches</c>／<c>Args</c> 是
/// <see cref="IReadOnlyList{T}"/>，record 生成的相等对它们做**引用**比较 ⇒
/// 两个内容相同的列表会被判为不等。所以这里逐字段断言（<see cref="AssertProfile"/> 之类）。
/// </para>
/// </remarks>
public sealed class DshArgsTests
{
    private const string Version = "1.2.3";

    // ── 夹具 ────────────────────────────────────────────────────────────────

    private static DshInvocation Parse(params string[] argv) => DshArgs.Parse(argv, Version);

    /// <summary>一次"请求退出"的完整后果：退出码 ＋ 两条流。</summary>
    private sealed record ExitResult(int Code, string Output, string Error);

    /// <summary>
    /// 捕获退出码，并把两条流换成可读的字符串（上游 <c>exitCode()</c> ＋ <c>vi.spyOn</c>）。
    /// </summary>
    private static ExitResult Exit(params string[] argv)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var previousOut = CmdlineInternals.Out;
        var previousError = CmdlineInternals.Error;

        CmdlineInternals.Out = output;
        CmdlineInternals.Error = error;
        try
        {
            _ = DshArgs.Parse(argv, Version);
            throw new InvalidOperationException(
                "expected [" + string.Join(", ", argv) + "] to exit");
        }
        catch (AppExitRequestedException exit)
        {
            return new ExitResult(exit.Code, output.ToString(), error.ToString());
        }
        finally
        {
            CmdlineInternals.Out = previousOut;
            CmdlineInternals.Error = previousError;
        }
    }

    private static void AssertProfile(
        DshInvocation actual,
        string profile,
        IEnumerable<string> patches,
        IEnumerable<string> args,
        string? fromDefaultProfile = null)
    {
        var invocation = Assert.IsType<DshInvocation.ProfileInvocation>(actual);
        Assert.Equal(profile, invocation.Profile);
        Assert.Equal(fromDefaultProfile, invocation.FromDefaultProfile);
        Assert.Equal(patches, invocation.Patches);
        Assert.Equal(args, invocation.Args);
    }

    private static void AssertDump(
        DshInvocation actual,
        string profile,
        bool defaultOnly,
        IEnumerable<string> patches,
        string? fromDefaultProfile = null)
    {
        var invocation = Assert.IsType<DshInvocation.DumpConfigInvocation>(actual);
        Assert.Equal(profile, invocation.Profile);
        Assert.Equal(fromDefaultProfile, invocation.FromDefaultProfile);
        Assert.Equal(defaultOnly, invocation.DefaultOnly);
        Assert.Equal(patches, invocation.Patches);
    }

    private static void AssertSchema(
        DshInvocation actual,
        string profile,
        IEnumerable<string> patches,
        string? fromDefaultProfile = null)
    {
        var invocation = Assert.IsType<DshInvocation.DumpConfigSchemaInvocation>(actual);
        Assert.Equal(profile, invocation.Profile);
        Assert.Equal(fromDefaultProfile, invocation.FromDefaultProfile);
        Assert.Equal(patches, invocation.Patches);
    }

    /// <summary>
    /// 逐字段比较两个 invocation（<b>不能用 record 的相等</b>，理由见类文档）。
    /// </summary>
    private static void AssertSameInvocation(DshInvocation expected, DshInvocation actual)
    {
        switch (expected)
        {
            case DshInvocation.ProfileInvocation profile:
                AssertProfile(actual, profile.Profile, profile.Patches, profile.Args, profile.FromDefaultProfile);
                break;

            case DshInvocation.DumpConfigInvocation dump:
                AssertDump(actual, dump.Profile, dump.DefaultOnly, dump.Patches, dump.FromDefaultProfile);
                break;

            case DshInvocation.DumpConfigSchemaInvocation schema:
                AssertSchema(actual, schema.Profile, schema.Patches, schema.FromDefaultProfile);
                break;

            default:
                throw new InvalidOperationException("unknown invocation kind: " + expected.GetType().Name);
        }
    }

    // ── ① 路由 profile 启动与简写 ────────────────────────────────────────────
    // 上游 `routes profile boots and shorthand, handing the rest to the app`

    [Fact]
    public void RoutesProfileBootsAndShorthandHandingTheRestToTheApp()
    {
        AssertProfile(Parse("--profile", "tui"), "tui", [], []);

        AssertProfile(
            Parse("--profile", "tui", "--patch", "a.yml", "--patch", "b.yml"),
            "tui",
            ["a.yml", "b.yml"],
            []);

        AssertProfile(
            Parse("--profile", "rescue", "--from-default-profile", "web"),
            "rescue",
            [],
            [],
            fromDefaultProfile: "web");

        AssertProfile(Parse("web"), "web", [], []);

        AssertProfile(Parse("web", "--patch", "web.yml"), "web", ["web.yml"], []);
    }

    // ── ② 边界：第一个不认识的 token 起全归应用 ──────────────────────────────

    [Fact]
    public void EndsTheLauncherFlagsAtTheFirstTokenItDoesNotOwn()
    {
        // 应用自己的旗标（含它的 -h）与位置参数逐字到达应用。
        AssertProfile(
            Parse("--profile", "tui", "--resume", "abc"),
            "tui", [], ["--resume", "abc"]);

        AssertProfile(
            Parse("--profile", "web", "-h"),
            "web", [], ["-h"]);

        AssertProfile(
            Parse("web", "--host", "127.0.0.1", "--port", "8080", "--no-open", "--future-web-flag"),
            "web", [], ["--host", "127.0.0.1", "--port", "8080", "--no-open", "--future-web-flag"]);

        AssertProfile(
            Parse("--profile", "headless", "run", "the", "tests"),
            "headless", [], ["run", "the", "tests"]);

        // ⚠️ 边界之后出现的 launcher 旗标也归应用。
        AssertProfile(
            Parse("--profile", "tui", "--patch", "a.yml", "--resume", "b", "--patch", "late.yml"),
            "tui", ["a.yml"], ["--resume", "b", "--patch", "late.yml"]);

        AssertProfile(
            Parse("--profile", "rescue", "--resume", "abc", "--from-default-profile", "web"),
            "rescue", [], ["--resume", "abc", "--from-default-profile", "web"]);

        AssertProfile(
            Parse("web", "--from-default-profile", "web"),
            "web", [], [], fromDefaultProfile: "web");
    }

    // ── ③ 简写展开不查 profile 是否存在 ──────────────────────────────────────

    [Theory]
    [InlineData("web")]
    [InlineData("headless")]
    [InlineData("sdk")]
    [InlineData("sdk-minimal")]
    [InlineData("acp")]
    [InlineData("tui")]
    [InlineData("custom")]
    [InlineData("run")]
    [InlineData("help")]
    public void ExpandsEveryProfileNameWithoutLookingItUp(string profile)
    {
        string[][] argSets =
        [
            [],
            ["task", "words"],
            ["--help"],
            ["-h"],
            ["web"],
            ["--patch", "a.yml", "--patch", "b.yml"],
            ["--from-default-profile", "web", "--help"],
            ["--dump-config"],
            ["--dump-default-config"],
            ["--dump-config-schema"],
            ["--patch", "a.yml", "--resume", "id", "--patch", "late.yml"],
            ["--", "--help"],
            ["--", "--", "task"],
            ["plugin"],
            ["--", "plugin"],
        ];

        foreach (var args in argSets)
        {
            var shorthand = DshArgs.Parse([profile, .. args], Version);
            var explicitForm = DshArgs.Parse(["--profile", profile, .. args], Version);

            AssertSameInvocation(explicitForm, shorthand);
        }
    }

    // ── ④ plugin 首 token：本仓显式失败，不静默退化 ─────────────────────────
    // 上游 `reserves leading plugin for management`；本仓 replace 那三条为下面这一条。

    [Fact]
    public void ALeadingPluginTokenFailsLoud()
    {
        // ⚠️ 上游在这里进 pnpm 转发模式。本仓没有 pnpm 载体（N032），
        //    所以**必须**抛而不是退化成"启动一个叫 plugin 的 profile"——
        //    静默退化会让 `dsh plugin --profile tui add x` 变成一次莫名其妙的 profile 启动。
        var failure = Assert.Throws<NotSupportedException>(
            () => DshArgs.Parse(["plugin", "--profile", "tui", "add", "x"], Version));

        Assert.Contains("plugin", failure.Message, StringComparison.Ordinal);
        Assert.Contains("N032", failure.Message, StringComparison.Ordinal);

        // 正对照：**不是**首 token 的 `plugin` 只是一个普通位置参数。
        AssertProfile(Parse("--profile", "plugin"), "plugin", [], []);
        AssertProfile(Parse("--profile", "x", "plugin", "add", "y"), "x", [], ["plugin", "add", "y"]);
        AssertProfile(Parse("headless", "web"), "headless", [], ["web"]);

        // 这两条与 plugin 无关，属上游同一用例，保留。
        Assert.Equal(DshArgs.ExitUsage, Exit("--patch", "a.yml", "tui").Code);
        Assert.Equal(DshArgs.ExitUsage, Exit("--", "tui").Code);
    }

    // ── ⑤ 拒绝非法简写 ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("desktop")]
    [InlineData("Desktop")]
    [InlineData("DESKTOP")]
    [InlineData("custom", "--patch=")]
    [InlineData("custom", "--from-default-profile=")]
    [InlineData("custom", "--dump-config", "--dump-default-config")]
    [InlineData("custom", "--dump-default-config", "--patch", "a.yml")]
    [InlineData("custom", "--dump-config", "task")]
    public void RejectsInvalidShorthand(params string[] argv) =>
        Assert.Equal(DshArgs.ExitUsage, Exit(argv).Code);

    // ── ⑥ 版本 ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("-V")]
    [InlineData("--version")]
    public void PrintsTheLauncherVersionForShorthand(string flag)
    {
        var result = Exit("custom", flag);
        Assert.Equal(DshArgs.ExitSuccess, result.Code);
        Assert.Contains(Version, result.Output, StringComparison.Ordinal);

        // ⚠️ 越过边界之后它归应用。
        AssertProfile(Parse("custom", "task", flag), "custom", [], ["task", flag]);
    }

    // ── ⑦ 重复选择 profile ──────────────────────────────────────────────────

    [Theory]
    [InlineData("web", "--profile", "tui")]
    [InlineData("--profile", "web", "--profile", "tui")]
    [InlineData("--profile=web", "--profile=web")]
    public void RejectsRepeatedProfileSelection(params string[] argv)
    {
        var result = Exit(argv);
        Assert.Equal(DshArgs.ExitUsage, result.Code);
        Assert.Contains("select a profile only once", result.Error, StringComparison.Ordinal);
    }

    // ── ⑧ 晚到的 profile 选项归应用 ─────────────────────────────────────────

    [Fact]
    public void ForwardsLateProfileOptionsToTheApplication() =>
        AssertProfile(Parse("web", "task", "--profile", "tui"), "web", [], ["task", "--profile", "tui"]);

    // ── ⑨ Desktop 保留档（启动与三条检查路径） ───────────────────────────────
    // 上游 `keeps Desktop boot and inspection reserved in its installed CLI: %j`
    // ⚠️ 上游这一条传 `manageDesktopProfile: true`；本仓那一档只影响 plugin（未落），
    //    所以 boot/dump 路径上它**仍然被拒** —— 这正是本仓要钉的后果。

    [Theory]
    [InlineData("desktop")]
    [InlineData("--profile", "Desktop")]
    [InlineData("desktop", "--dump-config")]
    [InlineData("DESKTOP", "--dump-default-config")]
    [InlineData("desktop", "--dump-config-schema")]
    public void KeepsDesktopBootAndInspectionReserved(params string[] argv)
    {
        var result = Exit(argv);
        Assert.Equal(DshArgs.ExitUsage, result.Code);
        Assert.Contains("desktop", result.Error, StringComparison.Ordinal);
    }

    // ── ⑩ 两条 dump 路由 ────────────────────────────────────────────────────

    [Fact]
    public void RoutesProfileAndWebConfigDumps()
    {
        AssertDump(Parse("--profile", "web", "--dump-config"), "web", false, []);
        AssertDump(Parse("--profile", "web", "--dump-default-config"), "web", true, []);

        AssertDump(
            Parse("--profile", "rescue", "--from-default-profile", "web", "--dump-config"),
            "rescue", false, [], fromDefaultProfile: "web");

        AssertDump(Parse("--profile", "tui", "--dump-config", "--patch", "x.yml"), "tui", false, ["x.yml"]);
        AssertDump(Parse("web", "--dump-config"), "web", false, []);
        AssertDump(Parse("web", "--dump-default-config"), "web", true, []);
    }

    // ── ⑪ schema dump 路由（含有序覆盖层） ───────────────────────────────────

    [Fact]
    public void RoutesSchemaDumpsWithOrderedOverlaysAndExplicitInitialization()
    {
        AssertSchema(Parse("--profile", "web", "--dump-config-schema"), "web", []);

        AssertSchema(
            Parse("rescue", "--from-default-profile", "web", "--patch", "first.yml",
                "--dump-config-schema", "--patch", "second.json"),
            "rescue", ["first.yml", "second.json"], fromDefaultProfile: "web");

        // ⚠️ 边界先赢：`--port 8080` 让整条命令回到 profile 启动，schema 旗标归应用。
        AssertProfile(
            Parse("web", "--port", "8080", "--dump-config-schema"),
            "web", [], ["--port", "8080", "--dump-config-schema"]);
    }

    // ── ⑫ 三个 dump 旗标互斥 ────────────────────────────────────────────────

    [Theory]
    [InlineData("--dump-config", "--dump-default-config")]
    [InlineData("--dump-config", "--dump-config-schema")]
    [InlineData("--dump-default-config", "--dump-config-schema")]
    [InlineData("--dump-config", "--dump-default-config", "--dump-config-schema")]
    public void RejectsCompetingDumpFlags(params string[] flags)
    {
        Assert.Equal(DshArgs.ExitUsage, Exit(["web", .. flags]).Code);

        // ⚠️ 顺序反过来的第二档：互斥判定不能只看第一个遇到的旗标。
        var reversed = flags.Reverse().ToArray();
        Assert.Equal(DshArgs.ExitUsage, Exit(["--profile", "web", .. reversed]).Code);
    }

    // ── ⑬ 非法 schema dump 输入 ─────────────────────────────────────────────

    [Theory]
    [InlineData("--dump-config-schema")]
    [InlineData("desktop", "--dump-config-schema")]
    [InlineData("--profile", "Desktop", "--dump-config-schema")]
    [InlineData("web", "--dump-config-schema", "task")]
    [InlineData("web", "--dump-config-schema", "--port", "8080")]
    [InlineData("web", "--dump-config-schema", "--help")]
    [InlineData("web", "--dump-config-schema", "--", "--patch", "late.yml")]
    [InlineData("web", "--dump-config-schema", "--patch=")]
    [InlineData("rescue", "--dump-config-schema", "--from-default-profile=")]
    public void RejectsInvalidSchemaDumpInputs(params string[] argv) =>
        Assert.Equal(DshArgs.ExitUsage, Exit(argv).Code);

    // ── ⑭ 缺 profile、已移除的旗标、自相矛盾的输入 ──────────────────────────

    [Theory]
    [InlineData]
    [InlineData("--config", "c.yml")]
    [InlineData("-p", "task")]
    [InlineData("--profile", "")]
    [InlineData("--profile", "x", "--from-default-profile=")]
    [InlineData("--profile", "x", "--from-default-profile")]
    [InlineData("--profile", "x", "--patch=")]
    [InlineData("--dump-config")]
    [InlineData("--profile", "x", "--dump-config", "--dump-default-config")]
    [InlineData("--profile", "x", "--dump-default-config", "--patch", "p.yml")]
    [InlineData("--profile", "x", "--dump-config", "task")]
    [InlineData("--bogus")]
    [InlineData("web", "--dump-config", "--dump-default-config")]
    [InlineData("web", "--dump-default-config", "--patch", "w.yml")]
    [InlineData("web", "--patch=")]
    [InlineData("web", "--dump-config", "--port", "8080")]
    [InlineData("--profile", "web", "--dump-config", "-h")]
    public void RejectsMissingProfileRemovedFlagsAndContradictoryInputs(params string[] argv) =>
        Assert.Equal(DshArgs.ExitUsage, Exit(argv).Code);

    // ── ⑮ 没有应用可交给它时，launcher 打自己的帮助 ──────────────────────────

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public void KeepsItsOwnHelpForAnInvocationWithNoAppToHandItTo(string flag)
    {
        var result = Exit(flag);
        Assert.Equal(DshArgs.ExitSuccess, result.Code);

        // ⚠️ 上游这一档的另一半判据：帮助里**不能**出现 `help [command]`
        //    —— 那是 commander 自己的 help 子命令，上游用 `.helpCommand(false)` 关掉了。
        //    本仓自写文本，天然没有；这条断言留着是为了"将来顺手加回去"能被抓住。
        Assert.DoesNotContain("help [command]", result.Output, StringComparison.Ordinal);

        AssertProfile(Parse("--profile", "web", flag), "web", [], [flag]);
    }

    [Fact]
    public void PrintsTheVersionForABareVersionFlag() =>
        Assert.Equal(DshArgs.ExitSuccess, Exit("--version").Code);
}
