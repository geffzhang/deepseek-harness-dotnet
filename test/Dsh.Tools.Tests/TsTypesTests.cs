namespace Dsh.Tools.Tests;

/// <summary>
/// PTC 的 TypeScript SDK 投影（上游 <c>packages/core/tools/tests/ts-types.spec.ts</c>，**13 个 <c>it</c>**）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游那 13 条全部 1:1 落地，因为一条都没落空。</b> 这个模块是纯投影：输入一棵 JSON 树、
/// 输出一段文本，没有任何"要一个真代理"的部分，所以类型级推理、<c>expectTypeOf</c> 这类
/// 在上一个文件里整体不存在的用例，这里一条也没有。
/// </para>
/// <para>
/// <b>多钉四条，都是"上游写着但没人看着"或"本仓换实现才出现"的格子：</b>
/// ① <c>renderKey</c> 的标识符判定（上游用正则，本仓逐字符扫描——照抄正则会中
/// <b>.NET 的 <c>$</c> 匹配末尾换行</b>那个坑）；② 排序的**稳定性**（上游的 <c>.sort</c> 稳定，
/// 而 <c>List.Sort</c> 不稳定、且 ≤16 个元素时**恰好**不显形）；③ 描述折叠成一行
/// （上游只钉了注释逃逸，没钉 <c>\s+</c> → 空格那一半）；④ "工具的参数 schema 不合规"时
/// <see cref="TsTypes.RenderToolsSdk"/> 退化而不抛（上游只钉了 <c>jsonSchemaToTs</c> 的全函数性）。
/// </para>
/// <para>
/// <b>⚠️ 上游第 12 条的后半句在本仓是哑的。</b> <c>renderToolsSdk([bash, bash])</c> 连调两次
/// 比相等——同一份输入走同一段代码，除非它读时钟，否则恒等。这里把那一格换成有牙齿的形式：
/// 20 条同名不同描述的工具，输出顺序必须等于入参顺序（不稳定排序在这个规模上会翻车）。
/// </para>
/// </remarks>
public sealed class TsTypesTests
{
    // ── 1 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void MapsEveryUnifiedSchemaConstruct()
    {
        // 上游那张 21 行表格逐行照抄：每一行都是"一个受支持的构造 → 它该产出的 TS 文本"。
        var cases = new (object? Schema, string Expected)[]
        {
            (Schema(("type", "string")), "string"),
            (Schema(("type", "number")), "number"),
            (Schema(("type", "integer")), "number"),
            (Schema(("type", "boolean")), "boolean"),
            (Schema(("type", "null")), "null"),
            (Schema(("type", "string"), ("enum", new object?[] { "a", "b" })), "\"a\" | \"b\""),
            (Schema(("type", "number"), ("enum", new object?[] { 1, 2 })), "1 | 2"),
            (Schema(("type", "integer"), ("const", 2)), "2"),
            (Schema(("type", "boolean"), ("const", true)), "true"),
            (Schema(("type", "null"), ("const", null)), "null"),

            // `const` 压过 `enum`：两支都在时取更窄的那一支。
            (Schema(("type", "string"), ("enum", new object?[] { "a", "b" }), ("const", "a")), "\"a\""),
            (
                Schema(("oneOf", new object?[] { Schema(("type", "string")), Schema(("type", "null")) })),
                "string | null"),
            (Schema(("type", "array"), ("items", Schema(("type", "number")))), "number[]"),

            // 联合做数组元素要加括号，否则 `[]` 只绑最后一支。
            (
                Schema(("type", "array"), ("items", Schema(("type", "string"), ("enum", new object?[] { "x", "y" })))),
                "(\"x\" | \"y\")[]"),
            (Schema(("type", "array")), "JsonValue[]"),
            (Schema(("type", "object")), "Record<string, JsonValue>"),
            (Schema(("type", "object"), ("additionalProperties", false)), "Record<string, never>"),
            (Schema(("type", "object"), ("properties", Schema())), "Record<string, JsonValue>"),
            (
                Schema(("type", "object"), ("properties", Schema()), ("additionalProperties", false)),
                "Record<string, never>"),

            // 闭合对象：没有 `& Record<…>` 后缀。
            (
                Schema(
                    ("type", "object"),
                    ("additionalProperties", false),
                    ("properties", Schema(
                        ("id", Schema(("type", "integer"))),
                        ("label", Schema(("type", "string"))))),
                    ("required", new object?[] { "id" })),
                "{\n  id: number;\n  label?: string;\n}"),

            // 注解构成的 schema（`{}`）是"无约束 JSON"的标准写法。
            (Schema(), "JsonValue"),
        };

        foreach (var (schema, expected) in cases)
        {
            Assert.Equal(expected, TsTypes.JsonSchemaToTs(schema));
        }
    }

