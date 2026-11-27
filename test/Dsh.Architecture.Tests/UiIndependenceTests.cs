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

    /// <summary>UI 栈的包 id 前缀（只有 UI 侧工程可以引）。</summary>
    private static readonly string[] UiStackPrefixes = ["Avalonia", "TKCode.Arc"];

    /// <summary>
    /// 允许引 UI 栈的**工程目录名**（`C396` / `C398`）。
    /// </summary>
    /// <remarks>
    /// <b>显式表，不按名字前缀认。</b> 原因是 §684 的实际教训：装配层 `Dsh.Desktop.Host` 与这条
    /// 规则原本认的前缀 `Dsh.Desktop` 撞了，一个零 UI 依赖的工程一出生就被判成反向边。
    /// 前缀表达的是"叫这个名字的不许引"，而规则想说的是"**只有 UI 侧**可以引"。
    /// <para>
    /// 判定看**文件所在目录名**，与路径形态无关：`src/X/…` 与 `test/X/…` 都算，`X` 在表里即可。
    /// </para>
    /// </remarks>
    private static readonly string[] UiSideProjects = ["Dsh.Desktop", "Dsh.Desktop.Tests"];

    [Fact]
    public void TheCoreReferencesNoUiStackAndNoDesktopHost()
    {
        var surface = DshRepository.ReferenceSurface();
        Assert.True(surface.Count >= 40, $"引用面只扫到 {surface.Count} 个文件 —— 护栏看不见东西。");

        // 桌面工程自己必须在扫描面里：否则"允许它引用"这件事没被验证过，
        // 规则可能严到连它自己也红（那样规则一上线就会被关掉）。
        var desktop = Path.Combine(DshRepository.Root, "src", DesktopProject, DesktopProject + ".csproj");
        Assert.Contains(desktop, surface);

        // UI 侧的判据工程同理：它引着 `Dsh.Desktop`（§686/`C398`），必须被判成"允许"。
        var uiTests = Path.Combine(DshRepository.Root, "test", "Dsh.Desktop.Tests", "Dsh.Desktop.Tests.csproj");
        Assert.Contains(uiTests, surface);

        // **两遍**：先算出"哪些工程自己带 UI"，再判"有没有人引它"。
        // 顺序不能反——第一遍要读的正是第二遍要判的那张表。
        var uiBearing = UiBearingProjects(surface);
        Assert.Contains(DesktopProject, uiBearing);

        Assert.Empty(Violations(desktop, File.ReadAllText(desktop), uiBearing));

        var violations = surface
            .Where(path => !IsUiSide(path))
            .SelectMany(path => Violations(path, File.ReadAllText(path), uiBearing))
            .ToArray();

        Assert.True(
            violations.Length == 0,
            "核心引用了 UI 栈或带 UI 的工程（`C396`：桌面是叶子，反向边即停工）：\n" + string.Join('\n', violations));
    }

    [Fact]
    public void TheRuleDetectsBothReferenceKindsAndTheCentralPin()
    {
        var uiBearing = UiBearingProjects(DshRepository.ReferenceSurface());

        // ① ProjectReference 指向桌面工程（它自己引 Avalonia ⇒ 带 UI）。
        Assert.NotEmpty(Violations(
            Path.Combine(DshRepository.Root, "src", "Dsh.Cli", "Dsh.Cli.csproj"),
            """<Project><ItemGroup><ProjectReference Include="..\Dsh.Desktop\Dsh.Desktop.csproj" /></ItemGroup></Project>""",
            uiBearing));

        // ② PackageReference 直接引 Avalonia（绕过桌面工程）。
        Assert.NotEmpty(Violations(
            Path.Combine(DshRepository.Root, "src", "Dsh.Tools", "Dsh.Tools.csproj"),
            """<Project><ItemGroup><PackageReference Include="Avalonia" /></ItemGroup></Project>""",
            uiBearing));

        // ③ **别处的** `PackageVersion` 也算违规：集中管理的仓里，把 Avalonia 的版本写进某个工程的
        //    `Directory.Build.props`，等于绕过根 CPM 给它开了一个后门（版本单点被破坏）。
        Assert.NotEmpty(Violations(
            Path.Combine(DshRepository.Root, "src", "Dsh.Tools", "Directory.Build.props"),
            """<Project><ItemGroup><PackageVersion Include="TKCode.Arc" Version="1.3.2" /></ItemGroup></Project>""",
            uiBearing));

        // ④ **负对照（这一条是 §684 学到的）**：引 `Dsh.Desktop.Host` 不算违规。
        //    它是**零 UI 依赖**的装配层，是桌面壳的下层；按名字前缀认会把它一起判红，
        //    而它恰恰是"核心被正确引用"的一侧。没有这条，规则会被人为了消红而放宽到什么都不查。
        Assert.Empty(Violations(
            Path.Combine(DshRepository.Root, "src", "Dsh.Cli", "Dsh.Cli.csproj"),
            """<Project><ItemGroup><ProjectReference Include="..\Dsh.Desktop.Host\Dsh.Desktop.Host.csproj" /></ItemGroup></Project>""",
            uiBearing));

        // ⑤ 带 UI 的判定是**算出来的**：给一个引着 Avalonia 的假工程，任何工程引它都算违规。
        //    这条防的是"规则退化成只认 `Dsh.Desktop` 这一个名字"。
        var synthetic = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Dsh.Desktop.Shell" };
        Assert.NotEmpty(Violations(
            Path.Combine(DshRepository.Root, "src", "Dsh.Cli", "Dsh.Cli.csproj"),
            """<Project><ItemGroup><ProjectReference Include="..\Dsh.Desktop.Shell\Dsh.Desktop.Shell.csproj" /></ItemGroup></Project>""",
            synthetic));

        // 正对照：**根 `Directory.Packages.props` 是这三个包唯一合法的地方**（规则①版本单点）。
        Assert.Empty(Violations(
            Path.Combine(DshRepository.Root, "Directory.Packages.props"),
            """<Project><ItemGroup><PackageVersion Include="TKCode.Arc" Version="1.3.2" /></ItemGroup></Project>""",
            uiBearing));

        // 正对照：桌面工程里同样三行都不算违规（否则规则不可用）。
        Assert.Empty(Violations(
            Path.Combine(DshRepository.Root, "src", DesktopProject, DesktopProject + ".csproj"),
            """<Project><ItemGroup><PackageReference Include="Avalonia" /></ItemGroup></Project>""",
            uiBearing));

        // ⑥ **UI 侧的判据工程也合法**（§686/`C398`）：`test/Dsh.Desktop.Tests` 既引 Avalonia 的
        //    headless 包、又引 `Dsh.Desktop` 本身——它是"测界面"的地方，不是"核心引了界面"。
        //    这条用例防的是把豁免写死成"路径以 src/Dsh.Desktop 开头"的那种写法：
        //    那样这个工程一建就会被判红，而红的原因与它做的事正好相反。
        Assert.Empty(Violations(
            Path.Combine(DshRepository.Root, "test", "Dsh.Desktop.Tests", "Dsh.Desktop.Tests.csproj"),
            """<Project><ItemGroup><PackageReference Include="Avalonia.Headless.XUnit" /><ProjectReference Include="..\..\src\Dsh.Desktop\Dsh.Desktop.csproj" /></ItemGroup></Project>""",
            uiBearing));
    }

    /// <summary>扫一份工程/属性文件里对 UI 栈的引用。</summary>
    /// <param name="path">文件路径（用于判定是否在桌面工程里）。</param>
    /// <param name="text">文件内容。</param>
    /// <param name="uiBearing">"自己带 UI"的工程名集合（由 <see cref="UiBearingProjects"/> 算）。</param>
    /// <returns>违规描述；没有则为空。</returns>
    /// <remarks>
    /// <b>用 XML 解析而不是子串匹配。</b> 子串匹配会把注释里提到的 `Avalonia` 当引用
    /// （本仓的注释里到处是包名），规则一上线就全红，然后被人关掉——`ReferenceIndependenceTests`
    /// 开头那一段踩的就是这个坑。
    /// </remarks>
    private static IReadOnlyList<string> Violations(string path, string text, IReadOnlySet<string> uiBearing)
    {
        var uiSide = IsUiSide(path);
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
            //   · **UI 侧工程**（显式表）是引用它们的唯一该在的地方；别处出现即反向边。
            var allowed = local == "PackageVersion" ? isRootCpm : uiSide;
            if (allowed)
            {
                continue;
            }

            // ⚠️ **只有工程引用才去扩展名**：包 id 里的点不是扩展名（`TKCode.Arc` 会被
            //    `GetFileNameWithoutExtension` 切成 `TKCode`，于是这条规则对 Arc 永远不中）。
            var name = local == "ProjectReference"
                ? Path.GetFileNameWithoutExtension(reference)
                : reference;
            if (ReferencesUiStack(name) || (local == "ProjectReference" && uiBearing.Contains(name)))
            {
                violations.Add($"{path}: <{local} Include=\"{reference}\" />");
            }
        }

        return violations;
    }

    /// <summary>这个文件所在工程是不是 UI 侧（见 <see cref="UiSideProjects"/>）。</summary>
    /// <param name="path">工程或属性文件的路径。</param>
    /// <returns>UI 侧为真。</returns>
    /// <remarks>
    /// <b>看目录名，不看路径前缀。</b> `src/Dsh.Desktop/…` 与 `test/Dsh.Desktop.Tests/…` 都算；
    /// 根 `Directory.Packages.props` 的目录名是仓库名，天然不在表里。
    /// </remarks>
    private static bool IsUiSide(string path) =>
        Path.GetFileName(Path.GetDirectoryName(path)) is { } directory
        && UiSideProjects.Contains(directory, StringComparer.OrdinalIgnoreCase);

    /// <summary>这个名字是不是 UI 栈（按包 id 前缀认：`Avalonia*`／`TKCode.Arc`）。</summary>
    private static bool ReferencesUiStack(string name) =>
        UiStackPrefixes.Any(prefix =>
            name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || name.Equals(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>算一遍"哪些工程自己带 UI"——**按它引了什么算，不按名字前缀猜**。</summary>
    /// <param name="surface">仓库的引用面（工程与属性文件）。</param>
    /// <returns>带 UI 的工程名集合（不含扩展名，忽略大小写）。</returns>
    /// <remarks>
    /// <b>为什么不按名字认。</b> 这条规则原先用前缀 `Dsh.Desktop` 匹配，于是 P2.0 的装配层
    /// `Dsh.Desktop.Host`（**零 UI 依赖**，是桌面壳的下层）一出生就被判成反向边——
    /// 而它正是核心被正确引用的一方。按名字认只能表达"叫这个名字的不许引"，
    /// 表达不了"带 UI 的不许被引"，而后者才是 `C396` 要的那条。
    /// <para>
    /// 这样第二条规则也自维持：将来再出现一个带 UI 的工程，它**自动**变成不可被引用的，
    /// 不需要有人记得回来改这张表。
    /// </para>
    /// </remarks>
    private static HashSet<string> UiBearingProjects(IEnumerable<string> surface)
    {
        var bearing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in surface)
        {
            if (!path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var declared = XDocument.Parse(File.ReadAllText(path))
                .Descendants()
                .Where(element => element.Name.LocalName is "ProjectReference" or "PackageReference")
                .Select(element => (string?)element.Attribute("Include"))
                .Where(include => include is not null)
                .Any(include => ReferencesUiStack(Path.GetFileNameWithoutExtension(include!)));

            if (declared)
            {
                _ = bearing.Add(Path.GetFileNameWithoutExtension(path));
            }
        }

        return bearing;
    }
}
