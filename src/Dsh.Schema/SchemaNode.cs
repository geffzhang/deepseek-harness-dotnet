namespace Dsh.Schema;

using System.Globalization;

/// <summary>上游的 schema <c>type</c> 取值（开放字符串，不是 enum）。</summary>
/// <remarks>
/// <b>用字符串常量而不是 enum</b>：上游的 <c>type</c> 是开放集合——`Schema.extend(type, resolve)`
/// 允许运行时注册新类型，而 <c>toJSON</c> 又要把 <c>type</c> 原样写进 JSON。
/// 换成 enum 就得为"未知取值"编一个 case，那是另一种失真。
/// </remarks>
public static class SchemaTypes
{
    /// <summary>任意值。</summary>
    public const string Any = "any";

    /// <summary>不可能满足（只有 null 能通过，见 <c>never</c> 的实际语义）。</summary>
    public const string Never = "never";

    /// <summary>常量。</summary>
    public const string Const = "const";

    /// <summary>字符串。</summary>
    public const string String = "string";

    /// <summary>数字（JS 语义：只有一种 number）。</summary>
    public const string Number = "number";

    /// <summary>布尔。</summary>
    public const string Boolean = "boolean";

    /// <summary>函数/委托。</summary>
    public const string Function = "function";

    /// <summary>某个 CLR 类型的实例。</summary>
    public const string Is = "is";

    /// <summary>数组。</summary>
    public const string Array = "array";

    /// <summary>键值对（键也是 schema）。</summary>
    public const string Dict = "dict";

    /// <summary>定长元组。</summary>
    public const string Tuple = "tuple";

    /// <summary>对象（字段固定）。</summary>
    public const string Object = "object";

    /// <summary>联合（任一满足即可）。</summary>
    public const string Union = "union";

    /// <summary>交集（全部必须满足）。</summary>
    public const string Intersect = "intersect";

    /// <summary>校验后变换。</summary>
    public const string Transform = "transform";

    /// <summary>延迟构造（用于递归 schema）。</summary>
    public const string Lazy = "lazy";
}

/// <summary>一个 schema 节点（上游那个"可调用函数对象"在 C# 里的样子）。</summary>
/// <remarks>
/// <para>
/// <b>为什么它是个类，而不是一组接口。</b> 上游所有节点共用一个原型、靠 <c>type</c> 分派，
/// <c>meta</c> 在每种节点上都有。拆成 <c>IStringSchema</c> / <c>IObjectSchema</c> 会让
/// "给任意节点挂个 description" 变成不可能——而那正是上游最常用的写法。
/// 所以这里保留"一个类 + <c>Type</c> 字段"的形状，与上游同构。
/// </para>
/// <para>
/// <b>builder 方法全部返回新实例</b>（上游也是：它先 <c>Schema(this)</c> 克隆再改）。
/// 这条不是风格问题——配置 schema 通常在模块加载时构造一次、被多个 fiber 共享，
/// 就地修改会让"两个插件各自的 schema 变体"互相污染。
/// </para>
/// <para>
/// <b>唯一例外是 <see cref="Lazy"/> 的记忆化</b>：第一次校验时把 <see cref="Builder"/> 的结果存进
/// <see cref="Inner"/>，之后复用。就地写回是刻意的（否则每次校验都要重建一遍递归 schema），
/// 代价是它不可并发——与上游一致（C009），Cordis 侧本来就是单线程假设。
/// </para>
/// </remarks>
public sealed class SchemaNode : IConfigSchema
{
    private SchemaNode(string type, SchemaMeta? meta = null) => (Type, Meta) = (type, meta ?? new SchemaMeta());

    /// <summary>节点类型（<see cref="SchemaTypes"/> 之一，或上游扩展注册的自定义类型）。</summary>
    public string Type { get; }

    /// <summary>元数据。</summary>
    public SchemaMeta Meta { get; private set; }

    /// <summary>单层内层（<c>array</c> / <c>transform</c> / <c>lazy</c> / <c>dict</c> 的值 schema）。</summary>
    public SchemaNode? Inner { get; internal set; }

    /// <summary>成员列表（<c>tuple</c> / <c>union</c> / <c>intersect</c>）。</summary>
    public IReadOnlyList<SchemaNode>? List { get; private set; }

