namespace Dsh.Tools;

using System.Text;
using Dsh.Ai;

/// <summary>PTC 模式的代码生成：把注册的工具 schema 投影成模型编程所依据的那份 TypeScript SDK 文本。</summary>
/// <remarks>
/// <para>
/// <b>它是 <c>json-schema.ts</c> 的兄弟，不是它的下级。</b> 上游模块头注说得很直：本仓的
/// <c>schemas()</c>（原生 function calling）与本模块（生成的 <c>declare const tools</c> API）
/// 是**同一份存储的两种投影**。于是"这个工具的参数长什么样"只有一处定义，而两种投放方式
/// 各自把它渲染成自己那一侧要的形式——一种是 JSON Schema 对象，一种是 TypeScript 类型文本。
/// </para>
/// <para>
/// <b>两个入口都是纯函数，判据不依赖本仓任何其它子系统。</b> <see cref="JsonSchemaToTs"/>
/// 吃一棵外来 JSON 树、吐一段 TS 类型字面量；<see cref="RenderToolsSdk"/> 吃一组
/// <see cref="ToolSdkSchema"/>、吐整段提示词。没有会话、没有注册表、没有审批面。
/// </para>
/// <para>
/// <b>栈安全是硬要求，不是优化。</b> 上游用显式帧与显式工作栈，理由是 spec 里有一条 5,000 层
/// 嵌套联合的用例。本仓这条纪律更硬：.NET 的栈溢出是**不可捕获**的进程终止，症状是测试宿主
/// 整个消失（报出来是"没有汇总行"，不是"这条用例失败"）。所以 <c>TypeDocument</c> 的展平与
/// schema 的渲染各用一张显式栈，走法照上游逐句移植。
/// </para>
/// <para>
/// <b>⚠️ 它是全函数的一部分：<see cref="JsonSchemaToTs"/> 对任何输入都返回字符串，从不抛。</b>
/// 覆盖在入口上的 <c>try/catch</c> 是契约本身（模型侧拿到的是代码，一次生成失败不该让整轮请求崩），
/// 不是防崩补丁。它的代价是"本文件内部的 bug"也会被咽成 <c>unknown</c>，所以本文件那些
/// <c>InvalidOperationException</c> 的分支必须由判据单独钉住（伪造节点那条路径）。
/// </para>
/// </remarks>
public static class TsTypes
{
    /// <summary>退化值：畸形或不受支持的输入渲染成这个。</summary>
    private const string Unknown = "unknown";

    /// <summary>无约束 JSON 的类型名（本模块自己在文末声明的那个别名）。</summary>
    private const string JsonValue = "JsonValue";

    /// <summary>开放对象：没见过 <c>additionalProperties: false</c> 时的兜底。</summary>
    private const string OpenRecord = "Record<string, JsonValue>";

    /// <summary>封闭空对象。</summary>
    private const string ClosedRecord = "Record<string, never>";

    /// <summary>数组没有 <c>items</c> 时的元素类型。</summary>
    private const string LooseArray = "JsonValue[]";

    /// <summary>文末那行 <c>type JsonValue = …</c> 的正文（逐字，含空格）。</summary>
    private const string JsonValueDeclaration =
        "type JsonValue = null | boolean | number | string | JsonValue[] | { [key: string]: JsonValue }";

    /// <summary>开放对象在交叉类型里的后缀（逐字，含前导空格与 <c>&amp;</c>）。</summary>
    private const string OpenRecordSuffix = " & Record<string, JsonValue>";

    /// <summary>把一棵 schema 投影成 TypeScript 类型字面量。</summary>
    /// <param name="schema">JSON Schema 节点（任意形状；恶意输入退化成 <c>unknown</c>）。</param>
    /// <param name="indent">嵌套对象成员用的缩进层级（两层空格一级）。</param>
    /// <returns>TS 类型文本（带属性的对象是多行）。</returns>
    /// <remarks>
    /// <para>
    /// <b>它先过守卫，再过渲染。</b> 上游的 <c>assertSupportedJsonSchema</c> 是
    /// <c>asserts</c> 谓词：它不改值，只是让渲染层从此信任这棵树。本仓沿用
    /// <see cref="JsonSchemaNode"/> 这层句柄表达同一件事——拿不到句柄就说明没断言过。
    /// </para>
    /// <para>
    /// <b>覆盖的范围与上游逐支相同</b>：五个标量（带 <c>const</c> / <c>enum</c> 约束）、
    /// <c>oneOf</c>、有/无 <c>items</c> 的数组、空/非空对象、开/闭对象，以及"什么约束都没有"
    /// 的注解 schema。
    /// </para>
    /// </remarks>
    public static string JsonSchemaToTs(object? schema, int indent = 0)
    {
        try
        {
            var node = JsonSchemaGuard.AssertSupportedJsonSchema(schema);
            return FlattenTypeDocument(RenderSupportedSchema(node, indent));
        }
        catch (Exception)
        {
            // 上游是 `catch { return 'unknown' }`：**任何**失败都退化。断言失败、容器实现会抛、
            // 以及本文件内部的构造错误，在这里是同一个结局。这条宽泛不是偷懒，见类型备注最后一段。
            return Unknown;
        }
    }

