namespace Dsh.Boot.AppBoot;

using System.Collections.Generic;
using System.Text.RegularExpressions;
using Dsh.AtomicWrite;
using Dsh.Config;
using Dsh.Semver;

/// <summary>
/// profile 目录里那份"兼容性许可"文件（上游 <c>profile-compatibility.ts</c>）：
/// 精确的 <c>包名@版本</c> → 允许它跑在哪些**精确**的 dsh 版本上。
/// </summary>
/// <remarks>
/// <para>
/// <b>它为什么是一份独立文件，而不是写在清单或补丁里。</b> 上游的注释就一句
/// （"neither package manifests nor Cordis patches carry grants"）：许可必须有独立生命周期。
/// 写在清单里，插件自己一升级就把它覆盖掉了；写在补丁里，补丁是"配置合成"的产物、
/// 会被重新生成。用户按下"我知道风险"时给出的授权，是**人的决定**，只能存在它自己的地方。
/// </para>
/// <para>
/// <b>读坏了不能把 profile 弄成不可用。</b> 这是这一层最反直觉的一条：文件读不出来、不是
/// JSON、形状不对，一律等于"没有任何豁免"＋一条告警，而不是抛。理由是坏文件是可预期的
/// （用户手改过、半途拷贝过），而"因为一个坏文件，所有插件都不许跑"会把一个语法错误变成
/// 一次装不起来。真正需要抛的地方只有一个：**写**的时候（上游 <c>setProfileVersionExemption</c>
/// 拒绝在读者拒收过的文件上改写，否则会把用户的内容抹掉）。
/// </para>
/// <para>
/// <b>豁免里的版本必须是"规范写法"。</b> <c>semver.parse</c> 会 trim、会接受 <c>v</c> 前缀、
/// 会接受 <c>=</c>，所以"能解析"远不等于"是规范写法"：<c>v1.2.3</c>、<c> 1.2.3</c>、
/// <c>^1.2.3</c>（这是范围）都能被解析或半解析。判定方式是拿**原始串**和
/// <c>parse</c> 归一化后的结果逐字比——<see cref="SemVer.Version"/> 不含构建元数据，
/// 所以构建元数据要自己拼回去再比。
/// </para>
/// </remarks>
public static partial class ProfileCompatibility
{
    /// <summary>这份文件的文件名（上游 <c>PROFILE_COMPATIBILITY_FILENAME</c>）。</summary>
    public const string FileName = "compatibility.json";

