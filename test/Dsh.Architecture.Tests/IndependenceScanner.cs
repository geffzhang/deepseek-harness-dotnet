namespace Dsh.Architecture.Tests;

using System.Xml.Linq;

/// <summary>一处违规引用：哪个文件的哪个元素、写了什么、撞了哪条禁令。</summary>
/// <param name="File">被扫的文件（合成输入时是假名字）。</param>
/// <param name="Element">元素名（<c>PackageReference</c> / <c>ProjectReference</c> / …）。</param>
/// <param name="Reference">元素上那句话（归一之前的原样）。</param>
/// <param name="Banned">撞上的禁令前缀。</param>
internal sealed record ReferenceViolation(string File, string Element, string Reference, string Banned)
{
    public override string ToString() => $"{File}: <{Element} …=\"{Reference}\"> 撞了禁令 {Banned}";
}

/// <summary>
/// `T007`：六个参考项目是**读本**，不是依赖——它们的名字不许出现在任何一处构建引用里。
/// </summary>
/// <remarks>
/// <para>
/// <b>只能比前缀，不能比子串。</b> 禁令里有一条是 <c>Cordis.</c>，而本仓自己的工程叫
/// <c>Dsh.Cordis</c> / <c>Dsh.Cordis.Tests</c>——子串匹配会把它们一起判成违规，
/// 规则上线第一天就全红，然后被人关掉。**一条会被关掉的规则比没有更糟。**
/// </para>
/// <para>
/// <b>路径型引用要先取文件名。</b> 被判的引用长这样：
/// <c>..\..\..\openclaw.net\src\OpenClaw.Core\OpenClaw.Core.csproj</c>——直接拿整串比前缀永远不中，
/// 而"永远不中"看起来和"没有违规"一模一样。所以先取最后一段、去掉 <c>.csproj</c>，再比前缀。
/// ⚠️ 只在**含分隔符**时走这条路：包名的点（<c>Microsoft.Agents.AI</c>）会被
/// <c>Path.GetFileNameWithoutExtension</c> 当成扩展名吃掉。
/// </para>
/// <para>
/// <b>只认六个"能建立依赖"的元素。</b> <c>ProjectReference</c> / <c>PackageReference</c> /
/// <c>GlobalPackageReference</c> / <c>Reference</c> 是引用，<c>Using</c> 是编译期导入，
/// slnx 的 <c>Project/@Path</c> 是把工程挂进解决方案。别的元素里出现这些名字（<c>Description</c>、
/// 注释、<c>&lt;NoWarn&gt;</c>）都是**提及**，不是引用。
/// </para>
/// </remarks>
internal static class IndependenceScanner
{
    /// <summary>七个参考项目的包/工程名前缀，外加一条"不许引第三方存储抽象"的禁令。</summary>
    /// <remarks>
    /// <para>
    /// <c>Cordis.</c> 与 <c>Cordis.NET.</c> 都在里面：后者是前者的特例，但两条都要留——
    /// 删掉 <c>Cordis.NET.</c> 之后命中的是 <c>Cordis.</c>，报告里指向的那条禁令就不再精确了。
    /// </para>
    /// <para>
    /// <b>G 要两条，而且都不带尾点。</b> 它的包名/程序集名是 <c>Microsoft.JavaScript.NodeApi</c>
    /// （`src/NodeApi.csproj` 的 <c>AssemblyName</c>），工程名却是裸的 <c>NodeApi</c> /
    /// <c>NodeApi.DotNetHost</c> / <c>NodeApi.Generator</c>——一套前缀盖不住两边。
    /// <b>不带尾点是有意的</b>：判据是 <c>StartsWith</c>，写成 <c>…NodeApi.</c> 就恰好漏掉
    /// **最可能被误引用那个精确包名**，而"漏掉"在报告里和"没有违规"长得一模一样。
    /// </para>
    /// <para>
    /// <b><c>ManagedCode.</c> 是第八条，性质与前面七条不同：它不是"参考项目不许变成依赖"，
    /// 而是 <c>C385</c> 的结论"存储/附件这一层不引入第三方跨云 blob 抽象"。</b>
    /// 评估过 <c>ManagedCode.Storage</c>（`IStorage` ＋ Azure/S3/GCP/FileSystem 等 12 个 provider）：
    /// 它给不了上游 <c>attachment-local</c> 承重的那几件事——内容寻址的引用校验
    /// （<c>sha256:&lt;64hex&gt;</c> 与存储字节同一）、读回时重算摘要、暂存+fsync+原子 link 的
    /// 发布顺序、<c>0400</c> 不可变、以及"存储路径以真实文件名收尾"的别名。<b>把禁令写进护栏是本条的
    /// "看得见的强制规则"</b>：将来真要引入，先撤销这一格并改 <c>C385</c>，而不是在某个 csproj 里
    /// 悄悄多一行 <c>PackageReference</c>。</para>
    /// </remarks>
    internal static readonly IReadOnlyList<string> BannedPrefixes =
    [
        "OpenClaw.", "SharpClaw.", "Thalos.", "AgentHappey.", "Cordis.NET.", "Cordis.",
        "Microsoft.JavaScript.NodeApi", "NodeApi", "ManagedCode.",
    ];

