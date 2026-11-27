namespace Dsh.Architecture.Tests;

/// <summary>`T008`：反射只许出现在"必须反射"的那几处（`04-layers-and-seams.md` 自查第 14 条）。</summary>
/// <remarks>
/// <para>
/// <b>判据分三层，缺一层就会剩一种绿。</b>
/// </para>
/// <list type="number">
/// <item><description>
/// <b>规则</b>：除允许列表外的 <c>src</c> 程序集，一句反射都不许有。
/// </description></item>
/// <item><description>
/// <b>正对照</b>：扫描器必须在**确实有反射**的地方看见东西（<c>Dsh.Ai</c> 的
/// <c>CustomAttributeExtensions</c>、本工程自己的 <c>System.Type.GetProperty</c>）。
/// 没有这一层，一个恒返回空的扫描器会让规则永远绿——"零匹配通过"是这一族最典型的假绿。
/// </description></item>
/// <item><description>
/// <b>钉住事实</b>：今天真正用反射的程序集名单写死。允许列表表达"意图"，这一行表达"事实"；
/// 两者都要对。将来 <c>Dsh.Ai.ChatClient</c> 用了反射，意图允许它（前缀命中）而事实变了
/// ⇒ 这一行红，**逼出一次显式决定**，而不是让新用户悄悄落进允许列表的影子里。
/// </description></item>
/// </list>
/// </remarks>
public sealed class ReflectionConfinementTests
{
    /// <summary>今天真正带反射的程序集。</summary>
    /// <remarks>
    /// <para>
    /// <c>Dsh.Ai</c>：<c>Attribution.cs</c> 用 <c>assembly.GetCustomAttribute&lt;…&gt;()</c>
    /// 读自己的程序集版本。它是一次反射，理由独立（上游读 <c>package.json</c>），所以进允许列表；
    /// 但它不能靠"落在 <c>Dsh.Boot</c> 前缀里"混进去——那是另一件事。
    /// </para>
    /// <para>
    /// <c>Dsh.Tools</c>（<b>§562 显式决策，2026-11-22</b>）：<c>RemoteDescriptorGuard</c> 用
    /// <c>Type.GetMethod</c>／<c>GetMethods</c>／<c>GetCustomAttribute</c> 校验手写的
    /// <c>RemoteMethodDescriptor</c> 与真实方法实现是否一致。**这次反射是不可替代的**——
    /// 差异账 <c>N030</c> 的整条论证依赖"运行期能看见方法参数列表"这件事，
    /// 而参数名在运行期只存在于元数据里，没有非反射的读法。
    /// </para>
    /// <para>
    /// <b>为什么不是把规则放宽，而是加进名单：</b>允许列表里本来就有 <c>Dsh.Tools</c>
    /// （它是工具运行时的宿主，反射是它的合理能力之一）；这次变动的是"今日实际使用者"，
    /// 而那一条断言的存在意义正是**逼出一次显式决定**。决定已做出并记录于此，
    /// 不是为了让红线变绿。
    /// </para>
    /// <para>
    /// <b>代价（如实记）：</b><c>Dsh.Tools</c> 现在带反射，AOT 车道因此多一处
    /// <c>DynamicallyAccessedMembers</c> 标注要求——已在 <c>RemoteDescriptorGuard</c> 的参数上标好，
    /// 且构建在 <c>aot</c> 车道跑过（IL2070 是这次构建第一次报出来的，正是它逼我们补的标注）。
    /// </para>
    /// </remarks>
    private static readonly string[] ReflectiveAssembliesToday = ["Dsh.Ai", "Dsh.Tools"];

    private static FileStream Open(string assemblyName) =>
        File.OpenRead(Path.Combine(AppContext.BaseDirectory, assemblyName + ".dll"));

    /// <summary>正对照用的反射调用：本工程故意在 <see cref="DshRepository"/> 上找一次属性。</summary>
    /// <remarks>
    /// <b>为什么这条调用必须存在。</b> 第二句判据（<c>System.Type</c> 上的发现家族）在本仓的
    /// <c>src</c> 里今天**没有真实用户**——唯一的 <c>GetProperty</c> 是
    /// <c>JsonElement.GetProperty</c> 的，父类型不是 <c>System.Type</c>。一条没有正对照的判据
    /// 等于没写：把第二句整个删掉，全仓扫描仍然全绿。所以本工程自己调一次，让"扫到了
    /// <c>System.Type.GetProperty</c>"这件事有一条真证据可断。
    /// </remarks>
    /// <returns>找到的属性名；名字不存在，返回 <see langword="null"/>。</returns>
    private static string? SelfCheckProperty() => typeof(DshRepository).GetProperty("Binder")?.Name;

