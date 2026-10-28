namespace Dsh.Boot.AppBoot;

using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text;

/// <summary>
/// 一个类型可以显式声明"诊断时要额外打出来的成员"（<see cref="JsInspect"/> 的 <c>showHidden</c> 对应物）。
/// </summary>
/// <remarks>
/// <b>为什么不是反射。</b> 反射一个公共属性就是调用它的 getter，而上游这一组选项里
/// <c>getters: false</c> 的整个意思就是"别调"（它把这种属性打成 <c>[Getter]</c> 占位）。
/// 本仓于是把"哪些成员平时看不见、但诊断要打"变成一句**声明**：实现了这个接口的类型，
/// 它的成员会以 <c>[名字]</c> 的形式出现在成员块里（与 Node 打非枚举属性的写法一致）。
/// </remarks>
public interface IDiagnosticMembers
{
    /// <summary>诊断时才打出来的成员，按声明顺序。</summary>
    IEnumerable<KeyValuePair<string, object?>> DiagnosticMembers { get; }
}

/// <summary>
/// 一个类型可以显式声明"诊断时我长这样"（<see cref="JsInspect"/> 只认这一种对象视图）。
/// </summary>
/// <remarks>
/// <para>
/// <b>不是反射。</b> 反射一个公共属性就是调用它的 getter，而上游这一组选项里 <c>getters: false</c>
/// 的整个意思就是"别调"。所以"怎么打印"必须是类型自己说的一句话。
/// </para>
/// <para>
/// <b>键名就是上游那份 JSON 的键名。</b> 报告会被用户拿去读、也会被对比，键名是它的一部分；
/// C# 的 <c>PascalCase</c> 属性名不该漏到诊断里去。
/// </para>
/// </remarks>
public interface IDiagnosticObject
{
    /// <summary>诊断里的样子，按键的打印顺序。</summary>
    IEnumerable<KeyValuePair<string, object?>> DiagnosticObject { get; }
}

/// <summary>
/// 把一棵诊断对象图写成 <c>util.inspect</c> 那种多行文本（上游 <c>startup-diagnostics.ts</c> 用的那一组选项）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它和 <see cref="FailLoudDiagnostic"/> 是两个东西，不要合并。</b> 那一层的契约是"只描述
/// 三种形状，其余显式承认"（<c>C195</c>），选项是 <c>{ depth: 4, maxArrayLength: 50 }</c>；
/// 这一层的选项是 <c>{ depth: null, maxArrayLength: null, maxStringLength: null,
/// showHidden: true, customInspect: false, getters: false, colors: false }</c>——
/// <b>什么都不能截断</b>（一份存到 <c>logs/</c> 下的报告截断了就没意义），而且
/// <c>showHidden</c> 要真把"平时看不见的那些成员"打出来。两个契约的失败方式相反：
/// 前者宁可说"我不知道"，后者必须尽量打全。
/// </para>
/// <para>
/// <b><c>getters: false</c> 在 C# 里的等价物是"不反射任意对象的公共属性"。</b> 反射一个属性
/// 就是调用它的 getter，而 getter 可能有副作用（上游正是为此关掉它）。于是本层只认
/// **明确声明过自己怎么被打印的类型**（<see cref="IDiagnosticObject"/>、键值对视图、异常、基本类型），
/// 其余打成 <c>&lt;类型全名&gt;</c>：**承认不知道，而不是猜**。
/// </para>
/// <para>
/// <b>环的形状照 Node 实测抄的（两处都容易想错）。</b> ① 一个对象被第二次遇到时，
/// <b>每一处出现</b>都写成 <c>&lt;ref *N&gt; 本体</c>（不是只在定义处写一次、也不是只写环处）；
/// ② <c>N</c> 按<b>成环的先后</b>从 1 编（不是"第几个被打开"）——
/// <c>{ X: { child: Y, back: X }, Y: { self: Y } }</c> 里 <c>Y</c> 更早成环，于是
/// <c>Y</c> 是 <c>*1</c>、<c>X</c> 是 <c>*2</c>，尽管 <c>X</c> 先被打开。
/// ③ 判环是**祖先链**口径：同一个对象在兄弟位置出现两次不算环，两次都完整展开。
/// </para>
/// <para>
/// <b>实现是"一趟渲染 + 末尾替换"。</b> 环的编号要到整棵树走完才知道（第 ② 条），
/// 而 <c>&lt;ref *N&gt;</c> 得写在第一次出现的地方，所以渲染时先埋占位符，
/// <see cref="State.Finish"/> 再统一换成文本。这样遍历逻辑只有一份；
/// 若改成"先扫一遍找环、再渲染一遍"，两遍的走法就有走岔的余地。
/// </para>
/// <para>
/// <b>三处载体差（<c>C230</c>）。</b> ① <c>AggregateError.errors</c> 对应
/// <see cref="AggregateException.InnerExceptions"/>；② <c>bigint</c> 对应 <see cref="BigInteger"/>（打 <c>42n</c>）；
/// ③ <c>showHidden</c> 在本仓只覆盖"异常 -> <see cref="IDiagnosticMembers"/>"这一种，
/// Node 那三样（<c>[stack]</c>/<c>[message]</c> 重复打一遍、数组与 <c>Map</c> 的 <c>[length]</c>/<c>[size]</c>、
/// <c>[lazy]: [Getter]</c>）都没有对应物，报告里不会出现。
/// </para>
/// </remarks>
public static class JsInspect
{
    /// <summary>折行阈值（<c>util.inspect</c> 的 <c>breakLength</c>）。</summary>
    /// <remarks>
    /// <b>只有"折不折行"受它影响，内容不受影响。</b> Node 默认 128，这里取 80：本仓没有
    /// 终端宽度这个概念，挑一个能读的数并写明，比假装和 Node 逐字节一样诚实（<c>C230</c>）。
    /// </remarks>
    private const int BreakLength = 80;

