namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Config;
using Dsh.Cordis;
using Dsh.Infra.Host;
using Dsh.Loader;
using Dsh.Schema;

/// <summary>
/// <see cref="ConfigSchemaCollector"/> 的判据（上游 <c>config-schema.spec.ts</c> 里落在 <c>walk</c>
/// 与 <c>indexTargets</c> 上的那些 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>裁决者是那 44 个 <c>it</c>，但这一片只占其中一部分。</b> 按函数数过：落在 <c>walk</c> /
/// <c>indexTargets</c> / 收集入口上的约十余个；其余分属 <c>walkInclude</c>（<c>§164</c>，已交付）、
/// 文档拼装（<c>§163</c>，已交付）、以及<b>本仓不可表达</b>的那几类（畸形行、跨副本载体、拦截释放，
/// 全部登记在 <c>C227</c>）。不可表达的那几条<b>不在这里写</b>——写了也只能写成"本仓不会有这个输入"，
/// 那是一种永远绿的装饰。
/// </para>
/// <para>
/// <b>插件解析用 <see cref="PluginTable"/> 顶替上游的 <c>ModuleLoader</c>。</b> 上游
/// <c>modules.set(name, exports)</c>；本仓 <see cref="PluginTable.Register"/> 直接收
/// <see cref="Plugin"/> 声明。差的是"模块导出 → 插件"那一步（<c>unwrapExports</c> 的 ESM/CJS 互操作），
/// 属载体差（<c>C227</c> ①）。
/// </para>
/// <para>
/// <b>判据写在文档上，不写在内部字段上。</b> 每一行最后都会出现在 <c>x-cordis.entries</c> 里
/// （<c>path</c> / <c>id</c> / <c>name</c> / <c>status</c> / <c>tree</c>），而"补丁打到哪个节点"
/// 只在 <c>$defs.patch.allOf</c> 里看得见——于是 <c>indexTargets</c> 那两条也照这个口径判。
/// </para>
/// </remarks>
public sealed class ConfigSchemaCollectionTests : TempRoots
{
    private readonly string _root;

    /// <summary>造一个临时根（profile 目录就是它）。</summary>
    public ConfigSchemaCollectionTests() => _root = NewRoot();

    /// <summary>组行往下走、普通插件的数组配置不往下走，且"是载体"认的是声明不是名字。</summary>
    /// <remarks>
    /// <b>三个断言各挡一种做错法。</b> ① 路径表挡"只看名字"——<c>group-package</c> 这个名字里
    /// 没有 <c>cordis:</c>，它之所以被展开是因为解析出来的那份声明带着载体标记；
    /// ② <c>/1</c> 之后什么都没有，挡"见到数组就递归"（普通插件的 config 里常有对象数组）；
    /// ③ <c>tree</c> 挡"认出来了却没记下来"——那是补丁侧 <c>includePatch</c> 判据的前提。
    /// </remarks>
    [Fact]
    public async Task WalksNativeGroupsButNotOrdinaryConfigArrays()
    {
        var plugins = new PluginTable()
            .Register(Group.PluginName, Group.Define())

            // 第二份 group 声明：`Group.Define()` 每次都新造一个对象，所以"还认得出它是组"
            // 不可能靠引用相等（上游能，因为模块只实例化一次）。
            .Register("group-package", Group.Define())
            .Register("noop", Declared(SchemaNode.String()));

        EntryOptions[] rows =
        [
            new()
            {
                Name = Group.PluginName,
                Config = Rows(new EntryOptions { Name = "group-package", Config = Rows(new EntryOptions { Name = "noop" }) }),
            },
            new() { Name = "noop", Config = new List<object?> { Map(("id", "not-a-row")) } },
        ];

        var dump = await CollectAsync(plugins, rows);

        Assert.True(dump.Complete);
        Assert.Equal(
            ["/0", "/0/config/0", "/0/config/0/config/0", "/1"],
            dump.Entries.Select(entry => entry.Path).ToArray());
        Assert.Equal(
            [ConfigSchemaTree.Group, ConfigSchemaTree.Group, null, null],
            dump.Entries.Select(entry => entry.Tree).ToArray());
    }

