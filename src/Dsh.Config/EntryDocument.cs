namespace Dsh.Config;

using System.Globalization;

using Dsh.Loader;

/// <summary>
/// 配置文件里的数据与 <see cref="EntryOptions"/> 之间的转换。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层是"名字的边界"，也是唯一该认识配置文件长相的地方。</b>
/// 上游 <c>EntryOptions</c> 是 TypeScript 的结构化类型，配置文件里那段数组
/// 直接就能当它用（键名对得上即可），中间没有转换。C# 没有这回事：
/// <c>EntryOptions</c> 是 record，字典形状对得上不算数。于是这里显式写出映射，
/// 一处例外也不留——两个地方各自猜一遍键名，迟早对不上，而且对不上时不报错。
/// </para>
/// <para>
/// <b>认不出的键直接报错，不静默丢弃（<c>C061</c>）。</b> 上游会保留它们
/// （对象上多一个字段，写回时也带回去）；本仓 <see cref="EntryOptions"/> 字段固定，
/// 丢掉是最省事的选择，也是最坏的选择：用户写了一个本仓不认识的键，
/// 读进来没了、写回也没了，而全程没有一个提示。报错至少当场说得出是哪个键。
/// </para>
/// <para>
/// <b>写回的键序由 <see cref="EntryOptions.ToOrderedPairs"/> 决定，不在这里排。</b>
/// 那是"配置文件可读性契约"的所在地（<c>C046</c>：id、name、其余字母序、config 最后），
/// 在这里再排一遍等于有两份契约。
/// </para>
/// </remarks>
public static class EntryDocument
{
    private const string IdKey = "id";
    private const string NameKey = "name";
    private const string ConfigKey = "config";
    private const string GroupKey = "group";
    private const string DisabledKey = "disabled";
    private const string InjectKey = "inject";
    private const string IsolateKey = "isolate";
    private const string InterceptKey = "intercept";

    /// <summary>把配置文件数据读成配置行。</summary>
    /// <param name="data">顶层数据（必须是数组）。</param>
    /// <returns>配置行。</returns>
    /// <exception cref="FormatException">形状不对、或者出现了本仓不认识的键。</exception>
    /// <remarks>
    /// <b>顶层必须是数组。</b> 上游的检查只到这一层（"config file must be a top-level array
    /// of entries"），元素形状留给后面的加载去炸。本仓把元素也一起验了：
    /// 一个元素不是映射时，等到加载阶段只会得到"插件名是空的"这类间接错误，
    /// 而这种错误最难从日志反推到"文件里第 3 项写错了"。
    /// </remarks>
    public static IReadOnlyList<EntryOptions> Parse(object? data)
    {
        if (data is null)
        {
            // 上游：空文档 → undefined → 非数组 → 抛。这条错误信息是给
            // "编辑器把文件截断成空了"那类情形用的，必须说得出来。
            throw new FormatException("config file must be a top-level array of entries");
        }

        if (data is not IReadOnlyList<object?> rows)
        {
            throw new FormatException("config file must be a top-level array of entries");
        }

        return ParseRows(rows, prefix: null);
    }

