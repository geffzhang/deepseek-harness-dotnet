namespace Dsh.Loader;

using Dsh.Cosmokit;

/// <summary>
/// 树里一个插件节点的配置（上游 <c>EntryOptions</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是"写回配置文件的那一行"，不是"插件拿到的配置"。</b> 区别在于：
/// <see cref="Config"/> 里可能还有未求值的表达式（上游的 <c>!!js</c> 节点），
/// 而插件拿到的是求值并校验之后的值。两件事分别由 <see cref="Entry"/> 与 fiber 管。
/// </para>
/// <para>
/// <b><see cref="Disabled"/> 为什么拆成两个字段。</b> 上游的类型写的是
/// <c>disabled?: boolean | null</c>，但运行时它可以是 <c>{__jsExpr: "..."}</c>——
/// 也就是说"这个插件要不要禁用"本身可以是个表达式（按环境变量决定）。
/// 上游靠 TS 的类型松弛把这个漏洞藏起来了；这里拆成 <see cref="Disabled"/> 与
/// <see cref="DisabledExpression"/> 两个字段，让"是表达式"这件事在类型上可见。
/// 两者互斥，<see cref="DisabledExpression"/> 非空时前者无意义。
/// </para>
/// </remarks>
public sealed record EntryOptions
{
    /// <summary>树内唯一 id；为空时由 <see cref="EntryTree.EnsureId"/> 生成。</summary>
    public string? Id { get; init; }

    /// <summary>插件标识（上游是模块 specifier；本仓由 <see cref="IPluginSource"/> 解释）。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>原始配置（可能含未求值的表达式）。</summary>
    public object? Config { get; init; }

    /// <summary>本节点是一个组（容器），不是插件。</summary>
    public bool? Group { get; init; }

    /// <summary>是否禁用；<see langword="null"/> 与 <see langword="false"/> 同义。</summary>
    public bool? Disabled { get; init; }

    /// <summary>禁用判定的表达式源；非空时覆盖 <see cref="Disabled"/>。</summary>
    public string? DisabledExpression { get; init; }

    /// <summary>本节点的依赖声明（数组或映射两形态，见 <see cref="InjectDecl"/>）。</summary>
    /// <remarks>
    /// <b>只有这一个字段是双形态。</b> 上游 <c>EntryOptions</c> 里
    /// <c>inject?: Inject | null</c>（`Inject = (keyof M)[] | { [K in keyof M]?: M[K] }`），
    /// 而 <c>intercept?: Dict | null</c>／<c>isolate?: Dict&lt;true | string&gt; | null</c>
    /// **只认映射**（`vendor/loader/lib/types/config/isolate.d.ts`）。
    /// 所以下面两个字段保持原类型，只动这一个。
    /// </remarks>
    public InjectDecl Inject { get; init; }

    /// <summary>
    /// 服务隔离声明：服务名 → <see langword="true"/>（本节点独享）或字符串标签（同名共享）。
    /// </summary>
    public IReadOnlyDictionary<string, object?>? Isolate { get; init; }

    /// <summary>服务拦截配置覆盖：服务名 → 配置。</summary>
    public IReadOnlyDictionary<string, object?>? Intercept { get; init; }

    /// <summary>
    /// 这一行**在源文件里**的键序（只用于 `--dump-config` 的输出，见 <c>C377</c> ③）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么需要它。</b> 上游 dump 走 `applyEntryPatches`，那里的覆盖是
    /// <c>target[key] = value</c>（`vendor/include/src/index.ts:119`）——
    /// JS 对象的规则是**已存在的键保持原位、新键追加到末尾**。
    /// 于是 base 层的 <c>{id, name, config}</c> 被补丁加了 <c>disabled</c> 之后是
    /// <c>{id, name, config, disabled}</c>——**`config` 在前**。
    /// </para>
    /// <para>
    /// <b>而 <see cref="ToOrderedPairs"/> 会把它排成 <c>{id, name, disabled, config}</c></b>
    /// （那对应上游 `Entry.update()` 的 `sortKeys`：`config` 恒在末尾）。
    /// 两条路径规则不同，而 `EntryOptions` 是 record、**不保留源文件的键序**——
    /// 所以要在这里把原序记下来。
    /// </para>
    /// <para>
    /// <b>它是纯附加信息，不参与任何语义判定。</b> 不填（默认空）时
    /// <see cref="ToOrderedPairs"/> 的行为与以前完全一致，所有既有构造点不用改。
    /// 只有 <see cref="Dsh.Config.EntryDocument.ParseRow"/> 会填它。
    /// </para>
    /// </remarks>
    public IReadOnlyList<string> SourceKeyOrder { get; init; } = [];

