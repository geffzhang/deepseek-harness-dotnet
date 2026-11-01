namespace Dsh.Tools;

using System.Collections;
using Dsh.Ai;
using Dsh.Cosmokit;

/// <summary>受支持子集的判定：一棵外来 JSON 树能不能当 schema 用。</summary>
/// <remarks>
/// <para>
/// <b>这一层存在的理由是"拒绝"，不是"接受"。</b> 上游把话说得很直：不支持的、放错位置的
/// 关键字必须**拒绝**，不能接受了却不执行——那会让模型拿到一份"看起来约束了、其实没约束"
/// 的参数契约，而症状是工具被喂了不该接受的参数、且没有任何一层报警。所以这里对每个
/// 认不出的键、每个位置不对的键都产出一条带路径的违规，而不是安静忽略。
/// </para>
/// <para>
/// <b>子集的形状</b>（上游模块头注的逐条落地）：任意 JSON 根；只由注解构成的无约束 schema；
/// 一个标量 <c>type</c>；对象形状的 <c>properties</c> / <c>required</c> / 布尔
/// <c>additionalProperties</c>；数组的 <c>items</c>；类型正确的标量 <c>enum</c> / <c>const</c>；
/// 恰一分支的 <c>oneOf</c>。要求对象根的消费方在收输入前再走一遍
/// <see cref="AssertObjectJsonSchema"/>。
/// </para>
/// <para>
/// <b>走法是显式栈，而且顺序是判据。</b> 上游用一张任务栈而不是递归，为的是 5,000 层嵌套的
/// 联合不爆调用栈（spec 里就有一条这个规模的用例）；而它与递归写法输出的**违规顺序**不同：
/// 子节点在"尾任务"之前跑完，于是 <c>properties must be an object of schemas</c> 先于
/// <c>required names "x" …</c>。照抄这个顺序不是为了好看——<c>violations[0]</c> 是调用方最常读
/// 的那一条。
/// </para>
/// <para>
/// <b><see cref="SchemaWalkTask"/> 为什么写成 <c>union</c> 而不是四条继承。</b> 上游的
/// <c>SchemaWalkTask</c> 本来就是一个可辨识联合（<c>{kind:'enter'} | {kind:'leave'} | …</c>），
/// 本仓升到 C# 15（.NET 11）之后有了对应物：<c>union</c> 声明出来的是一组**封闭**的事例类型，
/// 而 <c>switch</c> 表达式对它有穷尽性检查。于是"上游多了一种 kind、本仓漏了一个分支"这件事
/// 会变成编译错误，而不是运行期静默跳过一件待办。用抽象基类 + 模式匹配做不到这一点：
/// 类型是开放的，漏一个只会在运行期表现为"那条违规没被报出来"。
/// </para>
/// </remarks>
public static class JsonSchemaGuard
{
    /// <summary>受支持的约束关键字。</summary>
    private static readonly IReadOnlyList<string> ConstraintKeywords =
        ["type", "oneOf", "properties", "required", "additionalProperties", "items", "enum", "const"];

    /// <summary>受支持的注解关键字（不参与校验，但注解值必须是无损 JSON）。</summary>
    private static readonly IReadOnlyList<string> AnnotationKeywords =
        ["description", "title", "default", "examples"];

    /// <summary>与 <c>oneOf</c> 互斥的同级关键字，顺序即文案顺序。</summary>
    private static readonly IReadOnlyList<string> OneOfSiblingKeywords =
        ["properties", "required", "additionalProperties", "items", "enum", "const"];

