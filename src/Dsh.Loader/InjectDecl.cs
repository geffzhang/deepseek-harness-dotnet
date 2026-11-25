namespace Dsh.Loader;

/// <summary>
/// 一条配置行上的依赖声明（上游 <c>Inject = (keyof M)[] | { [K in keyof M]?: M[K] }</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游这个字段有两种写法，而本仓原先只认一种。</b> 上游 `vendor/cordis/src/registry.ts:19`：
/// <code>
/// export type Inject = (keyof M)[] | { [K in keyof M]?: M[K] }
/// </code>
/// 数组形态是"我只要这些服务，不需要拦截配置"的简写
/// （上游的 `dsh-headless` 就写着 <c>inject: [headlessStartup]</c>）；
/// 映射形态是"要这个服务，并且给它一份拦截配置"。
/// 本仓原先把它写成 <c>IReadOnlyDictionary&lt;string, object?&gt;?</c>，
/// 于是**数组形态在解析期就炸**（<c>config entry key 'inject' must be a mapping</c>），
/// 而那条炸掉的是**整个 bundle**（`LoadProfileDirectory` 把异常收进 `skippedBundles`）。
/// </para>
/// <para>
/// <b>两种形态必须都记住，不能只留归一化后的映射。</b> 这是本类型存在的全部理由：
/// `--dump-config` 的输出会**把 <c>inject</c> 原样写回**，上游写出来的是
/// <code>
///   inject:
///     - headlessStartup
/// </code>
/// 而不是
/// <code>
///   inject:
///     headlessStartup: null
/// </code>
/// 只留映射的话，dump 输出会与上游**字节不同**，而 dump 的全部用途就是给人看/与上游比对。
/// </para>
/// <para>
/// <b>归一化发生在使用点，不在解析点。</b> 上游也是这么分的：
/// <c>options.inject</c> 保持原形，直到 <c>Inject.resolve(fiber.entry.options.inject, fiber.inject)</c>
/// （`vendor/loader/src/index.ts:134`）才转成映射灌给 fiber。
/// 所以本仓的 <see cref="Resolve"/> 对应上游那个函数，调用点是
/// <see cref="Loader"/> 的 <c>internal/plugin</c> 处理里。
/// </para>
/// <para>
/// <b>它是值类型且只读。</b> 与 <see cref="EntryOptions"/> 里其它字段一样，
/// "补丁里没提到它"由外层的 <see cref="Dsh.Cosmokit.Optional{T}"/> 表达，
/// 这个类型自己只管"提到了，提到的是哪种"。
/// </para>
/// </remarks>
public readonly record struct InjectDecl
{
    /// <summary>这一次声明用的是哪种写法。</summary>
    public enum Form
    {
        /// <summary>没有声明（等价于上游的 <c>null</c>/<c>undefined</c>）。</summary>
        Absent,

        /// <summary>数组形态：<c>inject: [a, b]</c>。</summary>
        Names,

        /// <summary>映射形态：<c>inject: { a: null, b: {...} }</c>。</summary>
        Map,
    }

    private readonly Form _form;
    private readonly IReadOnlyList<string>? _names;
    private readonly IReadOnlyDictionary<string, object?>? _map;

    private InjectDecl(Form form, IReadOnlyList<string>? names, IReadOnlyDictionary<string, object?>? map)
    {
        _form = form;
        _names = names;
        _map = map;
    }

    /// <summary>没有声明。</summary>
    public static InjectDecl Absent => default;

    /// <summary>这一次声明的写法。</summary>
    public Form Kind => _form;

    /// <summary>数组形态的名字列表；不是该形态时为空。</summary>
    public IReadOnlyList<string> Names => _names ?? [];

    /// <summary>映射形态的映射；不是该形态时为空。</summary>
    public IReadOnlyDictionary<string, object?> Map =>
        _map ?? EmptyMap;

    private static readonly IReadOnlyDictionary<string, object?> EmptyMap =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>用数组形态造一份声明。</summary>
    /// <param name="names">服务名列表。</param>
    /// <returns>声明。</returns>
    public static InjectDecl OfNames(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return new InjectDecl(Form.Names, names, null);
    }

    /// <summary>用映射形态造一份声明。</summary>
    /// <param name="map">服务名 → 拦截配置（可以是 <see langword="null"/>）。</param>
    /// <returns>声明。</returns>
    public static InjectDecl OfMap(IReadOnlyDictionary<string, object?> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return new InjectDecl(Form.Map, null, map);
    }

    /// <summary>归一化成"服务名 → 拦截配置"的映射（上游 <c>Inject.resolve</c>）。</summary>
    /// <returns>映射；<see cref="Form.Absent"/> 时为空映射。</returns>
    /// <remarks>
    /// <para>
    /// <b>两条规则都照抄上游</b>（`vendor/cordis/src/registry.ts:71-88`）：
    /// 数组形态每个名字映射到 <see langword="null"/>；
    /// 映射形态每个键映射到 <c>value ?? null</c>——<b>注意那个 <c>?? null</c></b>，
    /// JS 里显式写了 <c>undefined</c> 的键也要变成 <see langword="null"/>。
    /// C# 侧 <c>Dictionary</c> 装不下 <c>undefined</c>，所以这条在类型上自然成立，
    /// 但**不要**因为"类型上成立"就把这层归一化省掉：调用方拿到的必须是同一个东西。
    /// </para>
    /// <para>
    /// <b>不去重、不排序。</b> 上游也不做。数组里写了两遍同一个名字就得到一次映射写入，
    /// 顺序按声明顺序——那是作者写的顺序，dump 写回时要能还原。
    /// </para>
    /// </remarks>
    public IReadOnlyDictionary<string, object?> Resolve()
    {
        if (_form == Form.Absent)
        {
            return EmptyMap;
        }

        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (_form == Form.Names)
        {
            foreach (var name in _names!)
            {
                result[name] = null;
            }

            return result;
        }

        foreach (var (name, value) in _map!)
        {
            result[name] = value;
        }

        return result;
    }

    /// <summary>写回用的裸值：数组形态给 <see cref="IReadOnlyList{T}"/>，映射形态给映射。</summary>
    /// <returns>能被 YAML 方言写出原形的值；<see cref="Form.Absent"/> 时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>这是 dump 输出与上游字节一致的关键。</b> 见类型注释里那段
    /// 「两种形态必须都记住」——写回必须还原作者写的那一种。
    /// </remarks>
    public object? WriteBack() => _form switch
    {
        Form.Names => _names,
        Form.Map => _map,
        _ => null,
    };

    /// <summary>拷一份脱钩的副本（容器与里面的值都拷）。</summary>
    /// <returns>副本。</returns>
    /// <remarks>
    /// <b>本类型是值类型，但值类型只保证"引用被复制"。</b> 内部的列表与映射仍然是
    /// 与入参共享的引用——调用方（`ProfileContext` 的 `Detach*` 系列）要的是
    /// 「改了副本不影响原件」，所以这里显式深拷一层。
    /// 与 <see cref="Dsh.Cosmokit.Optional{T}"/> 搭配时这一点尤其容易漏：
    /// `Optional&lt;InjectDecl&gt;` 的复制只复制那个 struct。
    /// </remarks>
    public InjectDecl Detach()
    {
        if (_form == Form.Names)
        {
            return OfNames([.. _names!]);
        }

        if (_form == Form.Map)
        {
            var copy = new Dictionary<string, object?>(_map!.Count, StringComparer.Ordinal);
            foreach (var (name, value) in _map)
            {
                copy[name] = value;
            }

            return OfMap(copy);
        }

        return Absent;
    }

    /// <summary>这个名字集合是不是与给定映射等价（判据用；不参与生产逻辑）。</summary>
    /// <param name="other">另一份声明。</param>
    /// <returns>归一化后相等。</returns>
    public bool SameAs(InjectDecl other)
    {
        var left = Resolve();
        var right = other.Resolve();
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var (name, value) in left)
        {
            if (!right.TryGetValue(name, out var otherValue)
                || !Equals(value, otherValue))
            {
                return false;
            }
        }

        return true;
    }
}