    /// <summary>不是组。</summary>
    public bool IsGroup => Group is true;

    /// <summary>
    /// 按上游 <c>sortKeys</c> 的口径给出写回顺序。
    /// </summary>
    /// <returns>键值对，顺序即写回顺序。</returns>
    /// <remarks>
    /// <para>
    /// 顺序是 <c>id</c>、<c>name</c>、其余按键名字母序、<c>config</c> 最后。
    /// <b>这不是审美，是配置文件的可读性契约</b>：上游每次写回都重排，
    /// 于是人工编辑过的顺序会被抹掉，而"抹成什么样"决定了 diff 是否稳定——
    /// 一个会被随机重排的配置文件，在版本控制里每次保存都是一整片改动。
    /// </para>
    /// <para>
    /// <b>排序用 <see cref="StringComparer.InvariantCulture"/>，不是当前文化。</b>
    /// 上游写的是 <c>a.localeCompare(b)</c>，没传 locale，于是结果取决于运行环境的 ICU 默认值——
    /// 同一个配置文件在不同机器上可能排出不同顺序，这是上游的一个不确定性。
    /// 本仓把它收敛成固定口径（<c>C046</c>）：宁可"与某台机器上的上游不同"，
    /// 也不要"每台机器上都可能不同"。
    /// </para>
    /// </remarks>
    public IReadOnlyList<KeyValuePair<string, object?>> ToOrderedPairs()
    {
        var rest = new List<KeyValuePair<string, object?>>();

        // 上游把表达式塞在 `disabled` 键里（类型上写 boolean，运行时可以是对象）。
        // 写回时也必须是同一个键名，否则配置文件里会多出一个上游不认识的 `disabledExpr`。
        object? disabled = DisabledExpression is not null
            ? new JsExpression(DisabledExpression)
            : Disabled;

        AddIfPresent(rest, "disabled", disabled);
        AddIfPresent(rest, "group", Group);

        // ⚠️ **`inject` 写回必须还原作者写的那个形态**（数组还是映射）。
        // 只写归一化后的映射会让 `--dump-config` 的输出与上游字节不同——
        // 上游对 `inject: [headlessStartup]` 写回的是
        //     inject:
        //       - headlessStartup
        // 而不是 `headlessStartup: null`。见 `InjectDecl` 的类注释。
        AddIfPresent(rest, "inject", Inject.Kind == InjectDecl.Form.Absent ? null : Inject.WriteBack());
        AddIfPresent(rest, "intercept", Intercept);
        AddIfPresent(rest, "isolate", Isolate);

        rest.Sort(static (left, right) =>
            string.Compare(left.Key, right.Key, StringComparison.InvariantCulture));

        var result = new List<KeyValuePair<string, object?>>(rest.Count + 3);
        AddIfPresent(result, "id", Id);
        AddIfPresent(result, "name", Name.Length > 0 ? Name : null);
        result.AddRange(rest);
        AddIfPresent(result, "config", Config);
        return result;
    }

    private static void AddIfPresent(List<KeyValuePair<string, object?>> target, string key, object? value)
    {
        if (value is not null)
        {
            target.Add(new KeyValuePair<string, object?>(key, value));
        }
    }
}

/// <summary>
/// 对 <see cref="EntryOptions"/> 的一次局部修改。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么不能直接用 <see cref="EntryOptions"/> 当补丁。</b> 上游的合并规则是
/// "补丁里出现了这个键 —— null 就删掉，非 null 就覆盖；没出现就不动"。
/// 三态，而 <c>EntryOptions</c> 的可空字段只有两态：null 到底是"没提到"还是"要删"，
/// 从值本身看不出来。少掉的那一态正是 <see cref="Optional{T}"/>。
/// </para>
/// <para>
/// 一个具体的后果：<c>new EntryOptions { Disabled = null }</c> 若是补丁，
/// 想改 <c>Name</c> 的人会顺手把 <c>Disabled</c> 也清掉——而且没有任何提示。
/// </para>
/// </remarks>
public sealed record EntryOptionsPatch
{
    /// <summary>新 id；设置后一般不再修改。</summary>
    public Optional<string?> Id { get; init; }