    /// <summary>每个关键字允许出现在哪种类型上，顺序即文案顺序。</summary>
    /// <remarks>
    /// 上游用的是对象字面量 + <c>Object.entries</c>，顺序就是插入序；本仓用元组数组表达同一件事。
    /// 换成字典会让"顺序"变成哈希实现细节，而 <c>violations</c> 的顺序是判据。
    /// </remarks>
    private static readonly (string Keyword, IReadOnlyList<string> Types)[] AllowedFor =
    [
        ("properties", [JsonSchemaTypes.Object]),
        ("required", [JsonSchemaTypes.Object]),
        ("additionalProperties", [JsonSchemaTypes.Object]),
        ("items", [JsonSchemaTypes.Array]),
        ("enum", JsonSchemaTypes.Scalars),
        ("const", JsonSchemaTypes.Scalars),
    ];

    private static readonly IReadOnlyDictionary<string, object?> NoProperties =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>断言一棵原始 schema 只用了受支持子集。</summary>
    /// <param name="schema">不可信的原始 JSON Schema。</param>
    /// <returns>断言之后的句柄。</returns>
    /// <exception cref="JsonSchemaError">落在子集之外。</exception>
    /// <remarks>
    /// <b>注解构成的 schema 是合法的</b>（<c>{}</c> 就是"任意 JSON"的标准写法），
    /// 需要对象根的一律走 <see cref="AssertObjectJsonSchema"/>——两个入口分开，是因为
    /// "JSON Schema 允许任意根"与"结构化输出必须对象根"是两条不同的约束，合成一个会让
    /// 前者被后者污染。
    /// </remarks>
    public static JsonSchemaNode AssertSupportedJsonSchema(object? schema)
    {
        var violations = new List<string>();
        CheckSchemaNode(schema, "schema", violations, new HashSet<object>(ReferenceEqualityComparer.Instance));
        return violations.Count > 0 ? throw new JsonSchemaError(violations) : JsonSchemaNode.FromRaw(schema);
    }

    /// <summary>断言受支持子集之外，再加上"根必须是对象"。</summary>
    /// <param name="schema">调用方给的原始 schema。</param>
    /// <returns>断言之后的句柄。</returns>
    /// <exception cref="JsonSchemaError">落在子集之外，或根不是对象。</exception>
    /// <remarks>
    /// <b>对象根那条只在子集本身干净时才补。</b> 上游的顺序是"先走完子集，零违规才追加"，
    /// 于是 <c>{ type: 'tuple' }</c> 报的是类型不认识、而不是"根不是对象"——把两条一起报
    /// 会让作者先改错地方。
    /// </remarks>
    public static JsonSchemaNode AssertObjectJsonSchema(object? schema)
    {
        var violations = new List<string>();
        CheckSchemaNode(schema, "schema", violations, new HashSet<object>(ReferenceEqualityComparer.Instance));
        if (violations.Count == 0
            && (!IsJsonSchemaRecord(schema)
                || !AsRecord(schema).ContainsKey("type")
                || AsRecord(schema)["type"] is not string declared
                || !string.Equals(declared, JsonSchemaTypes.Object, StringComparison.Ordinal)))
        {
            violations.Add("schema.type must be \"object\" (structured output is object-rooted)");
        }

        return violations.Count > 0 ? throw new JsonSchemaError(violations) : JsonSchemaNode.FromRaw(schema);
    }

    /// <summary>判断一个值是不是一棵**普通** JSON 记录（不是数组、不是别的容器）。</summary>
    /// <param name="value">候选值。</param>
    /// <returns>是普通记录为真。</returns>
    /// <remarks>
    /// <b>本仓的"普通记录"就是 <c>IReadOnlyDictionary&lt;string, object?&gt;</c>。</b>
    /// 上游那半边判的是"原型链是 <c>Object.prototype</c> 或 <c>null</c>"，为的是把
    /// <c>Map</c> / <c>Date</c> / 类实例挡在外面；C# 的对应判据是"形状在 JSON 字母表里"，
    /// 而字母表由 <c>C042</c> 定死为这一个容器类型。
    /// <para>
    /// ⚠️ <b>泛型实参上的 <c>object?</c> 在运行期被擦除</b>，所以 <c>Dictionary&lt;string, object&gt;</c>
    /// 也认（它就是同一个 CLR 类型，`is` 判的是类型不是注解）——实测过：一度以为这里会拒，
    /// 判据当场把这个假设打红。真正会被拒的是**别的值类型**（<c>Dictionary&lt;string, string&gt;</c>、
    /// <c>Dictionary&lt;int, object&gt;</c>）与只实现 <see cref="IEnumerable"/> 的容器。
    /// </para>
    /// </remarks>
    public static bool IsPlainJsonRecord(object? value) => value is IReadOnlyDictionary<string, object?>;