    /// <summary>include 的子行挂在 <c>/include</c> 下，组的子行挂在 <c>/config</c> 下。</summary>
    /// <remarks>
    /// <b>两种段名不同不是审美。</b> 诊断里写 <c>/0/1</c> 的话，用户没法知道该去哪个文件里找；
    /// 而 include 的 <c>/1/include/0</c> 与组的 <c>/1/config/0</c> 恰好分别指向"另一个文件"
    /// 与"同一个文件里的下一层"。这一段在 <c>--dump-config-schema</c> 的黄金输出里逐字可见。
    /// </remarks>
    [Fact]
    public async Task NamesIncludeChildrenUnderIncludeAndGroupChildrenUnderConfig()
    {
        var child = Path.Join(_root, "child");
        Directory.CreateDirectory(child);
        File.WriteAllText(Path.Join(child, "list.yml"), "- id: a\n  name: noop\n");
        File.WriteAllText(Path.Join(_root, "list.json"), """
            [{"name":"cordis:include","config":{"path":"./child/list.yml"}}]
            """);

        var plugins = new PluginTable()
            .Register(EntryFileTree.PluginName, EntryFileTree.Define(PhysicalFileSystem.Instance, SystemClock.Instance))
            .Register("noop", Declared(SchemaNode.String()));

        EntryOptions[] rows =
        [
            new() { Name = EntryFileTree.PluginName, Config = Map(("path", "./list.json")) },
        ];

        var dump = await CollectAsync(plugins, rows);

        Assert.Equal(["/0", "/0/include/0", "/0/include/0/include/0"], dump.Entries.Select(entry => entry.Path).ToArray());
        Assert.Equal(ConfigSchemaTree.Include, dump.Entries[0].Tree);
        Assert.Equal("a", dump.Entries[2].Id);
        Assert.Empty(dump.Diagnostics);
    }

    /// <summary>匿名的、重复 id 的、被禁用的、以及带表达式的行照样收集，且不去求它们的配置值。</summary>
    /// <remarks>
    /// <b>"发现了"不等于"跑得起来"。</b> 这三行的配置一个都不该被读：一行被禁用、两行写的是表达式，
    /// 而求值会执行用户写的代码。上游为此在整条收集链上看不到一次 <c>eval</c>；
    /// 本仓更彻底（<c>C047</c>：配置里的表达式根本不求值），所以这里能判的是"行还在、id 对得上"。
    /// </remarks>
    [Fact]
    public async Task KeepsAnonymousRepeatedDisabledAndConditionalRows()
    {
        var plugins = new PluginTable().Register("noop", Declared(SchemaNode.String()));

        EntryOptions[] rows =
        [
            new() { Name = "noop", Disabled = true, Config = Map(("secret", "do-not-print")) },
            new() { Id = "same", Name = "noop", DisabledExpression = "throw new Error('do-not-evaluate')" },
            new() { Id = "same", Name = "noop", Config = new JsExpression("throw new Error('do-not-evaluate')") },
        ];

        var dump = await CollectAsync(plugins, rows);

        Assert.Equal(
            [("/0", null), ("/1", "same"), ("/2", "same")],
            dump.Entries.Select(entry => (entry.Path, entry.Id)).ToArray());
        Assert.Equal(
            [ConfigSchemaEntryStatus.Schema, ConfigSchemaEntryStatus.Schema, ConfigSchemaEntryStatus.Schema],
            dump.Entries.Select(entry => entry.Status).ToArray());
    }

    /// <summary>被禁用的行仍然要报"声明读不出来"。</summary>
    /// <remarks>
    /// <b>禁用与"看见"是两件事。</b> 一行被禁用只是不初始化它，它的声明照样进了这份 schema——
    /// 于是"读不出来"这件事必须照样报出来。把禁用行跳过（一个很自然的优化）的后果是
    /// 那份 schema 对一条坏配置保持沉默，而它 <c>complete: true</c>。
    /// </remarks>
    [Fact]
    public async Task ReportsFailedDeclarationsEvenWhenTheyAreDisabled()
    {
        var plugins = new PluginTable()
            .Register(EntryFileTree.PluginName, EntryFileTree.Define(PhysicalFileSystem.Instance, SystemClock.Instance));

        EntryOptions[] rows =
        [
            new() { Id = "missing-disabled-plugin", Name = "missing-disabled-plugin", Disabled = true },
            new() { Name = EntryFileTree.PluginName, Disabled = true, Config = Map(("path", "./missing.yml")) },
        ];

        var dump = await CollectAsync(plugins, rows);

        Assert.False(dump.Complete);
        Assert.Equal(ConfigSchemaEntryStatus.Error, dump.Entries[0].Status);
        Assert.Equal(new string?[] { "/0", "/1" }, dump.Diagnostics.Select(item => item.Path).ToArray());

        // 第一句是本仓的口径（C227 ①）：没有独立的 builtin 表，于是"不认识这个插件名"
        // 由插件源自己说——上游那里是 `unknown Cordis builtin`。
        Assert.Equal("cannot resolve plugin \"missing-disabled-plugin\"", dump.Diagnostics[0].Message);
        Assert.Equal(
            "include file not found: " + Path.GetFullPath(Path.Join(_root, "missing.yml")),
            dump.Diagnostics[1].Message);
    }

