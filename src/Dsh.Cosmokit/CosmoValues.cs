namespace Dsh.Cosmokit;

using System.Collections;
using System.Globalization;

/// <summary>值语义工具（cosmokit 的 <c>clone</c> / <c>deepEqual</c> / <c>valueMap</c> / 空值判定）。</summary>
/// <remarks>
/// <para>
/// <b>这里的每个成员都有明确消费者，没有一个是"顺便带上"的。</b>
/// <c>DeepEqual</c> 被 schemastery 的 <c>const</c> 与 loader 的配置差异比对着用；
/// <c>Clone</c> 只用于"别把默认值交给调用方"；<c>ValueMap</c> 在 loader 的配置插值里用。
/// </para>
/// <para>
/// <b>上游 <c>deepEqual</c> 的第三个参数 <c>strict</c> 保留了，但它在本仓只剩一个作用。</b>
/// 上游用它区分"键集不同"与"某个键是 undefined"，并要求对象原型一致。后者在 C# 里不存在
/// （配置容器只有字典与列表），前者收敛成：<b>strict 下键的数量必须相等</b>。
/// 这个差别不是学术性的——loader 判"配置有没有变"用的就是 strict，
/// 少了它，"删掉一个值为 null 的字段"这种改动会被当成没变，重载就不会发生。
/// </para>
/// <para>
/// <b>稳定引用永远视为相等。</b> 这是本类里唯一一条与"内容"无关的判定，
/// 理由是它必须与内容无关：volatile 字段的重载走 <see cref="VolatileRef.Update"/>
/// 这条独立通道，不参与"配置变了没有"的判断。详见 <c>DeepEqual</c> 内的注释。
/// </para>
/// </remarks>
public static class CosmoValues
{
    /// <summary>是否为"空值"。</summary>
    /// <param name="value">值。</param>
    /// <returns>是否为 <see langword="null"/>。</returns>
    /// <remarks>
    /// 上游是 <c>value === null || value === undefined</c>，两者都收敛到 C# 的 <see langword="null"/>（C004）。
    /// 单独留一个方法而不是到处写 <c>is null</c>：配置代码里"空"是一个**语义判断**，
    /// 将来若真的要区分"缺失"与"显式 null"，只改这一处。
    /// </remarks>
    public static bool IsNullable(object? value) => value is null;

    /// <summary>是否非空。</summary>
    /// <param name="value">值。</param>
    /// <returns>是否不是 <see langword="null"/>。</returns>
    public static bool IsNonNullable(object? value) => value is not null;

    /// <summary>是否为"普通对象"（非数组的对象）。</summary>
    /// <param name="value">值。</param>
    /// <returns>是否是字典。</returns>
    public static bool IsPlainObject(object? value) => value is IDictionary;

    /// <summary>深比较（非 strict 口径）。</summary>
    /// <param name="left">左值。</param>
    /// <param name="right">右值。</param>
    /// <param name="strict">是否要求键集完全相同。</param>
    /// <returns>是否等价。</returns>
    /// <remarks>
    /// <para>
    /// <b>比的是<em>键并集</em>，不是键交集。</b> 上游写的是
    /// <c>Object.keys({ ...a, ...b }).every(key =&gt; compare(a[key], b[key]))</c>——
    /// 所以非 strict 下 <c>{a: null}</c> 与 <c>{a: null, b: null}</c> <b>相等</b>
    /// （缺的那个键取出来是 <c>undefined</c>，与 <c>null</c> 等价），
    /// 而 <c>{a: 1}</c> 与 <c>{a: 1, b: 2}</c> 不等（<c>undefined</c> 与 2 不等）。
    /// 用"键数不等就返回 false"去近似会漏掉前一种情形。
    /// </para>
    /// <para>
    /// 刻意没做的一条：JS 的 <c>NaN !== NaN</c>，所以上游的常量比较遇到 NaN 永远失败。
    /// C# 的 <c>double.NaN.Equals(double.NaN)</c> 为真。NaN 不是合法 JSON，配置里到不了这里。
    /// </para>
    /// </remarks>
    public static bool DeepEqual(object? left, object? right, bool strict = false) =>
        DeepEqual(left, right, strict, new HashSet<object>(ReferenceEqualityComparer.Instance));

    private static bool DeepEqual(object? left, object? right, bool strict, HashSet<object> ancestors)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        // **两个稳定引用恒等，不看内容。** 这条不是优化，是正确性：
        // volatile 字段有自己的换值通道（VolatileRef.Update），不参与"配置有没有变"的判断。
        // 少了这条，重载时重新解析出来的引用是**新对象**，内容比较必然不等 → 判定配置变了
        // → 再重载一次 → 再造一个新引用，循环停不下来。
        if (VolatileRef.Is(left) || VolatileRef.Is(right))
        {
            return VolatileRef.Is(left) && VolatileRef.Is(right);
        }

