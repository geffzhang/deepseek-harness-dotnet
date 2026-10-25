namespace Dsh.Schema;

using Dsh.Cosmokit;

using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>一次 <c>resolve</c> 的结果。</summary>
/// <param name="Value">校验并规范化后的值。</param>
/// <param name="HasAdapted">是否带回了"应写回父对象"的值。</param>
/// <param name="Adapted">要写回父对象的值（<see cref="HasAdapted"/> 为 <see langword="false"/> 时无意义）。</param>
/// <remarks>
/// <b>为什么要有 <see cref="HasAdapted"/> 这个额外布尔。</b> 上游是 <c>[value, adapted]</c>
/// 这个二元组，用 <c>adapted !== undefined</c> 判断"有没有第二个元素"。
/// C# 里 <see langword="null"/> 是合法值，光看 <see cref="Adapted"/> 分不出"没有"和"有，且为 null"——
/// 而这两者在下游是不同分支（写回 null vs 不写回）。用一个显式标志位才等价。
/// </remarks>
internal readonly record struct ResolveResult(object? Value, bool HasAdapted = false, object? Adapted = null)
{
    /// <summary>只有值，没有要写回的东西。</summary>
    /// <param name="value">值。</param>
    /// <returns>结果。</returns>
    public static ResolveResult Of(object? value) => new(value);
}

/// <summary>校验与规范化（上游 <c>Schema.resolve</c> 及其各类型 resolver）。</summary>
/// <remarks>
/// <para>
/// <b>这个类是整个 <c>Dsh.Schema</c> 的重心</b>，也是唯一"必须逐句对着上游写"的地方：
/// 判据⑤要求同样的非法输入给出同样的 <c>{path,message}</c>，而消息文本就是在这里拼的。
/// 所以下面到处是照抄的措辞，包括上游的语病（<c>expect string to match regexp</c> 少了个 ed）。
/// 不要"顺手改通顺"——改了就再也对不上。
/// </para>
/// <para>
/// <b>配置对象的 C# 表示是固定的：</b>对象用 <c>IDictionary&lt;string, object?&gt;</c>、数组用
/// <c>IList&lt;object?&gt;</c>。这不是随便挑的——上游的 <c>object</c>/<c>dict</c> resolver 会**就地改写**
/// 传入的数据（把规范化后的值写回字段、autofix 时删字段），所以必须要求可变容器。
/// 传别的形状一律按 <c>expected object but got …</c> 处理，与上游对非普通对象的行为一致。
/// </para>
/// </remarks>
internal static class SchemaResolver
{
    /// <summary>校验并规范化。</summary>
    /// <param name="data">输入。</param>
    /// <param name="schema">schema。</param>
    /// <param name="options">选项。</param>
    /// <param name="strict">严格模式：不保留 schema 未声明的字段。</param>
    /// <returns>结果。</returns>
    public static ResolveResult Resolve(object? data, SchemaNode? schema, ValidationOptions options, bool strict = false)
    {
        if (schema is null)
        {
            return ResolveResult.Of(data);
        }

        if (!options.CheckedVolatile)
        {
            ValidateVolatilePlacement(schema, options.Path);
            options = options with { CheckedVolatile = true };
        }

        if (schema.Meta.Volatile)
        {
            // 拿"关掉 volatile 的克隆"去校验，否则同一个节点会在这里无限递归。
            // 校验结果再包成一个稳定引用——这是 volatile 的**校验**语义；
            // 它的**响应式**语义（值变了通知依赖者）属于 C021，本批没做。
            var resolved = Resolve(data, schema.WithoutVolatile(), options, strict);
            return resolved with { Value = VolatileRef.Create(resolved.Value) };
        }

        if (options.Ignore?.Invoke(data, schema) == true)
        {
            return ResolveResult.Of(data);
        }

        if (data is null && schema.Type != SchemaTypes.Lazy)
        {
            if (schema.Meta.Required)
            {
                throw new SchemaValidationException("missing required value", options);
            }

            var current = schema;
            var fallback = schema.Meta.Default;

            // 交集节点自己没有默认值，默认值取第一个成员——所以 `intersect([a.default(...), b])`
            // 在输入为空时表现的是 a 的默认值。这一层循环看着多余，删掉就丢了这个语义。
            while (current.Type == SchemaTypes.Intersect && fallback is null)
            {
                current = current.List![0];
                fallback = current.Meta.Default;
            }

            if (fallback is null)
            {
                return ResolveResult.Of(data);
            }

            data = CosmoValues.Clone(fallback);
        }

        // 未知类型的报错**不受 loose 影响**：上游是先查 resolver 表再进 try，
        // 所以一个拼错的 type 不会因为挂了 loose 就悄悄退回默认值。这个顺序有意义。
        if (!IsKnownType(schema.Type))
        {
            throw new SchemaValidationException($"unsupported type \"{schema.Type}\"", options);
        }

        try
        {
            return schema.Type switch
            {
                SchemaTypes.Any => ResolveResult.Of(data),
                SchemaTypes.Never => throw new SchemaValidationException($"expected nullable but got {JsValue.ToJsString(data)}", options),
                SchemaTypes.Const => ResolveConst(data, schema, options),
                SchemaTypes.String => ResolveString(data, schema, options),
                SchemaTypes.Number => ResolveNumber(data, schema, options),
                SchemaTypes.Boolean => ResolveBoolean(data, options),
                SchemaTypes.Function => ResolveFunction(data, options),
                SchemaTypes.Is => ResolveIs(data, schema, options),
                SchemaTypes.Array => ResolveArray(data, schema, options),
                SchemaTypes.Dict => ResolveDict(data, schema, options, strict),
                SchemaTypes.Tuple => ResolveTuple(data, schema, options, strict),
                SchemaTypes.Object => ResolveObject(data, schema, options, strict),
                SchemaTypes.Union => ResolveUnion(data, schema, options, strict),
                SchemaTypes.Intersect => ResolveIntersect(data, schema, options, strict),
                SchemaTypes.Transform => ResolveTransform(data, schema, options),
                _ => ResolveLazy(data, schema, options, strict),  // IsKnownType 已经排除了其余可能
            };
        }
        catch (Exception) when (schema.Meta.Loose)
        {
            // loose 的语义是"校验炸了就退回默认值"。上游这里 catch 的是**所有**异常，
            // 包括拼错消息这类编程错误——照抄。它的用途是让一个可选的第三方配置块
            // 不至于因为一个字段写错就整份配置加载失败。
            return ResolveResult.Of(schema.Meta.Default);
        }
    }

