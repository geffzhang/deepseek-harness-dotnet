namespace Dsh.Schema;

/// <summary>一次校验的选项（上游 <c>Schemastery.Options</c>）。</summary>
/// <remarks>
/// <para>
/// 这是个 <c>record class</c> 而不是 <c>readonly record struct</c>：上游一路 <c>{ ...options, path: [...] }</c>
/// 复制，C# 用 <c>with</c> 表达同一件事。值类型会让"复制"变成"隐式拷贝"，看不出开销，
/// 而这里每进一层对象就要多一个路径段，路径长的时候是实打实的分配。
/// </para>
/// <para>
/// <b><see cref="Autofix"/> 是唯一会改变语义的开关</b>，也是上游最容易看漏的一个：
/// 它让"某个字段非法"从"整份配置失败"降级成"删掉这个字段、用默认值顶上"。
/// </para>
/// </remarks>
public sealed record ValidationOptions
{
    /// <summary>字段非法时删掉它并改用默认值，而不是让整份配置失败。</summary>
    public bool Autofix { get; init; }

    /// <summary>跳过对某值/某节点的校验。</summary>
    public Func<object?, SchemaNode, bool>? Ignore { get; init; }

    /// <summary>当前所在的字段路径（根为空）。</summary>
    public IReadOnlyList<object> Path { get; init; } = [];

    /// <summary>本次顶层校验是否已跑过 volatile 位置检查。</summary>
    /// <remarks>
    /// 上游用 <c>options[checkedVolatile]</c> 一个内部 symbol 标记，而且**只在这一层记录**：
    /// 拿到标记后立刻复制成一个新 options 往下传。C# 里没有 symbol，用一个 <c>internal</c> 布尔字段表达，
    /// 语义完全一样——它是"这次校验已经查过了"，不是"这个 schema 查过了"。
    /// </remarks>
    internal bool CheckedVolatile { get; init; }

    /// <summary>进入一个字段。</summary>
    /// <param name="segment">字段名或数组下标。</param>
    /// <returns>新的选项。</returns>
    public ValidationOptions Enter(object segment) => this with { Path = [.. Path, segment] };
}

/// <summary>正则约束（上游把 <c>RegExp</c> 的 <c>source</c>/<c>flags</c> 拍平成两个字符串存进 meta）。</summary>
/// <param name="Source">正则正文。</param>
/// <param name="Flags">标志（<c>g</c>/<c>i</c>/<c>m</c>…）。</param>
/// <remarks>
/// <b>存字符串而不是 <see cref="System.Text.RegularExpressions.Regex"/>，是照上游的存储形状来。</b>
/// 上游 meta 里的 <c>pattern</c> 只有 <c>{source, flags}</c>，是为了能进 JSON（UI 与 config dump 都要读它）。
/// 把编译好的 <c>Regex</c> 塞进 meta 会让这份元数据不可序列化，而它的第一用途本来就是被序列化。
/// 编译结果单独缓存。
/// </remarks>
public sealed record SchemaPattern(string Source, string Flags = "")
{
    private System.Text.RegularExpressions.Regex? _compiled;

    /// <summary>编译后的正则（首次使用时编译并缓存）。</summary>
    public System.Text.RegularExpressions.Regex Regex => _compiled ??= Compile();

    /// <summary>上游的 <c>String(regexp)</c> 形状：<c>/source/flags</c>。</summary>
    /// <returns>字面量形式。</returns>
    public override string ToString() => "/" + Source + "/" + Flags;

    private System.Text.RegularExpressions.Regex Compile()
    {
        var options = System.Text.RegularExpressions.RegexOptions.None;
        if (Flags.Contains('i', StringComparison.Ordinal))
        {
            options |= System.Text.RegularExpressions.RegexOptions.IgnoreCase;
        }

        if (Flags.Contains('m', StringComparison.Ordinal))
        {
            options |= System.Text.RegularExpressions.RegexOptions.Multiline;
        }

        if (Flags.Contains('s', StringComparison.Ordinal))
        {
            options |= System.Text.RegularExpressions.RegexOptions.Singleline;
        }

        // 超时不是可选项：配置里的 pattern 来自插件作者，一个病态正则能把加载线程钉死。
        // 上游 Node 侧没有这层保护（单线程 + 事件循环，卡住就是整个进程卡住），
        // 这不是"照抄"的地方——见 C012。
        return new System.Text.RegularExpressions.Regex(
            Source,
            options,
            TimeSpan.FromSeconds(2));
    }
}

