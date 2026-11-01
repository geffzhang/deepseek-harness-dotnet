namespace Dsh.Tools.Tests;

using Dsh.Ai;

/// <summary>
/// PTC 的 Python SDK 投影（上游 <c>packages/core/tools/tests/py-types.spec.ts</c>，**53 个 <c>it</c>**）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一半是 <c>jsonSchemaToPy</c> 的 5 条</b>（上游 <c>describe('jsonSchemaToPy')</c> 整段）。
/// 与 TS 投影同一个姿态：纯投影、全函数，畸形输入退化 <c>Any</c>（TS 那边是 <c>unknown</c>）。
/// </para>
/// <para>
/// <b>期望值一律抄上游的 <c>toBe</c> 字面量</b>，不按"我觉得应该"写。上游用了
/// <c>String.raw</c> 的地方在 C# 里对应用 <c>@"…"</c>（逐字字符串），
/// 因为那些断言判的正是"反斜杠有没有被再折一次"。
/// </para>
/// </remarks>
public sealed class PyTypesTests
{
    /// <summary>受支持子集的每一种构件各映成什么。</summary>
    /// <remarks>
    /// <b>对象一律退化成 <c>dict[str, Any]</c></b>——无上下文入口没有地方声明 <c>TypedDict</c>，
    /// 连"有属性"也一样。这条是"无上下文"那个决定的直接后果，不是缺陷。
    /// </remarks>
    [Fact]
    public void MapsTheDefineToolSubset()
    {
        var cases = new (object? Schema, string Expected)[]
        {
            (Schema(("type", "string")), "str"),
            (Schema(("type", "number")), "float"),
            (Schema(("type", "boolean")), "bool"),
            (Schema(("type", "string"), ("enum", new object?[] { "a", "b" })), "Literal[\"a\", \"b\"]"),
            (Schema(("type", "array"), ("items", Schema(("type", "number")))), "list[float]"),
            (Schema(("type", "array"), ("items", Schema(("type", "string"), ("enum", new object?[] { "x", "y" })))),
                "list[Literal[\"x\", \"y\"]]"),
            (Schema(("type", "array")), "list[Any]"),
            (Schema(("type", "object")), "dict[str, Any]"),
            (Schema(("type", "object"), ("properties", new Dictionary<string, object?>())), "dict[str, Any]"),
            (Schema(("type", "object"), ("properties", new Dictionary<string, object?> { ["x"] = Schema(("type", "string")) })),
                "dict[str, Any]"),
        };

        foreach (var (schema, expected) in cases)
        {
            Assert.Equal(expected, PyTypes.JsonSchemaToPy(schema));
        }
    }

    /// <summary>全函数：不支持或敌意的构造退化成 <c>Any</c>，绝不抛。</summary>
    /// <remarks>
    /// <b>"不抛"与"抛了被 catch 吃掉"是两件事，这里判的是前者在调用方看来成立。</b>
    /// 上游对前一批只判 <c>not.toThrow()</c>，对后一批还判了确切文本——两批都照抄，
    /// 因为只判"不抛"时，一个 return <c>Any</c> 的实现和一个 return <c>""</c> 的实现都能过。
    /// </remarks>
    [Fact]
    public void IsTotalAndDegradesUnsupportedConstructsToAny()
    {
        object?[] hostile =
        [
            null,
            42,
            "string-schema",
            Schema(),
            Schema(("oneOf", 7)),
            Schema(("$ref", "#/defs/x")),
            Schema(("type", "object"), ("properties", 7)),
            Schema(("type", "string"), ("enum", new object?[] { 1, 2 })),
            Schema(("type", "string"), ("enum", new object?[] { })),
        ];
        foreach (var schema in hostile)
        {
            Assert.Equal("Any", PyTypes.JsonSchemaToPy(schema));
        }

        Assert.Equal("int", PyTypes.JsonSchemaToPy(Schema(("type", "integer"))));
        Assert.Equal("Literal[\"fixed\"]", PyTypes.JsonSchemaToPy(Schema(("type", "string"), ("const", "fixed"))));
        Assert.Equal("Literal[True]", PyTypes.JsonSchemaToPy(Schema(("type", "boolean"), ("const", true))));
        Assert.Equal("Literal[1.5]", PyTypes.JsonSchemaToPy(Schema(("type", "number"), ("const", 1.5))));
        Assert.Equal("Literal[False]", PyTypes.JsonSchemaToPy(Schema(("type", "boolean"), ("enum", new object?[] { false }))));
        Assert.Equal("None", PyTypes.JsonSchemaToPy(Schema(("type", "null"))));
        Assert.Equal("str | None", PyTypes.JsonSchemaToPy(Schema(("oneOf", new object?[] { Schema(("type", "string")), Schema(("type", "null")) }))));

        // 空 oneOf 与"oneOf 不是数组"都是**断言**拒绝的（至少两支），不是渲染层兜的。
        Assert.Equal("Any", PyTypes.JsonSchemaToPy(Schema(("oneOf", new object?[] { }))));
    }

