namespace Dsh.Cosmokit;

using System.Collections;
using System.Collections.ObjectModel;
using System.Globalization;

/// <summary>稳定引用的构造或使用错误（上游抛的是 <c>TypeError</c>）。</summary>
/// <remarks>
/// 三条消息都是契约，判据式对照会看它们：
/// <c>volatile config cannot contain functions</c> /
/// <c>volatile config cannot contain cycles</c> /
/// <c>volatile config objects must be plain objects or arrays</c>。
/// 它们的共同点是：<b>在配置加载时就把"这个值不能稳定引用"说清楚</b>，
/// 而不是等到运行期读到一份被外部改掉的数据才发现。
/// </remarks>
public sealed class VolatileException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="message">消息。</param>
    public VolatileException(string message)
        : base(message)
    {
    }
}

/// <summary>一条稳定引用及其在配置里的位置。</summary>
/// <param name="Path">对象键路径（数组下标是字符串形式，与上游 <c>Object.entries</c> 一致）。</param>
/// <param name="Reference">引用。</param>
public sealed record VolatileEntry(IReadOnlyList<string> Path, VolatileRef Reference);

/// <summary>一个稳定引用（上游 <c>Volatile&lt;T&gt;</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它不是响应式系统。</b> 这一点值得写清楚，因为它名字听起来像：
/// 没有观察者、没有订阅、没有"值变了自动重跑"。它只做两件事——
/// ① 把配置值**深拷贝并冻结**成一份快照；② 允许所有者（loader）用
/// <see cref="Update"/> 把快照整体换掉。插件拿着引用，需要新值时再调 <see cref="Get"/>。
/// </para>
/// <para>
/// <b>为什么这份拷贝必须是冻结的。</b> 配置热重载时，如果插件能把引用的内容就地改掉，
/// 那"重载后的配置"就永远和磁盘上的不一致了，而且找不到是谁改的。
/// 冻结点在创建那一刻，代价是每次重载都要整份复制——配置很小，这个代价是对的。
/// </para>
/// <para>
/// <b>类型名从 <c>Volatile</c> 改成 <c>VolatileRef</c> 是刻意的。</b>
/// <c>System.Threading</c> 里已经有一个 <c>Volatile</c> 类，同名会让每个<b>同时用到两者的文件</b>
/// 都要写全限定名；而"引用"正是这个类型唯一的作用，不妨直接写进名字。
/// </para>
/// </remarks>
public sealed class VolatileRef
{
    private object? _current;

    private VolatileRef(object? snapshot) => _current = snapshot;

    /// <summary>用一份值创建一个稳定引用（值会被深拷贝并冻结）。</summary>
    /// <param name="value">校验后的配置值。</param>
    /// <returns>引用。</returns>
    /// <exception cref="VolatileException">值里含委托、环，或非字典/列表的对象。</exception>
    public static VolatileRef Create(object? value) =>
        new(Snapshot(value, new HashSet<object>(ReferenceEqualityComparer.Instance)));

    /// <summary>当前快照。</summary>
    /// <returns>冻结的值。</returns>
    public object? Get() => _current;

    /// <summary>判断一个值是不是稳定引用。</summary>
    /// <param name="value">值。</param>
    /// <returns>是否为引用。</returns>
    public static bool Is(object? value) => value is VolatileRef;

    /// <summary>把目标引用的快照换成来源引用的快照。</summary>
    /// <param name="target">所有者持有的引用。</param>
    /// <param name="source">新解析出来的引用。</param>
    /// <remarks>
    /// <b>换的是快照，不是引用本身。</b> 插件可能已经把引用存进了自己的字段，
    /// 所以重载时必须让<b>原来那个引用</b>看到新值——新建一个引用再传下去，
    /// 老引用就永远停在旧配置上。这就是"稳定引用"里"稳定"两个字的全部含义。
    /// </remarks>
    public static void Update(VolatileRef target, VolatileRef source)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        target._current = source._current;
    }

    /// <summary>收集一个配置值里的所有稳定引用及其路径。</summary>
    /// <param name="value">解析后的配置。</param>
    /// <returns>引用与路径（顺序与对象键序一致）。</returns>
    /// <remarks>
    /// <b>不进入引用内部，也不进入不认识的对象。</b> 前者是因为引用自己的快照不需要再被收集
    /// （它就是终点），后者是因为"不知道它是什么，就不要猜它的字段"。
    /// 环按路径去重，所以同一个对象出现在两条路径上会被收集两次——这与上游一致，
    /// 因为那两条路径确实是两个不同的配置位置。
    /// </remarks>
    public static IReadOnlyList<VolatileEntry> Entries(object? value)
    {
        var ancestors = new HashSet<object>(ReferenceEqualityComparer.Instance);
        return Visit(value, [], ancestors);
    }

    private static List<VolatileEntry> Visit(object? value, List<string> path, HashSet<object> ancestors)
    {
        if (value is VolatileRef reference)
        {
            return [new VolatileEntry(path.ToArray(), reference)];
        }

        if (value is null || value is string || value is bool || IsNumber(value))
        {
            return [];
        }

        if (!IsContainer(value) || !ancestors.Add(value))
        {
            return [];
        }

        try
        {
            var result = new List<VolatileEntry>();
            foreach (var (key, child) in Enumerate(value))
            {
                result.AddRange(Visit(child, [.. path, key], ancestors));
            }

            return result;
        }
        finally
        {
            ancestors.Remove(value);
        }
    }

    private static IEnumerable<(string Key, object? Value)> Enumerate(object value)
    {
        if (value is IDictionary map)
        {
            foreach (DictionaryEntry entry in map)
            {
                yield return (Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty, entry.Value);
            }

            yield break;
        }

        var index = 0;
        foreach (var item in (IEnumerable)value)
        {
            // 数组下标是**字符串**路径段，因为上游走的是 Object.entries（键永远是字符串）。
            yield return (index.ToString(CultureInfo.InvariantCulture), item);
            index++;
        }
    }

    private static object? Snapshot(object? value, HashSet<object> ancestors)
    {
        // 顺序照上游：先判函数，再判标量，再判环，最后判形状。
        // 顺序变了会改变报错内容——一个有环的委托列表应当报"不能含函数"而不是"不能含环"。
        if (value is Delegate)
        {
            throw new VolatileException("volatile config cannot contain functions");
        }

        if (value is null || value is string || value is bool || IsNumber(value))
        {
            return value;
        }

        if (!ancestors.Add(value))
        {
            throw new VolatileException("volatile config cannot contain cycles");
        }

        try
        {
            if (value is IDictionary map)
            {
                var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (DictionaryEntry entry in map)
                {
                    copy[Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty] =
                        Snapshot(entry.Value, ancestors);
                }

                // 只读包装：读取接口不变，写入抛 NotSupportedException——
                // 这正是 JS 里 Object.freeze 之后在严格模式下赋值会抛的效果。
                return new ReadOnlyDictionary<string, object?>(copy);
            }

            if (value is IEnumerable sequence and not string)
            {
                var copy = new List<object?>();
                foreach (var item in sequence)
                {
                    copy.Add(Snapshot(item, ancestors));
                }

                return new ReadOnlyCollection<object?>(copy);
            }

            throw new VolatileException("volatile config objects must be plain objects or arrays");
        }
        finally
        {
            ancestors.Remove(value);
        }
    }

    private static bool IsContainer(object value) => value is IDictionary or IEnumerable and not string;

    private static bool IsNumber(object value) =>
        value is double or float or decimal or int or long or short or byte or sbyte or uint or ulong or ushort;
}