    /// <summary>休眠的载体没有 config 也不报错，其余缺 config 的载体要说出缺的是什么。</summary>
    /// <remarks>
    /// <para>
    /// <b>四个分支各差一个条件</b>：<c>disabled: true</c> 且没写 config ⇒ 不报；
    /// <c>disabled</c> 是表达式且没写 config ⇒ 不报（求不出值，不能保证它会被初始化）；
    /// <b>但 <c>group: true</c> 强制它初始化</b> ⇒ 报；没禁用且没写 config ⇒ 报。
    /// </para>
    /// <para>
    /// <b>两句消息不同（<c>entry list config is missing</c> / <c>include config is missing</c>）</b>
    /// 因为它们缺的是两种东西：一个组的子行、一个 include 的文件名。合并成一句会让用户
    /// 不知道该往哪补。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task RecordsDormantCarriersAsChildlessTreesAndNamesTheMissingConfigOtherwise()
    {
        var plugins = new PluginTable()
            .Register(Group.PluginName, Group.Define())
            .Register(EntryFileTree.PluginName, EntryFileTree.Define(PhysicalFileSystem.Instance, SystemClock.Instance));

        EntryOptions[] rows =
        [
            new() { Name = Group.PluginName, Disabled = true },
            new() { Name = EntryFileTree.PluginName, DisabledExpression = "ctx.disabled" },
            new() { Name = Group.PluginName, Disabled = true, Group = true },
            new() { Name = EntryFileTree.PluginName },
        ];

        var dump = await CollectAsync(plugins, rows);

        Assert.Equal(
            [ConfigSchemaTree.Group, ConfigSchemaTree.Include, ConfigSchemaTree.Group, ConfigSchemaTree.Include],
            dump.Entries.Select(entry => entry.Tree).ToArray());
        Assert.Equal(
            [
                (ConfigSchemaDiagnosticLevel.Error, "/2", "entry list config is missing"),
                (ConfigSchemaDiagnosticLevel.Error, "/3", "include config is missing"),
            ],
            dump.Diagnostics.Select(item => (item.Level, item.Path!, item.Message)).ToArray());
    }

    /// <summary>没声明 Config 是 <c>absent</c>，声明了但不是原生节点是 <c>unsupported</c>，读不出来是 <c>error</c>。</summary>
    /// <remarks>
    /// <para>
    /// <b>三种"没有 schema"必须分得开</b>：<c>absent</c> 不影响 <c>complete</c>（"这个插件没有配置"
    /// 是正常情形），<c>unsupported</c> 与 <c>error</c> 都让整份文档不完整。
    /// </para>
    /// <para>
    /// <b>最后那一行没有名字。</b> 上游的行是结构化类型，"缺 name"是一个行级错误；
    /// 本仓的 <see cref="EntryOptions.Name"/> 是 <c>string</c>（缺的时候是空串），于是它解析不到插件、
    /// 报的是 <c>error</c>——<b>而空串不许被写进文档</b>：那会变成一条 <c>name: ''</c> 的约束规则，
    /// 一条永远不会有人写的规则（这一句挡的是"把 <c>row.Name</c> 直接塞进条目"）。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task DistinguishesAbsentUnsupportedAndFailedDeclarations()
    {
        var plugins = new PluginTable()
            .Register("noop", Declared(null))
            .Register("standard", Declared(new ForeignSchema()));

        EntryOptions[] rows =
        [
            new() { Name = "noop" },
            new() { Name = "standard" },
            new() { Name = "missing" },
            new() { Id = "unnamed" },
        ];

        var dump = await CollectAsync(plugins, rows);

        Assert.False(dump.Complete);
        Assert.Equal(
            [
                ConfigSchemaEntryStatus.Absent,
                ConfigSchemaEntryStatus.Unsupported,
                ConfigSchemaEntryStatus.Error,
                ConfigSchemaEntryStatus.Error,
            ],
            dump.Entries.Select(entry => entry.Status).ToArray());
        Assert.Equal(new string?[] { "/1", "/2", "/3" }, dump.Diagnostics.Select(item => item.Path).ToArray());
        Assert.Equal("Config is not a native Schemastery schema", dump.Diagnostics[0].Message);

        var rendered = (List<object?>)((JsonMap)dump.Document["x-cordis"]!)["entries"]!;
        Assert.Null(dump.Entries[3].Name);
        Assert.False(((JsonMap)rendered[3]!).ContainsKey("name"));
        Assert.Equal("unnamed", ((JsonMap)rendered[3]!)["id"]);
    }