/// <summary>挂在节点上的元数据（上游 <c>Schemastery.Meta</c>）。</summary>
/// <remarks>
/// <para>
/// 一半参与校验（<see cref="Default"/> / <see cref="Required"/> / <see cref="Loose"/> /
/// <see cref="Pattern"/> / <see cref="Min"/> / <see cref="Max"/> / <see cref="Step"/>），
/// 一半只被 UI 与 config dump 读（<see cref="Description"/> / <see cref="Hidden"/> / <see cref="Role"/>…）。
/// </para>
/// <para>
/// 后一半现在只存不用。留着是因为<b>它们决定 schema 的可序列化形状</b>，
/// 而 B4 的 <c>config</c> 子命令要 dump 的正是这份形状；先删掉再补回来是两次改动。
/// 但不要因此以为它们已经生效——UI 渲染与 <c>toJSON</c> 都没做。
/// </para>
/// </remarks>
public sealed record SchemaMeta
{
    /// <summary>缺省值。</summary>
    /// <remarks>
    /// <c>object</c> 与 <c>dict</c> 节点<b>天生带一个</b> <c>{}</c>，<c>array</c>/<c>tuple</c> 带 <c>[]</c>——
    /// 上游在工厂里就写死了。这不是"顺便给个默认"，而是让"整个字段没写"与"写了空对象"在校验后得到同一个值。
    /// </remarks>
    public object? Default { get; init; }

    /// <summary>显式写过 <c>default</c> 这个键（哪怕值是 <see langword="null"/>）。</summary>
    /// <remarks>
    /// ⚠️ **§367 / <c>C224</c>**：上游的 <c>meta</c> 是开放对象，
    /// <c>Object.hasOwn(meta, 'default')</c> 分得出「没写」与「写成了 null／默认值」；
    /// 本仓是固定字段 record，<c>Default is null</c> 把两支压成一个值。
    /// 这里加一格可选显式标记（§361 同款）：显式值压过推断，
    /// <see cref="HasDefault"/> 是唯一读法，全仓构造点不必改。
    /// </remarks>
    public bool? DefaultPresent { get; init; }

    /// <summary>这份 meta 有没有写过 <c>default</c> 键。</summary>
    public bool HasDefault => DefaultPresent ?? Default is not null;

    /// <summary>为 <see langword="true"/> 时，<see langword="null"/> 输入直接判失败（<c>missing required value</c>）。</summary>
    public bool Required { get; init; }

    /// <summary>显式写过 <c>required</c> 这个键（哪怕值是 <see langword="false"/>）。</summary>
    /// <remarks>
    /// ⚠️ **§373 / <c>C224</c>**：上游 <c>vendor/schemastery/src/index.ts:390-398</c>
    /// 的五个布尔 setter 都接 <c>value</c> 并写 <c>schema.meta[key] = value</c>，
    /// 所以「显式写成 <c>false</c>」与「没写」在 <c>Object.hasOwn</c> 下是两件事；
    /// <c>projector.ts:411</c> 的 <c>copy</c> 只跳过 <c>undefined</c>；
    /// <c>required</c> <b>不在</b>那张十键表里，它由 <c>acceptsMissing</c> 与
    /// <c>:216</c> 的 lazy 传播判断消费。这里按 §367／§372 同款加一格显式标记，
    /// <see cref="HasRequired"/> 是唯一读法，全仓构造点不必改。
    /// </remarks>
    public bool? RequiredPresent { get; init; }

    /// <summary>这份 meta 有没有写过 <c>required</c> 键。</summary>
    public bool HasRequired => RequiredPresent ?? Required;

    /// <summary>该字段是"稳定引用"（值不可变，`get()` 取用）。</summary>
    public bool Volatile { get; init; }

    /// <summary>校验失败时退回默认值而不是抛错。</summary>
    public bool Loose { get; init; }

