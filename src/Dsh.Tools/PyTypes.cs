namespace Dsh.Tools;

using System.Globalization;
using System.Numerics;
using System.Text;
using Dsh.Ai;
using Dsh.Cosmokit;

/// <summary>
/// PTC 的 Python SDK 投影（上游 <c>packages/core/tools/src/py-types.ts</c>，817 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>与 <see cref="TsTypes"/> 是同一个注册表的两个投影</b>，键是 PTC 运行时的
/// <c>language</c>。在 <c>mode: 'ptc'</c> 下原生的工具 schema 不发给模型，所以这段生成的
/// SDK 是模型获取"每个工具的参数名、必填性、类型、描述与规范输出类型"的**唯一来源**。
/// 对象形状落成**一个具名的 <c>TypedDict</c>**（每个工具一份、每个嵌套对象一份），
/// 而不是不透明的 <c>dict[str, Any]</c>——形状必须在那个什么都没有的模式里活下来。
/// </para>
/// <para>
/// <b>三处与 TS 投影不同的地方，都是语言差异而不是口味：</b>
/// ① 缩进是**四个空格**（PEP 8），不是两个；② 标识符用 <c>XID_Start</c>/<c>XID_Continue</c>
/// （见 <see cref="XidProperties"/>），不是 ASCII 的 <c>$</c> 集合——Python 的标识符不是 ASCII，
/// <c>路径</c> 与 <c>path</c> 一样合法，拒掉它会把整个外层对象降级、连带丢掉每个字段的名字与类型；
/// ③ <c>oneOf</c> 渲染成 <c>A | B</c>（不加括号），所以分支不累积括号深度。
/// </para>
/// <para>
/// <b>三个上界都不是防御性代码，而是语法有效性：</b>
/// <see cref="MaxListNesting"/> 180 是因为 CPython 的分词器拒绝超过 200 个同时打开的括号
/// （<c>SyntaxError: too many nested parentheses</c>）——超了这段 SDK 根本不是合法 Python；
/// <see cref="MaxClassNameBase"/> 120 让每个类名与总文本对深度**线性**；
/// 而 <c>oneOf</c> 的分支数**故意不设上界**：任意长的 <c>A | B | …</c> 语法合法，
/// 只在 <c>compile()</c> 走左嵌套 <c>BinOp</c> 脊柱时会撞 C 递归（实测 1,000 支可编、5,000 支
/// <c>RecursionError</c>），而这段文本是提示词、没有任何东西去编译它。
/// </para>
/// </remarks>
public static class PyTypes
{
    private const string Any = "Any";
    private const string DictOfAny = "dict[str, Any]";

    /// <summary>类名基长的上界（见类型备注：让名字与总文本对深度线性）。</summary>
    private const int MaxClassNameBase = 120;

    /// <summary><c>list[…]</c> 嵌套的上界（CPython 的 200 括号上限留出的余量）。</summary>
    private const int MaxListNesting = 180;

    /// <summary><c>typing</c> 里可能被用到的符号，按**确定性的 import 顺序**。</summary>
    private static readonly string[] TypingOrder =
        [Any, "Literal", "NotRequired", "Protocol", "TypedDict"];