    /// <summary>允许列表外一个反射都不许有，而且"谁在用反射"这个名单要钉住。</summary>
    [Fact]
    public void OnlyTheAllowedSourceAssembliesUseReflection()
    {
        // 桌面宿主不参与程序集级护栏（`C396`）：读它会连 Avalonia 一起拖进这个测试工程。
        var assemblies = DshRepository.SourceAssemblyNames()
            .Where(n => !DshRepository.AssemblyGuardExemptProjects.Contains(n, StringComparer.Ordinal))
            .ToList();
        Assert.True(assemblies.Count >= 32, $"只看到 {assemblies.Count} 个 src 工程 —— 护栏看不见东西。");

        var users = new List<string>();
        var offenders = new List<string>();
        foreach (var assembly in assemblies)
        {
            using var stream = Open(assembly);
            var found = ReflectionScanner.Offending(stream);
            if (found.Count == 0)
            {
                continue;
            }

            users.Add(assembly);
            var allowed = ReflectionScanner.AllowedAssemblies
                .Any(prefix => assembly.StartsWith(prefix, StringComparison.Ordinal));
            if (!allowed)
            {
                offenders.Add($"{assembly}: {string.Join(", ", found)}");
            }
        }

        Assert.True(
            offenders.Count == 0,
            "反射只许出现在允许列表里，但扫到了：" + Environment.NewLine + string.Join(Environment.NewLine, offenders));

        Assert.True(
            users.SequenceEqual(ReflectiveAssembliesToday, StringComparer.Ordinal),
            $"今天真正带反射的程序集是 [{string.Join(", ", users)}]，" +
            $"钉的是 [{string.Join(", ", ReflectiveAssembliesToday)}] —— 变了就要显式决定。");
    }

    /// <summary>正对照（第一句）：<c>Dsh.Ai</c> 那处反射必须被看见。</summary>
    [Fact]
    public void TheScannerSeesTypeLevelReflectionWhereItDefinitelyExists()
    {
        using var stream = Open("Dsh.Ai");

        Assert.Contains("System.Reflection.CustomAttributeExtensions", ReflectionScanner.OffendingTypes(stream));
    }

    /// <summary>正对照（第二句）：<c>System.Type</c> 上的发现家族调用必须被看见。</summary>
    /// <remarks>
    /// 这一句不是可选的：<c>typeof(X).GetProperty("Y")</c> 只产生"父类型是 <c>System.Type</c>"的证据，
    /// 命名空间是 <c>System</c> 而不是 <c>System.Reflection</c>，第一句判据完全看不见它。
    /// 本仓今天没有这种调用（唯一一个 <c>GetProperty</c> 是 <c>JsonElement</c> 的），所以
    /// **正对照只能由本工程自己提供**：调用一次，然后把这件事钉在这条用例里。
    /// </remarks>
    [Fact]
    public void TheScannerSeesDiscoveryMembersOnSystemType()
    {
        Assert.Null(SelfCheckProperty());

        using var stream = Open("Dsh.Architecture.Tests");

        Assert.Contains("System.Type.GetProperty", ReflectionScanner.OffendingMembers(stream));
    }

    /// <summary>
    /// <c>*Attribute</c> 的排除是<b>载重</b>的：不排除，规则对 32 个程序集恒红。
    /// </summary>
    /// <remarks>
    /// 这条用例同时钉住两件事：① 那个程序集的 TypeRef 表里**确实有** <c>System.Reflection</c> 的类型
    /// （SDK 生成的 <c>[assembly: AssemblyInformationalVersion]</c>），所以"排除"不是把空集排掉；
    /// ② 排除之后它不再算违规。<b>少了 ① 这一句，"排除"与否就都看不出来。</b>
    /// </remarks>
    [Fact]
    public void AttributeTypesAloneDoNotCount()
    {
        using var stream = Open("Dsh.Scope");

        Assert.NotEmpty(ReflectionScanner.ReflectionTypeReferences(stream));
        Assert.Empty(ReflectionScanner.OffendingTypes(stream));
    }
}