    // ── 2 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void RendersObjectsWithRequiredOptionalKeysNestedShapesAndPerPropertyDocs()
    {
        // 走**作者面**编译：这条用例判的是"作者写的 `required: true` 与 `description` 一路
        // 活到生成的接口里"，那是两层协作的结果，直接手写原始 schema 会把上半层绕掉。
        var schema = AuthorSchema.CompileParameterSpec(Schema(
            ("path", Schema(("type", "string"), ("required", true), ("description", "Absolute file path"))),
            ("limit", Schema(("type", "number"))),
            ("opts", Schema(
                ("type", "object"),
                ("additionalProperties", true),
                ("properties", Schema(("deep", Schema(("type", "boolean"), ("required", true)))))))));

        string[] expected =
        [
            "{",
            "  /** Absolute file path */",
            "  path: string;",
            "  limit?: number;",
            "  opts?: {",
            "    deep: boolean;",
            "  } & Record<string, JsonValue>;",
            "} & Record<string, JsonValue>",
        ];

        Assert.Equal(string.Join("\n", expected), TsTypes.JsonSchemaToTs(schema.Raw));
    }

    // ── 3 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void IsTotalUnsupportedOrHostileConstructsDegradeToUnknownAndNeverThrow()
    {
        object?[] hostile =
        [
            null,
            42,
            "string-schema",
            Schema(("oneOf", new object?[] { Schema(("type", "string")) })),
            Schema(("$ref", "#/defs/x")),
            Schema(("type", "object"), ("properties", 7)),
            Schema(("type", "object"), ("properties", Schema(("bad", Schema(("$ref", "x")))))),
            Schema(("type", "string"), ("enum", new object?[] { 1, 2 })),
            Schema(("type", "string"), ("enum", Array.Empty<object?>())),
        ];

        foreach (var schema in hostile)
        {
            // 正对照的替身：不是"返回了 unknown"，而是"**没有抛**"。两件事都要判——
            // 只判后者会让"抛了但被外层咽掉"看起来一样绿。
            Assert.Null(Record.Exception(() => TsTypes.JsonSchemaToTs(schema)));
        }

        Assert.Equal("unknown", TsTypes.JsonSchemaToTs(Schema(("oneOf", Array.Empty<object?>()))));
        Assert.Equal("unknown", TsTypes.JsonSchemaToTs(Schema(("type", "object"), ("properties", 7))));
        Assert.Equal(
            "unknown",
            TsTypes.JsonSchemaToTs(Schema(
                ("type", "object"),
                ("properties", Schema(("bad", Schema(("$ref", "x"))))),
                ("required", new object?[] { "bad" }))));
        Assert.Equal("unknown", TsTypes.JsonSchemaToTs(Schema(("type", "string"), ("enum", new object?[] { 1, 2 }))));
        Assert.Equal("unknown", TsTypes.JsonSchemaToTs(Schema(("type", "string"), ("enum", Array.Empty<object?>()))));
        Assert.Equal(
            "unknown",
            TsTypes.JsonSchemaToTs(Schema(
                ("type", "object"),
                ("properties", Schema(("a", Schema(("type", "string"))))),
                ("required", new object?[] { 7 }))));
        Assert.Equal(
            "unknown",
            TsTypes.JsonSchemaToTs(Schema(("type", "object"), ("properties", Schema(("weird", 42))))));
    }