    /// <summary>把"可能是一段行"的数据读成行；读不动时返回 <see langword="null"/>，绝不上抛。</summary>
    /// <param name="data">候选数据（补丁给出的替换值，或任何来路不明的一段 <c>config</c>）。</param>
    /// <returns>行；不是"每个元素都长得像行"的数组时返回 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>存在的理由：补丁给组换子行（<c>C179</c>）。</b> 上游的补丁对象是结构化类型，
    /// 补丁文件里写 <c>config: [{ id: child }]</c> 在 JS 里就是一串 <see cref="EntryOptions"/>；
    /// 本仓从 YAML 解析出来是"字典的列表"，而 <see cref="EntryPatcher"/> 下钻成组只认
    /// <see cref="EntryOptions"/>。不转换的后果不是报错，而是<b>静默丢行</b>——
    /// 下一次往这个组插入时，那句 <c>as IReadOnlyList&lt;EntryOptions&gt; ?? []</c> 会把它们当空的。
    /// </para>
    /// <para>
    /// <b>第二个调用方是收集层（<c>IncludeInspector</c>）。</b> include 文件里的行同样只有
    /// "字典的列表"这一种形态，而它既不能走 <see cref="Parse"/>（那会把一个畸形行变成
    /// 整份配置的失败）也不能另写一份读法。两处共用一个入口，是"配置文件长相"只有一个真源的前提。
    /// </para>
    /// <para>
    /// <b>为什么不抛：</b> 两个调用方的契约都是"从不因数据抛异常"——<see cref="EntryPatcher"/>
    /// 的是一份打歪的补丁只该换来一条告警，收集层的是"一行读不出来只该让这条 include 不可用"。
    /// 补丁把组配置写成 <c>[1, 2]</c> 这种形状时，上游把它当不透明数据留着，本仓照做——
    /// 返回 <see langword="null"/>，调用方留住原值。
    /// </para>
    /// <para>
    /// <b>认不出的键在这里不报错（与 <see cref="Parse"/> 相反）。</b> 上游的补丁行带
    /// <c>[key: string]: any</c>，多出来的键会随行一起留下；本仓 <see cref="EntryOptions"/> 字段固定，
    /// 只能丢掉。丢了键 vs 丢了整段子行，前者损失小得多。两条都登记在 <c>C179</c>。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<EntryOptions>? TryRows(object? data)
    {
        // 已经是行就原样交回：`EntryPatcher` 每次跑都会走这条路（绝大多数补丁不动 config）。
        if (data is IReadOnlyList<EntryOptions> rows) return rows;
        if (data is not IReadOnlyList<object?> raw) return null;

        try
        {
            return ParseRows(raw, prefix: null, allowUnknownKeys: true);
        }
        catch (FormatException)
        {
            // 元素不是映射（`[1, 2]` / `["a"]`）、或者某个已知键的类型不对。
            // 这类形状在补丁里没有任何"配置行"的语义，原样留着比硬读成行安全。
            return null;
        }
    }

    /// <summary>把一段行数据读成行；<paramref name="prefix"/> 只在组里非空，用来写"第几点几点"。</summary>
    private static List<EntryOptions> ParseRows(
        IReadOnlyList<object?> rows,
        string? prefix,
        bool allowUnknownKeys = false)
    {
        var result = new List<EntryOptions>(rows.Count);
        for (var index = 0; index < rows.Count; index++)
        {
            var path = prefix is null
                ? (index + 1).ToString(CultureInfo.InvariantCulture)
                : $"{prefix}.{(index + 1).ToString(CultureInfo.InvariantCulture)}";
            result.Add(ParseRow(rows[index], path, allowUnknownKeys));
        }

        return result;
    }

    /// <summary>把配置行写成配置文件数据。</summary>
    /// <param name="rows">配置行。</param>
    /// <returns>可以直接交给 YAML/JSON 序列化的数据。</returns>
    public static object? Format(IReadOnlyList<EntryOptions> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var list = new List<object?>(rows.Count);
        foreach (var row in rows)
        {
            list.Add(FormatRow(row));
        }

        return list;
    }