    /// <summary>volatile 位置检查（上游 <c>validateVolatileSchema</c>）。</summary>
    /// <param name="schema">schema。</param>
    /// <param name="path">当前路径。</param>
    /// <param name="blocked">外层是否已经是 volatile。</param>
    /// <param name="seen">已访问（防递归 schema 死循环）。</param>
    /// <remarks>
    /// <b>规则一句话：volatile 字段必须落在一个"固定的对象路径"上。</b>
    /// 一旦外层是 volatile，或者外层的长度会变（数组/字典），这个字段的位置就不再固定，
    /// 而"稳定引用"的前提是地址不变。所以那条消息说的是
    /// <c>volatile fields require a fixed object path without an enclosing volatile field</c>。
    /// </remarks>
    private static void ValidateVolatilePlacement(
        SchemaNode schema,
        IReadOnlyList<object> path,
        bool blocked = false,
        Dictionary<SchemaNode, HashSet<bool>>? seen = null)
    {
        seen ??= new Dictionary<SchemaNode, HashSet<bool>>(ReferenceEqualityComparer.Instance);
        if (!seen.TryGetValue(schema, out var states))
        {
            states = [];
            seen[schema] = states;
        }

        if (!states.Add(blocked))
        {
            return;
        }

        if (schema.Meta.Volatile && blocked)
        {
            throw new SchemaValidationException(
                "volatile fields require a fixed object path without an enclosing volatile field",
                new ValidationOptions { Path = path });
        }

        var nested = blocked || schema.Meta.Volatile;

        if (schema.Fields is not null)
        {
            foreach (var pair in schema.Fields)
            {
                ValidateVolatilePlacement(pair.Value, [.. path, pair.Key], nested, seen);
            }
        }

        if (schema.SKey is not null)
        {
            // 键的路径段是字面量 "<key>"——上游写的也是这个字符串。
            ValidateVolatilePlacement(schema.SKey, [.. path, "<key>"], true, seen);
        }

        if (schema.Inner is not null && schema.Type != SchemaTypes.Lazy)
        {
            ValidateVolatilePlacement(schema.Inner, [.. path, "*"], true, seen);
        }

        if (schema.List is not null)
        {
            for (var index = 0; index < schema.List.Count; index++)
            {
                // 注意这里是**字符串**形式的序号（上游 `String(index)`），
                // 于是路径格式化成 `$.list.0` 而不是 `$.list[0]`。看着不一致，但它是行为。
                ValidateVolatilePlacement(
                    schema.List[index],
                    [.. path, index.ToString(CultureInfo.InvariantCulture)],
                    true,
                    seen);
            }
        }
    }

