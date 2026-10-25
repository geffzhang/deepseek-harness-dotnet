namespace Dsh.Session;

/// <summary>
/// 「这个值能不能原样进日志」的判据（上游 <c>snapshotJsonValue</c> / <c>isJsonValue</c> 的等价物）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么需要它。</b> 本仓的事件载荷绝大多数是具名 record，结构上已经可序列化；
/// 但有两个**无类型出口**：<c>ToolResultEvent.Meta</c> 与 <c>UnknownSessionEvent.Data</c>
/// （都是 <see cref="object"/>）。上游在 <c>Session.append</c> 用 <c>isJsonValue</c>
/// 对全部事件数据做运行时校验，不可序列化的值**在源头就被拒**；本仓缺这一步，
/// 于是一个 <see cref="object"/> 或 <see cref="DateOnly"/> 能构造出来，直到写日志/回放才炸。
/// </para>
/// <para>
/// <b>为什么不用反射遍历事件。</b> 本仓是 AOT + trim + 警告即错误；反射遍历会给裁剪分析器
/// 制造无法消解的告警，也会把"哪些字段可能有类型"这件事藏进运行时。这里**显式走那两个出口**
/// ——出口是清单里写着的、数量是确定的，比"反射一切"更清楚，也更难悄悄退化。
/// </para>
/// <para>
/// <b>判据的形状。</b> 只接受"JSON 树里能出现的值"：<see langword="null"/>、<see cref="string"/>、
/// <see cref="bool"/>、整数、**有限**的浮点数、<see cref="decimal"/>，以及由它们组成的列表与
/// "字符串键 → 值"的字典。其余一律拒——包括
/// <see cref="DateTime"/>（上游同样拒 <c>Date</c>）、委托、任意类实例、负零与非有限数。
/// </para>
/// <para>
/// <b>格式层的 JSON 树类型认不出来，这是依赖方向导致的。</b> <c>Dsh.Session</c> 不引用
/// <c>Dsh.Session.Format</c>（是后者引用前者），所以这里无法接受 <c>SessionJsonValue</c>。
/// 后果：想在 <c>meta</c> 里携带已解析的 JSON，调用方得用字典/列表/基本值表达；
/// 这条限制登记在 <c>C115</c>，等 <c>meta</c> 有了具名访问器再收。
/// </para>
/// <para>
/// <b>循环要拒而不是截断。</b> 自引用结构序列化时会无限展开，上游直接拒；本仓沿祖先集合判断，
/// 深度上限只是第二道闸（防止极深的合法结构把栈打穿）。
/// </para>
/// </remarks>
internal static class JsonSerializable
{
    /// <summary>允许的最大嵌套深度。</summary>
    /// <remarks>
    /// 这个数不是"审美"：它要足够深（真实载荷很少超过 8 层），又必须存在（否则递归在栈上失控）。
    /// 超过它的合法结构极少，而放它过去会让"深层结构"变成"进程崩溃"。
    /// </remarks>
    private const int MaxDepth = 64;

    /// <summary>拒绝不是 JSON 树的值。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="subject">出错时点名的前缀（事件与序号）。</param>
    /// <param name="field">出错时点名的字段。</param>
    /// <exception cref="InvalidOperationException">值不是 JSON 树的一部分。</exception>
    public static void Validate(object? value, string subject, string field)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(field);

