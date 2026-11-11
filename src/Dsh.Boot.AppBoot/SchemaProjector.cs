namespace Dsh.Boot.AppBoot;

using Dsh.Schema;

/// <summary>把一个原生 <see cref="SchemaNode"/> 图投影成 JSON Schema 2020-12（上游 <c>projector.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>投影不是"复述"。</b> 上游这份代码的每一处分支都在回答同一个问题：
/// <i>这条原生约束能不能用 JSON Schema 如实表达？</i> 能就说能，不能就在
/// <see cref="ConfigProjection.Limitations"/> 里明说"这段得跑原生校验"。
/// 它<b>绝不</b>去模拟原生行为——不跑 <c>transform</c> 回调、不填默认值、不做类型转换。
/// </para>
/// <para>
/// <b>三个状态标志贯穿全流程</b>，它们都是"往保守那边倒"的量：
/// </para>
/// <list type="bullet">
/// <item><c>exact</c>：这个节点的 schema 与原生语义完全一致。子节点不全 <c>exact</c>，父节点就不 <c>exact</c>。</item>
/// <item><c>effectful</c>：这个节点可能"改东西"（跑回调、归一、不认识的原生类型）。</item>
/// <item><c>mutating</c>：这个节点可能把改过的值<b>写回输入</b>——只有容器做得到这件事。</item>
/// </list>
/// <para>
/// <c>mutating</c> 与 <c>effectful</c> 差的那一格很关键：<c>union</c> 前面那个分支如果能改写输入，
/// 后面分支看到的就是另一份数据，于是整个 <c>anyOf</c> 不成立（退回 <c>true</c> ＋ 一条 limitation）；
/// 而一个裸的 <c>transform(string)</c> 改的是自己的返回值，写不回输入，<c>anyOf</c> 照旧成立。
/// </para>
/// <para>
/// <b>⚠️ 本仓的 <see cref="SchemaMeta"/> 表达力不如上游的 <c>meta</c> 对象</b>（它是个
/// <c>record</c>，字段全有、分不出"没设置"与"设成了默认值"）。受影响的是
/// 本地化 <c>description</c>（对象形式）、<c>badges</c>、<c>role</c> 的第二个参数，
/// 以及"把 <c>default</c> 显式设成 <c>null</c>／<c>undefined</c>"这几类。差异登记为 <c>C224</c>。
/// ⚠️ **§367 时效标注**：上面那句「分不出没设置与设成了默认值」是 §163 时点的快照，
/// 按 §337 保留作历史。§367 只给 <c>default</c> 这一支加了
/// <see cref="SchemaMeta.DefaultPresent"/>（显式键标记），所以"显式 null／默认值"那一格
/// 在 <c>default</c> 上已收口；其余字段的键位图、本地化 <c>description</c>、
/// <c>badges</c>、<c>role</c> 第二参数仍不可表达，<c>C224</c> 因此保持 <c>gap</c>。
/// ⚠️ **§368 时效标注**：上面点名的「本地化 <c>description</c>、<c>badges</c>」已由 §368 收口
/// ——<see cref="SchemaMeta.Descriptions"/> 承载对象形式、<see cref="SchemaMeta.Badges"/> 承载徽标，
/// 投影按 <c>projector.ts:399-408</c> 与 <c>:414</c> 的形状写。按 §337 保留原文作历史。
/// 仍不可表达的是 <c>role</c> 第二参数、<c>extra('default', …)</c> 任意键、
/// 其余 meta 键的键位图、「抛非 <c>Error</c> 的 getter」与「声明不全的原生节点」，
/// 所以 <c>C224</c> **仍保持 <c>gap</c>**。
/// ⚠️ **§372 时效标注**：上面把「<c>role</c> 第二参数」列成不可表达，是 §163 时点的快照，
/// 按 §337 保留作历史。§372 已收口这一支：上游 <c>vendor/schemastery/src/index.ts:464</c>
/// 的 <c>role(role, extra)</c> 写的就是 <c>meta.extra</c>，而本仓 <c>SchemaMeta.Extra</c>、
/// <c>SchemaNode.Extra(object?)</c> 与投影器搬运 <c>extra</c> 那一行三件齐备却零消费者；
/// <c>Role(string, object?)</c> 接上第二参数、<c>SchemaMeta.ExtraPresent</c> 让 lazy 合并
/// 按有键覆盖，落点见 <c>RoleExtraTests</c>。⚠️ 逐格重判同批候选：
/// <c>extra('default', …)</c> 的 <c>default</c> 一格在本仓由 <c>Default(object?)</c> 表达
/// （入口名不同、可观察形状相同）；其余 meta 键的键位图、布尔键「内层显式写 false」、
/// 「抛非 <c>Error</c> 的 getter」与「声明不全的原生节点」仍是真差，
/// 所以 <c>C224</c> **仍保持 <c>gap</c>**。
/// ⚠️ **§373 时效标注**：上面「其余 meta 键的键位图」里的**五个布尔键**
/// （<c>required</c>／<c>loose</c>／<c>hidden</c>／<c>disabled</c>／<c>collapse</c>）
/// 已收口：上游 <c>vendor/schemastery/src/index.ts:390-398</c> 的 setter 能写显式
/// <c>false</c>，<c>projector.ts:411</c> 的 <c>copy</c> 只跳过 <c>undefined</c>，
/// <c>:216</c> 按 <c>Object.hasOwn</c> 判传播。本仓五个工厂早已能写 <c>false</c>
/// （全仓零调用点），缺的是 <c>SchemaMeta</c> 的显式键标记与三处读法
/// （<c>Copy</c>／<c>MergeMeta</c>／<c>PropagatesMetadata</c>）。
/// <c>volatile</c> 不在上游布尔 setter 表、本仓也无显式 <c>false</c> 入口，按实测不动；
/// 任意未知 meta 键、非 Error getter、声明不全的原生节点仍是真差。
/// </para>
/// </remarks>
public sealed class SchemaProjector
{
    /// <summary>值位置可以写一个"惰性表达式"（`!!js` 标量），它在运行时才求值。</summary>
    /// <remarks>
    /// <b>这是投影器唯一引用的外部定义。</b> 它不在自己的 <c>$defs</c> 里，因为同一份文档里
    /// 每一个插件投影都会引用它——由组装文档的那一层（<c>document.ts</c>）放一次。
    /// 写成不透明对象而不是 <c>any</c>：它能被校验的形状只有 <c>{ __jsExpr: string }</c>。
    /// </remarks>
    public static JsonMap LoaderExpressionSchema { get; } = BuildLoaderExpressionSchema();