    /// <summary>判断一个值是不是一棵可以用作 schema 的记录（键全是普通字符串键）。</summary>
    /// <param name="value">候选值。</param>
    /// <returns>是 schema 记录为真。</returns>
    /// <remarks>
    /// 上游在 <see cref="IsPlainJsonRecord"/> 之上多判一条"键必须全是自有可枚举字符串键"，
    /// 因为 JS 对象可以挂 symbol 键或不可枚举属性——它们**不会**被 JSON 投影出去，于是
    /// "看起来声明了、实际没声明"。C# 的字典按键类型只有字符串键、也全都可枚举，
    /// 这一条在本仓没有可判之物（`C270`）。
    /// </remarks>
    public static bool IsJsonSchemaRecord(object? value) => IsPlainJsonRecord(value);

    /// <summary>判断一个值是不是一棵普通数组（稠密、可按下标读）。</summary>
    /// <param name="value">候选值。</param>
    /// <returns>是普通数组为真。</returns>
    /// <remarks>
    /// 上游判"内在 <c>Array.prototype</c> + 稠密 + 没有 JSON 看不见的装饰"。本仓照
    /// "能不能按下标读完"来判：<see cref="IList"/> 与 <see cref="IReadOnlyList{T}"/> 都算，
    /// <c>ISet</c> / 只实现 <see cref="IEnumerable"/> 的序列不算。⚠️ 因为接受
    /// <see cref="IList"/>，<c>int[]</c> / <c>string[]</c> 这类**值类型数组**也算普通数组
    /// （上游只有一个 <c>number</c> 类型，没有这个岔口）；但 <c>ImmutableArray&lt;T&gt;</c>
    /// 不是 <see cref="IList"/>，会被拒——它不是 JSON 字母表里的形状，调用方要自己
    /// <c>.ToArray()</c>。
    /// </remarks>
    public static bool IsPlainJsonArray(object? value) => TryReadArray(value, out _);

    // ── 内部：走法 ────────────────────────────────────────────────────────────

    /// <summary>走法上的一条**惰性**路径：只在真要报违规时才拼成文本。</summary>
    /// <remarks>
    /// <para>
    /// <b>这不是提前优化，是同一件事在两种语言里代价不同。</b> 上游把路径当字符串一路拼下去：
    /// 在 V8 里那是 ConsString，构造是 O(1)、只有被读时才物化——而"被读"只发生在产生违规时，
    /// 所以一条 10 万层的深链在这条路上几乎不花钱。C# 的字符串插值**当场物化**，照抄就是
    /// 每层一次 <c>path + ".oneOf[0]"</c>，总代价 Θ(depth²)：10 万层约 100 亿个字符，
    /// 实测直接把测试跑死（那是 <c>py-types.spec.ts</c> 里"深 <c>oneOf</c> 链线性"那条用例）。
    /// </para>
    /// <para>
    /// <b>可观测行为不变。</b> <see cref="ToString"/> 拼出来的文本与原来逐字一致
    /// （第一段是根名 <c>schema</c>，之后每段自带前导点），而 <c>violations[0]</c> 是调用方
    /// 最常读的那一条——顺序与文本都得照旧。
    /// </para>
    /// </remarks>
    private sealed class SchemaPath(SchemaPath? parent, string segment)
    {
        private readonly SchemaPath? _parent = parent;

