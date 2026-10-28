namespace Dsh.Boot.AppBoot;

using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>
/// 一个 JSON Schema 2020-12 的**子集**求值器（上游那片用 <c>ajv</c> 的地方的替身）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么必须自己写一份。</b> 上游 <c>projector.ts</c> 里有一句
/// <c>validator.validate(core, fallback.value)</c>：拿**刚刚生成的** schema 去校验字面默认值，
/// 结果是 <c>acceptsMissing</c> 的依据（"这个字段不写时能不能过"）。本仓零第三方依赖
/// （只有 `ZstdSharp.Port`），所以求值器自带。测试那一侧也靠它——上游 spec 的
/// <c>accepts()</c> 就是把投影结果交给 ajv 编译后喂输入。
/// </para>
/// <para>
/// <b>覆盖哪些关键字由"上游会写出哪些"决定，不是"JSON Schema 有多少"。</b>
/// 从 <c>projector.ts</c> 与 <c>document.ts</c> 里出现过的关键字往回推：
/// <c>$ref</c> / <c>$defs</c> / <c>allOf</c> / <c>anyOf</c> / <c>not</c> / <c>if</c> / <c>then</c> /
/// <c>else</c> / <c>type</c> / <c>const</c> / <c>enum</c> / <c>properties</c> / <c>required</c> /
/// <c>additionalProperties</c> / <c>patternProperties</c> / <c>propertyNames</c> /
/// <c>items</c> / <c>prefixItems</c> / <c>minItems</c> / <c>maxItems</c> /
/// <c>minLength</c> / <c>maxLength</c> / <c>pattern</c> / <c>minimum</c> / <c>maximum</c> /
/// <c>multipleOf</c>。**多一个都不做**——多做的每一条都没有判据。
/// </para>
/// <para>
/// <b>⚠️ 这一层不当自己的裁决者。</b> 投影器的"哪个输入能过"由原生
/// <see cref="Dsh.Schema.SchemaNode"/> 说了算（上游 spec 也是这么对的：先
/// <c>expect(() =&gt; Schema.resolve(value, native, {})).toThrow()</c>，再
/// <c>expect(accepts(result, value))</c>）。本求值器只是那座桥；**两边不一致就是真 bug**
/// ——投影错了，或者求值器错了。
/// </para>
/// </remarks>
public static class JsonSchemaMatch
{
    /// <summary>递归上限：<c>$ref</c> 成环时不至于把栈打穿。</summary>
    private const int MaxDepth = 128;

    /// <summary>校验一个值。</summary>
    /// <param name="root">schema 文档本身（可能带 <c>$defs</c>，<c>$ref</c> 在它里面解析）。</param>
    /// <param name="value">输入值。</param>
    /// <returns>通过返回 <see langword="true"/>。</returns>
    public static bool Matches(object? root, object? value) => Evaluate(root, value, root, 0);

    private static bool Evaluate(object? schema, object? value, object? root, int depth)
    {
        if (depth > MaxDepth)
        {
            return false;
        }

        switch (schema)
        {
            case null:
                // 空 schema 接受一切（`{}` 的等价物）。投影器不会写出 null，但求值器得总。
                return true;

            case bool flag:
                // JSON Schema 允许 `true` / `false` 当 schema；`items: false` 是常用写法。
                return flag;

            case JsonMap map:
                return EvaluateObject(map, value, root, depth);

            default:
                return true;
        }
    }