    private const int IndentSize = 2;

    /// <summary>占位符的起止字符。</summary>
    /// <remarks>
    /// 这两个字符只可能是本类埋的占位符：用户文本里的控制字符一律被 <see cref="Quote"/> 转义成
    /// <c>\uXXXX</c> 字面量。**栈与消息是原样输出的**，理论上可能自带它们，
    /// 所以替换要求完整的 <c>起始 + 种类 + 数字 + 终止</c> 形状。
    /// </remarks>
    private const char MarkerStart = '\u0001';

    private const char MarkerEnd = '\u0002';

    private const char RefMarker = 'R';

    private const char CircularMarker = 'C';

    /// <summary>把一个值写成多行诊断文本。</summary>
    /// <param name="value">任意值。</param>
    /// <returns>与 <c>util.inspect</c> 同形的文本（末尾不带换行）。</returns>
    public static string Inspect(object? value)
    {
        var state = new State();
        return state.Finish(Render(value, 0, state));
    }

    /// <summary>一次渲染的环登记表。</summary>
    private sealed class State
    {
        /// <summary>对象 -> 内部编号（按第一次被打开的顺序，仅用于占位符）。</summary>
        private readonly Dictionary<object, int> _ids = new(ReferenceEqualityComparer.Instance);

        /// <summary>当前祖先链上的对象。</summary>
        private readonly HashSet<object> _open = new(ReferenceEqualityComparer.Instance);

        /// <summary>成环的对象，按成环先后——这个顺序<b>就是</b> <c>*N</c> 的编号。</summary>
        private readonly List<int> _circular = [];

        /// <summary>进入一个容器对象。</summary>
        /// <param name="value">对象。</param>
        /// <param name="id">它的内部编号。</param>
        /// <returns>这一处是环（它已经在祖先链上）。</returns>
        public bool Enter(object value, out int id)
        {
            if (!_ids.TryGetValue(value, out id))
            {
                id = _ids.Count;
                _ids[value] = id;
            }

            if (!_open.Add(value))
            {
                if (!_circular.Contains(id)) _circular.Add(id);
                return true;
            }

            return false;
        }

