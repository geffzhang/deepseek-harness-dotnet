namespace Dsh.Boot.AppBoot;

using Dsh.Config;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Loader;
using Dsh.Schema;

/// <summary>
/// 按声明的父子关系走一遍配置行，给每一行打上状态、并拼出整份 JSON Schema（上游 <c>collect.ts</c> 的 <c>walk</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层是"发现"，不是"启动"。</b> 全程不挂载任何插件、不求值任何表达式、不调用任何校验器：
/// 它只做三件事——把每一行解析到它的<b>声明</b>（<see cref="IPluginSource"/>）、看那个声明有没有
/// 原生 schema（<c>Plugin.Config</c>）、看它是不是一个<b>载体</b>（<see cref="Plugin.Carrier"/>）。
/// 于是"打印一份 schema"这件事可以在一份从没跑起来过的 profile 上做，而代价写在文档的
/// <c>x-cordis.diagnostics</c> 里。
/// </para>
/// <para>
/// <b>三种失败的去处各不相同，这是本文件最容易做错的地方。</b>
/// ① 解析声明失败 ⇒ 该行 <c>error</c> ＋ 一条带 path 的诊断；
/// ② <c>Config</c> 不是原生 Schemastery 节点 ⇒ 该行 <c>unsupported</c> ＋ 一条诊断；
/// ③ <b>载体认不出 / 子行读不出来 ⇒ 只加诊断，<paramref name="RowStatus"/> 一个字都不改</b>。
/// 第三条是上游的原样行为（<c>carrier()</c> 那个 try 不碰 <c>entry.status</c>），也是它的道理：
/// 那一行的<b>声明</b>是好的，"它下面那些行看不见"是另一件事，写进 <c>status</c> 只会让
/// "这个插件没声明 Config"与"这棵树读不动"变成同一个词。
/// </para>
/// <para>
/// <b>一次收集一个实例（<see cref="Run"/>）。</b> 发现期要记四张互相引用的表（条目、条目状态、
/// 行→条目、id→条目）和一个用于环检测的集合；把它们放成字段的后果是"两次收集共用一份残缺状态"，
/// 而那种故障只会在第二次调用时出现。
/// </para>
/// </remarks>
public sealed class ConfigSchemaCollector
{
    private const string NotNativeMessage = "Config is not a native Schemastery schema";

    private const string UnrecognizedCarrierMessage =
        "unrecognized Loader tree carrier; use cordis:group or cordis:include for native child collection";

    private readonly IPluginSource _plugins;
    private readonly IncludeInspector _inspector;

    /// <summary>造一个收集器。</summary>
    /// <param name="files">文件系统（展开 include 用）。</param>
    /// <param name="plugins">插件名 → 声明的解析源（上游的 <c>ModuleLoader</c>）。</param>
    public ConfigSchemaCollector(IFileSystem files, IPluginSource plugins)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(plugins);