    private static bool EvaluateObject(JsonMap schema, object? value, object? root, int depth)
    {
        if (schema.TryGet("$ref", out var reference))
        {
            if (reference is not string pointer || !TryResolve(root, pointer, out var target))
            {
                return false;
            }

            // 2020-12 里 `$ref` 与同级关键字**一起**求值（draft-07 才是二选一）。
            if (!Evaluate(target, value, root, depth + 1))
            {
                return false;
            }
        }

        if (schema.TryGet("allOf", out var allOf))
        {
            foreach (var branch in AsArray(allOf))
            {
                if (!Evaluate(branch, value, root, depth + 1))
                {
                    return false;
                }
            }
        }

        if (schema.TryGet("anyOf", out var anyOf))
        {
            var matched = false;
            foreach (var branch in AsArray(anyOf))
            {
                if (Evaluate(branch, value, root, depth + 1))
                {
                    matched = true;
                    break;
                }
            }

            if (!matched)
            {
                return false;
            }
        }

        if (schema.TryGet("not", out var negated) && Evaluate(negated, value, root, depth + 1))
        {
            return false;
        }

        if (schema.TryGet("if", out var condition))
        {
            var branch = Evaluate(condition, value, root, depth + 1);
            if (branch && schema.TryGet("then", out var then) && !Evaluate(then, value, root, depth + 1))
            {
                return false;
            }

            if (!branch && schema.TryGet("else", out var otherwise) && !Evaluate(otherwise, value, root, depth + 1))
            {
                return false;
            }
        }

        if (schema.TryGet("type", out var type) && !MatchesType(type, value))
        {
            return false;
        }

        if (schema.TryGet("const", out var constant) && !JsonEquals(constant, value))
        {
            return false;
        }

        if (schema.TryGet("enum", out var choices))
        {
            var matched = false;
            foreach (var choice in AsArray(choices))
            {
                if (JsonEquals(choice, value))
                {
                    matched = true;
                    break;
                }
            }

            if (!matched)
            {
                return false;
            }
        }

        return EvaluateNumber(schema, value)
            && EvaluateString(schema, value)
            && EvaluateArray(schema, value, root, depth)
            && EvaluateMembers(schema, value, root, depth);
    }

    private static bool EvaluateNumber(JsonMap schema, object? value)
    {
        var numeric = schema.TryGet("minimum", out _) || schema.TryGet("maximum", out _)
            || schema.TryGet("multipleOf", out _);
        if (!numeric)
        {
            return true;
        }

        if (AsNumber(value) is not { } number)
        {
            // 数值关键字只在实例是数字时才约束它（JSON Schema 的规矩，不是"类型不符就拒"）。
            return true;
        }

        if (schema.TryGet("minimum", out var minimum) && AsNumber(minimum) is { } lower && number < lower)
        {
            return false;
        }

        if (schema.TryGet("maximum", out var maximum) && AsNumber(maximum) is { } upper && number > upper)
        {
            return false;
        }

        if (schema.TryGet("multipleOf", out var multipleOf) && AsNumber(multipleOf) is { } step && step > 0)
        {
            var quotient = number / step;

            // 与 ajv 同口径：除法结果是整数即通过（浮点的比较留一点余量）。
            if (Math.Abs(quotient - Math.Round(quotient)) > 1e-9)
            {
                return false;
            }
        }

        return true;
    }

    private static bool EvaluateString(JsonMap schema, object? value)
    {
        var textual = schema.TryGet("minLength", out _) || schema.TryGet("maxLength", out _)
            || schema.TryGet("pattern", out _);
        if (!textual)
        {
            return true;
        }

        if (value is not string text)
        {
            return true;
        }

        // ⚠️ JSON Schema 的 minLength / maxLength 数的是**码点**，不是 UTF-16 码元。
        if (schema.TryGet("minLength", out var minimum) && AsNumber(minimum) is { } lower
            && CountCodePoints(text) < lower)
        {
            return false;
        }

        if (schema.TryGet("maxLength", out var maximum) && AsNumber(maximum) is { } upper
            && CountCodePoints(text) > upper)
        {
            return false;
        }

        if (schema.TryGet("pattern", out var pattern) && pattern is string source)
        {
            // `pattern` 是**非锚定**的（找得到就算通过），与 `Regex.IsMatch` 同义。
            // ⚠️ 正则方言是 ECMA-262（带 `u`），这里用 .NET 的引擎近似——
            // 只有投影器原样搬过来的那几条 source 会走到这里，方言差异登记在 `C224`。
            try
            {
                if (!Regex.IsMatch(text, source, RegexOptions.None, TimeSpan.FromSeconds(2)))
                {
                    return false;
                }
            }
            catch (ArgumentException)
            {
                // 引擎不认这条 source：投影器本该判过可移植性，走到这里说明两边不一致 ⇒ 拒绝。
                return false;
            }
        }

        return true;
    }