    /// <summary>显式写过 <c>loose</c> 这个键（哪怕值是 <see langword="false"/>）。</summary>
    /// <remarks>
    /// ⚠️ **§373 / <c>C224</c>**：上游 <c>vendor/schemastery/src/index.ts:390-398</c>
    /// 的五个布尔 setter 都接 <c>value</c> 并写 <c>schema.meta[key] = value</c>，
    /// 所以「显式写成 <c>false</c>」与「没写」在 <c>Object.hasOwn</c> 下是两件事；
    /// <c>projector.ts:411</c> 的 <c>copy</c> 只跳过 <c>undefined</c> ⇒
    /// <c>x-cordis.loose: false</c> 会写出来。这里按 §367／§372 同款加一格显式标记，
    /// <see cref="HasLoose"/> 是唯一读法，全仓构造点不必改。
    /// </remarks>
    public bool? LoosePresent { get; init; }

    /// <summary>这份 meta 有没有写过 <c>loose</c> 键。</summary>
    public bool HasLoose => LoosePresent ?? Loose;

    /// <summary>字符串必须匹配的正则。</summary>
    public SchemaPattern? Pattern { get; init; }

    /// <summary>数值或长度的上界（含）。</summary>
    public double? Max { get; init; }

    /// <summary>数值或长度的下界（含）。</summary>
    public double? Min { get; init; }

    /// <summary>数值步长。</summary>
    public double? Step { get; init; }

    /// <summary>给 UI / 文档看的描述（上游 <c>meta.description</c> 的字符串形式）。</summary>
    public string? Description { get; init; }

    /// <summary>本地化描述表（上游 <c>meta.description</c> 的<b>对象形式</b>）。</summary>
    /// <remarks>
    /// <para>
    /// ⚠️ **§368 / <c>C224</c>**：上游 <c>config-schema/types.ts:81</c> 是
    /// <c>description?: string | Record&lt;string, string&gt;</c>——<b>同一个键、两种值</b>。
    /// <c>projector.ts:399-408</c> 对对象形式做两件事：把整表写进
    /// <c>x-cordis.descriptions</c>，再按 <c>en</c> → <c>''</c> → 首值降级出一条
    /// <c>description</c>。本仓拆成 <see cref="Description"/> 与 <see cref="Descriptions"/>
    /// 两格，<see cref="HasDescription"/> 是「写没写过这个键」的唯一读法，
    /// 于是 <c>MergeMeta</c> 也能照 <c>{ ...meta, ...next.meta }</c> 按有键覆盖。
    /// </para>
    /// <para>
    /// 值用 <c>object?</c> 而不是 <c>string</c>：上游
    /// <c>schemastery-json-schema.spec.ts:541</c> 故意往表里塞一个回调，
    /// 钉的正是「不可表示的值不许执行、只记一条 <c>annotation omitted</c>」。
    /// 用 <c>string</c> 会把这条判据连同它的造情形手段一起挡在门外。
    /// </para>
    /// </remarks>
    public IReadOnlyDictionary<string, object?>? Descriptions { get; init; }

    /// <summary>这份 meta 有没有写过 <c>description</c> 这个键（字符串或表都算）。</summary>
    public bool HasDescription => Description is not null || Descriptions is not null;

    /// <summary>展示徽标（上游 <c>meta.badges</c>，<c>types.ts:73</c>）。</summary>
    /// <remarks>投影器只把它整份搬进 <c>x-cordis</c>，不解释内容；<c>null</c> 就是没写。</remarks>
    public object? Badges { get; init; }

    /// <summary>对 UI 隐藏。</summary>
    public bool Hidden { get; init; }

    /// <summary>显式写过 <c>hidden</c> 这个键（哪怕值是 <see langword="false"/>）。</summary>
    /// <remarks>
    /// ⚠️ **§373 / <c>C224</c>**：上游 <c>vendor/schemastery/src/index.ts:390-398</c>
    /// 的五个布尔 setter 都接 <c>value</c> 并写 <c>schema.meta[key] = value</c>，
    /// 所以「显式写成 <c>false</c>」与「没写」在 <c>Object.hasOwn</c> 下是两件事；
    /// <c>projector.ts:411</c> 的 <c>copy</c> 只跳过 <c>undefined</c> ⇒
    /// <c>x-cordis.hidden: false</c> 会写出来。这里按 §367／§372 同款加一格显式标记，
    /// <see cref="HasHidden"/> 是唯一读法，全仓构造点不必改。
    /// </remarks>
    public bool? HiddenPresent { get; init; }

