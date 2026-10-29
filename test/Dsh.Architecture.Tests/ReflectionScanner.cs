namespace Dsh.Architecture.Tests;

using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

/// <summary>
/// `T008`：反射是 AOT/trim 的敌人（`C022` 的前提），所以它只许出现在"必须反射"的那几处。
/// </summary>
/// <remarks>
/// <para>
/// <b>判在元数据上，不判在源码文本上。</b> 文本匹配在这一格有两个方向都错的例子都在本仓里：
/// ① <c>grep "GetProperty("</c> 会命中 <c>Dsh.Ai.DeepSeek/DeepSeekTranslator.cs</c> 的
/// <c>node.GetProperty("type")</c>——那是 <c>System.Text.Json.JsonElement</c>，与反射无关；
/// ② <c>grep "using System.Reflection"</c> 会命中 <c>obj/</c> 里每个程序集的生成文件。
/// <see cref="MetadataReader"/> 读的是**编译后真正留下的引用**：父类型解析到 <c>System.Type</c>
/// 才算反射，解析到 <c>JsonElement</c> 就不算——这一层区分只有元数据做得到。
/// </para>
/// <para>
/// <b>两句判据，各堵一个方向。</b>
/// ① <b>类型引用</b>：TypeRef 表里出现 <c>System.Reflection*</c> 的类型（如
/// <c>CustomAttributeExtensions</c>、<c>PropertyInfo</c>、<c>BindingFlags</c>）；
/// ② <b>成员调用</b>：MemberRef 表里父类型是 <c>System.Type</c> 且成员名在"发现家族"里
/// （<c>GetProperty</c> / <c>GetMethod</c> / <c>InvokeMember</c> …）——
/// <c>typeof(X).GetProperty("Y")</c> 只产生第二句的证据（父类型是 <c>System.Type</c>，
/// 命名空间是 <c>System</c>），第一句看不见它。
/// </para>
/// <para>
/// <b><c>*Attribute</c> 必须排除，而且这条排除是载重的。</b> SDK 给每个程序集都生成
/// <c>[assembly: AssemblyInformationalVersion(…)]</c>，于是**每个** <c>.dll</c> 的 TypeRef 表里
/// 都有一条 <c>System.Reflection.AssemblyInformationalVersionAttribute</c>。不排除的话规则对全仓
/// 32 个程序集恒红——那不是判据在判，是规则写错了。反过来说，这条排除**必须有正对照**：
/// <c>Dsh.Ai</c> 用的是 <c>CustomAttributeExtensions</c>（不以 <c>Attribute</c> 结尾），
/// 排除之后它仍然被看见，所以"排除"与"看得见"两件事同时被钉住。
/// </para>
/// <para>
/// <b>⚠️ <see cref="PEReader"/> 的生存期是硬约束。</b> <see cref="MetadataReader"/> 读的是
/// PEReader 持有的那块非托管内存；<c>PEReader</c> 一释放，再读 <see cref="MetadataReader"/> 得到的是
/// <see cref="AccessViolationException"/>——**不是**能 catch 的 <see cref="BadImageFormatException"/>，
/// 整个测试进程直接死。第一版就写成"<c>using var reader</c> 之后 <c>return reader.GetMetadataReader()</c>"，
/// 症状是"跑一半进程没了、只剩 xunit 的栈"。所以三条查询都把读取关在
/// <see cref="Inspect{TResult}"/> 的作用域里。
/// </para>
/// <para>
/// <b>粒度是程序集，不是类型。</b> TypeRef/MemberRef 表不告诉你"是哪个类型用的"，而这条规则的
/// 允许列表本来就按程序集写——粒度正好够。要逐类型归因就得解 IL，那时才需要逐个 opcode 扫
/// <c>call</c>/<c>newobj</c> 的 token，工作量与收益不成比例。
/// </para>
/// <para>
/// <b><c>System.Reflection.Metadata</c> / <c>.Emit</c> 也一起算违规。</b> 它们是同一族
/// （元编程），而本仓的规则是"说清理由才准出现"——真要读元数据时把它加进允许列表，
/// 那是一次显式的决定，不该由一条豁免悄悄放过去。
/// </para>
/// </remarks>
internal static class ReflectionScanner
{
    private const string ReflectionNamespace = "System.Reflection";

