namespace Dsh.Tools;

using System.Collections;
using System.Text;
using Dsh.Ai;

/// <summary>按一棵**已被断言**的原始 schema 校验候选值（上游 <c>validateJsonSchemaValue</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它是 <see cref="JsonSchemaGuard"/> 的另一半，方向相反。</b> 守卫回答"这棵 schema 能不能用"，
/// 这里回答"这个值符不符合那棵 schema"。两半共用一个数据模型（<see cref="JsonSchemaNode"/> 包着
/// 原始容器树）和一批谓词（<see cref="JsonSchemaGuard.IsJsonNumber"/> 等），但判据是两套：
/// 守卫的违规说的是 <c>schema.…</c>，这里的违规说的是值路径（<c>value.file</c>），
/// 因为读它们的是两个人——前者是写 schema 的作者，后者是拿到工具参数被拒的调用方。
/// </para>
/// <para>
/// <b>为什么是显式帧而不是递归。</b> 上游用一张帧栈，理由是 5,000 层嵌套的 <c>oneOf</c>
/// 不许爆调用栈；.NET 的栈溢出是**不可捕获**的进程终止，症状是测试宿主整个消失（报出来是
/// "没有汇总行"，不是"这条用例失败"），所以这条纪律在本仓比在上游更硬。
/// </para>
/// <para>
/// <b>帧为什么**不是**一个 C# 15 的 <c>union</c>（与 §190 的判定标准对照）。</b>
/// 联合表达的是"一个值属于封闭的一组事例"，而这里的帧是**一台状态机的一步**：
/// 同一帧先处于 <see cref="FramePhase.Start"/>、再处于 <see cref="FramePhase.Children"/>，
/// 两种相位共享同一份聚合状态（已收的违规、已匹配的分支数、还没跑的孩子）。改成三种帧类型
/// 的联合，就得在相位切换时把状态搬来搬去，而"异常往上找最近的会接的帧"
/// （<see cref="ValueFrame.Catches"/>）要求**所有帧同形**、能被一视同仁地弹栈。
/// 换句话说：这里缺的不是判别集，是一个可变记录。
/// </para>
/// <para>
/// <b>违规的顺序是契约。</b> 一趟走法里：先"缺必填项"，再"各孩子按 <c>properties</c> 的
/// 声明序"，最后"多余的属性"。调用方读的是 <c>[0]</c>。
/// </para>
/// </remarks>
public static class JsonSchemaValueValidation
{
    /// <summary>空 path 的根标签（上游 <c>diagnosticPath</c> 里那个 <c>'arguments'</c>）。</summary>
    /// <remarks>
    /// <b>空串是"匿名根"而不是"没有路径"。</b> PTC 生成器用它表达"这次的根是一组参数"，
    /// 于是诊断里会读成 <c>arguments.file</c>。把空串原样印出来会得到 <c>".file"</c>
    /// 与 <c>""</c> 两条谁也读不懂的文案。
    /// </remarks>
    private const string ImplicitRootLabel = "arguments";

