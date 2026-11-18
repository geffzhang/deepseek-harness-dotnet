namespace Dsh.Infra;

/// <summary>
/// 一次安装要传给包管理器的目标（上游 <c>MarketInstallTarget</c>）。
/// </summary>
/// <param name="Spec">安装规格串（npm 是 <c>name@version</c>，git 是钉到 commit 的 URL）。</param>
/// <param name="Registry">要先问的 registry；版本自己点名了才有。</param>
public sealed record MarketInstallTarget(string Spec, string? Registry = null);

/// <summary>
/// 插件市场的一个版本来源（上游 <c>MarketSource</c> 的两支）。
/// </summary>
public abstract record MarketSource
{
    private MarketSource()
    {
    }

    /// <summary>npm 上的一个包版本。</summary>
    /// <param name="Registry">
    /// http(s) registry 地址；**缺席表示装包客户端自己配置的那个**。
    /// </param>
    public sealed record Npm(string? Registry = null) : MarketSource;

    /// <summary>Git 仓库里的一个提交。</summary>
    /// <param name="Url">规范的 https 仓库地址，**不含凭据、查询串与片段**。</param>
    /// <param name="Commit">小写 40 位十六进制的提交 SHA。</param>
    /// <param name="Path">相对 POSIX 包目录；**缺席表示仓库根**。</param>
    public sealed record Git(string Url, string Commit, string? Path = null) : MarketSource;
}

/// <summary>
/// 插件市场索引里的一次版本条目（上游 <c>MarketVersion</c> 里本片用到的两个字段）。
/// </summary>
/// <param name="Version">这个版本的版本号。</param>
/// <param name="Source">它的来源。</param>
public sealed record MarketVersion(string Version, MarketSource Source);

/// <summary>
/// 从一次版本条目派生安装目标（上游
/// <c>packages/util/plugin-market-index/src/index.ts</c> 的 <c>marketInstallTarget</c>，
/// 15 行 1 个纯函数；判据 <c>tests/index.spec.ts</c> 的两条 <c>pins …</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> 同文件另一个导出 <c>parseMarketIndex</c>（442 行字段级校验、约 14 条判据）
/// **留后**——它是索引结构校验器，单片塞不下。本片只落这个 <b>15 行的字符串派生</b>。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>MarketInstallTarget</c>／<c>MarketSource</c>／<c>MarketVersion</c>
/// 零引用。（本片开始时**差点重复落地 `util/values` 整包**——`WeakMapWithValues` 与
/// <c>PartialArguments</c> 早已落过，是我判重时搜错了名字。教训记在账本里。）
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b> 上游 <c>source</c> 是可判别联合
/// （<c>{type:'npm'}</c> / <c>{type:'git'}</c>）→ 本仓同上一格的写法：抽象记录 ＋ 两个 sealed 派生。
/// 上游 <c>Pick&lt;MarketVersion,'version'|'source'&gt;</c> → <see cref="MarketVersion"/> 完整记录
/// （判据构造时给两个字段，与上游同形）。
/// </para>
/// <para>
/// <b>⚠️ 两条容易写错的规则：</b>
/// </para>
/// <list type="number">
/// <item>
/// <b>git 地址已以 <c>.git</c> 结尾时不再重复追加。</b> 上游是
/// <c>url.endsWith('.git') ? url : `${url}.git`</c>；无条件追加会产出
/// <c>r.git.git</c>，而那个 URL 在某些主机上仍能解析——**失败会推迟到 clone 时**。
/// </item>
/// <item>
/// <b><c>path</c> 用 <c>&amp;path:/</c> 拼在 <c>#commit</c> 之后，不是 <c>?</c> 也不是 <c>#</c>。</b>
/// 那是 pnpm 的 git 依赖语法；写错位置会让整串被当成一个 commit 名。
/// </item>
/// </list>
/// </remarks>
public static class MarketInstallTargets
{
    /// <summary>
    /// 构造安装「一个确切版本」所需的参数：npm 是 <c>name@version</c>，
    /// git 是钉到 commit 的 <c>git+https</c> URL（带包目录时追加 pnpm 的 <c>path:</c> 参数）。
    /// </summary>
    /// <param name="name">插件的包名。</param>
    /// <param name="version">那个插件的一个已校验版本。</param>
    /// <returns>安装规格串，以及（当版本点名了 registry 时）要先问的 registry。</returns>
    public static MarketInstallTarget For(string name, MarketVersion version)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(version);

        return version.Source switch
        {
            MarketSource.Npm npm => new MarketInstallTarget(
                $"{name}@{version.Version}",
                npm.Registry),

            MarketSource.Git git => new MarketInstallTarget(GitSpec(git, version.Version)),

            _ => throw new ArgumentOutOfRangeException(
                nameof(version),
                version.Source,
                "market source kind is not a declared value"),
        };
    }

    /// <summary>拼一个 git 安装规格（上游那段三元表达式）。</summary>
    /// <param name="git">git 来源。</param>
    /// <param name="unusedVersion">版本号——git 规格里**不用**它（上游同样不用）。</param>
    /// <returns><c>git+&lt;repo&gt;.git#&lt;commit&gt;[&amp;path:/&lt;dir&gt;]</c>。</returns>
    /// <remarks>
    /// <b>⚠️ 版本号不参与 git 规格。</b> 上游的 git 分支只读 <c>url</c>／<c>commit</c>／<c>path</c>，
    /// <c>version</c> 一个字都没用——判据里两档都传 <c>1.0.0</c> 且期望值里没有它，正是这个意思。
    /// </remarks>
    private static string GitSpec(MarketSource.Git git, string unusedVersion)
    {
        _ = unusedVersion;

        var repository = git.Url.EndsWith(".git", StringComparison.Ordinal) ? git.Url : $"{git.Url}.git";
        var path = git.Path is null ? string.Empty : $"&path:/{git.Path}";
        return $"git+{repository}#{git.Commit}{path}";
    }
}
