namespace Dsh.Desktop.Host.Tests;

using Dsh.Fs;
using Dsh.TestSupport.Fixtures;
using Dsh.Tools;

/// <summary>
/// 桌面宿主的启动装配（`C396` / P2.0）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一片只钉一件事：宿主能把核心装起来，并读到核心里的**真实数据**。</b>
/// "启动没抛异常"不算通过——一个装上了但 `tools` 空着的宿主，界面会一片空白，
/// 而现象与"工具还没实现"一模一样。
/// </para>
/// <para>
/// <b>不用 Avalonia</b>：装配是纯核心侧的事（装配层不引 UI），所以这些判据是普通 xunit，
/// 不需要 `Avalonia.Headless`。UI 层的判据等 P2.1 有真界面了再走 `[AvaloniaFact]`。
/// </para>
/// </remarks>
public sealed class DesktopHostTests
{
    [Fact]
    public async Task T2368BootingRegistersTheFileToolsAndTheBackend()
    {
        using var fixture = FileSystemFixture.Create("dsh-desktop");
        var config = fixture.PathOf("config.json");

        var result = await DesktopHost.StartAsync(fixture.Root, config);

        // ⚠️ **这一条是 `C397` 的判据。** 只断言"启动没抛异常"会让"装上了但一个工具都看不见"
        //    的宿主通过——而那个症状与"工具还没实现"一模一样，界面同样是白的。
        //
        //    数量对、名字也要对：三个别名或三条重复同样能让 `Count == 3` 成立，
        //    而模型拿到的会是一份用不了的工具表（§四自问"是相等还是正确"）。
        Assert.Equal(4, result.ToolCount);
        Assert.Equal(["edit", "read", "working_directory", "write"], result.Tools.ToArray());
        Assert.Equal(fixture.Root, result.Workspace);

        // 名字不是宿主自己编的：它必须与 `tools` 服务里那一份**逐位一致**。
        var tools = result.Context.Get<ToolRuntime>(ToolRuntime.ServiceName)
            ?? throw new InvalidOperationException("tools is not mounted");
        var live = tools.Schemas().Select(schema => schema.Name).OrderBy(name => name, StringComparer.Ordinal);
        Assert.Equal(live.ToArray(), result.Tools.ToArray());

        // 后端也真的挂上了：`fs` 服务在场，且能把一个相对路径解析成绝对路径。
        var fs = result.Context.Get<FileSystem>(FileSystem.ServiceName)
            ?? throw new InvalidOperationException("fs is not mounted");
        var target = await fs.ResolveAsync("a.txt");
        Assert.True(Path.IsPathFullyQualified(target.TargetKey.Value), target.TargetKey.Value);
    }

    [Fact]
    public async Task T2369BootWritesTheConfigWhenItIsMissing()
    {
        using var fixture = FileSystemFixture.Create("dsh-desktop");
        var config = fixture.PathOf("nested/config.json");

        Assert.False(File.Exists(config));
        _ = await DesktopHost.StartAsync(fixture.Root, config);

        // 宿主自己补齐配置——否则第一次启动就会因为"文件不存在"失败，
        // 而那个失败发生在用户还没做任何事之前。
        Assert.True(File.Exists(config));
    }

    [Fact]
    public async Task T2370ARelativeWorkspaceIsRejected()
    {
        using var fixture = FileSystemFixture.Create("dsh-desktop");

        var error = await Assert.ThrowsAsync<ArgumentException>(
            () => DesktopHost.StartAsync("relative/path", fixture.PathOf("config.json")));
        Assert.Contains("absolute", error.Message, StringComparison.Ordinal);
    }
}
