namespace Dsh.Boot.AppBoot;

using System.Collections.ObjectModel;

/// <summary>一个包在解析表里的归属范围（上游 <c>scope: 'installation' | 'profile'</c>）。</summary>
public enum ResolutionScope
{
    /// <summary>由 dsh 安装自己带、对**每个** profile 都成立。</summary>
    Installation,

    /// <summary>由当前 profile 选中的 bundle 带、只对**这一个** profile 成立。</summary>
    Profile,
}

/// <summary>解析表里的一行：一个包名 → 一个包目录（上游 <c>RuntimeResolutionEntry</c>）。</summary>
/// <param name="Name">裸包名。</param>
/// <param name="PackageDir">依赖遍历选中的包目录。</param>
/// <param name="Version">清单声明的版本；没声明时为 <see langword="null"/>。</param>
/// <param name="Declarer">选中这个包的那份清单的路径。</param>
/// <param name="Scope">范围。</param>
/// <remarks>
/// <b><see cref="Declarer"/> 是"这个包为什么在这里"的唯一证据。</b>
/// 同一个包名在安装范围与 profile 范围里可以指向两个不同的目录，判据只能靠
/// "谁声明了它"来复盘——只留 <c>PackageDir</c> 的解析表在出事时什么也说明不了。
/// </remarks>
public sealed record RuntimeResolutionEntry(
    string Name,
    string PackageDir,
    string? Version,
    string Declarer,
    ResolutionScope Scope);

/// <summary>profile 的 <c>node_modules</c> 里指向**外部目录**的一个链接（上游 <c>LinkedRoot</c>）。</summary>
/// <param name="Name">profile 里那一项的包名（含 scope，用 <c>/</c> 分隔）。</param>
/// <param name="RealPath">外部的真实目录。</param>
public sealed record LinkedRoot(string Name, string RealPath);

/// <summary>一次启动的完整包表（上游 <c>RuntimeResolution</c>）。</summary>
/// <remarks>
/// <b>这个对象是不可变的、可以跨线程传的。</b> 上游把它标成 <c>readonly</c> 并逐层
/// <c>Object.freeze</c>，因为 worker 会拿到同一份数据；本仓用只读集合做到同样的事。
/// </remarks>
public class RuntimeResolution
{
    /// <summary>造一份包表。</summary>
    /// <param name="profilesDir">装所有 profile 的那个目录。</param>
    /// <param name="profileDir">当前 profile 目录；只在安装范围时为 <see langword="null"/>。</param>
    /// <param name="localPackageNames">profile 自己 <c>node_modules</c> 里装着的包名。</param>
    /// <param name="entries">安装范围在前、profile 范围在后，按优先级顺序。</param>
    /// <param name="linkedRoots">profile 指向外部目录的链接，按名字排序。</param>
    public RuntimeResolution(
        string profilesDir,
        string? profileDir,
        IReadOnlyList<string> localPackageNames,
        IReadOnlyList<RuntimeResolutionEntry> entries,
        IReadOnlyList<LinkedRoot> linkedRoots)
    {
        ArgumentException.ThrowIfNullOrEmpty(profilesDir);
        ArgumentNullException.ThrowIfNull(localPackageNames);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(linkedRoots);

        ProfilesDir = profilesDir;
        ProfileDir = profileDir;
        // 上游逐层 `Object.freeze`：worker 拿到的是同一份数据，谁都不许改它。
        // 拷一份再包成只读视图，调用方手里的那个列表就与这份表脱钩了。
        LocalPackageNames = new ReadOnlyCollection<string>([.. localPackageNames]);
        Entries = new ReadOnlyCollection<RuntimeResolutionEntry>([.. entries]);
        LinkedRoots = new ReadOnlyCollection<LinkedRoot>([.. linkedRoots]);
    }

    /// <summary>装所有 profile 的那个目录；它的 <c>node_modules</c> 就是拦截层。</summary>
    public string ProfilesDir { get; }

    /// <summary>当前 profile 目录；只在安装范围时为 <see langword="null"/>。</summary>
    public string? ProfileDir { get; }