    /// <summary>字段表（<c>object</c>）。</summary>
    /// <remarks>
    /// 上游把这张表叫 <c>dict</c>（<c>schema.dict</c>）。C# 里要用 <c>Dict</c> 这个**工厂名**，
    /// 同一类型不能既有同名属性又有同名方法，于是属性改叫 <c>Fields</c>、工厂保持 <c>Dict(...)</c>——
    /// 插件作者写的那一面（<c>SchemaNode.Dict(...)</c>）与上游逐字对应，内部读的那一面更准确。
    /// </remarks>
    public IReadOnlyDictionary<string, SchemaNode>? Fields { get; private set; }

    /// <summary>键 schema（<c>dict</c> 的键，默认字符串）。</summary>
    public SchemaNode? SKey { get; private set; }

    /// <summary>常量值（<c>const</c>）。</summary>
    public object? Value { get; private set; }

    /// <summary>变换回调（<c>transform</c>）。</summary>
    public Func<object?, ValidationOptions, object?>? Callback { get; private set; }

    /// <summary>变换是否保留原始形状（<c>transform</c> 的第三个参数）。</summary>
    public bool Preserve { get; private set; }

    /// <summary>延迟构造器（<c>lazy</c>）。</summary>
    public Func<SchemaNode>? Builder { get; private set; }

    /// <summary>CLR 类型（<c>is</c>）。</summary>
    public Type? Constructor { get; private set; }

    // ── 静态工厂（上游 `Schema.xxx()`）─────────────────────────────────────

    /// <summary>任意值。</summary>
    /// <returns>节点。</returns>
    public static SchemaNode Any() => new(SchemaTypes.Any);

    /// <summary>任何非空值都不接受。</summary>
    /// <returns>节点。</returns>
    /// <remarks>
    /// <b>它的报错文案是 <c>expected nullable but got …</c></b>，因为上游的用途就是"这里只能空着"。
    /// 文案照抄——它确实该读作"我只接受 null"，而 <c>expected never</c> 会让人以为写错了。
    /// </remarks>
    public static SchemaNode Never() => new(SchemaTypes.Never);

    /// <summary>常量。</summary>
    /// <param name="value">唯一合法的值。</param>
    /// <returns>节点。</returns>
    public static SchemaNode Const(object? value) => new(SchemaTypes.Const) { Value = value };

    /// <summary>字符串。</summary>
    /// <returns>节点。</returns>
    public static SchemaNode String() => new(SchemaTypes.String);

    /// <summary>数字。</summary>
    /// <returns>节点。</returns>
    public static SchemaNode Number() => new(SchemaTypes.Number);

    /// <summary>布尔。</summary>
    /// <returns>节点。</returns>
    public static SchemaNode Boolean() => new(SchemaTypes.Boolean);

    /// <summary>函数（C# 里是委托）。</summary>
    /// <returns>节点。</returns>
    public static SchemaNode Function() => new(SchemaTypes.Function);

    /// <summary>某个 CLR 类型的实例。</summary>
    /// <param name="type">类型。</param>
    /// <returns>节点。</returns>
    public static SchemaNode Is(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return new SchemaNode(SchemaTypes.Is) { Constructor = type };
    }

    /// <summary>对象。</summary>
    /// <param name="dict">字段表。</param>
    /// <returns>节点。</returns>
    /// <remarks>与上游一致：对象节点的默认值天生是 <c>{}</c>，不是"没有默认值"。</remarks>
    public static SchemaNode Object(IReadOnlyDictionary<string, SchemaNode> dict)
    {
        ArgumentNullException.ThrowIfNull(dict);
        return new SchemaNode(SchemaTypes.Object, new SchemaMeta { Default = new Dictionary<string, object?>(StringComparer.Ordinal), DefaultPresent = true })
        {
            Fields = dict,
        };
    }

    /// <summary>键值对（键也要过 schema）。</summary>
    /// <param name="inner">值 schema。</param>
    /// <param name="key">键 schema；省略为字符串。</param>
    /// <returns>节点。</returns>
    public static SchemaNode Dict(SchemaNode inner, SchemaNode? key = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new SchemaNode(SchemaTypes.Dict, new SchemaMeta { Default = new Dictionary<string, object?>(StringComparer.Ordinal), DefaultPresent = true })
        {
            Inner = inner,
            SKey = key ?? String(),
        };
    }