    private static bool IsKnownType(string type) => type is
        SchemaTypes.Any or SchemaTypes.Never or SchemaTypes.Const or SchemaTypes.String or
        SchemaTypes.Number or SchemaTypes.Boolean or SchemaTypes.Function or SchemaTypes.Is or
        SchemaTypes.Array or SchemaTypes.Dict or SchemaTypes.Tuple or SchemaTypes.Object or
        SchemaTypes.Union or SchemaTypes.Intersect or SchemaTypes.Transform or SchemaTypes.Lazy;

    private static ResolveResult ResolveConst(object? data, SchemaNode schema, ValidationOptions options)
    {
        if (CosmoValues.DeepEqual(data, schema.Value))
        {
            return ResolveResult.Of(schema.Value);
        }

        throw new SchemaValidationException(
            $"expected {JsValue.ToJsString(schema.Value)} but got {JsValue.ToJsString(data)}",
            options);
    }

    private static ResolveResult ResolveString(object? data, SchemaNode schema, ValidationOptions options)
    {
        if (data is not string text)
        {
            throw new SchemaValidationException($"expected string but got {JsValue.ToJsString(data)}", options);
        }

        if (schema.Meta.Pattern is { } pattern && !pattern.Regex.IsMatch(text))
        {
            // 上游原文就是 "expect"（缺 ed）。照抄。
            throw new SchemaValidationException($"expect string to match regexp {pattern}", options);
        }

        CheckWithinRange(text.Length, schema.Meta, "string length", options);
        return ResolveResult.Of(data);
    }

    private static ResolveResult ResolveNumber(object? data, SchemaNode schema, ValidationOptions options)
    {
        if (!JsValue.IsNumber(data))
        {
            throw new SchemaValidationException($"expected number but got {JsValue.ToJsString(data)}", options);
        }

        var number = JsValue.ToDouble(data!);
        CheckWithinRange(number, schema.Meta, "number", options);

        if (schema.Meta.Step is { } step && step != 0 && !IsMultipleOf(number, schema.Meta.Min ?? 0, step))
        {
            throw new SchemaValidationException(
                $"expected number multiple of {JsValue.FormatNumber(step)} but got {JsValue.ToJsString(data)}",
                options);
        }

        return ResolveResult.Of(data);
    }

    private static ResolveResult ResolveBoolean(object? data, ValidationOptions options) =>
        data is bool
            ? ResolveResult.Of(data)
            : throw new SchemaValidationException($"expected boolean but got {JsValue.ToJsString(data)}", options);

    private static ResolveResult ResolveFunction(object? data, ValidationOptions options) =>
        data is Delegate
            ? ResolveResult.Of(data)
            : throw new SchemaValidationException($"expected function but got {JsValue.ToJsString(data)}", options);

    private static ResolveResult ResolveIs(object? data, SchemaNode schema, ValidationOptions options)
    {
        var name = schema.Constructor?.Name ?? "is";
        if (schema.Constructor is not null && schema.Constructor.IsInstanceOfType(data))
        {
            return ResolveResult.Of(data);
        }

        throw new SchemaValidationException($"expected {name} but got {JsValue.ToJsString(data)}", options);
    }