    /// <summary>JS <c>Object.prototype</c> 的自有属性名，按 V8 的枚举顺序。</summary>
    /// <remarks>
    /// <b>不是"随便一个名单"。</b> 上游用它们生成 <c>patternProperties</c> 的正则，好让
    /// "对象常量里出现了原型链上的名字"这种情况按原生语义（读到的值来自原型）处理。
    /// 顺序进正则、也进 JSON 输出，所以要逐字对齐。实测取自
    /// <c>Object.getOwnPropertyNames(Object.prototype)</c>。
    /// </remarks>
    private static readonly string[] InheritedNames =
    [
        "constructor",
        "__defineGetter__",
        "__defineSetter__",
        "hasOwnProperty",
        "__lookupGetter__",
        "__lookupSetter__",
        "isPrototypeOf",
        "propertyIsEnumerable",
        "toString",
        "valueOf",
        "__proto__",
        "toLocaleString",
    ];

    private readonly Func<string, string, bool> _portablePattern;

    // 上游把这个表放在"创建投影器"那一层而不是每次投影里：一个 lazy 的构造器**只允许跑一次**，
    // 而同一个 lazy 对象会被多次投影（测试里就靠这个先 warm 再 project）。
    private readonly Dictionary<SchemaNode, SchemaNode> _builderResults = new(IdentityComparer.Instance);

    /// <summary>造一个投影器。</summary>
    /// <param name="portablePattern">"这条正则能不能当 JSON Schema 的 <c>pattern</c>"的判定；省略时用真实现。</param>
    /// <remarks>
    /// <b>留这个参数是为了让"不可移植"那一侧可观测。</b> 真实现判"不可移植"时只多一条
    /// limitation——它自己已经有 27 条判据（B4.23a），这里不需要重复判，只需要能把
    /// "走了哪条分支"钉住。
    /// </remarks>
    public SchemaProjector(Func<string, string, bool>? portablePattern = null)
    {
        _portablePattern = portablePattern ?? PatternPortability.IsPortable;
    }

    /// <summary>投影一个原生 schema 图。</summary>
    /// <param name="root">根节点。</param>
    /// <param name="prefix">递归定义的命名前缀（上游传 <c>'config'</c> 或条目名）。</param>
    /// <returns>投影结果。</returns>
    /// <exception cref="InvalidOperationException">原生图本身不合法（volatile 位置错、lazy 无解、声明不全）。</exception>
    /// <remarks>
    /// <b>每次调用是独立的</b>——除了 <c>lazy</c> 构造器的记忆（那是跨调用共享的，与上游一致）。
    /// 因此同一份图投影两次得到逐字相同的输出，不受 `uid` 之类的分配顺序影响。
    /// </remarks>
    public ConfigProjection Project(SchemaNode root, string prefix)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(prefix);

