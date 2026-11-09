namespace Dsh.Agent.Maf.Tests;

using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Agents.AI;

/// <summary>
/// B3.5 开工片（§324）：基线唯一、引用唯一、骨架不许静默成功。
/// </summary>
/// <remarks>
/// <b>三条都是绝对断言，且都配了「扫到东西」的正对照</b>：
/// T1 断言 CPM 里恰好一处 MAF 声明；T2 先断言扫到的 csproj 数 &gt; 0 再判引用者唯一
/// （空扫描会假绿）；T3 用 Name/Description 与 AIAgent 类型身份作正对照，
/// 证明「抛」发生在真外壳上，不是某个替身。
/// </remarks>
public sealed class MafBaselineTests
{
    [Fact]
    public void TheCentralPackageManifestPinsExactlyOneMafVersion()
    {
        var cpm = File.ReadAllText(Path.Join(RepoRoot(), "Directory.Packages.props"));

        var declarations = Regex.Matches(
            cpm,
            @"<PackageVersion\s+Include=""Microsoft\.Agents\.AI""\s+Version=""(?<version>[^""]+)""\s*/>");
        var single = Assert.Single(declarations);
        Assert.Equal("1.28.0", single.Groups["version"].Value);

        // 没有第二处把版本号写进项目里（N007：不用 VersionOverride、不写浮动版本）。
        Assert.DoesNotMatch(@"<PackageReference[^>]*Microsoft\.Agents\.AI[^>]*Version",
            File.ReadAllText(Path.Join(RepoRoot(), "src", "Dsh.Agent.Maf", "Dsh.Agent.Maf.csproj")));
    }

    [Fact]
    public void OnlyTheMafShellReferencesTheMafPackage()
    {
        var root = RepoRoot();
        var projects = Directory.GetFiles(
            Path.Join(root, "src"), "*.csproj", SearchOption.AllDirectories);

        // 防假绿：扫描本身必须真的扫到东西（架构规则的硬要求）。
        Assert.True(projects.Length > 0, "the src/ scan must find projects");

        // 解析 XML 而不是子串匹配：注释里「提到」MAF 不算引用（T007 的纪律）。
        var referencing = projects
            .Where(path => XDocument.Load(path)
                .Descendants("PackageReference")
                .Any(element => (string?)element.Attribute("Include") == "Microsoft.Agents.AI"))
            .Select(Path.GetFileName)
            .ToArray();

        Assert.Equal(new[] { "Dsh.Agent.Maf.csproj" }, referencing);
    }

    [Fact]
    public async Task TheUnwiredCoreMembersRejectInsteadOfSilentlySucceeding()
    {
        var agent = new DshAgent();

        // 正对照：真外壳的身份来自 MAF 1.28.0，不是替身。
        Assert.IsAssignableFrom<AIAgent>(agent);
        Assert.Equal("1.28.0.0", typeof(AIAgent).Assembly.GetName().Version?.ToString());
        Assert.Equal(DshAgent.AgentName, agent.Name);
        Assert.False(string.IsNullOrWhiteSpace(agent.Description));

        // 三个公开入口各自走一个未接线的 *Core 成员，都必须抛具名拒绝。
        var create = await Assert.ThrowsAsync<NotSupportedException>(
            async () => { await agent.CreateSessionAsync(); });
        Assert.Contains("DshAgent.CreateSessionCoreAsync", create.Message);

        var run = await Assert.ThrowsAsync<NotSupportedException>(
            async () => { await agent.RunAsync("probe"); });
        Assert.Contains("DshAgent.RunCoreAsync", run.Message);

        var stream = await Assert.ThrowsAsync<NotSupportedException>(
            async () =>
            {
                await foreach (var _ in agent.RunStreamingAsync("probe"))
                {
                    // 不会到这里：拒绝必须先于任何 update。
                }
            });
        Assert.Contains("DshAgent.RunCoreStreamingAsync", stream.Message);
    }

    /// <summary>从 exe 所在目录往上找 `Dsh.slnx`（cwd 由报数器钉在仓库根，但不依赖它）。</summary>
    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Join(directory.FullName, "Dsh.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("repository root (Dsh.slnx) not found");
    }
}