    /// <summary>渲染整段 <c>tools:sdk</c> 提示词：固定说明 ＋ 一份覆盖全部工具的 <c>declare const tools</c>。</summary>
    /// <param name="schemas">要声明的工具（调用方已排除 <c>run_code</c> 自己）。</param>
    /// <param name="programFormat">运行期语法：函数体可以 <c>return</c>，REPL 打印。</param>
    /// <returns>整段文本。</returns>
    /// <remarks>
    /// <para>
    /// <b>确定性是契约：工具按名字的字典序输出，于是同一组工具产出逐字节相同的文本。</b>
    /// 上游那句注释解释了为什么必须如此：提示词跟着缓存走，同一组工具产出两种字节序会让
    /// 前缀缓存整个失效。
    /// </para>
    /// <para>
    /// <b>⚠️ 排序必须**稳定**。</b> 上游的 <c>[...schemas].sort(…)</c> 在 V8 里是稳定排序
    /// （ES2019 起规范要求），于是"同名不同 schema"的两条按**入参顺序**渲染。本仓用
    /// <see cref="Enumerable.OrderBy{TSource, TKey}(IEnumerable{TSource}, Func{TSource, TKey}, IComparer{TKey}?)"/>
    /// 而不是 <c>List.Sort</c>：后者是不稳定排序（内省排序），而它的不稳定性在 ≤16 个元素时
    /// **恰好**不显形——那种"夹具规模刚好绕过问题"的绿是本节最容易踩的一格。
    /// </para>
    /// <para>
    /// <b>名字相等的两条在真实调用里不会出现</b>：调用方那张"可见能力"表是按名字建的映射，
    /// 输入天然不带重复。稳定性在这里是"输入越界时也别抖"的兜底。
    /// </para>
    /// </remarks>
    public static string RenderToolsSdk(
        IReadOnlyList<ToolSdkSchema> schemas,
        SdkProgramFormat programFormat = SdkProgramFormat.FunctionBody)
    {
        ArgumentNullException.ThrowIfNull(schemas);

        var sorted = schemas.OrderBy(static schema => schema.Name, StringComparer.Ordinal).ToArray();
        var argsMembers = new List<string>();
        var outputMembers = new List<string>();
        foreach (var schema in sorted)
        {
            argsMembers.AddRange(DocLines(schema.Description, 1));

            // ⚠️ 参数与输出都走 `.Raw`：本仓的 `JsonSchemaNode` 是**断言之后的句柄**，
            // 不再是那棵原始树。直接把句柄喂给 `JsonSchemaToTs` 会被判成"不是 schema 对象"，
            // 于是每一个工具的参数都静默退化成 `unknown`——一条全绿的灾难。
            argsMembers.Add($"{Pad(1)}{RenderKey(schema.Name)}: {JsonSchemaToTs(schema.Parameters.Raw, 1)};");
            outputMembers.Add($"{Pad(1)}{RenderKey(schema.Name)}: {JsonSchemaToTs(schema.Output.Raw, 1)};");
        }

        var argsMap = $"interface ToolArgsMap {{{(argsMembers.Count > 0 ? "\n" + string.Join("\n", argsMembers) + "\n" : string.Empty)}}}";
        var outputMap = $"interface ToolOutputMap {{{(outputMembers.Count > 0 ? "\n" + string.Join("\n", outputMembers) + "\n" : string.Empty)}}}";

        // 五段之间空一行。逐字照上游：`ToolCallError` 与 `tools` 的声明各是三行/两行，
        // 而 `ToolName` 是一行——把它们拼成同一个列表而不是一串 `+=`，顺序才读得出来。
        var declaration = string.Join(
            "\n\n",
            argsMap,
            outputMap,
            "type ToolName = keyof ToolOutputMap",
            string.Join(
                "\n",
                """declare class ToolCallError extends Error {""",
                """  readonly name: "ToolCallError";""",
                "  readonly toolName: ToolName;",
                "}"),
            string.Join(
                "\n",
                "declare const tools: {",
                "  [K in ToolName]: (args: ToolArgsMap[K]) => Promise<ToolOutputMap[K]>;",
                "}"));

        return string.Concat(
            RenderSdkInstructions(programFormat),
            RenderBashExample(sorted, programFormat),
            "\n\n",
            RenderSdkProgramInstructions(programFormat),
            "\n\n```ts\n",
            JsonValueDeclaration,
            "\n\n",
            declaration,
            "\n```");
    }

    // ── 文档树：可组合的类型文本 ──────────────────────────────────────────────

    /// <summary>一份可组合类型文档里的一段：一段字面文本，或另一个文档。</summary>
    /// <remarks>
    /// <para>
    /// <b>它为什么是 C# 15 的联合（与 §190 的判定标准对照）。</b> 上游的
    /// <c>readonly (string | TypeDocument)[]</c> 就是一个**封闭的两支判别集**：一段文本要么是
    /// 字面量、要么是嵌套文档，没有第三种，而展平函数必须逐支处理。写成联合之后，
    /// "将来多了一种段"是 <c>CS8509</c>，而不是展平循环里的一次静默跳过。
    /// </para>
    /// <para>
    /// <b>与同一个工程里的 <see cref="SchemaRenderFrame"/> 恰好相反。</b> 帧是"一台状态机的一步"
    /// （同一帧跨相位共享聚合状态，见类型备注），所以它是可变记录；而这里是一个值属于封闭的一组
    /// 事例，所以它是联合。同一张判据的两面，同一份文件里各一处。
    /// </para>
    /// </remarks>
    private union DocumentPart(string, TypeDocument);