        /// <summary>离开一个容器对象。</summary>
        /// <param name="value">对象。</param>
        public void Leave(object value) => _open.Remove(value);

        /// <summary>这一处出现要写成 <c>&lt;ref *N&gt; </c>（或许不写，末尾才知道）。</summary>
        /// <param name="id">对象编号。</param>
        /// <returns>占位符。</returns>
        public static string Ref(int id) => $"{MarkerStart}{RefMarker}{id}{MarkerEnd}";

        /// <summary>这一处是环。</summary>
        /// <param name="id">对象编号。</param>
        /// <returns>占位符。</returns>
        public static string Circular(int id) => $"{MarkerStart}{CircularMarker}{id}{MarkerEnd}";

        /// <summary>把占位符换成最终文本。</summary>
        /// <param name="text">带占位符的文本。</param>
        /// <returns>最终文本。</returns>
        public string Finish(string text)
        {
            var numbers = new Dictionary<int, int>();
            for (var index = 0; index < _circular.Count; index++) numbers[_circular[index]] = index + 1;

            var result = new StringBuilder(text.Length + 16);
            var position = 0;
            while (position < text.Length)
            {
                var start = text.IndexOf(MarkerStart, position);
                if (start < 0) break;

                var end = text.IndexOf(MarkerEnd, start + 1);
                if (end < 0) break;

                result.Append(text, position, start - position);
                var kind = text[start + 1];
                var id = int.Parse(text.AsSpan(start + 2, end - start - 2), CultureInfo.InvariantCulture);
                if (kind == CircularMarker)
                {
                    result.Append("[Circular *").Append(Numbers(numbers, id)).Append(']');
                }
                else if (numbers.TryGetValue(id, out var number))
                {
                    result.Append("<ref *").Append(number).Append("> ");
                }

                position = end + 1;
            }

            return result.Append(text, position, text.Length - position).ToString();
        }

        /// <summary>取编号；查不到说明登记表坏了，退回内部编号（总比抛出去好）。</summary>
        /// <param name="numbers">编号表。</param>
        /// <param name="id">内部编号。</param>
        /// <returns>对外的 <c>*N</c> 里的 N。</returns>
        private static int Numbers(Dictionary<int, int> numbers, int id) =>
            numbers.TryGetValue(id, out var number) ? number : id + 1;
    }

    /// <summary>递归渲染。</summary>
    /// <param name="value">值。</param>
    /// <param name="depth">缩进层数。</param>
    /// <param name="state">环登记表。</param>
    /// <returns>文本。</returns>
    private static string Render(object? value, int depth, State state) => value switch
    {
        null => "null",
        string text => Quote(text),
        bool flag => flag ? "true" : "false",
        BigInteger big => big.ToString(CultureInfo.InvariantCulture) + "n",
        sbyte or byte or short or ushort or int or uint or long or ulong
            => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        double number => FormatDouble(number),
        float number => FormatDouble(number),
        decimal number => number.ToString(CultureInfo.InvariantCulture),
        Exception error => Guarded(error, state, () => RenderError(error, depth, state)),
        IDiagnosticObject described
            => Guarded(described, state, () => RenderObject(EntryList(described.DiagnosticObject), depth, state)),
        IEnumerable<KeyValuePair<string, object?>> pairs
            => Guarded(pairs, state, () => RenderObject(EntryList(pairs), depth, state)),
        IEnumerable sequence => Guarded(sequence, state, () => RenderSequence(sequence, depth, state)),
        _ => $"<{value.GetType().FullName ?? value.GetType().Name}>",
    };

