namespace Dsh.Desktop.Host.Tests;

using Dsh.TestSupport.Fixtures;

/// <summary>
/// 启动装配与状态（`C396` / P2.1）：把命令行翻成一次启动，把结果翻成一支可显示的状态。
/// </summary>
/// <remarks>
/// <para>
/// <b>这两件事都不该由界面来判。</b> "参数给了但被忽略"与"失败被吞掉"在窗口里都表现为
/// 某一段文本不对，而那种症状与"绑定没生效"长得一模一样。判在这里：不起 Avalonia、
/// 不截图、只看值。
/// </para>
/// <para>
/// <b>参数解析两种写法都要认</b>（`--workspace v` 与 `--workspace=v`）：桌面是同一个进程，
/// 用户很可能直接把 CLI 上在用的写法搬过来，而静默忽略一个参数的表现是"工作区不对"，
/// 排查方向会指向 fs 而不是命令行。
/// </para>
/// </remarks>
public sealed class DesktopBootTests
{
    [Fact]
    public void T2373BothArgumentFormsAreAcceptedAndOmittedOnesFallBack()
    {
        using var fixture = FileSystemFixture.Create("dsh-boot");
        var config = fixture.PathOf("config.json");

        // 空格分隔。
        Assert.Equal(fixture.Root, DesktopBoot.WorkspaceOf([DesktopBoot.WorkspaceArgument, fixture.Root]));

        // 等号形式。
        Assert.Equal(
            fixture.Root,
            DesktopBoot.WorkspaceOf([DesktopBoot.WorkspaceArgument + "=" + fixture.Root]));

        // 没给 ⇒ 当前目录（不是空串，也不是抛错）。
        Assert.Equal(Environment.CurrentDirectory, DesktopBoot.WorkspaceOf([]));

        // 配置的两支同理；默认落在本机应用数据目录下，**不是**当前目录。
        Assert.Equal(config, DesktopBoot.ConfigOf([DesktopBoot.ConfigArgument, config]));
        Assert.Equal(config, DesktopBoot.ConfigOf([DesktopBoot.ConfigArgument + "=" + config]));
        Assert.EndsWith(
            Path.Combine("dsh-desktop", "config.json"),
            DesktopBoot.ConfigOf([]),
            StringComparison.Ordinal);
    }

    [Fact]
    public void T2374AFailedBootBecomesAValueNotAnException()
    {
        using var fixture = FileSystemFixture.Create("dsh-boot");

        // 相对工作区是启动**必然**失败的那一支（`DesktopHost` 在 33 行就挡掉）。
        var status = DesktopBoot.Run(
            [DesktopBoot.WorkspaceArgument, "relative/path", DesktopBoot.ConfigArgument, fixture.PathOf("c.json")]);

        // **不抛，而是变成值**：一个"双击没反应"的应用是最难查的形态。
        Assert.True(status.HasError);
        Assert.Equal(string.Empty, status.Workspace);
        Assert.Empty(status.Tools);

        // 原因里带**异常类型名**：`ArgumentException` 与 `IOException` 的排查方向完全不同。
        Assert.Contains(nameof(ArgumentException), status.Error!, StringComparison.Ordinal);
        Assert.Contains("absolute", status.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public void T2375TheBootCheckWritesTheRealToolTableAndExitsNonZeroOnFailure()
    {
        using var fixture = FileSystemFixture.Create("dsh-boot");
        var ok = fixture.PathOf("ok.txt");

        var code = DesktopBoot.Check(
            [DesktopBoot.WorkspaceArgument, fixture.Root, DesktopBoot.ConfigArgument, fixture.PathOf("config.json")],
            ok);

        Assert.Equal(0, code);
        var lines = File.ReadAllLines(ok);

        // 三行：结论、工作区、工具表。**工具表是核心注册的那一份**，不是宿主自己编的。
        Assert.Equal("ok", lines[0]);
        Assert.Equal($"workspace {fixture.Root}", lines[1]);
        Assert.Equal("tools edit read working_directory write", lines[2]);
        Assert.Equal(3, lines.Length);

        // 失败那一支：退出码非零 ＋ 文件里第一行是 `error`（CI 直接 grep 这一行）。
        var bad = fixture.PathOf("bad.txt");
        var failed = DesktopBoot.Check(
            [DesktopBoot.WorkspaceArgument, "relative/path", DesktopBoot.ConfigArgument, fixture.PathOf("c.json")],
            bad);

        Assert.Equal(1, failed);
        Assert.StartsWith("error ", File.ReadAllText(bad), StringComparison.Ordinal);
    }

    [Fact]
    public void T2376TheFailedBranchCarriesNoResidueOfTheSuccessfulOne()
    {
        // 失败态的三个字段是一起空的——界面按支渲染的前提。
        // 只把 `Error` 写进去而留着工作区，会画出"启动成功但路径是空的"那种残影。
        var status = DesktopStatus.Failed("boom");

        Assert.True(status.HasError);
        Assert.Equal("boom", status.Error);
        Assert.Equal(string.Empty, status.Workspace);
        Assert.Empty(status.Tools);

        // 正对照：成功那一支 `HasError` 必须是假（否则界面永远走失败分支）。
        var ok = new DesktopStatus("/tmp/ws", ["read"], Error: null);
        Assert.False(ok.HasError);
    }

    [Fact]
    public async Task T2392TheToolCheckReallyRunsReadWriteAndEdit()
    {
        using var fixture = FileSystemFixture.Create("dsh-tool-check");
        var output = fixture.PathOf("tool-check.txt");

        var code = DesktopBoot.ToolCheck(
            [DesktopBoot.WorkspaceArgument, fixture.Root,
             DesktopBoot.ConfigArgument, fixture.PathOf("config.json")],
            output);

        Assert.Equal(0, code);
        var text = await File.ReadAllTextAsync(output);
        Assert.Contains("ok", text, StringComparison.Ordinal);
        foreach (var tool in new[] { "read", "write", "edit" })
        {
            Assert.Contains($"{tool} ToolResultView", text, StringComparison.Ordinal);
        }

        // 自检不能在工作区里留垃圾：否则每跑一次 CI 都会攒出一堆点文件。
        Assert.Empty(Directory.GetFiles(fixture.Root, ".dsh-tool-check-*"));
    }
}