    /// <summary>元素名 → 装引用的那个属性名。</summary>
    private static readonly IReadOnlyDictionary<string, string> ReferencingElements =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ProjectReference"] = "Include",
            ["PackageReference"] = "Include",
            ["GlobalPackageReference"] = "Include",
            ["Reference"] = "Include",
            ["Using"] = "Include",
            // Dsh.slnx 的形状：<Project Path="test/X/X.csproj" />
            ["Project"] = "Path",
        };

    /// <summary>扫一份构建文件。</summary>
    /// <param name="path">报告里用的文件名。</param>
    /// <param name="xml">文件内容（合成输入可以传任意字符串）。</param>
    /// <returns>违规清单，按出现顺序。</returns>
    internal static IReadOnlyList<ReferenceViolation> Scan(string path, string xml)
    {
        var document = XDocument.Parse(xml);
        var violations = new List<ReferenceViolation>();
        foreach (var element in document.Descendants())
        {
            if (!ReferencingElements.TryGetValue(element.Name.LocalName, out var attributeName))
            {
                continue;
            }

            if ((string?)element.Attribute(attributeName) is not { } reference)
            {
                continue;
            }

            if (Banned(reference) is { } banned)
            {
                // ⚠️ C385 的 `ManagedCode.` 禁令针对**产品运行时的存储抽象**。
                //    §699 的开发期 AppHost 在 manifest 之外，只用仿真服务的编排/控制客户端；
                //    这两支包与存储无关，且不会进产品构建图。例外按「路径 + 精确包名」双锁定，
                //    同一路径引 `ManagedCode.Storage` 仍红（判据见 ReferenceIndependenceTests）。
                if (banned == "ManagedCode."
                    && IsDevAppHost(path)
                    && SimulationPackages.Contains(reference.Trim()))
                {
                    continue;
                }

                violations.Add(new ReferenceViolation(path, element.Name.LocalName, reference, banned));
            }
        }

        return violations;
    }

    /// <summary>开发期编排工程（不进部署清单、不进产品构建图）。</summary>
    private static bool IsDevAppHost(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.EndsWith("/tools/Dsh.AppHost/Dsh.AppHost.csproj", StringComparison.Ordinal);
    }

    /// <summary>只放行仿真服务的编排与控客户端，`ManagedCode.Storage` 绝不在此列。</summary>
    private static readonly HashSet<string> SimulationPackages = new(StringComparer.Ordinal)
    {
        "ManagedCode.LlmTestServer.Aspire",
        "ManagedCode.LlmTestServer.Client",
    };

    /// <summary>这句话撞了哪条禁令（没撞返回 <see langword="null"/>）。</summary>
    /// <param name="reference">引用原样。</param>
    /// <returns>撞上的前缀。</returns>
    internal static string? Banned(string reference)
    {
        var identity = Identity(reference);
        foreach (var prefix in BannedPrefixes)
        {
            if (identity.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return prefix;
            }
        }

        return null;
    }

    /// <summary>把一句引用归一成"比前缀用的那个标识"。</summary>
    /// <param name="reference">引用原样。</param>
    /// <returns>路径型取文件名去扩展名；包名原样。</returns>
    private static string Identity(string reference)
    {
        var trimmed = reference.Trim();
        if (trimmed.IndexOf('\\') < 0 && trimmed.IndexOf('/') < 0)
        {
            return trimmed;
        }

        var unified = trimmed.Replace('\\', '/');
        var file = unified[(unified.LastIndexOf('/') + 1)..];
        var extension = file.LastIndexOf(".csproj", StringComparison.OrdinalIgnoreCase);
        return extension > 0 ? file[..extension] : file;
    }
}