    /// <summary>对象里的一格。</summary>
    /// <param name="Key">名字。</param>
    /// <param name="Value">值。</param>
    /// <param name="Verbatim">
    /// <see cref="Key"/> 就是最终的写法，不要再判断要不要加引号。
    /// </param>
    /// <remarks>
    /// <b><see cref="Verbatim"/> 是为"隐藏成员"那一类键准备的。</b> 它们的名字里带方括号
    /// （<c>[startup]</c> / <c>[cause]</c> / <c>[errors]</c>），而方括号不是标识符字符——
    /// 按普通规则会被加引号写成 <c>'[startup]'</c>。本仓**不能**在 <see cref="Key"/> 里判"以方括号
    /// 包起来就当成品"，因为用户的 <c>Data</c> 里可以真有一个叫 <c>[foo]</c> 的键；
    /// 这件事只能在**造这一格的地方**说清楚。
    /// </remarks>
    private readonly record struct Member(string Key, object? Value, bool Verbatim);

    /// <summary>成员块里的成员名；成品键原样返回。</summary>
    /// <param name="member">一格。</param>
    /// <returns>文本。</returns>
    private static string KeyOf(Member member) => member.Verbatim ? member.Key : Key(member.Key);

    /// <summary>带环登记地渲染一个容器对象。</summary>
    /// <param name="identity">容器本身（按引用认，<b>不是</b>它的成员列表）。</param>
    /// <param name="state">环登记表。</param>
    /// <param name="render">真正渲染本体的函数。</param>
    /// <returns>文本。</returns>
    /// <remarks>
    /// <b>"按引用认"这一句是有判据的</b>：<see cref="IDiagnosticObject"/> 的成员列表每次都是新的迭代器，
    /// 若拿它当身份，同一个对象出现两次就认不出来，环会一直展开到爆栈。
    /// </remarks>
    private static string Guarded(object identity, State state, Func<string> render)
    {
        if (state.Enter(identity, out var id)) return State.Circular(id);
        try
        {
            return State.Ref(id) + render();
        }
        finally
        {
            state.Leave(identity);
        }
    }

    /// <summary>渲染一个对象（有序键值对）。</summary>
    /// <param name="entries">成员。</param>
    /// <param name="depth">缩进层数。</param>
    /// <param name="state">环登记表。</param>
    /// <returns>文本。</returns>
    /// <remarks>
    /// <b>每个成员只渲染一次</b>，先收成 <c>key: value</c> 的字符串再决定折不折行。
    /// 第一版是"先拼一份行内的看长度，超了再拼一份多行的"——那样多行对象的每个成员被渲染两遍，
    /// 嵌套一层就翻一倍（深度 8 的异常图是 256 倍）。它还让"渲染是幂等的"变成一条**隐含前提**：
    /// 一旦 <see cref="Guarded"/> 的进入/离开不平衡（比如 <see cref="State.Leave"/> 失灵），
    /// 第二遍就会把第一遍留下的痕迹当成环——变异 M3 就是这么撞出来的。
    /// </remarks>
    private static string RenderObject(List<Member> entries, int depth, State state)
    {
        if (entries.Count == 0) return "{}";

        var rendered = new List<string>(entries.Count);
        foreach (var member in entries) rendered.Add(KeyOf(member) + ": " + Render(member.Value, depth + 1, state));

        var inline = "{ " + string.Join(", ", rendered) + " }";
        if (depth * IndentSize + VisibleLength(inline) <= BreakLength) return inline;

        var pad = new string(' ', (depth + 1) * IndentSize);
        var close = new string(' ', depth * IndentSize);
        var text = new StringBuilder("{\n");
        for (var index = 0; index < rendered.Count; index++)
        {
            text.Append(pad).Append(rendered[index]);
            if (index < rendered.Count - 1) text.Append(',');
            text.Append('\n');
        }

        return text.Append(close).Append('}').ToString();
    }