    /// <summary>认不出的载体要报出来，而不是静默少收集一棵子树；报错不改 <c>status</c>。</summary>
    /// <remarks>
    /// <para>
    /// <b>这条判的是两件容易连在一起做错的事。</b> ① 认不出就当作"不是载体"（<c>Carrier == None</c>）
    /// 会让子行静默消失——那份 schema 看上去完好，<c>complete: true</c>，而用户写的子树在里面
    /// 一行都没有；② 顺手把 <c>status</c> 改成 <c>error</c> 看起来"更严格"，但那是上游明确不做的：
    /// 那一行的<b>声明</b>没问题（它连 Config 都没有），坏的是"它下面那些行看不见"。
    /// </para>
    /// <para>
    /// <b>这一条在本仓比上游更窄。</b> 上游的标记可以被任意子类继承，于是"跨副本的 Include"
    /// 走的是同一条分支；本仓没有继承这条自动路径（插件是委托，<c>C036</c>），
    /// 于是只剩"声明方自己写了 <see cref="TreeCarrier.Unrecognized"/>"这一种输入。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ReportsUnrecognizedCarriersInsteadOfOmittingTheirChildren()
    {
        var plugins = new PluginTable().Register(
            "other-include",
            new Plugin(static (_, _) => Effect.None.Instance, "other-include")
            {
                Carrier = TreeCarrier.Unrecognized,
            });

        EntryOptions[] rows =
        [
            new()
            {
                Id = "other-include",
                Name = "other-include",
                Config = Map(("path", "./unused.yml"), ("initial", List(RowMap("noop")))),
            },
        ];

        var dump = await CollectAsync(plugins, rows);

        var entry = Assert.Single(dump.Entries);
        Assert.Equal("/0", entry.Path);
        Assert.Equal("other-include", entry.Id);
        Assert.Null(entry.Tree);
        Assert.Equal(ConfigSchemaEntryStatus.Absent, entry.Status);
        Assert.False(dump.Complete);
        Assert.Single(dump.Diagnostics);
        Assert.Equal("/0", dump.Diagnostics[0].Path);
        Assert.Contains("unrecognized Loader tree carrier", dump.Diagnostics[0].Message, StringComparison.Ordinal);
    }

    /// <summary>组的 <c>config</c> 写成表达式时，错报在那一行自己身上。</summary>
    /// <remarks>
    /// <b>错的位置决定用户去哪里找。</b> 这里没有"子行"可言（配置是一个表达式节点），
    /// 所以报的必须是 <c>/0</c> 而不是 <c>/0/config/0</c>——后者会指向一个不存在的位置。
    /// 顺带钉住"载体/子行的失败不改 <c>status</c>"：这一行的声明是好的，它是 <c>absent</c>。
    /// </remarks>
    [Fact]
    public async Task ReportsAnExpressionGroupConfigAtTheRowItself()
    {
        var plugins = new PluginTable().Register(Group.PluginName, Group.Define());

        EntryOptions[] rows = [new() { Name = Group.PluginName, Config = new JsExpression("never") }];

        var dump = await CollectAsync(plugins, rows);

        Assert.Equal(ConfigSchemaEntryStatus.Absent, dump.Entries[0].Status);
        Assert.Equal(ConfigSchemaTree.Group, dump.Entries[0].Tree);
        Assert.Equal(new string?[] { "/0" }, dump.Diagnostics.Select(item => item.Path).ToArray());
        Assert.Equal(
            "expected a literal entry list; config expressions are not evaluated",
            dump.Diagnostics[0].Message);
    }

    /// <summary>一层 include 失败时，兄弟行照常收集。</summary>
    /// <remarks>
    /// <b>"一棵子树看不见"不该让整份 schema 消失。</b> 这里的环在最里层被发现，
    /// 于是诊断落在<b>最里面那条 include 行自己身上</b>（不是根，也不是第一个文件），
    /// 而 <c>/1</c> 照常出现在文档里。把异常抛到外层（或是干脆不包那一层 try）的后果
    /// 不是报错变多，而是<b>后面的行一行都不出现</b>——那份 schema 会安静地少掉一整片配置。
    /// </remarks>
    [Fact]
    public async Task KeepsSiblingRowsWhenAnIncludeFails()
    {
        File.WriteAllText(Path.Join(_root, "a.yml"), "- name: cordis:include\n  config:\n    path: ./b.yml\n");
        File.WriteAllText(Path.Join(_root, "b.yml"), "- name: cordis:include\n  config:\n    path: ./a.yml\n");

        var plugins = new PluginTable()
            .Register(EntryFileTree.PluginName, EntryFileTree.Define(PhysicalFileSystem.Instance, SystemClock.Instance))
            .Register("noop", Declared(SchemaNode.String()));

        EntryOptions[] rows =
        [
            new() { Name = EntryFileTree.PluginName, Config = Map(("path", "./a.yml")) },
            new() { Name = "noop" },
        ];

        var dump = await CollectAsync(plugins, rows);

        Assert.Equal(
            ["/0", "/0/include/0", "/0/include/0/include/0", "/1"],
            dump.Entries.Select(entry => entry.Path).ToArray());

        // 环是在**第三次**展开时才认出来的：`a.yml` 已经进了已访问集合，而 `b.yml` 的子行又指向它。
        // 那个 `/0/include/0/include/0` 的条目已经被记下来了（上游也是先 push 再展开），
        // 于是它在文档里是一条 `absent`——它不是错的，它是那个文件里的那条 include 行。
        Assert.Equal(new string?[] { "/0/include/0/include/0" }, dump.Diagnostics.Select(item => item.Path).ToArray());
        Assert.Equal(
            "include cycle at " + Path.GetFullPath(Path.Join(_root, "a.yml")),
            dump.Diagnostics[0].Message);
        Assert.Equal(ConfigSchemaEntryStatus.Schema, dump.Entries[3].Status);
    }

