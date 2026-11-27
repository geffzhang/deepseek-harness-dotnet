namespace Dsh.Architecture.Tests;

/// <summary>仓库里两件护栏离不开的事：根在哪，以及"引用面"由哪些文件构成。</summary>
/// <remarks>
/// <para>
/// <b>为什么要找根而不是写绝对路径。</b> 判据要扫的是"整个仓库"，而测试进程的工作目录是
/// <c>bin/Debug/net10.0</c>。写死 <c>E:\GitHub\…</c> 会让这个工程只能在一个人机器上跑；
/// 从 <see cref="AppContext.BaseDirectory"/> 往上找 <c>Dsh.slnx</c> 则与谁在哪台机器上跑无关，
/// 而"找不到根"必须**抛**而不是回落到当前目录——回落会让扫描面变成 0 个文件，
/// 而"零文件通过"正是这一层最要防的那种绿。
/// </para>
/// <para>
/// <b>遍历要自己剪枝。</b> <see cref="SearchOption.AllDirectories"/> 会把 <c>bin</c>/<c>obj</c>
/// 里的副本、<c>.git</c> 里的对象全部走一遍：既慢，又会让"扫描到的文件数"这个护栏自己的判据
/// 变成一个由构建缓存决定的数。
/// </para>
/// </remarks>
internal static class DshRepository
{
    private static readonly HashSet<string> SkippedDirectories =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "bin", "obj", ".git", ".vs", "TestResults", "node_modules", ".workbuddy",
        };

    private static readonly Lazy<string> RootPath = new(FindRoot);

    /// <summary>仓库根（含 <c>Dsh.slnx</c> 的那一层）。</summary>
    internal static string Root => RootPath.Value;

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Dsh.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException(
            $"从 {AppContext.BaseDirectory} 往上没有任何一层含 Dsh.slnx —— 架构护栏必须在仓库树内跑。");
    }

    /// <summary>
    /// <c>src/</c> 下每个工程的程序集名。<b>工程名 = 目录名 = 程序集名</b>——全仓没有一处
    /// <c>AssemblyName</c> 覆盖，所以从 <c>.csproj</c> 文件名推程序集名是成立的（有覆盖时这条会红）。
    /// </summary>
    /// <summary>
    /// **不参与程序集级护栏**的 src 工程：桌面宿主（`C396`）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么它必须被豁免，而不是"补一条 ProjectReference 就完了"。</b> 那三条程序集级护栏
    /// （联合形状、反射围禁、护栏清单）都要**把 src 里的每个 DLL 读进内存**；而
    /// <c>Dsh.Desktop</c> 引的是 Avalonia 与 TKCode.Arc——给测试工程补一条引用，等于把整套 UI 栈
    /// 拖进核心侧的护栏工程，正好违反 `C396` 的第②条（核心零 UI 依赖）。
    /// </para>
    /// <para>
    /// <b>豁免是显式的一张表，不是"扫到哪算哪"。</b> 靠名字前缀猜会漏，靠"引用面里没有就当没有"
    /// 会让"忘了加引用"与"有意豁免"变成同一种绿灯——而后者正是 §611 那类假绿的入口。
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<string> AssemblyGuardExemptProjects { get; } = ["Dsh.Desktop"];

    internal static IReadOnlyList<string> SourceAssemblyNames() =>
        [.. Directory.GetFiles(Path.Combine(Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Select(static path => Path.GetFileNameWithoutExtension(path))
            .OfType<string>()
            .Order(StringComparer.Ordinal)];

    /// <summary>
    /// 引用面：<c>Dsh.slnx</c> ＋ 仓库里所有 <c>*.csproj</c> / <c>*.props</c> / <c>*.targets</c>。
    /// </summary>
    /// <remarks>
    /// <b>只扫构建文件，不扫 <c>.cs</c>。</b> 这条规则判的是"参考项目有没有成为依赖"，而依赖只能
    /// 在构建文件里建立：<c>using Cordis.Core;</c> 没有对应的工程/包引用根本编译不过。
    /// 不读 <c>.cs</c> 也就顺带解决了"文档里提到名字算不算违规"——<c>porting/</c> 下六份参考文档里
    /// 到处是 <c>OpenClawToolExecutor</c> 这类名字，只做子串匹配的规则会被文档一进来就全红。
    /// </remarks>
    internal static IReadOnlyList<string> ReferenceSurface()
    {
        var files = new List<string> { Path.Combine(Root, "Dsh.slnx") };
        foreach (var pattern in (string[])["*.csproj", "*.props", "*.targets"])
        {
            Collect(Root, pattern, files);
        }

        files.Sort(StringComparer.Ordinal);
        return files;
    }

    private static void Collect(string directory, string pattern, List<string> sink)
    {
        sink.AddRange(Directory.GetFiles(directory, pattern));
        foreach (var child in Directory.GetDirectories(directory))
        {
            if (!SkippedDirectories.Contains(Path.GetFileName(child)))
            {
                Collect(child, pattern, sink);
            }
        }
    }
}
