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
/// <b>循环要拒而不是截断。</b> 自引用结构序列化时会无限展开，上游直接拒；本仓沿祖先集合判断。
/// </para>
/// <para>
/// <b>深度<b>不是</b>判据的一部分（§224）。</b> 上游 <c>walkJsonValue</c> 用显式任务栈走，
/// 深度的代价是堆上的任务数，不是调用栈的帧数，所以它根本没有上限。这里此前是递归 ＋
/// <c>MaxDepth = 64</c>，理由是"防止极深的合法结构把栈打穿"——**两个毛病**：一个 5,000 层的
/// 合法参数被拒时说的是"不是 JSON 可序列化的值"（用户按这句话查不出真正的原因）；
/// 而且在 <c>run_code</c> 那条路上这个拒绝发生在驱动道里，症状是程序**永久等下去**。
/// 现在与上游同形：显式栈，环靠祖先集合拒，深度不设限。
/// </para>
/// </remarks>
internal static class JsonSerializable
{
    /// <summary>拒绝不是 JSON 树的值。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="subject">出错时点名的前缀（事件与序号）。</param>
    /// <param name="field">出错时点名的字段。</param>
    /// <exception cref="InvalidOperationException">值不是 JSON 树的一部分。</exception>
    public static void Validate(object? value, string subject, string field)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(field);

        if (!Copy(value, out _))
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

        if (Copy(value, out var copy))
        {
            return copy;
        }