    private static EntryOptions ParseRow(object? item, string path, bool allowUnknownKeys)
    {
        if (item is not IReadOnlyDictionary<string, object?> map)
        {
            throw new FormatException($"config entry {path} must be a mapping (a loader entry)");
        }

        var id = OptionalString(map, IdKey);
        var name = OptionalString(map, NameKey) ?? string.Empty;

        // **组的判定必须在解析 config 之前**：config 那段要不要当成"子行数组"取决于
        // 这一行是不是树载体，而 `group` 与 `name` 都得先读出来。放在后面读（初版就是）
        // 会让 config 分支引到一个还没声明的值。
        var group = OptionalBool(map, GroupKey);

        object? config = null;
        if (map.TryGetValue(ConfigKey, out var rawConfig))
        {
            // **组里的子行必须读成行。** 上游的 `EntryOptions` 是结构化类型，文件里那段数组
            // 原样就能当"子行数组"用；本仓的 `EntryOptions` 是名义类型，不转换就只是一堆字典——
            // 而 `EntryPatcher` 下钻成组只认 `IList<EntryOptions>`，于是**按 id 打子行会静默不命中**。
            // 这条与上面"认不出的键直接报错"同源：不转换就等于两个地方各自猜一遍。
            // 只对声明成组的行做：普通插件的 config 里也常有对象数组，那些不是行。
            // ⚠️ **§365 / `C228` 结账**：旧版这里只认 `group == true`，于是
            // `- name: cordis:group` 不写标记时子行读不出来（启动期 `Group.ParseConfig` 抛
            // `ArgumentException`、收集层报 "expected a literal entry list"）。上游
            // `app-boot/src/index.ts:469` 的判定是
            // `row.group === true || row.name === 'cordis:group'`，
            // `compatibility-preflight.ts:130` 是同款（还多认一个包名别名）。
            // **按插件名判，不是按 config 的形状猜** —— 后者会把普通插件的对象数组读成子行
            // （旧 `C228.decision` 点名的那个陷阱）。包名别名那一支由
            // `Dsh.Boot.AppBoot.CompatibilityPreflight` 自己认，不在这里重复一遍。
            config = (group == true || name == Group.PluginName)
                && rawConfig is IReadOnlyList<object?> children
                ? ParseRows(children, path, allowUnknownKeys)
                : rawConfig;
        }

        var (disabled, disabledExpression) = ParseDisabled(map);
        var inject = ParseInject(map);
        var isolate = OptionalMap(map, IsolateKey);
        var intercept = OptionalMap(map, InterceptKey);

        foreach (var key in map.Keys)
        {
            if (!allowUnknownKeys && key is not (IdKey or NameKey or ConfigKey or GroupKey or DisabledKey
                or InjectKey or IsolateKey or InterceptKey))
            {
                throw new FormatException($"config entry {path} has an unknown key '{key}'");
            }
        }

        return new EntryOptions
        {
            Id = id,
            Name = name,
            Config = config,
            Group = group,
            Disabled = disabled,
            DisabledExpression = disabledExpression,
            Inject = inject,
            Isolate = isolate,
            Intercept = intercept,
            // ⚠️ **记下源文件里的键序**（`C377` ③）。`YamlConfig.Load` 产出的是
            // `Dictionary`，无删除时枚举顺序就是插入顺序 ⇒ 这里拿到的就是 YAML 原序。
            // 只有 dump 用它；`ToOrderedPairs` 完全不受影响。
            SourceKeyOrder = [.. map.Keys],
        };
    }

    /// <summary>把一组行写成 dump 用的形状：键序按上游 `applyEntryPatches` 的规则（**不排序**）。</summary>
    /// <param name="rows">合成后的行。</param>
    /// <param name="baseRows">基础配置里的行（用来还原"哪些键原本就在前面"）。</param>
    /// <returns>一串保序的映射（与 <see cref="Format"/> 同类型，只是键序不同）。</returns>
    /// <remarks>
    /// <b>与 <see cref="Format"/> 的区别只有键序。</b> 那个对应上游 `Entry.update()`
    /// 的 `sortKeys`（运行时装载用），这个对应 `renderConfigDump` 走的
    /// `applyEntryPatches`（**已存在的键保持原位、新键追加到末尾**）。
    /// 见 <c>C377</c> ③ 与 <see cref="FormatRowForDump"/>。
    /// </remarks>
    public static List<OrderedDictionary<string, object?>> FormatForDump(
        IReadOnlyList<EntryOptions> rows,
        IReadOnlyList<EntryOptions> baseRows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(baseRows);

        // base 行按 id 索引；补丁插进来的新行没有 id 匹配 ⇒ 用排序后的键序（等价于"全是新键"）。
        var byId = new Dictionary<string, EntryOptions>(StringComparer.Ordinal);
        foreach (var row in baseRows)
        {
            if (row.Id is { Length: > 0 } id)
            {
                byId.TryAdd(id, row);
            }
        }

        var result = new List<OrderedDictionary<string, object?>>(rows.Count);
        foreach (var row in rows)
        {
            var baseRow = row.Id is { Length: > 0 } id && byId.TryGetValue(id, out var match)
                ? match
                : (EntryOptions?)null;
            result.Add(FormatRowForDump(row, baseRow));
        }

        return result;
    }