    /// <summary>这份 meta 有没有写过 <c>hidden</c> 键。</summary>
    public bool HasHidden => HiddenPresent ?? Hidden;

    /// <summary>UI 上禁用。</summary>
    public bool Disabled { get; init; }

    /// <summary>显式写过 <c>disabled</c> 这个键（哪怕值是 <see langword="false"/>）。</summary>
    /// <remarks>
    /// ⚠️ **§373 / <c>C224</c>**：上游 <c>vendor/schemastery/src/index.ts:390-398</c>
    /// 的五个布尔 setter 都接 <c>value</c> 并写 <c>schema.meta[key] = value</c>，
    /// 所以「显式写成 <c>false</c>」与「没写」在 <c>Object.hasOwn</c> 下是两件事；
    /// <c>projector.ts:411</c> 的 <c>copy</c> 只跳过 <c>undefined</c> ⇒
    /// <c>x-cordis.disabled: false</c> 会写出来。这里按 §367／§372 同款加一格显式标记，
    /// <see cref="HasDisabled"/> 是唯一读法，全仓构造点不必改。
    /// </remarks>
    public bool? DisabledPresent { get; init; }

    /// <summary>这份 meta 有没有写过 <c>disabled</c> 键。</summary>
    public bool HasDisabled => DisabledPresent ?? Disabled;

    /// <summary>UI 上默认折叠。</summary>
    public bool Collapse { get; init; }

    /// <summary>显式写过 <c>collapse</c> 这个键（哪怕值是 <see langword="false"/>）。</summary>
    /// <remarks>
    /// ⚠️ **§373 / <c>C224</c>**：上游 <c>vendor/schemastery/src/index.ts:390-398</c>
    /// 的五个布尔 setter 都接 <c>value</c> 并写 <c>schema.meta[key] = value</c>，
    /// 所以「显式写成 <c>false</c>」与「没写」在 <c>Object.hasOwn</c> 下是两件事；
    /// <c>projector.ts:411</c> 的 <c>copy</c> 只跳过 <c>undefined</c> ⇒
    /// <c>x-cordis.collapse: false</c> 会写出来。这里按 §367／§372 同款加一格显式标记，
    /// <see cref="HasCollapse"/> 是唯一读法，全仓构造点不必改。
    /// </remarks>
    public bool? CollapsePresent { get; init; }

    /// <summary>这份 meta 有没有写过 <c>collapse</c> 键。</summary>
    public bool HasCollapse => CollapsePresent ?? Collapse;

    /// <summary>UI 渲染角色（<c>slider</c> / <c>datetime</c> …）。</summary>
    public string? Role { get; init; }

    /// <summary>给文档看的补充说明。</summary>
    public string? Comment { get; init; }

    /// <summary>外部文档链接。</summary>
    public string? Link { get; init; }

    /// <summary>任意的额外元数据。</summary>
    public object? Extra { get; init; }

    /// <summary>显式写过 <c>extra</c> 这个键（哪怕值是 <see langword="null"/>）。</summary>
    /// <remarks>
    /// ⚠️ **§372 / <c>C224</c>**：上游 <c>vendor/schemastery/src/index.ts:464</c> 的
    /// <c>role(role, extra)</c> 无条件写 <c>schema.meta = { ...schema.meta, role, extra }</c>，
    /// 所以「内层调用了 <c>role</c> 但没给第二参数」也会把外层的 <c>extra</c> 键盖成
    /// <c>undefined</c>。本仓是固定字段 record，<c>Extra is null</c> 把「没写」与
    /// 「写了 undefined」压成一个值；这里按 §367 同款加一格显式标记，
    /// <see cref="HasExtra"/> 是唯一读法，全仓构造点不必改。
    /// </remarks>
    public bool? ExtraPresent { get; init; }

    /// <summary>这份 meta 有没有写过 <c>extra</c> 键。</summary>
    public bool HasExtra => ExtraPresent ?? Extra is not null;
}