    private static ResolveResult ResolveArray(object? data, SchemaNode schema, ValidationOptions options)
    {
        if (data is not IList<object?> items)
        {
            throw new SchemaValidationException($"expected array but got {JsValue.ToJsString(data)}", options);
        }

        var inner = schema.Inner!;

        // skipMin 的口径很怪但有用：内层有默认值时**不检查下限**。
        // 这样"空数组"总能先补成默认值，不会因为 min 在补默认值之前就被挡下。
        CheckWithinRange(items.Count, schema.Meta, "array length", options, inner.Meta.Default is not null);

        var result = new List<object?>(items.Count);
        for (var index = 0; index < items.Count; index++)
        {
            result.Add(Property(items, index, inner, options));
        }

        return ResolveResult.Of(result);
    }

    private static ResolveResult ResolveTuple(object? data, SchemaNode schema, ValidationOptions options, bool strict)
    {
        if (data is not IList<object?> items)
        {
            throw new SchemaValidationException($"expected array but got {JsValue.ToJsString(data)}", options);
        }

        var list = schema.List!;
        var result = new List<object?>(items.Count);
        for (var index = 0; index < list.Count; index++)
        {
            result.Add(Property(items, index, list[index], options));
        }

        // 非严格模式保留下标超出 schema 长度的尾巴——元组只约束前缀。
        if (!strict)
        {
            for (var index = list.Count; index < items.Count; index++)
            {
                result.Add(items[index]);
            }
        }

        return ResolveResult.Of(result);
    }

    private static ResolveResult ResolveDict(object? data, SchemaNode schema, ValidationOptions options, bool strict)
    {
        if (!TryAsMap(data, out var map))
        {
            throw new SchemaValidationException($"expected object but got {JsValue.ToJsString(data)}", options);
        }

        var result = new Dictionary<string, object?>(StringComparer.Ordinal);

        // 先快照键：下面会就地改名（删旧键、写新键）。边遍历边改在 .NET 里会抛
        // InvalidOperationException，而上游的 `for (const key in data)` 恰好容忍这个。
        foreach (var key in map.Keys.ToList())
        {
            string resolvedKey;
            try
            {
                var keyResult = Resolve(key, schema.SKey, options);
                resolvedKey = keyResult.Value as string ?? JsValue.ToJsString(keyResult.Value);
            }
            catch (SchemaValidationException)
            {
                // 严格模式下键不合格就整个丢掉；非严格下让异常继续往上走。
                if (strict)
                {
                    continue;
                }

                throw;
            }

            result[resolvedKey] = Property(map, key, schema.Inner!, options);
            map[resolvedKey] = map[key];
            if (!string.Equals(key, resolvedKey, StringComparison.Ordinal))
            {
                map.Remove(key);
            }
        }

        return ResolveResult.Of(result);
    }

    private static ResolveResult ResolveObject(object? data, SchemaNode schema, ValidationOptions options, bool strict)
    {
        if (!TryAsMap(data, out var map))
        {
            throw new SchemaValidationException($"expected object but got {JsValue.ToJsString(data)}", options);
        }

        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var pair in schema.Fields!)
        {
            var value = Property(map, pair.Key, pair.Value, options);

            // 条件的两半都有意义：值是 null 但**键存在**时也要留在结果里（显式的 null 是信息），
            // 值不是 null 时无论键在不在都留（那多半是默认值补出来的字段）。
            if (value is not null || map.ContainsKey(pair.Key))
            {
                result[pair.Key] = value;
            }
        }

        if (!strict)
        {
            Merge(result, map);
        }

