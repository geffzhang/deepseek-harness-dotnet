namespace Dsh.Boot.AppBoot;

using Dsh.Config;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Loader;

/// <summary>
/// 根 <c>cordis:include</c> 那一行：算它的配置、装内置插件、建它（上游 <c>mountRootInclude</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么这一行要特殊对待。</b> 其余所有行都来自配置文件；这一行<b>就是</b>"那个配置文件"本身，
/// 由启动器自己捏出来。于是它有几个别处不需要的性质：
/// </para>
/// <list type="bullet">
/// <item><description><b>id 是钉死的 <c>include</c>，不是随机 id。</b> 上游注释写得很直白：
/// 它的 id 出现在 Loader 的失败链里，随机 id 会让启动诊断每次都不一样（快照夹具跟着抖）。
/// 本仓同理——<see cref="StartupAudit"/> 会把未激活的行逐条报出去，其中就可能出现这个 id。</description></item>
/// <item><description><b>准入必须在它 import 任何东西之前做完。</b> 被拒的行如果先被加载一遍再删掉，
/// 后果不是报错，是"被禁的插件跑了一次"——副作用已经发生，日志里只留一条"跳过"。</description></item>
/// <item><description><b>它下面那些行的解析源可以与别处不同</b>（连嵌套 include 一起——上游换的是整个
/// 内置插件类，不是"根那一行"的属性）。这就是
/// <see cref="RootIncludeMountOptions.HostPlugins"/>；见 <see cref="HostResolvedPlugins"/>。</description></item>
/// </list>
/// </remarks>
public static class RootInclude
{
    /// <summary>根 include 行的 id（上游钉死成 <c>'include'</c>）。</summary>
    public const string Id = "include";

    /// <summary>根 include 行的插件名。</summary>
    public const string PluginName = EntryFileTree.PluginName;

    /// <summary>配置文件所在目录的 <c>baseUrl</c>（以分隔符结尾的 file URL）。</summary>
    /// <param name="absoluteConfigPath">配置文件的绝对路径。</param>
    /// <returns>目录的 file URL，带尾分隔符。</returns>
    /// <remarks>
    /// <b>两个用处，必须是同一个值。</b> 一是作为 <see cref="CompatibilityPreflight.PrepareProfilePatches"/>
    /// 的 <c>parentUrl</c>（准入判定里"这条相对模块名指着谁"的基准），
    /// 二是 <see cref="EntryFileTree"/> 自己覆盖 <see cref="Context.BaseUrl"/> 时算的那个值。
    /// 两边各写一份的话，准入判的和实际加载的可能是两个目录——而这类偏差不会报错。
    /// </remarks>
    public static string BaseUrl(string absoluteConfigPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(absoluteConfigPath);

        var full = Path.GetFullPath(absoluteConfigPath);
        return EntryFileTree.ToBaseUrl(Path.GetDirectoryName(full));
    }

    /// <summary>造根 include 那一行的声明。</summary>
    /// <param name="absoluteConfigPath">配置文件的绝对路径。</param>
    /// <param name="prepared">准入之后要挂上去的补丁层；为空或空表表示不带 <c>patches</c>。</param>
    /// <returns>可以直接交给 <see cref="EntryTree.CreateAsync"/> 的声明。</returns>
    /// <exception cref="ArgumentException">路径为空。</exception>
    /// <remarks>
    /// <para>
    /// <b>空表不带 <c>patches</c> 这个键，而不是带一个空数组。</b> 上游写的是
    /// <c>...(prepared.length > 0 ? { patches: prepared } : {})</c>。两者的差别在
    /// <see cref="EntryFileTreeOptions"/> 上是 <see langword="null"/> 与空表——
    /// 而 <see cref="EntryFileTree"/> 读配置时"没有补丁层"与"有一层什么都不做的补丁"
    /// 走的是两条路（后者会真的去跑一遍 <c>EntryPatcher.Apply</c> 并产生告警）。
    /// </para>
    /// <para>
    /// <b>路径在进 <c>config</c> 之前先归一。</b> 上游的 <c>pathToFileURL</c> 顺手做了这件事
    /// （<c>./a/../b.yml</c> 变成绝对 URL），所以本仓也要做：这个值会参与"HMR 时配置变了没有"
    /// 的比对，两次启动写进去的字符串形态不同会让它每次都判"变了"。
    /// </para>
    /// </remarks>
    public static EntryOptions Build(string absoluteConfigPath, IReadOnlyList<PatchOptions>? prepared)
    {
        ArgumentException.ThrowIfNullOrEmpty(absoluteConfigPath);

        return new EntryOptions
        {
            Id = Id,
            Name = PluginName,
            Config = new EntryFileTreeOptions
            {
                Path = Path.GetFullPath(absoluteConfigPath),
                Patches = prepared is { Count: > 0 } ? prepared : null,
            },
        };
    }