        throw NotSerializable(value, subject, field);
    }

    private static InvalidOperationException NotSerializable(object? value, string subject, string field) =>
        new($"{subject}: {field} must be JSON-serializable (value of type "
            + $"{value?.GetType().FullName ?? "null"} is not)");

    /// <summary>一次拷贝步骤：展开一个值，或者离开一个已经展开完的容器。</summary>
    /// <param name="Value">要展开的值（<paramref name="Leave"/> 时是那个容器本身）。</param>
    /// <param name="Container">这个值往哪儿写；根为 <see langword="null"/>。</param>
    /// <param name="Key">写进字典时的键；不是字典成员时为 <see langword="null"/>。</param>
    /// <param name="Index">写进列表时的下标；不是列表元素时为 <c>-1</c>。</param>
    /// <param name="Leave">是不是"离开"这一步。</param>
    /// <remarks>
    /// <b>"离开"这一步是祖先集合的唯一维护点。</b> 上游 <c>walkJsonValue</c> 用
    /// <c>{kind:'leave'}</c> 任务做同一件事：只有在**当前路径**上的容器才算祖先，
    /// 一个已经走完的兄弟不能把它的后代判成环。
    /// </remarks>
    private readonly record struct Step(
        object? Value,
        object? Container,
        string? Key,
        int Index,
        bool Leave);

    /// <summary>校验并复制一棵 JSON 树；显式栈，深度不设限。</summary>
    /// <param name="value">候选值。</param>
    /// <param name="copy">复制出来的那棵树（根为标量时就是那个标量本身）。</param>
    /// <returns>是 JSON 树则为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>为什么容器先造后填。</b> 目的地是可变的 <see cref="Dictionary{TKey,TValue}"/>／
    /// <see cref="List{T}"/>，所以父容器必须在看见第一个孩子之前就存在——"造空壳、把壳挂在
    /// 目的地、再往下走"是这条路上唯一不需要回填顺序的做法（与 <c>JsonNodes.From</c> 同形）。
    /// </para>
    /// <para>
    /// <b>孩子按**倒序**入栈。</b> 出栈顺序于是等于遍历顺序，而字典的键序就是遍历顺序——
    /// 它决定写盘的字节序，而字节序是判据（见 <see cref="Capture"/> 的注释）。
    /// </para>
    /// </remarks>
    private static bool Copy(object? value, out object? copy)
    {
        copy = null;
        object? result = null;
        var ancestors = new HashSet<object>();
        var pending = new Stack<Step>();
        pending.Push(new Step(value, null, null, -1, Leave: false));

        while (pending.Count > 0)
        {
            var step = pending.Pop();
            if (step.Leave)
            {
                _ = ancestors.Remove(step.Value!);
                continue;
            }

            var current = step.Value;
            switch (current)
            {
                case null:
                case string:
                case bool:
                case sbyte or byte or short or ushort or int or uint or long or ulong:
                case decimal:
                case Enum:
                    Assign(step, current, ref result);
                    continue;
                case float single when !float.IsFinite(single) || IsNegativeZero(single):
                    return false;
                case double number when !double.IsFinite(number) || IsNegativeZero(number):
                    return false;
                case float or double:
                    Assign(step, current, ref result);
                    continue;
                // Date/Time 系一律拒：上游拒 Date，而 C# 这边有四种"看起来像日期"的类型，
                // 放行任何一个都会让"同一个事件在两台机器上写出不同字节"。
                case DateTime or DateTimeOffset or DateOnly or TimeOnly or TimeSpan or Guid:
                    return false;
                case Delegate:
                    return false;
            }

            var type = current.GetType();

            // 值类型（结构体）除了上面列出的，一律不当成 JSON 值：它们通常意味着"传了个自定义结构"。
            if (type.IsValueType || !type.IsClass)
            {
                return false;
            }

            // 自引用：序列化时会无限展开。
            if (!ancestors.Add(current))
            {
                return false;
            }

            pending.Push(new Step(current, null, null, -1, Leave: true));

            // ⚠️ **只读字典必须先于 `IDictionary` 判**（§615 修）。
            //    从 JSONL 读回来的对象是 `SessionJsonRead.JsonObjectMap`——它只实现
            //    `IReadOnlyDictionary<string, object?>`，**不是** `IDictionary`。
            //    漏了这一支的话它会掉进下面的 `IEnumerable` 分支，被当成**列表**处理，
            //    元素是 `KeyValuePair`（值类型）⇒ 落到"值类型一律拒"那条
            //    ⇒ 一份完全合法的 `unknown` 事件载荷被判成"不可序列化"。
            //
            //    `IReadOnlyDictionary` 与 `IDictionary` 的**键序语义在这里等价**：
            //    两者都按枚举顺序给出条目，而语料比的是字节（键序是契约）。
            if (current is IReadOnlyDictionary<string, object?> readOnly)
            {
                var entries = new List<(string Key, object? Value)>(readOnly.Count);
                foreach (var entry in readOnly)
                {
                    entries.Add((entry.Key, entry.Value));
                }

                var copied = new Dictionary<string, object?>(entries.Count, StringComparer.Ordinal);
                Assign(step, copied, ref result);
                for (var index = entries.Count - 1; index >= 0; index--)
                {
                    pending.Push(new Step(entries[index].Value, copied, entries[index].Key, -1, Leave: false));
                }

                continue;
            }

            if (current is System.Collections.IDictionary dictionary)
            {
                var entries = new List<(string Key, object? Value)>(dictionary.Count);
                foreach (System.Collections.DictionaryEntry entry in dictionary)
                {
                    if (entry.Key is not string key)
                    {
                        return false;
                    }

                    entries.Add((key, entry.Value));
                }

                var copied = new Dictionary<string, object?>(entries.Count, StringComparer.Ordinal);
                Assign(step, copied, ref result);
                for (var index = entries.Count - 1; index >= 0; index--)
                {
                    pending.Push(new Step(entries[index].Value, copied, entries[index].Key, -1, Leave: false));
                }

                continue;
            }

            if (current is not System.Collections.IEnumerable sequence)
            {
                // 任意类实例（POCO、匿名对象、集合包装器）都不接受：它们的序列化形状由
                // 某个第三方决定，而日志要的是"我这一版写什么、那一版就读什么"。
                return false;
            }

            var items = new List<object?>();
            foreach (var item in sequence)
            {
                items.Add(item);
            }

            var list = new List<object?>(items.Count);
            for (var index = 0; index < items.Count; index++)
            {
                list.Add(null);
            }

            Assign(step, list, ref result);
            for (var index = items.Count - 1; index >= 0; index--)
            {
                pending.Push(new Step(items[index], list, null, index, Leave: false));
            }
        }

        copy = result;
        return true;
    }

    /// <summary>把一个已经算好的值写进这一步的目的地。</summary>
    /// <param name="step">这一步。</param>
    /// <param name="converted">算好的值。</param>
    /// <param name="result">根的位置（每一步只可能写一次它，就是最早那一步）。</param>
    /// <remarks>
    /// <b>根在造出来的当刻就写进 <paramref name="result"/>，不等遍历结束。</b> 容器是可变对象，
    /// 后面的步骤往同一个实例里填孩子，所以"早写"与"晚写"是同一棵树；反过来（等遍历结束再写）
    /// 需要一个额外的暂存位，而那个暂存位正是"半成品可能被读走"的地方。
    /// </remarks>
    private static void Assign(Step step, object? converted, ref object? result)
    {
        if (step.Key is { } key)
        {
            ((Dictionary<string, object?>)step.Container!)[key] = converted;
            return;
        }

        if (step.Index >= 0)
        {
            ((List<object?>)step.Container!)[step.Index] = converted;
            return;
        }

        result = converted;
    }

    private static bool IsNegativeZero(double value) =>
        value == 0 && double.IsNegative(value);

    private static bool IsNegativeZero(float value) =>
        value == 0 && float.IsNegative(value);
}