        return ResolveResult.Of(result);
    }

    private static ResolveResult ResolveUnion(object? data, SchemaNode schema, ValidationOptions options, bool strict)
    {
        foreach (var inner in schema.List!)
        {
            try
            {
                return Resolve(data, inner, options, strict);
            }
            catch (Exception)
            {
                // 联合的分支失败是**正常路径**：一个 5 分支的联合每次校验要失败 4 次。
                // 所以这里不记日志、不聚合消息——那样只会淹没真正的错误。
            }
        }

        throw new SchemaValidationException(
            $"expected {schema.Describe()} but got {JsValue.ToJson(data)}",
            options);
    }

    private static ResolveResult ResolveIntersect(object? data, SchemaNode schema, ValidationOptions options, bool strict)
    {
        var list = schema.List!;
        if (list.Count == 0)
        {
            return ResolveResult.Of(data);
        }

        object? result = null;
        foreach (var inner in list)
        {
            var value = Resolve(data, inner, options, strict: true).Value;
            if (value is null)
            {
                continue;
            }

            if (result is null)
            {
                result = value;
            }
            else if (!string.Equals(JsTypeOf(result), JsTypeOf(value), StringComparison.Ordinal))
            {
                throw new SchemaValidationException(
                    $"expected {schema.Describe()} but got {JsValue.ToJson(data)}",
                    options);
            }
            else if (JsTypeOf(value) == "object")
            {
                result = MergeInto(result, value);
            }
            else if (!CosmoValues.DeepEqual(result, value))
            {
                throw new SchemaValidationException(
                    $"expected {schema.Describe()} but got {JsValue.ToJson(data)}",
                    options);
            }
        }

        if (!strict && TryAsMap(data, out var map))
        {
            // 上游这里是 `merge(result, data)`；result 为 null 时它会抛 TypeError。
            // 走到这一步说明每个成员都返回了 null，此时"合并原始数据"的意图仍然明确，
            // 于是这里先补一个空对象——这是唯一一处刻意不照抄上游崩溃的地方。
            result = MergeInto(result ?? new Dictionary<string, object?>(StringComparer.Ordinal), map);
        }

        return ResolveResult.Of(result);
    }

    private static ResolveResult ResolveTransform(object? data, SchemaNode schema, ValidationOptions options)
    {
        var inner = Resolve(data, schema.Inner, options, strict: true);
        var callback = schema.Callback!;

        if (schema.Preserve)
        {
            return ResolveResult.Of(callback(inner.Value, options));
        }

        // 默认适配值就是原始数据——上游写的是 `const [result, adapted = data]`。
        var adapted = inner.HasAdapted ? inner.Adapted : data;

        // 回调要算两遍：一遍给调用方、一遍写回父对象。所以回调必须是纯的，
        // 带副作用的变换在这里会被执行两次——上游同样如此。
        return new ResolveResult(
            callback(inner.Value, options),
            HasAdapted: true,
            Adapted: callback(adapted, options));
    }

    private static ResolveResult ResolveLazy(object? data, SchemaNode schema, ValidationOptions options, bool strict)
    {
        if (schema.Inner is null)
        {
            var built = schema.Builder!();
            schema.Memoize(built);
            ValidateVolatilePlacement(built, options.Path, blocked: true);
        }

        return Resolve(data, schema.Inner, options, strict);
    }

    // ── 共享的边角逻辑 ────────────────────────────────────────────────────

    private static object? Property(IDictionary<string, object?> map, string key, SchemaNode schema, ValidationOptions options)
    {
        try
        {
            var result = Resolve(map.TryGetValue(key, out var raw) ? raw : null, schema, options.Enter(key));
            if (result.HasAdapted)
            {
                map[key] = result.Adapted;
            }

            return result.Value;
        }
        catch (Exception) when (options.Autofix)
        {
            // autofix 把"这个字段非法"降级成"这个字段没了，用默认值顶上"。
            // 代价是**错误彻底消失**：配置能加载，但用户写的那个值被悄悄换掉了。
            // 这是上游的既定行为，不是我们加的。
            map.Remove(key);
            return schema.Meta.Volatile ? VolatileRef.Create(schema.Meta.Default) : schema.Meta.Default;
        }
    }

    private static object? Property(IList<object?> items, int index, SchemaNode schema, ValidationOptions options)
    {
        try
        {
            var result = Resolve(index < items.Count ? items[index] : null, schema, options.Enter(index));
            if (result.HasAdapted)
            {
                items[index] = result.Adapted;
            }

            return result.Value;
        }
        catch (Exception) when (options.Autofix)
        {
            // 上游在这里是 `delete data[index]`，JS 里会留下一个**孔洞**（长度不变）。
            // 这里用 RemoveAt（长度减一）。两者都表达"这条没了"，但后续下标会不同；
            // 数组 + autofix 在上游本身就没有测试覆盖，不存在需要对齐的既定行为。
            if (index < items.Count)
            {
                items.RemoveAt(index);
            }

            return schema.Meta.Volatile ? VolatileRef.Create(schema.Meta.Default) : schema.Meta.Default;
        }
    }

    private static void CheckWithinRange(
        double data,
        SchemaMeta meta,
        string description,
        ValidationOptions options,
        bool skipMin = false)
    {
        var max = meta.Max ?? double.PositiveInfinity;
        var min = meta.Min ?? double.NegativeInfinity;

        if (data > max)
        {
            throw new SchemaValidationException(
                $"expected {description} <= {JsValue.FormatNumber(max)} but got {JsValue.ToJsString(data)}",
                options);
        }

        if (data < min && !skipMin)
        {
            throw new SchemaValidationException(
                $"expected {description} >= {JsValue.FormatNumber(min)} but got {JsValue.ToJsString(data)}",
                options);
        }
    }

    /// <summary>是否为步长的整数倍（上游 <c>isMultipleOf</c>，含它的十进制位移技巧）。</summary>
    private static bool IsMultipleOf(double data, double min, double step)
    {
        step = Math.Abs(step);
        var text = JsValue.FormatNumber(step);

        if (!Regex.IsMatch(text, @"^\d+\.\d+$", RegexOptions.CultureInvariant))
        {
            return (data - min) % step == 0;
        }

        // 小数步长不能直接取模：0.1 在二进制里没有精确表示，`0.3 % 0.1` 不等于 0。
        // 上游的做法是按小数位数把两边都乘成整数再取模——照抄，包括它对指数形式的放弃。
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        var digits = text.Length - dot - 1;

        var shiftedData = DecimalShift(data, digits);
        var shiftedMin = DecimalShift(min, digits);
        var shiftedStep = DecimalShift(step, digits);

        return Math.Abs(shiftedData - shiftedMin) % shiftedStep == 0;
    }

    private static double DecimalShift(double data, int digits)
    {
        var text = JsValue.FormatNumber(data);
        var factor = Math.Pow(10, digits);

        if (text.Contains('e', StringComparison.Ordinal))
        {
            return data * factor;
        }

        var dot = text.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0)
        {
            return data * factor;
        }

        var integer = text[..dot];
        var fraction = text[(dot + 1)..];

        if (fraction.Length <= digits)
        {
            return double.Parse(integer + fraction.PadRight(digits, '0'), CultureInfo.InvariantCulture);
        }

        return double.Parse(
            integer + fraction[..digits] + "." + fraction[digits..],
            CultureInfo.InvariantCulture);
    }

    private static void Merge(IDictionary<string, object?> result, IDictionary<string, object?> data)
    {
        foreach (var pair in data)
        {
            if (!result.ContainsKey(pair.Key))
            {
                result[pair.Key] = pair.Value;
            }
        }
    }

    private static IDictionary<string, object?> MergeInto(object result, object value)
    {
        var target = TryAsMap(result, out var existing)
            ? existing
            : new Dictionary<string, object?>(StringComparer.Ordinal);

        if (TryAsMap(value, out var source))
        {
            Merge(target, source);
        }

        return target;
    }

    private static bool TryAsMap(object? data, out IDictionary<string, object?> map)
    {
        switch (data)
        {
            case IDictionary<string, object?> typed:
                map = typed;
                return true;
            case IDictionary loose:
                var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (DictionaryEntry entry in loose)
                {
                    copy[Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty] = entry.Value;
                }

                map = copy;
                return true;
            default:
                map = null!;
                return false;
        }
    }

    private static string JsTypeOf(object? value) => value switch
    {
        null => "null",
        bool => "boolean",
        string => "string",
        _ when JsValue.IsNumber(value) => "number",
        _ => "object",
    };
}