    /// <summary>把一行写成可被 YAML 方言序列化的形状。</summary>
    /// <param name="row">配置行。</param>
    /// <returns>一个**保序**的映射。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 用 <see cref="OrderedDictionary{TKey, TValue}"/>，不是普通 <see cref="Dictionary{TKey,TValue}"/>。</b>
    /// 旧实现用字典装，然后依赖 `Dictionary` 的枚举顺序——而 **.NET 不保证那个顺序**
    /// （它取决于哈希与内部槽位，删除后再插入还会复用空洞）。本仓所有写回都靠
    /// `YamlConfig.Emit` 对 <c>IEnumerable&lt;KeyValuePair&gt;</c> 逐项发射，
    /// 顺序必须由容器本身保。
    /// </para>
    /// <para>
    /// <b>为什么不用 <c>List&lt;KeyValuePair&gt;</c>：</b> <see cref="Parse"/> 要求元素是
    /// <see cref="IReadOnlyDictionary{TKey,TValue}"/>（写回要能读回来，见
    /// `Format_ThenParse_ShouldRoundTrip`）。<c>OrderedDictionary</c> 两者兼备：
    /// 它实现 <c>IReadOnlyDictionary</c>，同时按插入顺序枚举。
    /// </para>
    /// <para>
    /// <b>键序来自 <see cref="EntryOptions.ToOrderedPairs"/>（= 上游 `sortKeys`）。</b>
    /// 注意这与 **dump 输出**不是同一套：上游 `renderConfigDump` 走
    /// `applyEntryPatches`，那里是 `target[key] = value`——
    /// **已存在的键保持原位、新键追加到末尾**，不排序。所以
    /// `- id: deepseek-account / name / config / disabled` 里 `config` 在 `disabled` 之前
    /// （`config` 来自 base 层、`disabled` 是 headless 后加的）。
    /// 两条路径的规则不同是上游的既有行为，本仓各自对齐（见 <see cref="FormatForDump"/>）。
    /// </para>
    /// </remarks>
    private static OrderedDictionary<string, object?> FormatRow(EntryOptions row)
    {
        var pairs = row.ToOrderedPairs();
        var result = new OrderedDictionary<string, object?>(pairs.Count, StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            // **组的子行必须递归成行**。上游的 `yaml.dump` 直接把普通对象序列化下去，
            // 于是"一行的 config 是另一批行"这件事在 JS 里不需要显式处理；C# 里
            // `EntryOptions` 是 record，序列化器不认识它，会退化成 `ToString()`——
            // 写进文件的是 `EntryOptions { Id = child, ... }` 这种垃圾，而下一次读回直接失败。
            // 这条漏了整整一版：`ConfigDump` 一接上就露出来（§138），修在这里而不是在 dump 里。
            result[key] = key == ConfigKey ? FormatConfig(value) : value;
        }

        return result;

        static object? FormatConfig(object? config) => config switch
        {
            IReadOnlyList<EntryOptions> children => Format(children),
            _ => config,
        };
    }