    /// <summary>靠 <c>JSON.stringify</c> 让 <c>Literal</c> 保持可解析。</summary>
    /// <remarks>
    /// 这条**没有一处自己转义**：两类危险码位（NUL、未成对代理）与三种能破坏这一行的字符
    /// （裸引号、末尾奇数反斜杠、裸换行）全由那一次调用承担。所以断言必须贴在
    /// "反斜杠长什么样"上——把 <c>@"…"</c> 换成普通字符串就判不出任何东西。
    /// </remarks>
    [Fact]
    public void LeansOnJsonStringifyToKeepALiteralParseable()
    {
        Assert.Equal(@"Literal[""a\u0000b""]", PyTypes.JsonSchemaToPy(Schema(("type", "string"), ("const", "a\u0000b"))));
        Assert.Equal(@"Literal[""a\ud800b""]", PyTypes.JsonSchemaToPy(Schema(("type", "string"), ("enum", new object?[] { "a\ud800b" }))));
        Assert.Equal(@"Literal[""say \""hi\""\n""]", PyTypes.JsonSchemaToPy(Schema(("type", "string"), ("const", "say \"hi\"\n"))));
        Assert.Equal(@"Literal[""ends\\""]", PyTypes.JsonSchemaToPy(Schema(("type", "string"), ("const", "ends\\"))));
    }

    /// <summary>NEL 与行/段分隔符原样通过——CPython 不把它们当行终止符。</summary>
    /// <remarks>
    /// 钉住"原样"形态是为了挡住日后一次"为了和 LF 对称也转义它们"的改动：
    /// 那会让两个 flavor 悄悄分岔。下面这几条里，<c>\u0085</c> 与 <c>\u2028</c>
    /// 是同一句话的两种写法（值相同），断言判的是**发出的字节**。
    /// </remarks>
    [Fact]
    public void PassesNelAndTheLineAndParagraphSeparatorsThroughRaw()
    {
        Assert.Equal("Literal[\"a\u2028b\"]", PyTypes.JsonSchemaToPy(Schema(("type", "string"), ("const", "a\u2028b"))));
        Assert.Equal("Literal[\"a\u2029b\"]", PyTypes.JsonSchemaToPy(Schema(("type", "string"), ("enum", new object?[] { "a\u2029b" }))));
        Assert.Equal("Literal[\"a\u0085b\"]", PyTypes.JsonSchemaToPy(Schema(("type", "string"), ("const", "a\u0085b"))));
    }

    /// <summary>超出安全范围的整数字面量发**精确**数字。</summary>
    /// <remarks>
    /// <para>
    /// Python 整数是任意精度，所以发出的数字**就是**模型编程所依据的值。
    /// <c>String(2 ** 60)</c> 打印的是取整后的 <c>…847000</c>，那是与 double 精确值
    /// （<c>…846976</c>）**不同的一个整数**——<c>Number::toString</c> 走的是"最短可回读"，
    /// 于是它发出 16 位有效数字再补零，而补出来的那些零指向一个任何 double 都不持有的整数。
    /// 把那个字面量传回去还得跨参数边界当一个 JSON number（又变回 double），
    /// 于是 SDK 会记录一个任何程序都传不进的值。
    /// </para>
    /// <para>
    /// 后两条是同一规则的**另一个失效面**：<c>String(1e21)</c> 打印 <c>1e+21</c>，
    /// 压根不是整数字面量。规则看的是**值**不是声明的 type，所以一个是整数值的
    /// <c>number</c> const 拼法完全相同。
    /// </para>
    /// </remarks>
    [Fact]
    public void EmitsExactDigitsForABeyondSafeRangeIntegerLiteral()
    {
        Assert.Equal("Literal[1152921504606846976]", PyTypes.JsonSchemaToPy(Schema(("type", "integer"), ("const", 1152921504606846976d))));
        Assert.Equal(
            "Literal[1152921504606846976, -1152921504606846976]",
            PyTypes.JsonSchemaToPy(Schema(("type", "integer"), ("enum", new object?[] { 1152921504606846976d, -1152921504606846976d }))));
        Assert.Equal("Literal[1000000000000000000000]", PyTypes.JsonSchemaToPy(Schema(("type", "integer"), ("const", 1e21))));
        Assert.Equal("Literal[1000000000000000000000]", PyTypes.JsonSchemaToPy(Schema(("type", "number"), ("const", 1e21))));

        // 安全范围内、以及非整数，本来就精确，拼法不变。
        Assert.Equal("Literal[9007199254740991]", PyTypes.JsonSchemaToPy(Schema(("type", "integer"), ("const", 9007199254740991d))));
        Assert.Equal("Literal[1e-7]", PyTypes.JsonSchemaToPy(Schema(("type", "number"), ("const", 1e-7))));
    }

    /// <summary>标识符形态的工具发成 <c>async def</c> 方法；异形名与硬关键字发成下标注释。</summary>
    /// <remarks>
    /// 三个工具**故意乱序传入**（exotic / bash / reserved）：输出必须按名字字典序，
    /// 于是 <c>bash</c> 在 <c>class</c> 之前、<c>my-mcp.tool</c> 之后。
    /// 空属性的工具保持不透明的 <c>dict[str, Any]</c>——没有东西可命名。
    /// </remarks>
    [Fact]
    public void DeclaresIdentifierToolsAsMethodsAndListsExoticNamesAsComments()
    {
        var text = PyTypes.RenderToolsSdkPy([Exotic(), Bash(), Reserved()]);

        Assert.Contains("class Tools(Protocol):", text, StringComparison.Ordinal);
        Assert.Contains("class BashArgs(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("async def bash(self, args: BashArgs) -> str:", text, StringComparison.Ordinal);
        Assert.Contains("# tools[\"my-mcp.tool\"](args: dict[str, Any]) -> str", text, StringComparison.Ordinal);
        Assert.Contains("# tools[\"class\"](args: dict[str, Any]) -> str", text, StringComparison.Ordinal);

        // 固定说明里模型真正依赖的几行。绑定边界那两半都钉住：只读"STATIC STUB"的模型会停止捕获
        // `ToolCallError`，只读后半句的模型会去实例化 TypedDict——两半缺一都是错的契约。
        Assert.Contains("and `description`, a short summary of what the program does", text, StringComparison.Ordinal);
        Assert.Contains("exactly two of the names declared below are bound: `tools` and `ToolCallError`", text, StringComparison.Ordinal);
        Assert.Contains("never `FooArgs(field=1)`, which raises `NameError`", text, StringComparison.Ordinal);
        Assert.Contains("class ToolCallError(Exception):", text, StringComparison.Ordinal);
        Assert.Contains("MAY overlap under `asyncio.gather`", text, StringComparison.Ordinal);
        Assert.Contains("lossless JSON", text, StringComparison.Ordinal);
        Assert.Contains("```python", text, StringComparison.Ordinal);
        Assert.Contains("tools: Tools", text, StringComparison.Ordinal);
    }

    /// <summary>程序在前、它的说明在后（用法契约里的那一句）。</summary>
    [Fact]
    public void ListsTheProgramBeforeItsDescription()
    {
        var text = PyTypes.RenderToolsSdkPy([Bash()]);

        Assert.Contains("two required arguments: `code`", text, StringComparison.Ordinal);
    }

    /// <summary>必填发普通字段、可选发 <c>NotRequired[…]</c>，逐字段描述发成注释。</summary>
    /// <remarks>
    /// <b>import 行只列真正用到的符号</b>：这里出现了 <c>NotRequired</c>，而 <c>Any</c> 没有——
    /// 每个类型都是具体的。这条是"<c>typing</c> 只列跑过的符号"那个契约的判据。
    /// </remarks>
    [Fact]
    public void RendersRequiredAsPlainFieldsAndOptionalAsNotRequired()
    {
        var tool = Tool(
            "search",
            "Search for text.",
            Obj(
                Props(
                    ("query", Schema(("type", "string"), ("description", "What to search for."))),
                    ("limit", Schema(("type", "number"), ("description", "Max results.")))),
                ["query"]),
            Schema(("type", "string")));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("class SearchArgs(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("    # What to search for.", text, StringComparison.Ordinal);
        Assert.Contains("    query: str", text, StringComparison.Ordinal);
        Assert.Contains("    # Max results.", text, StringComparison.Ordinal);
        Assert.Contains("    limit: NotRequired[float]", text, StringComparison.Ordinal);
        Assert.Contains("async def search(self, args: SearchArgs) -> str:", text, StringComparison.Ordinal);
        Assert.Contains("from typing import NotRequired, Protocol, TypedDict", text, StringComparison.Ordinal);
    }

    /// <summary>首段起不了标识符时加 <c>Tool</c> 前缀；畸形 schema 让参数位退化成 <c>Any</c>。</summary>
    /// <remarks>
    /// 两个面在同一份输入上：工具名 <c>1st-tool</c> 走下标路径，CamelCase 后是 <c>1stTool</c>，
    /// 首字符不是 <c>XID_Start</c> ⇒ 补前缀成 <c>Tool1stTool</c>；而参数里
    /// <c>description: 42</c> 让整棵树断言失败 ⇒ 参数位是 <c>Any</c>，
    /// 输出位照常命名成 <c>Tool1stToolOutput</c>。
    /// </remarks>
    [Fact]
    public void PrefixesToolWhenTheHeadIsNotAnIdentifierAndDegradesMalformedSchemas()
    {
        var tool = Tool(
            "1st-tool",
            "Hostile-shape probe.",
            Schema(
                ("type", "object"),
                ("properties", Props(("field", Schema(("type", "string"), ("description", 42)))))),
            Schema(
                ("type", "object"),
                ("additionalProperties", false),
                ("properties", Props(("ok", Schema(("type", "boolean"))))),
                ("required", new object?[] { "ok" })));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("# tools[\"1st-tool\"](args: Any) -> Tool1stToolOutput", text, StringComparison.Ordinal);
        Assert.Contains("class Tool1stToolOutput(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("    ok: bool", text, StringComparison.Ordinal);
    }

    /// <summary>对象没有 <c>required</c> 数组时，每个字段都是可选。</summary>
    /// <remarks>
    /// 这条与上一条合起来是"必填性来自 <c>required</c> 数组，缺席即全部可选"的**两个方向**：
    /// 只看一边时，"默认必填"和"默认可选"两种实现都有一半是绿的。
    /// </remarks>
    [Fact]
    public void TreatsEveryFieldAsOptionalWithoutARequiredArray()
    {
        var tool = Tool(
            "all_optional",
            "No required array.",
            Obj(Props(("flag", Schema(("type", "boolean"))))),
            Schema(("type", "string")));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("    flag: NotRequired[bool]", text, StringComparison.Ordinal);
    }

    /// <summary>对象属性里的 <c>enum</c> 发成 <c>Literal</c> 字段。</summary>
    [Fact]
    public void RendersAnEnumInsideAnObjectPropertyAsALiteralField()
    {
        var tool = Tool(
            "mode_tool",
            "Pick a mode.",
            Obj(
                Props(("mode", Schema(("type", "string"), ("enum", new object?[] { "fast", "slow" })))),
                ["mode"]),
            Schema(("type", "string")));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("class ModeToolArgs(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("    mode: Literal[\"fast\", \"slow\"]", text, StringComparison.Ordinal);
        Assert.Contains("from typing import Literal, Protocol, TypedDict", text, StringComparison.Ordinal);
    }

    /// <summary>一层嵌套对象各自声明成一个具名 <c>TypedDict</c>，且依赖在前。</summary>
    /// <remarks>
    /// <b>顺序是契约，不是排版。</b> 类体里引用一个还没声明的名字在 Python 里是
    /// <c>NameError</c>（注解在类体里立即求值，除非 <c>from __future__ import annotations</c>），
    /// 所以"先依赖后依赖者"必须是判据，不能只判"三个类都在"。
    /// </remarks>
    [Fact]
    public void RendersOneLevelOfNestedObjectAsItsOwnNamedTypedDictDeclaredBeforeTheParent()
    {
        var tool = Tool(
            "workflow",
            "Run a workflow.",
            Obj(
                Props(
                    ("meta", ClosedObj(
                        Props(
                            ("name", Schema(("type", "string"), ("description", "Short name."))),
                            ("phases", Arr(ClosedObj(Props(("title", Schema(("type", "string"), ("description", "Phase title.")))))))),
                        ["name"]))),
                ["meta"]),
            Schema(("type", "string")));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("class WorkflowArgsMeta(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("class WorkflowArgsMetaPhases(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("    meta: WorkflowArgsMeta", text, StringComparison.Ordinal);
        Assert.Contains("    phases: NotRequired[list[WorkflowArgsMetaPhases]]", text, StringComparison.Ordinal);

        Assert.True(
            text.IndexOf("class WorkflowArgsMetaPhases", StringComparison.Ordinal)
                < text.IndexOf("class WorkflowArgsMeta(TypedDict):", StringComparison.Ordinal),
            "元素类必须先于它的容器");
        Assert.True(
            text.IndexOf("class WorkflowArgsMeta(TypedDict):", StringComparison.Ordinal)
                < text.IndexOf("class WorkflowArgs(TypedDict):", StringComparison.Ordinal),
            "字段类必须先于父类");
        Assert.True(
            text.IndexOf("class WorkflowArgs(TypedDict):", StringComparison.Ordinal)
                < text.IndexOf("class Tools(Protocol):", StringComparison.Ordinal),
            "参数类必须先于协议");
    }

    /// <summary>对象分支的 <c>oneOf</c> 发成"若干具名 TypedDict 的联合"，且都在协议之前。</summary>
    /// <remarks>
    /// 分支类名带 1 起的序号（<c>ActOutput1</c> / <c>ActOutput2</c>）——序号来自
    /// <c>childClassName(base, index + 1)</c>，这也是"无上下文入口为什么不能靠传播名
    /// 复活类声明"那条判据的另一面：那里的传播名是 <c>1</c>，不是合法标识符。
    /// </remarks>
    [Fact]
    public void RendersAOneOfOfObjectBranchesAsAUnionOfNamedTypedDictsDeclaredBeforeTheParent()
    {
        var tool = new ToolSdkSchema(
            "act",
            "Union output.",
            JsonSchemaNode.FromRaw(ClosedObj(Props())),
            JsonSchemaNode.FromRaw(Schema(("oneOf", new object?[]
            {
                ClosedObj(Props(("ok", Schema(("type", "boolean")))), ["ok"]),
                ClosedObj(Props(("err", Schema(("type", "string")))), ["err"]),
            }))));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("class ActOutput1(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("class ActOutput2(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("-> ActOutput1 | ActOutput2", text, StringComparison.Ordinal);
        Assert.True(
            text.IndexOf("class ActOutput1(TypedDict):", StringComparison.Ordinal)
                < text.IndexOf("class Tools(Protocol):", StringComparison.Ordinal));
        Assert.True(
            text.IndexOf("class ActOutput2(TypedDict):", StringComparison.Ordinal)
                < text.IndexOf("class Tools(Protocol):", StringComparison.Ordinal));
    }

    /// <summary>无上下文入口的 <c>oneOf</c> 对象分支退化成 <c>dict[str, Any]</c> 的联合。</summary>
    /// <remarks>
    /// <b>退化标记是"调用"的 <c>className</c>，不是帧上传播的那个名字。</b> 所以同一个对象
    /// 走 <c>oneOf</c> 分支（传播名 <c>1</c>）和走数组元素，都不会在这里复活类声明——
    /// 那头没有地方可声明。这条判据同时盯着那个容易犯的错：把标记读成 <c>frame.ClassName</c>。
    /// </remarks>
    [Fact]
    public void DegradesAContextFreeOneOfOfObjectBranchesToAUnionOfDicts()
    {
        var closed = ClosedObj(Props(("ok", Schema(("type", "boolean")))), ["ok"]);

        Assert.Equal(
            "dict[str, Any] | str",
            PyTypes.JsonSchemaToPy(Schema(("oneOf", new object?[] { closed, Schema(("type", "string")) }))));
        Assert.Equal(
            "dict[str, Any] | dict[str, Any]",
            PyTypes.JsonSchemaToPy(Schema(("oneOf", new object?[] { closed, closed }))));
        Assert.Equal(
            "list[dict[str, Any] | str]",
            PyTypes.JsonSchemaToPy(Arr(Schema(("oneOf", new object?[] { closed, Schema(("type", "string")) })))));
    }

    /// <summary>两个工具 CamelCase 到同一个类名基时，第二个加序号。</summary>
    /// <remarks>
    /// 名字排序是 <see cref="StringComparer.Ordinal"/>：<c>-</c>（0x2D）在 <c>.</c>（0x2E）之前，
    /// 所以 <c>my-tool</c> 先拿 <c>MyToolArgs</c>、<c>my.tool</c> 拿 <c>MyToolArgs2</c>。
    /// </remarks>
    [Fact]
    public void SuffixesACounterWhenTwoToolsCamelCaseToTheSameClassBase()
    {
        var a = Tool("my-tool", "Dash form.", Obj(Props(("x", Schema(("type", "string")))), ["x"]), Schema(("type", "string")));
        var b = Tool("my.tool", "Dot form.", Obj(Props(("y", Schema(("type", "string")))), ["y"]), Schema(("type", "string")));

        var text = PyTypes.RenderToolsSdkPy([a, b]);

        Assert.Contains("class MyToolArgs(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("class MyToolArgs2(TypedDict):", text, StringComparison.Ordinal);
    }

    /// <summary>类名长度封顶，于是深的单字段链对深度**线性**。</summary>
    /// <remarks>
    /// <para>
    /// 子类名由父类名派生，没有封顶时每层名字长一个字段、所有名字之和是 Θ(depth²)。
    /// 封顶 120 之后每个名字仍有界，碰撞序号负责唯一性。
    /// </para>
    /// <para>
    /// <b>两个断言各管一件事：</b> 最长类名 ≤140（封顶生效，含短序号）与总文本 &lt; depth×400
    /// （总和线性）。只判前者时，一个"名字封顶但每层仍复制整段父名"的实现也能过。
    /// </para>
    /// </remarks>
    [Fact]
    public void CapsClassNameLengthSoADeepSingleFieldChainStaysLinear()
    {
        const int Depth = 4000;
        object? schema = Schema(("type", "string"));
        for (var level = 0; level < Depth; level++)
        {
            schema = ClosedObj(Props(("inner", schema)), ["inner"]);
        }

        var tool = new ToolSdkSchema("deep", "Deep chain.", JsonSchemaNode.FromRaw(schema), JsonSchemaNode.FromRaw(Schema(("type", "string"))));
        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.True(LongestTypedDictClassName(text) <= 140, $"最长类名 {LongestTypedDictClassName(text)}");
        Assert.True(text.Length < Depth * 400, $"总文本 {text.Length} 字符");
    }

    /// <summary>兄弟对象占住了序号时，碰撞扫描要跳过它。</summary>
    /// <remarks>
    /// <c>phase</c> 与 <c>Phase</c> 都折成基名 <c>FooArgsPhase</c>；<c>phase2</c> 独立占掉
    /// <c>FooArgsPhase2</c>，于是 <c>Phase</c> 的扫描必须推进到 <c>FooArgsPhase3</c>——
    /// 这是"逐基名计数器＋跳过循环"唯一能被判住的地方。
    /// </remarks>
    [Fact]
    public void SkipsAnAlreadyTakenCounterSuffixWhenASiblingObjectOccupiesIt()
    {
        static Dictionary<string, object?> Leaf(string field) => ClosedObj(Props((field, Schema(("type", "string")))));

        var tool = new ToolSdkSchema(
            "foo",
            "Sibling objects with colliding class bases.",
            JsonSchemaNode.FromRaw(ClosedObj(
                Props(("phase", Leaf("a")), ("phase2", Leaf("b")), ("Phase", Leaf("c"))),
                ["phase", "phase2", "Phase"])),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("class FooArgsPhase(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("class FooArgsPhase2(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("class FooArgsPhase3(TypedDict):", text, StringComparison.Ordinal);
    }

    /// <summary>硬关键字名的工具一样会引用具名 TypedDict——名字只挡"方法形态"，不挡类名。</summary>
    /// <remarks>
    /// <c>class</c> 走下标路径，但 <c>ClassArgs</c> 是个合法类名，参数形状照样活下来。
    /// 这条判据的另一半是"别把整条下标路径按 <c>dict[str, Any]</c> 一笔带过"。
    /// </remarks>
    [Fact]
    public void ReferencesTheNamedTypedDictFromAReservedToolToo()
    {
        var tool = Tool("class", "Reserved word tool.", Obj(Props(("value", Schema(("type", "string")))), ["value"]), Schema(("type", "string")));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("class ClassArgs(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("# tools[\"class\"](args: ClassArgs) -> str", text, StringComparison.Ordinal);
    }

    /// <summary>连续两个计数器后缀都被占用时要**继续数过去**，而不是只跳一格。</summary>
    /// <remarks>
    /// <para>
    /// <b>这条判据是补出来的</b>：同名的上游用例（上一条）只占了一个后缀，于是"碰撞扫描"写成
    /// <c>while</c> 还是 <c>if</c> 给出**同一个**结果——`Skip` 一次就落到空位上了。变异 M18
    /// （`while` → `if`）因此第一轮**绿着**，而它绿得没有道理：真实路径上"三兄弟同名"是需要
    /// 数两格的情形，写成 <c>if</c> 会**发出两个同名类**（后一个类覆盖前一个，模型看到的
    /// 字段表少一半），而 `class …3` 与 `class …4` 的那条断言同时也就没了。
    /// </para>
    /// <para>
    /// 夹具是四个同级字段：<c>phase</c> / <c>phase2</c> / <c>phase3</c> 各自直接占掉
    /// <c>FooArgsPhase</c> / <c>…Phase2</c> / <c>…Phase3</c>，第四个字段 <c>Phase</c> 的基名
    /// 与第一个相同，于是必须从 2 数到 **4**。
    /// </para>
    /// </remarks>
    [Fact]
    public void CountsPastSeveralTakenSuffixesInsteadOfSkippingOne()
    {
        static Dictionary<string, object?> Leaf(string field) => ClosedObj(Props((field, Schema(("type", "string")))));

        var tool = new ToolSdkSchema(
            "foo",
            "Three siblings occupy consecutive suffixes.",
            JsonSchemaNode.FromRaw(ClosedObj(
                Props(("phase", Leaf("a")), ("phase2", Leaf("b")), ("phase3", Leaf("c")), ("Phase", Leaf("d"))),
                ["phase", "phase2", "phase3", "Phase"])),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("class FooArgsPhase4(TypedDict):", text, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"class FooArgsPhase3\(TypedDict\):"));
    }

    /// <summary>字段名不是合法 Python 属性时，整个对象退化成 <c>dict[str, Any]</c>。</summary>
    /// <remarks>
    /// 退化的粒度是**整个对象**而不是那个字段：一半字段活着一半字段丢掉的 TypedDict
    /// 会把兄弟字段的名字与必填性一起说错，而 <c>ptc</c> 模式下没有别的东西携带它们。
    /// </remarks>
    [Fact]
    public void DegradesAnObjectWhenAFieldNameIsNotALegalPythonAttribute()
    {
        var tool = Tool(
            "weird_fields",
            "Has an illegal field name.",
            Obj(Props(("a-b", Schema(("type", "string"))))),
            Schema(("type", "string")));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("async def weird_fields(self, args: dict[str, Any]) -> str:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("WeirdFieldsArgs", text, StringComparison.Ordinal);
    }

    /// <summary>软关键字可以当 TypedDict 字段（每个只在**一个**句法位置上特殊）。</summary>
    /// <remarks>
    /// <c>match</c> / <c>case</c> / <c>type</c> 都不是硬关键字：作为字段名、参数名、关键字实参
    /// 全都合法。把它们算进"硬关键字"会让常见的搜索/正则工具字段白白降级成
    /// <c>dict[str, Any]</c>，连带丢掉兄弟字段的名字与必填性。
    /// </remarks>
    [Fact]
    public void KeepsSoftKeywordFieldNamesAsTypedDictFields()
    {
        var tool = new ToolSdkSchema(
            "search",
            "Soft keywords as fields.",
            JsonSchemaNode.FromRaw(ClosedObj(
                Props(
                    ("match", Schema(("type", "string"))),
                    ("case", Schema(("type", "boolean"))),
                    ("type", Schema(("type", "string")))),
                ["match"])),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("class SearchArgs(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("    match: str", text, StringComparison.Ordinal);
        Assert.Contains("    case: NotRequired[bool]", text, StringComparison.Ordinal);
        Assert.Contains("    type: NotRequired[str]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("dict[str, Any]", text, StringComparison.Ordinal);
    }

    /// <summary>非 ASCII 字段名保留成 TypedDict 字段，类名也从它派生。</summary>
    /// <remarks>
    /// <c>路径</c> 满足 <c>XID_Start XID_Continue*</c>，CPython 既接受它当属性、也接受它当
    /// <c>TypedDict</c> 键。拒掉它会**整个对象**降级，把兄弟字段的名字、必填性、类型一起丢掉——
    /// 而 <c>mode: 'ptc'</c> 下原生 schema 根本不发，没有别处携带这些。嵌套类名来自字段名，
    /// 所以 <c>camelCase</c> 必须把这些字符原样传下去、而不是按它们切词。
    /// </remarks>
    [Fact]
    public void KeepsANonAsciiFieldNameAsATypedDictFieldAndDerivesItsClassName()
    {
        var tool = new ToolSdkSchema(
            "搜索",
            "Unicode identifiers.",
            JsonSchemaNode.FromRaw(ClosedObj(
                Props(
                    ("路径", Schema(("type", "string"))),
                    ("opts", ClosedObj(Props(("深度", Schema(("type", "number"))))))),
                ["路径"])),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("async def 搜索(self, args: 搜索Args) -> str:", text, StringComparison.Ordinal);
        Assert.Contains("class 搜索Args(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("    路径: str", text, StringComparison.Ordinal);
        Assert.Contains("class 搜索ArgsOpts(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("    深度: NotRequired[float]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("dict[str, Any]", text, StringComparison.Ordinal);
    }

    /// <summary>NFKC 一归一回别的拼法的字段名要降级——否则会被声明成另一个键。</summary>
    /// <remarks>
    /// U+FB01 LATIN SMALL LIGATURE FI 过得去标识符文法，但 CPython 在**编译期**归一标识符，
    /// 而 harness 按书写比对 JSON 键：<c>ﬁeld: str</c> 会被声明成、也只能以 <c>field</c> 抵达，
    /// 那是这个工具从不接受的键。两个归一到一起的键还会塌成一条声明。下标路径带着原始字节。
    /// </remarks>
    [Fact]
    public void DegradesAFieldNameThatNfkcNormalizesToSomethingElse()
    {
        var tool = new ToolSdkSchema(
            "ligature",
            "Normalizing field name.",
            JsonSchemaNode.FromRaw(ClosedObj(Props(("\uFB01eld", Schema(("type", "string")))))),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("async def ligature(self, args: dict[str, Any]) -> str:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\uFB01eld:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("field:", text, StringComparison.Ordinal);
    }

    /// <summary>U+200C 在名字尾部算 <c>XID_Continue</c>，在头部不算——两条属性各判一位。</summary>
    /// <remarks>
    /// ZWNJ 带 <c>XID_Continue</c> 不带 <c>XID_Start</c>，所以谓词按**位置**分岔：
    /// 尾部裸写、头部走下标。两个结论在支持的引擎上都稳定——这条属性 Unicode 15.1 才进来，
    /// 而地板（Node 22.19.0 / Unicode 16.0）在它之后。
    /// </remarks>
    [Fact]
    public void KeepsZwnjInANameTailWhileRejectingItAtANameHead()
    {
        static ToolSdkSchema Of(string name) => new(
            name,
            $"Tool {name}.",
            JsonSchemaNode.FromRaw(ClosedObj(Props(("a\u200Cb", Schema(("type", "string")))))),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([Of("ping"), Of("\u200Cb")]);

        Assert.Contains("async def ping(self, args: PingArgs) -> str:", text, StringComparison.Ordinal);
        Assert.Contains("    a\u200Cb: NotRequired[str]", text, StringComparison.Ordinal);

        // 头部是 XID_Continue 但不是 XID_Start ⇒ 走下标；`camelCase` 补 `Tool` 让类名合法起头。
        Assert.Contains("# tools[\"\u200Cb\"](args: Tool\u200CbArgs) -> str", text, StringComparison.Ordinal);
        Assert.Contains("class Tool\u200CbArgs(TypedDict):", text, StringComparison.Ordinal);
        Assert.DoesNotContain("async def \u200Cb", text, StringComparison.Ordinal);
    }

    /// <summary>NFKC 一归一回别的拼法的**工具名**走下标，而普通 Unicode 名照样声明成方法。</summary>
    /// <remarks>
    /// <c>路径</c> 能当 <c>async def</c>，连字名不行——<c>async def ﬁnd</c> 定义的是 <c>find</c>。
    /// 下标注释把名字引用起来，原始字节因此活下来，而它的 TypedDict 照样有名有姓地被引用
    /// （名字只是不能当方法，不是不能当类名来源）。<c>FInd</c> 这个拼法来自 <c>ﬁ</c> 的
    /// **多字符**全量大小写映射（<c>'ﬁ'.toUpperCase()</c> 是 <c>'FI'</c>），不是
    /// <c>camelCase</c> 的 NFKC 那一步——后者在 <c>FInd</c> 上是恒等。
    /// </remarks>
    [Fact]
    public void SubscriptsAToolNameThatNfkcNormalizesWhileDeclaringAPlainUnicodeOne()
    {
        static ToolSdkSchema Of(string name) => new(
            name,
            $"Tool {name}.",
            JsonSchemaNode.FromRaw(ClosedObj(Props(("q", Schema(("type", "string")))), ["q"])),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([Of("路径"), Of("ﬁnd")]);

        Assert.Contains("async def 路径(self, args: 路径Args) -> str:", text, StringComparison.Ordinal);
        Assert.Contains("# tools[\"ﬁnd\"](args: FIndArgs) -> str", text, StringComparison.Ordinal);
        Assert.Contains("class FIndArgs(TypedDict):", text, StringComparison.Ordinal);
        Assert.DoesNotContain("async def ﬁnd", text, StringComparison.Ordinal);
        Assert.DoesNotContain("async def find", text, StringComparison.Ordinal);
    }

    /// <summary>类名走的是大小写映射表，与"能不能裸写标识符"是两件事。</summary>
    /// <remarks>
    /// 首字母大写读一张 <see cref="PyTypes"/> 的裸名谓词从不查的表，于是类名这条路能带上
    /// 谓词放行的某个字符。ƛ（U+019B）是 <c>XID_Start</c> 且 NFKC 稳定，所以方法裸写发出；
    /// 它的首字母映射到 Ƛ（U+A7DC）——这一格来自引擎的 Unicode 表（16.0 起），
    /// 本仓用的是从同一引擎生成的那张表（见 <c>JsCase</c>），所以它钉的仍是"哪张表产出了这个名字"。
    /// </remarks>
    [Fact]
    public void DerivesAClassNameThroughTheCaseMappingTable()
    {
        var tool = new ToolSdkSchema(
            "ƛ",
            "Lambda with stroke.",
            JsonSchemaNode.FromRaw(ClosedObj(Props(("q", Schema(("type", "string")))), ["q"])),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("async def ƛ(self, args: ꟜArgs) -> str:", text, StringComparison.Ordinal);
        Assert.Contains("class ꟜArgs(TypedDict):", text, StringComparison.Ordinal);
        Assert.DoesNotContain("class ƛArgs", text, StringComparison.Ordinal);
    }

    /// <summary>截断类名时丢掉落单的代理半，而不是把代理对切开。</summary>
    /// <remarks>
    /// 类名基按 <c>slice</c> 截断，而 <c>slice</c> 数的是 UTF-16 code unit：边界落在星平面字符
    /// 中间会留下一个孤立高位代理——不是标识符字符，甚至不是良构文本。补一个 ASCII 字符
    /// 能把边界挪到代理对上。U+10330 GOTHIC LETTER AHSA：<c>XID_Start</c> 且 NFKC 稳定，
    /// 不像 <c>𝕏</c> 会 NFKC 折成 ASCII 的 <c>X</c>、压根到不了边界。
    /// </remarks>
    [Fact]
    public void DropsASurrogateHalfRatherThanCuttingAPairWhenCappingAnAstralBase()
    {
        const string Ahsa = "\U00010330";

        static ToolSdkSchema Of(string name) => new(
            name,
            "Astral name.",
            JsonSchemaNode.FromRaw(ClosedObj(Props(("a", Schema(("type", "string")))))),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        Assert.Equal(Repeat(Ahsa, 60), SingleTypedDictClassName(PyTypes.RenderToolsSdkPy([Of(Repeat(Ahsa, 200))])));

        // 每个星平面字符占两个 code unit，不补时恰好填满 120 个 code unit（60 个整字符）；
        // 补一个 ASCII 字符把边界挪进第 60 对中间，那一半被丢掉而不是发出去。
        var padded = SingleTypedDictClassName(PyTypes.RenderToolsSdkPy([Of("x" + Repeat(Ahsa, 200))]));
        Assert.Equal("X" + Repeat(Ahsa, 59), padded);
        Assert.Equal(119, padded.Length);
    }

    /// <summary>归一化 <c>Tool</c> 前缀造出的接缝——只归一被前缀的那部分盖不住它。</summary>
    /// <remarks>
    /// U+0301 COMBINING ACUTE ACCENT 是 <c>XID_Continue</c> 不是 <c>XID_Start</c>，所以以它起头的
    /// 名字要补 <c>Tool</c> 前缀——而 <c>Tool</c> 以 <c>l</c> 结尾，与它合成。只归一被前缀的那部分
    /// 会发出 <c>Tool</c> ＋ U+0301，CPython 编译成 <c>Too</c> ＋ U+013A：SDK 声明的类不是
    /// 解释器定义的那个类。下面每一个码位都是转义写法——两种形态渲染出来一模一样。
    /// </remarks>
    [Fact]
    public void NormalizesTheSeamTheToolPrefixCreates()
    {
        var tool = new ToolSdkSchema(
            "\u0301abc",
            "Combining-mark head.",
            JsonSchemaNode.FromRaw(ClosedObj(Props(("q", Schema(("type", "string")))), ["q"])),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("class Too\u013AabcArgs(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("# tools[\"\u0301abc\"](args: Too\u013AabcArgs) -> str", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Tool\u0301", text, StringComparison.Ordinal);
    }

    /// <summary>两段各自稳定、拼起来却会合成的类名接缝也要归一。</summary>
    /// <remarks>
    /// Hangul jamo 会**跨** <c>childClassName</c> 那个拼接合成：父基名以 U+1100（L jamo）结尾、
    /// 子段以 U+1161（V jamo）开头，各自 NFKC 稳定，合起来是 U+AC00。不归一的话，声明的名字
    /// 与编译出的符号不同，而两个字节不同的名字可能塌成一个——<c>usedClassNames</c> 按原始
    /// 字节去重，看不见它。仍是转义写法，理由同上。
    /// </remarks>
    [Fact]
    public void NormalizesAClassNameJoinWhereTwoSeparatelyStableSegmentsCompose()
    {
        var tool = new ToolSdkSchema(
            "x",
            "Jamo field names.",
            JsonSchemaNode.FromRaw(ClosedObj(
                Props((
                    "\uAC00\u1100",
                    ClosedObj(
                        Props(("\u1161x", ClosedObj(Props(("q", Schema(("type", "string")))), ["q"]))),
                        ["\u1161x"]))),
                ["\uAC00\u1100"])),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        // 拼接是 `XArgs` ＋ U+AC00 U+1100，后面接 U+1161 `x`，尾部那对 L+V 合成第二个 U+AC00。
        Assert.Contains("class XArgs\uAC00\uAC00x(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("    \u1161x: XArgs\uAC00\uAC00x", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\u1100\u1161", text, StringComparison.Ordinal);

        // 它上一层是"什么都不合成"（LV ＋ L）的拼接，所以逐字节不变——归一不是见名字就改写。
        Assert.Contains("class XArgs\uAC00\u1100(TypedDict):", text, StringComparison.Ordinal);
    }

    /// <summary>归一后才撞上的两个名字要进碰撞计数器——按原始字节去重看不见它。</summary>
    /// <remarks>
    /// <c>childClassName</c> 归一化的另一半：两个拼接在 NFKC 前字节不同、之后完全相同。
    /// 字段 <c>U+AC00</c> 拿到 <c>XArgs\uAC00</c>；兄弟 <c>U+1100</c> 拿到 <c>XArgs\u1100</c>，
    /// 而**它的**孩子 <c>U+1161</c> 拼成 <c>XArgs\u1100\u1161</c>——合成之后正是
    /// <c>XArgs\uAC00</c>。在拼接处归一，才让按原始字节去重的 <c>usedClassNames</c> 看见这次
    /// 碰撞；不归一的话两个都会被声明，CPython 会把后一个编译成前一个的影子。
    /// </remarks>
    [Fact]
    public void RoutesAFoldCollisionThroughTheCounterThatRawByteDedupWouldMiss()
    {
        static Dictionary<string, object?> Leaf() => ClosedObj(Props(("q", Schema(("type", "string")))), ["q"]);

        var tool = new ToolSdkSchema(
            "x",
            "Colliding jamo joins.",
            JsonSchemaNode.FromRaw(ClosedObj(
                Props(
                    ("\uAC00", Leaf()),
                    ("\u1100", ClosedObj(Props(("\u1161", Leaf())), ["\u1161"]))),
                ["\uAC00", "\u1100"])),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("class XArgs\uAC00(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("class XArgs\uAC002(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("    \u1161: XArgs\uAC002", text, StringComparison.Ordinal);
    }

    /// <summary>参数位的 <c>oneOf</c> 对象也各支具名——注解是两个派生名的联合。</summary>
    /// <remarks>
    /// 输出位那条钉的是同一段代码的另一面：参数位也走
    /// <c>childClassName(frame.className, index + 1)</c>，于是注解是联合而不是退化后的 dict。
    /// </remarks>
    [Fact]
    public void NamesBothBranchesOfAOneOfOfObjectsOnTheArgumentSide()
    {
        var tool = new ToolSdkSchema(
            "x",
            "Union arguments.",
            JsonSchemaNode.FromRaw(Schema(("oneOf", new object?[]
            {
                ClosedObj(Props(("a", Schema(("type", "string")))), ["a"]),
                ClosedObj(Props(("b", Schema(("type", "number")))), ["b"]),
            }))),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("class XArgs1(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("class XArgs2(TypedDict):", text, StringComparison.Ordinal);
        Assert.Contains("async def x(self, args: XArgs1 | XArgs2) -> str:", text, StringComparison.Ordinal);
    }

    /// <summary>封闭对象缺 <c>properties</c> 是**空</c> TypedDict，不是宽松 dict。</summary>
    /// <remarks>
    /// <c>{ type: 'object', additionalProperties: false }</c> 没有 <c>properties</c>，是"什么键都不收"
    /// 的封闭空对象——与校验器和 TS 投影同一读法。退化成 <c>dict[str, Any]</c> 会反过来
    /// 告诉模型"什么键都收"，那是把契约说反。
    /// </remarks>
    [Fact]
    public void DeclaresAClosedEmptyObjectWithOmittedPropertiesAsAnEmptyTypedDict()
    {
        var tool = new ToolSdkSchema(
            "closed",
            "Closed empty object with omitted properties.",
            JsonSchemaNode.FromRaw(ClosedObj(
                Props(("inner", Schema(("type", "object"), ("additionalProperties", false)))),
                ["inner"])),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Matches("class ClosedArgsInner\\(TypedDict\\):\n    pass", text);
        Assert.Contains("    inner: ClosedArgsInner", text, StringComparison.Ordinal);
        Assert.DoesNotContain("dict[str, Any]", text, StringComparison.Ordinal);
    }

    /// <summary>**开放**的空对象是任意 dict。</summary>
    /// <remarks>
    /// 与上一条合起来是开放/封闭的**两个方向**：只判一边时，"全按封闭处理"和"全按开放处理"
    /// 的实现都有一半是绿的。
    /// </remarks>
    [Fact]
    public void DegradesAnOpenObjectWithOmittedPropertiesToDictOfAny()
    {
        Assert.Equal("dict[str, Any]", PyTypes.JsonSchemaToPy(Schema(("type", "object"), ("properties", new Dictionary<string, object?>()))));
        Assert.Equal("dict[str, Any]", PyTypes.JsonSchemaToPy(Schema(("type", "object"))));
    }

    /// <summary>描述发成 docstring；下标名的描述跟在它自己那一行旁边；整体按名字字典序。</summary>
    [Fact]
    public void RendersDocstringsForDescriptionsAndOrdersEmissions()
    {
        var text = PyTypes.RenderToolsSdkPy([Bash(), Exotic()]);

        Assert.Contains("\"\"\"Run a shell command.\"\"\"", text, StringComparison.Ordinal);
        Assert.Contains("# tools[\"my-mcp.tool\"]", text, StringComparison.Ordinal);
        Assert.Contains("#   Exotic name.", text, StringComparison.Ordinal);
        Assert.True(
            text.IndexOf("async def bash", StringComparison.Ordinal)
                < text.IndexOf("# tools[\"my-mcp.tool\"]", StringComparison.Ordinal),
            "bash 在 my-mcp.tool 之前");
    }

    /// <summary>docstring 必须是它自己那个方法体的**第一条语句**。</summary>
    /// <remarks>
    /// Python 只在"函数的第一条语句"位置把字符串算作文档。写在 <c>async def</c> 之上会让第一个
    /// 成为 <c>Tools</c> 类自己的 docstring 之后的都变成死表达式，于是**每个方法都没有文档**——
    /// 而 ptc 模式下这段 SDK 是模型唯一的说明来源。判据同时钉住两件事：签名以 <c>:</c> 收尾
    /// （有 docstring 时不再补 <c> ...</c>），以及下一行就是 8 空格缩进的 docstring。
    /// </remarks>
    [Fact]
    public void PlacesADocstringAsTheFirstStatementOfItsOwnMethodBody()
    {
        var second = Tool("zzz", "Second by name.", Obj(Props()), Schema(("type", "string")));
        var lines = PyTypes.RenderToolsSdkPy([Bash(), second]).Split('\n');

        foreach (var (name, doc) in new[] { ("bash", "Run a shell command."), ("zzz", "Second by name.") })
        {
            var signature = Array.FindIndex(lines, line => line.StartsWith("    async def " + name + "(", StringComparison.Ordinal));
            Assert.True(signature > -1, "找不到 " + name + " 的签名");
            Assert.EndsWith(":", lines[signature]);
            Assert.Equal("        \"\"\"" + doc + "\"\"\"", lines[signature + 1]);
        }

        // 没有 docstring 落在类体的缩进上（那会是一句死表达式）。
        Assert.DoesNotContain(lines, line => line.StartsWith("    \"\"\"", StringComparison.Ordinal));
    }

    /// <summary>下标条目与方法按**名字**排在同一条流里，不是"先方法后注释"。</summary>
    /// <remarks>
    /// <c>a-tool</c> 排在 <c>z</c> 之前，所以下标注释必须在方法之前。另一半是"插进来的注释
    /// 不破坏类体"：<c>z</c> 仍然是那条让 <c>pass</c> 不必出现的语句。
    /// </remarks>
    [Fact]
    public void OrdersSubscriptEntriesAgainstMethodsByName()
    {
        var empty = Obj(Props());
        var text = PyTypes.RenderToolsSdkPy(
        [
            Tool("z", "Last by name.", empty, Schema(("type", "string"))),
            Tool("a-tool", "First by name.", empty, Schema(("type", "string"))),
        ]);

        Assert.True(
            text.IndexOf("# tools[\"a-tool\"]", StringComparison.Ordinal) < text.IndexOf("async def z", StringComparison.Ordinal),
            "a-tool 的注释在 z 的方法之前");
        Assert.DoesNotContain("    pass", text, StringComparison.Ordinal);
    }

    /// <summary>确定性：入参顺序不同、或同一组工具重复传入，产出的字节完全一样。</summary>
    [Fact]
    public void IsDeterministicAcrossInputOrder()
    {
        Assert.Equal(PyTypes.RenderToolsSdkPy([Bash(), Exotic()]), PyTypes.RenderToolsSdkPy([Exotic(), Bash()]));
        Assert.Equal(PyTypes.RenderToolsSdkPy([Bash(), Bash()]), PyTypes.RenderToolsSdkPy([Bash(), Bash()]));
    }

    /// <summary>空工具集发 <c>pass</c> 与最小 import。</summary>
    [Fact]
    public void RendersPassAndMinimalImportForAnEmptyToolSet()
    {
        var text = PyTypes.RenderToolsSdkPy([]);

        Assert.Contains("class Tools(Protocol):", text, StringComparison.Ordinal);
        Assert.Contains("    pass", text, StringComparison.Ordinal);
        Assert.Contains("from typing import Protocol", text, StringComparison.Ordinal);
    }

    /// <summary>没有描述时两者都省掉：方法体退化 <c>: ...</c>，下标条目没有 <c>#   </c> 续行。</summary>
    /// <remarks>
    /// <c>: ...</c> 与"有 docstring"是**互斥**的两种方法体形态，而纯空白描述（<c>" \t\n "</c>）
    /// 折叠成空、按缺席处理——否则会发出一个空的 <c>""""""</c> docstring 或一条裸 <c>#   </c>。
    /// </remarks>
    [Fact]
    public void OmitsTheDocstringAndCommentWhenASchemaHasNoDescription()
    {
        static ToolSdkSchema Undescribed(string name) => Tool(name, string.Empty, Obj(Props()), Schema(("type", "string")));

        var text = PyTypes.RenderToolsSdkPy([Undescribed("plain"), Undescribed("weird-name")]);

        Assert.Contains("async def plain(self, args: dict[str, Any]) -> str: ...", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"\"\"", text, StringComparison.Ordinal);
        Assert.Contains("# tools[\"weird-name\"]", text, StringComparison.Ordinal);
        Assert.DoesNotContain(text.Split('\n'), line => line.StartsWith("    #   ", StringComparison.Ordinal));

        var blank = PyTypes.RenderToolsSdkPy([Undescribed("plain") with { Description = " \t\n " }, Undescribed("weird-name") with { Description = "   " }]);
        Assert.Equal(text, blank);
    }

    /// <summary>开放对象在带内标一句"还允许额外键"，封闭对象不标，封闭空对象发 <c>pass</c>。</summary>
    /// <remarks>
    /// TypedDict 语法表达不了开放性，而注解本来就是建议性的——这一行是模型能看到的**唯一**
    /// "允许额外键"的信号。三条断言各自对着一种形态：开放的带注释、封闭的不带、空的发
    /// <c>pass</c>（否则类体为空、整段不是合法 Python）。
    /// </remarks>
    [Fact]
    public void MarksAnOpenObjectTypedDictAndDeclaresAClosedEmptyObject()
    {
        var tool = new ToolSdkSchema(
            "openness",
            string.Empty,
            JsonSchemaNode.FromRaw(ClosedObj(
                Props(
                    ("open", Schema(
                        ("type", "object"),
                        ("additionalProperties", true),
                        ("properties", Props(("x", Schema(("type", "string"))))),
                        ("required", new object?[] { "x" }))),
                    ("closedEmpty", ClosedObj(Props()))),
                ["open", "closedEmpty"])),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("class OpennessArgsOpen(TypedDict):", text, StringComparison.Ordinal);
        Assert.Matches(
            "class OpennessArgsOpen\\(TypedDict\\):\n    x: str\n    # Additional keys beyond those declared are allowed\\.",
            text);
        Assert.Matches(
            "class OpennessArgs\\(TypedDict\\):\n    open: OpennessArgsOpen\n    closedEmpty: OpennessArgsClosedEmpty\n\n",
            text);
        Assert.Matches("class OpennessArgsClosedEmpty\\(TypedDict\\):\n    pass", text);
        Assert.Contains("    closedEmpty: OpennessArgsClosedEmpty", text, StringComparison.Ordinal);
    }

    /// <summary>深到离谱的数组链不爆调用栈，并在 CPython 的括号上限处退化。</summary>
    /// <remarks>
    /// <para>
    /// 注册表支持无界深度的 schema，渲染器不能在拼提示词时把递归限制重新引进来。
    /// 同时也**不能**发出比 CPython 分词器接受得更多的开括号（200 个同时打开的括号就
    /// <c>SyntaxError: too many nested parentheses</c>），所以链在 180 层退化到 <c>Any</c>——
    /// 那一份不是"更好的注解"，而是**唯一合法的 Python**。
    /// </para>
    /// <para>
    /// 判据钉的是精确形态（180 层 <c>list[</c> 围着 <c>Any</c>）：只判"以 <c>list[list[</c>
    /// 开头、以 <c>]]</c> 结尾"时，一个把 20000 层全发出去的实现也是绿的——那段文本根本解析不了。
    /// </para>
    /// </remarks>
    [Fact]
    public void RendersADeeplyNestedArrayWithoutExhaustingTheStackAndCapsAtTheBracketLimit()
    {
        object? deep = Schema(("type", "string"));
        for (var level = 0; level < 20000; level++)
        {
            deep = Arr(deep);
        }

        var type = PyTypes.JsonSchemaToPy(deep);

        Assert.StartsWith("list[list[", type, StringComparison.Ordinal);
        Assert.EndsWith("]]", type, StringComparison.Ordinal);
        Assert.Equal(Repeat("list[", 180) + "Any" + Repeat("]", 180), type);
        Assert.True(type.Count(character => character == '[') < 200);
    }

    /// <summary>刚好在上限之下的链保持精确；而字段的嵌套从 1 重新起算。</summary>
    /// <remarks>
    /// 179 层仍然发出真实元素类型——封顶只退化"本来就解析不了"的那部分。而字段注解是
    /// 它自己的一行逻辑行，所以穿过一个对象字段到达的同一条链不受对象本身用掉的深度影响。
    /// </remarks>
    [Fact]
    public void KeepsAChainJustUnderTheCapExactAndRestartsNestingPerField()
    {
        object? under = Schema(("type", "string"));
        for (var level = 0; level < 179; level++)
        {
            under = Arr(under);
        }

        Assert.Equal(Repeat("list[", 179) + "str" + Repeat("]", 179), PyTypes.JsonSchemaToPy(under));

        var tool = Tool(
            "deep_field",
            "Deep array under a field.",
            ClosedObj(Props(("rows", under)), ["rows"]),
            Schema(("type", "string")));
        Assert.Contains("    rows: " + Repeat("list[", 179) + "str" + Repeat("]", 179), PyTypes.RenderToolsSdkPy([tool]), StringComparison.Ordinal);
    }

    /// <summary>参数注解是三个发点里最深的那个——它的外层圆括号一直开着。</summary>
    /// <remarks>
    /// <para>
    /// 参数列表的 <c>(</c> 在注解外面仍然是开着的，所以 180 个 <c>list[</c> 加上最内层那个括号
    /// 再加上这个圆括号是 200 上限里的 182。只有一条从根上就全是 <c>oneOf</c> 支、再落进数组的
    /// 参数才会到那儿：根数组本身、或任意层联合之下的数组（支继承外层深度不变）。
    /// </para>
    /// <para>
    /// 四个断言各钉一件事：恰好 180 层时最内层仍是真实类型、多一层退化的**位置**在元素上
    /// 而不是又一层 <c>list[</c>、联合脊柱上括号数仍是 181、以及对象祖先会把同一条链挪到
    /// 181 那个发点（179 层）。
    /// </para>
    /// </remarks>
    [Fact]
    public void CapsTheArgumentAnnotationTheSiteWhoseEnclosingParenStaysOpen()
    {
        static ToolSdkSchema Rooted(int depth)
        {
            object? schema = Schema(("type", "string"), ("const", "x"));
            for (var level = 0; level < depth; level++)
            {
                schema = Arr(schema);
            }

            return new ToolSdkSchema(
                "rooted",
                "Array-rooted parameters.",
                JsonSchemaNode.FromRaw(schema),
                JsonSchemaNode.FromRaw(Schema(("type", "string"))));
        }

        var worst = PyTypes.RenderToolsSdkPy([Rooted(180)]);
        Assert.Contains(
            $"async def rooted(self, args: {Repeat("list[", 180)}Literal[\"x\"]{Repeat("]", 180)}) -> str:",
            worst,
            StringComparison.Ordinal);
        Assert.Equal(181, Annotation(worst).Count(character => character == '['));

        // 再深一层：退化落在**元素**上，所以括号数不可能再涨。
        Assert.Contains(
            $"async def rooted(self, args: {Repeat("list[", 180)}Any{Repeat("]", 180)}) -> str:",
            PyTypes.RenderToolsSdkPy([Rooted(181)]),
            StringComparison.Ordinal);

        // 联合脊柱到同一个 182：`A | B` 不开括号，所以每支都继承外层深度。
        // 三层联合，钉的是"整条 only-oneOf 路径"而不只是单个根联合。
        object? spine = Rooted(180).Parameters.Raw;
        for (var level = 0; level < 3; level++)
        {
            spine = Schema(("oneOf", new object?[] { spine, Schema(("type", "string")) }));
        }

        var text = PyTypes.RenderToolsSdkPy(
        [
            new ToolSdkSchema("rooted", "Array-rooted parameters.", JsonSchemaNode.FromRaw(spine), JsonSchemaNode.FromRaw(Schema(("type", "string")))),
        ]);
        Assert.Contains(
            $"args: {Repeat("list[", 180)}Literal[\"x\"]{Repeat("]", 180)} | str | str | str) -> str:",
            text,
            StringComparison.Ordinal);
        Assert.Equal(181, Annotation(text).Count(character => character == '['));

        // 对象祖先是那条路径的边界：它声明的字段是类体里的一行，于是同一条链落在 181 那个发点上。
        var boxed = PyTypes.RenderToolsSdkPy(
        [
            new ToolSdkSchema(
                "rooted",
                "Array-rooted parameters.",
                JsonSchemaNode.FromRaw(ClosedObj(Props(("rows", Rooted(180).Parameters.Raw)), ["rows"])),
                JsonSchemaNode.FromRaw(Schema(("type", "string")))),
        ]);
        Assert.Contains("    rows: " + Repeat("list[", 179) + "Any" + Repeat("]", 179), boxed, StringComparison.Ordinal);
    }

    /// <summary>深 <c>oneOf</c> 链对深度**线性**（不做每层的重新物化）。</summary>
    /// <remarks>
    /// <para>
    /// 每一层是两分支的 <c>oneOf</c>、第一支递归。若每层都把累积的联合串拼一遍就是 Θ(depth²)，
    /// 这个深度上约 350 亿次字符拷贝——从"跑得慢一点"到"根本跑不完"。所以渲染器先搭骨架、
    /// 只在根上物化一次（见 <c>TypeText</c>）。
    /// </para>
    /// <para>
    /// 结果**故意不封顶**（与 <c>list</c> 的嵌套不同）：任意长的 <c>A | B | …</c> 语法合法，
    /// 只有 CPython 的 <c>compile()</c> 会在左嵌套 <c>BinOp</c> 脊柱上撞 C 递归——而这段文本
    /// 是提示词，没有任何东西去编译它。
    /// </para>
    /// </remarks>
    [Fact]
    public void RendersADeeplyNestedOneOfChainInLinearTime()
    {
        const int Depth = 100000;
        object? deep = Schema(("type", "string"));
        for (var level = 0; level < Depth; level++)
        {
            deep = Schema(("oneOf", new object?[] { deep, Schema(("type", "null")) }));
        }

        var type = PyTypes.JsonSchemaToPy(deep);

        Assert.StartsWith("str | None", type, StringComparison.Ordinal);
        Assert.EndsWith(" | None", type, StringComparison.Ordinal);
        Assert.Equal("str".Length + (" | None".Length * Depth), type.Length);
    }

    /// <summary>深 <c>oneOf</c> 对象链的名字也有界（传播时就截断）。</summary>
    /// <remarks>
    /// 每一层是 <c>oneOf</c>，第二支是具名的封闭空对象、第一支递归——于是每层都有一个对象节点，
    /// 各传播一个"长一段"的类名基。不在**传播处**截断的话，分配时每层都要切一次越来越长的串，
    /// 整体 Θ(depth²)。断言的形态是"最长类名有界"＋"文本还在"，而深度本身就是那条绊索：
    /// 退化会先超时。
    /// </remarks>
    [Fact]
    public void NamesADeepOneOfObjectChainInLinearTime()
    {
        const int Depth = 60000;
        object? deep = ClosedObj(Props());
        for (var level = 0; level < Depth; level++)
        {
            deep = Schema(("oneOf", new object?[] { deep, ClosedObj(Props()) }));
        }

        var tool = new ToolSdkSchema(
            "deep",
            "Deep oneOf-object chain.",
            JsonSchemaNode.FromRaw(ClosedObj(Props(("root", deep)), ["root"])),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.True(LongestTypedDictClassName(text) <= 140, $"最长类名 {LongestTypedDictClassName(text)}");
        Assert.Contains("class Tools(Protocol):", text, StringComparison.Ordinal);
    }

    /// <summary>工具名超过基长上限时类名被封顶。</summary>
    /// <remarks>
    /// 根类名基是 <c>${camelCase(name)}Args</c>，一个很长的工具名会让它超过 120，
    /// 于是 <c>allocateClassName</c> 要截断它。
    /// </remarks>
    [Fact]
    public void CapsTheClassNameForAToolWhoseNameExceedsTheBaseLimit()
    {
        var tool = new ToolSdkSchema(
            "x_" + Repeat("a", 200),
            "Long name.",
            JsonSchemaNode.FromRaw(ClosedObj(Props(("f", Schema(("type", "string")))), ["f"])),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.True(LongestTypedDictClassName(text) <= 140, $"最长类名 {LongestTypedDictClassName(text)}");
        Assert.Contains("class Tools(Protocol):", text, StringComparison.Ordinal);
    }

    /// <summary>整组工具都是下标形态时也要发 <c>pass</c>——注释不是语句。</summary>
    [Fact]
    public void EmitsPassForASubscriptOnlyToolSet()
    {
        var tool = Tool("my-exotic.tool", string.Empty, Obj(Props()), Schema(("type", "string")));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Matches("class Tools\\(Protocol\\):\n    pass\n    # tools\\[\"my-exotic\\.tool\"\\]", text);
    }

    /// <summary>会被改名改编的字段名整体降级；dunder 形态不受影响。</summary>
    /// <remarks>
    /// 类语法的 TypedDict 会把"前双下划线且非 dunder"的注解改成 <c>_ClassName__token</c>——
    /// 那已经是另一个 JSON 键了。而 <c>__meta__</c> 这种 dunder 形态不会被改编，照样写得出。
    /// </remarks>
    [Fact]
    public void DegradesAFieldThatWouldBeNameMangledWhileKeepingDunders()
    {
        var mangler = new ToolSdkSchema(
            "mangler",
            string.Empty,
            JsonSchemaNode.FromRaw(ClosedObj(Props(("__token", Schema(("type", "string")))), ["__token"])),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([mangler]);

        Assert.Contains("async def mangler(self, args: dict[str, Any]) -> str: ...", text, StringComparison.Ordinal);
        Assert.DoesNotContain("__token:", text, StringComparison.Ordinal);

        var dunder = new ToolSdkSchema(
            "dunder",
            string.Empty,
            JsonSchemaNode.FromRaw(ClosedObj(Props(("__meta__", Schema(("type", "string")))), ["__meta__"])),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));
        Assert.Contains("    __meta__: str", PyTypes.RenderToolsSdkPy([dunder]), StringComparison.Ordinal);
    }

    /// <summary><c>__debug__</c> 字段整体降级——它不是关键字，但 CPython 拒绝给它赋值。</summary>
    /// <remarks>
    /// 它是合法标识符、也是 dunder 形态，所以标识符规则与改名改编规则都放行；但 CPython 在
    /// **编译期**拒绝这条注解（<c>SyntaxError: cannot assign to __debug__</c>）。而这段块是
    /// ptc 模式下唯一的 SDK，必须永远解析得了。
    /// </remarks>
    [Fact]
    public void DegradesAnObjectWithADebugField()
    {
        var tool = new ToolSdkSchema(
            "debugger",
            string.Empty,
            JsonSchemaNode.FromRaw(ClosedObj(Props(("__debug__", Schema(("type", "string")))), ["__debug__"])),
            JsonSchemaNode.FromRaw(Schema(("type", "string"))));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains("async def debugger(self, args: dict[str, Any]) -> str: ...", text, StringComparison.Ordinal);
        Assert.DoesNotContain("__debug__", text, StringComparison.Ordinal);
    }

    /// <summary>所有下划线开头的工具名都走下标——一条规则盖住全家。</summary>
    /// <remarks>
    /// <c>_foo</c> 与 <c>__meta__</c> 都是合法 Python 属性，不像异形名或硬关键字，可整族都走
    /// <c>tools[name]</c>。真正会坏的只是其中一部分形态（<c>__token</c> 在模型自己的类里被
    /// 改名改编；<c>__class__</c> 这种 <c>object</c> 上已有的 dunder 在 <c>__getattr__</c> 之前
    /// 就解析掉），所以是**族规则**把 <c>_foo</c> 与 <c>__meta__</c> 一起送过去的，
    /// 而不是这两个名字自己有缺陷。
    /// </remarks>
    [Fact]
    public void RoutesEveryUnderscoreLeadingToolNameToSubscriptAccess()
    {
        static ToolSdkSchema Make(string name) => Tool(name, "Leading underscore.", Obj(Props()), Schema(("type", "string")));

        var text = PyTypes.RenderToolsSdkPy([Make("_foo"), Make("__meta__"), Make("__token")]);

        foreach (var name in new[] { "_foo", "__meta__", "__token" })
        {
            Assert.Contains($"# tools[{JsText.Quote(name)}](args: dict[str, Any]) -> str", text, StringComparison.Ordinal);
            Assert.DoesNotContain($"async def {name}(", text, StringComparison.Ordinal);
        }

        Assert.Contains("    pass\n", text, StringComparison.Ordinal);
    }

    /// <summary>工具名走的是 <c>Literal</c> 那条路依赖的同一次 JSON 引用。</summary>
    /// <remarks>
    /// 名字里可能出现孤立代理（<c>"\ud800"</c> 过了 <c>JSON.parse</c> 就是它），而这条路背后
    /// **没有** UNPRINTABLE / LONE_SURROGATE 兜底，只有 ES2019 的良构序列化。原样发出去会让
    /// 整段 SDK 无法编译，与 <c>Literal[…]</c> 那条一字不差。
    /// </remarks>
    [Fact]
    public void QuotesAToolNameThroughTheSameJsonStringifyTheLiteralPathDependsOn()
    {
        var tool = Tool("a\uD800b", "Lone surrogate in the name.", Obj(Props()), Schema(("type", "string")));

        var text = PyTypes.RenderToolsSdkPy([tool]);

        Assert.Contains(@"# tools[""a\ud800b""](args: dict[str, Any]) -> str", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\uD800", text, StringComparison.Ordinal);
    }

    /// <summary>描述里的引号与反斜杠要转义，否则 docstring 不成立。</summary>
    /// <remarks>
    /// 以 <c>"</c> 结尾、或末尾有奇数个反斜杠的描述，否则会与闭合三引号合并（或把它逃掉）——
    /// 而这段块是 ptc 模式下唯一的 SDK，必须永远解析。
    /// </remarks>
    [Fact]
    public void EscapesQuotesAndBackslashesInDescriptions()
    {
        // 期望值转义写：`\"` 是 Python 源码里的一个转义引号，`\\` 是一个转义反斜杠。
        Assert.Contains("\"\"\"ends in a quote\\\"\"\"\"", PyTypes.RenderToolsSdkPy([Described("ends in a quote\"")]), StringComparison.Ordinal);
        // 期望值是 """ends in a backslash\\"""（反斜杠被加倍）。三引号与两枚反斜杠用构造写，免得上一条那种"多数一个引号"。
        var trailingBackslash = new string('"', 3) + "ends in a backslash" + new string('\\', 2) + new string('"', 3);
        Assert.Contains(trailingBackslash, PyTypes.RenderToolsSdkPy([Described("ends in a backslash\\")]), StringComparison.Ordinal);
        Assert.Contains("\"\"\"contains \\\"\\\"\\\" triple quote\"\"\"", PyTypes.RenderToolsSdkPy([Described("contains \"\"\" triple quote")]), StringComparison.Ordinal);
    }

    /// <summary>不可打印的控制字符要转义——CPython 压根拒绝源码里的 NUL。</summary>
    /// <remarks>
    /// <para>
    /// <c>compile()</c> 对源码里**任何位置**的 NUL 都报
    /// <c>SyntaxError: source code string cannot contain null bytes</c>，字符串字面量与 <c>#</c>
    /// 注释里一样拒。所以一个活下来的 NUL 就能让这段块——ptc 模式下唯一的 SDK——完全解析不了。
    /// 空白折叠不会去掉它（NUL 不是空白），发成可见转义才既保住可解析、又让模型看见 schema 说了什么。
    /// </para>
    /// <para>
    /// 两个发点都要判：方法 docstring 与 <c>#</c> 字段注释。docstring 那边的反斜杠会被同一次
    /// 转义加倍（那是"别把闭合三引号逃掉"的那条规则），于是 Python 解回来正是注释里直接看到的
    /// <c>\x00</c>；两边都不带那个字节。
    /// </para>
    /// </remarks>
    [Fact]
    public void EscapesUnprintableControlCharacters()
    {
        var nul = PyTypes.RenderToolsSdkPy([Described("before\u0000after")]);
        Assert.DoesNotContain("\u0000", nul, StringComparison.Ordinal);
        Assert.Contains(@"""""before\\x00after""""""", nul, StringComparison.Ordinal);
        Assert.Contains(@"# before\x00after", nul, StringComparison.Ordinal);

        // 其余 C0 与 DEL 走同一条路；TAB / LF / CR 到不了这里（空白折叠先把它们折成空格）。
        Assert.Contains(@"bell\x07esc\x1bdel\x7f", PyTypes.RenderToolsSdkPy([Described("bell\u0007esc\u001bdel\u007f")]), StringComparison.Ordinal);
        Assert.Contains(@"""""tab newline cr""""""", PyTypes.RenderToolsSdkPy([Described("tab\tnewline\ncr\r")]), StringComparison.Ordinal);

        // 没有一个 C1 是 ECMAScript 空白（TAB/VT/FF/SP/NBSP/ZWNBSP/Zs ＋ LF/CR/LS/PS），
        // 所以折叠不吃 U+0080–U+009F，是转义把它们挡在 docstring 外面。NBSP 是空白，被折掉。
        var nel = PyTypes.RenderToolsSdkPy([Described("a\u0085b")]);
        Assert.DoesNotContain("\u0085", nel, StringComparison.Ordinal);
        Assert.Contains(@"# a\x85b", nel, StringComparison.Ordinal);
        Assert.Contains(@"csi\x9bst\x9cend\x9f", PyTypes.RenderToolsSdkPy([Described("csi\u009bst\u009cend\u009f")]), StringComparison.Ordinal);
        Assert.Contains(@"""""nb sp""""""", PyTypes.RenderToolsSdkPy([Described("nb\u00a0sp")]), StringComparison.Ordinal);

        // `Cf` 格式字符按类别通过（不是按"可转义"）：U+00AD 能塞进 `\xNN`，其余要第二种形态。
        // 它们既不终止 Python 字符串字面量也不终止 `#` 注释，所以码位原样留着、块照样可解析。
        Assert.Contains("\"\"\"zero\u200bwidth\"\"\"", PyTypes.RenderToolsSdkPy([Described("zero\u200bwidth")]), StringComparison.Ordinal);

        // 活下来的控制字符两边的空白不等于"没有描述"。
        Assert.Contains(@"# \x85", PyTypes.RenderToolsSdkPy([Described(" \u0085 ")]), StringComparison.Ordinal);
    }

    /// <summary>未成对代理要转义——它让源码无法编码。</summary>
    /// <remarks>
    /// 这是"NUL 那一类"，不是"看不见的字符那一类"：Python 源码必须能编成 UTF-8，而
    /// <c>compile()</c> 对字符串字面量与 <c>#</c> 注释里的孤立代理都报
    /// <c>UnicodeEncodeError: surrogates not allowed</c>。线上的描述能到达这里：
    /// 对 <c>"\ud800"</c> 转义做 <c>JSON.parse</c> 得到的正是它。
    /// </remarks>
    [Fact]
    public void EscapesUnpairedSurrogates()
    {
        var high = PyTypes.RenderToolsSdkPy([Described("a\uD800b")]);
        Assert.DoesNotContain("\uD800", high, StringComparison.Ordinal);
        Assert.Contains(@"# a\ud800b", high, StringComparison.Ordinal);
        Assert.Contains(@"""""a\\ud800b""""""", high, StringComparison.Ordinal);

        // 孤立低代理同样编不出来，而 `\xNN` 两种都到不了。
        Assert.Contains(@"# a\udfffb", PyTypes.RenderToolsSdkPy([Described("a\uDFFFb")]), StringComparison.Ordinal);

        // 良构的代理对是**一个**星平面码位、不是两个代理——那正是正则 `u` 标志画的线，
        // 所以表情符号原样活下来。
        Assert.Contains("\"\"\"emoji \U0001F600 ok\"\"\"", PyTypes.RenderToolsSdkPy([Described("emoji \U0001F600 ok")]), StringComparison.Ordinal);
    }

    /// <summary>造一棵原始 schema 树。</summary>
    /// <param name="entries">键值对。</param>
    /// <returns>字典形状的树。</returns>
    private static Dictionary<string, object?> Schema(params (string Key, object? Value)[] entries)
    {
        var schema = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            schema[key] = value;
        }

        return schema;
    }

    /// <summary>属性表。</summary>
    /// <param name="entries">字段名与节点。</param>
    /// <returns>属性表。</returns>
    private static Dictionary<string, object?> Props(params (string Name, object? Node)[] entries)
    {
        var properties = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, node) in entries)
        {
            properties[name] = node;
        }

        return properties;
    }

    /// <summary>一个开放的对象节点（参数位最常见的那种）。</summary>
    /// <param name="properties">属性表。</param>
    /// <param name="required">必填名；<see langword="null"/> 表示不带 <c>required</c> 键。</param>
    /// <returns>节点。</returns>
    private static Dictionary<string, object?> Obj(Dictionary<string, object?> properties, string[]? required = null) =>
        required is null
            ? Schema(("type", "object"), ("properties", properties))
            : Schema(("type", "object"), ("properties", properties), ("required", required));

    /// <summary>一个封闭的对象节点（<c>additionalProperties: false</c>）。</summary>
    /// <param name="properties">属性表。</param>
    /// <param name="required">必填名；<see langword="null"/> 表示不带 <c>required</c> 键。</param>
    /// <returns>节点。</returns>
    private static Dictionary<string, object?> ClosedObj(Dictionary<string, object?> properties, string[]? required = null) =>
        required is null
            ? Schema(("type", "object"), ("additionalProperties", false), ("properties", properties))
            : Schema(("type", "object"), ("additionalProperties", false), ("properties", properties), ("required", required));

    /// <summary>一个数组节点。</summary>
    /// <param name="items">元素节点。</param>
    /// <returns>节点。</returns>
    private static Dictionary<string, object?> Arr(object? items) => Schema(("type", "array"), ("items", items));

    /// <summary>最长的一个 <c>class …(TypedDict):</c> 名字的长度。</summary>
    /// <param name="text">整段 SDK。</param>
    /// <returns>最长名字的字符数（没有声明时是 0）。</returns>
    /// <remarks>
    /// 逐行扫而不是用正则：这里的名字是**任意 Unicode**，而 .NET 的 <c>\w</c> 与 JS 的
    /// <c>\w</c> 都只覆盖一部分字母，用它量长度会悄悄漏掉星平面名字。
    /// </remarks>
    private static int LongestTypedDictClassName(string text)
    {
        var longest = 0;
        foreach (var line in text.Split('\n'))
        {
            const string Prefix = "class ";
            const string Suffix = "(TypedDict):";
            if (!line.StartsWith(Prefix, StringComparison.Ordinal) || !line.EndsWith(Suffix, StringComparison.Ordinal))
            {
                continue;
            }

            longest = Math.Max(longest, line.Length - Prefix.Length - Suffix.Length);
        }

        return longest;
    }

    /// <summary>唯一那个 <c>class …(TypedDict):</c> 的名字。</summary>
    /// <param name="text">整段 SDK。</param>
    /// <returns>类名。</returns>
    /// <exception cref="InvalidOperationException">声明的类不是恰好一个。</exception>
    private static string SingleTypedDictClassName(string text)
    {
        var names = text
            .Split('\n')
            .Where(line => line.StartsWith("class ", StringComparison.Ordinal) && line.EndsWith("(TypedDict):", StringComparison.Ordinal))
            .Select(line => line["class ".Length..^"(TypedDict):".Length])
            .ToList();
        return names.Count == 1 ? names[0] : throw new InvalidOperationException($"expected one TypedDict, got {names.Count}");
    }

    /// <summary>把一段文本重复若干次。</summary>
    /// <param name="text">文本。</param>
    /// <param name="count">次数。</param>
    /// <returns>拼接结果。</returns>
    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    /// <summary>取参数注解那一段（<c>async def f(self, args: …) -> str:</c> 里的省略号）。</summary>
    /// <param name="text">整段 SDK。</param>
    /// <returns>注解文本。</returns>
    private static string Annotation(string text) =>
        text.Split("async def rooted(self, args: ")[1].Split(") -> str:")[0];

    /// <summary>上游夹具里的 <c>described(description)</c>：同上一个描述出现在两个发点上。</summary>
    /// <param name="description">描述。</param>
    /// <returns>工具。</returns>
    private static ToolSdkSchema Described(string description) => Tool(
        "weird",
        description,
        Obj(Props(("field", Schema(("type", "string"), ("description", description)))), ["field"]),
        Schema(("type", "string")));

    /// <summary>造一个工具 schema。</summary>
    /// <param name="name">名字。</param>
    /// <param name="description">描述。</param>
    /// <param name="parameters">参数节点。</param>
    /// <param name="output">输出节点。</param>
    /// <returns>工具的 SDK schema。</returns>
    private static ToolSdkSchema Tool(
        string name,
        string description,
        Dictionary<string, object?> parameters,
        Dictionary<string, object?> output) =>
        new(name, description, JsonSchemaNode.FromRaw(parameters), JsonSchemaNode.FromRaw(output));

    /// <summary>上游夹具里的 <c>bash</c>。</summary>
    /// <returns>工具。</returns>
    private static ToolSdkSchema Bash() => Tool(
        "bash",
        "Run a shell command.",
        Obj(Props(("command", Schema(("type", "string")))), ["command"]),
        Schema(("type", "string")));

    /// <summary>上游夹具里的 <c>exotic</c>（异形名）。</summary>
    /// <returns>工具。</returns>
    private static ToolSdkSchema Exotic() => Tool(
        "my-mcp.tool",
        "Exotic name.",
        Obj(Props()),
        Schema(("type", "string")));

    /// <summary>上游夹具里的 <c>reserved</c>（硬关键字）。</summary>
    /// <returns>工具。</returns>
    private static ToolSdkSchema Reserved() => Tool(
        "class",
        "Uses a reserved Python word.",
        Obj(Props()),
        Schema(("type", "string")));
}
