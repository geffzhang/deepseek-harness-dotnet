namespace Dsh.Architecture.Tests;

using System.Xml.Linq;

/// <summary>
/// `C396`：**核心零 UI 依赖**——桌面宿主是叶子，谁都不许引它，也不许引它用的那套 UI 栈。
/// </summary>
/// <remarks>
/// <para>
/// <b>这条规则不需要 UI 工程存在就能生效，所以它在 P0 就落。</b> 反向边一旦长出来，
/// 症状不是编译错，而是"核心为了迁就界面改了行为"——那时再拆，代价是把已经耦合的那部分重写。
/// </para>
/// <para>
/// <b>三件事各喂一份合成 XML</b>（`ProjectReference`／`PackageReference`／`Directory.Packages.props`），
/// 因为全仓今天恰好是干净的——**干净证不了规则会不会红**。这与 `ReferenceIndependenceTests`
/// 的处理同一条：只跑全仓扫描的护栏，会在第一次改名后变成绿灯装饰。
/// </para>
/// </remarks>
public sealed class UiIndependenceTests
{
    /// <summary>桌面宿主自己的工程目录（唯一允许引用 UI 栈的地方）。</summary>
    private const string DesktopProject = "Dsh.Desktop";

    private static readonly string[] ForbiddenPrefixes = ["Avalonia", "TKCode.Arc", "Dsh.Desktop"];

    [Fact]
    public void TheCoreReferencesNoUiStackAndNoDesktopHost()
    {
        var surface = DshRepository.ReferenceSurface();
        Assert.True(surface.Count >= 40, $"引用面只扫到 {surface.Count} 个文件 —— 护栏看不见东西。");

        // 桌面工程自己必须在扫描面里：否则"允许它引用"这件事没被验证过，
        // 规则可能严到连它自己也红（那样规则一上线就会被关掉）。
        var desktop = Path.Combine(DshRepository.Root, "src", DesktopProject, DesktopProject + ".csproj");
        Assert.Contains(desktop, surface);
        Assert.Empty(Violations(desktop, File.ReadAllText(desktop)));

        var violations = surface
            .Where(path => !string.Equals(path, desktop, StringComparison.OrdinalIgnoreCase))
            .SelectMany(path => Violations(path, File.ReadAllText(path)))
            .ToArray();

        Assert.True(
            violations.Length == 0,
            "核心引用了 UI 栈或桌面宿主（`C396`：桌面是叶子，反向边即停工）：\n" + string.Join('\n', violations));
    }

    [Fact]
    public void TheRuleDetectsBothReferenceKindsAndTheCentralPin()
    {
        // ① ProjectReference 指向桌面工程。
        Assert.NotEmpty(Violations(
            Path.Combine(DshRepository.Root, "src", "Dsh.Cli", "Dsh.Cli.csproj"),
            """<Project><ItemGroup><ProjectReference Include="..\Dsh.Desktop\Dsh.Desktop.csproj" /></ItemGroup></Project>"""));

        // ② PackageReference 直接引 Avalonia（绕过桌面工程）。
        Assert.NotEmpty(Violations(
            Path.Combine(DshRepository.Root, "src", "Dsh.Tools", "Dsh.Tools.csproj"),
            """<Project><ItemGroup><PackageReference Include="Avalonia" /></ItemGroup></Project>"""));

        // ③ **别处的** `PackageVersion` 也算违规：集中管理的仓里，把 Avalonia 的版本写进某个工程的
        //    `Directory.Build.props`，等于绕过根 CPM 给它开了一个后门（版本单点被破坏）。
        Assert.NotEmpty(Violations(
            Path.Combine(DshRepository.Root, "src", "Dsh.Tools", "Directory.Build.props"),
            """<Project><ItemGroup><PackageVersion Include="TKCode.Arc" Version="1.3.2" /></ItemGroup></Project>"""));

        // 正对照：**根 `Directory.Packages.props` 是这三个包唯一合法的地方**（规则①版本单点）。
        Assert.Empty(Violations(
            Path.Combine(DshRepository.Root, "Directory.Packages.props"),
            """<Project><ItemGroup><PackageVersion Include="TKCode.Arc" Version="1.3.2" /></ItemGroup></Project>"""));

        // 正对照：桌面工程里同样三行都不算违规（否则规则不可用）。
        Assert.Empty(Violations(
            Path.Combine(DshRepository.Root, "src", DesktopProject, DesktopProject + ".csproj"),
            """<Project><ItemGroup><PackageReference Include="Avalonia" /></ItemGroup></Project>"""));
    }

    /// <summary>扫一份工程/属性文件里对 UI 栈的引用。</summary>
    /// <param name="path">文件路径（用于判定是否在桌面工程里）。</param>
    /// <param name="text">文件内容。</param>
    /// <returns>违规描述；没有则为空。</returns>
    /// <remarks>
    /// <b>用 XML 解析而不是子串匹配。</b> 子串匹配会把注释里提到的 `Avalonia` 当引用
    /// （本仓的注释里到处是包名），规则一上线就全红，然后被人关掉——`ReferenceIndependenceTests`
    /// 开头那一段踩的就是这个坑。
    /// </remarks>
    private static IReadOnlyList<string> Violations(string path, string text)
    {
        var normalized = path.Replace('\\', '/');
        var inDesktop = normalized.Contains("/src/Dsh.Desktop/", StringComparison.OrdinalIgnoreCase);
        var isRootCpm = string.Equals(
            path,
            Path.Combine(DshRepository.Root, "Directory.Packages.props"),
            StringComparison.OrdinalIgnoreCase);

        var violations = new List<string>();
        foreach (var element in XDocument.Parse(text).Descendants())
        {
            var local = element.Name.LocalName;
            if (local is not ("ProjectReference" or "PackageReference" or "PackageVersion"))
            {
                continue;
            }

            if ((string?)element.Attribute("Include") is not { } reference)
            {
                continue;
            }

            // 两处合法位置，语义不同：
            //   · 根 CPM 是 `PackageVersion` 唯一该在的地方（版本单点）；别处出现即"绕过单点"。
            //   · 桌面工程是引用它们的唯一该在的地方；别处出现即反向边。
            var allowed = local == "PackageVersion" ? isRootCpm : inDesktop;
            if (allowed)
            {
                continue;
            }

            // ⚠️ **只有工程引用才去扩展名**：包 id 里的点不是扩展名（`TKCode.Arc` 会被
            //    `GetFileNameWithoutExtension` 切成 `TKCode`，于是这条规则对 Arc 永远不中）。
            var name = local == "ProjectReference"
                ? Path.GetFileNameWithoutExtension(reference)
                : reference;
            if (ForbiddenPrefixes.Any(prefix =>
                    name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || name.Equals(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                violations.Add($"{path}: <{local} Include=\"{reference}\" />");
            }
        }

        return violations;
    }
}