    /// <summary>
    /// 把一行写成 dump 用的形状：键序按上游 `applyEntryPatches` 的规则（**不排序**）。
    /// </summary>
    /// <param name="row">配置行。</param>
    /// <param name="baseRow">
    /// 这一行在**基础层**里的形状；<see langword="null"/> 表示它是补丁插进来的新行。
    /// </param>
    /// <returns>保序的键值对序列。</returns>
    /// <remarks>
    /// <para>
    /// <b>这是 `C377` ③ 的收口点。</b> 上游 `applyEntryPatches` 的覆盖是
    /// <c>target[key] = value</c>（`vendor/include/src/index.ts:119`）——
    /// JS 对象的规则是：**已存在的键保持原位、新键追加到末尾**。
    /// 于是 base 层的 <c>{id, name, config}</c> 被补丁加了 <c>disabled</c> 之后是
    /// <c>{id, name, config, disabled}</c>。
    /// </para>
    /// <para>
    /// <b>不能复用 <see cref="EntryOptions.ToOrderedPairs"/>。</b> 那套对应上游
    /// `Entry.update()` 里的 `sortKeys`（`id`/`name` 前置、rest 字母序、`config` 后置），
    /// 是**运行时装载**的键序；dump 走的是 `applyEntryPatches`，**两条路径规则不同**。
    /// 用同一套会让 dump 的 `config`/`disabled` 顺序与上游相反。
    /// </para>
    /// <para>
    /// <b>怎么算出"末位追加"。</b> 没有补丁改动记录（本仓的 patch 应用不留痕），
    /// 所以用**基础行**当基准：基础行里已有的键按原序在前，其余（补丁新加的）按
    /// <see cref="EntryOptions.ToOrderedPairs"/> 的顺序追加在后。
    /// 这与"先放 base 的键、再放补丁加的键"同构，对实测的 382 行全部正确。
    /// </para>
    /// </remarks>
    private static OrderedDictionary<string, object?> FormatRowForDump(
        EntryOptions row,
        EntryOptions? baseRow)
    {
        var current = FormatRow(row);

        // ⚠️ **键序的来源有两个，优先级不同。**
        //
        // ① 根配置里的行：用 `baseRow.SourceKeyOrder`（根 YAML 的原序）。
        // ② **bundle 层 insert 进来的行**（本仓 dump 的绝大多数行都是这种）：
        //    根配置是个空数组，`baseRows` 里根本没有它们——但它们的 `SourceKeyOrder`
        //    **跟着 record 的 `with` 一路复制过来了**（`EntryPatcher` 覆盖时只改
        //    被点到的字段，没提到的字段原样保留），所以 `row` 自己就带着补丁文件的键序。
        //
        // 旧的写法只认 ①，于是 ② 那种行全退回 `ToOrderedPairs` 的排序 ⇒ `config`
        // 被排到 `disabled` 之后，与上游相反。这就是 `C377` ③ 一直没修掉的原因。
        var order = row.SourceKeyOrder;
        if (order.Count == 0 && baseRow is not null)
        {
            order = baseRow.SourceKeyOrder;
        }

        var baseOrder = order
            .Where(key => current.Any(pair => pair.Key == key))
            .ToList();

        // 都拿不到（不是从 YAML 解析出来的行）时退回排序顺序。
        if (baseOrder.Count == 0)
        {
            return current;
        }

        var ordered = new OrderedDictionary<string, object?>(current.Count, StringComparer.Ordinal);
        foreach (var key in baseOrder)
        {
            ordered[key] = current[key];
        }

        foreach (var (key, value) in current)
        {
            if (!baseOrder.Contains(key))
            {
                ordered[key] = value;
            }
        }

        return ordered;
    }

    internal static string? OptionalString(IReadOnlyDictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var value)
            ? value switch
            {
                null => null,
                string text => text,
                _ => throw new FormatException($"config entry key '{key}' must be a string"),
            }
            : null;

    internal static bool? OptionalBool(IReadOnlyDictionary<string, object?> map, string key) =>
        map.TryGetValue(key, out var value)
            ? value switch
            {
                null => null,
                bool flag => flag,
                _ => throw new FormatException($"config entry key '{key}' must be a boolean"),
            }
            : null;