    /// <summary>Python 的硬关键字（另有 <c>__debug__</c>，它不是关键字但 CPython 拒绝赋值）。</summary>
    /// <remarks>
    /// <b>软关键字故意不在里面</b>（<c>match</c> / <c>case</c> / <c>type</c> / <c>_</c>）：
    /// 每一个只在**一个**句法位置上特殊（语句头 / <c>match</c> 的子句头 / 模式），
    /// 所以 <c>match: str</c> 作为字段、<c>async def match(…)</c> 作为方法都合法；
    /// 把它们算进来会让常见的搜索/正则工具字段白白降级成 <c>dict[str, Any]</c>。
    /// </remarks>
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "False", "None", "True", "and", "as", "assert", "async", "await", "break", "class",
        "continue", "def", "del", "elif", "else", "except", "finally", "for", "from", "global",
        "if", "import", "in", "is", "lambda", "nonlocal", "not", "or", "pass", "raise",
        "return", "try", "while", "with", "yield",
        // 不是关键字，但 CPython 在编译期拒绝给它赋值（`SyntaxError: cannot assign to
        // __debug__`）——而 TypedDict 字段、参数名、关键字实参**都是**赋值。
        "__debug__",
    };

    /// <summary>声明块之上那段固定的用法契约（逐字移植，两种语言形态各一份）。</summary>
    private const string SdkInstructions = """
        ## Writing code for run_code

        `run_code` takes two required arguments: `code`, the program to execute, and `description`, a short summary of what the program does. At run time exactly two of the names declared below are bound: `tools` and `ToolCallError`. Everything else is a STATIC STUB describing argument and return types — in particular the `TypedDict` classes do NOT exist at run time, so build arguments as plain `dict`/`list` JSON values: `await tools.name({"field": 1})`, never `FooArgs(field=1)`, which raises `NameError`. Inside the program:

        - Call tools as `await tools.name(args)` — subscript access for exotic, reserved, or underscore-leading names: `await tools["my-tool"](args)`. Every call resolves to the tool's typed canonical JSON value (each method's return type below). Tool arguments must be lossless JSON.
        - A FAILED tool call raises `ToolCallError`, whose `toolName` identifies the failed tool and whose message is human-readable — wrap in `try/except` to handle and continue.
        - Independent read-only calls MAY overlap under `asyncio.gather` (safe calls run concurrently; mutating calls run alone, in submission order). Sequence dependent work with `await`.
        - Only values emitted as program output enter the conversation. A successful tool result containing an image is attached after the run so you can inspect it on the next step; every other intermediate result stays out of the conversation, so extract just what you need.

        The available tools:
        """;

    /// <summary>把一个 JSON Schema 节点映成**无上下文**的 Python 类型表达式。</summary>
    /// <param name="schema">JSON Schema 节点。</param>
    /// <returns>Python 类型文本；不支持或畸形的 schema 退化 <c>Any</c>。</returns>
    /// <remarks>
    /// <b>无上下文的意思是"没有地方声明类"。</b> 带属性的对象在这里只能退化成
    /// <c>dict[str, Any]</c>——给 <c>TypedDict</c> 命名需要 <see cref="RenderToolsSdkPy"/>
    /// 提供的渲染上下文（一张"已占用的类名"表和一份声明收集器）。
    /// </remarks>
    public static string JsonSchemaToPy(object? schema) => RenderType(schema, string.Empty, new RenderState());

    /// <summary>渲染整段 <c>tools:sdk</c>（<c>runtime.language === 'python'</c>）。</summary>
    /// <param name="schemas">要声明的工具（调用方已排除 <c>run_code</c> 自己）。</param>
    /// <returns>整段文本。</returns>
    /// <remarks>
    /// <para>
    /// <b>确定性是契约：工具按名字的字典序输出，同一组工具产出逐字节相同的文本。</b>
    /// 排序用 <see cref="StringComparer.Ordinal"/>——JS 的 <c>a.name &lt; b.name</c> 比的是
    /// **UTF-16 code unit**，不是区域文化顺序；用默认比较器会让带重音的名字在两种语言下排出不同次序。
    /// </para>
    /// <para>
    /// <b>⚠️ 排序还必须稳定</b>（同名的两条按入参顺序）：<see cref="Enumerable.OrderBy{TSource,TKey}(IEnumerable{TSource},Func{TSource,TKey},IComparer{TKey}?)"/>
    /// 是稳定的，<c>List.Sort</c> 不是，而它的不稳定性在 ≤16 个元素时**恰好**不显形。
    /// 上游另有一句说明：调用方那张可见能力表按名字建映射，输入天然不带重复，
    /// 稳定性是"输入越界时也别抖"的兜底。
    /// </para>
    /// </remarks>
    public static string RenderToolsSdkPy(IReadOnlyList<ToolSdkSchema> schemas)
    {
        ArgumentNullException.ThrowIfNull(schemas);

        var state = new RenderState("Protocol");
        var members = new List<string>();
        var statements = 0;
        foreach (var schema in schemas.OrderBy(static schema => schema.Name, StringComparer.Ordinal))
        {
            var argType = RenderType(schema.Parameters.Raw, CamelCase(schema.Name) + "Args", state);
            var outputType = RenderType(schema.Output.Raw, CamelCase(schema.Name) + "Output", state);
            if (IsBareIdentifier(schema.Name) && !Reserved.Contains(schema.Name) && !schema.Name.StartsWith('_'))
            {
                // docstring 只在该方法体的**第一条语句**位置才构成方法的文档。
                // 写在 `async def` 之前会变成 `Tools` 类自己的 docstring（对第一个工具）
                // 或一条死表达式（对其余每一个），于是每个方法都没有文档——而在 ptc 模式下
                // 这段 SDK 是模型唯一的说明来源。docstring 本身就是完整函数体，
                // 所以 `...` 只留给"没有描述"那种情况。
                var doc = DocLines(schema.Description, 2);
                var signature = $"{Pad(1)}async def {schema.Name}(self, args: {argType}) -> {outputType}:";
                members.Add(doc.Count > 0 ? signature : signature + " ...");
                members.AddRange(doc);
                statements++;
            }
            else
            {
                // `tools.name` 到不了它：异形名与硬关键字压根不是合法属性；下划线开头的名字
                // 虽然是合法属性，但会坏的方式分三种（非 dunder 的 `__token` 在调用点被改名改编、
                // `object`/`type` 上已有的 dunder 在 `__getattr__` 之前就解析掉、隐式特殊方法
                // 查找绕过钩子）——一条规则盖住全家，好过逐形态枚举。
                members.Add($"{Pad(1)}# tools[{JsText.Quote(schema.Name)}](args: {argType}) -> {outputType}");
                if (DescribeText(schema.Description) is { } description)
                {
                    members.Add($"{Pad(1)}#   {description}");
                }
            }
        }

        // 下标条目是**注释**不是语句：只由注释组成的类体解析不了，所以一条方法都没发出来时
        // （包括"整组工具都是下标形态"）必须补 `pass`。
        List<string> bodyLines = statements > 0 ? members : [Pad(1) + "pass", .. members];
        var imports = string.Join(", ", TypingOrder.Where(state.Typing.Contains));
        var classBlock = state.Classes.Count > 0 ? string.Join("\n\n", state.Classes) + "\n\n" : string.Empty;
        const string errorDeclaration = "class ToolCallError(Exception):\n    toolName: str";
        var declaration =
            $"from typing import {imports}\n\n{errorDeclaration}\n\n{classBlock}class Tools(Protocol):\n"
            + string.Join("\n", bodyLines)
            + "\n\ntools: Tools";
        return SdkInstructions + "\n\n```python\n" + declaration + "\n```";
    }

    /// <summary>渲染期间被穿线的那一份状态：已发出的类声明、已占用的类名、逐基名的碰撞计数、用到的 <c>typing</c> 符号。</summary>
    /// <remarks>
    /// 上游用 <c>readonly</c> 字段 ＋ 可变容器；本仓同样不把状态做成不可变——
    /// "类声明要按**引用顺序**排在父类之前"这件事本身就是累积行为。
    /// </remarks>
    private sealed class RenderState
    {
        internal RenderState(string? seed = null)
        {
            if (seed is not null)
            {
                Typing.Add(seed);
            }
        }

        internal List<string> Classes { get; } = [];

        internal HashSet<string> UsedClassNames { get; } = new(StringComparer.Ordinal);

        /// <summary>每个被截断的基名下一个该试的碰撞序号。</summary>
        /// <remarks>上游注释：让分配摊还 O(1)，而不是每次都从 2 重新扫。</remarks>
        internal Dictionary<string, int> NextClassCounter { get; } = new(StringComparer.Ordinal);

        internal HashSet<string> Typing { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>一条类型表达式的**骨架**：先搭起来，最后一次物化成文本。</summary>
    /// <remarks>
    /// <para>
    /// <b>为什么要有这一层。</b> 上游在 JS 里用 <c>+</c> 拼接，靠 V8 的 ConsString 惰性构建：
    /// 深的 <c>oneOf</c> 链（10 万层）只在根上物化一次，整体对深度线性。本仓的
    /// <c>string.Join</c> / 插值字符串**每次都物化**，照直写就是 Θ(depth²)——10 万层约
    /// 350 亿次字符拷贝。所以这里把"拼接"延后：节点只记录结构，<see cref="Materialize"/>
    /// 走一趟把它们按顺序写进同一个 <see cref="StringBuilder"/>。
    /// </para>
    /// <para>
    /// <b>写成 <c>union</c> 而不是三条继承。</b> 判据与 <see cref="JsonSchemaGuard"/> 那条同一面：
    /// 这是"一个值属于封闭的一组事例"（叶子 / 前后缀包裹 / 有序拼接），
    /// <c>switch</c> 表达式会对它做穷尽性检查——少写一支是编译错误（<c>CS8509</c>），
    /// 而不是运行期把一层孩子悄悄丢掉。
    /// </para>
    /// <para>
    /// <b>物化时机是线性的关键。</b> 每个节点被 <see cref="Materialize"/> 恰好吸收一次：
    /// 要么在根上，要么在它被写进某个 TypedDict 的字段行时（那之后它属于类体那一份文本，
    /// 不再属于任何骨架）。而 <c>list[</c> 的嵌套被 <see cref="MaxListNesting"/> 封在 180，
    /// 所以"骨架里套骨架"的深度也有界。
    /// </para>
    /// </remarks>
    private union TypeText(LeafText, PrefixText, JoinText);

    /// <summary>一段已经定型的文本（标量类型名、<c>Literal[…]</c>、已分配的类名）。</summary>
    /// <param name="Text">文本。</param>
    private sealed record LeafText(string Text);

    /// <summary>前缀 ＋ 孩子 ＋ 后缀（<c>list[</c> … <c>]</c>）。</summary>
    /// <param name="Prefix">前缀。</param>
    /// <param name="Body">孩子。</param>
    /// <param name="Suffix">后缀。</param>
    private sealed record PrefixText(string Prefix, TypeText Body, string Suffix);

    /// <summary>用 <c> | </c> 连起来的一串分支（<c>oneOf</c>）。</summary>
    /// <param name="Arms">分支，按声明顺序。</param>
    private sealed record JoinText(IReadOnlyList<TypeText> Arms);

    /// <summary>一趟有序的深度优先走法，把骨架写成一份文本。</summary>
    /// <param name="text">骨架。</param>
    /// <returns>完整文本。</returns>
    /// <remarks>
    /// <b>用显式栈而不是递归</b>：骨架的深度跟着 schema 走，10 万层的 <c>oneOf</c> 链
    /// 用递归就是 <see cref="StackOverflowException"/>（在 .NET 上不可捕获，直接杀进程）。
    /// 压栈顺序是**反的**，出栈才是声明顺序。
    /// </remarks>
    private static string Materialize(TypeText text)
    {
        var builder = new StringBuilder();
        var pending = new Stack<TypeText>();
        pending.Push(text);
        while (pending.Count > 0)
        {
            // `switch` 表达式：对 union 有穷尽性检查，少一支编译不过。
            _ = pending.Pop() switch
            {
                LeafText leaf => Append(builder, leaf.Text),
                PrefixText prefix => PushAround(pending, prefix),
                JoinText join => PushArms(pending, join),
                null => throw new InvalidOperationException("type text has no content"),
            };
        }

        return builder.ToString();
    }

    private static bool Append(StringBuilder builder, string text)
    {
        builder.Append(text);
        return true;
    }

    /// <summary>把 <c>前缀 ＋ 孩子 ＋ 后缀</c> 反着压进栈。</summary>
    /// <param name="pending">待办栈。</param>
    /// <param name="prefix">包裹节点。</param>
    /// <returns>恒为真（<c>switch</c> 表达式要一个值）。</returns>
    private static bool PushAround(Stack<TypeText> pending, PrefixText prefix)
    {
        pending.Push(new LeafText(prefix.Suffix));
        pending.Push(prefix.Body);
        pending.Push(new LeafText(prefix.Prefix));
        return true;
    }

    /// <summary>把 <c>arm0 | arm1 | …</c> 反着压进栈（分隔符也跟着压）。</summary>
    /// <param name="pending">待办栈。</param>
    /// <param name="join">拼接节点。</param>
    /// <returns>恒为真。</returns>
    private static bool PushArms(Stack<TypeText> pending, JoinText join)
    {
        for (var index = join.Arms.Count - 1; index >= 0; index--)
        {
            pending.Push(join.Arms[index]);
            if (index > 0)
            {
                pending.Push(UnionSeparator);
            }
        }

        return true;
    }

    /// <summary><c>oneOf</c> 各支之间的分隔符（Python 的 <c> | </c> 不加括号）。</summary>
    private static readonly LeafText UnionSeparator = new(" | ");

    private enum FramePhase
    {
        /// <summary>刚压栈，尚未读这一层的 <c>oneOf</c> / <c>type</c>。</summary>
        Start,

        /// <summary>孩子已经排好队，正在逐个跑。</summary>
        Children,
    }

    private enum FrameKind
    {
        /// <summary>叶子帧在 <see cref="FramePhase.Start"/> 里就结束了，不会有收尾。</summary>
        None,

        /// <summary><c>oneOf</c>：用 <c> | </c> 连起各支。</summary>
        OneOf,

        /// <summary>数组：给元素类型套 <c>list[…]</c>。</summary>
        Array,

        /// <summary>带属性的对象：先发子类声明，再组装 <c>class …(TypedDict)</c>。</summary>
        TypedDict,
    }

    /// <summary>显式栈上的一帧：一个节点的两相位（先读自己，再收孩子）。</summary>
    /// <remarks>
    /// <b>它是可变记录，不是联合</b>——与 §190 定下的那条判据同一面：同一帧先
    /// <see cref="FramePhase.Start"/> 后 <see cref="FramePhase.Children"/>，两个相位共享
    /// 聚合状态（<see cref="ChildTypes"/> 一直往里追加），这不是"一个值属于封闭的一组事例"，
    /// 而是"一台状态机的一步"。
    /// </remarks>
    private sealed class RenderFrame(JsonSchemaNode node, string className, int listDepth)
    {
        internal JsonSchemaNode Node { get; } = node;

        internal string ClassName { get; } = className;

        /// <summary>这个节点在被组装的注解里已经套了几层 <c>list[</c>（见 <see cref="MaxListNesting"/>）。</summary>
        internal int ListDepth { get; } = listDepth;

        internal FramePhase Phase { get; set; }

        internal FrameKind Kind { get; set; }

        /// <summary>TypedDict 帧要回读的那个节点（收尾时要用 <c>required</c> 与开放性）。</summary>
        internal JsonSchemaNode? Shape { get; set; }

        internal List<(JsonSchemaNode Node, string ClassName, int ListDepth)> Children { get; set; } = [];

        internal int ChildIndex { get; set; }

        /// <summary>孩子回填的**骨架**（不是文本：见 <see cref="TypeText"/>）。</summary>
        internal List<TypeText> ChildTexts { get; } = [];

        internal List<(string Name, JsonSchemaNode Node)> Entries { get; set; } = [];

        internal string? Allocated { get; set; }
    }

    /// <summary>把一棵节点映成一个 Python 类型表达式，同时收集类声明与 <c>typing</c> 符号。</summary>
    /// <param name="schema">原始 schema 树（断言前）。</param>
    /// <param name="className">对象节点该用的类名基；空串表示"无上下文入口"。</param>
    /// <param name="state">穿线的状态。</param>
    /// <returns>类型表达式。</returns>
    private static string RenderType(object? schema, string className, RenderState state)
    {
        var frames = new List<RenderFrame>();
        TypeText? result = null;
        try
        {
            // 先把**整棵树**断言一次，之后一律信任它：与 TS 投影在同一个进程边界上的契约一致。
            // 不支持或畸形的 schema 在这里就抛（还没发出任何文本），退化成 `Any`——
            // TS 那边的 `unknown` 的 Python 对应物。
            var root = JsonSchemaGuard.AssertSupportedJsonSchema(schema);
            frames.Add(new RenderFrame(root, className, 0));

            void Finish(TypeText type)
            {
                frames.RemoveAt(frames.Count - 1);
                if (frames.Count == 0)
                {
                    result = type;
                }
                else
                {
                    frames[^1].ChildTexts.Add(type);
                }
            }

            while (frames.Count > 0)
            {
                var frame = frames[^1];
                if (frame.Phase == FramePhase.Children)
                {
                    if (frame.ChildIndex < frame.Children.Count)
                    {
                        var child = frame.Children[frame.ChildIndex];
                        frame.ChildIndex++;
                        frames.Add(new RenderFrame(child.Node, child.ClassName, child.ListDepth));
                        continue;
                    }

                    switch (frame.Kind)
                    {
                        case FrameKind.OneOf:
                            // 只搭骨架、不拼文本：见 `TypeText` 的备注（浅的链拼了也看不出问题，
                            // 10 万层那种才是这条判据的题目）。
                            Finish(new JoinText([.. frame.ChildTexts]));
                            continue;
                        case FrameKind.Array:
                            // `list[A | B]` 在 Python 里不需要括号；数组帧永远只排一个孩子。
                            Finish(new PrefixText(
                                "list[",
                                frame.ChildTexts.Count > 0 ? frame.ChildTexts[0] : new LeafText(Any),
                                "]"));
                            continue;
                        case FrameKind.TypedDict:
                            FinishTypedDict(frame, state, Finish);
                            continue;
                        default:
                            Finish(new LeafText(Any));
                            continue;
                    }
                }

                frame.Phase = FramePhase.Children;
                var node = frame.Node;
                if (node.TryRead("oneOf", out var branches))
                {
                    frame.Kind = FrameKind.OneOf;
                    var list = ReadNodes(branches);
                    frame.Children =
                    [
                        .. list.Select((branch, index) => (
                            branch,
                            ChildClassName(frame.ClassName, (index + 1).ToString(CultureInfo.InvariantCulture)),
                            frame.ListDepth)),
                    ];
                    continue;
                }

                if (!node.TryRead("type", out var typeValue) || typeValue is not string type)
                {
                    state.Typing.Add(Any);
                    Finish(new LeafText(Any));
                    continue;
                }

                switch (type)
                {
                    case JsonSchemaTypes.String:
                        Finish(new LeafText(RenderConstrainedScalar(node, "str", state)));
                        continue;
                    case JsonSchemaTypes.Number:
                        Finish(new LeafText(RenderConstrainedScalar(node, "float", state)));
                        continue;
                    case JsonSchemaTypes.Integer:
                        Finish(new LeafText(RenderConstrainedScalar(node, "int", state)));
                        continue;
                    case JsonSchemaTypes.Boolean:
                        Finish(new LeafText(RenderConstrainedScalar(node, "bool", state)));
                        continue;
                    case JsonSchemaTypes.Null:
                        Finish(new LeafText("None"));
                        continue;
                    case JsonSchemaTypes.Array:
                    {
                        if (!node.TryRead("items", out var items))
                        {
                            state.Typing.Add(Any);
                            Finish(new LeafText("list[Any]"));
                            continue;
                        }

                        // 过了 MaxListNesting 再加一个 `list[` 会把注解推过 CPython 的
                        // 开放括号上限，让整段 SDK 无法解析，所以链在这里退化——
                        // 两种都是不可用的注解，而这一种是合法 Python。
                        if (frame.ListDepth >= MaxListNesting)
                        {
                            state.Typing.Add(Any);
                            Finish(new LeafText(Any));
                            continue;
                        }

                        frame.Kind = FrameKind.Array;
                        frame.Children = [(JsonSchemaNode.FromRaw(items), frame.ClassName, frame.ListDepth + 1)];
                        continue;
                    }

                    case JsonSchemaTypes.Object:
                    {
                        // 缺席的 `properties` 是**空属性表**（与值校验、TS 投影同一读法），
                        // 不是"未知形状"；开放还是封闭在下面判。
                        var entries = ReadEntries(node.TryRead("properties", out var properties) ? properties : null);

                        // 空 `className` 是无上下文入口的标记：没有命名上下文可声明，退化。
                        // 这里读的是**调用**传进来的那个 className，不是 frame.ClassName——
                        // 标记属于整趟走法，而帧会传播派生名（无上下文根上的 oneOf 分支拿到的
                        // 是下标派生的名字 `1`，那不是合法标识符，会写出 `class 1(TypedDict):`）。
                        // 一个不是合法 Python 属性的字段名无法写成类语法的 TypedDict 字段，
                        // 所以这种对象整体退化；前双下划线且非 dunder 的名字（`__token`）会在
                        // 类语法里被**改名改编**（`_ClassName__token`），描述的就不是注册的那个
                        // JSON 键了——同样按"写不出来的字段名"处理。
                        if (className.Length == 0 || !entries.All(entry => IsExpressibleFieldName(entry.Name)))
                        {
                            state.Typing.Add(Any);
                            Finish(new LeafText(DictOfAny));
                            continue;
                        }

                        // 开放的**空**对象是任意 dict；封闭的空对象声明一个空 TypedDict，
                        // 让"不接受任何键"这件事活到 SDK 里。
                        if (entries.Count == 0 && !IsClosed(node))
                        {
                            state.Typing.Add(Any);
                            Finish(new LeafText(DictOfAny));
                            continue;
                        }

                        frame.Kind = FrameKind.TypedDict;
                        frame.Shape = node;
                        frame.Allocated = AllocateClassName(frame.ClassName, state);
                        state.Typing.Add("TypedDict");
                        frame.Entries = entries;

                        // 字段注解是它自己的一行逻辑行，所以嵌套从 1 重新开始——
                        // 那 1 层预留给可选字段的 `NotRequired[…]`（必填字段同样从 1 起，
                        // 为了统一，代价是白花一层可表示的深度）。
                        frame.Children =
                        [
                            .. entries.Select(entry => (
                                entry.Node,
                                ChildClassName(frame.Allocated!, CamelCase(entry.Name)),
                                1)),
                        ];
                        continue;
                    }

                    default:
                        state.Typing.Add(Any);
                        Finish(new LeafText(Any));
                        continue;
                }
            }

            return result is { } text ? Materialize(text) : Any;
        }
        catch (Exception)
        {
            // 校验失败（还没发出任何文本），或某条不可达的内部不变式被触发。两种都退化成
            // `Any`，而不是让提示词组装崩掉——TS 那边 `unknown` 兜底的对应物。
            state.Typing.Add(Any);
            return Any;
        }
    }

    /// <summary>TypedDict 帧的收尾：先发字段，再把整个类推给 <see cref="RenderState.Classes"/>。</summary>
    /// <param name="frame">TypedDict 帧。</param>
    /// <param name="state">穿线的状态。</param>
    /// <param name="finish">往父帧回填的那个闭包。</param>
    private static void FinishTypedDict(RenderFrame frame, RenderState state, Action<TypeText> finish)
    {
        var node = frame.Shape!;
        var name = frame.Allocated!;
        var required = RequiredNames(node);
        var lines = new List<string> { $"class {name}(TypedDict):" };
        for (var index = 0; index < frame.Entries.Count; index++)
        {
            var (field, fieldSchema) = frame.Entries[index];
            var fieldType = Materialize(frame.ChildTexts[index]);
            if (Describe(fieldSchema) is { } description)
            {
                lines.Add($"{Pad(1)}# {description}");
            }

            if (required.Contains(field))
            {
                lines.Add($"{Pad(1)}{field}: {fieldType}");
            }
            else
            {
                state.Typing.Add("NotRequired");
                lines.Add($"{Pad(1)}{field}: NotRequired[{fieldType}]");
            }
        }

        // TypedDict 语法表达不了开放性，所以开放对象在带内说明：注解本来就是建议性的，
        // 而 ptc 模式不发原生 schema，这一行是模型能看到的**唯一**"允许额外键"的信号。
        if (!IsClosed(node))
        {
            lines.Add($"{Pad(1)}# Additional keys beyond those declared are allowed.");
        }

        // 封闭的空对象也要一个类体（`pass`）才是合法 Python；声明的"空"才是信息。
        if (lines.Count == 1)
        {
            lines.Add($"{Pad(1)}pass");
        }

        state.Classes.Add(string.Join("\n", lines));
        finish(new LeafText(name));
    }

    /// <summary>把已校验的标量 <c>const</c>/<c>enum</c> 渲染成 <c>Literal[…]</c>，否则退回宽类型。</summary>
    /// <param name="node">标量节点。</param>
    /// <param name="broad">宽类型文本。</param>
    /// <param name="state">穿线的状态。</param>
    /// <returns>类型文本。</returns>
    /// <remarks>
    /// <b>故意偏离 PEP 586</b>（它把 <c>Literal</c> 的参数限制成 int/bool/str/bytes/enum/None）：
    /// 非整数的数字 <c>const</c> 会发出 float 字面量 <c>Literal[1.5]</c>，严格检查器会拒。
    /// 无害——这段桩只是提示文本，唯一要求是能解析——而保留精确值能把约束讲给模型。
    /// </remarks>
    private static string RenderConstrainedScalar(JsonSchemaNode node, string broad, RenderState state)
    {
        if (node.TryRead("const", out var constant))
        {
            state.Typing.Add("Literal");
            return $"Literal[{PyScalar(constant)}]";
        }

        if (node.TryRead("enum", out var options))
        {
            state.Typing.Add("Literal");
            return $"Literal[{string.Join(", ", ReadValues(options).Select(PyScalar))}]";
        }

        return broad;
    }

    /// <summary>把一个已校验的标量渲染成 Python 字面量文本。</summary>
    /// <param name="value">标量值。</param>
    /// <returns>Python 字面量。</returns>
    /// <remarks>
    /// <para>
    /// <c>null</c> 到不了这里：<c>null</c> 类型直接渲染成 <c>None</c>，而统一校验器在
    /// 其余每一种标量类型上都拒绝为 <c>null</c> 的 <c>const</c>/<c>enum</c>。
    /// </para>
    /// <para>
    /// <b>超出安全范围的整数取 <c>BigInt</c> 的数字，而不是 <c>String</c>。</b> Python 整数是
    /// 任意精度，所以发出的数字**就是**模型编程所依据的值；而 <c>String</c> 可能给出与那个
    /// double 不同的整数（<c>2 ** 60</c> 打印的是取整后的 <c>…847000</c>，不是精确的
    /// <c>…846976</c>）或压根不是整数字面量（<c>1e21</c> 打印 <c>1e+21</c>）。把那个字面量传回去
    /// 还得跨参数边界当一个 JSON number——又变回 double——于是 SDK 会记录一个任何程序都传不进的值。
    /// </para>
    /// <para>
    /// <b><c>JSON.stringify</c> 同时负责"这条路径的输出可解析"。</b> 它盖住两类危险码位
    /// （NUL 之类的 C0 控制字符、以及 D800–DFFF 里未成对的那一半），也盖住专门能破坏这一行的
    /// 那些（裸 <c>"</c> 提前闭合字面量、末尾奇数个反斜杠吃掉闭合引号、裸 LF/CR 提前终止它）。
    /// 这里靠一个巧合：<c>JSON.stringify</c> 能发出的每一种转义（<c>\"</c> <c>\\</c>
    /// <c>\b</c> <c>\f</c> <c>\n</c> <c>\r</c> <c>\t</c> <c>\uXXXX</c>）**也是** Python 的转义，
    /// 且指同一个字符，所以 <c>Literal[…]</c> 既能解析、也能解回 schema 声明的那个值。
    /// </para>
    /// </remarks>
    private static string PyScalar(object? value) => value switch
    {
        bool flag => flag ? "True" : "False",
        string text => JsText.Quote(text),
        double or float or decimal or sbyte or byte or short or ushort or int or uint or long or ulong
            => PyNumber(ToDouble(value)),
        _ => throw new InvalidOperationException("python literal is not a JSON scalar"),
    };

    /// <summary>数字的 Python 字面量文本。</summary>
    /// <param name="value">已归一成 double 的值（JS 的 number 就只有这一种）。</param>
    /// <returns>字面量文本。</returns>
    /// <remarks>
    /// <b>先归一成 double 再判</b>：上游的 <c>typeof value === 'number'</c> 只有一种数字。
    /// 本仓的原始树里可能出现 <c>long</c>（反序列化者的选择），先折成 double 才是
    /// "这段 JSON 到了 JS 会变成什么"，否则 <c>9,007,199,254,740,993</c> 会发出一串
    /// JS 里根本不存在的数字。
    /// </remarks>
    private static string PyNumber(double value) =>
        double.IsFinite(value) && Math.Floor(value) == value && Math.Abs(value) > 9007199254740991d
            ? new BigInteger(value).ToString(CultureInfo.InvariantCulture)
            : JsNumbers.Format(value);

    /// <summary>把名字折成 Python 类型标识符的一段（CamelCase）。</summary>
    /// <param name="raw">原始的字段名或工具名。</param>
    /// <returns>可以发出的一段类名。</returns>
    /// <remarks>
    /// <para>
    /// 非标识符字符切词、<c>_</c> 也切（它是 <c>XID_Continue</c>，所以切分集合要把名字出来），
    /// 不能起头标识符的首段加 <c>Tool</c> 前缀。Unicode 原样保留，于是 <c>路径</c> 字段产出
    /// 基于 <c>路径</c> 的类名，而不是缩成光秃秃的前缀。
    /// </para>
    /// <para>
    /// <b>结果是 NFKC 归一过的</b>：这些名字是**生成**的、从不与 JSON 键比对，所以归一免费，
    /// 而且让 CPython 编译出来的符号与发出的文本一致——这一点与 <see cref="IsBareIdentifier"/>
    /// 相反（后者必须把不稳定的名字直接拒掉）。<b>归一发生在加前缀之后</b>，
    /// 那正是前缀造成的接缝：<c>Tool</c> ＋ 一个组合记号开头会在那里合成
    /// （<c>U+0301</c> 给出 <c>Tooĺ</c>、<c>U+013A</c>），只归一未加前缀的那部分
    /// 就会发出一个 CPython 编译成别的符号的名字。
    /// </para>
    /// <para>
    /// <b>大小写映射走的是引擎那张表，不是 .NET 的简单映射</b>（见 <see cref="JsCase"/>）。
    /// 这条曾经是一处"已知差异"（<c>U+019B</c> 在 .NET 10 上映射为自身、Node 映射到
    /// <c>U+A7DC</c>）；.NET 11 的 ICU 已到 Unicode 16、单字符那一格自动对齐了，
    /// 而 <c>ﬁ</c>/<c>ß</c> 这类**多字符**展开 .NET 永远不会有——换成生成的表之后
    /// 两类都不再依赖 BCL 的版本。
    /// </para>
    /// </remarks>
    private static string CamelCase(string raw)
    {
        var builder = new StringBuilder(raw.Length);
        foreach (var part in SplitByXidContinue(raw))
        {
            // `UpperFirst` 返回的是**整段**（首字符已大写），对应上游
            // `${part.charAt(0).toUpperCase()}${part.slice(1)}` 那个拼接。
            builder.Append(UpperFirst(part));
        }

        var joined = Nfkc.Apply(builder.ToString());
        var startsWithIdentifier = FirstRune(joined) is { } first && XidProperties.IsXidStart(first);
        return Nfkc.Apply(startsWithIdentifier ? joined : "Tool" + joined);
    }

    /// <summary>按"非 <c>XID_Continue</c> 的一段，或下划线的一段"切词。</summary>
    /// <param name="raw">原始名字。</param>
    /// <returns>非空片段。</returns>
    /// <remarks>
    /// 上游的切分正则是 <c>/[^\p{XID_Continue}]+|_+/u</c>。等价写法是"取极大的
    /// <c>XID_Continue</c> 且非下划线的连段"——两个可选分支之间的空串会被上游的
    /// <c>filter(part =&gt; part.length &gt; 0)</c> 去掉，所以直接不产出空片段即可。
    /// </remarks>
    private static List<string> SplitByXidContinue(string raw)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        foreach (var rune in raw.EnumerateRunes())
        {
            if (rune.Value != '_' && XidProperties.IsXidContinue(rune))
            {
                current.Append(rune.ToString());
            }
            else if (current.Length > 0)
            {
                parts.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            parts.Add(current.ToString());
        }

        return parts;
    }

    /// <summary>把首字符大写（JS 的 <c>charAt(0).toUpperCase()</c>）。</summary>
    /// <param name="part">片段。</param>
    /// <returns>首字符大写后的片段。</returns>
    /// <remarks>
    /// <b>走的是引擎那张全量映射表，不是 <see cref="char.ToUpperInvariant(char)"/>。</b>
    /// 于是 <c>ﬁnd</c> 的类名基是 <c>FInd</c>（<c>ﬁ</c> 展开成两个字符），与上游逐字一致；
    /// 用简单映射会得到 <c>find</c>。JS 的 <c>charAt(0)</c> 取的是**一个 code unit**，
    /// 星平面字符的首个 code unit 是高位代理、单独一个代理没有大写形式（原样返回），
    /// <see cref="JsCase"/> 照办。
    /// </remarks>
    private static string UpperFirst(string part) =>
        part.Length == 0 ? part : JsCase.ToUpper(part[0]) + part[1..];

    /// <summary>名字能否裸写成 Python 标识符（<c>XID</c> 两条 ＋ NFKC 稳定）。</summary>
    /// <param name="name">原始的字段名或工具名。</param>
    /// <returns>可以裸写为真。</returns>
    /// <remarks>
    /// <para>
    /// <b>NFKC 稳定是第二个、独立的条件。</b> CPython 在编译期归一标识符，而 JSON 键按书写比对：
    /// <c>ﬁeld</c> 会被声明成、也只能以 <c>field</c> 抵达，于是 SDK 用一个 harness 从不接受的
    /// 拼法公布一个键，而两个归一到一起的键会塌成一个声明。这些名字走去下标那条路，
    /// 那条路带着它们的原始字节。
    /// </para>
    /// <para>
    /// <b>两条都判在引擎的 Unicode 表上</b>：<see cref="XidProperties"/> 用的是从 Node 生成的
    /// 区间表（Unicode 17.0），两边表版本的偏移就是上游记的那个已知暴露面。
    /// </para>
    /// </remarks>
    private static bool IsBareIdentifier(string name)
    {
        if (name.Length == 0)
        {
            return false;
        }

        var isFirst = true;
        foreach (var rune in name.EnumerateRunes())
        {
            if (isFirst)
            {
                // 上游写的是 `[\p{XID_Start}_]`：下划线属 XID_Continue、**不属** XID_Start。
                if (rune.Value != '_' && !XidProperties.IsXidStart(rune))
                {
                    return false;
                }

                isFirst = false;
            }
            else if (!XidProperties.IsXidContinue(rune))
            {
                return false;
            }
        }

        // 空串，或整串都被 EnumerateRunes 折成替换字符（未成对代理）——后者本来就不是 XID。
        if (isFirst)
        {
            return false;
        }

        return string.Equals(Nfkc.Apply(name), name, StringComparison.Ordinal);
    }

    /// <summary>字段名能否写成类语法的 TypedDict 字段。</summary>
    /// <param name="name">字段名。</param>
    /// <returns>可以写为真。</returns>
    private static bool IsExpressibleFieldName(string name) =>
        IsBareIdentifier(name)
        && !Reserved.Contains(name)
        && !(name.StartsWith("__", StringComparison.Ordinal) && !name.EndsWith("__", StringComparison.Ordinal));

    /// <summary>取第一个码位（空串返回 <see langword="null"/>）。</summary>
    /// <param name="value">文本。</param>
    /// <returns>第一个码位。</returns>
    private static Rune? FirstRune(string value)
    {
        foreach (var rune in value.EnumerateRunes())
        {
            return rune;
        }

        return null;
    }

    /// <summary>把类名基截到 <see cref="MaxClassNameBase"/>。</summary>
    /// <param name="baseName">类名基。</param>
    /// <returns>截断后的基。</returns>
    /// <remarks>
    /// <c>slice</c> 数的是 UTF-16 code unit，所以星平面字符跨在边界上会被切成两半、
    /// 留下一个孤立代理——那不是标识符字符，甚至不是良构文本。丢掉它而不是发出去。
    /// </remarks>
    private static string CapClassNameBase(string baseName) =>
        baseName.Length <= MaxClassNameBase
            ? baseName
            : char.IsHighSurrogate(baseName[MaxClassNameBase - 1])
                ? baseName[..(MaxClassNameBase - 1)]
                : baseName[..MaxClassNameBase];

    /// <summary>从基名分配一个唯一的类名（碰撞时依次加 <c>2</c>、<c>3</c>……）。</summary>
    /// <param name="baseName">基名。</param>
    /// <param name="state">穿线的状态。</param>
    /// <returns>分配到的类名。</returns>
    /// <remarks>
    /// 先截断基名：子类名由**父类已分配的名字**派生（<c>ParentChild</c>），所以一个无界的
    /// 单字段对象链会让每层名字长一个字段、所有名字之和变成 Θ(depth²)。碰撞从逐基名的计数器
    /// 续起，而不是每次从 2 重扫。
    /// </remarks>
    private static string AllocateClassName(string baseName, RenderState state)
    {
        var capped = CapClassNameBase(baseName);
        var name = capped;
        if (state.UsedClassNames.Contains(name))
        {
            var next = state.NextClassCounter.TryGetValue(capped, out var counter) ? counter : 2;
            while (state.UsedClassNames.Contains(capped + next.ToString(CultureInfo.InvariantCulture)))
            {
                next++;
            }

            name = capped + next.ToString(CultureInfo.InvariantCulture);
            state.NextClassCounter[capped] = next + 1;
        }

        state.UsedClassNames.Add(name);
        return name;
    }

    /// <summary>把一段接到父类名基上，并在**传播处**就截断。</summary>
    /// <param name="baseName">父类名基。</param>
    /// <param name="segment">这一段（通常是 CamelCase 过的字段名）。</param>
    /// <returns>子类名基。</returns>
    /// <remarks>
    /// <para>
    /// 在传播处截断（而不是只在分配时）让每层 O(1)：深的 <c>oneOf</c> 或对象链否则会把一个
    /// 越来越长的 ConsString 一路带下去、每层再物化一次（Θ(depth²)）。有界基名加上碰撞计数器
    /// 仍然给出唯一名字。
    /// </para>
    /// <para>
    /// <b>拼接要做 NFKC</b>：两侧各自归一过，拼起来却不一定。一个以 Hangul L jamo 或 LV 音节
    /// 结尾的基名，会与后面 V 或 T jamo 开头的段合成（<c>가</c> ＋ <c>ᆨ</c> 给出 <c>각</c>），
    /// 于是发出的类名与 CPython 编译出的符号不同，而两个字节不同的名字可能塌成一个——
    /// <see cref="RenderState.UsedClassNames"/> 按原始字节去重，看不见它。
    /// 另外两个拼接点不需要：<c>Args</c>/<c>Output</c> 以 <c>A</c>/<c>O</c> 开头，
    /// 分配的序号是数字，都不会向后合成。
    /// </para>
    /// </remarks>
    private static string ChildClassName(string baseName, string segment) =>
        CapClassNameBase(Nfkc.Apply(baseName + segment));

    /// <summary>四个空格一级（PEP 8）。</summary>
    /// <param name="indent">层级。</param>
    /// <returns>缩进前缀。</returns>
    private static string Pad(int indent) => new(' ', indent * 4);

    /// <summary>一个节点的单行描述，或"没有描述"。</summary>
    /// <param name="node">已校验的节点。</param>
    /// <returns>折叠后的描述；缺席或折叠成空时是 <see langword="null"/>。</returns>
    private static string? Describe(JsonSchemaNode node) =>
        node.TryRead("description", out var value) && value is string text ? DescribeText(text) : null;

    /// <summary>把一段描述折叠成一行（折叠空白、转义控制字符与孤立代理）。</summary>
    /// <param name="description">原始描述。</param>
    /// <returns>折叠后的文本；空或只有空白时是 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>只折叠 ECMAScript 的空白</b>（<c>\s</c> ＝ TAB/VT/FF/SP/NBSP/ZWNBSP/Zs ＋ LF/CR/LS/PS），
    /// 所以"空白加一个活下来的控制字符"**不算**没有描述：它折叠成那个字符的可见转义。
    /// ⚠️ 不能用 .NET 的 <c>\s</c>——它含 NEL（U+0085）而不含 U+FEFF，
    /// 两处都会把"该转义"的变成"该折叠"、反之亦然。
    /// </para>
    /// <para>
    /// <b>控制字符发 <c>\xNN</c>、孤立代理发 <c>\uNNNN</c>。</b> CPython 拒绝源码里的 NUL
    /// （<c>source code string cannot contain null bytes</c>，docstring 与注释里一样拒），
    /// 所以一个这样的字节就能让整段 SDK 无法解析——而这段文本是 ptc 模式下模型唯一的工具声明。
    /// 孤立代理则是"UTF-8 编不出来"那一类（<c>UnicodeEncodeError: surrogates not allowed</c>），
    /// 线上的 <c>"\ud800"</c> 转义解出来正是它。
    /// 转义自带的反斜杠由两个消费者原样发出（docstring 那边会再折一次成 Python 源码转义）。
    /// </para>
    /// </remarks>
    private static string? DescribeText(string description)
    {
        var builder = new StringBuilder(description.Length);
        var index = 0;
        while (index < description.Length)
        {
            var character = description[index];
            if (IsEcmaWhitespace(character))
            {
                while (index < description.Length && IsEcmaWhitespace(description[index]))
                {
                    index++;
                }

                builder.Append(' ');
                continue;
            }

            if (character is >= '\u0000' and <= '\u0008'
                or >= '\u000e' and <= '\u001f'
                or >= '\u007f' and <= '\u009f')
            {
                builder.Append("\\x").Append(((int)character).ToString("x2", CultureInfo.InvariantCulture));
                index++;
                continue;
            }

            if (char.IsHighSurrogate(character) && index + 1 < description.Length
                && char.IsLowSurrogate(description[index + 1]))
            {
                // 良构代理对：一个星平面码位，原样保留（表情符号不许被当成"孤立代理"逃掉）。
                builder.Append(character).Append(description[index + 1]);
                index += 2;
                continue;
            }

            if (char.IsSurrogate(character))
            {
                builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                index++;
                continue;
            }

            builder.Append(character);
            index++;
        }

        var collapsed = builder.ToString().Trim(' ');
        return collapsed.Length == 0 ? null : collapsed;
    }

    /// <summary>这个字符属不属于 ECMAScript 的 <c>\s</c>。</summary>
    /// <param name="character">字符。</param>
    /// <returns>属于为真。</returns>
    private static bool IsEcmaWhitespace(char character) =>
        character is '\t' or '\n' or '\v' or '\f' or '\r' or ' '
            or '\u00a0' or '\u1680' or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff'
        || character is >= '\u2000' and <= '\u200a';

    /// <summary>工具描述的一行 docstring，或"没有"。</summary>
    /// <param name="description">描述。</param>
    /// <param name="indent">层级。</param>
    /// <returns>零行或一行。</returns>
    /// <remarks>
    /// 先把反斜杠加倍、再把每个引号转义，于是以 <c>"</c> 结尾或末尾有奇数个反斜杠的描述
    /// 不会与闭合三引号合并（或把它逃掉）——那会让整段生成物语法无效。
    /// </remarks>
    private static List<string> DocLines(object? description, int indent)
    {
        var collapsed = description is string text ? DescribeText(text) : null;
        if (collapsed is null)
        {
            return [];
        }

        var escaped = collapsed
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
        return [Pad(indent) + "\"\"\"" + escaped + "\"\"\""];
    }

    /// <summary>这个对象是不是封闭的（<c>additionalProperties</c> **在场且为 <c>false</c>**）。</summary>
    /// <param name="node">节点。</param>
    /// <returns>封闭为真。</returns>
    /// <remarks>
    /// 判的是"在场且为 <c>false</c>"，不是"读出来是假值"：<c>{ additionalProperties: null }</c>
    /// 与缺席同义（两者都开放），而 <c>{ additionalProperties: false }</c> 才封闭。
    /// </remarks>
    private static bool IsClosed(JsonSchemaNode node) =>
        node.TryRead("additionalProperties", out var value) && value is false;

    /// <summary>读 <c>required</c> 的名字集合（缺席为空集）。</summary>
    /// <param name="node">节点。</param>
    /// <returns>必填名字集合。</returns>
    private static HashSet<string> RequiredNames(JsonSchemaNode node)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (node.TryRead("required", out var value))
        {
            foreach (var item in ReadValues(value))
            {
                if (item is string name)
                {
                    names.Add(name);
                }
            }
        }

        return names;
    }

    /// <summary>把一段值读成节点列表（非数组当空）。</summary>
    /// <param name="value">原始值。</param>
    /// <returns>节点列表。</returns>
    private static List<JsonSchemaNode> ReadNodes(object? value) =>
        [.. ReadValues(value).Select(JsonSchemaNode.FromRaw)];

    /// <summary>把一段值读成"名字 → 节点"的有序表（非容器当空）。</summary>
    /// <param name="value">原始值。</param>
    /// <returns>条目表。</returns>
    private static List<(string Name, JsonSchemaNode Node)> ReadEntries(object? value)
    {
        if (value is not IReadOnlyDictionary<string, object?> map)
        {
            return [];
        }

        return [.. map.Select(pair => (pair.Key, JsonSchemaNode.FromRaw(pair.Value)))];
    }

    /// <summary>把一段值读成数组（非数组当空）。</summary>
    /// <param name="value">原始值。</param>
    /// <returns>元素表。</returns>
    private static List<object?> ReadValues(object? value) =>
        value is IReadOnlyList<object?> list ? [.. list] : [];

    /// <summary>把 JSON 数字归一成 double（JS 的 number 只有这一种）。</summary>
    /// <param name="value">原始值。</param>
    /// <returns>double。</returns>
    private static double ToDouble(object? value) => value switch
    {
        double number => number,
        float single => single,
        decimal exact => (double)exact,
        sbyte or byte or short or ushort or int or uint or long or ulong =>
            Convert.ToDouble(value, CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException("value is not a JSON number"),
    };
}