        private readonly string _segment = segment;

        /// <summary>派生下一段（每段自带前导点，与上游的插值写法一致）。</summary>
        /// <param name="segment">这一段。</param>
        /// <returns>子路径。</returns>
        internal SchemaPath Child(string segment) => new(this, segment);

        /// <inheritdoc/>
        public override string ToString()
        {
            var segments = new List<string>();
            for (var node = this; node is not null; node = node._parent)
            {
                segments.Add(node._segment);
            }

            segments.Reverse();
            return string.Concat(segments);
        }
    }

    /// <summary>一趟走法里的一件待办（上游 <c>SchemaWalkTask</c> 的四种 <c>kind</c>）。</summary>
    private union SchemaWalkTask(EnterTask, LeaveTask, OneOfTailTask, ObjectTailTask);

    private sealed record EnterTask(object? Node, SchemaPath Path);

    private sealed record LeaveTask(object Node);

    private sealed record OneOfTailTask(IReadOnlyDictionary<string, object?> Node, SchemaPath Path);

    private sealed record ObjectTailTask(
        IReadOnlyDictionary<string, object?> Node,
        SchemaPath Path,
        object? Properties);

    /// <summary>收集一棵原始 schema 树的全部违规，不使用调用栈。</summary>
    /// <param name="root">根节点。</param>
    /// <param name="rootPath">根在诊断里的名字（上游固定叫 <c>schema</c>）。</param>
    /// <param name="violations">违规去处。</param>
    /// <param name="seen">当前路径上的容器（**不是**全局已见集合，见类备注）。</param>
    private static void CheckSchemaNode(
        object? root,
        string rootPath,
        List<string> violations,
        HashSet<object> seen)
    {
        var tasks = new Stack<SchemaWalkTask>();
        tasks.Push(new EnterTask(root, new SchemaPath(null, rootPath)));

        while (tasks.Count > 0)
        {
            // 用 `switch` **表达式**而不是语句：只有表达式形式对 union 有穷尽性检查。
            // 四个分支各自做完全部工作并返回 true —— 那个 bool 没有任何调用方读，
            // 它存在只是因为 switch 表达式必须产出一个值。写成语句能省掉这个返回值，
            // 代价是"上游新增一种 kind"变成一次静默跳过，而那正是这条规则要防的事。
            _ = tasks.Pop() switch
            {
                // 从"当前路径"上摘掉：兄弟之间复用同一个子 schema 是合法的。
                LeaveTask leave => Forget(leave, seen),

                // 这一个**在分支跑完之后**才判：分支自己的违规要先报出来。
                OneOfTailTask tail => CheckOneOfTail(tail, violations),

                ObjectTailTask objectTail =>
                    CheckObjectSchemaTail(objectTail.Node, objectTail.Path, objectTail.Properties, violations),

                EnterTask enter => VisitNode(enter.Node, enter.Path, tasks, violations, seen),

                // union 的默认值是"没有内容"。走到这里说明有人把 default 压进了栈——
                // 那是本文件的构造错误，不是数据问题，所以直接抛而不是记一条违规。
                null => throw new InvalidOperationException("schema walk task has no content"),
            };
        }
    }

    private static bool Forget(LeaveTask leave, HashSet<object> seen)
    {
        seen.Remove(leave.Node);
        return true;
    }

    private static bool CheckOneOfTail(OneOfTailTask tail, List<string> violations)
    {
        foreach (var keyword in OneOfSiblingKeywords)
        {
            if (tail.Node.ContainsKey(keyword))
            {
                violations.Add($"{tail.Path}.{keyword} is not supported beside oneOf");
            }
        }

        return true;
    }