    // ── 4 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void EscapesACommentCloserInsideADescriptionSoTheGeneratedJsDocCannotEndEarly()
    {
        var rendered = TsTypes.JsonSchemaToTs(Schema(
            ("type", "object"),
            ("properties", Schema(
                ("glob", Schema(("type", "string"), ("description", "a pattern like packages/*/tool-*/ over here")))))));

        // 正反对成对：不是"出现了 `*\/`"，而是"原来的 `*/` 不再以闭合符的形式出现"。
        // 夹具里**两处** `*/`（`packages/*/` 与 `tool-*/`），于是这条同时钉住"替换是全局的"。
        Assert.DoesNotContain("packages/*/tool-*/ over", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("tool-*/ over", rendered, StringComparison.Ordinal);
        Assert.Contains("tool-*\\/ over", rendered, StringComparison.Ordinal);
        Assert.Contains("/** a pattern like packages/*\\/tool-*\\/ over here */", rendered, StringComparison.Ordinal);
    }

    // ── 5 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void RendersDeeplyNestedUnionsWithoutUsingTheCallStack()
    {
        var depth = 5_000;
        object? schema = Schema(("type", "string"));
        for (var index = 0; index < depth; index++)
        {
            schema = Schema(("oneOf", new object?[] { schema, Schema(("type", "null")) }));
        }

        var rendered = TsTypes.JsonSchemaToTs(schema);

        // ⚠️ 这一条一旦写成递归，症状不是"失败"而是**测试宿主整个消失**（.NET 的栈溢出
        // 不可捕获）。所以长度这一句必须留：它是"确实走完全部 5,000 层"的唯一证据。
        Assert.StartsWith("string | null", rendered, StringComparison.Ordinal);
        Assert.Equal("string".Length + (depth * " | null".Length), rendered.Length);
    }

    // ── 6 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void DeclaresEveryToolInLexicographicOrderWithQuotedKeysForExoticNames()
    {
        var text = TsTypes.RenderToolsSdk([Exotic(), Bash()]);

        Assert.Contains("interface ToolArgsMap {", text, StringComparison.Ordinal);
        Assert.Contains("interface ToolOutputMap {", text, StringComparison.Ordinal);
        Assert.Contains("type ToolName = keyof ToolOutputMap", text, StringComparison.Ordinal);
        Assert.Contains("declare class ToolCallError extends Error", text, StringComparison.Ordinal);
        Assert.Contains("readonly toolName: ToolName;", text, StringComparison.Ordinal);
        Assert.Contains("declare const tools: {", text, StringComparison.Ordinal);
        Assert.Contains("type JsonValue = null | boolean | number | string", text, StringComparison.Ordinal);

        // 入参是 [exotic, bash]，输出必须已经按名字排过序。
        Assert.True(text.IndexOf("bash: {", StringComparison.Ordinal) > 0, "没有渲染出 bash 的参数对象类型");
        Assert.Contains("\"my-mcp.tool\":", text, StringComparison.Ordinal);
        Assert.True(
            text.IndexOf("bash:", StringComparison.Ordinal) < text.IndexOf("\"my-mcp.tool\":", StringComparison.Ordinal),
            "工具没有按名字的字典序输出");

        // ⚠️ 参数面必须**单独**钉住。上面那条 `bash: {` 是**双闸门**：bash 的输出本身就是对象，
        // 于是 `ToolOutputMap` 里也有同样的两个词 ⇒ 把参数渲染改成"不取 `.Raw`"（每个参数都
        // 退化成 `unknown`）时，那条断言照样绿。实测就是这么绿的（§193 M15 第一轮）。
        // 下面这一句只可能由 `ToolArgsMap` 产出，它是"参数类型真的在"的唯一落点。
        Assert.Contains(
            "  bash: {\n    command: string;\n    description: string;\n  } & Record<string, JsonValue>;",
            text,
            StringComparison.Ordinal);
        Assert.DoesNotContain("  bash: unknown;", text, StringComparison.Ordinal);
        Assert.Contains("exitCode: number;", text, StringComparison.Ordinal);
        Assert.Contains("\"my-mcp.tool\": string[];", text, StringComparison.Ordinal);
        Assert.Contains("[K in ToolName]: (args: ToolArgsMap[K]) => Promise<ToolOutputMap[K]>;", text, StringComparison.Ordinal);
        Assert.Contains("/** Run a shell command. */", text, StringComparison.Ordinal);

        // 模型照着做的那几句固定文案。
        Assert.Contains("and `description`, a short summary of what the program does", text, StringComparison.Ordinal);
        Assert.Contains("rejects with `ToolCallError`", text, StringComparison.Ordinal);
        Assert.Contains("MAY overlap under `Promise.all`", text, StringComparison.Ordinal);
        Assert.Contains("lossless JSON", text, StringComparison.Ordinal);
    }

    // ── 7 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void ListsTheProgramBeforeItsDescription()
    {
        var text = TsTypes.RenderToolsSdk([Bash()]);

        Assert.Contains("`code`", text, StringComparison.Ordinal);
        Assert.Contains("`description`", text, StringComparison.Ordinal);

        // 顺序是判据：`run_code` 的两个实参里 `code` 在前。上游把这一句的语序也钉住了，
        // 因为模型照着这句话的顺序写实参。
        Assert.Contains("two required arguments: `code`", text, StringComparison.Ordinal);
    }

    // ── 8 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void KeepsGeneratedBindingsInsideARunCodeProgram()
    {
        var text = TsTypes.RenderToolsSdk([Bash()]);

        Assert.Contains("A declaration does not make its name a directly callable tool", text, StringComparison.Ordinal);
        Assert.Contains("only names supplied as separate tool schemas may be called directly", text, StringComparison.Ordinal);
        Assert.Contains(
            "`run_code({ code: \"return await tools.bash({ description: 'Show current directory', command: 'pwd' })\", "
            + "description: \"Show current directory\" })`",
            text,
            StringComparison.Ordinal);
        Assert.Contains("Program-only SDK bindings:", text, StringComparison.Ordinal);

        // 负对照：声明**不是**"可以直接调用的工具清单"。
        Assert.DoesNotContain("The available tools:", text, StringComparison.Ordinal);
    }

    // ── 9 ────────────────────────────────────────────────────────────────────

    [Fact]
    public void KeepsReplOutputSyntaxDistinctFromFunctionBodies()
    {
        var text = TsTypes.RenderToolsSdk([Bash()], SdkProgramFormat.Repl);

        Assert.Contains("run_code({ code: \"console.log(await tools.bash(", text, StringComparison.Ordinal);
        Assert.DoesNotContain("return await tools.bash(", text, StringComparison.Ordinal);
        Assert.DoesNotContain("the body of an async TypeScript function", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Emit results with `return`", text, StringComparison.Ordinal);
    }

    // ── 10 ───────────────────────────────────────────────────────────────────

    [Fact]
    public void OnlyShowsABashExampleAcceptedByTheDeclaredBinding()
    {
        // 没有 `bash` 这一支 ⇒ 整段不出现。
        Assert.DoesNotContain("tools.bash(", TsTypes.RenderToolsSdk([Exotic()]), StringComparison.Ordinal);

        // 只声明 `command` ⇒ 例子不带 `description:`。
        var commandOnly = Bash() with
        {
            Parameters = AuthorSchema.CompileParameterSpec(Schema(
                ("command", Schema(("type", "string"), ("required", true))))),
        };
        Assert.Contains("tools.bash({ command: 'pwd' })", TsTypes.RenderToolsSdk([commandOnly]), StringComparison.Ordinal);

        // 多一个必填 `cwd` ⇒ 写死的例子满足不了，整段不出现。
        var incompatible = Bash() with
        {
            Parameters = AuthorSchema.CompileParameterSpec(Schema(
                ("command", Schema(("type", "string"), ("required", true))),
                ("cwd", Schema(("type", "string"), ("required", true))))),
        };
        Assert.DoesNotContain("tools.bash(", TsTypes.RenderToolsSdk([incompatible]), StringComparison.Ordinal);

        object?[] rejected =
        [
            Schema(("type", "string")),
            Schema(("type", "object"), ("properties", Schema())),
            Schema(("type", "object"), ("properties", Schema(("command", Schema(("type", "number")))))),
            Schema(("type", "object"), ("properties", Schema(("command", Schema(("type", "string"), ("const", "date")))))),
            Schema(("type", "object"), ("properties", Schema(("command", Schema(("type", "string"), ("enum", new object?[] { "date" })))))),
            Schema(
                ("type", "object"),
                ("properties", Schema(
                    ("command", Schema(("type", "string"))),
                    ("description", Schema(("type", "number"))))),
                ("required", new object?[] { "command", "description" })),
        ];
        foreach (var schema in rejected)
        {
            Assert.DoesNotContain("tools.bash(", TsTypes.RenderToolsSdk([WithParameters(schema)]), StringComparison.Ordinal);
        }

        // 正对照：`const` 与 `enum` **恰好**接受这个字面量时，例子必须出现。
        var constrained = WithParameters(Schema(
            ("type", "object"),
            ("properties", Schema(("command", Schema(("type", "string"), ("const", "pwd"), ("enum", new object?[] { "pwd" })))))));
        Assert.Contains("tools.bash({ command: 'pwd' })", TsTypes.RenderToolsSdk([constrained]), StringComparison.Ordinal);
    }

    // ── 11 ───────────────────────────────────────────────────────────────────

    [Fact]
    public void UsesAReturnedResultInFunctionBodyMode()
    {
        var text = TsTypes.RenderToolsSdk([Bash()]);

        Assert.Contains("return await tools.bash(", text, StringComparison.Ordinal);
        Assert.Contains("body of an async TypeScript function", text, StringComparison.Ordinal);
        Assert.DoesNotContain("TypeScript REPL statements", text, StringComparison.Ordinal);
    }

    // ── 12 ───────────────────────────────────────────────────────────────────

    [Fact]
    public void IsDeterministicSameToolSetByteIdenticalTextRegardlessOfInputOrder()
    {
        Assert.Equal(TsTypes.RenderToolsSdk([Bash(), Exotic()]), TsTypes.RenderToolsSdk([Exotic(), Bash()]));
    }

    // ── 13 ───────────────────────────────────────────────────────────────────

    [Fact]
    public void RendersAnEmptyDeclarationForAnEmptyToolSet()
    {
        var text = TsTypes.RenderToolsSdk([]);

        Assert.Contains("interface ToolArgsMap {}", text, StringComparison.Ordinal);
        Assert.Contains("interface ToolOutputMap {}", text, StringComparison.Ordinal);

        // 空集时不许留下一个空行——`interface ToolArgsMap {\n}` 与 `{}` 是两个字节串。
        Assert.DoesNotContain("interface ToolArgsMap {\n}", text, StringComparison.Ordinal);
        Assert.DoesNotContain("interface ToolOutputMap {\n}", text, StringComparison.Ordinal);
    }

    // ── 自有 1：键名判定（上游用正则，本仓逐字符扫描） ─────────────────────────

    /// <summary>合法标识符裸写，其余加引号；**末尾换行**那一格是 .NET 正则的坑。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游是 <c>/^[A-Za-z_$][A-Za-z0-9_$]*$/</c>。</b> 照抄到 .NET 会中一个隐蔽的招：
    /// <b>.NET 的 <c>$</c> 还匹配"末尾换行之前"的位置</b>（JS 的 <c>$</c> 不）。于是
    /// <c>"glob\n"</c> 会被判成合法标识符、裸写成一个跨行的键，产出非法 TS——
    /// 而症状是模型侧一句看不懂的语法错。
    /// </para>
    /// <para>
    /// <b>正反对成对。</b> 既判"该裸写的裸写"，也判"该引号的引号"，还专门判
    /// "裸写形态**不在**输出里"——否则把 <c>RenderKey</c> 改成恒等函数，前一半全绿。
    /// </para>
    /// </remarks>
    [Fact]
    public void RendersKeysBareOnlyWhenTheyAreRealIdentifiers()
    {
        (string Name, string ExpectedKey)[] cases =
        [
            ("bash", "bash"),
            ("_private", "_private"),
            ("$element", "$element"),
            ("a1", "a1"),
            ("9lives", "\"9lives\""),
            (string.Empty, "\"\""),
            ("a b", "\"a b\""),
            ("my-mcp.tool", "\"my-mcp.tool\""),
            ("中文", "\"中文\""),
            ("glob\n", "\"glob\\n\""),
        ];

        foreach (var (name, expectedKey) in cases)
        {
            var text = TsTypes.RenderToolsSdk([Tool(name, Schema(("type", "string")))]);
            Assert.Contains($"  {expectedKey}: string;", text, StringComparison.Ordinal);
        }

        // 末尾换行那一格的反向对照：裸写形态（真的换行）必须**不**出现。
        var trailingNewline = TsTypes.RenderToolsSdk([Tool("glob\n", Schema(("type", "string")))]);
        Assert.DoesNotContain("  glob\n: string;", trailingNewline, StringComparison.Ordinal);
    }

    // ── 自有 2：排序必须稳定 ─────────────────────────────────────────────────

    /// <summary>同名工具按**入参顺序**渲染——判据规模必须超过 16。</summary>
    /// <remarks>
    /// <para>
    /// <b>这条专门打 <c>List.Sort</c>。</b> 它是不稳定排序（内省/快排/插入混合），而它在
    /// **≤16 个元素**时走插入排序、**恰好**稳定——所以 2 条同名工具的用例永远绿，与实现对错无关。
    /// 上游的 <c>[...schemas].sort(…)</c> 在 V8 里是稳定排序（ES2019 起规范要求），
    /// 于是同名两条按入参顺序渲染；本仓用 <c>OrderBy</c> 得到同一个保证。
    /// </para>
    /// <para>
    /// <b>为什么不能只判"文本相同"。</b> 20 条同名工具的**集合**在两种排序下相同；只有顺序不同。
    /// 所以判据读的是"描述出现的先后"，不是"有没有出现"。
    /// </para>
    /// </remarks>
    [Fact]
    public void KeepsEqualNamesInArgumentOrderBecauseTheSortIsStable()
    {
        // 20 > 16：这正是 `List.Sort` 从不稳定区间的入口。
        var tools = Enumerable.Range(0, 20)
            .Select(index => Tool("same", Schema(("type", "string")), $"描述 {index:00}"))
            .ToArray();

        var text = TsTypes.RenderToolsSdk(tools);
        var offsets = tools
            .Select(tool => text.IndexOf($"  /** {tool.Description} */", StringComparison.Ordinal))
            .ToArray();

        Assert.All(offsets, offset => Assert.True(offset >= 0, "有描述没渲染出来"));
        Assert.True(
            offsets.SequenceEqual(offsets.OrderBy(static offset => offset)),
            "同名工具的渲染顺序与入参顺序不同 —— 排序不稳定（或根本没排序）");
    }

    // ── 自有 3：描述折叠 ─────────────────────────────────────────────────────

    /// <summary>描述里的换行/制表/连续空格压成一个空格，首尾空白去掉，然后才逃逸注释闭合符。</summary>
    /// <remarks>
    /// <b>上游是 <c>replace(/\s+/g,' ').trim()</c> 两遍，本仓一遍扫描。</b> 判据里同时有
    /// 三件事：折叠**真的**发生（否则多行描述会让接口多几行）、首尾空白**真的**没了、
    /// 折叠**之后**才逃逸（顺序反了会让 <c>*/</c> 被拆成两段而漏掉）。
    /// </remarks>
    [Fact]
    public void CollapsesADescriptionToOneLineBeforeEscapingTheCommentCloser()
    {
        var text = TsTypes.RenderToolsSdk([
            Tool("bash", Schema(("type", "string")), "\n\t  Run   a  shell\n command.  \n"),
            Tool("weird", Schema(
                ("type", "object"),
                ("properties", Schema(
                    ("glob", Schema(("type", "string"), ("description", "multi\n  line  */  closer"))))))),
        ]);

        Assert.Contains("  /** Run a shell command. */", text, StringComparison.Ordinal);
        Assert.Contains("  /** multi line *\\/ closer */", text, StringComparison.Ordinal);

        // 折叠失败会留下这些形态。
        Assert.DoesNotContain("Run   a", text, StringComparison.Ordinal);
        Assert.DoesNotContain("multi\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/** \n", text, StringComparison.Ordinal);
    }

    // ── 自有 4：工具的参数不合规时退化而不抛 ─────────────────────────────────

    /// <summary>某个工具的参数 schema 落在子集之外时，那一个工具退化成 <c>unknown</c>，其余照常渲染。</summary>
    /// <remarks>
    /// <b>上游的全函数性只落在 <c>jsonSchemaToTs</c> 上，而消费它的是 <c>renderToolsSdk</c>。</b>
    /// 在 C# 里这一点更容易被写坏：<c>JsonSchemaNode</c> 是**断言之后的句柄**，如果把句柄
    /// 直接喂给渲染器而不取 <c>.Raw</c>，每个工具的参数都会静默变成 <c>unknown</c>——
    /// 全绿，而模型拿到的 SDK 里一个参数都没有。所以这条同时钉两件事：退化**发生**在
    /// 那一个工具上（不是整段抛），以及正常工具的**参数类型真的在**。
    /// </remarks>
    [Fact]
    public void DegradesOneUnsupportedToolInsteadOfThrowingTheWholeSection()
    {
        var broken = new ToolSdkSchema(
            "broken",
            "Broken parameters.",
            JsonSchemaNode.FromRaw(Schema(("type", "tuple"))),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));
        // 这一条走的是**原始** JSON Schema（`FromRaw`），所以 `required` 是那个名字数组——
        // 与上面作者面夹具的写法刻意不同，两层的语法各归各的。
        var healthy = Tool(
            "healthy",
            Schema(
                ("type", "object"),
                ("properties", Schema(("id", Schema(("type", "integer"))))),
                ("required", new object?[] { "id" })));

        var text = TsTypes.RenderToolsSdk([broken, healthy]);

        // 坏的那一个：参数与输出都退化。
        Assert.Contains("  broken: unknown;", text, StringComparison.Ordinal);

        // 好的那一个：参数对象**真的**渲染出来了（不是 unknown）。
        Assert.Contains("  healthy: {\n    id: number;\n  } & Record<string, JsonValue>;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("  healthy: unknown;", text, StringComparison.Ordinal);
    }

    // ── 夹具 ─────────────────────────────────────────────────────────────────

    private static ToolSdkSchema Bash() => new(
        "bash",
        "Run a shell command.",
        AuthorSchema.CompileParameterSpec(Schema(
            ("command", Schema(("type", "string"), ("required", true))),
            ("description", Schema(("type", "string"), ("required", true))))),

        // ⚠️ 作者面的对象节点**不是**原始 JSON Schema：`required` 是**属性级**的布尔，
        // 由编译层提升成上一层那个名字数组（§192）。在这里写 `("required", new object?[]{…})`
        // 会被作者面词表拒掉：`schema.required is not supported by the value schema DSL`。
        AuthorSchema.CompileValueSpec(Schema(
            ("type", "object"),
            ("additionalProperties", false),
            ("properties", Schema(("exitCode", Schema(("type", "integer"), ("required", true))))))));

    private static ToolSdkSchema Exotic() => new(
        "my-mcp.tool",
        "Exotic name.",
        AuthorSchema.CompileParameterSpec(Schema()),
        AuthorSchema.CompileValueSpec(Schema(("type", "array"), ("items", Schema(("type", "string"))))));

    private static ToolSdkSchema WithParameters(object? parameters) =>
        Bash() with { Parameters = JsonSchemaNode.FromRaw(parameters) };

    private static ToolSdkSchema Tool(string name, object? parameters, string description = "") => new(
        name,
        description,
        JsonSchemaNode.FromRaw(parameters),
        JsonSchemaNode.FromRaw(Schema(("type", "string"))));

    private static Dictionary<string, object?> Schema(params (string Key, object? Value)[] entries)
    {
        var schema = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            schema[key] = value;
        }

        return schema;
    }
}