        if (left is null || right is null)
        {
            return false;
        }

        if (IsNumber(left) && IsNumber(right))
        {
            return ToDouble(left) == ToDouble(right);
        }

        if (left is string leftText)
        {
            return right is string rightText && string.Equals(leftText, rightText, StringComparison.Ordinal);
        }

        if (left is bool leftFlag)
        {
            return right is bool rightFlag && leftFlag == rightFlag;
        }

        // 形状必须两边都像：字典对列表是"不等"，不是"退回去逐项比"。
        // 少了这两处显式判定，字典会因为也实现了 IEnumerable 而掉进序列分支，
        // 于是 {a: 1} 与 [1] 的结果取决于 Dictionary<,> 的枚举器长什么样——那是巧合，不是语义。
        if (left is IDictionary leftMap)
        {
            if (right is not IDictionary rightMap)
            {
                return false;
            }

            // strict 下键集必须一样大。上游靠"缺键取到 undefined，而 undefined ≠ null"达成同一结论，
            // 本仓没有 undefined 这个值，改用键数——**结论相同，手段不同**。
            // 将来若引入"缺失"与"显式 null"的区分，这里要换回真正的缺失语义，否则 strict 会偏松。
            if (strict && leftMap.Count != rightMap.Count)
            {
                return false;
            }

            if (!ancestors.Add(leftMap))
            {
                return false;
            }

            try
            {
                foreach (var key in UnionKeys(leftMap, rightMap))
                {
                    // 缺键当 null 读：这正是上游 `a[key]` 对不存在的键取到 undefined 的等价物。
                    var leftValue = leftMap.Contains(key) ? leftMap[key] : null;
                    var rightValue = rightMap.Contains(key) ? rightMap[key] : null;

                    if (!DeepEqual(leftValue, rightValue, strict, ancestors))
                    {
                        return false;
                    }
                }

                return true;
            }
            finally
            {
                ancestors.Remove(leftMap);
            }
        }

        if (left is IEnumerable leftSequence and not string)
        {
            if (right is string || right is not IEnumerable)
            {
                return false;
            }

            var rightSequence = (IEnumerable)right;

            if (!ancestors.Add(leftSequence))
            {
                return false;
            }

            try
            {
                var leftItems = leftSequence.Cast<object?>().ToList();
                var rightItems = rightSequence.Cast<object?>().ToList();
                if (leftItems.Count != rightItems.Count)
                {
                    return false;
                }

                for (var index = 0; index < leftItems.Count; index++)
                {
                    if (!DeepEqual(leftItems[index], rightItems[index], strict, ancestors))
                    {
                        return false;
                    }
                }

                return true;
            }
            finally
            {
                ancestors.Remove(leftSequence);
            }
        }

        return left.Equals(right);
    }

    /// <summary>深拷贝。</summary>
    /// <param name="value">值。</param>
    /// <returns>拷贝。</returns>
    /// <remarks>
    /// <b>只复制配置里可能出现的形状</b>（字典、列表、标量）。上游还会复制 <c>Date</c> / <c>RegExp</c> /
    /// <c>ArrayBuffer</c>，本仓的配置值里没有这三种，为它们写分支就是写没人走的代码。
    /// </remarks>
    public static object? Clone(object? value) => value switch
    {
        null => null,
        string or bool or int or long or double or float or decimal => value,
        IDictionary map => CloneMap(map),
        IEnumerable sequence => sequence.Cast<object?>().Select(Clone).ToList(),
        _ => value,
    };

    /// <summary>按值映射一个字典，保留键与顺序。</summary>
    /// <param name="source">源字典。</param>
    /// <param name="transform">变换（值、键）。</param>
    /// <returns>新字典。</returns>
    public static Dictionary<string, object?> ValueMap(
        IEnumerable<KeyValuePair<string, object?>> source,
        Func<object?, string, object?> transform)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(transform);

        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var pair in source)
        {
            result[pair.Key] = transform(pair.Value, pair.Key);
        }

        return result;
    }

    private static IEnumerable<string> UnionKeys(IDictionary left, IDictionary right)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<string>();

        foreach (var map in new[] { left, right })
        {
            foreach (DictionaryEntry entry in map)
            {
                var key = Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty;
                if (keys.Add(key))
                {
                    ordered.Add(key);
                }
            }
        }

        return ordered;
    }

    private static Dictionary<string, object?> CloneMap(IDictionary map)
    {
        var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in map)
        {
            copy[Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty] = Clone(entry.Value);
        }

        return copy;
    }

    private static bool IsNumber(object value) =>
        value is double or float or decimal or int or long or short or byte or sbyte or uint or ulong or ushort;

    private static double ToDouble(object value) => value switch
    {
        double number => number,
        float number => number,
        decimal number => (double)number,
        _ => Convert.ToDouble(value, CultureInfo.InvariantCulture),
    };
}