    /// <summary>渲染一个序列（数组）。</summary>
    /// <param name="sequence">元素。</param>
    /// <param name="depth">缩进层数。</param>
    /// <param name="state">环登记表。</param>
    /// <returns>文本。</returns>
    /// <remarks>
    /// <b>不截断</b>（<c>maxArrayLength: null</c>）：上游那条用例专门塞了 105 个元素，
    /// 判据是最后一个 <c>value-104</c> 也在。
    /// <b>也不按列排版</b>：Node 会把短元素摆成四列，本仓一行一个（<c>C230</c>，只影响宽度）。
    /// </remarks>
    private static string RenderSequence(IEnumerable sequence, int depth, State state)
    {
        var items = new List<string>();
        foreach (var item in sequence) items.Add(Render(item, depth + 1, state));
        if (items.Count == 0) return "[]";

        var inline = "[ " + string.Join(", ", items) + " ]";
        if (depth * IndentSize + VisibleLength(inline) <= BreakLength) return inline;

        var pad = new string(' ', (depth + 1) * IndentSize);
        var close = new string(' ', depth * IndentSize);
        var text = new StringBuilder("[\n");
        for (var index = 0; index < items.Count; index++)
        {
            text.Append(pad).Append(items[index]);
            if (index < items.Count - 1) text.Append(',');
            text.Append('\n');
        }

        return text.Append(close).Append(']').ToString();
    }

    /// <summary>渲染一个异常。</summary>
    /// <param name="error">异常。</param>
    /// <param name="depth">缩进层数。</param>
    /// <param name="state">环登记表。</param>
    /// <returns>文本。</returns>
    /// <remarks>
    /// <para>
    /// <b>两段：头（<c>Name: message</c> ＋ 栈），然后一个成员块。</b> 成员块里的顺序照 Node 实测：
    /// <see cref="Exception.Data"/>（普通成员）→ <c>[cause]</c> → <c>[errors]</c> →
    /// <see cref="IDiagnosticMembers"/> 声明的那些。<b>后三样都在块里</b>，不是另起段落——
    /// 它们的缩进与普通成员一致，这才是 <c>util.inspect</c> 的样子（<c>[cause]</c> 本来就是
    /// Error 的一个非枚举属性，<c>showHidden</c> 把它当成员打）。
    /// </para>
    /// <para>
    /// <b><c>[errors]</c> 只在聚合异常上出现。</b> Node 的 <c>AggregateError</c> 有一个非枚举的
    /// <c>errors</c> 数组，对应物是 <see cref="AggregateException.InnerExceptions"/>（<c>C230</c>）；
    /// 普通异常的 <c>[cause]</c> 走 <see cref="Exception.InnerException"/>。
    /// **两者都打，即使指向同一个异常**：上游就是这样（<c>AggregateError(x, m, { cause: x })</c>
    /// 在报告里出现两次），而 <c>&lt;ref *N&gt;</c> 让"这两处是同一个"读得出来。
    /// </para>
    /// <para>
    /// <b>栈的缩进要补。</b> V8 的栈每行自带 4 个空格，.NET 自带 3 个
    /// （<c>"   at Namespace.Method(...)"</c>）——差额 1，再加上本身的层级缩进。
    /// 不补的话，栈会从列 0 顶出来，而 <c>error:</c> 在列 2。
    /// </para>
    /// </remarks>
    private static string RenderError(Exception error, int depth, State state)
    {
        var text = new StringBuilder();
        text.Append(error.GetType().Name).Append(": ").Append(error.Message);
        if (!string.IsNullOrEmpty(error.StackTrace))
        {
            var stackIndent = new string(' ', depth * IndentSize + 1);
            foreach (var line in error.StackTrace.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                text.Append('\n').Append(stackIndent).Append(line);
            }
        }

        var members = new List<Member>();
        foreach (DictionaryEntry entry in error.Data)
        {
            // Data 的键在 .NET 里可以是任意对象；非字符串的键先 ToString。JS 那边对应的是 symbol 键
            // （打 [Symbol(x)]），本仓没有同一件事，登记在 C230。
            members.Add(new Member(
                Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? "",
                entry.Value,
                Verbatim: false));
        }

        if (error.InnerException is not null) members.Add(new Member("[cause]", error.InnerException, Verbatim: true));
        if (error is AggregateException aggregate) members.Add(new Member("[errors]", aggregate.InnerExceptions, Verbatim: true));
        if (error is IDiagnosticMembers declared)
        {
            foreach (var pair in declared.DiagnosticMembers)
            {
                members.Add(new Member("[" + pair.Key + "]", pair.Value, Verbatim: true));
            }
        }

        if (members.Count > 0) text.Append(' ').Append(RenderObject(members, depth, state));
        return text.ToString();
    }