    /// <summary>装内置插件、算准入、建根 include 行并返回那一条节点。</summary>
    /// <param name="loader">已挂上 <c>loader</c> 服务的树。</param>
    /// <param name="files">文件系统。</param>
    /// <param name="clock">时钟。</param>
    /// <param name="options">参数。</param>
    /// <returns>根 include 节点；<b>建的过程中整棵树被拆掉</b>时为 <see langword="null"/>。</returns>
    /// <exception cref="InvalidOperationException">插件表不可写（不是 <see cref="PluginTable"/>）。</exception>
    /// <remarks>
    /// <para>
    /// <b>四步的顺序是契约，每一条都有一个会静默出错的后果。</b>
    /// </para>
    /// <list type="number">
    /// <item><description><b>先装两个内置插件，再建行。</b> 建行要解析 <c>cordis:include</c> 这个
    /// <b>名字</b>——表里没有它，报出来的是"这个插件解析不到"，看起来像配置写错了。
    /// <c>cordis:group</c> 一起装是上游的理由：一个 agent 预设可能在别处，它写的组行
    /// <c>cordis:group</c> 也得有人认。</description></item>
    /// <item><description><b>先算准入，再建行。</b> 顺序反了不会报错：被拒的行已经加载过一遍。</description></item>
    /// <item><description><b>建行之后重新问一次 <c>loader</c> 服务。</b> 上游
    /// <c>ctx.get('loader')</c> 可能给 <c>undefined</c>：建行的 <c>await</c> 期间某个 surface
    /// 把整棵树拆了，服务随之撤销。此时<b>返回 <see langword="null"/>，不抛</b>——
    /// 这不是故障，是"启动还没完成就已经在拆"。</description></item>
    /// <item><description><b>只返回节点，不另存一份影子表。</b> 上游用
    /// <c>bootstrapIncludes: WeakMap&lt;Context, Entry&gt;</c> 记住它，因为 HMR 要"从上下文把它取回来"；
    /// 本仓由调用方拿着这个返回值往下传（<see cref="StartupAudit.AuditAsync"/> 的
    /// <c>bootstrapInclude</c> 参数就是这么来的）。多一份影子表等于多一个会不同步的地方。</description></item>
    /// </list>
    /// </remarks>
    public static async Task<Entry?> MountAsync(
        Loader loader,
        IFileSystem files,
        IClock clock,
        RootIncludeMountOptions options)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(options);

        // 上游改的是 `ctx.loader.builtins.include`（一张可写的表）。本仓要同样的东西：
        // `IPluginSource` 是只读的解析面，`PluginTable` 才是那张能写的表。
        if (loader.Plugins is not PluginTable builtins)
        {
            throw new InvalidOperationException(
                "root include requires a writable plugin table (PluginTable)");
        }

        var includeSource = options.HostPlugins is null
            ? null
            : new HostResolvedPlugins(builtins, options.HostPlugins);

        builtins.Register(EntryFileTree.PluginName, EntryFileTree.Define(files, clock, includeSource));
        builtins.Register(Group.PluginName, Group.Define());

        var parentUrl = BaseUrl(options.ConfigPath);
        var prepared = CompatibilityPreflight.PrepareProfilePatches(
            options.Profile,
            options.Patches,
            parentUrl,
            options.Manifests,
            options.BinName,
            options.Write);

        var includeId = await loader.CreateAsync(Build(options.ConfigPath, prepared)).ConfigureAwait(false);

        // 上游：`const loader = ctx.get('loader'); if (loader === undefined) return undefined`。
        // 问的是"服务还在不在"，不是"我刚才手里那个对象还能不能用"——后者永远在。
        return loader.Context.Get<Loader>(Loader.ServiceName, strict: false) is null
            ? null
            : loader.Resolve(includeId);
    }
}

/// <summary>建根 include 行时用得上的参数（上游那几个位置参数）。</summary>
public sealed record RootIncludeMountOptions
{
    /// <summary>配置文件的绝对路径。</summary>
    public required string ConfigPath { get; init; }

    /// <summary>启动时要挂上去的补丁层（会先过准入）。</summary>
    public IReadOnlyList<PatchOptions> Patches { get; init; } = [];

    /// <summary>当前 profile；为空表示这不是一次 profile 启动（准入对非 profile 组合没有意见）。</summary>
    public ProfileContext? Profile { get; init; }

    /// <summary>包清单查询；为空时准入不判 <c>engines</c> 与 peers。</summary>
    public PackageManifestLookup? Manifests { get; init; }

    /// <summary>
    /// 安装宿主提供的插件源（上游的 <c>bareModuleBaseUrl</c>）；为空表示根 include 与嵌套 include
    /// 用同一张表。
    /// </summary>
    public IPluginSource? HostPlugins { get; init; }

    /// <summary>诊断前缀（上游默认 <c>dsh</c>）。</summary>
    public string BinName { get; init; } = "dsh";

    /// <summary>告警去处；为空写标准错误。</summary>
    public Action<string>? Write { get; init; }
}