    /// <summary>
    /// 允许出现反射的程序集（按简单名前缀）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 三项都有具体落点，不是预留：
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// <c>Dsh.Boot</c> —— 启动策略与配置绑定（`04-layers-and-seams.md` 第 3 条原本只写了它和
    /// <c>Dsh.Tools</c>）。
    /// </description></item>
    /// <item><description>
    /// <c>Dsh.Tools</c> —— 工具发现。**这个工程还不存在**（B6 才有）；这一格描述的是"哪一类东西
    /// 可以反射"，工程名在不在不影响它。
    /// </description></item>
    /// <item><description>
    /// <c>Dsh.Ai</c> —— <b>这一格是规则第一次跑就红出来的</b>：<c>Attribution.cs</c> 用
    /// <c>assembly.GetCustomAttribute&lt;AssemblyInformationalVersionAttribute&gt;()</c> 读**自己**的
    /// 程序集版本（上游读 <c>package.json</c>，本仓读程序集元数据，`C070`）。它是 trim 安全的
    /// （该工程 <c>IsAotCompatible=true</c> 且构建 0 警告），但确实是一次反射。
    /// 原来那份允许列表写窄了——不是实现坏，是规则漏了一处**有独立理由**的用法。
    /// </description></item>
    /// </list>
    /// </remarks>
    internal static readonly IReadOnlyList<string> AllowedAssemblies = ["Dsh.Boot", "Dsh.Tools", "Dsh.Ai"];

    /// <summary><c>System.Type</c> 上属于"反射发现"的成员名。</summary>
    /// <remarks>
    /// 只收**发现**家族（<c>Get*</c>）与 <c>InvokeMember</c>。<c>MakeGenericType</c> /
    /// <c>IsAssignableFrom</c> 这类刻意不收：它们在类型已知的正常代码里也常见，收进来会让规则
    /// 对无关实现变红，而"会误报的规则"结局是被关掉。
    /// </remarks>
    private static readonly HashSet<string> DiscoveryMembers =
        new(StringComparer.Ordinal)
        {
            "GetProperty", "GetProperties", "GetMethod", "GetMethods",
            "GetField", "GetFields", "GetConstructor", "GetConstructors",
            "GetMember", "GetMembers", "GetEvent", "GetEvents",
            "GetNestedType", "GetNestedTypes", "GetInterfaceMap", "InvokeMember",
            "GetCustomAttribute", "GetCustomAttributes", "FindMembers", "GetDefaultMembers",
            "GetTypeInfo", "GetRuntimeProperty", "GetRuntimeProperties",
            "GetRuntimeMethod", "GetRuntimeMethods", "GetRuntimeField", "GetRuntimeFields",
        };

    /// <summary>这个程序集里所有指向 <c>System.Reflection*</c> 的类型引用（<b>含</b>属性类型）。</summary>
    /// <param name="pe">程序集字节流。</param>
    /// <returns>排序去重后的类型全名。</returns>
    internal static IReadOnlyList<string> ReflectionTypeReferences(Stream pe) =>
        Inspect(
            pe,
            static metadata =>
            {
                var names = new List<string>();
                foreach (var handle in metadata.TypeReferences)
                {
                    var reference = metadata.GetTypeReference(handle);
                    var space = metadata.GetString(reference.Namespace);
                    if (InReflectionNamespace(space))
                    {
                        names.Add($"{space}.{metadata.GetString(reference.Name)}");
                    }
                }

                return Sorted(names);
            },
            Array.Empty<string>());

    /// <summary>第一句：<c>System.Reflection*</c> 的类型引用，<b>去掉</b>属性类型与 <c>MemberInfo</c>。</summary>
    /// <param name="pe">程序集字节流。</param>
    /// <returns>排序去重后的类型全名。</returns>
    /// <remarks>
    /// <para>
    /// 两处排除都是**实测出来的**，不是猜的：
    /// </para>
    /// <para>
    /// <b>① <c>*Attribute</c>：</b> SDK 给每个程序集都生成 <c>[assembly: AssemblyInformationalVersion]</c>
    /// 一类的条目，不排除的话规则对全仓恒红。
    /// </para>
    /// <para>
    /// <b>② <c>System.Reflection.MemberInfo</c>：这条最反直觉，第一版漏了它，
    /// 于是 8 个程序集一起红。</b> 元数据显示它们的"反射"只有一处：<c>MemberInfo.get_Name</c>。
    /// 而源码里根本没有 <c>MemberInfo</c>——那是 <c>GetType().Name</c> 的编译产物：
    /// <c>System.Type</c> 继承 <c>MemberInfo</c> 且 <c>Name</c> 是对它的 <c>override</c>，
    /// 编译器把虚调用绑到**最基**的那份声明，于是 MemberRef 的父类型是
    /// <c>System.Reflection.MemberInfo</c> 而不是 <c>System.Type</c>。
    /// 读一次 <c>Type.Name</c> 不是"用反射发现东西"，而且 trim 下是安全的——
    /// 把它算成违规只会让规则对 <c>GetType().Name</c> 这种到处都是的写法恒红。
    /// </para>
    /// <para>
    /// ⚠️ 这条排除留了一个**已知的洞**：从别处拿一个 <c>MemberInfo</c> 再在它上面取属性
    /// （<c>member.GetCustomAttributes(...)</c>）不会被看见。但拿到那个 <c>MemberInfo</c> 本身
    /// 基本都得走 <c>System.Type</c> 的发现家族（<c>GetMember</c> / <c>GetProperty</c> …），
    /// 第二句判据会先红。**洞写在注释里，不假装没有。**
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<string> OffendingTypes(Stream pe) =>
        [.. ReflectionTypeReferences(pe).Where(static name =>
            !name.EndsWith("Attribute", StringComparison.Ordinal) &&
            !string.Equals(name, "System.Reflection.MemberInfo", StringComparison.Ordinal))];