    private static bool VisitNode(
        object? node,
        SchemaPath path,
        Stack<SchemaWalkTask> tasks,
        List<string> violations,
        HashSet<object> seen)
    {
        if (!IsJsonSchemaRecord(node))
        {
            violations.Add($"{path} must be a schema object");
            return true;
        }

        var record = AsRecord(node);
        if (!seen.Add(record))
        {
            violations.Add($"{path} is circular");
            return true;
        }

        tasks.Push(new LeaveTask(record));

        foreach (var keyword in record.Keys)
        {
            if (ConstraintKeywords.Contains(keyword))
            {
                continue;
            }

            if (AnnotationKeywords.Contains(keyword))
            {
                // 上游在这里套 try：注解值可能是 getter，读它就会抛。本仓的对应情形是
                // 自定义 IReadOnlyDictionary（取值/枚举实现会抛），判据 `AThrowingAnnotation…`
                // 喂的就是这样一个容器。抛出去了会让整条断言变成一次未处理异常，
                // 而调用方对"schema 不合规"的处置是**上报**，不是崩。
                try
                {
                    if (!LosslessJsonValue.Is(record[keyword]))
                    {
                        violations.Add($"{path}.{keyword} annotation must be lossless JSON data");
                    }
                }
                catch (Exception)
                {
                    violations.Add($"{path}.{keyword} annotation must be lossless JSON data");
                }

                continue;
            }

            violations.Add(
                $"{path}.{keyword} is not a supported keyword (subset: type/oneOf/properties/required/additionalProperties/items/enum/const + annotations)");
        }

        if (record.ContainsKey("description") && record["description"] is not string)
        {
            violations.Add($"{path}.description must be a string");
        }

        if (record.ContainsKey("title") && record["title"] is not string)
        {
            violations.Add($"{path}.title must be a string");
        }

        var hasType = record.ContainsKey("type");
        var hasOneOf = record.ContainsKey("oneOf");

        if (hasType && hasOneOf)
        {
            violations.Add($"{path} cannot declare both type and oneOf");
            return true;
        }

        if (!hasType && !hasOneOf)
        {
            // 没有 type 也没有 oneOf：这一层是"无约束 JSON"，于是同级约束关键字全都无处安放。
            foreach (var keyword in OneOfSiblingKeywords)
            {
                if (record.ContainsKey(keyword))
                {
                    violations.Add($"{path}.{keyword} requires type or oneOf");
                }
            }

            return true;
        }

        if (hasOneOf)
        {
            tasks.Push(new OneOfTailTask(record, path));
            if (!TryReadArray(record["oneOf"], out var branches) || branches.Count < 2)
            {
                violations.Add($"{path}.oneOf must be an array of at least two schemas");
            }
            else
            {
                // 倒着压栈 => 正着出栈 => 违规顺序是声明顺序。
                for (var index = branches.Count - 1; index >= 0; index--)
                {
                    tasks.Push(new EnterTask(branches[index], path.Child($".oneOf[{index}]")));
                }
            }

            return true;
        }

        var declaredType = record["type"];
        if (declaredType is not string typeName || !JsonSchemaTypes.All.Contains(typeName))
        {
            violations.Add(declaredType is IList
                ? $"{path}.type must be a single type string (type arrays are not supported)"
                : $"{path}.type must be one of {string.Join('/', JsonSchemaTypes.All)}");
            return true;
        }

        foreach (var (keyword, allowedTypes) in AllowedFor)
        {
            if (record.ContainsKey(keyword) && !allowedTypes.Contains(typeName))
            {
                violations.Add($"{path}.{keyword} is not supported on type \"{typeName}\"");
            }
        }

        switch (typeName)
        {
            case JsonSchemaTypes.Object:
            {
                var hasProperties = record.ContainsKey("properties");
                var properties = hasProperties ? record["properties"] : null;

                // 尾任务先压：它的违规排在子 schema 之后。
                tasks.Push(new ObjectTailTask(record, path, properties));

                if (hasProperties)
                {
                    if (!IsJsonSchemaRecord(properties))
                    {
                        violations.Add($"{path}.properties must be an object of schemas");
                    }
                    else
                    {
                        var declared = AsRecord(properties);
                        var names = new List<string>(declared.Keys);
                        for (var index = names.Count - 1; index >= 0; index--)
                        {
                            var name = names[index];
                            tasks.Push(new EnterTask(declared[name], path.Child(".properties." + name)));
                        }
                    }
                }

                break;
            }

            case JsonSchemaTypes.Array:
                if (record.ContainsKey("items"))
                {
                    tasks.Push(new EnterTask(record["items"], path.Child(".items")));
                }

                break;

            case JsonSchemaTypes.String:
            case JsonSchemaTypes.Number:
            case JsonSchemaTypes.Integer:
            case JsonSchemaTypes.Boolean:
            case JsonSchemaTypes.Null:
                CheckScalarKeywords(record, path, typeName, violations);
                break;
        }

        return true;
    }