    /// <summary>一份能"先攒后拼"的类型文本，避免每次嵌套都做一次字符串拼接。</summary>
    /// <param name="parts">段的序列。</param>
    /// <param name="containsUnionOrIntersection">这一段文本里有没有顶层 <c>|</c> / <c>&amp;</c>（数组元素要加括号）。</param>
    /// <remarks>
    /// <b>那个布尔是为什么需要这棵树。</b> 上游的注释叫它 "legacy array-parenthesization test"：
    /// 数组元素若是联合（<c>"x" | "y"</c>）就必须写成 <c>("x" | "y")[]</c>，否则 <c>[]</c> 只绑最后一支。
    /// 判据是"孩子文档里有没有顶层联合"，于是孩子必须先成形——这就是"先攒后拼"的全部理由。
    /// </remarks>
    private sealed class TypeDocument(IReadOnlyList<DocumentPart> parts, bool containsUnionOrIntersection)
    {
        /// <summary>段的序列（顺序即输出顺序）。</summary>
        internal IReadOnlyList<DocumentPart> Parts { get; } = parts;

        /// <summary>这一段文本里有没有顶层 <c>|</c> / <c>&amp;</c>。</summary>
        internal bool ContainsUnionOrIntersection { get; } = containsUnionOrIntersection;
    }

    /// <summary>由已捕获的段组装一份文档，并顺手判出"有没有顶层联合"。</summary>
    /// <param name="parts">段。</param>
    /// <returns>文档。</returns>
    private static TypeDocument TypeDocumentFrom(IReadOnlyList<DocumentPart> parts)
    {
        var contains = false;
        foreach (var part in parts)
        {
            contains = part switch
            {
                // 字面量段自己扫一遍：`" | "` 这种分隔符与 `)[]` 这种后缀都会被扫到，
                // 但只有含 `|` / `&` 的才算，而这正是上游 `part.includes` 的判据。
                string text => text.Contains('|', StringComparison.Ordinal)
                    || text.Contains('&', StringComparison.Ordinal),
                TypeDocument document => document.ContainsUnionOrIntersection,

                // 联合的默认值是"没有内容"。压进一个空段是本文件的构造错误，不是数据问题。
                null => throw new InvalidOperationException("type document part has no content"),
            };

            if (contains)
            {
                break;
            }
        }

        return new TypeDocument(parts, contains);
    }

    /// <summary>建一份小文档，不必在每个调用点先造一个数组。</summary>
    /// <param name="parts">段。</param>
    /// <returns>文档。</returns>
    /// <remarks>
    /// <b>名字不叫 <c>TypeDocument</c>（上游叫 <c>typeDocument</c>）。</b> 本仓的嵌套类就叫
    /// <c>TypeDocument</c>，成员与类型同名会让"这个词指的是哪一个"取决于上下文，读起来正是
    /// 最容易出事的地方。
    /// </remarks>
    private static TypeDocument Doc(params DocumentPart[] parts) => TypeDocumentFrom(parts);

    /// <summary>用显式工作栈展平一份文档。</summary>
    /// <param name="document">根文档。</param>
    /// <returns>拼好的文本。</returns>
    /// <remarks>
    /// <b>显式栈而不是递归</b>：5,000 层嵌套联合就是 5,000 层文档，递归版在 .NET 上是
    /// 不可捕获的栈溢出。倒着压、正着出，顺序即声明顺序。
    /// </remarks>
    private static string FlattenTypeDocument(TypeDocument document)
    {
        var chunks = new List<string>();
        var tasks = new Stack<DocumentPart>();
        tasks.Push(document);

        while (tasks.Count > 0)
        {
            _ = tasks.Pop() switch
            {
                string text => AppendChunk(chunks, text),
                TypeDocument nested => PushParts(tasks, nested),
                null => throw new InvalidOperationException("type document part has no content"),
            };
        }

        return string.Concat(chunks);
    }

    private static bool AppendChunk(List<string> chunks, string text)
    {
        chunks.Add(text);
        return true;
    }

    private static bool PushParts(Stack<DocumentPart> tasks, TypeDocument document)
    {
        for (var index = document.Parts.Count - 1; index >= 0; index--)
        {
            tasks.Push(document.Parts[index]);
        }

        return true;
    }

    // ── schema → 类型文本：一台显式帧的状态机 ────────────────────────────────

    /// <summary>一帧的相位：还没读这一层的关键字 / 正在跑孩子。</summary>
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

        /// <summary><c>oneOf</c>：用 <c> | </c> 连起各支。</summary>
        OneOf,

        /// <summary>数组：给元素类型补 <c>[]</c>，必要时加括号。</summary>
        Array,