    private static bool EvaluateArray(JsonMap schema, object? value, object? root, int depth)
    {
        if (!TryAsArray(value, out var items))
        {
            // 数组关键字不约束非数组实例。`items: false` 也不会在这里拒掉一个对象。
            return true;
        }

        var prefix = schema.TryGet("prefixItems", out var prefixItems) ? AsArray(prefixItems).ToList() : [];
        for (var index = 0; index < prefix.Count && index < items.Count; index++)
        {
            if (!Evaluate(prefix[index], items[index], root, depth + 1))
            {
                return false;
            }
        }

        if (schema.TryGet("items", out var itemsSchema))
        {
            for (var index = prefix.Count; index < items.Count; index++)
            {
                if (!Evaluate(itemsSchema, items[index], root, depth + 1))
                {
                    return false;
                }
            }
        }

        if (schema.TryGet("minItems", out var minimum) && AsNumber(minimum) is { } lower && items.Count < lower)
        {
            return false;
        }

        if (schema.TryGet("maxItems", out var maximum) && AsNumber(maximum) is { } upper && items.Count > upper)
        {
            return false;
        }

        return true;
    }

    private static bool EvaluateMembers(JsonMap schema, object? value, object? root, int depth)
    {
        var objectKeywords = schema.TryGet("properties", out _) || schema.TryGet("required", out _)
            || schema.TryGet("additionalProperties", out _) || schema.TryGet("patternProperties", out _)
            || schema.TryGet("propertyNames", out _);
        if (!objectKeywords)
        {
            return true;
        }

        if (!TryAsObject(value, out var members))
        {
            return true;
        }

        var declared = schema.TryGet("properties", out var properties) ? properties as JsonMap : null;
        var patterns = schema.TryGet("patternProperties", out var patternProperties)
            ? patternProperties as JsonMap
            : null;

        if (declared is not null)
        {
            foreach (var (name, child) in declared)
            {
                if (TryLookup(members, name, out var member) && !Evaluate(child, member, root, depth + 1))
                {
                    return false;
                }
            }
        }

        if (schema.TryGet("required", out var required))
        {
            foreach (var name in AsArray(required))
            {
                if (name is string key && !Contains(members, key))
                {
                    return false;
                }
            }
        }

        var covered = new HashSet<string>(StringComparer.Ordinal);
        if (patterns is not null)
        {
            foreach (var (pattern, child) in patterns)
            {
                foreach (var (name, member) in members)
                {
                    if (!Regex.IsMatch(name, pattern, RegexOptions.None, TimeSpan.FromSeconds(2)))
                    {
                        continue;
                    }

                    covered.Add(name);
                    if (!Evaluate(child, member, root, depth + 1))
                    {
                        return false;
                    }
                }
            }
        }

        if (schema.TryGet("additionalProperties", out var additional))
        {
            foreach (var (name, member) in members)
            {
                if (declared is not null && declared.ContainsKey(name))
                {
                    continue;
                }

                if (covered.Contains(name))
                {
                    continue;
                }

                if (!Evaluate(additional, member, root, depth + 1))
                {
                    return false;
                }
            }
        }

        if (schema.TryGet("propertyNames", out var names))
        {
            foreach (var (name, _) in members)
            {
                if (!Evaluate(names, name, root, depth + 1))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool MatchesType(object? type, object? value)
    {
        if (type is string single)
        {
            return MatchesSingleType(single, value);
        }

        foreach (var candidate in AsArray(type))
        {
            if (candidate is string name && MatchesSingleType(name, value))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesSingleType(string type, object? value) => type switch
    {
        "null" => value is null,
        "boolean" => value is bool,
        "string" => value is string,
        "number" => AsNumber(value) is not null,
        "integer" => AsNumber(value) is { } number && Math.Abs(number - Math.Round(number)) < double.Epsilon,
        "object" => TryAsObject(value, out _),
        "array" => TryAsArray(value, out _),
        _ => false,
    };

    /// <summary>按 JSON Pointer（只支持 <c>#/a/b</c> 与 <c>#</c>）在文档里找一个子 schema。</summary>
    private static bool TryResolve(object? root, string pointer, out object? target)
    {
        target = root;
        if (pointer.Length == 0 || pointer[0] != '#')
        {
            return false;
        }

        var path = pointer[1..];
        if (path.Length == 0)
        {
            return true;
        }

        if (path[0] != '/')
        {
            return false;
        }

        foreach (var segment in path[1..].Split('/'))
        {
            var name = segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            switch (target)
            {
                case JsonMap map when map.TryGet(name, out var child):
                    target = child;
                    break;
                case IList list when int.TryParse(name, CultureInfo.InvariantCulture, out var index)
                    && index >= 0 && index < list.Count:
                    target = list[index];
                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    /// <summary>JSON 值相等（对象按键集合与值递归，数组按位递归，数字按数值）。</summary>
    private static bool JsonEquals(object? left, object? right)
    {
        if (AsNumber(left) is { } leftNumber && AsNumber(right) is { } rightNumber)
        {
            return leftNumber.Equals(rightNumber);
        }

        if (TryAsObject(left, out var leftMembers) && TryAsObject(right, out var rightMembers))
        {
            if (leftMembers.Count() != rightMembers.Count())
            {
                return false;
            }

            foreach (var (name, member) in leftMembers)
            {
                if (!TryLookup(rightMembers, name, out var other) || !JsonEquals(member, other))
                {
                    return false;
                }
            }

            return true;
        }

        if (TryAsArray(left, out var leftItems) && TryAsArray(right, out var rightItems))
        {
            if (leftItems.Count != rightItems.Count)
            {
                return false;
            }

            for (var index = 0; index < leftItems.Count; index++)
            {
                if (!JsonEquals(leftItems[index], rightItems[index]))
                {
                    return false;
                }
            }

            return true;
        }

        return left switch
        {
            null => right is null,
            bool flag => right is bool other && flag == other,
            string text => right is string other && string.Equals(text, other, StringComparison.Ordinal),
            _ => false,
        };
    }

    private static int CountCodePoints(string text)
    {
        var count = 0;
        foreach (var _ in text.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    private static double? AsNumber(object? value) => value switch
    {
        double number => number,
        float number => number,
        decimal number => (double)number,
        int number => number,
        long number => number,
        short number => number,
        byte number => number,
        sbyte number => number,
        uint number => number,
        ulong number => number,
        ushort number => number,
        _ => null,
    };

    private static bool TryAsObject(object? value, out IEnumerable<KeyValuePair<string, object?>> members)
    {
        switch (value)
        {
            case JsonMap map:
                members = map;
                return true;
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                members = pairs;
                return true;
            default:
                members = [];
                return false;
        }
    }

    private static bool TryLookup(IEnumerable<KeyValuePair<string, object?>> members, string name, out object? value)
    {
        foreach (var (key, item) in members)
        {
            if (string.Equals(key, name, StringComparison.Ordinal))
            {
                value = item;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool Contains(IEnumerable<KeyValuePair<string, object?>> members, string name) =>
        TryLookup(members, name, out _);

    private static IReadOnlyList<object?> AsArray(object? value) =>
        TryAsArray(value, out var items) ? items : [];

    private static bool TryAsArray(object? value, out IReadOnlyList<object?> items)
    {
        switch (value)
        {
            case null:
            case string:
            // ⚠️ 对象要排在 `IEnumerable` 之前：`JsonMap` 自己实现了
            // `IEnumerable<KeyValuePair<…>>`，落到最后那个分支就会被当成数组，
            // 于是 `type: "array"` 认下了一个 JSON 对象。（`Dictionary` 同理。）
            case IEnumerable<KeyValuePair<string, object?>>:
                items = [];
                return false;
            case IReadOnlyList<object?> readOnly:
                items = readOnly;
                return true;
            case IList<object?> list:
                items = list.ToList();
                return true;
            case IEnumerable sequence:
                {
                    var collected = new List<object?>();
                    foreach (var item in sequence)
                    {
                        collected.Add(item);
                    }

                    items = collected;
                    return true;
                }

            default:
                items = [];
                return false;
        }
    }
}