    /// <summary>对象根的两条尾巴：<c>required</c> 的名字必须真在 <c>properties</c> 里，<c>additionalProperties</c> 必须是布尔。</summary>
    private static bool CheckObjectSchemaTail(
        IReadOnlyDictionary<string, object?> record,
        SchemaPath path,
        object? properties,
        List<string> violations)
    {
        if (record.ContainsKey("required"))
        {
            if (!TryReadArray(record["required"], out var required)
                || required.Any(static entry => entry is not string))
            {
                violations.Add($"{path}.required must be an array of strings");
            }
            else
            {
                // ⚠️ properties 不是记录时按"空对象"处理：于是每一个 required 名字都成为违规。
                // 上游的 `isJsonSchemaRecord(properties) ? properties : {}` 就是这一句，
                // 它让 `{ properties: undefined, required: ['x'] }` 一次报两条。
                var declared = IsJsonSchemaRecord(properties) ? AsRecord(properties) : NoProperties;
                foreach (var entry in required)
                {
                    var name = (string)entry!;

                    // 用 ContainsKey 而不是某种"类型上有这个名字"的判断：上游要的就是自有键。
                    // `required: ['toString']` 在 JS 里曾静默通过（原型链上有），本仓的对应
                    // 情形是任何"回落到别的名字来源"的实现。
                    if (!declared.ContainsKey(name))
                    {
                        violations.Add($"{path}.required names \"{name}\" which is not in properties");
                    }
                }
            }
        }

        if (record.ContainsKey("additionalProperties") && record["additionalProperties"] is not bool)
        {
            violations.Add($"{path}.additionalProperties must be a boolean");
        }

        return true;
    }

    /// <summary>标量节点上的 <c>enum</c> / <c>const</c>：类型必须与 <c>type</c> 一致，且 <c>const</c> 要在 <c>enum</c> 里。</summary>
    private static void CheckScalarKeywords(
        IReadOnlyDictionary<string, object?> record,
        SchemaPath path,
        string typeName,
        List<string> violations)
    {
        var hasEnum = record.ContainsKey("enum");
        IReadOnlyList<object?>? allowed = null;
        var enumValid = false;
        if (hasEnum && TryReadArray(record["enum"], out var entries))
        {
            allowed = entries;
            enumValid = entries.Count > 0 && entries.All(entry => MatchesScalar(typeName, entry));
        }

        if (hasEnum && !enumValid)
        {
            violations.Add($"{path}.enum must be a non-empty array of {typeName} values");
        }

        if (!record.ContainsKey("const"))
        {
            return;
        }

        var declared = record["const"];
        if (!MatchesScalar(typeName, declared))
        {
            violations.Add($"{path}.const must be a {typeName} value");
        }
        else if (enumValid && !allowed!.Any(entry => ScalarEquals(entry, declared)))
        {
            violations.Add($"{path}.const must be one of {path}.enum when both are declared");
        }
    }

    // ── 内部：形状与标量 ──────────────────────────────────────────────────────

