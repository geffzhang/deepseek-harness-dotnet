namespace Dsh.Boot.Host.Tests;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Infra.Fakes;
using Dsh.Loader;

/// <summary>四个判据文件共用的夹具。</summary>
/// <remarks>
/// <b>路径必须是绝对且归一过的。</b> 假文件系统按字符串存键，而 <c>RootInclude.BaseUrl</c>
/// 会走 <c>Path.GetFullPath</c>：一边写 <c>"/cfg/cordis.yml"</c>、另一边被补成
/// <c>E:\cfg\cordis.yml</c>，症状是"文件明明写了却说找不到"（同 <c>RootIncludeTests</c> 的注释）。
/// </remarks>
internal static class BootFixtures
{
    /// <summary>诊断前缀（上游夹具的 <c>NAME</c>）。</summary>
    internal const string Bin = "dsh";

    /// <summary>配置目录（绝对、归一）。</summary>
    internal static string Dir { get; } = Path.GetFullPath("/cfg");

    /// <summary>配置文件路径。</summary>
    internal static string ConfigPath { get; } = Path.Combine(Dir, "cordis.yml");

    /// <summary>造一份启动参数。</summary>
    /// <param name="plugins">插件表；为空表示空表。</param>
    /// <param name="files">文件系统；为空表示空盘。</param>
    /// <param name="prepare">宿主准备回调。</param>
    /// <param name="warn">告警去处；默认吞掉（不污染测试输出）。</param>
    internal static BootOptions Options(
        PluginTable? plugins = null,
        IFileSystem? files = null,
        Func<Context, Task>? prepare = null,
        Action<string>? warn = null) => new()
        {
            BinName = Bin,
            AbsoluteConfigPath = ConfigPath,
            Plugins = plugins ?? new PluginTable(),
            Files = files ?? new InMemoryFileSystem(),
            Clock = new FakeClock(),
            Prepare = prepare,
            Warn = warn ?? (_ => { }),
        };

    /// <summary>造一份写着给定内容的配置文件。</summary>
    /// <param name="content">文件内容。</param>
    internal static async Task<InMemoryFileSystem> FilesWith(string content)
    {
        var files = new InMemoryFileSystem();
        await files.WriteAllTextAsync(ConfigPath, content);
        return files;
    }

    /// <summary>把若干行拼成一份配置。</summary>
    /// <param name="rows">行。</param>
    internal static string Yaml(params string[] rows) => string.Join('\n', rows) + "\n";

    /// <summary>一张只有 <c>noop</c> 的表（什么都不做）。</summary>
    internal static PluginTable NoopTable() =>
        new PluginTable().Register("noop", static (_, _) => Effect.None.Instance);
}