        _plugins = plugins;
        _inspector = new IncludeInspector(files);
    }

    /// <summary>走一遍配置行并吐出一份 JSON Schema 文档。</summary>
    /// <param name="profileName">选中的 profile 名（进文档的 <c>title</c> 与 <c>x-cordis.profile</c>）。</param>
    /// <param name="profileDirectory">profile 目录；<b>根配置里的相对 include 与插件名以它为基址</b>。</param>
    /// <param name="rows">已经在盘上合成好的根行（顺序即文档顺序）。</param>
    /// <param name="initialDiagnostics">调用方在此之前攒下的诊断；会被复制，不会被改写。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>文档与它的两种视图。</returns>
    /// <exception cref="ArgumentException"><paramref name="profileName"/> 或 <paramref name="profileDirectory"/> 为空。</exception>
    /// <remarks>
    /// <para>
    /// <b>根行的基址是 profile 目录，不是“配置文件目录”。</b> 上游把
    /// <c>pathToFileURL(join(profile.dir, 'cordis.yml'))</c> 当基址，于是根配置里写的
    /// <c>./child.yml</c> 解到 <c>&lt;profile&gt;/child.yml</c>；进了 include 之后基址换成
    /// 那个文件自己的目录（<see cref="IncludeInspector"/> 负责）。两处混用不会报错，
    /// 只会让嵌套 include 的相对路径解到一个"看起来存在"的邻居文件上。
    /// </para>
    /// <para>
    /// <b>本仓没有 <c>installRuntimeInterception</c>，所以也没有它的 <c>dispose</c>。</b>
    /// 上游在收集期装一个 Node 的 import hook、结束时摘掉；本仓的解析源是
    /// <see cref="IPluginSource"/>（<c>C036</c>），装载在它自己那边，<b>没有"用过一次就要还原"的全局状态</b>
    /// ——这正是"装载失败也要释放拦截"那条上游用例在本仓没有对应物的原因（<c>C227</c>）。
    /// </para>
    /// </remarks>
    public Task<ConfigSchemaDump> CollectAsync(
        string profileName,
        string profileDirectory,
        IReadOnlyList<EntryOptions> rows,
        IReadOnlyList<ConfigSchemaDiagnostic>? initialDiagnostics = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(profileName);
        ArgumentException.ThrowIfNullOrEmpty(profileDirectory);
        ArgumentNullException.ThrowIfNull(rows);

        return new Run(_plugins, _inspector, profileDirectory, initialDiagnostics ?? [])
            .ExecuteAsync(profileName, rows, cancellationToken);
    }

    /// <summary>一次收集的全部可变状态（上游 <c>collectConfigSchemas</c> 的那些局部变量）。</summary>
    private sealed class Run
    {
        private readonly IPluginSource _plugins;
        private readonly IncludeInspector _inspector;
        private readonly string _rootDirectory;
        private readonly List<ConfigSchemaEntry> _entries = [];
        private readonly List<ConfigSchemaDiagnostic> _diagnostics;
        private readonly Dictionary<EntryOptions, ConfigSchemaEntry> _byOptions =
            new(ReferenceEqualityComparer.Instance);

        private readonly OrderedDictionary<string, ConfigSchemaEntry> _targets = [];
        private readonly HashSet<string> _ancestors = new(StringComparer.Ordinal);

        public Run(
            IPluginSource plugins,
            IncludeInspector inspector,
            string rootDirectory,
            IReadOnlyList<ConfigSchemaDiagnostic> initialDiagnostics)
        {
            _plugins = plugins;
            _inspector = inspector;
            _rootDirectory = rootDirectory;
            _diagnostics = [.. initialDiagnostics];
        }

        /// <summary>走一遍、建索引、拼文档。</summary>
        public async Task<ConfigSchemaDump> ExecuteAsync(
            string profileName,
            IReadOnlyList<EntryOptions> rows,
            CancellationToken cancellationToken)
        {
            await WalkAsync(rows, _rootDirectory, prefix: string.Empty, cancellationToken).ConfigureAwait(false);
            IndexTargets(rows);
            return ConfigSchemaDocument.Build(profileName, _entries, _targets, _diagnostics);
        }

        /// <summary>走一层行。</summary>
        /// <param name="rows">这一层的行。</param>
        /// <param name="baseDirectory">这一层的相对基址（include 的 <c>path</c> 与它的子目录以它为准）。</param>
        /// <param name="prefix">结构前缀（根是空串）。</param>
        /// <param name="cancellationToken">取消。</param>
        private async Task WalkAsync(
            IReadOnlyList<EntryOptions> rows,
            string baseDirectory,
            string prefix,
            CancellationToken cancellationToken)
        {
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];

                // 上游的结构位置：根下的行是 `/0`，组的子行是 `/0/config/0`，include 的子行是 `/0/include/0`。
                // 两种容器的段名不同（config 与 include），因为"配置里的子行"与"另一个文件里的子行"
                // 是两件事——诊断里只写 `/0/1` 的话，用户没法知道该去哪个文件里找。
                var path = $"{prefix}/{index}";
                var status = ConfigSchemaEntryStatus.Error;
                SchemaNode? native = null;
                Plugin? plugin = null;

                try
                {
                    plugin = await _plugins.ResolveAsync(row.Name, cancellationToken).ConfigureAwait(false);
                    if (plugin.Config is null)
                    {
                        status = ConfigSchemaEntryStatus.Absent;
                    }
                    else if (plugin.Config is SchemaNode node)
                    {
                        status = ConfigSchemaEntryStatus.Schema;
                        native = node;
                    }
                    else
                    {
                        status = ConfigSchemaEntryStatus.Unsupported;
                        Report(ConfigSchemaDiagnosticLevel.Error, path, NotNativeMessage);
                    }
                }
                catch (Exception error)
                {
                    status = ConfigSchemaEntryStatus.Error;
                    Report(ConfigSchemaDiagnosticLevel.Error, path, error.Message);
                }

                ConfigSchemaTree? tree = null;
                var descend = false;
                if (plugin is not null)
                {
                    // 载体判定与"要不要往下走"是两件事，但**都不能改 status**：上游这里是一个
                    // 独立的 try，报错之后 `entry.status` 保持它上一段算出来的值。
                    try
                    {
                        switch (plugin.Carrier)
                        {
                            case TreeCarrier.Group:
                                tree = ConfigSchemaTree.Group;
                                descend = !Dormant(row);
                                break;
                            case TreeCarrier.Include:
                                tree = ConfigSchemaTree.Include;
                                descend = !Dormant(row);
                                break;
                            case TreeCarrier.Unrecognized:
                                throw new FormatException(UnrecognizedCarrierMessage);
                            default:
                                break;
                        }
                    }
                    catch (Exception error)
                    {
                        Report(ConfigSchemaDiagnosticLevel.Error, path, error.Message);
                    }
                }

                var entry = new ConfigSchemaEntry
                {
                    Path = path,
                    // 上游：`typeof identity?.id === 'string' ? { id } : {}`。名字那一格本仓要按
                    // "非空才算有"——`EntryOptions.Name` 是 `string`（缺名字时是空串），而空串写进
                    // 文档会变成一条 `name: ''` 的约束规则，那是上游出错行根本没有的东西。
                    Id = row.Id,
                    Name = row.Name.Length > 0 ? row.Name : null,
                    Status = status,
                    Native = native,
                    Tree = tree,
                };

                _entries.Add(entry);
                _byOptions[row] = entry;

                if (!descend)
                {
                    continue;
                }

                try
                {
                    if (tree == ConfigSchemaTree.Group)
                    {
                        // 组的子行**用同一个基址**：组是同一棵树里的一个节点，不是另一个文件。
                        await WalkAsync(EntryList(row.Config), baseDirectory, path + "/config", cancellationToken)
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        await _inspector.WalkAsync(
                            row.Config,
                            baseDirectory,
                            _ancestors,
                            (children, childDirectory) => WalkAsync(
                                children, childDirectory, path + "/include", cancellationToken),
                            message => Report(ConfigSchemaDiagnosticLevel.Warning, path, message),
                            cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (Exception error)
                {
                    Report(ConfigSchemaDiagnosticLevel.Error, path, error.Message);
                }
            }
        }

        /// <summary>一条载体行会不会被 Loader 初始化。</summary>
        /// <param name="row">那一行。</param>
        /// <returns>不会初始化（配置可以缺席）时为 <see langword="true"/>。</returns>
        /// <remarks>
        /// <para>
        /// <b>三个条件缺一不可。</b> Loader 不初始化一条 <c>disabled</c> 的载体，<b>除非</b>
        /// <c>group: true</c> 强制它；于是"禁用且没写 config"的载体不需要子行，
        /// 而"没禁用、没写 config"的那一行该报"config 缺了"。
        /// </para>
        /// <para>
        /// <b><c>disabled</c> 是表达式也算。</b> 上游写的是 <c>isJsExpr(row.disabled)</c>：
        /// 那一刻求不出值，于是"它现在是禁用的"不能假设，也就不能因为它有表达式就跳过——
        /// 但反过来，<b>正因为它求不出值，也不能保证它会被初始化</b>。上游的选择是"当作可能禁用，
        /// 不要求 config"；把表达式当成普通值（<c>Disabled</c> 为空）会要求 config，
        /// 于是一条 `disabled: !!js ...` 的组行会被报"config 缺了"，而它其实可以不写。
        /// </para>
        /// </remarks>
        private static bool Dormant(EntryOptions row) =>
            row.Config is null
            && row.Group is not true
            && (row.Disabled is true || row.DisabledExpression is not null);

        /// <summary>把一行的 <c>config</c> 读成一批子行（上游 <c>entryList</c>）。</summary>
        /// <param name="config">那一行的配置。</param>
        /// <returns>子行。</returns>
        /// <exception cref="FormatException">配置缺席，或不是一批行。</exception>
        /// <remarks>
        /// <para>
        /// <b>两句话与上游逐字一致</b>（它们会出现在 <c>--dump-config-schema</c> 的诊断里）。
        /// </para>
        /// <para>
        /// <b>这里比上游短一节（<c>C227</c>）。</b> 上游的 <c>entryList</c> 只查"是不是数组"，
        /// 数组里混着畸形元素也照样往下走、由 <c>walk</c> 逐行报错；本仓的行是名义类型
        /// （<see cref="EntryOptions"/>），"数组里混着畸形元素"这个东西在类型上就不存在——
        /// 它更早就在 <see cref="EntryDocument"/> 那一层把整份文件拒了。于是本仓只剩两句：
        /// 缺席、以及"不是一批行"。
        /// </para>
        /// <para>
        /// <b><c>null</c> 走"缺席"那一句。</b> <see cref="EntryOptions.Config"/> 是 <c>object?</c>，
        /// "写成了 null"与"没写"在它上面分不出来；上游对前者说的是
        /// <c>expected a literal entry list</c>、对后者说的是 <c>entry list config is missing</c>。
        /// 本仓两句合一（都报后者），因为前者在本仓的含义是"这行没有 config"（<c>C228</c>）。
        /// </para>
        /// </remarks>
        private static IReadOnlyList<EntryOptions> EntryList(object? config) => config switch
        {
            null => throw new FormatException("entry list config is missing"),
            IReadOnlyList<EntryOptions> rows => rows,
            _ => throw new FormatException("expected a literal entry list; config expressions are not evaluated"),
        };

        /// <summary>建根树的 id 索引（上游 <c>indexTargets</c>）。</summary>
        /// <param name="rows">根那一层的行。</param>
        /// <remarks>
        /// <para>
        /// <b>只收根树。</b> include 里的 id 有自己的一份索引（那是 <c>includePatch</c> 的事），
        /// 把它并进来会让"一条 overlay 补丁打到哪个节点上"取决于某个 include 文件里恰好写了什么
        /// ——而那份文件可能是另一个 profile 的东西。
        /// </para>
        /// <para>
        /// <b>后到的覆盖先到的，而且"读不到"要 <c>Remove</c>。</b> 后者不是防御性代码：一个
        /// <c>group: true</c> 的组如果<b>不是</b>载体，<c>walk</c> 根本不会走进它的子行，
        /// 于是子行里的那个 id 从来没被收进 <c>_byOptions</c>——此时它仍然会把这个 id 的索引
        /// <b>删掉</b>，因为那个 id 在这一层已经被一行"走不到的行"占住了。少写这一句，
        /// 补丁就会按一条早已不存在的路径去做校验（上游用例
        /// <c>does not keep stale target constraints when an unmounted group-metadata child replaces an indexed id</c>）。
        /// </para>
        /// </remarks>
        private void IndexTargets(IReadOnlyList<EntryOptions> rows)
        {
            foreach (var row in rows)
            {
                if (row.Id is { Length: > 0 } id)
                {
                    if (_byOptions.TryGetValue(row, out var entry))
                    {
                        _targets[id] = entry;
                    }
                    else
                    {
                        _ = _targets.Remove(id);
                    }
                }

                // 上游：`if (row.group && Array.isArray(row.config))`——**不看它是不是载体**。
                // 这是有意的：索引要覆盖"用户以为存在的那些 id"，而"它其实不会被走"由上面那句
                // 读不到就删来表达。
                if (row.IsGroup && row.Config is IReadOnlyList<EntryOptions> children)
                {
                    IndexTargets(children);
                }
            }
        }

        private void Report(ConfigSchemaDiagnosticLevel level, string path, string message) =>
            _diagnostics.Add(new ConfigSchemaDiagnostic(level, message) { Path = path });
    }
}