    private static IReadOnlyDictionary<string, object?> AsRecord(object? value) =>
        (IReadOnlyDictionary<string, object?>)value!;

    internal static bool TryReadArray(object? value, out IReadOnlyList<object?> items)
    {
        if (value is IReadOnlyList<object?> readOnly)
        {
            items = readOnly;
            return true;
        }

        if (value is IList list)
        {
            var buffer = new List<object?>(list.Count);
            for (var index = 0; index < list.Count; index++)
            {
                buffer.Add(list[index]);
            }

            items = buffer;
            return true;
        }

        items = [];
        return false;
    }

    /// <summary>无损的有限 JSON 数字，不含负零（上游 <c>isJsonNumber</c>）。</summary>
    /// <remarks>
    /// <b><c>internal</c> 是因为值校验的 <c>number</c> 那一条要问同一个问题。</b>
    /// 上游两侧各写一遍 <c>isJsonNumber</c> 的调用，但函数只有一份；本仓若各写一份，
    /// "负零算不算无损"这条就会在某个下午被改在一侧。
    /// </remarks>
    internal static bool IsJsonNumber(object? value) => value switch
    {
        double number => double.IsFinite(number) && !(number == 0 && double.IsNegative(number)),
        float single => float.IsFinite(single) && !(single == 0 && float.IsNegative(single)),
        decimal => true,
        sbyte or byte or short or ushort or int or uint or long or ulong => true,
        _ => false,
    };

    /// <summary>一个标量是不是符合某个声明类型。</summary>
    private static bool MatchesScalar(string typeName, object? value) => typeName switch
    {
        JsonSchemaTypes.String => value is string,
        JsonSchemaTypes.Number => IsJsonNumber(value),
        JsonSchemaTypes.Integer => IsJsonNumber(value) && IsIntegral(value),
        JsonSchemaTypes.Boolean => value is bool,
        JsonSchemaTypes.Null => value is null,
        _ => false,
    };

    /// <summary>值是不是一个 JS 的 <c>number</c>（对应上游 <c>typeof v === 'number'</c>）。</summary>
    /// <remarks>
    /// <para>
    /// <b>它和 <see cref="IsJsonNumber"/> 是两个问题。</b> 值校验的 <c>number</c> 那一条要
    /// 分开报两种违规：不是数（<c>"value" must be a number</c>）与是数但不能无损表示
    /// （<c>"value" must be a finite JSON number</c>）。合成一个谓词就会把两条文案压成一条，
    /// 而调用方（PTC 生成器、工具执行器）读的是整句。
    /// </para>
    /// <para>
    /// <b>"JS 的 number"在本仓是一个盒子集合，不是一个类型。</b> 上游只有 <c>double</c> 一种数，
    /// 本仓的 <c>1</c> 可能是 <c>int</c> / <c>1L</c> / <c>1.0</c> / <c>1m</c>
    /// ——它们全都是 <c>typeof 'number'</c>。反过来 <c>char</c> / <c>nint</c> 不在集合里：
    /// 它们在 JSON 字母表里本来也没有位置（`C042`）。
    /// </para>
    /// </remarks>
    internal static bool IsNumericBox(object? value) =>
        value is double or float or decimal or sbyte or byte or short or ushort or int or uint or long or ulong;

    /// <summary>一个数值盒子是不是整数（上游 <c>Number.isInteger</c>）。</summary>
    /// <remarks><c>internal</c> 的理由同 <see cref="IsJsonNumber"/>：值校验的 <c>integer</c> 那一条要问同一句话。</remarks>
    internal static bool IsIntegral(object? value) => value switch
    {
        double number => Math.Truncate(number) == number,
        float single => MathF.Truncate(single) == single,
        decimal number => decimal.Truncate(number) == number,
        sbyte or byte or short or ushort or int or uint or long or ulong => true,
        _ => false,
    };