    /// <summary>profile 自己 <c>node_modules</c> 里装着的包名（Node 会先解析到它们）。</summary>
    public IReadOnlyList<string> LocalPackageNames { get; }

    /// <summary>安装范围在前、profile 范围在后，按优先级顺序。</summary>
    public IReadOnlyList<RuntimeResolutionEntry> Entries { get; }

    /// <summary>profile 指向外部目录的链接，按名字排序。</summary>
    public IReadOnlyList<LinkedRoot> LinkedRoots { get; }
}

/// <summary>
/// 记得自己是从哪几个输入算出来的包表（上游 <c>ProfileRuntimeResolution</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它多出来的唯一能力是"从同样的输入再算一代"。</b> 上游的注释写明：
/// worker 数据里只带那些字段，**输入留在算它的那个线程上**（<c>#source</c> 是私有字段）。
/// 本仓同样把它做成私有只读字段，不进任何序列化路径。
/// </para>
/// <para>
/// <b>重算必须重新读盘，不能留任何"合成层"。</b> <see cref="ComputeLatestResolution"/> 会重新
/// 装载 profile（清单、bundle 选择、装了什么包都重读一遍），所以长驻进程在用户装完插件之后
/// 能拿到新一代的表，而**手上这一份不变**——上一份如果被就地改掉，正在跑的会话的解析结果会变。
/// </para>
/// </remarks>
public sealed class ProfileRuntimeResolution : RuntimeResolution
{
    private readonly string _installAnchor;
    private readonly string _runtimeVersion;
    private readonly string _home;

    /// <summary>造一份记得输入的包表。</summary>
    /// <param name="installAnchor">dsh 安装的 <c>package.json</c> 绝对路径。</param>
    /// <param name="runtimeVersion">算这一代时用的 DSH 版本（重算要用同一个）。</param>
    /// <param name="home">harness home。</param>
    /// <param name="table">算出来的那部分。</param>
    public ProfileRuntimeResolution(
        string installAnchor,
        string runtimeVersion,
        string home,
        RuntimeResolution table)
        : base(table.ProfilesDir, table.ProfileDir, table.LocalPackageNames, table.Entries, table.LinkedRoots)
    {
        ArgumentException.ThrowIfNullOrEmpty(installAnchor);
        ArgumentException.ThrowIfNullOrEmpty(runtimeVersion);
        ArgumentException.ThrowIfNullOrEmpty(home);

        _installAnchor = installAnchor;
        _runtimeVersion = runtimeVersion;
        _home = home;
    }

    /// <summary>算这一代时的安装锚点（只在进程内可见，不进序列化）。</summary>
    internal string InstallAnchor => _installAnchor;

    /// <summary>算这一代时的 DSH 版本（只在进程内可见，不进序列化）。</summary>
    internal string RuntimeVersion => _runtimeVersion;

    /// <summary>算这一代时的 harness home（只在进程内可见，不进序列化）。</summary>
    internal string Home => _home;

    /// <summary>用同样的安装锚点、profile 目录与 home 再算一代（重新读盘）。</summary>
    /// <returns>新一代的包表；**这一份不变**。</returns>
    /// <remarks>
    /// <b>没有 profile 目录时只重算安装范围。</b> 上游用 <c>profileDir === undefined</c> 判，
    /// 而不是"profile 是空的"——一个装了 0 个 bundle 的 profile 仍然要重读它的清单与
    /// <c>node_modules</c>（用户可能刚装了一个包）。
    /// </remarks>
    public ProfileRuntimeResolution ComputeLatestResolution()
    {
        var profile = ProfileDir is null
            ? null
            // 上游在这里硬编码 `loadProfileDirectory('dsh', …)`：重算不带 binName 的上下文。
            : ProfileLoader.LoadProfileDirectory("dsh", ProfileDir, _installAnchor, _runtimeVersion);

        return ProfileResolution.CreateRuntimeResolution(_installAnchor, _runtimeVersion, profile, _home);
    }
}