        if (!Copy(value, 0, [], out _))
        {
            throw NotSerializable(value, subject, field);
        }
    }

    /// <summary>校验并<b>复制</b>一棵 JSON 树——上游 <c>snapshotJsonValue</c> 的等价物。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="subject">出错时点名的前缀（事件与序号）。</param>
    /// <param name="field">出错时点名的字段。</param>
    /// <returns>一棵与原树逐值相同、**不与调用方共享任何可变容器**的新树。</returns>
    /// <exception cref="InvalidOperationException">值不是 JSON 树的一部分。</exception>
    /// <remarks>
    /// <para>
    /// <b>为什么"校验"与"复制"必须是同一次遍历。</b> 上游 <c>snapshotJsonValue</c> 返回
    /// <c>undefined</c> 表示"不是 JSON 值"，否则返回拷贝——两个结论来自同一趟递归。
    /// 分成两趟的话，第二趟遍历的已经可能是第一趟之后被别的线程改过的树。
    /// </para>
    /// <para>
    /// <b>容器一律换成 <see cref="Dictionary{TKey,TValue}"/> 与 <see cref="List{T}"/>。</b>
    /// 调用方给的可能是只读包装、可能是 <see cref="System.Collections.Hashtable"/>、
    /// 也可能是它自己还要改的 <see cref="List{T}"/>；进日志的那一份只能是本层新建的。
    /// 键序按遍历顺序保留——它决定写盘的字节序，而字节序是判据。
    /// </para>
    /// <para>
    /// <b>标量原样返回。</b> 它们不可变（<see cref="string"/>、装箱整数、<see cref="bool"/>、
    /// <see cref="decimal"/>、枚举），复制没有意义。
    /// </para>
    /// </remarks>
    public static object? Capture(object? value, string subject, string field)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(field);

        if (Copy(value, 0, [], out var copy))
        {
            return copy;
        }

        throw NotSerializable(value, subject, field);
    }

    private static InvalidOperationException NotSerializable(object? value, string subject, string field) =>
        new($"{subject}: {field} must be JSON-serializable (value of type "
            + $"{value?.GetType().FullName ?? "null"} is not)");

    private static bool Copy(object? value, int depth, HashSet<object> ancestors, out object? copy)
    {
        copy = value;

        if (depth > MaxDepth)
        {
            return false;
        }

        switch (value)
        {
            case null:
            case string:
            case bool:
                return true;
            case sbyte or byte or short or ushort or int or uint or long or ulong:
                return true;
            case float single:
                return float.IsFinite(single) && !IsNegativeZero(single);
            case double number:
                return double.IsFinite(number) && !IsNegativeZero(number);
            case decimal money:
                return true;
            case Enum:
                return true;
            // Date/Time 系一律拒：上游拒 Date，而 C# 这边有四种"看起来像日期"的类型，
            // 放行任何一个都会让"同一个事件在两台机器上写出不同字节"。
            case DateTime or DateTimeOffset or DateOnly or TimeOnly or TimeSpan or Guid:
                return false;
            case Delegate:
                return false;
        }

        var type = value.GetType();

        // 值类型（结构体）除了上面列出的，一律不当成 JSON 值：它们通常意味着"传了个自定义结构"。
        if (type.IsValueType)
        {
            return false;
        }

        if (!type.IsClass)
        {
            return false;
        }

        // 自引用：序列化时会无限展开。
        if (!ancestors.Add(value))
        {
            return false;
        }

        try
        {
            switch (value)
            {
                case System.Collections.IDictionary dictionary:
                {
                    var copied = new Dictionary<string, object?>(dictionary.Count, StringComparer.Ordinal);
                    foreach (System.Collections.DictionaryEntry entry in dictionary)
                    {
                        if (entry.Key is not string key
                            || !Copy(entry.Value, depth + 1, ancestors, out var item))
                        {
                            return false;
                        }

                        copied[key] = item;
                    }

                    copy = copied;
                    return true;
                }

                case System.Collections.IEnumerable sequence:
                {
                    var copied = new List<object?>();
                    foreach (var item in sequence)
                    {
                        if (!Copy(item, depth + 1, ancestors, out var element))
                        {
                            return false;
                        }

                        copied.Add(element);
                    }

                    copy = copied;
                    return true;
                }

                default:
                    // 任意类实例（POCO、匿名对象、集合包装器）都不接受：它们的序列化形状由
                    // 某个第三方决定，而日志要的是"我这一版写什么、那一版就读什么"。
                    return false;
            }
        }
        finally
        {
            _ = ancestors.Remove(value);
        }
    }

    private static bool IsNegativeZero(double value) =>
        value == 0 && double.IsNegative(value);

    private static bool IsNegativeZero(float value) =>
        value == 0 && float.IsNegative(value);
}