    /// <summary>
    /// npm 会接受的包名（含 scope）：<c>^(?:@[a-z0-9][a-z0-9._-]*/)?[a-z0-9][a-z0-9._-]*$</c>。
    /// </summary>
    /// <remarks>
    /// ⚠️ 两端锚定用 <c>\A</c> / <c>\z</c> 而不是 <c>^</c> / <c>$</c>：.NET 的 <c>$</c>
    /// 还匹配"末尾换行之前"，于是 <c>"plugin\n"</c> 在 <c>^...$</c> 下**通过**，
    /// 而 JS 的 <c>$</c>（无 <c>m</c> 标志）不通过。这一个字符的差就是"能不能用一个
    /// 尾部换行把非法包名混进去"。
    /// </remarks>
    [GeneratedRegex(@"\A(?:@[a-z0-9][a-z0-9._-]*/)?[a-z0-9][a-z0-9._-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex PackageName();

    /// <summary>一份 profile 的兼容性文件当前授权了什么、以及它哪里坏了。</summary>
    public sealed class Snapshot
    {
        internal Snapshot(
            System.Collections.Generic.OrderedDictionary<string, IReadOnlyList<string>> exemptions,
            IReadOnlyList<string> warnings,
            bool rewritable)
        {
            Exemptions = exemptions;
            Warnings = warnings;
            Rewritable = rewritable;
        }

        /// <summary>被接受的精确 <c>包名@版本</c> → 允许的 DSH 版本（按文件里的顺序）。</summary>
        public System.Collections.Generic.OrderedDictionary<string, IReadOnlyList<string>> Exemptions { get; }

        /// <summary>人能读的问题清单；一条都没有时表示每条记录都被接受了。</summary>
        public IReadOnlyList<string> Warnings { get; }

        /// <summary>
        /// 这个文件里**没有**任何被读者拒收的内容，因此一次授权/撤销可以安全改写它。
        /// 为 <see langword="false"/> 时改写会丢掉用户手写的内容，只能让用户自己修。
        /// </summary>
        public bool Rewritable { get; }
    }

    /// <summary>
    /// 一个版本串是不是**规范写法**的精确版本（可带预发布与构建元数据）。
    /// </summary>
    /// <param name="value">待判定的串。</param>
    /// <returns>规范 → <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>判的是"逐字相等"，不是"能解析"。</b> 上游这条函数是整个豁免机制的闸门：
    /// 一个写成范围（<c>^1.2.3</c>）、带前缀（<c>v1.2.3</c>）或带空白的键如果被当成
    /// "精确版本"，那次授权就会覆盖到用户根本没指定的版本上——授权范围被悄悄放大，
    /// 而文件里看上去一切正常。
    /// </remarks>
    public static bool IsExactVersion(string? value)
    {
        if (SemVer.TryParse(value) is not { } parsed || value is null) return false;

        // `value === `${parsed.version}${parsed.build.length === 0 ? '' : `+${parsed.build.join('.')}`}``
        return string.Equals(value, parsed.Build.Count == 0
            ? parsed.Version
            : $"{parsed.Version}+{string.Join('.', parsed.Build)}", StringComparison.Ordinal);
    }

    /// <summary>
    /// 校验一次显式豁免的两个身份，但**不授予**它（上游 <c>validatePluginVersionExemption</c>）。
    /// </summary>
    /// <param name="packageVersion">精确的 npm <c>包名@版本</c>，绝不是安装规格或范围。</param>
    /// <param name="runtimeVersion">精确的 DSH 版本，含预发布与构建元数据。</param>
    /// <exception cref="InvalidOperationException">任一身份不是规范写法。</exception>
    public static void ValidateVersionExemption(string packageVersion, string runtimeVersion)
    {
        ArgumentNullException.ThrowIfNull(packageVersion);
        ArgumentNullException.ThrowIfNull(runtimeVersion);

        // `lastIndexOf('@')`：scope 名字自己带一个 `@`，只有**最后一个**才是分隔符。
        // `sep <= 0` 同时挡掉"没有 @"与"@ 在开头"（`@scope/plugin` 自身没有版本）。
        var separator = packageVersion.LastIndexOf('@');
        if (separator <= 0
            || !PackageName().IsMatch(packageVersion[..separator])
            || !IsExactVersion(packageVersion[(separator + 1)..])
            || !IsExactVersion(runtimeVersion))
        {
            throw new InvalidOperationException(
                "Version exemptions require an exact npm package-name@version and an exact DSH runtime version");
        }
    }

    /// <summary>
    /// 读一个 profile 的兼容性文件；不加载任何插件（上游 <c>readProfileCompatibility</c>）。
    /// </summary>
    /// <param name="profileDir">profile 目录的绝对路径。</param>
    /// <returns>被接受的豁免与全部问题；没有清单回退。</returns>
    public static Snapshot Read(string profileDir)
    {
        ArgumentException.ThrowIfNullOrEmpty(profileDir);

        var filename = Path.Join(profileDir, FileName);

        string text;
        try
        {
            text = File.ReadAllText(filename);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            // **只有"这个文件不存在"算没有这一层**（含父目录都不存在的情形，
            // Node 对这两种都给 ENOENT）。同名**目录**必须走下面的 unreadable——
            // `ReadAllText` 在 Windows 上对它抛 UnauthorizedAccessException，
            // 把它当成"没有文件"会让一个坏掉的 profile 静默变成"什么都能装"。
            return new Snapshot(EmptyExemptions(), [], rewritable: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Unreadable(filename, $"cannot be read ({error.Message})");
        }

        object? value;
        try
        {
            value = JsonConfig.Load(text);
        }
        catch (FormatException error)
        {
            return Unreadable(filename, $"is not valid JSON ({error.Message})");
        }

        if (value is not IReadOnlyDictionary<string, object?> records)
        {
            return Unreadable(filename, "must map exact package@version keys to DSH version lists");
        }

        var exemptions = EmptyExemptions();
        var warnings = new List<string>();
        foreach (var (key, declared) in records)
        {
            var separator = key.LastIndexOf('@');
            if (separator <= 0
                || !PackageName().IsMatch(key[..separator])
                || !IsExactVersion(key[(separator + 1)..]))
            {
                warnings.Add($"{filename}: {JsJsonText.Quote(key)} is not an exact package-name@version key; the record is ignored");
                continue;
            }

            if (!IsVersionList(declared, out var versions))
            {
                // 注意这一条**不加引号**（上游就是这样）：键本身刚被验过是规范写法，
                // 不需要再标出边界。
                warnings.Add($"{filename}: {key} must contain a list of exact DSH versions; the record is ignored");
                continue;
            }

            exemptions[key] = versions;
        }

        return new Snapshot(exemptions, warnings, warnings.Count == 0);
    }

    /// <summary>只读一个 profile 里被接受的那些豁免（上游 <c>readProfileVersionExemptions</c>）。</summary>
    /// <param name="profileDir">profile 目录的绝对路径。</param>
    /// <returns>精确 <c>包名@版本</c> → 允许的 DSH 版本。</returns>
    public static System.Collections.Generic.OrderedDictionary<string, IReadOnlyList<string>> ReadVersionExemptions(
        string profileDir) => Read(profileDir).Exemptions;

    /// <summary>写入用的权限位：只有属主可读写（上游 <c>mode: 0o600</c>）。</summary>
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>
    /// 落盘一次「知情授权」或「撤销」（上游 <c>setProfileVersionExemption</c>）。
    /// </summary>
    /// <param name="profileDir">profile 目录；本函数不创建也不改写任何清单。</param>
    /// <param name="packageVersion">精确的清单 <c>包名@版本</c>。</param>
    /// <param name="runtimeVersion">精确的 DSH 版本；**授权**必须点名当前运行时，撤销可以点名历史版本。</param>
    /// <param name="enabled">授权（<see langword="true"/>）还是撤销。</param>
    /// <param name="acceptRisk">授权必须显式承认真实风险（<c>--accept-risk</c>）。</param>
    /// <param name="currentRuntimeVersion">这个应用**正在跑的** DSH 版本。
    /// 上游是 <c>getDshRuntimeVersion()</c>（读模块旁边的 <c>package.json</c>）；本仓没有与上游同步的版本号，
    /// 所以由调用方给（同 <see cref="PluginCompatibility.Evaluate"/>，见 <c>C183</c>）。</param>
    /// <param name="fileSystem">文件系统接缝；省略用真实磁盘。</param>
    /// <returns>原子写完成的时候。已有的插件实例不会被这次调用重新加载。</returns>
    /// <exception cref="InvalidOperationException">身份不规范、没有明确承认风险、运行时过期，
    /// 或者读者拒收过这个文件（那种情况下改写会把用户手写的内容抹掉，只能让用户自己修）。</exception>
    /// <remarks>
    /// <para>
    /// <b>校验全部发生在建目录与取锁之前。</b> 顺序即契约：先身份、再风险、再运行时新鲜度。
    /// 把它们挪到锁里面，一次"没承认风险"的调用会先建出目录、再抢一次锁，最后才拒绝——
    /// 外面看到的还是同一个异常，但磁盘上多了一个空 profile 目录和一个刚被删掉的锁文件。
    /// </para>
    /// <para>
    /// <b>读取必须发生在锁里面。</b> 授权是"读当前状态 → 合并 → 原子替换"，读在锁外就等于
    /// 用一份可能已经过期的快照覆盖别人的写入——两个并发授权会丢掉其中一个。
    /// </para>
    /// <para>
    /// <b>撤销允许点历史版本，授权不允许。</b> 撤销一条老版本上的授权是清理动作，
    /// 它不需要那个版本还在跑；而授权一条**不是当前运行时**的版本等于悄悄扩大适用范围
    /// （那个版本上从没验证过），所以只有它是"必须点名当前运行时"。
    /// </para>
    /// </remarks>
    public static async Task SetVersionExemptionAsync(
        string profileDir,
        string packageVersion,
        string runtimeVersion,
        bool enabled,
        bool acceptRisk,
        string currentRuntimeVersion,
        IAtomicFileSystem? fileSystem = null)
    {
        ValidateVersionExemption(packageVersion, runtimeVersion);

        if (enabled && !acceptRisk)
        {
            throw new InvalidOperationException(
                "Incompatible plugins may cause crashes or data loss. To grant this exact-version exemption, "
                + "explicitly acknowledge the risk with --accept-risk (acceptRisk: true).");
        }

        if (enabled && !string.Equals(runtimeVersion, currentRuntimeVersion, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Cannot approve DSH {runtimeVersion}: this application runs DSH {currentRuntimeVersion}. "
                + $"Use --dsh-version {currentRuntimeVersion}.");
        }

        ArgumentException.ThrowIfNullOrEmpty(profileDir);

        // 建目录也要走接缝：锁文件在目录里，所以这一步必须发生在取锁之前——
        // 而"发生在取锁之前"只有让接缝看见 mkdir 才判得出来（`Dsh.AtomicWrite` 的接缝原则）。
        (fileSystem ?? PhysicalFileSystem.Instance).CreateDirectory(profileDir, mode: null);

        var filename = Path.Join(profileDir, FileName);

        // 锁是 `compatibility.json.lock`：锁的是**这份文件**，不是目录。
        _ = await AtomicFile.WithFileLockAsync(
            filename,
            async () =>
            {
                var current = Read(profileDir);
                if (!current.Rewritable)
                {
                    // 改写会把用户手写、而读者没看懂的那些内容抹掉。这里唯一正当的处置是拒绝，
                    // 并把"要修什么"原样带出去。
                    throw new InvalidOperationException(
                        $"{FileName} must be repaired before exemptions change:\n{string.Join('\n', current.Warnings)}");
                }

                var exemptions = current.Exemptions;
                var versions = exemptions.TryGetValue(packageVersion, out var existing) ? existing : [];
                if (enabled)
                {
                    // `[...new Set([...versions, runtimeVersion])]`：保留原有顺序、**不重复**追加。
                    var next = new List<string>(versions.Count + 1);
                    foreach (var version in versions) next.Add(version);
                    if (!next.Contains(runtimeVersion, StringComparer.Ordinal)) next.Add(runtimeVersion);
                    exemptions[packageVersion] = next;
                }
                else
                {
                    var retained = new List<string>(versions.Count);
                    foreach (var version in versions)
                    {
                        if (!string.Equals(version, runtimeVersion, StringComparison.Ordinal)) retained.Add(version);
                    }

                    // 撤光了就删掉整条记录：留着空列表等于宣称"这个插件被批准过"。
                    if (retained.Count == 0) exemptions.Remove(packageVersion);
                    else exemptions[packageVersion] = retained;
                }

                await AtomicFile
                    .WriteFileAtomicAsync(
                        filename, Render(exemptions), new WriteFileOptions { Mode = OwnerOnly }, fileSystem)
                    .ConfigureAwait(false);

                return true;
            },
            fileSystem: fileSystem).ConfigureAwait(false);
    }

    /// <summary>把豁免表渲染成 <c>JSON.stringify(exemptions, undefined, 2) + '\n'</c>。</summary>
    /// <remarks>
    /// 值是 <see cref="object"/> 树而不是 <c>IReadOnlyList&lt;string&gt;</c>：<see cref="JsonConfig.Dump"/>
    /// 只认 <c>IEnumerable&lt;KeyValuePair&lt;string, object?&gt;&gt;</c>（`KeyValuePair` 不能协变），
    /// 直接丢一个 <c>OrderedDictionary&lt;string, IReadOnlyList&lt;string&gt;&gt;</c> 进去会被当成
    /// 普通序列、每个条目走 <c>ToString()</c>——写出来是一堆 `[key, value]` 的字符串。
    /// </remarks>
    private static string Render(System.Collections.Generic.OrderedDictionary<string, IReadOnlyList<string>> exemptions)
    {
        var tree = new OrderedDictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, versions) in exemptions)
        {
            tree[key] = new List<string>(versions);
        }

        // 换行是 `\n` 且**末尾带一个**（上游 `+ '\n'`）：`JsonConfig.Dump` 内部已固定 `NewLine = "\n"`。
        return JsonConfig.Dump(tree) + "\n";
    }

    private static bool IsVersionList(object? value, out IReadOnlyList<string> versions)
    {
        versions = [];

        // 空列表是**合法**的："这个插件曾经被批准过一个版本，后来撤掉了"与
        // "这个插件从没被批准过"在这份文件里要能区分（撤销就是删掉哪一项，
        // 全撤光了这一条记录还在，除非被显式删掉）。
        if (value is not IReadOnlyList<object?> rows) return false;

        var result = new List<string>(rows.Count);
        foreach (var row in rows)
        {
            if (row is not string version || !IsExactVersion(version)) return false;
            result.Add(version);
        }

        versions = result;
        return true;
    }

    private static Snapshot Unreadable(string filename, string reason) => new(
        EmptyExemptions(),
        [$"{filename} {reason}; treating the profile as having no exemptions"],
        rewritable: false);

    private static System.Collections.Generic.OrderedDictionary<string, IReadOnlyList<string>> EmptyExemptions() =>
        new(StringComparer.Ordinal);
}