    /// <summary>同一个 id 出现两次时索引取后到的那一行，且 include 内部的 id 不进这份索引。</summary>
    /// <remarks>
    /// <para>
    /// <b>补丁的目标索引只覆盖根树。</b> include 里的 id 有自己的一份索引（<c>includePatch</c>），
    /// 把它并进来会让"一条 overlay 补丁打到哪个节点"取决于某个 include 文件里恰好写了什么。
    /// </para>
    /// <para>
    /// <b>判据读的是 <c>$defs.patch.allOf</c> 里那条规则的 <c>config</c> 引用</b>——它指向谁的
    /// <c>configN</c>，就是"补丁被约束成什么形状"。索引错了这一格会指向另一条，
    /// 而文档看上去依然完整。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task UsesTheLastRootTreeIdAndKeepsIncludeLocalIdsOutOfTheIndex()
    {
        File.WriteAllText(Path.Join(_root, "local.json"), """[{"id":"same","name":"boolean"}]""");

        var plugins = new PluginTable()
            .Register("number", Declared(SchemaNode.Number()))
            .Register("string", Declared(SchemaNode.String()))
            .Register("boolean", Declared(SchemaNode.Boolean()))
            .Register(EntryFileTree.PluginName, EntryFileTree.Define(PhysicalFileSystem.Instance, SystemClock.Instance));

        EntryOptions[] rows =
        [
            new() { Id = "same", Name = "number" },
            new() { Id = "same", Name = "string" },
            new() { Name = EntryFileTree.PluginName, Config = Map(("path", "./local.json")) },
        ];

        var dump = await CollectAsync(plugins, rows);

        Assert.True(Validates(dump, List(Map(("id", "same"), ("config", "value"))), "patchList"));

        // 3 是 number（`/0`）的合法配置：它必须**被拒**，因为 `same` 最后落在 `/1`（string）身上。
        Assert.False(Validates(dump, List(Map(("id", "same"), ("config", 3))), "patchList"));

        // true 是 boolean（include 里那一行）的合法配置：它必须被拒，因为 include 内部的 id
        // 不进这份索引（那一份索引是 `includePatch` 的事）。
        Assert.False(Validates(dump, List(Map(("id", "same"), ("config", true))), "patchList"));
    }

    /// <summary>索引里那个 id 属于一行<b>从没被走过</b>的行时，索引要把它删掉。</summary>
    /// <remarks>
    /// <para>
    /// <b>这是 <c>IndexTargets</c> 递归进组、又必须"读不到就删"的唯一可观察后果。</b>
    /// 一个 <c>group: true</c> 但<b>不是载体</b>的行：索引会走进它的 <c>config</c>（用户以为
    /// 那里的 id 存在），而 <c>walk</c> 不会——于是那个 id 的约束必须消失。少了 <c>Remove</c>，
    /// 补丁会按一条"早就走不到"的路径去校验：用户给一个不存在的节点写配置，schema 说"没问题"。
    /// </para>
    /// <para>
    /// <b>子行要与 <c>/0</c> 结构完全一样。</b> 那一格是判"按引用认行"还是"按值认行"的唯一差别：
    /// <see cref="EntryOptions"/> 是 record，按值比的两行相等，于是"从没走过的那一行"会被认成
    /// <c>/0</c>——索引留下一条指向 <c>/0</c> 的约束，而正确的行为是删掉它。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task DropsTheIndexForAnIdOwnedByARowThatWasNeverWalked()
    {
        var plugins = new PluginTable()
            .Register("number", Declared(SchemaNode.Number()))
            .Register("wrap", Declared(null));

        EntryOptions[] rows =
        [
            new() { Id = "same", Name = "number" },
            new()
            {
                Id = "wrap",
                Name = "wrap",
                Group = true,
                Config = Rows(new EntryOptions { Id = "same", Name = "number" }),
            },
        ];

        var dump = await CollectAsync(plugins, rows);

        Assert.Equal(["/0", "/1"], dump.Entries.Select(entry => entry.Path).ToArray());

        // 那条约束必须消失，所以任何形状的 config 都放行——**用一个 non-number 才判得住**：
        // 索引要是还指向 `/0`（number），下面这一格会变成 false。
        Assert.True(Validates(dump, List(Map(("id", "same"), ("config", "value"))), "patchList"));
    }

    /// <summary>调用方带进来的诊断被复制，不会被就地追加。</summary>
    /// <remarks>
    /// <b>判据是"调用方那个列表没变"。</b> 只看返回的文档里有没有那两条是不够的：
    /// <c>Build</c> 反正会把诊断重排成一个新列表，于是"是复制还是别名"在返回値上完全一样。
    /// 唯一能分开两者的观察点是<b>入参的长度</b>——收集期加进去的那一条如果落在了调用方的列表里，
    /// 说明这份诊断是共享的，而它在 <c>--dump-config-schema</c> 之外还会被别处读到。
    /// </remarks>
    [Fact]
    public async Task CopiesCallerDiagnosticsInsteadOfAppendingToTheirList()
    {
        var initial = new List<ConfigSchemaDiagnostic>
        {
            new(ConfigSchemaDiagnosticLevel.Error, "bundle could not be loaded"),
        };

        var dump = await CollectAsync(new PluginTable(), [new EntryOptions { Name = "missing" }], initial);

        Assert.Single(initial);
        Assert.Equal(
            ["bundle could not be loaded", "cannot resolve plugin \"missing\""],
            dump.Diagnostics.Select(item => item.Message).ToArray());
        Assert.False(dump.Complete);
        Assert.Equal("test", dump.Profile);
        Assert.Equal("Cordis configuration for profile test", dump.Document["title"]);
    }