    private static readonly IReadOnlyDictionary<string, object?> NoProperties =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>校验一个候选值。</summary>
    /// <param name="schema">已被 <see cref="JsonSchemaGuard.AssertSupportedJsonSchema"/> 断言的 schema。</param>
    /// <param name="value">候选值（任意 CLR 值，函数对它是**全函数**）。</param>
    /// <param name="path">诊断里的根标签；空串表示"匿名根"（会读成 <c>arguments</c>）。</param>
    /// <returns>按走法顺序排列的违规；空表示合法。</returns>
    /// <exception cref="JsonSchemaUnreachableVariantError">
    /// 节点里出现了七种类型之外的 <c>type</c>——只有绕过断言伪造的节点才会这样
    /// （上游 <c>assertNever</c> 兜底）。
    /// </exception>
    /// <remarks>
    /// <b>它不抛"值不合法"。</b> 违规是一条**返回值**：工具执行器要把它们拼进给模型看的
    /// 拒绝理由里，一次拿到全部比来回试便宜。唯一会抛的是"schema 是伪造的"——那是本仓的 bug，
    /// 不是调用方的错，两者混成同一条返回会让上游的兜底判据失去落点。
    /// </remarks>
    public static IReadOnlyList<string> Validate(JsonSchemaNode schema, object? value, string path = "value")
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(path);
        return [.. CheckValue(schema, value, path)];
    }

    // ── 内部：一台显式帧的状态机 ──────────────────────────────────────────────

    /// <summary>一帧的相位：还没读关键字 / 正在跑孩子。</summary>
    private enum FramePhase
    {
        /// <summary>刚压栈，尚未读这一层的 <c>oneOf</c> / <c>type</c>。</summary>
        Start,

        /// <summary>孩子已经排好队，正在逐个跑。</summary>
        Children,
    }

    /// <summary>一帧在 <see cref="FramePhase.Children"/> 里要做哪种收尾。</summary>
    private enum FrameKind
    {
        /// <summary>还没有孩子（叶子帧在 <see cref="FramePhase.Start"/> 里就结束了）。</summary>
        None,

        /// <summary>恰一分支的 <c>oneOf</c>：数"跑出零违规"的分支有几支。</summary>
        OneOf,

        /// <summary>对象：收尾时判"能不能无损表示成 JSON 对象"。</summary>
        Object,

        /// <summary>数组：收尾时判"能不能无损表示成稠密 JSON 数组"。</summary>
        Array,
    }

    /// <summary>一件待跑的孩子（上游 <c>ValueChild</c>）。</summary>
    private sealed record ValueChild(JsonSchemaNode Node, object? Value, string Path);

    /// <summary>一趟走法里的一帧。</summary>
    /// <remarks>
    /// <b>字段是可变的，而且必须是。</b> 相位推进要往同一帧里追加孩子、累加匹配数、
    /// 攒违规；上游也是这么写的（一个 <c>let frame</c> ＋ 就地赋值）。见类型注释里
    /// "为什么不是联合"那一段。
    /// </remarks>
    private sealed class ValueFrame
    {
        internal ValueFrame(JsonSchemaNode node, object? value, string path)
        {
            Node = node;
            Value = value;
            Path = path;
        }

        /// <summary>这一层的 schema 节点（可能只是一个原始子树，不是断言入口给的句柄）。</summary>
        internal JsonSchemaNode Node { get; }

        /// <summary>要校验的值。</summary>
        internal object? Value { get; }

        /// <summary>诊断路径。</summary>
        internal string Path { get; }

        /// <summary>这一层"接得住"孩子抛出的异常（上游 <c>frame.catches</c>）。</summary>
        /// <remarks>
        /// <b>会接的条件是"没有声明自己认不出的 type"。</b> 读一个会抛的容器时，异常要在
        /// 最近一个**类型可信**的帧上变成一条"不是无损 JSON"的违规；而一个类型本身就认不出的
        /// 伪造节点不许把异常咽掉——那会把"schema 是伪造的"降级成"值不合法"。
        /// </remarks>
        internal bool Catches { get; set; }

        /// <summary>当前相位。</summary>
        internal FramePhase Phase { get; set; } = FramePhase.Start;

        /// <summary>收尾方式。</summary>
        internal FrameKind Kind { get; set; } = FrameKind.None;

        /// <summary>还没跑的孩子。</summary>
        internal List<ValueChild> Children { get; set; } = [];

        /// <summary>下一个要跑的孩子。</summary>
        internal int ChildIndex { get; set; }

        /// <summary>已经收到的违规（含"缺必填项"）。</summary>
        internal List<string> Violations { get; set; } = [];

        /// <summary>孩子全跑完之后才追加的违规（"多余的属性"）。</summary>
        internal List<string> TailViolations { get; set; } = [];

        /// <summary><see cref="FrameKind.OneOf"/> 里"零违规"的分支数。</summary>
        internal int Matches { get; set; }
    }

    private static List<string> CheckValue(JsonSchemaNode schema, object? value, string path)
    {
        var frames = new List<ValueFrame> { new(schema, value, path) };
        string[]? rootResult = null;

        // 一条结果回到"现在的栈顶"：没有栈顶就是根的结论，<c>oneOf</c> 父亲只数命中，其余追加违规。
        void Receive(string[] result)
        {
            if (frames.Count == 0)
            {
                rootResult = result;
                return;
            }

            var parent = frames[^1];
            if (parent.Kind == FrameKind.OneOf)
            {
                if (result.Length == 0)
                {
                    parent.Matches++;
                }

                return;
            }

            parent.Violations.AddRange(result);
        }

        void Finish(string[] result)
        {
            frames.RemoveAt(frames.Count - 1);
            Receive(result);
        }

        while (frames.Count > 0)
        {
            var frame = frames[^1];
            try
            {
                if (frame.Phase == FramePhase.Children)
                {
                    if (frame.ChildIndex < frame.Children.Count)
                    {
                        var child = frame.Children[frame.ChildIndex++];
                        frames.Add(new ValueFrame(child.Node, child.Value, child.Path));
                        continue;
                    }

                    if (frame.Kind == FrameKind.OneOf)
                    {
                        Finish(frame.Matches == 1
                            ? []
                            : [$"\"{DiagnosticPath(frame.Path)}\" must match exactly one oneOf branch (matched {frame.Matches})"]);
                        continue;
                    }

                    frame.Violations.AddRange(frame.TailViolations);
                    if (frame.Violations.Count > 0)
                    {
                        Finish([.. frame.Violations]);
                    }
                    else if (frame.Kind == FrameKind.Object)
                    {
                        Finish(SafelyIsLossless(frame.Value)
                            ? []
                            : [$"\"{DiagnosticPath(frame.Path)}\" must be a lossless JSON object"]);
                    }
                    else
                    {
                        Finish(SafelyIsLossless(frame.Value)
                            ? []
                            : [$"\"{DiagnosticPath(frame.Path)}\" must be a dense lossless JSON array"]);
                    }

                    continue;
                }

                // ── Start：读这一层的关键字 ──────────────────────────────────
                var hasType = frame.Node.TryRead("type", out var declaredType) && declaredType is string;
                var typeName = hasType ? (string)declaredType! : null;
                frame.Catches = !hasType || JsonSchemaTypes.All.Contains(typeName!);

                if (frame.Node.Has("oneOf"))
                {
                    if (!JsonSchemaGuard.TryReadArray(NullToAbsent(frame.Node, "oneOf"), out var branches))
                    {
                        // 断言的 schema 里 oneOf 一定是数组；走到这儿说明节点是伪造的（`FromRaw`）。
                        // 上游在 `Array.from` 上抛、被这一帧的 catch 收成"不是无损 JSON"，
                        // 这里直接给出同一条违规——少一次抛出再捕获，结果一致。
                        Finish(LosslessValueViolation(frame.Path));
                        continue;
                    }

                    frame.Kind = FrameKind.OneOf;
                    frame.Children =
                    [
                        .. branches.Select(branch => new ValueChild(JsonSchemaNode.FromRaw(branch), frame.Value, frame.Path)),
                    ];
                    frame.ChildIndex = 0;
                    frame.Matches = 0;
                    frame.Phase = FramePhase.Children;
                    continue;
                }

                if (!hasType)
                {
                    // 无约束的 schema 只要求"这个值能无损走一趟 JSON"。
                    Finish(SafelyIsLossless(frame.Value) ? [] : LosslessValueViolation(frame.Path));
                    continue;
                }

                switch (typeName)
                {
                    case JsonSchemaTypes.Object:
                    {
                        if (!JsonSchemaGuard.IsPlainJsonRecord(frame.Value))
                        {
                            Finish([$"\"{DiagnosticPath(frame.Path)}\" must be an object"]);
                            break;
                        }

                        var declared = (IReadOnlyDictionary<string, object?>)frame.Value!;
                        var properties = frame.Node.TryRead("properties", out var rawProperties)
                            && rawProperties is IReadOnlyDictionary<string, object?> declaredProperties
                                ? declaredProperties
                                : NoProperties;
                        var required = frame.Node.TryRead("required", out var rawRequired)
                            && JsonSchemaGuard.TryReadArray(rawRequired, out var requiredNames)
                                ? requiredNames
                                : [];

                        var violations = new List<string>();
                        foreach (var name in required)
                        {
                            var key = (string)name!;
                            // 在场但值是 null 通常也算"缺"：上游判的是 `=== undefined`，本仓的
                            // null 同时覆盖 undefined（`C004`）。
                            // ⚠️ **例外（§690）**：schema 自己声明了 null 分支（`type: "null"` 或
                            //    `oneOf` 里有它）时，null 是**合法值**而不是"没给"——
                            //    `write` 的输出 `before`（创建文件时没有旧内容）正是这一格。
                            //    不认这个例外，输出规范里"required 且可为 null"就永远自相矛盾。
                            var present = declared.TryGetValue(key, out var supplied)
                                && (supplied is not null
                                    || (properties.TryGetValue(key, out var childSchema)
                                        && NullBranchProbe.AdmitsNull(childSchema)));
                            if (!present)
                            {
                                violations.Add($"missing required property \"{PropertyPath(frame.Path, key)}\"");
                            }
                        }

                        var children = new List<ValueChild>();
                        foreach (var (key, childSchema) in properties)
                        {
                            if (!declared.ContainsKey(key) || declared[key] is null)
                            {
                                continue;
                            }

                            children.Add(new ValueChild(JsonSchemaNode.FromRaw(childSchema), declared[key], PropertyPath(frame.Path, key)));
                        }

                        var tailViolations = new List<string>();
                        if (frame.Node.TryRead("additionalProperties", out var additional) && additional is false)
                        {
                            foreach (var key in declared.Keys)
                            {
                                if (!properties.ContainsKey(key))
                                {
                                    tailViolations.Add(
                                        $"\"{PropertyPath(frame.Path, key)}\" is not a declared property (additionalProperties: false)");
                                }
                            }
                        }

                        frame.Kind = FrameKind.Object;
                        frame.Children = children;
                        frame.ChildIndex = 0;
                        frame.Violations = violations;
                        frame.TailViolations = tailViolations;
                        frame.Phase = FramePhase.Children;
                        break;
                    }

                    case JsonSchemaTypes.Array:
                    {
                        if (!JsonSchemaGuard.TryReadArray(frame.Value, out var entries))
                        {
                            Finish([$"\"{DiagnosticPath(frame.Path)}\" must be an array"]);
                            break;
                        }

                        var items = frame.Node.TryRead("items", out var declaredItems) ? JsonSchemaNode.FromRaw(declaredItems) : null;
                        var children = new List<ValueChild>();
                        if (items is not null)
                        {
                            for (var index = 0; index < entries.Count; index++)
                            {
                                children.Add(new ValueChild(items, entries[index], $"{frame.Path}[{index}]"));
                            }
                        }

                        frame.Kind = FrameKind.Array;
                        frame.Children = children;
                        frame.ChildIndex = 0;
                        frame.Violations = [];
                        frame.TailViolations = [];
                        frame.Phase = FramePhase.Children;
                        break;
                    }

                    case JsonSchemaTypes.String:
                        Finish(frame.Value is string
                            ? CheckScalarValue(frame.Node, frame.Value, frame.Path)
                            : [$"\"{DiagnosticPath(frame.Path)}\" must be a string"]);
                        break;

                    case JsonSchemaTypes.Number:
                        Finish(!JsonSchemaGuard.IsNumericBox(frame.Value)
                            ? [$"\"{DiagnosticPath(frame.Path)}\" must be a number"]
                            : !JsonSchemaGuard.IsJsonNumber(frame.Value)
                                ? [$"\"{DiagnosticPath(frame.Path)}\" must be a finite JSON number"]
                                : CheckScalarValue(frame.Node, frame.Value, frame.Path));
                        break;

                    case JsonSchemaTypes.Integer:
                        Finish(!JsonSchemaGuard.IsJsonNumber(frame.Value) || !JsonSchemaGuard.IsIntegral(frame.Value)
                            ? [$"\"{DiagnosticPath(frame.Path)}\" must be an integer"]
                            : CheckScalarValue(frame.Node, frame.Value, frame.Path));
                        break;

                    case JsonSchemaTypes.Boolean:
                        Finish(frame.Value is bool
                            ? CheckScalarValue(frame.Node, frame.Value, frame.Path)
                            : [$"\"{DiagnosticPath(frame.Path)}\" must be a boolean"]);
                        break;

                    case JsonSchemaTypes.Null:
                        Finish(frame.Value is null
                            ? CheckScalarValue(frame.Node, frame.Value, frame.Path)
                            : [$"\"{DiagnosticPath(frame.Path)}\" must be null"]);
                        break;

                    default:
                        // 七种之外的 type：只有伪造节点能走到这里（上游 assertNever 兜底）。
                        throw new JsonSchemaUnreachableVariantError(typeName!);
                }
            }
            catch (Exception)
            {
                // 最近的、类型可信的那一帧把异常接成一条违规；没有这样的帧就原样抛出去。
                var failed = frames.Count > 0 ? frames[^1] : null;
                if (failed is not null)
                {
                    frames.RemoveAt(frames.Count - 1);
                }

                while (failed is not null && !failed.Catches)
                {
                    failed = frames.Count > 0 ? frames[^1] : null;
                    if (failed is not null)
                    {
                        frames.RemoveAt(frames.Count - 1);
                    }
                }

                if (failed is null)
                {
                    throw;
                }

                Receive(LosslessValueViolation(failed.Path));
            }
        }

        // 每个根帧都以 finish 或抛出结束；这一行是"全函数"的兜底，与上游同一位置。
        return rootResult is null ? [.. LosslessValueViolation(path)] : [.. rootResult];
    }

    // ── 内部：标量与文案 ──────────────────────────────────────────────────────

    /// <summary>一个标量节点上的 <c>enum</c> / <c>const</c> 约束。</summary>
    private static string[] CheckScalarValue(JsonSchemaNode node, object? value, string path)
    {
        var allowed = node.TryRead("enum", out var declaredEnum) ? declaredEnum : null;
        if (allowed is not null
            && JsonSchemaGuard.TryReadArray(allowed, out var candidates)
            && !candidates.Any(candidate => JsonSchemaGuard.ScalarEquals(candidate, value)))
        {
            return [$"\"{DiagnosticPath(path)}\" must be one of {RenderJson(allowed)}"];
        }

        if (node.TryRead("const", out var constant) && !JsonSchemaGuard.ScalarEquals(constant, value))
        {
            return [$"\"{DiagnosticPath(path)}\" must be {RenderJson(constant)}"];
        }

        return [];
    }

    /// <summary>读一个关键字的原始值，把"缺席"读成 <see langword="null"/>。</summary>
    private static object? NullToAbsent(JsonSchemaNode node, string keyword) =>
        node.TryRead(keyword, out var value) ? value : null;

    /// <summary>根感知的诊断路径（上游 <c>diagnosticPath</c>）。</summary>
    private static string DiagnosticPath(string path) => path.Length == 0 ? ImplicitRootLabel : path;

    /// <summary>拼一个对象属性的路径：匿名根下不加前导点（上游 <c>propertyPath</c>）。</summary>
    private static string PropertyPath(string path, string key) => path.Length == 0 ? key : $"{path}.{key}";

    /// <summary>那个通用的"不是无损 JSON"违规。</summary>
    private static string[] LosslessValueViolation(string path) =>
        [$"\"{DiagnosticPath(path)}\" must be a lossless JSON value"];

    /// <summary>判无损，但把异常读成"不是"。</summary>
    /// <remarks>
    /// <b>异常必须收在这里，不能让它穿透校验。</b> 上游对应的是"值上挂了个会抛的 getter"、
    /// "容器是吊销的 Proxy"这类情形：它们的结果是"这个值不能被无损表示"，而不是
    /// "校验器崩了"。本仓的对应物是取值/枚举会抛的自定义容器。
    /// </remarks>
    private static bool SafelyIsLossless(object? value)
    {
        try
        {
            return LosslessJsonValue.Is(value);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>把值渲染成 <c>JSON.stringify</c> 的文本（违规文案用；标量那四个分支走守卫里的同一份渲染器）。</summary>
    /// <remarks>
    /// <para>
    /// <b>为什么不能直接用 <c>ToString</c>。</b> 文案是判据：<c>enum: ['a','b']</c> 在违规里
    /// 必须是 <c>["a","b"]</c>（含引号、无空格），<c>const: 1</c> 必须是 <c>1</c> 而不是 <c>1.0</c>。
    /// 标量交给 <see cref="JsonSchemaGuard.RenderJsonScalar"/>——PTC 的 TS 投影要拼
    /// <c>const</c> / <c>enum</c> 的类型字面量，问的是同一个问题，于是它只有一份实现。
    /// 这里只负责容器：<c>{…}</c> 与 <c>[…]</c> 的拼装与分隔符。
    /// </para>
    /// <para>
    /// <b>显式栈而不是递归</b>：伪造的节点可以把任意深的容器塞进 <c>enum</c>。虽然断言的
    /// schema 里只会有标量，但这条路径不该因为"上游保证过"就留一个栈溢出。
    /// </para>
    /// </remarks>
    private static string RenderJson(object? value)
    {
        var builder = new StringBuilder();
        var tasks = new Stack<(bool Literal, object? Payload)>();
        tasks.Push((false, value));

        while (tasks.Count > 0)
        {
            var (literal, payload) = tasks.Pop();
            if (literal)
            {
                builder.Append((string)payload!);
                continue;
            }

            switch (payload)
            {
                // 四种标量（含 null）走守卫里的**唯一**一份标量渲染器：TS 投影的
                // `const` / `enum` 字面量读的也是它，于是"数字怎么写成文本"只有一种答案。
                case null or bool or string or double or float or decimal
                     or sbyte or byte or short or ushort or int or uint or long or ulong:
                    builder.Append(JsonSchemaGuard.RenderJsonScalar(payload));
                    break;

                case IReadOnlyDictionary<string, object?> map:
                {
                    builder.Append('{');
                    tasks.Push((true, "}"));
                    var entries = map.ToArray();
                    for (var index = entries.Length - 1; index >= 0; index--)
                    {
                        tasks.Push((false, entries[index].Value));
                        tasks.Push((true, ":"));
                        tasks.Push((true, JsText.Quote(entries[index].Key)));
                        if (index > 0)
                        {
                            tasks.Push((true, ","));
                        }
                    }

                    break;
                }

                case IList list:
                {
                    builder.Append('[');
                    tasks.Push((true, "]"));
                    for (var index = list.Count - 1; index >= 0; index--)
                    {
                        tasks.Push((false, list[index]));
                        if (index > 0)
                        {
                            tasks.Push((true, ","));
                        }
                    }

                    break;
                }

                default:
                    // 走到这儿说明是伪造节点里的怪值；`JSON.stringify` 对它返回 undefined，
                    // 也就是"这个位置上什么都不写"——这里退化成 null 字面量。
                    builder.Append("null");
                    break;
            }
        }

        return builder.ToString();
    }
}

/// <summary>一份 schema 是否显式接受 null（那它就是合法值，不是"没给"）。</summary>
/// <remarks>
/// 放在类外是因为它只认原始 schema 树，不参与帧的递归；判据通过 §690 的 write 端到端用例间接覆盖。
/// </remarks>
internal static class NullBranchProbe
{
    /// <param name="raw">属性的 schema 节点。</param>
    /// <returns>接受 null 为真。</returns>
    public static bool AdmitsNull(object? raw)
    {
        if (raw is not IReadOnlyDictionary<string, object?> map)
        {
            return false;
        }

        if (map.TryGetValue("type", out var typeName) && typeName is "null")
        {
            return true;
        }

        foreach (var key in new[] { "oneOf", "anyOf" })
        {
            if (!map.TryGetValue(key, out var alternatives)
                || alternatives is not System.Collections.IEnumerable choices)
            {
                continue;
            }

            foreach (var choice in choices)
            {
                if (choice is IReadOnlyDictionary<string, object?> branch
                    && branch.TryGetValue("type", out var branchType)
                    && branchType is "null")
                {
                    return true;
                }
            }
        }

        return false;
    }
}

/// <summary>一个伪造的 schema 节点里出现了七种类型之外的 <c>type</c>。</summary>
/// <remarks>
/// <para>
/// <b>它是"本仓的 bug"而不是"schema 写错了"。</b> 上游在 <c>validateJsonSchemaValue</c> 的
/// <c>default</c> 分支上挂 <c>assertNever</c>，抛一个**裸** <c>Error</c>：正常路径永远到不了，
/// 到了就是程序员的错。本仓照样抛，只是把它落成一个带 <see cref="HarnessError.Code"/> 的类型
/// ——本仓所有领域异常都带码，路由不许读文案。
/// </para>
/// <para>
/// <b>判据钉的是整句</b>（<c>unreachable variant in JsonSchemaType: "tuple"</c>）：
/// 上游那句是 <c>assertNever</c> 统一渲染的，两个成分（上下文名、值的 JSON 文本）都来自
/// 调用点，抄错任一个都会让"伪造节点被咽掉"看起来像正常拒绝。
/// </para>
/// </remarks>
public sealed class JsonSchemaUnreachableVariantError : HarnessError
{
    /// <summary>构造一条"走不到的分支真的走到了"的失败。</summary>
    /// <param name="typeName">那个认不出的 <c>type</c> 字面量。</param>
    public JsonSchemaUnreachableVariantError(string typeName)
        : base(
            $"unreachable variant in {Context}: {JsText.Quote(typeName)}",
            JsonSchemaErrorCodes.UnreachableVariant)
    {
    }

    /// <summary>上游 <c>assertNever</c> 的第二个实参（出现在消息里）。</summary>
    private const string Context = "JsonSchemaType";
}
