namespace Dsh.Loader;

using Dsh.Cordis;

/// <summary>
/// 裸包名交给安装宿主、其余留给树自己的表（上游 <c>HostResolvedRootInclude.import()</c> 的策略）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它服务的场景只有一个：打包后的运行时。</b> 一个"安装好"的 dsh 把依赖装在自己的目录里，
/// 而用户的配置文件可能整份在别处（profile 目录）。配置里写的 <c>some-plugin</c> 该按安装宿主找，
/// 而 <c>./local.mjs</c> 该按配置文件所在目录找——后者是"配置文件旁边的东西"，
/// 前者是"这个程序带的东西"，两者的锚点本来就不同。
/// </para>
/// <para>
/// <b>判定用的是原始名字，不是转换后的说明符。</b> 上游先算
/// <c>const specifier = isAbsolute(name) ? pathToFileURL(name).href : name</c>，然后才
/// <c>if (name.startsWith('.') || name.startsWith('cordis:'))</c>——注意判的是 <c>name</c>。
/// 于是一条绝对路径（<c>E:\plugins\a.dll</c>，不以 <c>.</c> 开头）<b>走宿主一侧</b>，
/// 只是先被转成了 file URL。反过来写成"绝对路径走树自己"是很容易犯、而且看不出来的错：
/// 本机的绝对路径在树表里当然找不到，症状是"插件解析不到"，看起来像配置写错了。
/// </para>
/// <para>
/// <b><c>cordis:</c> 走树自己的表是必须的。</b> 那两个内置插件（<c>cordis:include</c> /
/// <c>cordis:group</c>）从来没有磁盘上的包，问宿主也问不到。
/// </para>
/// <para>
/// <b>上游还有一条兜底，本仓没有对应物。</b> 上游写
/// <c>if (internal === undefined) return super.import(specifier, …)</c>——那是给"没有内部
/// 加载器的嵌入宿主"留的退路。本仓的对应物在调用方：<b>没有宿主源就根本不装这层装饰</b>
/// （<c>RootInclude.MountAsync</c> 的 <c>HostPlugins</c> 为空时传 <c>null</c>）。
/// 装一个"永远退回"的装饰器与不装，行为一样但多一个要维护的分支。
/// </para>
/// </remarks>
public sealed class HostResolvedPlugins : IPluginSource
{
    private readonly IPluginSource _ambient;
    private readonly IPluginSource _host;

    /// <summary>创建组合源。</summary>
    /// <param name="ambient">树自己的表（相对名与 <c>cordis:</c> 内置插件从这里来）。</param>
    /// <param name="host">安装宿主提供的源（裸包名与绝对路径从这里来）。</param>
    public HostResolvedPlugins(IPluginSource ambient, IPluginSource host)
    {
        ArgumentNullException.ThrowIfNull(ambient);
        ArgumentNullException.ThrowIfNull(host);

        _ambient = ambient;
        _host = host;
    }

    /// <summary>树自己的表。</summary>
    public IPluginSource Ambient => _ambient;

    /// <summary>安装宿主提供的源。</summary>
    public IPluginSource Host => _host;

    /// <inheritdoc />
    public ValueTask<Plugin> ResolveAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        return IsAmbient(name)
            ? _ambient.ResolveAsync(name, cancellationToken)
            : _host.ResolveAsync(name, cancellationToken);
    }

    /// <summary>这个名字该由树自己的表解析吗。</summary>
    /// <param name="name">原始插件名（不是转换后的说明符）。</param>
    /// <returns>该由树自己解析则为 <see langword="true"/>。</returns>
    /// <remarks>
    /// 大小写敏感（<see cref="StringComparison.Ordinal"/>）：上游 <c>startsWith('cordis:')</c>
    /// 是逐字比较，<c>CORdis:group</c> 不是内置插件。
    /// </remarks>
    private static bool IsAmbient(string name) =>
        name.StartsWith('.') || name.StartsWith("cordis:", StringComparison.Ordinal);
}