    /// <summary>数组。</summary>
    /// <param name="inner">元素 schema。</param>
    /// <returns>节点。</returns>
    public static SchemaNode Array(SchemaNode inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return new SchemaNode(SchemaTypes.Array, new SchemaMeta { Default = new List<object?>(), DefaultPresent = true }) { Inner = inner };
    }

    /// <summary>定长元组。</summary>
    /// <param name="list">逐位 schema。</param>
    /// <returns>节点。</returns>
    public static SchemaNode Tuple(params SchemaNode[] list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return new SchemaNode(SchemaTypes.Tuple, new SchemaMeta { Default = new List<object?>(), DefaultPresent = true }) { List = list };
    }

    /// <summary>联合。</summary>
    /// <param name="list">成员。</param>
    /// <returns>节点。</returns>
    public static SchemaNode Union(params SchemaNode[] list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return new SchemaNode(SchemaTypes.Union) { List = list };
    }

    /// <summary>交集。</summary>
    /// <param name="list">成员。</param>
    /// <returns>节点。</returns>
    public static SchemaNode Intersect(params SchemaNode[] list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return new SchemaNode(SchemaTypes.Intersect) { List = list };
    }

    /// <summary>校验后变换。</summary>
    /// <param name="inner">先过的 schema。</param>
    /// <param name="callback">变换。</param>
    /// <param name="preserve">是否保留原始形状（决定要不要把变换结果回写给父对象）。</param>
    /// <returns>节点。</returns>
    /// <remarks>
    /// <b><paramref name="preserve"/> 的语义很容易看反：</b>它为 <see langword="false"/>（默认）时，
    /// 变换结果会被写回父对象的那个字段（"适配后的值"），于是调用方看到的原始配置被就地规范化了；
    /// 为 <see langword="true"/> 时只影响校验结果，原始配置保持原样。
    /// 上游用同一个回调算两遍（<c>callback(result)</c> 与 <c>callback(adapted)</c>），所以回调必须是纯的。
    /// </remarks>
    public static SchemaNode Transform(
        SchemaNode inner,
        Func<object?, ValidationOptions, object?> callback,
        bool preserve = false)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(callback);
        return new SchemaNode(SchemaTypes.Transform)
        {
            Inner = inner,
            Callback = callback,
            Preserve = preserve,
        };
    }

    /// <summary>延迟构造（递归 schema 唯一可行的写法）。</summary>
    /// <param name="builder">构造器。</param>
    /// <returns>节点。</returns>
    public static SchemaNode Lazy(Func<SchemaNode> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return new SchemaNode(SchemaTypes.Lazy) { Builder = builder };
    }

    /// <summary>自然数（≥ 0 的整数）。</summary>
    /// <returns>节点。</returns>
    public static SchemaNode Natural() => Number().Step(1).Min(0);

    /// <summary>百分比（0–1，步长 0.01）。</summary>
    /// <returns>节点。</returns>
    public static SchemaNode Percent() => Number().Step(0.01).Min(0).Max(1).Role("slider");

    // ── 实例 builder（上游 `schema.xxx()`，全部返回新实例）──────────────────

    /// <summary>设置默认值。</summary>
    /// <param name="value">默认值。</param>
    /// <returns>新节点。</returns>
    public SchemaNode Default(object? value) => WithMeta(meta => meta with
    {
        Default = value,
        DefaultPresent = true,
    });

    /// <summary>标记必填。</summary>
    /// <param name="value">是否必填。</param>
    /// <returns>新节点。</returns>
    /// <remarks>⚠️ §373 / <c>C224</c>：上游 setter 无条件写键，显式 <see langword="false"/> 也算写过；<see cref="SchemaMeta.HasRequired"/> 据此判覆盖。</remarks>
    public SchemaNode Required(bool value = true) =>
        WithMeta(meta => meta with { Required = value, RequiredPresent = true });

    /// <summary>校验失败时退回默认值而不是抛错。</summary>
    /// <param name="value">是否宽松。</param>
    /// <returns>新节点。</returns>
    /// <remarks>⚠️ §373 / <c>C224</c>：上游 setter 无条件写键，显式 <see langword="false"/> 也算写过；<see cref="SchemaMeta.HasLoose"/> 据此判覆盖。</remarks>
    public SchemaNode Loose(bool value = true) =>
        WithMeta(meta => meta with { Loose = value, LoosePresent = true });

    /// <summary>标记为稳定引用。</summary>
    /// <returns>新节点。</returns>
    public SchemaNode Volatile()
    {
        if (Meta.Volatile)
        {
            throw new InvalidOperationException("volatile schema is already wrapped");
        }

        return WithMeta(meta => meta with { Volatile = true });
    }

    /// <summary>上界。</summary>
    /// <param name="value">上界（含）。</param>
    /// <returns>新节点。</returns>
    public SchemaNode Max(double value) => WithMeta(meta => meta with { Max = value });

    /// <summary>下界。</summary>
    /// <param name="value">下界（含）。</param>
    /// <returns>新节点。</returns>
    public SchemaNode Min(double value) => WithMeta(meta => meta with { Min = value });

    /// <summary>步长。</summary>
    /// <param name="value">步长。</param>
    /// <returns>新节点。</returns>
    public SchemaNode Step(double value) => WithMeta(meta => meta with { Step = value });

    /// <summary>正则约束。</summary>
    /// <param name="pattern">正则。</param>
    /// <returns>新节点。</returns>
    public SchemaNode Pattern(SchemaPattern pattern) => WithMeta(meta => meta with { Pattern = pattern });

    /// <summary>描述（字符串形式）。</summary>
    /// <param name="text">描述。</param>
    /// <returns>新节点。</returns>
    /// <remarks>与 <see cref="Descriptions(IReadOnlyDictionary{string, object?})"/> 共占上游的同一个键，写字符串就盖掉表。</remarks>
    public SchemaNode Description(string text) => WithMeta(meta => meta with { Description = text, Descriptions = null });

    /// <summary>本地化描述（上游 <c>meta.description</c> 的对象形式）。</summary>
    /// <param name="table">语言 → 文案；插入顺序决定上游 <c>Object.values(...)[0]</c> 的「首值」。</param>
    /// <returns>新节点。</returns>
    /// <remarks>
    /// ⚠️ **§368 / <c>C224</c>**：这是 <c>projector.ts:399-408</c> 那一支的入口。
    /// 与字符串形式共占同一个键，写表就盖掉字符串；值故意留 <c>object?</c>，
    /// 好让「表里塞了不可表示的值」那一档也造得出来（上游 <c>:541</c>）。
    /// </remarks>
    public SchemaNode Descriptions(IReadOnlyDictionary<string, object?> table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return WithMeta(meta => meta with { Description = null, Descriptions = table });
    }

    /// <summary>挂一组展示徽标（上游 <c>meta.badges</c>）。</summary>
    /// <param name="value">徽标数据；投影器只搬运、不解释。</param>
    /// <returns>新节点。</returns>
    public SchemaNode Badges(object? value) => WithMeta(meta => meta with { Badges = value });

    /// <summary>对 UI 隐藏。</summary>
    /// <param name="value">是否隐藏。</param>
    /// <returns>新节点。</returns>
    /// <remarks>⚠️ §373 / <c>C224</c>：上游 setter 无条件写键，显式 <see langword="false"/> 也算写过；<see cref="SchemaMeta.HasHidden"/> 据此判覆盖。</remarks>
    public SchemaNode Hidden(bool value = true) =>
        WithMeta(meta => meta with { Hidden = value, HiddenPresent = true });

    /// <summary>UI 上禁用。</summary>
    /// <param name="value">是否禁用。</param>
    /// <returns>新节点。</returns>
    /// <remarks>⚠️ §373 / <c>C224</c>：上游 setter 无条件写键，显式 <see langword="false"/> 也算写过；<see cref="SchemaMeta.HasDisabled"/> 据此判覆盖。</remarks>
    public SchemaNode Disabled(bool value = true) =>
        WithMeta(meta => meta with { Disabled = value, DisabledPresent = true });

    /// <summary>UI 上默认折叠。</summary>
    /// <param name="value">是否折叠。</param>
    /// <returns>新节点。</returns>
    /// <remarks>⚠️ §373 / <c>C224</c>：上游 setter 无条件写键，显式 <see langword="false"/> 也算写过；<see cref="SchemaMeta.HasCollapse"/> 据此判覆盖。</remarks>
    public SchemaNode Collapse(bool value = true) =>
        WithMeta(meta => meta with { Collapse = value, CollapsePresent = true });

    /// <summary>UI 渲染角色。</summary>
    /// <param name="text">角色名。</param>
    /// <param name="extra">角色专属的额外元数据（上游 <c>role(role, extra)</c> 的第二参数）。</param>
    /// <returns>新节点。</returns>
    /// <remarks>
    /// ⚠️ **§372 / <c>C224</c>**：上游 <c>vendor/schemastery/src/index.ts:464</c> 写的是
    /// <c>schema.meta = { ...schema.meta, role, extra }</c> —— 第二参数就是
    /// <c>meta.extra</c>，而且<b>不传也会把这个键写成 <c>undefined</c></b>。
    /// 本仓此前 <see cref="SchemaMeta.Extra"/>、<see cref="Extra(object?)"/> 与投影器的
    /// <c>Copy("extra", …)</c> 三件齐备却零消费者，缺的只是这一行装载接缝；
    /// 现在两键一起写，<see cref="SchemaMeta.HasExtra"/> 让 lazy 合并按「有没有键」覆盖。
    /// </remarks>
    public SchemaNode Role(string text, object? extra = null) =>
        WithMeta(meta => meta with { Role = text, Extra = extra, ExtraPresent = true });

    /// <summary>补充说明。</summary>
    /// <param name="text">说明。</param>
    /// <returns>新节点。</returns>
    public SchemaNode Comment(string text) => WithMeta(meta => meta with { Comment = text });

    /// <summary>外部文档链接。</summary>
    /// <param name="link">链接。</param>
    /// <returns>新节点。</returns>
    public SchemaNode Link(string link) => WithMeta(meta => meta with { Link = link });

    /// <summary>任意额外元数据。</summary>
    /// <param name="value">值。</param>
    /// <returns>新节点。</returns>
    /// <remarks>⚠️ §372 / <c>C224</c>：上游 <c>extra(key, value)</c> 是无条件写键，
    /// 显式 <see langword="null"/> 也算写过；<see cref="SchemaMeta.HasExtra"/> 据此判覆盖。</remarks>
    public SchemaNode Extra(object? value) =>
        WithMeta(meta => meta with { Extra = value, ExtraPresent = true });

    /// <summary>加/换一个对象字段。</summary>
    /// <param name="key">字段名。</param>
    /// <param name="value">字段 schema。</param>
    /// <returns>新节点。</returns>
    /// <remarks>
    /// <b>与上游有一处刻意的不同</b>：上游 <c>set</c> 是在浅克隆上改共享的 <c>dict</c>，
    /// 于是"改了克隆，原始 schema 跟着变"。这里写时复制（C040）。
    /// 差异只在"克隆之后再改"这种用法上可见，而配置代码里没有这种用法。
    /// </remarks>
    public SchemaNode Set(string key, SchemaNode value)
    {
        ArgumentNullException.ThrowIfNull(Fields);
        var copy = new Dictionary<string, SchemaNode>(Fields, StringComparer.Ordinal) { [key] = value };
        var clone = Clone();
        clone.Fields = copy;
        return clone;
    }

    /// <summary>追加一个成员（<c>tuple</c> / <c>union</c> / <c>intersect</c>）。</summary>
    /// <param name="value">成员。</param>
    /// <returns>新节点。</returns>
    public SchemaNode Push(SchemaNode value)
    {
        ArgumentNullException.ThrowIfNull(List);
        var copy = new List<SchemaNode>(List) { value };
        var clone = Clone();
        clone.List = copy;
        return clone;
    }

    // ── 校验入口 ──────────────────────────────────────────────────────────

    /// <summary>校验并规范化（standard-schema 的 <c>~standard.validate</c>）。</summary>
    /// <param name="value">原始值。</param>
    /// <returns>结果。</returns>
    public ConfigValidationResult Validate(object? value) => Validate(value, new ValidationOptions());

    /// <summary>把规范化后的值还原成"用户写得出来的形状"（上游 <c>Schema.prototype.simplify</c>）。</summary>
    /// <param name="value">规范化后的值。</param>
    /// <returns>用户写得出来的形状；整个键可省略时返回 <see langword="null"/>。</returns>
    /// <remarks>
    /// ⚠️ **§374 / <c>C057</c>**：上游 <c>vendor/schemastery/src/index.ts:422</c> 的公开方法，
    /// <c>vendor/loader/src/index.ts:117</c> 的写回钩子读 <c>runtime.Config.simplify</c>。
    /// 算法在 <see cref="SchemaSimplifier"/>，这里只做转发 ——
    /// 「校验」与「写回简化」是同一份 schema 的两个面，不该各写一遍。
    /// </remarks>
    public object? Simplify(object? value) => SchemaSimplifier.Simplify(this, value);

    /// <summary>带选项的校验（上游的 <c>schema(data, options)</c>）。</summary>
    /// <param name="value">原始值。</param>
    /// <param name="options">选项。</param>
    /// <returns>结果。</returns>
    /// <remarks>
    /// <para>
    /// <b>它不在 <see cref="IConfigSchema"/> 上，这是有意的。</b> 框架那条路径（<c>resolveConfig</c>）
    /// 走的永远是 <c>~standard.validate</c>，也就是不带选项的那一版——所以 <c>autofix</c>
    /// 在插件加载时<b>从不生效</b>。把带选项的版本放进接口会让"框架可能传 autofix"变成
    /// 一个看起来成立的假设。
    /// </para>
    /// <para>
    /// <b>最多只报一条问题</b>——不是偷懒：上游的 <c>resolve</c> 在第一个失败处就抛，
    /// 没有"收集所有错误"的路径。所以 <c>invalid config:</c> 那段永远只有一行。
    /// 将来若要"一次报全"，那是行为变更，不是实现细节。
    /// </para>
    /// </remarks>
    public ConfigValidationResult Validate(object? value, ValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        try
        {
            var result = SchemaResolver.Resolve(value, this, options);
            return ConfigValidationResult.Ok(result.Value);
        }
        catch (SchemaValidationException error)
        {
            // 根级失败**不带路径**（null），不是空数组：上游此时 `options.path` 是 undefined，
            // 而 `{path: []}` 与 `{}` 在序列化后是两种形状。空的 `[]` 会让"要不要写 (at …)"
            // 这类判断在两处各写一遍，容易只改一处。
            var path = error.Path.Count == 0 ? null : error.Path;
            return ConfigValidationResult.Invalid(new ConfigIssue(error.Message, path));
        }
    }

    /// <summary>格式化成上游那种紧凑的类型串。</summary>
    /// <param name="inline">是否给"嵌在别处"的场合加上括号。</param>
    /// <returns>类型串。</returns>
    /// <remarks>
    /// 它不是给人看的装饰：<c>union</c> / <c>intersect</c> 的失败消息里就嵌着它
    /// （<c>expected string | number but got …</c>），所以判据⑤把它算进"错误内容"里。
    /// </remarks>
    public string Describe(bool inline = false) => Type switch
    {
        SchemaTypes.Is => Constructor?.Name ?? "is",
        SchemaTypes.Const => Value is string text ? JsValue.ToJson(text) : JsValue.ToJsString(Value),
        SchemaTypes.Array => (Inner?.Describe(true) ?? "any") + "[]",
        SchemaTypes.Dict => "{ [key: " + (SKey?.Describe() ?? "string") + "]: " + (Inner?.Describe() ?? "any") + " }",
        SchemaTypes.Tuple => "[" + string.Join(", ", (List ?? []).Select(item => item.Describe())) + "]",
        SchemaTypes.Object => DescribeObject(),
        SchemaTypes.Union => DescribeUnion(inline),
        SchemaTypes.Intersect => string.Join(" & ", (List ?? []).Select(item => item.Describe(true))),
        SchemaTypes.Transform => Inner?.Describe(inline) ?? "any",
        _ => Type,
    };

    /// <summary>类型串（无括号版本）。</summary>
    /// <returns>类型串。</returns>
    public override string ToString() => Describe();

    private string DescribeObject()
    {
        if (Fields is null || Fields.Count == 0)
        {
            return "{}";
        }

        var members = Fields.Select(pair =>
            pair.Key + (pair.Value.Meta.Required ? string.Empty : "?") + ": " + pair.Value.Describe());
        return "{ " + string.Join(", ", members) + " }";
    }

    private string DescribeUnion(bool inline)
    {
        var text = string.Join(" | ", (List ?? []).Select(item => item.Describe()));
        return inline ? "(" + text + ")" : text;
    }

    /// <summary>浅克隆（上游 <c>Schema(this)</c> 的等价物）。</summary>
    /// <returns>克隆。</returns>
    private SchemaNode Clone() => (SchemaNode)MemberwiseClone();

    /// <summary>克隆一份并关掉 volatile 标记。</summary>
    /// <returns>新节点。</returns>
    /// <remarks>
    /// volatile 节点的校验必须先把它自己"降级"成普通节点再往下走，否则 <c>Resolve</c>
    /// 会在同一个节点上无限递归（它一看到 <c>Meta.Volatile</c> 就要复制一份再校验，
    /// 复制出来的那份如果还带着标记，就又进去了）。
    /// </remarks>
    internal SchemaNode WithoutVolatile()
    {
        var clone = Clone();
        clone.Meta = Meta with { Volatile = false };
        return clone;
    }

    /// <summary>记住 <c>lazy</c> 构造出来的真实 schema（上游在首次校验时就地写回）。</summary>
    /// <param name="built">构造结果。</param>
    /// <remarks>
    /// <para>
    /// 就地写回是刻意的：递归 schema 每次校验都重建一遍会退化成指数级。
    /// 代价是它**不可并发**——与上游一致（C009 已经登记了"单线程事件循环假设"这条差异）。
    /// </para>
    /// <para>
    /// meta 合并的方向是"内层优先"（上游 <c>{...schema.meta, ...schema.inner.meta}</c>），
    /// 于是 lazy 节点上挂的 <c>description</c> 会被真实 schema 上的覆盖掉。
    /// 这里用"内层有值就取内层"近似这个语义——<c>SchemaMeta</c> 是 record，
    /// 分不出"字段不存在"与"字段为默认值"，而 JS 的对象展开分得出。
    /// 实际影响只在"内层显式写了 false、外层写了 true"这一种组合上，没有消费者。
    /// ⚠️ **§368 时效标注**：上面三句是 §163 时点的快照，按 §337 保留作历史。
    /// <c>default</c> 已由 §367 按 <c>HasDefault</c> 收口，<c>description</c>
    /// 已由 §368 按 <see cref="SchemaMeta.HasDescription"/> 收口（字符串与本地化表共占一个键，
    /// 内层写过就整格覆盖）；<b>布尔键</b>（<c>required</c>／<c>loose</c>／<c>volatile</c>）
    /// 仍是那句"内层显式写 false"的近似，不在本片范围内。
    /// ⚠️ **§373 时效标注**：上面把「布尔键『内层显式写 false』／其余 meta 键的键位图」
    /// 整条列成不可表达，是 §163–§372 的时点快照，按 §337 保留作历史。
    /// §373 已收口五个布尔键（<c>required</c>／<c>loose</c>／<c>hidden</c>／
    /// <c>disabled</c>／<c>collapse</c>）：上游 <c>vendor/schemastery/src/index.ts:390-398</c>
    /// 的 setter 能写显式 <c>false</c>，<c>projector.ts:411</c> 的 <c>copy</c> 只跳过
    /// <c>undefined</c>，<c>:216</c>／<c>:222</c> 按 <c>Object.hasOwn</c> 判；
    /// <c>SchemaMeta</c> 加五格显式键标记，<c>Copy</c>／<c>MergeMeta</c>／
    /// <c>PropagatesMetadata</c> 三处改判，落点见 <c>BooleanMetaKeyTests</c>。
    /// ⚠️ <c>volatile</c> 不在上游 setter 表、本仓无显式 <c>false</c> 入口，按实测不动；
    /// 任意未知 meta 键、非 Error getter、声明不全的原生节点仍是真差，
    /// <c>C224</c> **仍保持 <c>gap</c>**。
    /// </para>
    /// </remarks>
    internal void Memoize(SchemaNode built) => (Inner, Meta) = (built, MergeMeta(Meta, built.Meta));

    /// <summary>按"内层优先"合并两份 meta。</summary>
    /// <param name="outer">外层 meta。</param>
    /// <param name="inner">内层 meta。</param>
    /// <returns>合并结果。</returns>
    /// <remarks>
    /// <b>为什么是 <c>internal</c> 而不是 <c>private</c>：</b> <c>Dsh.Boot.AppBoot</c> 的
    /// <c>SchemaProjector</c> 要照上游 <c>{ ...meta, ...next.meta }</c> 合并 lazy 的元数据。
    /// 同一条规则写两份，迟早一份改了一份没改——而这两处合并的<b>方向必须一致</b>，
    /// 否则"投影出来的 <c>required</c>"与"校验时的 <c>required</c>"会各说各话。
    /// </remarks>
    internal static SchemaMeta MergeMeta(SchemaMeta outer, SchemaMeta inner) => outer with
    {
        // ⚠️ §367 / `C224`：上游 `{ ...meta, ...next.meta }` 判的是**有没有这个键**，
        // 不是"值是不是 null"。内层显式写了 `default: null` 就得盖住外层的值，
        // 否则一次 lazy 合并会把「用户明确写了 null」悄悄换成外层的默认值。
        Default = inner.HasDefault ? inner.Default : outer.Default,
        DefaultPresent = inner.HasDefault || outer.HasDefault ? true : null,
        // ⚠️ §373 / `C224`：上游 `{ ...meta, ...next.meta }` 按**有键**覆盖布尔键；
        // 内层显式写 false 时 `||` 会让外层的 true 静默复活。
        // `Volatile` 不在此列：上游布尔 setter 表不含它（只能用 extra('volatile', …)），
        // 本仓也没有显式 false 入口，按实测 `||` 与按有键逐格等价。
        Required = inner.HasRequired ? inner.Required : outer.Required,
        RequiredPresent = inner.HasRequired || outer.HasRequired ? true : null,
        Volatile = inner.Volatile || outer.Volatile,
        Loose = inner.HasLoose ? inner.Loose : outer.Loose,
        LoosePresent = inner.HasLoose || outer.HasLoose ? true : null,
        Pattern = inner.Pattern ?? outer.Pattern,
        Max = inner.Max ?? outer.Max,
        Min = inner.Min ?? outer.Min,
        Step = inner.Step ?? outer.Step,
        // ⚠️ §368 / `C224`：上游 `{ ...meta, ...next.meta }` 覆盖的是**同一个 description 键**，
        // 值可以是字符串也可以是本地化表；内层只要写过，就把外层的整格盖掉（哪怕表里是空的）。
        // `Description` 必须用 HasDescription：内层写的是**表**时，外层的字符串不许复活
        // （否则投影器走字符串支、把整张表丢掉）。`Descriptions` 按值 `??` 就够 ——
        // 两个入口保证两格互斥、投影器也用 if/else 只读其中一格，
        // 于是「按有键」与「按值」在这一行逐格等价（§368 变异 M6 实测 GREEN 后按实测收口）。
        Description = inner.HasDescription ? inner.Description : outer.Description,
        Descriptions = inner.Descriptions ?? outer.Descriptions,
        Badges = inner.Badges ?? outer.Badges,
        Hidden = inner.HasHidden ? inner.Hidden : outer.Hidden,
        HiddenPresent = inner.HasHidden || outer.HasHidden ? true : null,
        Disabled = inner.HasDisabled ? inner.Disabled : outer.Disabled,
        DisabledPresent = inner.HasDisabled || outer.HasDisabled ? true : null,
        Collapse = inner.HasCollapse ? inner.Collapse : outer.Collapse,
        CollapsePresent = inner.HasCollapse || outer.HasCollapse ? true : null,
        Role = inner.Role ?? outer.Role,
        Comment = inner.Comment ?? outer.Comment,
        Link = inner.Link ?? outer.Link,
        // ⚠️ §372 / `C224`：上游 `{ ...meta, ...next.meta }` 按**有键**覆盖 extra；
        // role(name) 不带第二参数时上游也写了 extra: undefined，会盖掉外层的值。
        // 用 `??` 会让外层的 extra 在内层只写了 role 时静默复活。
        Extra = inner.HasExtra ? inner.Extra : outer.Extra,
        ExtraPresent = inner.HasExtra || outer.HasExtra ? true : null,
    };


    /// <summary>克隆并改 meta。</summary>
    /// <param name="mutate">改动。</param>
    /// <returns>新节点。</returns>
    /// <remarks>
    /// meta 是 <c>record</c>，改一个字段就换一个新实例——这样两个 schema 变体不会共享 meta。
    /// 上游写的是 <c>schema.meta = { ...schema.meta, [key]: value }</c>，同一件事。
    /// </remarks>
    private SchemaNode WithMeta(Func<SchemaMeta, SchemaMeta> mutate)
    {
        var clone = Clone();
        clone.Meta = mutate(Meta);
        return clone;
    }
}
