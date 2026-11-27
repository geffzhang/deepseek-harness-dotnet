namespace Dsh.Architecture.Tests;

/// <summary>
/// "装载集合是唯一真源"：护栏看见的程序集必须**正好**是 <c>src/</c> 里的那些工程。
/// </summary>
/// <remarks>
/// <para>
/// 这条不是元规则，它是前两条规则的地基。`04-layers-and-seams.md` 自查纪律第 2 条的原话是：
/// *ArchUnitNET 只认识交给 <c>LoadAssemblies</c> 的程序集——规则指向一个未装载的程序集时匹配零个
/// 类型然后通过。* 本仓不用 ArchUnitNET，但同一个陷阱一模一样：<c>Dsh.Architecture.Tests.csproj</c>
/// 里那 34 行 <c>ProjectReference</c> 就是"装载集合"，**新加一个 src 工程而忘了加这一行，
/// 那个工程就永远不被规则看见，而且没有任何东西会红**。
/// </para>
/// <para>
/// 所以判据是双向的：<c>src/*/*.csproj</c> 里每一个都要在输出目录里找得到（少了 ⇒ 护栏对它是瞎的），
/// 输出目录里每一个 <c>Dsh.*.dll</c> 也要能反查到 <c>src</c>（多了 ⇒ 有人绕过 src 引了别处的东西）。
/// </para>
/// </remarks>
public sealed class GuardInventoryTests
{
    /// <summary>输出目录里的 <c>Dsh.*.dll</c> 与 <c>src/</c> 下的工程逐个对上。</summary>
    [Fact]
    public void TheGuardSeesExactlyTheSourceProjects()
    {
        // 桌面宿主不参与程序集级护栏（`C396`）——理由见 DshRepository.AssemblyGuardExemptProjects。
        var sources = DshRepository.SourceAssemblyNames()
            .Where(name => !DshRepository.AssemblyGuardExemptProjects.Contains(name, StringComparer.Ordinal))
            .ToList();
        Assert.True(sources.Count >= 32, $"src 下只看到 {sources.Count} 个工程 —— 枚举方式坏了。");

        var loaded = Directory.GetFiles(AppContext.BaseDirectory, "Dsh.*.dll")
            .Select(static path => Path.GetFileNameWithoutExtension(path))
            .OfType<string>()
            // 护栏自己也在输出目录里，它不来自 src。
            .Where(static name => !string.Equals(name, "Dsh.Architecture.Tests", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

        var missing = sources.Except(loaded, StringComparer.Ordinal).ToArray();
        var extra = loaded.Except(sources, StringComparer.Ordinal).ToArray();

        Assert.True(
            missing.Length == 0,
            "护栏看不见这些 src 工程（漏了 ProjectReference？）：" + string.Join(", ", missing));
        Assert.True(
            extra.Length == 0,
            "这些程序集不来自 src/：" + string.Join(", ", extra));
    }
}