    /// <summary>新插件标识。</summary>
    public Optional<string?> Name { get; init; }

    /// <summary>新配置；显式设为 <see langword="null"/> 表示删掉配置。</summary>
    public Optional<object?> Config { get; init; }

    /// <summary>是否是组。</summary>
    public Optional<bool?> Group { get; init; }

    /// <summary>是否禁用。</summary>
    public Optional<bool?> Disabled { get; init; }

    /// <summary>禁用表达式源。</summary>
    public Optional<string?> DisabledExpression { get; init; }

    /// <summary>依赖声明（数组或映射两形态，见 <see cref="InjectDecl"/>）。</summary>
    /// <remarks>
    /// <b>只有这一个字段是双形态。</b> 上游 <c>EntryOptions</c> 里
    /// <c>inject?: Inject | null</c>（`Inject = (keyof M)[] | { [K in keyof M]?: M[K] }`），
    /// 而 <c>intercept?: Dict | null</c>／<c>isolate?: Dict&lt;true | string&gt; | null</c>
    /// **只认映射**。所以下面两个字段保持原类型，只动这一个。
    /// </remarks>
    public Optional<InjectDecl> Inject { get; init; }

    /// <summary>隔离声明。</summary>
    public Optional<IReadOnlyDictionary<string, object?>?> Isolate { get; init; }

    /// <summary>拦截配置。</summary>
    public Optional<IReadOnlyDictionary<string, object?>?> Intercept { get; init; }

    /// <summary>把一份完整配置包成"每个字段都提到"的补丁。</summary>
    /// <param name="options">完整配置。</param>
    /// <returns>补丁。</returns>
    /// <remarks>
    /// 新建节点时用：上游的 <c>create: true</c> 是<b>整体替换</b>而不是合并，
    /// 所以补丁必须把每个字段都说一遍（包括说"它是空的"），否则旧值会从上一个身份留到新身份上。
    /// </remarks>
    public static EntryOptionsPatch From(EntryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return new EntryOptionsPatch
        {
            Id = Optional<string?>.Of(options.Id),
            Name = Optional<string?>.Of(options.Name),
            Config = Optional<object?>.Of(options.Config),
            Group = Optional<bool?>.Of(options.Group),
            Disabled = Optional<bool?>.Of(options.Disabled),
            DisabledExpression = Optional<string?>.Of(options.DisabledExpression),
            Inject = Optional<InjectDecl>.Of(options.Inject),
            Isolate = Optional<IReadOnlyDictionary<string, object?>?>.Of(options.Isolate),
            Intercept = Optional<IReadOnlyDictionary<string, object?>?>.Of(options.Intercept),
        };
    }

    /// <summary>把补丁作用到一份配置上。</summary>
    /// <param name="current">当前配置。</param>
    /// <returns>新配置（不修改入参）。</returns>
    public EntryOptions ApplyTo(EntryOptions current)
    {
        ArgumentNullException.ThrowIfNull(current);

        return new EntryOptions
        {
            Id = Id.HasValue ? Id.Value : current.Id,
            Name = Name.HasValue ? Name.Value ?? string.Empty : current.Name,
            Config = Config.HasValue ? Config.Value : current.Config,
            Group = Group.HasValue ? Group.Value : current.Group,
            Disabled = Disabled.HasValue ? Disabled.Value : current.Disabled,
            DisabledExpression = DisabledExpression.HasValue
                ? DisabledExpression.Value
                : current.DisabledExpression,
            Inject = Inject.HasValue ? Inject.Value : current.Inject,
            Isolate = Isolate.HasValue ? Isolate.Value : current.Isolate,
            Intercept = Intercept.HasValue ? Intercept.Value : current.Intercept,
        };
    }
}