        return new Session(this, prefix).Run(root);
    }

    private static JsonMap BuildLoaderExpressionSchema()
    {
        var properties = new JsonMap();
        properties.Set("__jsExpr", Schema("type", "string"));

        var schema = Schema("type", "object");
        schema.Set("properties", properties);
        schema.Set("required", new List<object?> { "__jsExpr" });
        schema.Set(
            "description",
            "Inert representation of a YAML !!js scalar from the Cordis entry-list parser. "
            + "Its result is evaluated and validated only at runtime. "
            + "Extra marker-object fields are ignored by interpolation.");
        return schema;
    }

    private static JsonMap Schema(string key, object? value)
    {
        var map = new JsonMap();
        map.Set(key, value);
        return map;
    }

    private static string EscapeForPattern(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length + 8);
        foreach (var character in text)
        {
            if (character is '.' or '*' or '+' or '?' or '^' or '$' or '{' or '}' or '(' or ')' or '|' or '[' or ']' or '\\')
            {
                builder.Append('\\');
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    private sealed class IdentityComparer : IEqualityComparer<object>
    {
        public static readonly IdentityComparer Instance = new();

        public new bool Equals(object? left, object? right) => ReferenceEquals(left, right);

        public int GetHashCode(object value) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(value);
    }

    /// <summary>一个节点的投影与三条"保守标志"。</summary>
    /// <param name="Schema">这个节点的 JSON Schema。</param>
    /// <param name="AcceptsMissing">缺席态度。</param>
    /// <param name="Exact">schema 与原生语义完全一致。</param>
    /// <param name="Recursive">子树里回到了自己。</param>
    /// <param name="Effectful">可能跑回调 / 归一 / 是不认识的原生类型。</param>
    /// <param name="Mutating">可能把改过的值写回输入（只有容器做得到）。</param>
    private sealed record NodeProjection(
        JsonMap Schema,
        MissingAcceptance AcceptsMissing,
        bool Exact,
        bool Recursive,
        bool Effectful,
        bool Mutating);

    private sealed class PlacementState
    {
        public bool Plain { get; set; }

        public bool Blocked { get; set; }
    }

    /// <summary>一次投影的全部状态（上游那个闭包里的局部变量）。</summary>
    private sealed class Session(SchemaProjector owner, string prefix)
    {
        private readonly Dictionary<object, NodeProjection> _completed = new(IdentityComparer.Instance);
        private readonly Dictionary<SchemaNode, object> _strictKeys = new(IdentityComparer.Instance);
        private readonly HashSet<object> _active = new(IdentityComparer.Instance);
        private readonly Dictionary<object, string> _recursiveNames = new(IdentityComparer.Instance);
        private readonly Dictionary<object, PlacementState> _volatileSeen = new(IdentityComparer.Instance);
        private readonly List<string> _limitations = [];
        private readonly List<string> _metadataEffects = [];
        private readonly JsonMap _definitions = new();

        public ConfigProjection Run(SchemaNode root)
        {
            ValidateVolatile(root, root.Meta, root, "config", blocked: false);

            var result = Visit(root, "config");
            var schema = Expressions(result.Schema);

            var definitions = new JsonMap();
            foreach (var (name, definition) in _definitions)
            {
                definitions.Set(name, Expressions((JsonMap)definition!, valuePosition: false));
            }

            return new ConfigProjection(
                _metadataEffects.Count > 0 ? WrapAnyOf(schema) : schema,
                definitions,
                _metadataEffects.Count > 0 ? MissingAcceptance.Unknown : result.AcceptsMissing,
                Distinct(_limitations));
        }

        private static List<string> Distinct(List<string> values)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<string>(values.Count);
            foreach (var value in values)
            {
                if (seen.Add(value))
                {
                    result.Add(value);
                }
            }

            return result;
        }

        private static JsonMap WrapAnyOf(JsonMap schema)
        {
            var wrapper = new JsonMap();
            wrapper.Set("anyOf", new List<object?> { schema, new JsonMap() });
            return wrapper;
        }

        private string Limitation(string path, string message)
        {
            var text = path + ": " + message;
            _limitations.Add(text);
            return text;
        }

        /// <summary>取缓存键。</summary>
        /// <param name="node">节点。</param>
        /// <param name="strict">是否严格模式。</param>
        /// <returns>键。</returns>
        /// <remarks>
        /// <b>严格模式要一个自己的键。</b> 同一个节点在严格与非严格两种走法下结论不同
        /// （字典的键会被更强地约束），共用一个键会让先到的那次结果污染另一次。
        /// 上游是给节点做一份浅克隆当键——这里用一个不透明 token，效果相同而不用改节点。
        /// </remarks>
        private object KeyFor(SchemaNode node, bool strict)
        {
            if (!strict)
            {
                return node;
            }

            if (_strictKeys.TryGetValue(node, out var token))
            {
                return token;
            }

            token = new object();
            _strictKeys[node] = token;
            return token;
        }

        private NodeProjection Visit(SchemaNode node, string path, bool strict = false, SchemaMeta? metaOverride = null)
        {
            var meta = metaOverride ?? node.Meta;
            var key = metaOverride is null ? KeyFor(node, strict) : new object();

            if (_completed.TryGetValue(key, out var cached))
            {
                return cached;
            }

            if (_active.Contains(key))
            {
                // 回到自己身上：声明一个 $defs 里的名字，等这轮走完再把真实 schema 填进去。
                if (!_recursiveNames.TryGetValue(key, out var existing))
                {
                    existing = prefix + "Recursive" + _recursiveNames.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    _recursiveNames[key] = existing;
                }

                return new NodeProjection(
                    Schema("$ref", "#/$defs/" + existing),
                    node.Type != SchemaTypes.Lazy && node.Meta.Required ? MissingAcceptance.Rejects : MissingAcceptance.Unknown,
                    Exact: true,
                    Recursive: true,
                    Effectful: true,
                    Mutating: true);
            }

            _active.Add(key);
            var projection = node.Type == SchemaTypes.Lazy
                ? VisitLazy(node, meta, path, strict)
                : VisitConcrete(node, meta, path, strict);
            _active.Remove(key);

            if (_recursiveNames.TryGetValue(key, out var name))
            {
                _definitions.Set(name, projection.Schema);
                projection = projection with { Schema = Schema("$ref", "#/$defs/" + name) };
            }

            _completed[key] = projection;
            return projection;
        }

        private NodeProjection VisitLazy(SchemaNode node, SchemaMeta meta, string path, bool strict)
        {
            var inner = node;
            var working = node.Meta.Volatile ? meta with { Volatile = false } : meta;
            var chain = new HashSet<SchemaNode>(IdentityComparer.Instance);
            NodeProjection? loose = null;

            while (inner.Type == SchemaTypes.Lazy)
            {
                var cachedInner = inner.Inner;
                if (working.Loose)
                {
                    var message = Limitation(path, "lazy loose fallback can accept inputs rejected by its inner schema");
                    if (cachedInner is null)
                    {
                        _metadataEffects.Add(Limitation(
                            path,
                            "unresolved loose lazy metadata propagation may affect shared schemas"));
                    }

                    var cordis = new JsonMap();
                    cordis.Set("loose", true);
                    cordis.Set("limitations", new List<object?> { message });
                    loose = new NodeProjection(
                        Schema("x-cordis", cordis),
                        MissingAcceptance.Accepts,
                        Exact: false,
                        Recursive: false,
                        Effectful: true,
                        Mutating: false);
                    break;
                }

                if (!chain.Add(inner))
                {
                    throw new InvalidOperationException(path + ": lazy cycle has no concrete schema");
                }

                SchemaNode? next = cachedInner;
                if (next is null && owner._builderResults.TryGetValue(inner, out var remembered))
                {
                    next = remembered;
                }

                if (next is null && inner.Builder is not null)
                {
                    next = inner.Builder();
                    owner._builderResults[inner] = next;
                }

                if (next is null)
                {
                    throw new InvalidOperationException(
                        path + ": lazy schema has no native builder result or resolved inner schema");
                }

                if (cachedInner is null && PropagatesMetadata(working, next.Meta))
                {
                    _metadataEffects.Add(Limitation(
                        path,
                        "lazy metadata propagation may affect shared schemas; validation requires native execution"));
                }

                // 原生只在"第一次真的跑构造器"时合并外层元数据；已经解出内层的节点不再合并。
                working = cachedInner is null ? SchemaNode.MergeMeta(working, next.Meta) : next.Meta;
                ValidateVolatile(next, working, new object(), path + "/lazy", blocked: true);
                inner = next;
            }

            var projection = loose ?? Visit(inner, path + "/lazy", strict, working);
            if (!node.Meta.Volatile)
            {
                return projection;
            }

            var schema = projection.Schema.Copy();
            var annotations = schema.TryGet("x-cordis", out var existing) && existing is JsonMap map
                ? map.Copy()
                : new JsonMap();
            annotations.Set("volatile", true);
            schema.Set("x-cordis", annotations);
            return projection with { Schema = schema };
        }

        /// <summary>上游那条"lazy 元数据会不会影响共享 schema"的判断。</summary>
        /// <param name="outer">外层（已合并的）元数据。</param>
        /// <param name="inner">内层元数据。</param>
        /// <returns>会传播时 <see langword="true"/>。</returns>
        /// <remarks>
        /// <b>⚠️ 这里是近似，但 <c>default</c> 那一格已收口（§367）。</b>
        /// 上游判的是 <c>Object.hasOwn(meta,key) &amp;&amp; !Object.hasOwn(next.meta,key)</c>
        /// ——"外层写了、内层没写"。<c>default</c> 现在用 <see cref="SchemaMeta.HasDefault"/>
        /// 直接读「有没有这个键」，内层显式写成 null／默认值时不再误报 limitation；
        /// 其余七个键（<c>required</c>／<c>loose</c>／<c>volatile</c>／<c>min</c>／
        /// <c>max</c>／<c>step</c>／<c>pattern</c>）仍按"外层非默认、内层还是默认"近似，
        /// 差别依旧只落在"内层显式写成默认值"那一格，登记在 <c>C224</c>。
        /// ⚠️ **§367 时效标注**：旧版写「本仓的 <see cref="SchemaMeta"/> 分不出没写与写成了默认值，
        /// 于是改成外层非默认、内层还是默认」，那是 §163 快照，按 §337 保留作历史。
        /// ⚠️ **§368 时效标注（只读复核，本片不改这段生产代码）**：上面「其余七个键仍按近似」
        /// 的措辞太粗。上游 <c>projector.ts:216</c> 的完整条件是
        /// <c>Object.hasOwn(meta,key) &amp;&amp; !Object.hasOwn(next.meta,key)</c>
        /// <b>再加第三项</b>：布尔三键用 <c>!!meta[key]</c>、其余用 <c>meta[key] != null</c>。
        /// 逐格核过：<c>min</c>／<c>max</c>／<c>step</c>／<c>pattern</c> 的
        /// 「没写」在两边分别是 <c>undefined</c> 与本仓的 <c>null</c>，四种判断
        /// （<c>!== undefined</c>、<c>=== undefined</c>、真值、<c>!= null</c>）与本仓
        /// <c>double?</c>／<c>SchemaPattern?</c> 逐格等价 ⇒ **没有落差**。
        /// 真正剩下的只有 <c>required</c>／<c>loose</c>／<c>volatile</c> 三键
        /// 「内层显式写成 <c>false</c>」那一格（上游算有键、本仓算没写），
        /// 仍按 <c>C224</c> 记，不在 §368 这一支里。
        /// ⚠️ **§373 时效标注**：上面那句是 §368 时点快照，按 §337 保留作历史。
        /// <c>required</c>／<c>loose</c> 两键已按 <c>inner.HasRequired</c>／
        /// <c>inner.HasLoose</c> 收口（内层显式写 <c>false</c> 不再误报 limitation），
        /// 另三个展示键按同样的键位标记写进 <c>x-cordis</c> 与 <c>MergeMeta</c>。
        /// <c>volatile</c> 一行保持 <c>!inner.Volatile</c>：上游布尔 setter 表不含它，
        /// 本仓没有显式 <c>false</c> 入口，按实测与「按有键」逐格等价。
        /// </remarks>
        private static bool PropagatesMetadata(SchemaMeta outer, SchemaMeta inner) =>
            (outer.Required && !inner.HasRequired)
            || (outer.Loose && !inner.HasLoose)
            || (outer.Volatile && !inner.Volatile)
            || (outer.Default is not null && !inner.HasDefault)
            || (outer.Min is not null && inner.Min is null)
            || (outer.Max is not null && inner.Max is null)
            || (outer.Step is not null && inner.Step is null)
            || (outer.Pattern is not null && inner.Pattern is null);

        private NodeProjection VisitConcrete(SchemaNode node, SchemaMeta meta, string path, bool strict)
        {
            var ownLimitations = new List<string>();
            var inputLimitations = new List<string>();
            var unsupported = false;

            void InputLimitation(string message)
            {
                inputLimitations.Add(message);
                ownLimitations.Add(Limitation(path, message));
            }

            (object? Value, bool Ok) Annotation(object? value, string name)
            {
                try
                {
                    return (JsonValue(value), true);
                }
                catch (InvalidOperationException error)
                {
                    ownLimitations.Add(Limitation(path + "/" + name, "annotation omitted: " + error.Message));
                    return (null, false);
                }
            }

            var children = new List<NodeProjection>();

            NodeProjection Child(SchemaNode? value, string suffix, bool childStrict = false)
            {
                if (value is null)
                {
                    throw new InvalidOperationException(path + ": " + node.Type + " schema is missing " + suffix);
                }

                var result = Visit(value, path + "/" + suffix, childStrict);
                children.Add(result);
                return result;
            }

            var working = meta;
            foreach (var name in new[] { "min", "max", "step" })
            {
                var value = name switch
                {
                    "min" => working.Min,
                    "max" => working.Max,
                    _ => working.Step,
                };
                if (value is null || double.IsFinite(value.Value))
                {
                    continue;
                }

                // 原生的范围检查默认是 [-Infinity, Infinity]：这几个状态本来就不约束输入。
                // 只有"步长的原点靠 -Infinity"这一种会真的改结论（4 % 2 在原点 -Inf 上不成立）。
                var inert = name == "max"
                    ? value == double.PositiveInfinity
                    : name == "min" && value == double.NegativeInfinity && working.Step is null;
                if (!inert)
                {
                    InputLimitation("non-finite " + name + " constraint is omitted; native validation is required");
                }

                working = name switch
                {
                    "min" => working with { Min = null },
                    "max" => working with { Max = null },
                    _ => working with { Step = null },
                };
            }

            object core;
            DictionaryValidation? dictionary = null;
            switch (node.Type)
            {
                case SchemaTypes.Any:
                    core = true;
                    break;

                case SchemaTypes.Never:
                    core = false;
                    break;

                case SchemaTypes.Const:
                    if (node.Value is null)
                    {
                        core = false;
                        break;
                    }

                    try
                    {
                        core = Constant(
                            JsonValue(node.Value),
                            () => InputLimitation("object constant inherited-member comparison requires native validation"));
                    }
                    catch (InvalidOperationException error)
                    {
                        core = true;
                        InputLimitation("constant constraint requires native validation: " + error.Message);
                    }

                    break;

                case SchemaTypes.Boolean:
                    core = Schema("type", "boolean");
                    break;

                case SchemaTypes.String:
                    core = BuildString(working, InputLimitation);
                    break;

                case SchemaTypes.Number:
                    core = BuildNumber(working, InputLimitation);
                    break;

                case SchemaTypes.Object:
                    {
                        var required = new List<object?>();
                        var properties = new JsonMap();
                        if (node.Fields is not null)
                        {
                            foreach (var (name, field) in node.Fields)
                            {
                                var value = Child(field, name);
                                if (value.AcceptsMissing == MissingAcceptance.Rejects)
                                {
                                    required.Add(name);
                                }

                                properties.Set(name, value.Schema);
                            }
                        }

                        var map = Schema("type", "object");
                        map.Set("properties", properties);
                        if (required.Count > 0)
                        {
                            map.Set("required", required);
                        }

                        core = map;
                        break;
                    }

                case SchemaTypes.Array:
                    {
                        var item = Child(node.Inner, "items");
                        var map = Schema("type", "array");
                        map.Set("items", item.Schema);

                        // 元素自己的 `default` 不是 null 时，`min` 说的是"数组长度"，不是"元素个数下限"……
                        // 反过来说：内层的默认值存在，原生会先用它补一个元素，于是下限不再约束输入。
                        if (working.Min is { } minimum && node.Inner?.Meta.Default is null)
                        {
                            map.Set("minItems", Math.Max(0, Math.Ceiling(minimum)));
                        }

                        if (working.Max is { } maximum)
                        {
                            if (maximum < 0)
                            {
                                core = false;
                                break;
                            }

                            map.Set("maxItems", Math.Floor(maximum));
                        }

                        core = map;
                        break;
                    }

                case SchemaTypes.Dict:
                    {
                        var values = Child(node.Inner, "values");
                        var map = Schema("type", "object");
                        map.Set("additionalProperties", values.Schema);
                        if (node.SKey is not null)
                        {
                            var key = Child(node.SKey, "keys");
                            var totalString = node.SKey.Type == SchemaTypes.String
                                && node.SKey.Meta.Min is null
                                && node.SKey.Meta.Max is null
                                && node.SKey.Meta.Pattern is null;
                            if (!totalString && (strict || key.Effectful))
                            {
                                dictionary = new DictionaryValidation(key.Schema, values.Schema);
                                core = Schema("type", "object");
                                InputLimitation(key.Effectful
                                    ? "dictionary key normalization can overwrite unvalidated values; native validation is required"
                                    : "strict dictionary filtering and value validation require native validation");
                            }
                            else
                            {
                                map.Set("propertyNames", key.Schema);
                                core = map;
                            }
                        }
                        else
                        {
                            core = map;
                        }

                        break;
                    }

                case SchemaTypes.Tuple:
                    {
                        if (node.List is null)
                        {
                            throw new InvalidOperationException(path + ": tuple schema is missing its list");
                        }

                        var values = new List<NodeProjection>(node.List.Count);
                        for (var index = 0; index < node.List.Count; index++)
                        {
                            values.Add(Child(node.List[index], index.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                        }

                        var map = Schema("type", "array");
                        if (values.Count > 0)
                        {
                            map.Set("prefixItems", values.ConvertAll(value => (object?)value.Schema));
                        }

                        var floor = 0;
                        for (var index = 0; index < values.Count; index++)
                        {
                            if (values[index].AcceptsMissing == MissingAcceptance.Rejects)
                            {
                                floor = index + 1;
                            }
                        }

                        if (floor > 0)
                        {
                            map.Set("minItems", (double)floor);
                        }

                        core = map;
                        break;
                    }

                case SchemaTypes.Union:
                    {
                        if (node.List is null)
                        {
                            throw new InvalidOperationException(path + ": union schema is missing its list");
                        }

                        var variants = new List<NodeProjection>(node.List.Count);
                        for (var index = 0; index < node.List.Count; index++)
                        {
                            variants.Add(Child(node.List[index], index.ToString(System.Globalization.CultureInfo.InvariantCulture), strict));
                        }

                        // 前面任一个分支能改写输入 ⇒ 后面分支看到的不是同一份数据 ⇒ 静态的 anyOf 会说谎。
                        var rewrites = false;
                        for (var index = 0; index < variants.Count - 1; index++)
                        {
                            rewrites |= variants[index].Mutating;
                        }

                        if (rewrites)
                        {
                            core = true;
                            InputLimitation("earlier union branches may alter later validation inputs; native validation is required");
                        }
                        else
                        {
                            core = variants.Count > 0
                                ? Schema("anyOf", variants.ConvertAll(variant => (object?)variant.Schema))
                                : false;
                        }

                        break;
                    }

                case SchemaTypes.Transform:
                    core = Child(node.Inner, "input", childStrict: true).Schema;
                    InputLimitation("transform callback validation and normalization are not executed or projected");
                    break;

                default:
                    core = true;
                    unsupported = true;
                    InputLimitation("native schema type " + node.Type + " is not statically projected");
                    break;
            }

            if (working.Loose)
            {
                core = true;
                InputLimitation("loose validation can replace invalid values with defaults");
            }

            var recursive = false;
            var effectfulChildren = false;
            var mutatingChildren = false;
            var exactChildren = true;
            foreach (var child in children)
            {
                recursive |= child.Recursive;
                effectfulChildren |= child.Effectful;
                mutatingChildren |= child.Mutating;
                exactChildren &= child.Exact;
            }

            var container = node.Type is SchemaTypes.Object or SchemaTypes.Array or SchemaTypes.Dict or SchemaTypes.Tuple;
            var mutating = unsupported || mutatingChildren || (container && effectfulChildren);
            var exact = inputLimitations.Count == 0 && exactChildren;

            var fallbackOk = false;
            object? fallback = null;
            // ⚠️ §367 / `C224`：上游是 `meta.default === undefined ? undefined : annotation(meta.default, 'default')`
            // ——**显式 null 也要写出 `default: null`**。本仓旧版用 `Default is not null`，把
            // "写了 null" 当成 "没写"；现在判 `HasDefault`（有没有这个键），`Annotation(null, …)`
            // 产出的就是 JSON null。`acceptsMissing` 那一支仍按 `Default is null` 判，
            // 与上游 `meta.default == null` 一致，不因这一格改变。
            if (working.HasDefault)
            {
                var annotated = Annotation(working.Default, "default");
                fallbackOk = annotated.Ok;
                fallback = annotated.Value;
            }

            MissingAcceptance acceptsMissing;
            if (working.Required)
            {
                acceptsMissing = MissingAcceptance.Rejects;
            }
            else if (unsupported)
            {
                acceptsMissing = MissingAcceptance.Unknown;
            }
            else if (working.Default is null)
            {
                acceptsMissing = MissingAcceptance.Accepts;
            }
            else if (!fallbackOk)
            {
                acceptsMissing = MissingAcceptance.Unknown;
            }
            else if (recursive)
            {
                acceptsMissing = MissingAcceptance.Unknown;
                InputLimitation("recursive default validation cannot be decided statically");
            }
            else if (!exact)
            {
                acceptsMissing = MissingAcceptance.Unknown;
            }
            else
            {
                acceptsMissing = JsonSchemaMatch.Matches(core, fallback)
                    ? MissingAcceptance.Accepts
                    : MissingAcceptance.Rejects;
            }

            var annotations = new JsonMap();
            if (fallbackOk)
            {
                annotations.Set("default", fallback);
            }

            var native = new JsonMap();
            // ⚠️ §368 / `C224`：上游 projector.ts:399-408 —— meta.description 是「同一个键、两种值」。
            // 字符串形式只写 annotations.description；对象形式还要把整表写进 x-cordis.descriptions，
            // 再按 en → '' → Object.values(...)[0] 降级出一条 description（只有字符串才写）。
            // annotation 失败时两支都不写；JsonValue 对 Delegate 直接抛，不会执行表里的回调。
            if (working.Description is { } description)
            {
                annotations.Set("description", description);
            }
            else if (working.Descriptions is { } descriptions)
            {
                var annotated = Annotation(AsDictionary(descriptions), "description");
                if (annotated.Ok)
                {
                    native.Set("descriptions", annotated.Value);
                    object? chosen = descriptions.TryGetValue("en", out var english) && english is not null
                        ? english
                        : descriptions.TryGetValue("", out var blank) && blank is not null
                            ? blank
                            : descriptions.Values.FirstOrDefault();
                    if (chosen is string text)
                    {
                        annotations.Set("description", text);
                    }
                }
            }

            if (dictionary is not null)
            {
                var value = new JsonMap();
                value.Set("keySchema", dictionary.KeySchema);
                value.Set("valueSchema", dictionary.ValueSchema);
                native.Set("dictionaryValidation", value);
            }

            void Copy(string name, object? value)
            {
                if (value is null)
                {
                    return;
                }

                var result = Annotation(value, name);
                if (result.Ok)
                {
                    native.Set(name, result.Value);
                }
            }

            Copy("role", working.Role);
            Copy("extra", working.Extra);

            // ⚠️ 旧注释「布尔型只在为 true 时出现（JS 里 false 与 undefined 由调用处分开）」
            // 是 §163 时点的错判，按 §337 保留作历史：上游 <c>projector.ts:411</c> 的
            // copy 只跳过 undefined，而 vendor/schemastery 的五个 setter 能写显式 false，
            // 于是键表里的布尔键会写出 false。§373 改判 HasX（有没有键），值 false 照写。
            Copy("hidden", working.HasHidden ? working.Hidden : null);
            Copy("disabled", working.HasDisabled ? working.Disabled : null);
            Copy("collapse", working.HasCollapse ? working.Collapse : null);
            Copy("link", working.Link);
            Copy("comment", working.Comment);
            // ⚠️ §368 / `C224`：上游 :414 的键表里 badges 排在 comment 与 loose 之间，
            // 本仓旧版整支漏了它。投影器只搬运、不解释内容（types.ts:73 的形状由宿主侧保证）。
            Copy("badges", working.Badges);
            Copy("loose", working.HasLoose ? working.Loose : null);
            // `volatile` 不在上游布尔 setter 表里（本仓无显式 false 入口），按实测保持原判。
            Copy("volatile", working.Volatile ? true : null);

            if (working.Pattern?.Flags is { Length: > 0 } flags)
            {
                Copy("patternFlags", flags);
            }

            if (node.Type == SchemaTypes.Union)
            {
                native.Set("branchSelection", "first-success");
            }

            if (acceptsMissing == MissingAcceptance.Unknown)
            {
                native.Set("omissionValidation", "runtime");
            }

            if (ownLimitations.Count > 0)
            {
                native.Set("type", node.Type);
                Copy("min", working.Min);
                Copy("max", working.Max);
                Copy("step", working.Step);
                if (working.Pattern is { } pattern)
                {
                    var value = new JsonMap();
                    value.Set("source", pattern.Source);
                    if (pattern.Flags.Length > 0)
                    {
                        value.Set("flags", pattern.Flags);
                    }

                    Copy("pattern", value);
                }

                native.Set("limitations", ownLimitations.ConvertAll(item => (object?)item));
            }

            if (native.Count > 0)
            {
                annotations.Set("x-cordis", native);
            }

            var input = Nullable(core, acceptsMissing != MissingAcceptance.Rejects);
            var schema = new JsonMap();
            if (input is bool flag)
            {
                if (!flag)
                {
                    schema.Set("not", new JsonMap());
                }
            }
            else
            {
                foreach (var (name, value) in (JsonMap)input)
                {
                    schema.Set(name, value);
                }
            }

            foreach (var (name, value) in annotations)
            {
                schema.Set(name, value);
            }

            return new NodeProjection(
                schema,
                acceptsMissing,
                exact && acceptsMissing != MissingAcceptance.Unknown,
                recursive,
                unsupported || node.Type == SchemaTypes.Transform || working.Loose || effectfulChildren,
                mutating);
        }

        private object BuildString(SchemaMeta meta, Action<string> inputLimitation)
        {
            var map = Schema("type", "string");
            if (meta.Min is { } minimum)
            {
                if (minimum <= 1)
                {
                    map.Set("minLength", Math.Max(0, Math.Ceiling(minimum)));
                }
                else
                {
                    inputLimitation("UTF-16 minimum length requires native validation");
                }
            }

            if (meta.Max is { } maximum)
            {
                if (maximum < 0)
                {
                    return false;
                }

                var floor = Math.Floor(maximum);
                map.Set("maxLength", floor);
                if (floor > 0)
                {
                    inputLimitation("UTF-16 maximum length requires native validation");
                }
            }

            if (meta.Pattern is { } pattern)
            {
                if (owner._portablePattern(pattern.Source, pattern.Flags))
                {
                    map.Set("pattern", pattern.Source);
                }
                else
                {
                    inputLimitation("regular-expression syntax or Unicode semantics require native validation");
                }
            }

            return map;
        }

        private static object BuildNumber(SchemaMeta meta, Action<string> inputLimitation)
        {
            var map = Schema("type", "number");
            if (meta.Min is { } minimum)
            {
                map.Set("minimum", minimum);
            }

            if (meta.Max is { } maximum)
            {
                map.Set("maximum", maximum);
            }

            if (meta.Step is { } raw && raw != 0)
            {
                var step = Math.Abs(raw);
                var origin = meta.Min ?? 0;
                if (step != Math.Floor(step) || origin % step != 0)
                {
                    inputLimitation("fractional or offset numeric step requires native validation");
                }
                else if (step == 1)
                {
                    map.Set("type", "integer");
                }
                else
                {
                    map.Set("multipleOf", step);
                }
            }

            return map;
        }

        private object Nullable(object core, bool accepts)
        {
            if (core is bool flag)
            {
                if (accepts)
                {
                    return flag ? true : (object)Schema("type", "null");
                }

                return flag ? Schema("not", Schema("type", "null")) : false;
            }

            var map = (JsonMap)core;
            map.TryGet("type", out var typeValue);
            List<string>? types = typeValue switch
            {
                string single => [single],
                List<object?> list => list.ConvertAll(item => (string)item!),
                _ => null,
            };

            if (types is null)
            {
                if (accepts)
                {
                    var anyOf = new JsonMap();
                    anyOf.Set("anyOf", new List<object?> { map, Schema("type", "null") });
                    return anyOf;
                }

                var copied = map.Copy();
                copied.Set("not", Schema("type", "null"));
                return copied;
            }

            List<string> final;
            if (accepts)
            {
                final = [];
                foreach (var type in types)
                {
                    if (!final.Contains(type, StringComparer.Ordinal))
                    {
                        final.Add(type);
                    }
                }

                if (!final.Contains("null", StringComparer.Ordinal))
                {
                    final.Add("null");
                }
            }
            else
            {
                final = types.FindAll(type => type != "null");
            }

            if (final.Count == 0)
            {
                return false;
            }

            var result = map.Copy();
            result.Set("type", final.Count == 1 ? final[0] : final.ConvertAll(type => (object?)type));
            return result;
        }

        /// <summary>在每一个"值位置"挂上加载器表达式分支（含注解搬运）。</summary>
        /// <param name="schema">schema。</param>
        /// <param name="valuePosition">这个位置是不是"一个配置值"。</param>
        /// <param name="enabled">表达式是否还有效（属性名与 <c>not</c> 里会关掉）。</param>
        /// <returns>加工后的 schema。</returns>
        /// <remarks>
        /// <b>为什么只有值位置能放表达式。</b> <c>!!js</c> 标量在 YAML 里可以出现在任何位置，
        /// 但加载器只在"某个配置项的值"这一层替换它——属性名、<c>not</c> 的内部都是结构位置，
        /// 在那里允许表达式会让一份 schema 认下它根本表达不了的东西。
        /// </remarks>
        private JsonMap Expressions(JsonMap schema, bool valuePosition = true, bool enabled = true)
        {
            var result = schema.Copy();
            if (result.TryGet("properties", out var properties) && properties is JsonMap declared)
            {
                var copy = new JsonMap();
                foreach (var (name, child) in declared)
                {
                    copy.Set(name, Expressions((JsonMap)child!, valuePosition: true, enabled: enabled));
                }

                result.Set("properties", copy);
            }

            foreach (var name in new[] { "items", "additionalProperties" })
            {
                if (!result.TryGet(name, out var child))
                {
                    continue;
                }

                result.Set(name, child is false ? false : Expressions((JsonMap)child!, valuePosition: true, enabled: enabled));
            }

            if (result.TryGet("propertyNames", out var names))
            {
                result.Set("propertyNames", Expressions((JsonMap)names!, valuePosition: false, enabled: false));
            }

            if (result.TryGet("prefixItems", out var prefix) && prefix is List<object?> items)
            {
                result.Set("prefixItems", items.ConvertAll(item => (object?)Expressions((JsonMap)item!, valuePosition: true, enabled: enabled)));
            }

            if (result.TryGet("anyOf", out var anyOf) && anyOf is List<object?> branches)
            {
                result.Set("anyOf", branches.ConvertAll(item => (object?)Expressions((JsonMap)item!, valuePosition: false, enabled: enabled)));
            }

            if (result.TryGet("not", out var negated))
            {
                result.Set("not", Expressions((JsonMap)negated!, valuePosition: false, enabled: false));
            }

            if (!valuePosition || !enabled)
            {
                return result;
            }

            var annotations = new JsonMap();
            foreach (var name in new[] { "title", "description", "default", "$comment", "x-cordis" })
            {
                if (result.TryGet(name, out var value))
                {
                    annotations.Set(name, value);
                    result.Remove(name);
                }
            }

            var wrapper = annotations;
            wrapper.Set("anyOf", new List<object?> { result, Schema("$ref", "#/$defs/loaderExpression") });
            return wrapper;
        }

        private static object Constant(object? value, Action objectComparison)
        {
            if (value is List<object?> items)
            {
                var array = Schema("type", "array");
                array.Set("minItems", (double)items.Count);
                array.Set("maxItems", (double)items.Count);
                array.Set("items", false);
                if (items.Count > 0)
                {
                    array.Set("prefixItems", items.ConvertAll(item => (object?)Constant(item, objectComparison)));
                }

                return array;
            }

            if (value is JsonMap members)
            {
                objectComparison();
                var properties = new JsonMap();
                foreach (var (name, child) in members)
                {
                    properties.Set(name, Constant(child, objectComparison));
                }

                var required = new List<object?>();
                foreach (var name in properties.Keys)
                {
                    if (!InheritedNames.Contains(name, StringComparer.Ordinal) && members[name] is not null)
                    {
                        required.Add(name);
                    }
                }

                var pattern = string.Join("|", Array.ConvertAll(InheritedNames, EscapeForPattern));
                var patterns = new JsonMap();
                patterns.Set("^(?:" + pattern + ")$", new JsonMap());

                var map = Schema("type", "object");
                map.Set("properties", properties);
                map.Set("additionalProperties", Schema("type", "null"));
                map.Set("patternProperties", patterns);
                if (required.Count > 0)
                {
                    map.Set("required", required);
                }

                return map;
            }

            return Schema("const", value);
        }

        private void ValidateVolatile(SchemaNode node, SchemaMeta meta, object identity, string path, bool blocked)
        {
            if (!_volatileSeen.TryGetValue(identity, out var state))
            {
                state = new PlacementState();
                _volatileSeen[identity] = state;
            }

            if (blocked ? state.Blocked : state.Plain)
            {
                return;
            }

            if (blocked)
            {
                state.Blocked = true;
            }
            else
            {
                state.Plain = true;
            }

            if (meta.Volatile && blocked)
            {
                throw new InvalidOperationException(
                    path + ": volatile fields require a fixed object path without an enclosing volatile field");
            }

            var nested = blocked || meta.Volatile;
            if (node.Fields is not null)
            {
                foreach (var (name, child) in node.Fields)
                {
                    ValidateVolatile(child, child.Meta, child, path + "/" + name, nested);
                }
            }

            if (node.SKey is not null)
            {
                ValidateVolatile(node.SKey, node.SKey.Meta, node.SKey, path + "/keys", blocked: true);
            }

            // 只有"已经解出内层"的 lazy 才往下看：未解的那个 Inner 是 null，而 Builder 不许在这里跑。
            if (node.Inner is not null)
            {
                ValidateVolatile(node.Inner, node.Inner.Meta, node.Inner, path + "/inner", blocked: true);
            }

            if (node.List is not null)
            {
                for (var index = 0; index < node.List.Count; index++)
                {
                    var child = node.List[index];
                    ValidateVolatile(
                        child,
                        child.Meta,
                        child,
                        path + "/" + index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        blocked: true);
                }
            }
        }
    }

    private sealed record DictionaryValidation(JsonMap KeySchema, JsonMap ValueSchema);

    /// <summary>把只读字典换成 <see cref="JsonValue"/> 认得的字典，保持插入顺序。</summary>
    /// <remarks>
    /// 上游 <c>meta.description</c> 是普通对象，键序就是 <c>Object.values()</c> 的顺序。
    /// 本仓用 <c>IReadOnlyDictionary</c> 收口；直接交给 <see cref="JsonValue"/> 会被
    /// <see cref="Children"/> 当成一串 <c>KeyValuePair</c>（于是整表被判成"不是 JSON"）。
    /// 转成 <c>IDictionary</c> 后走的是既有 <c>CopyDictionary</c> 那条路：
    /// 既有分支一处不改，键序与「值里有委托要抛」那一档都保住了。
    /// </remarks>
    private static IDictionary<string, object?> AsDictionary(IReadOnlyDictionary<string, object?> source)
    {
        var copy = new Dictionary<string, object?>(source.Count, StringComparer.Ordinal);
        foreach (var (name, value) in source)
        {
            copy[name] = value;
        }

        return copy;
    }

    /// <summary>按"能不能进 JSON"校验一遍，再深拷一份。</summary>
    /// <param name="value">值。</param>
    /// <returns>只含 JSON 形状的副本。</returns>
    /// <exception cref="InvalidOperationException">不是 JSON 能表达的东西（或成环）。</exception>
    /// <remarks>
    /// <b>为什么要深拷而不只是校验。</b> 注解放进 schema 之后会被序列化、也可能被调用方再改；
    /// 与原生值共享引用会让"改 schema"变成"改插件自己的元数据"。上游在这里走的是
    /// <c>JSON.parse(JSON.stringify(…))</c>，同一件事。
    /// </remarks>
    private static object? JsonValue(object? value)
    {
        ValidateJson(value, new HashSet<object>(IdentityComparer.Instance));
        return CopyJson(value);
    }

    private static void ValidateJson(object? item, HashSet<object> active)
    {
        switch (item)
        {
            case null:
            case string:
            case bool:
                return;
            case double number:
                if (double.IsFinite(number))
                {
                    return;
                }

                throw new InvalidOperationException("schema annotation is not JSON-compatible");
            case float number:
                if (float.IsFinite(number))
                {
                    return;
                }

                throw new InvalidOperationException("schema annotation is not JSON-compatible");
            case decimal:
            case int or long or short or byte or sbyte or uint or ulong or ushort:
                return;
            case Delegate:
                throw new InvalidOperationException("schema annotation is not JSON-compatible");
            case JsonMap or IDictionary<string, object?> or System.Collections.IEnumerable:
                break;
            default:
                throw new InvalidOperationException("schema annotation contains a non-JSON object");
        }

        // 只挡住"还在往下走的这条链"上的重复：同一个子对象被两个键共用是合法的（它不是环）。
        if (!active.Add(item))
        {
            throw new InvalidOperationException("schema annotation contains a cycle");
        }

        foreach (var child in Children(item))
        {
            ValidateJson(child, active);
        }

        active.Remove(item);
    }

    /// <summary>按 JSON 的形状取一个容器的子项。</summary>
    /// <param name="item">容器。</param>
    /// <returns>子项。</returns>
    /// <remarks>
    /// <b>必须把 <c>Dictionary</c> 与 <c>Enumerable</c> 都认下来。</b>
    /// <see cref="SchemaNode.Object"/> / <see cref="SchemaNode.Dict"/> 的<b>隐式默认值是
    /// <c>Dictionary&lt;string, object?&gt;</c></b>（上游是 <c>{}</c>）——只认
    /// <see cref="JsonMap"/> 会把每一个对象节点的默认值当成"不是 JSON"，
    /// 于是那些节点全部丢掉 <c>default</c>、<c>acceptsMissing</c> 全变成 <c>unknown</c>，
    /// 而父对象的 <c>required</c> 也跟着全空。<b>症状是"一份缺字段的配置被放过去了"，不是崩。</b>
    /// </remarks>
    private static IEnumerable<object?> Children(object item) => item switch
    {
        JsonMap map => map.Select(pair => pair.Value),
        IDictionary<string, object?> dictionary => dictionary.Values,
        System.Collections.IEnumerable sequence => sequence.Cast<object?>(),
        _ => [],
    };

    private static object? CopyJson(object? value) => value switch
    {
        null => null,
        string or bool => value,
        JsonMap map => CopyMap(map),
        IDictionary<string, object?> dictionary => CopyDictionary(dictionary),
        System.Collections.IEnumerable sequence and not string => CopySequence(sequence),
        _ => value,
    };

    private static JsonMap CopyMap(JsonMap source)
    {
        var copy = new JsonMap();
        foreach (var (name, child) in source)
        {
            copy.Set(name, CopyJson(child));
        }

        return copy;
    }

    private static JsonMap CopyDictionary(IDictionary<string, object?> source)
    {
        var copy = new JsonMap();
        foreach (var (name, child) in source)
        {
            copy.Set(name, CopyJson(child));
        }

        return copy;
    }

    private static List<object?> CopySequence(System.Collections.IEnumerable source)
    {
        var copy = new List<object?>();
        foreach (var child in source)
        {
            copy.Add(CopyJson(child));
        }

        return copy;
    }
}
