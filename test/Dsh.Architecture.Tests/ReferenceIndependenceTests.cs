namespace Dsh.Architecture.Tests;

/// <summary>`T007`：六个参考项目是读本，不是依赖（`04-layers-and-seams.md` 自查第 4 条）。</summary>
/// <remarks>
/// <para>
/// <b>这条规则最容易被两件相反的事弄坏，所以两边各有一组判据。</b>
/// </para>
/// <list type="number">
/// <item><description>
/// <b>太松</b>（子串匹配）⇒ <c>Dsh.Cordis</c> / <c>Dsh.Cordis.Tests</c> 被误判成 <c>Cordis.</c>，
/// 规则上线即全红，然后被人关掉。
/// </description></item>
/// <item><description>
/// <b>太紧</b>（只看包名不看路径）⇒ 一条 <c>ProjectReference</c> 指向
/// <c>..\..\..\openclaw.net\src\OpenClaw.Core\OpenClaw.Core.csproj</c> 时"永远不中"，
/// 而"永远不中"看起来和"没有违规"一模一样。
/// </description></item>
/// </list>
/// <para>
/// 所以合成输入的判据不是可选的：全仓扫描今天恰好是干净的，**它证不了规则会不会红**。
/// 每条禁令、每种元素形状各喂一份合成 XML，才是"这条规则真的在判"的证据。
/// </para>
/// </remarks>
public sealed class ReferenceIndependenceTests
{
    private static string Csproj(string element, string attribute, string value) =>
        $"""
         <Project Sdk="Microsoft.NET.Sdk">
           <ItemGroup>
             <{element} {attribute}="{value}" />
           </ItemGroup>
         </Project>
         """;

    private static string Csproj(string element, string value) => Csproj(element, "Include", value);

    /// <summary>真扫一遍全仓：一处违规都没有，而且**确实扫到了东西**。</summary>
    [Fact]
    public void TheRepositoryReferencesNoneOfTheSixReferenceProjects()
    {
        var surface = DshRepository.ReferenceSurface();

        // 先钉"扫描面不是空的"。没有这一句，规则会在第一次重命名后变成绿灯装饰。
        Assert.True(surface.Count >= 40, $"引用面只扫到 {surface.Count} 个文件 —— 护栏看不见东西。");
        Assert.Contains(Path.Combine(DshRepository.Root, "Dsh.slnx"), surface);
        Assert.Contains(Path.Combine(DshRepository.Root, "Directory.Build.props"), surface);
        Assert.Contains(Path.Combine(DshRepository.Root, "Directory.Packages.props"), surface);

        // 每个 src 工程都必须落在扫描面里：漏一个工程等于那一格没人看。
        foreach (var project in DshRepository.SourceAssemblyNames())
        {
            var expected = Path.Combine(DshRepository.Root, "src", project, project + ".csproj");
            Assert.Contains(expected, surface);
        }

        var violations = surface
            .SelectMany(path => IndependenceScanner.Scan(path, File.ReadAllText(path)))
            .ToArray();

        Assert.True(
            violations.Length == 0,
            "参考项目与 C385 的存储依赖禁令都不许变成依赖，但扫到了：" + Environment.NewLine +
            string.Join(Environment.NewLine, violations.Select(static violation => violation.ToString())));
    }

    /// <summary>
    /// C385 例外的边界（§699）：只有开发期 AppHost 引那两支仿真服务包才放行；
    /// 同路径引存储包、或产品路径引同一支仿真包，都必须仍然红。
    /// </summary>
    [Fact]
    public void TheSimulationPackagesAreAllowedOnlyInTheDevAppHost()
    {
        const string dev = "/repo/tools/Dsh.AppHost/Dsh.AppHost.csproj";
        const string product = "/repo/src/Dsh.Something/Dsh.Something.csproj";

        Assert.Empty(IndependenceScanner.Scan(dev, Csproj("PackageReference", "ManagedCode.LlmTestServer.Client")));
        Assert.Empty(IndependenceScanner.Scan(dev, Csproj("PackageReference", "ManagedCode.LlmTestServer.Aspire")));

        var storage = IndependenceScanner.Scan(dev, Csproj("PackageReference", "ManagedCode.Storage.FileSystem"));
        Assert.Collection(storage, violation => Assert.Equal("ManagedCode.", violation.Banned));

        var productSide = IndependenceScanner.Scan(product, Csproj("PackageReference", "ManagedCode.LlmTestServer.Client"));
        Assert.Collection(productSide, violation => Assert.Equal("ManagedCode.", violation.Banned));
    }

    /// <summary>每条禁令各喂一份合成 csproj，九条都要真的报出来。</summary>
    /// <param name="package">包名。</param>
    /// <param name="expected">应当报出的那条禁令。</param>
    [Theory]
    [InlineData("OpenClaw.Core", "OpenClaw.")]
    [InlineData("SharpClaw.Core", "SharpClaw.")]
    [InlineData("Thalos.NET", "Thalos.")]
    [InlineData("AgentHappey.Agents", "AgentHappey.")]
    [InlineData("Cordis.NET.Core", "Cordis.NET.")]
    [InlineData("Cordis.Core", "Cordis.")]
    [InlineData("Microsoft.JavaScript.NodeApi", "Microsoft.JavaScript.NodeApi")]
    [InlineData("NodeApi.DotNetHost", "NodeApi")]
    [InlineData("ManagedCode.Storage.FileSystem", "ManagedCode.")]
    public void EveryBanHasATeethOnPackageReferences(string package, string expected)
    {
        var violations = IndependenceScanner.Scan("synthetic.csproj", Csproj("PackageReference", package));

        var single = Assert.Single(violations);
        Assert.Equal("PackageReference", single.Element);
        Assert.Equal(expected, single.Banned);
    }

