namespace Dsh.Boot.AppBoot;

using Dsh.Config;
using Dsh.Loader;

/// <summary>
/// "这个名字对应的包清单在哪"的接缝（上游 <c>ctx.get('pluginPackages').packageOf(specifier, parentURL)</c>）。
/// </summary>
/// <param name="specifier">模块名。</param>
/// <param name="parentUrl">解析基准（<c>file:///…</c>）。</param>
/// <returns><c>package.json</c> 的路径；这个宿主不认识这个名字时为 <see langword="null"/>。</returns>
/// <remarks>
/// <para>
/// <b>为什么是委托而不是"从上下文取服务"。</b> 上游这一句是 <c>ctx.get('pluginPackages')</c>，
/// 而 <c>Dsh.Boot.AppBoot</c> 这个工程刻意不引用 Cordis（见 csproj 的注释：它只认
/// <c>Dsh.Config</c> / <c>Dsh.Loader</c> / <c>Dsh.HomePaths</c> / <c>Dsh.Semver</c> / <c>Dsh.AtomicWrite</c>）。
/// 把"包表"变成入参，装载器的接线处（将来 <c>mountRootInclude</c> / <c>runProfile</c>）只需要
/// 一行 <c>name => table.PackageOf(name, base)?.ManifestPath</c>，而这一片可以在没有任何运行时的
/// 情况下被逐条判定。
/// </para>
/// <para>
/// <b>传 <see langword="null"/> 不是"没有包表就跳过判定"，而是"退回到目录扫描"</b>——
/// 上游的分支是 <c>packages === undefined</c> 才走 <c>createRequire(...).resolve.paths</c>，
/// 有包表但认不出名字时**不**走那条路。两种情形在本仓都有对应实现，见
/// <see cref="CompatibilityPreflight"/> 的 <c>ManifestOf</c>。
/// </para>
/// </remarks>
public delegate string? PackageManifestLookup(string specifier, string? parentUrl);

/// <summary>
/// 拒收一行时的报告去处（上游 <c>DenialReporter</c>）。
/// </summary>
/// <param name="row">被拒收的行（<see cref="EntryOptions.Disabled"/> 已置 <see langword="true"/>）。</param>
/// <param name="reason">原因，作为整行诊断的尾部。</param>
public delegate void DenialReporter(EntryOptions row, string reason);

/// <summary>
/// 组合出配置行**之前**的兼容性准入（上游 <c>compatibility-preflight.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它回答的问题是"这一行能不能交给装载器去 import"。</b> 只有**兼容性冲突**会拒收一行；
/// 清单读不出来、模块解析不到、文件不存在——那些都保持上游的行为：留给装载器自己去报
/// "import 失败"。这条区分是整份文件最要紧的判据：把"我判不了"当成"我判它不行"，
/// 会让一个拼错的模块名伪装成一次兼容性拒收，用户会去升级一个根本没装上的插件。
/// </para>
/// <para>
/// <b>拒收 = 给这一行加 <c>disabled: true</c>，并且如果它是组就把 <c>group</c> 也清掉。</b>
/// 清 <c>group</c> 是必需的：一个被禁用的组若还留着 <c>group: true</c>，装载器会照旧把它当树载体
/// 挂上去，于是它里面的子行照样被加载——"禁用"就变成了只禁用外壳。
/// </para>
/// <para>
/// <b>原生 Include 是整行拒收的（<c>the file is never rewritten</c>）。</b> 一个
/// <c>cordis:include</c> 行本身没有清单可判；要判的是它**指向的那个文件**里的行。
/// 这里递归读那个文件、把它的行也过一遍准入，只要有一条被拒，整个 Include 行就禁用：
/// 那个文件不归我们改写（用户的 <c>cordis.yml</c> 不是我们生成的），
/// 而"把文件里某一行悄悄改成 disabled"会直接改坏用户的配置。
/// </para>
/// <para>
/// <b>递归有环保护。</b> 两个 Include 互相指向对方是合法的配置（外层装内层，内层再指回外层会被
/// 当成新的一棵树），但那会让这条走查永远走不完。用一个"正在走"的集合挡住：
/// 已经在栈上的文件直接判"没有意见"。
/// </para>
/// </remarks>
public static class CompatibilityPreflight
{
    /// <summary>上游 <c>cordis:group</c>。</summary>
    private const string GroupPlugin = "cordis:group";