    /// <summary>把一个 JSON 标量渲染成 <c>JSON.stringify(value)</c> 的文本。</summary>
    /// <param name="value">标量：<see langword="null"/>、布尔、字符串或任意数值盒子。</param>
    /// <returns>JS 会产出的文本。</returns>
    /// <exception cref="InvalidOperationException">不是 JSON 标量（容器、或本仓字母表外的形状）。</exception>
    /// <remarks>
    /// <para>
    /// <b>它住在守卫里，因为"一个 JSON 标量长成什么文本"是共享词汇，不是某个消费者的私有事。</b>
    /// 现在有两个消费者：值校验拼 <c>enum</c> / <c>const</c> 的违规文案，PTC 的 TS 投影拼
    /// <c>const</c> / <c>enum</c> 的类型字面量。两者问的是同一个问题，各写一份就会在某个下午
    /// 分成"<c>1e-5</c> 还是 <c>0.00001</c>"两种答案。
    /// </para>
    /// <para>
    /// <b>三条规则，逐条对应 <c>JSON.stringify</c>。</b> 字符串走 <see cref="JsText.Quote"/>
    /// （转义集合）；数字走 <see cref="JsNumbers.Format"/>（ECMA-262 <c>Number::toString</c>）；
    /// 非有限值与非负零写成 <c>null</c>／<c>0</c>——那是**序列化器**的规则，不是格式化器的规则，
    /// 所以这一层必须自己判（见 <see cref="JsNumbers.Format"/> 的备注）。
    /// </para>
    /// <para>
    /// <b>⚠️ 整型盒子先转 <see cref="double"/> 是忠实的，但只在 2⁵³ 以内。</b>
    /// 上游只有 float64 一种数，<c>2**53 + 1</c> 在那边根本存不住；本仓的 <c>long</c> 存得住，
    /// 转过去会静默丢掉低位。这条路只在"schema 作者把这种大整数写进 <c>const</c>"时才会走到，
    /// 而那种 schema 在 JS 侧本来也写不出来——登记见 <c>C278</c>。
    /// </para>
    /// </remarks>
    internal static string RenderJsonScalar(object? value) => value switch
    {
        null => "null",
        string text => JsText.Quote(text),
        bool flag => flag ? "true" : "false",
        double or float or decimal or sbyte or byte or short or ushort or int or uint or long or ulong =>
            IsJsonNumber(value) ? JsNumbers.Format(ToDouble(value)) : "null",
        _ => throw new InvalidOperationException("value is not a JSON scalar"),
    };

    /// <summary>标量相等：两种数值表示算同一个数，其余按各自的值语义。</summary>
    /// <remarks>
    /// <b>为什么要专门写这一条。</b> 上游只有一个 <c>number</c> 类型，所以
    /// <c>enum: [1]</c> 与 <c>const: 1</c> 天然相等；本仓的 <c>1</c> 可能是 <c>int</c>、
    /// <c>1L</c>、<c>1.0</c> 三种盒子，直接 <c>Equals</c> 会让"同一个数"被判成两个，
    /// 于是合法的 <c>{ type: 'integer', enum: [1], const: 1L }</c> 报出
    /// <c>const must be one of enum</c>——一条看起来完全无解的诊断。
    /// <para>
    /// <b><c>internal</c> 的理由同 <see cref="IsJsonNumber"/>。</b> 值校验要判"这个值在不在
    /// <c>enum</c> 里、等不等于 <c>const</c>"——那是同一个问题：本仓一个数有几种盒子。
    /// </para>
    /// </remarks>
    internal static bool ScalarEquals(object? left, object? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        if (IsJsonNumber(left) && IsJsonNumber(right))
        {
            return ToDouble(left) == ToDouble(right);
        }

        return left.Equals(right);
    }

    private static double ToDouble(object value) => value switch
    {
        double number => number,
        float single => single,
        decimal number => (double)number,
        _ => Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture),
    };
}