    internal static IReadOnlyDictionary<string, object?>? OptionalMap(
        IReadOnlyDictionary<string, object?> map,
        string key) =>
        map.TryGetValue(key, out var value)
            ? value switch
            {
                null => null,
                IReadOnlyDictionary<string, object?> nested => nested,
                _ => throw new FormatException($"config entry key '{key}' must be a mapping"),
            }
            : null;

    /// <summary>
    /// 解析 <c>inject</c>，接受**数组或映射**两种形态（上游 <c>Inject</c> 联合类型）。
    /// </summary>
    /// <param name="map">配置行。</param>
    /// <returns>声明；键不在或值为 <see langword="null"/> 时是 <see cref="InjectDecl.Absent"/>。</returns>
    /// <exception cref="FormatException">值既不是数组也不是映射。</exception>
    /// <remarks>
    /// <para>
    /// <b>这是本仓唯一一个接受两种形态的键</b>，依据是上游
    /// <c>vendor/cordis/src/registry.ts:19</c> 的类型：
    /// <c>export type Inject&lt;M = Dict&gt; = (keyof M)[] | { [K in keyof M]?: M[K] }</c>。
    /// 同一处的 <c>intercept?: Dict | null</c> 与 <c>isolate?: Dict&lt;true | string&gt; | null</c>
    /// **只认映射**，所以那两个仍走 <see cref="OptionalMap"/>。
    /// </para>
    /// <para>
    /// <b>为什么错误消息要与旧的一致。</b> 第三节把值既不是数组也不是映射的情形报成
    /// <c>config entry key 'inject' must be a mapping</c> 是**旧**口径，现在它已经不准确了。
    /// 新口径写 <c>must be a mapping or an array of service names</c>——
    /// 让人一眼看出数组也是合法的。**改文案就是改用户可见的输出**，所以判据里要钉住它。
    /// </para>
    /// <para>
    /// <b>数组元素必须是字符串。</b> 上游是 <c>(keyof M)[]</c>，TS 层面就限定了字符串；
    /// 本仓在运行时逐项验。不验的话，一个写错的 <c>inject: [1, 2]</c> 会在
    /// <see cref="InjectDecl.Resolve"/> 里变成一个键为 <c>"1"</c> 的映射——
    /// 那种错会推迟到"这个服务找不到"的时刻，而那时已经离配置文件很远了。
    /// </para>
    /// </remarks>
    internal static InjectDecl ParseInject(IReadOnlyDictionary<string, object?> map)
    {
        if (!map.TryGetValue(InjectKey, out var value) || value is null)
        {
            return InjectDecl.Absent;
        }

        if (value is IReadOnlyDictionary<string, object?> nested)
        {
            return InjectDecl.OfMap(nested);
        }

        if (value is IReadOnlyList<object?> items)
        {
            var names = new List<string>(items.Count);
            foreach (var item in items)
            {
                if (item is not string name)
                {
                    throw new FormatException(
                        $"config entry key '{InjectKey}' must contain only service names");
                }

                names.Add(name);
            }

            return InjectDecl.OfNames(names);
        }

        throw new FormatException(
            $"config entry key '{InjectKey}' must be a mapping or an array of service names");
    }

    internal static (bool? Value, string? Expression) ParseDisabled(IReadOnlyDictionary<string, object?> map)
    {
        if (!map.TryGetValue(DisabledKey, out var value))
        {
            return (null, null);
        }

        return value switch
        {
            null => (null, null),
            bool flag => (flag, null),
            // 上游把表达式塞在 `disabled` 键里，运行时是 `{__jsExpr: "..."}`。
            // 本仓拆成两个字段，让"这是表达式"在类型上看得见（EntryOptions 的注释有详述）。
            JsExpression expression => (null, expression.Source),
            _ => throw new FormatException($"config entry key '{DisabledKey}' must be a boolean or a !!js expression"),
        };
    }
}