    /// <summary>把一个序列的键值对视图取成成员列表。</summary>
    /// <param name="pairs">键值对。</param>
    /// <returns>列表（保持顺序）。</returns>
    private static List<Member> EntryList(IEnumerable<KeyValuePair<string, object?>> pairs) =>
        [.. pairs.Select(pair => new Member(pair.Key, pair.Value, Verbatim: false))];

    /// <summary>一段文本里"看得见的字符"有多少个。</summary>
    /// <param name="text">文本（可能带占位符）。</param>
    /// <returns>长度。</returns>
    /// <remarks>
    /// <b>折行判断按不含占位符的长度算。</b> 占位符将来会变成空串或 <c>&lt;ref *N&gt; </c>，
    /// 两者长度不同；若拿含占位符的长度去比阈值，折行位置就会随"这一处将来打不打 ref"而变，
    /// 报告的分行会跟着无关的东西抖动。
    /// </remarks>
    private static int VisibleLength(string text)
    {
        var length = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != MarkerStart)
            {
                length++;
                continue;
            }

            var end = text.IndexOf(MarkerEnd, index + 1);
            if (end < 0)
            {
                length++;
                continue;
            }

            index = end;
        }

        return length;
    }

    /// <summary>写一个键：是标识符就不加引号（与 Node 同）。</summary>
    /// <param name="key">键。</param>
    /// <returns>文本。</returns>
    private static string Key(string key) => IsIdentifier(key) ? key : Quote(key);

    /// <summary>这个名字能不能不加引号写。</summary>
    /// <param name="key">名字。</param>
    /// <returns>可以则为 <see langword="true"/>。</returns>
    private static bool IsIdentifier(string key)
    {
        if (key.Length == 0) return false;
        if (!char.IsLetter(key[0]) && key[0] != '_' && key[0] != '$') return false;
        foreach (var character in key)
        {
            if (!char.IsLetterOrDigit(character) && character != '_' && character != '$') return false;
        }

        return true;
    }

    /// <summary>按 JS 的样子写一个双精度数（整数不带小数点，NaN / 无穷各有写法）。</summary>
    /// <param name="number">数值。</param>
    /// <returns>文本。</returns>
    private static string FormatDouble(double number) => number switch
    {
        double.NaN => "NaN",
        double.PositiveInfinity => "Infinity",
        double.NegativeInfinity => "-Infinity",
        // JS 的 `-0` 与 `0` 打印不同（`String(-0)` 是 `'0'`，但 util.inspect 打 `-0`）。
        _ when number == 0 && double.IsNegative(number) => "-0",
        _ when number == Math.Floor(number) && Math.Abs(number) < 1e21
            => ((long)number).ToString(CultureInfo.InvariantCulture),
        _ => number.ToString("R", CultureInfo.InvariantCulture),
    };

    /// <summary>按 <c>util.inspect</c> 的单引号规矩写一个字符串。</summary>
    /// <param name="text">原串；<b>不截断</b>（<c>maxStringLength: null</c>）。</param>
    /// <returns>带引号的文本。</returns>
    private static string Quote(string text)
    {
        var quoted = new StringBuilder(text.Length + 2);
        quoted.Append('\'');
        foreach (var character in text)
        {
            switch (character)
            {
                case '\\': quoted.Append("\\\\"); break;
                case '\'': quoted.Append("\\'"); break;
                case '\n': quoted.Append("\\n"); break;
                case '\r': quoted.Append("\\r"); break;
                case '\t': quoted.Append("\\t"); break;
                default:
                    if (char.IsControl(character))
                        quoted.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        quoted.Append(character);
                    break;
            }
        }

        return quoted.Append('\'').ToString();
    }
}