    /// <summary>第二句：<c>System.Type</c> 上的发现家族调用。</summary>
    /// <param name="pe">程序集字节流。</param>
    /// <returns>形如 <c>System.Type.GetProperty</c> 的成员清单。</returns>
    internal static IReadOnlyList<string> OffendingMembers(Stream pe) =>
        Inspect(
            pe,
            static metadata =>
            {
                var names = new List<string>();
                foreach (var handle in metadata.MemberReferences)
                {
                    var reference = metadata.GetMemberReference(handle);
                    if (reference.Parent.Kind != HandleKind.TypeReference)
                    {
                        continue;
                    }

                    var parent = metadata.GetTypeReference((TypeReferenceHandle)reference.Parent);
                    if (metadata.GetString(parent.Namespace) != "System" || metadata.GetString(parent.Name) != "Type")
                    {
                        continue;
                    }

                    var member = metadata.GetString(reference.Name);
                    if (DiscoveryMembers.Contains(member))
                    {
                        names.Add($"System.Type.{member}");
                    }
                }

                return Sorted(names);
            },
            Array.Empty<string>());

    /// <summary>两句合起来：这个程序集里有哪几处反射。</summary>
    /// <param name="pe">程序集字节流。</param>
    /// <returns>类型与成员两族并集，排序去重。</returns>
    internal static IReadOnlyList<string> Offending(Stream pe) =>
        Sorted([.. OffendingTypes(pe), .. OffendingMembers(pe)]);

    /// <summary>在 <see cref="PEReader"/> 活着的时候读一次元数据。</summary>
    /// <typeparam name="TResult">结果类型。</typeparam>
    /// <param name="pe">程序集字节流（本方法不关它）。</param>
    /// <param name="read">读法。</param>
    /// <param name="absent">没有元数据时的答案。</param>
    /// <returns>读法的结果。</returns>
    /// <remarks>
    /// **这个作用域就是那条硬约束本身**：<see cref="MetadataReader"/> 不许活着离开
    /// <see cref="PEReader"/> 的生命期，否则读到的是一块已释放的非托管内存。
    /// 输出目录里也真有"有 PE 头但没有元数据"的 dll（资源型/原生），那种文件安静返回空，
    /// 而不是让护栏因为一个与规则无关的文件炸掉。
    /// <para>
    /// <b>⚠️ 每次进来都要把流回卷到 0。</b> <see cref="PEReader"/> 读的时候会**推进流位置**，
    /// 而 <see cref="PEStreamOptions.LeaveOpen"/> 只保证"不关流"，**不保证回卷**。
    /// 同一份流上第二次建 <see cref="PEReader"/> 时它从上次停的地方开始读，于是
    /// <c>MZ</c> 头不在那里 —— 抛的是 <see cref="BadImageFormatException"/>："Unknown file format"。
    /// 症状很有欺骗性：单次调用一切正常，`Offending`（两句各读一次）必炸。
    /// </para>
    /// </remarks>
    private static TResult Inspect<TResult>(Stream pe, Func<MetadataReader, TResult> read, TResult absent)
    {
        if (pe.CanSeek)
        {
            pe.Position = 0;
        }

        using var image = new PEReader(pe, PEStreamOptions.LeaveOpen);
        return image.HasMetadata ? read(image.GetMetadataReader()) : absent;
    }

    private static bool InReflectionNamespace(string space) =>
        space == ReflectionNamespace ||
        space.StartsWith(ReflectionNamespace + ".", StringComparison.Ordinal);

    private static IReadOnlyList<string> Sorted(List<string> names)
    {
        names.Sort(StringComparer.Ordinal);
        return names.Distinct(StringComparer.Ordinal).ToArray();
    }
}