        /// <summary>对象：把各属性的行拼成 <c>{ … }</c>，再决定要不要交叉开放记录。</summary>
        Object,
    }

    /// <summary>一趟渲染里的一帧。</summary>
    /// <remarks>
    /// <para>
    /// <b>它**不是**联合（同一个工程里的 <see cref="DocumentPart"/> 是）。</b>
    /// 判据是 §190 那条：这里是"一台状态机的一步"——同一帧先处于 <see cref="FramePhase.Start"/>、
    /// 再处于 <see cref="FramePhase.Children"/>，两种相位共享同一份聚合状态（排好的孩子、
    /// 跑到第几个、已收到的文档、对象的属性清单）。改成三种帧类型的联合，就得在相位切换时
    /// 把状态搬来搬去，而搬错一格的表现是"少一个属性"或"缩进多两层"——都是绿着的错。
    /// </para>
    /// <para>
    /// <b>字段可变，而且必须是。</b> 上游是一个 <c>let frame</c> ＋ 就地赋值；这条走法之所以
    /// 能不用递归，靠的就是"回到同一帧继续"。
    /// </para>
    /// </remarks>
    private sealed class SchemaRenderFrame
    {
        internal SchemaRenderFrame(JsonSchemaNode node, int indent)
        {
            Node = node;
            Indent = indent;
        }

        /// <summary>这一层的 schema 节点（可能只是原始子树，不是断言入口给的句柄）。</summary>
        internal JsonSchemaNode Node { get; }

        /// <summary>这一层的缩进层级。</summary>
        internal int Indent { get; }

        /// <summary>当前相位。</summary>
        internal FramePhase Phase { get; set; } = FramePhase.Start;

        /// <summary>收尾方式（在 <see cref="FramePhase.Start"/> 里决定）。</summary>
        internal FrameKind Kind { get; set; } = FrameKind.None;

        /// <summary>排好队的孩子。</summary>
        internal List<(JsonSchemaNode Node, int Indent)> Children { get; set; } = [];

        /// <summary>下一个要跑的孩子。</summary>
        internal int ChildIndex { get; set; }

        /// <summary>已经收到的孩子文档（与 <see cref="Children"/> 一一对应）。</summary>
        internal List<TypeDocument> ChildDocuments { get; set; } = [];

        /// <summary>对象帧的属性清单（名字与子节点，顺序即声明序）。</summary>
        internal List<(string Name, JsonSchemaNode Node)> Entries { get; set; } = [];
    }

    /// <summary>把一棵已断言的 schema 渲染成可组合文档，不使用调用栈。</summary>
    /// <param name="schema">已断言的节点。</param>
    /// <param name="indent">根的缩进层级。</param>
    /// <returns>文档。</returns>
    private static TypeDocument RenderSupportedSchema(JsonSchemaNode schema, int indent)
    {
        var frames = new List<SchemaRenderFrame> { new(schema, indent) };
        TypeDocument? rootDocument = null;

        // 一条文档回到"现在的栈顶"：没有栈顶就是根的结论，否则进父亲的孩子清单。
        void Finish(TypeDocument document)
        {
            frames.RemoveAt(frames.Count - 1);
            if (frames.Count == 0)
            {
                rootDocument = document;
                return;
            }

            frames[^1].ChildDocuments.Add(document);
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
                    frames.Add(new SchemaRenderFrame(child.Node, child.Indent));
                    continue;
                }

                if (frame.Kind == FrameKind.OneOf)
                {
                    var parts = new List<DocumentPart>();
                    for (var index = 0; index < frame.ChildDocuments.Count; index++)
                    {
                        if (index > 0)
                        {
                            parts.Add(" | ");
                        }

                        parts.Add(frame.ChildDocuments[index]);
                    }

                    Finish(TypeDocumentFrom(parts));
                    continue;
                }

                if (frame.Kind == FrameKind.Array)
                {
                    if (frame.ChildDocuments.Count == 0)
                    {
                        throw new InvalidOperationException("missing array item type");
                    }

                    var item = frame.ChildDocuments[0];

                    // 联合做元素必须加括号：`"x" | "y"[]` 只让 `[]` 绑最后一支。
                    Finish(item.ContainsUnionOrIntersection ? Doc("(", item, ")[]") : Doc(item, "[]"));
                    continue;
                }

                Finish(FinishObjectFrame(frame));
                continue;
            }

            // ── Start：读这一层的关键字 ──────────────────────────────────────
            var node = frame.Node;
            if (node.Has("oneOf"))
            {
                if (!node.TryRead("oneOf", out var rawBranches)
                    || !JsonSchemaGuard.TryReadArray(rawBranches, out var branches))
                {
                    // 断言过的 schema 里 oneOf 必定是至少两支的数组。走到这儿说明句柄来自
                    // `FromRaw`——本文件构造错了，不是数据问题，直接抛（再往上被入口咽成 unknown）。
                    throw new InvalidOperationException("oneOf is not an array on an asserted schema");
                }

                frame.Kind = FrameKind.OneOf;
                frame.Children = [.. branches.Select(branch => (JsonSchemaNode.FromRaw(branch), frame.Indent))];
                frame.ChildIndex = 0;
                frame.ChildDocuments = [];
                frame.Phase = FramePhase.Children;
                continue;
            }

            if (!node.TryRead("type", out var declaredType) || declaredType is not string typeName)
            {
                // 注解构成的 schema（含 `{}`）：无约束 JSON。
                Finish(Doc(JsonValue));
                continue;
            }

            switch (typeName)
            {
                case JsonSchemaTypes.String:
                case JsonSchemaTypes.Number:
                case JsonSchemaTypes.Integer:
                case JsonSchemaTypes.Boolean:
                case JsonSchemaTypes.Null:
                    Finish(Doc(RenderConstrainedScalar(node, typeName)));
                    break;

                case JsonSchemaTypes.Array:
                    if (!node.TryRead("items", out var rawItems))
                    {
                        Finish(Doc(LooseArray));
                        break;
                    }

                    frame.Kind = FrameKind.Array;
                    frame.Children = [(JsonSchemaNode.FromRaw(rawItems), frame.Indent)];
                    frame.ChildIndex = 0;
                    frame.ChildDocuments = [];
                    frame.Phase = FramePhase.Children;
                    break;

                case JsonSchemaTypes.Object:
                {
                    var open = !IsClosedObject(node);
                    var entries = ReadEntries(node);
                    if (entries.Count == 0)
                    {
                        // 空对象不分"声明了空 properties"与"根本没声明"：两者都是"没有任何已知键"，
                        // 差别只在开闭上，而开闭正是这一个三元表达式的全部内容。
                        Finish(Doc(open ? OpenRecord : ClosedRecord));
                        break;
                    }

                    frame.Kind = FrameKind.Object;
                    frame.Entries = entries;
                    frame.Children = [.. entries.Select(entry => (entry.Node, frame.Indent + 1))];
                    frame.ChildIndex = 0;
                    frame.ChildDocuments = [];
                    frame.Phase = FramePhase.Children;
                    break;
                }

                default:
                    // 七种类型之外的 type：只有伪造节点能走到这里（守卫的 `assertNever` 兜底）。
                    // 上游在这里也退化成 unknown，而不是抛——它已经被入口的 try 包住了。
                    Finish(Doc(Unknown));
                    break;
            }
        }

        // 每个根帧都以 Finish 或抛出结束；这一行是"全函数"的兜底，与上游同一位置。
        return rootDocument ?? Doc(Unknown);
    }

    /// <summary>对象帧的收尾：拼各属性的行，再决定要不要交叉开放记录。</summary>
    /// <param name="frame">当前帧。</param>
    /// <returns>这一层的文档。</returns>
    private static TypeDocument FinishObjectFrame(SchemaRenderFrame frame)
    {
        var required = RequiredNames(frame.Node);
        var parts = new List<DocumentPart> { "{" };
        for (var index = 0; index < frame.Entries.Count; index++)
        {
            if (index >= frame.ChildDocuments.Count)
            {
                throw new InvalidOperationException("missing object property type");
            }

            var (name, property) = frame.Entries[index];
            var child = frame.ChildDocuments[index];
            var description = property.TryRead("description", out var declaredDescription) ? declaredDescription : null;

            // 属性上的 JSDoc 在前、属性行在后：模型的读法是"先看这句人话，再看类型"。
            foreach (var line in DocLines(description, frame.Indent + 1))
            {
                parts.Add("\n");
                parts.Add(line);
            }

            parts.Add("\n");
            parts.Add($"{Pad(frame.Indent + 1)}{RenderKey(name)}{(required.Contains(name) ? string.Empty : "?")}: ");
            parts.Add(child);
            parts.Add(";");
        }

        parts.Add("\n");
        parts.Add($"{Pad(frame.Indent)}}}");

        var declared = TypeDocumentFrom(parts);
        return IsClosedObject(frame.Node) ? declared : Doc(declared, OpenRecordSuffix);
    }

    // ── 内部：标量、键名、缩进、文档 ──────────────────────────────────────────

    /// <summary>渲染一个已校验的标量 <c>const</c> / <c>enum</c>；没有约束就退回宽类型。</summary>
    /// <param name="node">标量节点。</param>
    /// <param name="typeName">声明的类型名。</param>
    /// <returns>TS 类型文本。</returns>
    /// <remarks>
    /// <b><c>integer</c> 的宽类型是 <c>number</c>。</b> TypeScript 没有整数类型，只有
    /// <c>number</c>——而 <c>const: 2</c> 与 <c>enum: [1, 2]</c> 仍然渲染成字面量类型，
    /// 那是这一层唯一的"约束真的进了类型"的地方。
    /// </remarks>
    private static string RenderConstrainedScalar(JsonSchemaNode node, string typeName)
    {
        var broad = typeName == JsonSchemaTypes.Integer ? "number" : typeName;
        if (node.TryRead("const", out var constant))
        {
            return JsonSchemaGuard.RenderJsonScalar(constant);
        }

        if (node.TryRead("enum", out var rawEnum) && JsonSchemaGuard.TryReadArray(rawEnum, out var entries))
        {
            return string.Join(" | ", entries.Select(JsonSchemaGuard.RenderJsonScalar));
        }

        return broad;
    }

    /// <summary>渲染一个对象键：合法标识符裸写，其余加引号。</summary>
    /// <param name="name">键名。</param>
    /// <returns>TS 里能当键用的文本。</returns>
    /// <remarks>
    /// <para>
    /// <b>引号而不是转义或别名。</b> 上游的注释说"every name stays reachable, no aliasing"：
    /// <c>tools["my-mcp.tool"]</c> 与它声明的名字一模一样，于是模型读到的是同一个词。
    /// </para>
    /// <para>
    /// <b>⚠️ 本仓逐字符扫描，不用正则。</b> 上游是 <c>/^[A-Za-z_$][A-Za-z0-9_$]*$/</c>；照抄到
    /// .NET 会中一个隐蔽的招：<b>.NET 的 <c>$</c> 还匹配末尾换行之前的位置</b>，于是 <c>"a\n"</c>
    /// 会被判成合法标识符、裸写成一个跨行的键——产出的是非法 TS，而症状是模型侧一个看不懂的
    /// 语法错。写成扫描之后这一格在结构上就不存在了。登记见 <c>C278</c>。
    /// </para>
    /// </remarks>
    private static string RenderKey(string name) => IsBareIdentifier(name) ? name : JsText.Quote(name);

    /// <summary>是不是一个能裸写的 TypeScript 标识符。</summary>
    /// <param name="name">键名。</param>
    /// <returns>能裸写为真。</returns>
    private static bool IsBareIdentifier(string name)
    {
        if (name.Length == 0 || !IsIdentifierStart(name[0]))
        {
            return false;
        }

        for (var index = 1; index < name.Length; index++)
        {
            if (!IsIdentifierPart(name[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsIdentifierStart(char c) =>
        c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_' or '$';

    private static bool IsIdentifierPart(char c) => IsIdentifierStart(c) || c is >= '0' and <= '9';

    /// <summary>一层缩进的前缀（两级空格）。</summary>
    /// <param name="indent">层级。</param>
    /// <returns>前缀。</returns>
    private static string Pad(int indent) => new(' ', indent * 2);

    /// <summary>把一个 schema <c>description</c> 渲染成一行 JSDoc；没有描述就没有行。</summary>
    /// <param name="description">原始注解值。</param>
    /// <param name="indent">层级。</param>
    /// <returns>零行或一行。</returns>
    /// <remarks>
    /// <para>
    /// <b>两件事：压成一行、逃掉注释闭合符。</b> 前者让文档稳定（schema 描述里的换行不该
    /// 让生成的接口多几行）；后者是安全边界——描述里出现 <c>*/</c> 就能提前终止 JSDoc，
    /// 后面剩的文本会变成**代码**。上游把它换成 <c>*\/</c>，在 TS 注释里与原文等价，在解析器眼里
    /// 不再是闭合符。
    /// </para>
    /// <para>
    /// <b>非字符串的描述当没有。</b> 上游判 <c>typeof description !== 'string'</c>；守卫已经
    /// 保证描述是字符串，但这一层同时也吃原始子树，于是照抄这条判断。
    /// </para>
    /// </remarks>
    private static IReadOnlyList<string> DocLines(object? description, int indent)
    {
        if (description is not string text || text.Length == 0)
        {
            return [];
        }

        return [$"{Pad(indent)}/** {CollapseWhitespace(text).Replace("*/", "*\\/", StringComparison.Ordinal)} */"];
    }

    /// <summary>复现 <c>text.replace(/\s+/g, ' ').trim()</c>。</summary>
    /// <param name="text">输入。</param>
    /// <returns>压成一行、无首尾空白的文本。</returns>
    /// <remarks>
    /// <b>一遍扫描同时做完两件事。</b> 空白集合走 <see cref="JsText.IsWhitespace"/>（JS 的
    /// <c>\s</c>，与 <see cref="char.IsWhiteSpace(char)"/> 在四个字符上分歧）；行首的空白因为
    /// "还没有内容"而被吞掉、行尾的空白因为"没有下一个非空白"而不再补——这正是
    /// <c>replace</c> ＋ <c>trim</c> 两遍的净效果。
    /// </remarks>
    private static string CollapseWhitespace(string text)
    {
        var builder = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var c in text)
        {
            if (JsText.IsWhitespace(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>节点是不是<b>显式关闭</b>的对象（<c>additionalProperties: false</c>）。</summary>
    /// <param name="node">节点。</param>
    /// <returns>关闭为真。</returns>
    /// <remarks>
    /// <b>只有字面量 <see langword="false"/> 算关闭。</b> 缺席、<see langword="true"/>、
    /// <c>null</c>（伪造节点）都算开放。这一格是 <c>C004</c> 的直接后果：JS 的
    /// <c>!== false</c> 与本仓"不是 false"在值域上不同，而不同的那一格恰好在伪造路径上。
    /// </remarks>
    private static bool IsClosedObject(JsonSchemaNode node) =>
        node.TryRead("additionalProperties", out var value) && value is false;

    /// <summary>读 <c>properties</c>；不是记录时按空处理。</summary>
    /// <param name="node">节点。</param>
    /// <returns>属性名到子树的映射。</returns>
    /// <remarks>
    /// <b>不是记录时按空处理，而不是抛。</b> 上游是 <c>node.properties ?? {}</c> ＋
    /// <c>Object.entries</c>：<c>properties: 7</c> 在 JS 里被 <c>Object.entries</c> 读成空表，
    /// 于是渲染出 <c>Record&lt;string, JsonValue&gt;</c>——但那条路径在 `jsonSchemaToTs` 里到不了
    /// （守卫先拒），只有直接调 <see cref="RenderSupportedSchema"/> 才可能撞上。
    /// </remarks>
    private static IReadOnlyDictionary<string, object?> ReadProperties(JsonSchemaNode node) =>
        node.TryRead("properties", out var raw) && raw is IReadOnlyDictionary<string, object?> properties
            ? properties
            : NoProperties;

    /// <summary>空属性表（缺席与"不是记录"共用的兜底）。</summary>
    private static IReadOnlyDictionary<string, object?> NoProperties { get; } =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>把 <c>properties</c> 读成"名字 ＋ 子节点"的有序表。</summary>
    /// <param name="node">对象节点。</param>
    /// <returns>按声明序排列的属性。</returns>
    /// <remarks>
    /// <b>顺序是判据。</b> 生成的接口按 <c>properties</c> 的枚举序排属性，而本仓的
    /// <c>IReadOnlyDictionary</c> 在"只插入不删除"时就是插入序——于是作者写 schema 的顺序
    /// 就是模型读到类型的顺序。<c>Object.entries</c> 在上游给的是同一个保证。
    /// </remarks>
    private static List<(string Name, JsonSchemaNode Node)> ReadEntries(JsonSchemaNode node)
    {
        var properties = ReadProperties(node);
        var entries = new List<(string Name, JsonSchemaNode Node)>(properties.Count);
        foreach (var (name, child) in properties)
        {
            entries.Add((name, JsonSchemaNode.FromRaw(child)));
        }

        return entries;
    }

    /// <summary>读 <c>required</c> 的名字集合。</summary>
    /// <param name="node">节点。</param>
    /// <returns>必填名字。</returns>
    /// <remarks>
    /// <b>用集合而不是列表</b>（上游 <c>new Set(node.required)</c>）：后面是逐属性的
    /// <c>has</c> 查询，列表会让这张输出变成二次方。顺序在这里不重要——输出顺序由
    /// <c>properties</c> 的声明序决定，必填只决定有没有那个 <c>?</c>。
    /// </remarks>
    private static HashSet<string> RequiredNames(JsonSchemaNode node)
    {
        var required = new HashSet<string>(StringComparer.Ordinal);
        if (!node.TryRead("required", out var raw) || !JsonSchemaGuard.TryReadArray(raw, out var names))
        {
            return required;
        }

        foreach (var name in names)
        {
            if (name is string text)
            {
                required.Add(text);
            }
        }

        return required;
    }

    // ── 提示词里那几段固定文案 ────────────────────────────────────────────────

    /// <summary>渲染"怎么写 <c>run_code</c> 的代码"那一段。</summary>
    /// <param name="programFormat">运行期语法。</param>
    /// <returns>整段文本（无尾随换行）。</returns>
    /// <remarks>
    /// <b>两种语法只有一句不同。</b> 函数体那条要把"可擦除语法"的约束讲清楚
    /// （<c>enum</c> 与 namespace 不可擦除，代码是**去类型后**执行的），REPL 那条不需要。
    /// 这一句是判据：模型写 <c>enum</c> 会整段跑不起来。
    /// </remarks>
    private static string RenderSdkInstructions(SdkProgramFormat programFormat)
    {
        var programDescription = programFormat == SdkProgramFormat.FunctionBody
            ? "the body of an async TypeScript function (erasable syntax only — no `enum` or namespaces; type annotations are advisory, the code runs type-stripped)"
            : "the program to execute";

        return $$"""
            ## Writing code for run_code

            `run_code` takes two required arguments: `code`, {{programDescription}}, and `description`, a short summary of what the program does. The declarations below are SDK bindings for this program. A declaration does not make its name a directly callable tool; only names supplied as separate tool schemas may be called directly.
            """;
    }

    /// <summary>渲染"程序内部怎么调工具、怎么出结果"那一段。</summary>
    /// <param name="programFormat">运行期语法。</param>
    /// <returns>整段文本（无尾随换行）。</returns>
    private static string RenderSdkProgramInstructions(SdkProgramFormat programFormat)
    {
        var outputInstruction = programFormat == SdkProgramFormat.FunctionBody
            ? "Emit results with `return` and/or `console.log(...)`. Only what you print or return is program output."
            : "Only values emitted as program output enter the conversation.";

        return $$"""
            Inside the program:

            - Call tools as `await tools.name(args)` — quoted access for exotic names: `tools["my-tool"](args)`. Every call resolves to the tool's typed canonical JSON value. Tool arguments must be lossless JSON.
            - A FAILED tool call rejects with `ToolCallError`, whose `toolName` identifies the failed tool and whose `message` is human-readable — `try/catch` it to handle and continue.
            - Independent read-only calls MAY overlap under `Promise.all` (safe calls run concurrently; mutating calls run alone, in submission order). Sequence dependent work with `await`.
            - {{outputInstruction}} A successful tool result containing an image is attached after the run so you can inspect it on the next step; every other intermediate result stays out of the conversation, so extract just what you need.

            Program-only SDK bindings:
            """;
    }

    /// <summary>渲染那个 <c>bash</c> 例子——但只在例子真的满足声明时才渲染。</summary>
    /// <param name="schemas">已排序的工具。</param>
    /// <param name="programFormat">运行期语法。</param>
    /// <returns>空串，或"空格开头"的那一段。</returns>
    /// <remarks>
    /// <para>
    /// <b>这个函数存在的理由是"不许给出一个会失败的例子"。</b> 例子里的字面量
    /// （<c>'pwd'</c>、<c>'Show current directory'</c>）是写死的，而 <c>bash</c> 的参数 schema
    /// 是调用方给的：一旦 schema 声明了 <c>const: 'date'</c> 或额外必填 <c>cwd</c>，
    /// 写死的例子就成了"照着抄必被拒"的陷阱。于是这里逐条核对，任何一条不满足就整段不出现。
    /// </para>
    /// <para>
    /// <b>返回的那段以空格开头</b>：它要接在上一段正文的句号后面，成为同一段的续句。
    /// </para>
    /// </remarks>
    private static string RenderBashExample(IReadOnlyList<ToolSdkSchema> schemas, SdkProgramFormat programFormat)
    {
        var bash = schemas.FirstOrDefault(static schema => string.Equals(schema.Name, "bash", StringComparison.Ordinal));
        if (bash is null)
        {
            return string.Empty;
        }

        var parameters = bash.Parameters;
        if (!parameters.TryRead("type", out var declaredType)
            || declaredType is not string typeName
            || !string.Equals(typeName, JsonSchemaTypes.Object, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        var required = parameters.TryRead("required", out var rawRequired)
            && JsonSchemaGuard.TryReadArray(rawRequired, out var names)
                ? names
                : [];
        foreach (var name in required)
        {
            if (name is not string text
                || (!string.Equals(text, "command", StringComparison.Ordinal)
                    && !string.Equals(text, "description", StringComparison.Ordinal)))
            {
                return string.Empty;
            }
        }

        if (!AcceptsExampleString(parameters, "command", "pwd"))
        {
            return string.Empty;
        }

        var needsDescription = required.Any(static name =>
            name is string text && string.Equals(text, "description", StringComparison.Ordinal));
        if (needsDescription && !AcceptsExampleString(parameters, "description", "Show current directory"))
        {
            return string.Empty;
        }

        var description = needsDescription ? "description: 'Show current directory', " : string.Empty;
        var program = programFormat == SdkProgramFormat.FunctionBody
            ? $"return await tools.bash({{ {description}command: 'pwd' }})"
            : $"console.log(await tools.bash({{ {description}command: 'pwd' }}))";

        return " When no separate `bash` schema is supplied, invoke a declared `bash` binding inside `run_code`:"
            + "\n\n"
            + $$"""`run_code({ code: "{{program}}", description: "Show current directory" })`""";
    }

    /// <summary>某个字符串参数是否接受那个写死的字面量。</summary>
    /// <param name="parameters">参数根节点。</param>
    /// <param name="property">属性名。</param>
    /// <param name="value">例子里的字面量。</param>
    /// <returns>接受为真。</returns>
    /// <remarks>
    /// <b>三条都要过</b>（上游的 <c>&amp;&amp;</c>）：类型是 <c>string</c>；没有 <c>const</c>
    /// 或 <c>const</c> 恰好是这个值；没有 <c>enum</c> 或 <c>enum</c> 含这个值。缺一条就会让
    /// 例子"看起来对、抄下去被拒"。
    /// </remarks>
    private static bool AcceptsExampleString(JsonSchemaNode parameters, string property, string value)
    {
        if (!ReadProperties(parameters).TryGetValue(property, out var raw))
        {
            return false;
        }

        var schema = JsonSchemaNode.FromRaw(raw);
        if (!schema.TryRead("type", out var declaredType)
            || declaredType is not string typeName
            || !string.Equals(typeName, JsonSchemaTypes.String, StringComparison.Ordinal))
        {
            return false;
        }

        if (schema.TryRead("const", out var constant)
            && (constant is not string constantText || !string.Equals(constantText, value, StringComparison.Ordinal)))
        {
            return false;
        }

        return !schema.TryRead("enum", out var rawEnum)
            || (JsonSchemaGuard.TryReadArray(rawEnum, out var entries)
                && entries.Any(entry => entry is string text && string.Equals(text, value, StringComparison.Ordinal)));
    }
}

/// <summary>PTC 程序用哪种运行期语法。</summary>
/// <remarks>
/// <para>
/// <b>为什么是 <c>enum</c> 而不是 C# 15 的 <c>union</c>。</b> 上游的类型是
/// <c>'function-body' | 'repl'</c>——一个**封闭的取值集**，两支都不带载荷，而本仓这三处分支
/// 各自只读这个值。§190 那条判据问的是"一个值属于封闭的一组事例**类型**吗"；这里是"一个开关
/// 只可能取两个值吗"，对应物是枚举。写成两个 <c>record</c> 再加一个联合，会让调用点为了传一个
/// 开关而构造对象。
/// </para>
/// <para>
/// <b>但它仍然是封闭的。</b> 加第三种语法时，所有 <c>switch</c> 都还是那两臂，编译器不会报警——
/// 这条风险由判据兜住：三段不同的文案各有一条用例，而它们都是按这个枚举分派的。
/// </para>
/// </remarks>
public enum SdkProgramFormat
{
    /// <summary>程序是 async 函数体，用 <c>return</c> 出结果。</summary>
    FunctionBody,

    /// <summary>程序是 REPL 语句，打印什么就出什么。</summary>
    Repl,
}

/// <summary>PTC 投影用的工具声明：模型面对的参数 schema 加上规范化的输出 schema。</summary>
/// <param name="Name">工具名（也是 <c>tools</c> 上的键）。</param>
/// <param name="Description">工具描述（渲染成 <c>ToolArgsMap</c> 里那条 JSDoc）。</param>
/// <param name="Parameters">参数 schema。</param>
/// <param name="Output">工具绑定返回的规范化值的 schema。</param>
/// <remarks>
/// <para>
/// <b>它对应上游的 <c>ToolSdkSchema extends ToolSchema</c>，但字段类型有两处不同。</b>
/// 上游的 <c>parameters</c> 是 <c>Record&lt;string, unknown&gt;</c>——因为 <c>ToolSchema</c>
/// 住在 llm 包里，而那个包不能命名 <c>JsonSchemaNode</c>（会反向依赖工具层）。本仓的两层
/// 同在一处，于是**两者都是断言过的句柄**，而 <c>.Raw</c> 只在使用点出现一次。
/// 这不是"少抄了一个类型"：上游那个 <c>as JsonSchemaNode</c> 强转在 <c>renderBashExample</c>
/// 里就有一个（<c>bash.parameters as JsonSchemaNode</c>），强转失败后读到的是
/// <c>undefined.type</c>——本仓用句柄把这条歧义消掉了。登记见 <c>C279</c>。
/// </para>
/// <para>
/// <b>不复用 <c>Dsh.Ai.ToolSchema</c>。</b> 它是 <c>sealed record</c>，且带
/// <c>DeferLoading</c> 这个与本投影无关的字段。上游把 <c>ToolSdkSchema</c> 写成
/// <c>extends</c> 是为了让"注册表里的那条声明"直接能投出去；本仓的那条声明在
/// <c>index.ts</c> 落地时再来做适配——那是"整块等"里的事，不是这里凭空捏一个共同基类。
/// </para>
/// </remarks>
public sealed record ToolSdkSchema(
    string Name,
    string Description,
    JsonSchemaNode Parameters,
    JsonSchemaNode Output);