    /// <summary>上游 <c>@deepseek-ai/cordis-plugin-group</c>（同一条内置插件的包名写法）。</summary>
    private const string GroupPackage = "@deepseek-ai/cordis-plugin-group";

    /// <summary>上游 <c>cordis:include</c>。</summary>
    private const string IncludePlugin = "cordis:include";

    /// <summary>上游 <c>@deepseek-ai/cordis-plugin-include</c>。</summary>
    private const string IncludePackage = "@deepseek-ai/cordis-plugin-include";

    /// <summary>可被原生 Include 承载的配置文件扩展名（上游 <c>['.yml','.yaml','.json']</c>，大小写敏感）。</summary>
    private static readonly string[] IncludeExtensions = [".yml", ".yaml", ".json"];

    /// <summary>
    /// 判定一批已经合成完补丁的配置行，把不兼容的那些标成禁用。
    /// </summary>
    /// <param name="profile">profile 事实；<see langword="null"/> 表示这不是 profile 组合（原样返回）。</param>
    /// <param name="entries">完整的有效配置行（补丁合成之后）。</param>
    /// <param name="parentUrl">将要 import 这些行的那棵树的解析基准。</param>
    /// <param name="manifests">包清单查询；<see langword="null"/> 表示没有包表（退回目录扫描）。</param>
    /// <param name="binName">拒收诊断的前缀。</param>
    /// <param name="write">诊断去处；<see langword="null"/> 表示写 stderr。</param>
    /// <returns>一份**新的**行列表：不兼容的被禁用，其余的与入参等值。</returns>
    /// <exception cref="InvalidOperationException">是 profile 组合，但没给解析基准。</exception>
    /// <exception cref="FormatException">include 指向的文件不是合法 YAML。</exception>
    /// <remarks>
    /// <para>
    /// <b>入参不会被改写。</b> 上游先 <c>structuredClone(entries)</c>，理由是准入要往行上写
    /// <c>disabled</c>，而那份行列表可能属于调用方缓存的一份解析结果。本仓的行是不可变 record，
    /// 拒收产出新 record；<b>但组里的子行列表是可变的**，所以这里也复制它</b>——
    /// 判据是"拒收之后调用方拿到的入参里，那个组的 config 还是原来那一份"。
    /// </para>
    /// <para>
    /// <b>诊断走 stderr，不走上下文日志。</b> 上游这里写的是
    /// <c>process.stderr.write</c>，注释写明理由：准入发生在组合树挂载**之前**，
    /// 那时候还没有任何插件自己的日志出口，也还没有 profile 的日志出口。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<EntryOptions> PrepareProfileEntries(
        ProfileContext? profile,
        IReadOnlyList<EntryOptions> entries,
        string? parentUrl,
        PackageManifestLookup? manifests = null,
        string binName = "dsh",
        Action<string>? write = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentException.ThrowIfNullOrEmpty(binName);