    /// <summary>根配置里的相对 include 以 profile 目录为基址。</summary>
    /// <remarks>
    /// <b>把 profile 目录做深一层，这个判据才有意义。</b> 若基址写成"profile 的父目录"或
    /// 进程当前目录，<c>./child.yml</c> 会解到别处——通常是"文件不存在"，而如果恰好有个同名文件，
    /// 那份 schema 描述的就是另一个 profile 的配置。
    /// </remarks>
    [Fact]
    public async Task ResolvesTheRootIncludeRelativeToTheProfileDirectory()
    {
        var profile = Path.Join(_root, "profile");
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Join(profile, "child.yml"), "- name: noop\n");
        File.WriteAllText(Path.Join(_root, "child.yml"), "- name: nowhere\n");

        var plugins = new PluginTable()
            .Register(EntryFileTree.PluginName, EntryFileTree.Define(PhysicalFileSystem.Instance, SystemClock.Instance))
            .Register("noop", Declared(SchemaNode.String()));

        EntryOptions[] rows =
        [
            new() { Name = EntryFileTree.PluginName, Config = Map(("path", "./child.yml")) },
        ];

        var dump = await new ConfigSchemaCollector(PhysicalFileSystem.Instance, plugins)
            .CollectAsync("test", profile, rows);