    /// <summary>合法的包与合法的本仓工程一个都不许报（否则规则会被关掉）。</summary>
    /// <param name="package">包名。</param>
    [Theory]
    [InlineData("ZstdSharp.Port")]
    [InlineData("YamlDotNet")]
    [InlineData("Microsoft.Agents.AI")]
    [InlineData("Microsoft.Extensions.AI.Abstractions")]
    [InlineData("xunit.v3.extensibility.core")]
    // ⚠️ 含 "ManagedCode." 但**不是前缀**：这条证明 `C385` 的禁令是前缀匹配。
    //    写成子串匹配的话，任何名字里恰好带这几个字的三方包都会被误判，
    //    然后规则被人关掉——与本文件开头那两条"太松/太紧"是同一个病。
    [InlineData("Contoso.ManagedCode.Tools")]
    public void LegalPackagesAreNotReported(string package)
    {
        Assert.Empty(IndependenceScanner.Scan("synthetic.csproj", Csproj("PackageReference", package)));
    }

    /// <summary>
    /// <c>Dsh.Cordis</c> 与 <c>Cordis.</c> 只差一个前缀——**比前缀不比子串**这条判据就在这里。
    /// </summary>
    /// <param name="identity">工程名。</param>
    [Theory]
    [InlineData("Dsh.Cordis")]
    [InlineData("Dsh.Cordis.Tests")]
    [InlineData("MyCordis.Core")]
    [InlineData("Dsh.Boot.AppBoot")]
    public void OursOwnProjectNamesAreNotReported(string identity)
    {
        var xml = Csproj("ProjectReference", "..\\..\\src\\" + identity + "\\" + identity + ".csproj");
        Assert.Empty(IndependenceScanner.Scan("synthetic.csproj", xml));
    }

    /// <summary>路径型引用比的是<b>文件名</b>：整串比前缀永远不中。</summary>
    /// <param name="path">引用路径。</param>
    /// <param name="expected">应当报出的那条禁令。</param>
    [Theory]
    [InlineData("..\\..\\..\\openclaw.net\\src\\OpenClaw.Core\\OpenClaw.Core.csproj", "OpenClaw.")]
    [InlineData("..\\..\\..\\Cordis.NET\\src\\Cordis.NET.Core\\Cordis.NET.Core.csproj", "Cordis.NET.")]
    [InlineData("/home/dev/thalos.net/src/Thalos.Core/Thalos.Core.csproj", "Thalos.")]
    public void PathShapedProjectReferencesAreResolvedToTheirFileName(string path, string expected)
    {
        var violations = IndependenceScanner.Scan("synthetic.csproj", Csproj("ProjectReference", path));

        Assert.Equal(expected, Assert.Single(violations).Banned);
    }

    /// <summary><c>&lt;Using&gt;</c> 也是引用面：它是编译期真编译进去的导入。</summary>
    [Fact]
    public void UsingDirectivesArePartOfTheReferenceSurface()
    {
        var violations = IndependenceScanner.Scan("synthetic.csproj", Csproj("Using", "Cordis.Core"));

        Assert.Equal("Cordis.", Assert.Single(violations).Banned);
    }

    /// <summary>slnx 的 <c>Project/@Path</c> 也算挂进解决方案。</summary>
    [Fact]
    public void SolutionEntriesArePartOfTheReferenceSurface()
    {
        const string solution = """
                                <Solution>
                                  <Folder Name="/src/">
                                    <Project Path="..\\Cordis.NET\\src\\Cordis.NET.Core\\Cordis.NET.Core.csproj" />
                                  </Folder>
                                </Solution>
                                """;

        var violations = IndependenceScanner.Scan("synthetic.slnx", solution);

        Assert.Equal("Project", Assert.Single(violations).Element);
        Assert.Equal("Cordis.NET.", violations[0].Banned);
    }

    /// <summary>
    /// <b>"提及"不是"引用"。</b> 名字出现在 <c>Description</c> 或注释里不算违规——
    /// <c>porting/</c> 下六份参考文档里到处是这些名字，规则要是连提及都判，第一天就全红。
    /// </summary>
    [Fact]
    public void MentionsOutsideAReferenceElementAreNotViolations()
    {
        const string csproj = """
                              <Project Sdk="Microsoft.NET.Sdk">
                                <!-- 借 Thalos.NET 的写法，见 porting/09-reference-thalos.md -->
                                <PropertyGroup>
                                  <Description>仿 OpenClaw.Core 与 Cordis.NET.Core 的分层</Description>
                                  <NoWarn>$(NoWarn);Thalos.Analyzers</NoWarn>
                                </PropertyGroup>
                              </Project>
                              """;

        Assert.Empty(IndependenceScanner.Scan("synthetic.csproj", csproj));
    }
}