        var sink = write ?? Console.Error.Write;
        return Run(profile, entries, parentUrl, manifests, write: sink, report: (row, reason) =>
        {
            // 上游：`typeof row.id === 'string' ? \`row ${JSON.stringify(row.id)}\` : row.name`。
            // 预设行常常没有 id，于是标签回落到模块名——两种标签都要能读出来"是哪一行"。
            var label = row.Id is null ? row.Name : $"row {JsJsonText.Quote(row.Id)}";
            sink($"{binName}: disabling profile plugin {label}: {reason}\n");
        }).Rows;
    }

    /// <summary>
    /// 把兼容性策略作用在"一个 profile 空根上的完整补丁组合"上。
    /// </summary>
    /// <param name="profile">launcher 准备好的 profile 事实；<see langword="null"/> 表示不是 profile（原样返回）。</param>
    /// <param name="patches">按顺序的 profile 补丁层（不会被改写）。</param>
    /// <param name="parentUrl">根 Include 的解析基准。</param>
    /// <param name="manifests">包清单查询。</param>
    /// <param name="binName">诊断前缀。</param>
    /// <param name="write">诊断去处。</param>
    /// <returns>一条插入补丁；组合为空时是空列表。</returns>
    /// <exception cref="InvalidOperationException">是 profile 组合，但没给解析基准。</exception>
    /// <remarks>
    /// <para>
    /// <b>为什么返回的是"一条插入补丁"而不是"改过的补丁列表"。</b> 调用方要挂的是一个
    /// **空的根**（<c>cordis:include</c> 指向一份空配置），然后把整个组合一次性插进去。
    /// 若改成"把 <c>disabled</c> 合进原来的补丁层"，任何一条按 id 覆盖原行的补丁
    /// 都会在空根上找不到目标而被丢掉（<c>patch: entry … not found</c>）——
    /// 于是用户的覆盖补丁静默失效。所以这里先把补丁层合成**行**，再整体作为一层插入。
    /// </para>
    /// <para>
    /// <b>补丁被跳过时的告警走另一条路（<paramref name="write"/>）。</b> 上游那句是
    /// <c>ctx.logger.warn</c>，因为补丁层是用户手写的、他需要看到"你这层有两条打空了"。
    /// 本仓没有上下文，于是把它也接到同一个去处：<b>两条诊断在输出上分不开是有意的</b>
    /// ——它们都是"组合出这一棵树的时候发生的事"，而准入阶段还没有别的出口。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<PatchOptions> PrepareProfilePatches(
        ProfileContext? profile,
        IReadOnlyList<PatchOptions> patches,
        string parentUrl,
        PackageManifestLookup? manifests = null,
        string binName = "dsh",
        Action<string>? write = null)
    {
        ArgumentNullException.ThrowIfNull(patches);
        ArgumentException.ThrowIfNullOrEmpty(parentUrl);
        ArgumentException.ThrowIfNullOrEmpty(binName);

        if (profile is null)
        {
            return patches;
        }

        var sink = write ?? Console.Error.Write;
        var entries = EntryPatcher.Apply([], patches, warning => sink($"{warning}\n"));
        var rows = PrepareProfileEntries(profile, entries, parentUrl, manifests, binName, sink);
        return rows.Count == 0 ? [] : [new PatchOptions { Insert = rows }];
    }

    /// <summary>上游的 <c>preflight</c>：复制行、读豁免表、逐行走查。</summary>
    private static (IReadOnlyList<EntryOptions> Rows, bool Blocked) Run(
        ProfileContext? profile,
        IReadOnlyList<EntryOptions> entries,
        string? parentUrl,
        PackageManifestLookup? manifests,
        Action<string> write,
        DenialReporter report)
    {
        var rows = CloneRows(entries);

        // 上游：`const profile = ctx.get('profileContext'); if (profile === undefined) return {rows, blocked:false}`。
        // 非 profile 的组合（预设、测试、嵌入式宿主）保留自己的行——准入只对 profile 有意见。
        if (profile is null)
        {
            return (rows, false);
        }

        if (parentUrl is null)
        {
            throw new InvalidOperationException("Profile compatibility preflight requires a resolution base");
        }

        // 豁免表读不动时**什么都不授权**，但不能因此让 profile 起不来：上游把每一条解析告警
        // 打到 stderr 然后当作"没有豁免"继续。这个方向是对的——一份写坏的 permissions 文件
        // 不该变成一次"启动失败"，它该变成"这一次没人被豁免"。
        var snapshot = ProfileCompatibility.Read(profile.Dir);
        foreach (var warning in snapshot.Warnings)
        {
            write($"{warning}\n");
        }

        var walk = new Walk(profile.RuntimeVersion, snapshot.Exemptions, manifests, report, write);
        return (rows, walk.Check(rows, parentUrl));
    }

    /// <summary>一次准入走查的可变状态（上游那几个闭包）。</summary>
    private sealed class Walk(
        string runtimeVersion,
        IReadOnlyDictionary<string, IReadOnlyList<string>> exemptions,
        PackageManifestLookup? manifests,
        DenialReporter report,
        Action<string> write)
    {
        private readonly HashSet<string> _includes = new(StringComparer.Ordinal);

        /// <summary>逐行判定；返回"有没有拒收过任何一行"。</summary>
        /// <param name="rows">这一层的行（会被就地替换成拒收后的行）。</param>
        /// <param name="base">这一层行里的模块名相对于谁解析。</param>
        /// <returns>有拒收则为 <see langword="true"/>。</returns>
        public bool Check(List<EntryOptions> rows, string parentUrl)
        {
            var blocked = false;
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];

                // 上游：`if (row.disabled === true && !row.group) continue`。
                // 用户已经关掉的行不再判定——否则日志里会多出一条"你关掉的那个插件不兼容"，
                // 而它本来就没在跑。**但 group 为真的禁用行仍然要判**：一个被禁用的组若还标着
                // group，它的子行照样会被挂上去（见 Deny 里清 group 的理由）。
                if (row.Disabled is true && !row.IsGroup)
                {
                    continue;
                }

                var conflict = Denial(row, parentUrl);
                if (conflict is not null)
                {
                    var denied = Deny(row);
                    rows[index] = denied;
                    report(denied, conflict);
                    blocked = true;
                    continue;
                }

                // 组的子行用**同一个**基准解析：组是同一棵树里的一个节点，不是另一个文件。
                // 判"这是不是树载体"看的是 `group` 标记而不是模块名——一条
                // `{ name: 'cordis:group' }`、以及一条 `{ group: true, name: './my-group.mjs' }`
                // 都是树载体，两个条件各挡一种写法。
                if (row.Group is true || row.Name is GroupPlugin or GroupPackage)
                {
                    if (EntryDocument.TryRows(row.Config) is { } children)
                    {
                        var list = new List<EntryOptions>(children);
                        if (Check(list, parentUrl))
                        {
                            blocked = true;

                            // **只在真有拒收时才换那份 config。** 没有改动时保留原对象，
                            // 是为了让"准入没有意见 ⇒ 返回的行与入参逐字段相同"这句话
                            // 连引用都比得出来——只比值的判据挡不住"悄悄换掉了一份配置"。
                            rows[index] = row with { Config = list };
                        }
                    }
                }

                if (row.Name is not IncludePlugin and not IncludePackage)
                {
                    continue;
                }

                var reached = IncludedConflict(row, parentUrl);
                if (reached is not null)
                {
                    var denied = Deny(row);
                    rows[index] = denied;
                    report(denied, reached);
                    blocked = true;
                }
            }

            return blocked;
        }

        /// <summary>一条不兼容的原因；没有意见（或判不了）时是 <see langword="null"/>。</summary>
        private string? Denial(EntryOptions row, string parentUrl)
        {
            try
            {
                var manifest = ManifestOf(row.Name, parentUrl);
                if (manifest is null)
                {
                    return null;
                }

                var issue = PluginCompatibility.Evaluate(manifest, exemptions, runtimeVersion);
                return issue is null || issue.Exempted ? null : PluginCompatibility.Warning(issue);
            }
            catch (Exception error)
            {
                // 上游：`its declared dsh requirements cannot be validated: ${detail}`。
                // **方向是拒收而不是放行**：一个声明了 dsh 要求、但那些要求读不出来/验不过的插件，
                // 放行它等于放行一个没人验证过的组合。这与"模块解析不到就留给装载器"是两条不同的路。
                return $"its declared dsh requirements cannot be validated: {error.Message}";
            }
        }

        /// <summary>把一行标成禁用（组还要清掉 <c>group</c>）。</summary>
        private static EntryOptions Deny(EntryOptions row) =>
            row with { Disabled = true, Group = row.IsGroup ? false : row.Group };

        /// <summary>一个原生 Include 指向的文件里有没有被拒收的行。</summary>
        /// <returns>原因；没有意见时是 <see langword="null"/>。</returns>
        private string? IncludedConflict(EntryOptions row, string parentUrl)
        {
            if (row.Config is not IReadOnlyDictionary<string, object?> config)
            {
                return null;
            }

            if (config.GetValueOrDefault("path") is not string path)
            {
                return null;
            }

            // 只认"字面量的 YAML/JSON 文件"。`.mjs` 之类的 Include 由 Include 插件自己去动态
            // 决定装什么，这条走查无从知道它会装什么，于是没有意见——**这正是上游的取向**：
            // 判不了的事情不假装判过。
            if (!IncludeExtensions.Contains(Path.GetExtension(path), StringComparer.Ordinal))
            {
                return null;
            }

            var requested = Path.IsPathRooted(path) ? path : ResolveAgainst(path, parentUrl);

            // 存在就取真实路径（后面用它去重、也用它当子行的解析基准）；不存在就保留原样，
            // 好让下面那次读抛出"文件不存在"，再由 `initial` 决定要不要把它当成"还没物化"。
            string filename;
            try
            {
                filename = RealPath(requested);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                filename = Path.GetFullPath(requested);
            }

            if (!_includes.Add(filename))
            {
                // 这个文件已经在这一次走查的栈上：再走一遍除了无限递归没有别的结果。
                return null;
            }

            try
            {
                object? data;
                try
                {
                    data = YamlConfig.Load(File.ReadAllText(filename));
                }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
                {
                    // 上游只把 **ENOENT** 读成"这个文件还没有"：一个存在但内容坏掉的文件
                    // 必须带着自己的解析错误炸出去，不能被当成"还不存在"进而用 `initial` 覆盖掉。
                    if (!config.ContainsKey("initial"))
                    {
                        return null;
                    }

                    data = config["initial"];
                }

                // 顶层不是一串行：这不是一份配置树，走查没有意见（上游 `!Array.isArray(data)`）。
                if (EntryDocument.TryRows(data) is not { } included)
                {
                    return null;
                }

                var children = EntryPatcher.Apply(
                    included,
                    config.TryGetValue("patches", out var raw) ? PatchList(raw, filename) : null,
                    warning => write($"{warning}\n"));

                // 子行的基准是**这个文件的 URL**（不是它的目录）：`new URL('./x.mjs', 'file:///a/b.yml')`
                // 解出来的就是 `file:///a/x.mjs`，两者在这里等价。
                return Check(new List<EntryOptions>(children), FileUrlOf(filename))
                    ? $"its included file {filename} reaches an incompatible plugin, and that file is never rewritten"
                    : null;
            }
            finally
            {
                _includes.Remove(filename);
            }
        }

        /// <summary>include 配置里那段 <c>patches</c> 读成补丁列表。</summary>
        /// <remarks>
        /// <b>锚定的基准是这个 include 文件所在目录。</b> 上游把 <c>config.patches</c> 原样交给
        /// <c>applyEntryPatches</c>，那里的 <c>insert</c> 里的相对插件名**不做任何锚定**——
        /// 因为在 JS 里那些对象是使用者直接构造的。本仓的补丁必须从 YAML 数据读成
        /// <see cref="PatchOptions"/>，而那条读法（<c>PatchDocument</c>）的契约是"相对名相对于
        /// 补丁文件自己"。两者只在这一种情形上分得出差别：一份 Include 的 <c>patches</c> 里
        /// 用相对路径插了一个插件。这时候"相对于写它的那个文件"是唯一说得通的解释。
        /// </remarks>
        private static IReadOnlyList<PatchOptions> PatchList(object? raw, string filename) =>
            PatchDocument.FromData(raw, filename);

        /// <summary>把一行模块名读成包清单；判不了时是 <see langword="null"/>。</summary>
        /// <exception cref="IOException">路径存在但读不出来（含"package.json 是个目录"）。</exception>
        /// <exception cref="FormatException">清单不是合法 JSON。</exception>
        private IReadOnlyDictionary<string, object?>? ManifestOf(string name, string? parentUrl)
        {
            // 内置插件没有包清单可言，也不该去磁盘上找一个叫 `cordis:include` 的包。
            if (name.StartsWith("cordis:", StringComparison.Ordinal))
            {
                return null;
            }

            // ① 包内导入（`#alias`）：上游先 `resolvePluginResource` 把它解成**一个路径**，
            // 再拿那个路径去问包表。那一步用的是 Node 的 ESM 解析器（要读 package.json 的
            // `imports` 字段并跑它的条件导出），本仓没有对应物（`C198`）。
            // **方向是"没有意见"而不是"拒收"**：上游在那里失败会抛，抛的结果是拒收一行；
            // 而本仓根本走不到那一步，装作判过比装作没判过危险得多。
            if (name.StartsWith('#'))
            {
                return null;
            }

            // ② 有包表就问包表。**问不到时不能直接收工**：上游那句是
            // `if (pkg !== undefined) return readManifest(...)`，之后仍然往下走——
            // 于是"一个装了包表的宿主遇到一个相对模块名"照样会走下面的路径走查。
            // 写成提前 return 的后果是那个相对名永远没有兼容性意见（放行），
            // 而 `./node_modules/x/index.mjs` 恰恰是测试与本机 profile 里最常见的一种写法。
            if (manifests is not null)
            {
                if (manifests(name, parentUrl) is { } manifestPath)
                {
                    return ReadManifest(manifestPath);
                }
            }
            else if (PackageNames.BarePackageName(name) is { } bare && parentUrl is not null)
            {
                // ③ 没有包表时的裸包名：从基准目录往上找 `node_modules/<包名>/package.json`。
                // 这就是 Node 的 `require.resolve.paths` 在"只找 package.json"这个用途下的全部行为。
                // 找不到同样**继续往下走**（上游那句 `if (bare !== undefined && packages === undefined)`
                // 不 return）——落到 ④ 之后，裸包名不是路径形状，自然也没有意见。
                if (ScanNodeModules(bare, parentUrl) is { } found)
                {
                    return found;
                }
            }

            // ④ 既不是包名、也不是路径形状：这是装载器自己的 import 失败，不是兼容性判定。
            if (!IsPathShaped(name))
            {
                return null;
            }

            // ⑤ 路径形状：先 realpath（顺带确认它存在、顺带解开符号链接），再从它的目录往上找清单。
            string real;
            try
            {
                real = RealPath(ResolveSpecifier(name, parentUrl));
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                // 上游把 ENOENT / ENOTDIR / EISDIR 都读成"这一行没有清单可判"：
                // 一个指错的相对路径该由装载器报"模块找不到"，而不是由准入报"不兼容"。
                return null;
            }

            return ScanAncestors(Path.GetDirectoryName(real));
        }

        /// <summary>从基准目录往上找 <c>node_modules/&lt;包名&gt;/package.json</c>。</summary>
        private static IReadOnlyDictionary<string, object?>? ScanNodeModules(string bare, string parentUrl)
        {
            foreach (var directory in Ancestors(BaseDirectoryOf(parentUrl)))
            {
                var candidate = Path.Join(directory, "node_modules", bare, "package.json");
                try
                {
                    return ReadManifest(candidate);
                }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
                {
                    // 这一层没有，继续往上。
                }
            }

            return null;
        }

        /// <summary>从一个目录往上找 <c>package.json</c>。</summary>
        private static IReadOnlyDictionary<string, object?>? ScanAncestors(string? directory)
        {
            if (directory is null)
            {
                return null;
            }

            foreach (var current in Ancestors(directory))
            {
                try
                {
                    return ReadManifest(Path.Join(current, "package.json"));
                }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
                {
                    // 上一层可能还有（monorepo 的根清单就是这样被找到的）。
                }
            }

            return null;
        }

        /// <summary>一个目录以及它的全部祖先（含文件系统根）。</summary>
        private static IEnumerable<string> Ancestors(string directory)
        {
            var current = Path.GetFullPath(directory);
            while (true)
            {
                yield return current;
                var parent = Path.GetDirectoryName(current);
                if (parent is null || string.Equals(parent, current, StringComparison.Ordinal))
                {
                    yield break;
                }

                current = parent;
            }
        }

        /// <summary>读一份 <c>package.json</c>。</summary>
        private static IReadOnlyDictionary<string, object?> ReadManifest(string filename)
        {
            var parsed = JsonConfig.Load(File.ReadAllText(filename));
            return parsed as IReadOnlyDictionary<string, object?>
                ?? throw new InvalidOperationException($"{filename}: package.json must be a JSON object");
        }

        /// <summary>这个模块名要不要按"文件路径"解释（上游那三个前缀条件）。</summary>
        private static bool IsPathShaped(string name) =>
            Path.IsPathRooted(name)
            || name.StartsWith('.')
            || name.StartsWith("file:", StringComparison.Ordinal);

        /// <summary>把路径形状的模块名解成绝对路径。</summary>
        private static string ResolveSpecifier(string name, string? parentUrl) => name switch
        {
            _ when name.StartsWith("file:", StringComparison.Ordinal) =>
                new Uri(name, UriKind.Absolute).LocalPath,
            _ when Path.IsPathRooted(name) => Path.GetFullPath(name),
            _ when parentUrl is not null => ResolveAgainst(name, parentUrl),
            _ => Path.GetFullPath(name),
        };
    }

    /// <summary>把相对路径按一个 <c>file:///…</c> 基准解成绝对路径。</summary>
    /// <remarks>
    /// <b>等价于 <c>new URL(specifier, parentURL)</c> 再 <c>fileURLToPath</c>。</b>
    /// 不用 <see cref="Path.Join(string?, string?)"/>：它不处理"第二个参数是绝对路径"，
    /// 也不归一化点段（那条缺陷在 §150 的 <c>C197</c> 里已经付过一次账）。
    /// </remarks>
    internal static string ResolveAgainst(string specifier, string parentUrl) =>
        Path.GetFullPath(specifier, BaseDirectoryOf(parentUrl));

    /// <summary>取一个 <c>file:///…</c> URL 的基准目录。</summary>
    /// <remarks>
    /// <para>
    /// <b>目录 URL 与文件 URL 两种都会传进来，而 <see cref="Path.GetDirectoryName(string)"/>
    /// 一个函数就够。</b> profile 的根基准是 <c>pathToFileURL(dirname(config)).href + '/'</c>（目录），
    /// 一个 Include 给子行的基准是 <c>pathToFileURL(file).href</c>（文件）。这里原先写了一个
    /// <c>EndsWith('/') ? local : GetDirectoryName(local)</c> 的三元——§151 的变异 M17 证明
    /// 那个分支是**死代码**：<c>GetDirectoryName(@"E:\a\b\")</c> 给 <c>E:\a\b</c>（它就是目录本身），
    /// <c>GetDirectoryName(@"E:\a\b.yml")</c> 给 <c>E:\a</c>。两种形状本来就都对。
    /// </para>
    /// <para>
    /// <b>为什么不能省掉这次归一化、直接把字符串拼上去。</b> <c>LocalPath</c> 上是
    /// <c>E:\a\b.yml</c> 这样的平台路径，而 <see cref="Path.GetDirectoryName(string)"/> 对
    /// "以分隔符结尾"与"不以分隔符结尾"的处理刚好正是 <c>new URL(x, base)</c> 需要的两种语义。
    /// </para>
    /// </remarks>
    internal static string BaseDirectoryOf(string parentUrl)
    {
        ArgumentException.ThrowIfNullOrEmpty(parentUrl);

        var local = Path.GetFullPath(new Uri(parentUrl, UriKind.Absolute).LocalPath);
        return Path.GetDirectoryName(local) ?? local;
    }

    /// <summary>把一个本地路径写成 <c>file:///…</c> URL。</summary>
    internal static string FileUrlOf(string filename) =>
        new Uri(Path.GetFullPath(filename)).AbsoluteUri;

    /// <summary>
    /// 取一个路径的真实身份（上游 <c>realpathSync</c>）。
    /// </summary>
    /// <returns>解完符号链接后的绝对路径。</returns>
    /// <exception cref="FileNotFoundException">路径不存在。</exception>
    /// <exception cref="IOException">符号链接成环。</exception>
    /// <remarks>
    /// <para>
    /// <b>三种失败的去处不同，所以不能笼统 catch。</b> 不存在（上游 ENOENT）⇒"这一行没有清单可判"；
    /// 成环（上游 ELOOP）⇒ 拒收这一行；成功 ⇒ 用真实路径去往上找清单。
    /// </para>
    /// <para>
    /// <b>文件与目录都要试。</b> <c>FileInfo.ResolveLinkTarget</c> 对目录抛
    /// <see cref="UnauthorizedAccessException"/>，于是目录路径必须走 <see cref="DirectoryInfo"/>；
    /// 而"这个模块名指的是谁"在上游是同一个函数，本仓也只能在这一个函数里分叉。
    /// </para>
    /// </remarks>
    internal static string RealPath(string path)
    {
        var full = Path.GetFullPath(path);

        var file = new FileInfo(full);
        if (file.LinkTarget is not null)
        {
            return file.ResolveLinkTarget(returnFinalTarget: true)!.FullName;
        }

        if (file.Exists)
        {
            return full;
        }

        var directory = new DirectoryInfo(full);
        if (directory.LinkTarget is not null)
        {
            return directory.ResolveLinkTarget(returnFinalTarget: true)!.FullName;
        }

        if (directory.Exists)
        {
            return full;
        }

        throw new FileNotFoundException($"{path}: no such file or directory", path);
    }

    /// <summary>复制一层的行列表（组的子行也复制）。</summary>
    private static List<EntryOptions> CloneRows(IReadOnlyList<EntryOptions> rows)
    {
        var copy = new List<EntryOptions>(rows.Count);
        foreach (var row in rows)
        {
            copy.Add(row.IsGroup && EntryDocument.TryRows(row.Config) is { } children
                ? row with { Config = CloneRows(children) }
                : row);
        }

        return copy;
    }
}