        Assert.Equal(["/0", "/0/include/0"], dump.Entries.Select(entry => entry.Path).ToArray());
        Assert.Equal("noop", dump.Entries[1].Name);
        Assert.Empty(dump.Diagnostics);
    }

    /// <summary>组不换基址：它的子行仍按"写它的那个文件"所在目录解析。</summary>
    /// <remarks>
    /// <b>两条路都走得通时这个判据是绿的，所以必须让它们分岔。</b> include 文件在
    /// <c>pkg/</c> 里，它下面那个组里又有一条 <c>./two.yml</c>：按"写它的那个文件"解到
    /// <c>pkg/two.yml</c>（存在），按"profile 目录"解到 <c>two.yml</c>（不存在）。
    /// 组是<b>同一棵树里的一个节点</b>，不是另一个文件——把它的基址重置成根是很容易犯的错，
    /// 而症状只是"某些 include 里的子行不见了"。
    /// </remarks>
    [Fact]
    public async Task KeepsGroupChildrenOnTheIncludingFilesBaseDirectory()
    {
        var package = Path.Join(_root, "pkg");
        Directory.CreateDirectory(package);
        // `group: true` 是**本仓要求**的（C228）：`EntryDocument` 只把标了它的行的 config 读成子行，
        // 而 `cordis:group` 这个插件名不参与那个判断。上游不写也能跑，因为它的行是结构化类型。
        File.WriteAllText(Path.Join(package, "one.yml"), """
            - name: cordis:group
              group: true
              config:
                - name: cordis:include
                  config:
                    path: ./two.yml
            """);
        File.WriteAllText(Path.Join(package, "two.yml"), "- name: noop\n");

        var plugins = new PluginTable()
            .Register(Group.PluginName, Group.Define())
            .Register(EntryFileTree.PluginName, EntryFileTree.Define(PhysicalFileSystem.Instance, SystemClock.Instance))
            .Register("noop", Declared(SchemaNode.String()));

        EntryOptions[] rows =
        [
            new() { Name = EntryFileTree.PluginName, Config = Map(("path", "./pkg/one.yml")) },
        ];

        var dump = await CollectAsync(plugins, rows);

        Assert.Equal(
            ["/0", "/0/include/0", "/0/include/0/config/0", "/0/include/0/config/0/include/0"],
            dump.Entries.Select(entry => entry.Path).ToArray());
        Assert.Empty(dump.Diagnostics);
    }

    /// <summary>组行没标 <c>group: true</c> 时，它的 <c>config</c> 到不了"子行"这一步（<c>C228</c>）。</summary>
    /// <remarks>
    /// <para>
    /// <b>这是本仓比上游严格的一格，判据钉住现状并写明它该被谁改。</b> 配置文件里
    /// <c>- name: cordis:group</c> 不写 <c>group: true</c> 时，<see cref="EntryDocument.ParseRow"/>
    /// 不把 <c>config</c> 那段数组读成子行（它只在 <c>group == true</c> 时读），于是这里拿到的是
    /// "字典的列表"，报的是"不是一批行"。上游两种写法都能跑——它的行是结构化类型，
    /// <c>config</c> 里那段数组本来就能当行用。
    /// </para>
    /// <para>
    /// <b>启动路径上是同一个后果，所以这不是收集层新引入的偏差。</b> <c>Group.ParseConfig</c>
    /// 只收 <see cref="EntryOptions"/>，同样的配置在启动时也会抛。真正该改的是
    /// <see cref="EntryDocument"/> 那个条件（<c>C228</c> 是 gap，不是"已接受"）。
    /// 这条用例留在这里的作用是：<b>改那一处的人会撞到它</b>，撞到之后要把
    /// "组行不必写 <c>group: true</c>"这一条一起做掉，而不是顺手把这句话改掉。
    /// </para>
    /// <para>
    /// ⚠️ **§365 时效标注**：上面两段是 §164 时点的快照，描述的"本仓比上游严格"
    /// 已在 §365 收口：配置前端 <see cref="EntryDocument.ParseRow"/> 现在按插件名判，
    /// 不写 <c>group: true</c> 的 <c>cordis:group</c> 行其子行同样读得成行。
    /// 原文保留作历史。<b>但本条用例本身不判配置前端</b> —— 它手搓的
    /// <c>EntryOptions</c> 直接把一段"字典的列表"塞进 <c>Config</c>，绕过
    /// <see cref="EntryDocument"/>；它钉的是收集层对"不成形的 config"报的那句诊断，
    /// 这一格与 <c>C228</c> 是否收口无关，因此<b>断言逐字不变</b>。
    /// 配置前端那一格由同文件新增的
    /// <c>ExpandsAGroupWhoseGroupMarkerWasOmitted</c> 从 YAML 真入口判。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ReportsAGroupWhoseChildrenWereNeverReadAsRows()
    {
        var plugins = new PluginTable()
            .Register(Group.PluginName, Group.Define())
            .Register("noop", Declared(SchemaNode.String()));

        EntryOptions[] rows =
        [
            new()
            {
                Name = Group.PluginName,
                Group = true,
                Config = new List<object?> { Map(("name", "noop")) },
            },
        ];

        var dump = await CollectAsync(plugins, rows);

        Assert.Equal(["/0"], dump.Entries.Select(entry => entry.Path).ToArray());
        Assert.Equal(
            "expected a literal entry list; config expressions are not evaluated",
            Assert.Single(dump.Diagnostics).Message);
    }

    /// <summary>组行没写 <c>group: true</c> 时，子行仍进得了 schema 文档（<c>C228</c> 已结账）。</summary>
    /// <remarks>
    /// <para>
    /// <b>真入口是 YAML 文本 → <see cref="YamlConfig.Load"/> → <see cref="EntryDocument.Parse"/>
    /// → <see cref="ConfigSchemaCollector"/>。</b> 手搓 <c>EntryOptions</c> 的判据绕过了
    /// <c>ParseRow</c> 那个条件，所以旧版只在收集层看到"字典的列表"；现在那一段从文件里
    /// 读出来就已经是行。上游 <c>app-boot/src/index.ts:469</c> 判的是
    /// <c>row.group === true || row.name === 'cordis:group'</c>。
    /// </para>
    /// <para>
    /// <b>换判据方向 ≠ 删判据</b>（§364 同口径）：旧的"本仓比上游严格"那一格收口之后，
    /// 同一观察面必须改钉**等价后果**——子行真的进文档、零诊断、载体仍是 Group——
    /// 而不是把用例删掉或改成一句恒真的话。旧用例保留在上方，钉收集层自己的诊断分支。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ExpandsAGroupWhoseGroupMarkerWasOmitted()
    {
        var plugins = new PluginTable()
            .Register(Group.PluginName, Group.Define())
            .Register("noop", Declared(SchemaNode.String()));

        var rows = EntryDocument.Parse(YamlConfig.Load("""
            - name: cordis:group
              config:
                - id: child
                  name: noop
            """));

        var dump = await CollectAsync(plugins, rows);

        Assert.Equal(["/0", "/0/config/0"], dump.Entries.Select(entry => entry.Path).ToArray());
        Assert.Equal(ConfigSchemaTree.Group, dump.Entries[0].Tree);
        Assert.Equal("noop", dump.Entries[1].Name);
        Assert.Empty(dump.Diagnostics);

        // 正对照：写了标记的老路径一样展开，不是"只认名字、把标记那支废掉"。
        var marked = EntryDocument.Parse(YamlConfig.Load("""
            - name: cordis:group
              group: true
              config:
                - id: child
                  name: noop
            """));
        var markedDump = await CollectAsync(plugins, marked);
        Assert.Equal(
            dump.Entries.Select(entry => entry.Path).ToArray(),
            markedDump.Entries.Select(entry => entry.Path).ToArray());
        Assert.Empty(markedDump.Diagnostics);
    }

    /// <summary>子行的合成失败时，兄弟行照常在文档里（上游那条 <c>it.each</c> 的三行）。</summary>
    /// <param name="kind">哪一种合成失败。</param>
    /// <remarks>
    /// <para>
    /// <b>三种失败的形状不同，落地的那句话是同一句。</b> ① <c>initial</c> 里混着 <c>null</c>；
    /// ② 补丁的 <c>insert</c> 里混着 <c>null</c>；③ 组的子行里混着 <c>null</c>。
    /// 用户看到的是"子声明不可用"，底层那个"某一行不是映射"进 <c>InnerException</c>——
    /// 因为"这棵树看不见了"才可操作，而"第 2 个元素是 null"对他没有用。
    /// </para>
    /// <para>
    /// <b>兄弟行必须还在。</b> 这条与本类里"环"那条打的是同一个面，但失败的<b>来源</b>不同：
    /// 那条是文件系统/图，这条是配置数据本身。少了它，一个 <c>null</c> 元素就能让整份 schema 少掉后面所有行。
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData("initial 里混着 null")]
    [InlineData("insert 里混着 null")]
    [InlineData("组的子行里混着 null")]
    public async Task ReportsUnavailableChildrenWithoutLosingSiblings(string kind)
    {
        List<object?> initial = [];
        List<object?> patches = [];
        switch (kind)
        {
            case "initial 里混着 null":
                initial = List((object?)null, RowMap("noop"));
                patches = List(Map(("id", "noop"), ("disabled", true)));
                break;
            case "insert 里混着 null":
                patches = List(Map(("insert", List((object?)null))));
                break;
            default:
                initial = List((object?)Map(
                    ("name", "cordis:group"),
                    ("group", true),
                    ("config", List((object?)null))));
                patches = List(Map(("id", "noop"), ("disabled", true)));
                break;
        }

        var plugins = new PluginTable()
            .Register(EntryFileTree.PluginName, EntryFileTree.Define(PhysicalFileSystem.Instance, SystemClock.Instance))
            .Register("noop", Declared(SchemaNode.String()));

        EntryOptions[] rows =
        [
            new()
            {
                Name = EntryFileTree.PluginName,
                Config = Map(("path", "./missing.yml"), ("initial", initial), ("patches", patches)),
            },
            new() { Name = "noop" },
        ];

        var dump = await CollectAsync(plugins, rows);

        Assert.Equal(["/0", "/1"], dump.Entries.Select(entry => entry.Path).ToArray());
        var diagnostic = Assert.Single(dump.Diagnostics);
        Assert.Equal("/0", diagnostic.Path);
        Assert.Contains("child declarations are unavailable", diagnostic.Message, StringComparison.Ordinal);
        Assert.False(dump.Complete);
    }

    private Task<ConfigSchemaDump> CollectAsync(
        IPluginSource plugins,
        IReadOnlyList<EntryOptions> rows,
        IReadOnlyList<ConfigSchemaDiagnostic>? initial = null) =>
        new ConfigSchemaCollector(PhysicalFileSystem.Instance, plugins)
            .CollectAsync("test", _root, rows, initial);

    /// <summary>一份声明：只有配置校验器（或什么都没有），入口永不运行。</summary>
    /// <param name="config">配置校验器。</param>
    /// <returns>声明。</returns>
    private static Plugin Declared(IConfigSchema? config) =>
        new(static (_, _) => Effect.None.Instance, config: config);

    /// <summary>拿生成的文档当校验器判一个值（上游那个 <c>validates()</c>，用 ajv 的那半条链）。</summary>
    /// <param name="dump">文档。</param>
    /// <param name="value">实例。</param>
    /// <param name="definition">要判的 <c>$defs</c> 名字。</param>
    /// <returns>通过时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>判"补丁打到哪个节点"只能这么判。</b> 直接读 <c>$defs.patch.allOf</c> 里那条规则的
    /// <c>$ref</c> 会判成"我的实现生成的东西与我期望的字符串相同"，而这里判的是
    /// <b>"一份配置能不能通过"</b>——用户看得见的那件事。
    /// </remarks>
    private static bool Validates(ConfigSchemaDump dump, object? value, string definition)
    {
        var root = new JsonMap();
        root.Set("$schema", dump.Document["$schema"]);
        root.Set("$defs", dump.Definitions);
        root.Set("$ref", "#/$defs/" + definition);
        return JsonSchemaMatch.Matches(root, value);
    }

    private static List<EntryOptions> Rows(params EntryOptions[] rows) => [.. rows];

    private static Dictionary<string, object?> RowMap(string name) => Map(("id", name), ("name", name));

    private static Dictionary<string, object?> Map(params (string Key, object? Value)[] pairs)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            map[key] = value;
        }

        return map;
    }

    private static List<object?> List(params object?[] items) => [.. items];

    /// <summary>一个声明了配置校验器、但不是原生 Schemastery 节点的插件（上游那些 <c>~standard</c> / 裸对象的替身）。</summary>
    private sealed class ForeignSchema : IConfigSchema
    {
        public ConfigValidationResult Validate(object? value) => ConfigValidationResult.Ok(value);
    }
}
