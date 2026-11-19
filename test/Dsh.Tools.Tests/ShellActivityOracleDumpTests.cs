namespace Dsh.Tools.Tests;

using System.Text.Json;

/// <summary>
/// §492 的**独立 oracle 校对**（只在显式开启时跑，不占报数）。
/// </summary>
/// <remarks>
/// <b>为什么需要它。</b> `TheBashStartupScriptIsVerbatim` 的期望值是我从上游源码抄的——
/// 抄错的话「实现与期望一起错」，判据照样绿。这条把本仓实现生成的脚本<b>倒出来</b>，
/// 交给外部（Node 直接执行上游 `prepareShellActivity`）比对。
/// 只在环境变量 <c>DSH_ORACLE_DUMP=1</c> 时跑，所以平时不占报数、也不进基线。
/// </remarks>
public sealed class ShellActivityOracleDumpTests
{
    /// <summary>把三份产物倒到一个 JSON 文件里供外部比对。</summary>
    [Fact]
    public void DumpForExternalOracleComparison()
    {
        var destination = Environment.GetEnvironmentVariable("DSH_ORACLE_DUMP");
        if (string.IsNullOrEmpty(destination))
        {
            Assert.Skip("只在 DSH_ORACLE_DUMP 指向一个路径时导出（不占报数）");
        }

        const string Directory = "/tmp/dsh-shell-ORACLE";
        var payload = new
        {
            bash = ShellActivityIntegration.BashRcLines(Directory),
            bashJoined = ShellActivityIntegration.RenderScript(ShellActivityIntegration.BashRcLines(Directory)),
            zshUnset = ShellActivityIntegration.ZshEnvLines(Directory, null),
            zshSet = ShellActivityIntegration.ZshEnvLines(Directory, "/shell config/user's $settings"),
            bashArgv = ShellActivityIntegration.BashLaunchArgv("/bin/bash", Directory),
            quoteSimple = ShellActivityIntegration.Quote("/tmp/x/state"),
            quoteApostrophe = ShellActivityIntegration.Quote("/shell config/user's $settings"),
        };

        File.WriteAllText(destination, JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }));
    }
}
