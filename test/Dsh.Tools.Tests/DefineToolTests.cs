namespace Dsh.Tools.Tests;

using Dsh.Ai;
using Dsh.Infra;

/// <summary>
/// <see cref="DefineTool"/> 的判据（上游 <c>tools.spec.ts</c> 里 <c>defineTool</c> 的
/// **6 个 <c>it</c>**，加 11 条自有）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它守的是"作者面的声明怎么变成一个注册表能用的定义"，四件事各自可红。</b>
/// ① 两棵 schema 在定义时就编译（而不是交给调用方去编译）；② 工具体之前有一道硬校验，
/// 不合法抛 <see cref="ToolArgsError"/> 而不是让工具体自己发现；③ 三个"只给人看"的回调
/// 在参数不合法时**退化**而不是抛——它们会跑在会话日志重放上，拿到的是任意历史参数；
/// ④ 七个可选项没给就是"没有"，不是"给了个空的"。
/// </para>
/// <para>
/// <b>上游那 6 条里有一条在本仓不成立：<c>throws when timeoutMs is non-finite</c>。</b>
/// 本仓的 <see cref="DefineToolOptions.TimeoutMs"/> 是 <see cref="int"/>，
/// <c>Infinity</c> 与 <c>NaN</c> 根本写不进去——这条判据没有落点（`C288`）。
/// 同时它也把上游那条判据的**另一半**（<c>0</c> 与负数）留了下来，那两格照样可红。
/// </para>
/// <para>
/// <b>自带 11 条的理由分三类。</b> 其一是上游被"夹具"而不是被这条路径覆盖的：
/// 上游那 6 条全部经 <c>defineContentToolFixture</c>，而那层夹具在本仓没有对应物，
/// 于是"定义的四个字段真的落到 <see cref="ToolDefinition"/> 上"这件事要自己钉；
/// 其二是**编译**这一步：参数根从"逐属性 map"变成"隐式开放的对象根"、输出根从
/// <c>{ type: 'json' }</c> 变成 <c>{ }</c>，这两条只有读了编译产物才分得清"编译了"与
/// "原样塞进去"；其三是本片新落的类型词汇：<c>Card</c> 比事例类型粗（两个检索共用一个）、
/// <see cref="ToolCallKind"/> 的缺省是 <see cref="ToolCallKind.Other"/>、
/// <c>IsError</c> 由事例类型决定——三条都是"写错也不报错、只会在某天读错"的地方。
/// </para>
/// <para>
/// <b>没写的判据与理由。</b> 上游 <c>preserves inline enum and const literals in inferred
/// arguments</c> 是**纯类型级**的（<c>expectTypeOf</c> 判 <c>args</c> 的推断类型），本仓没有
/// 对应物（`C288`）；<c>attaches a positive-finite timeoutMs</c> 与 <c>omits timeoutMs</c>
/// 两条在下面按名字保留，但夹具换成 <see cref="DefineTool.Create"/> 直调——
/// 上游那个 <c>defineContentToolFixture</c> 只是"用 <c>defineTool</c> 拼一个回内容的工具"的
/// 糖，本仓没有消费者之前不落（同 §184 对没有消费者的 API 的处置）。
/// </para>
/// </remarks>
public sealed class DefineToolTests
{
    // ── 上游 1:1（5 条；第 6 条 non-finite 在本仓不成立） ──────────────────────

    [Fact]
    public void AttachesAPositiveTimeoutToTheDefinition()
    {
        Assert.Equal(30_000, Echo(timeoutMs: 30_000).TimeoutMs);
    }

    [Fact]
    public void OmitsTheTimeoutWhenItIsNotDeclared()
    {
        Assert.Null(Echo().TimeoutMs);
    }

    [Fact]
    public void RejectsAZeroOrNegativeTimeout()
    {
        // 文案逐字：上游 `defineTool(${name}): timeoutMs must be a positive finite number`。
        var zero = Assert.Throws<InvalidOperationException>(() => Echo(timeoutMs: 0));
        Assert.Equal("defineTool(echo): timeoutMs must be a positive finite number", zero.Message);

        var negative = Assert.Throws<InvalidOperationException>(() => Echo(timeoutMs: -5));
        Assert.Equal("defineTool(echo): timeoutMs must be a positive finite number", negative.Message);
    }

    [Fact]
    public void ThreadsTheTwoPresentersOntoTheDefinition()
    {
        var tool = Echo(
            presentCall: args => new ToolCallView.GenericCard($"Open {Path(args)}", ToolCallKind.Read, Path(args)),
            presentResult: (args, result) => new ToolResultView.GenericCard($"Opened {Path(args)}", result.Content));

        var call = Assert.IsType<ToolCallView.GenericCard>(
            Require(tool.PresentCall!(Pair("path", "/a")), "presentCall").Value);
        Assert.Equal("Open /a", call.Title);
        Assert.Equal(ToolCallKind.Read, call.Kind);

        var result = Assert.IsType<ToolResultView.GenericCard>(
            Require(
                tool.PresentResult!(Pair("path", "/a"), new ToolResult([new TextBlock("x")], IsError: false)),
                "presentResult").Value);
        Assert.Equal("Opened /a", result.Title);
        Assert.Equal("generic", result.Card);
    }

    [Fact]
    public void LeavesThePresentersAbsentWhenTheyAreNotDeclared()
    {
        var tool = Echo();

        Assert.Null(tool.PresentCall);
        Assert.Null(tool.PresentResult);
        Assert.Null(tool.IsConcurrencySafe);
        Assert.Null(tool.ProjectContent);
        Assert.Null(tool.FinalizeContent);
    }

    [Fact]
    public void ValidatesPresenterArgumentsSoftlySoReplayNeverThrows()
    {
        // 与 `Execute` 相反：展示跑在**重放**任意历史参数的路径上（可能来自更老的 schema），
        // 抛出去等于一次重放把 UI 打死。所以这里判的是"不抛且退化"，不是"抛得好不好"。
        var tool = Echo(
            presentCall: args => new ToolCallView.GenericCard(Path(args)),
            presentResult: (_args, result) => new ToolResultView.GenericCard("open", result.Content));

        Assert.False(tool.PresentCall!(Pair("wrong", 1)).HasValue);
        Assert.False(tool.PresentResult!(Schema(), new ToolResult([], IsError: false)).HasValue);

        // 正对照：同一对回调在合法参数上并不退化成 null——否则上面两条可以靠"永远返回 null"全绿。
        Assert.True(tool.PresentCall!(Pair("path", "/a")).HasValue);
        Assert.True(tool.PresentResult!(Pair("path", "/a"), new ToolResult([], IsError: false)).HasValue);
    }

    // ── 自有（11 条） ────────────────────────────────────────────────────────

    [Fact]
    public async Task RejectsMalformedArgumentsBeforeTheBodyRuns()
    {
        var bodyCalls = 0;
        var tool = Echo(execute: (args, _) =>
        {
            bodyCalls++;
            return Task.FromResult<object?>(args);
        });

        var error = await Assert.ThrowsAsync<ToolArgsError>(() => tool.Execute(Pair("wrong", 1), Context()));

        // 违规文案与 `AuthorSchema.ValidateArgs` 同一份：定义里的校验器是编译后的那棵树，
        // 不是另一套判断，所以两处必须逐字相等。
        Assert.Equal(AuthorSchema.ValidateArgs(ParameterSpec(), Pair("wrong", 1)), error.Violations);
        Assert.Equal("invalid arguments: missing required property \"path\"", error.Message);
        Assert.Equal(0, bodyCalls);
    }

    [Fact]
    public async Task RunsTheBodyWithTheArgumentsItValidated()
    {
        var seen = new List<object?>();
        var tool = Echo(execute: (args, _) =>
        {
            seen.Add(args);
            return Task.FromResult<object?>("done");
        });

        var value = await tool.Execute(Pair("path", "/a"), Context());

        Assert.Equal("done", value);
        var passed = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(Assert.Single(seen));
        Assert.Equal("/a", passed["path"]);
    }

    [Fact]
    public void CompilesTheParameterRootIntoAnImplicitOpenObject()
    {
        // 作者面写的是"逐属性的 map"，交给模型的必须是**对象根**：type/properties/required 三样
        // 都是编译期加上去的，原样塞进去只会得到一张没有 `type` 的字典。
        var parameters = Echo().Schema.Parameters;

        Assert.Equal("object", parameters["type"]);
        var properties = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(parameters["properties"]);
        Assert.Equal("string", Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(properties["path"])["type"]);
        Assert.Equal(["path"], Assert.IsAssignableFrom<IReadOnlyList<object?>>(parameters["required"]));
    }

    [Fact]
    public void CompilesTheOutputRootSoTheAuthorOnlyJsonNodeLosesItsType()
    {
        // `{ type: 'json' }` 是作者面独有的节点，编译成"只带注解的空 schema"——于是"编译过"
        // 与"原样塞进去"在这条判据上分得开（后者会留着 `type: 'json'`）。
        var tool = DefineTool.Create(new DefineToolOptions
        {
            Name = "echo",
            Description = "echo",
            Parameters = ParameterSpec(),
            Output = new ToolOutputSpec(Schema(("type", "json")), (_, _) => []),
            Execute = (args, _) => Task.FromResult<object?>(args),
        });

        var raw = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(tool.Output.Schema.Raw);
        Assert.False(raw.ContainsKey("type"));
    }

    [Fact]
    public void CarriesNameDescriptionAndDeferLoadingOntoTheSchema()
    {
        var plain = Echo();
        Assert.Equal("echo", plain.Schema.Name);
        Assert.Equal("echo a path", plain.Schema.Description);
        Assert.False(plain.Schema.DeferLoading);

        Assert.True(Echo(deferLoading: true).Schema.DeferLoading);
    }

    [Fact]
    public void TreatsAnInvalidConcurrencyProbeAsExclusiveWithoutThrowing()
    {
        var probed = 0;
        var tool = Echo(isConcurrencySafe: _ =>
        {
            probed++;
            return true;
        });

        Assert.False(tool.IsConcurrencySafe!(Pair("wrong", 1)));
        Assert.Equal(0, probed); // 软校验先挡下，用户谓词根本不该被问到

        Assert.True(tool.IsConcurrencySafe!(Pair("path", "/a")));
        Assert.Equal(1, probed);
    }

    [Fact]
    public void CollectsDeferredContextsInCallOrder()
    {
        var context = Context();
        var first = User("m1", "first");
        var second = User("m2", "second");

        context.DeferContext(first);
        context.DeferContext(second);

        Assert.Equal([first, second], context.DeferredContexts);
    }

    [Fact]
    public void ConcludesTheTurnOnlyWhenAsked()
    {
        var context = Context();
        Assert.False(context.ConcludesTurn);

        context.ConcludeTurn();

        Assert.True(context.ConcludesTurn);
    }

    [Fact]
    public void DefaultsTheCallKindToOther()
    {
        // 上游 `kind?: ToolCallKind` 的缺省是 `'other'`。若照上游的书写顺序排（read 占 0），
        // "调用方没给"会静默变成"这是一次读"——所以 `Other` 必须占 0，且这条要有判据。
        Assert.Equal(ToolCallKind.Other, default);
        Assert.NotEqual(ToolCallKind.Read, default);

        var card = new ToolCallView.GenericCard("t");
        Assert.Equal(ToolCallKind.Other, card.Kind);
    }

    [Fact]
    public void SharesOneCardValueAcrossTheTwoVariantsOfOneFamily()
    {
        // `Card` 之所以留着，是因为它**比事例类型粗**：两种检索共用一个 `search`、
        // 两种 web 共用一个 `web`，UI 可以合法地把它们当一类画。一一对应的那三支
        // （generic / terminal / diff）各自不同，所以"两个事例共用一个值"只发生在两族上。
        var search = new ToolResultView[]
        {
            new ToolResultView.SearchMatchesCard([], Truncated: false, Total: 0),
            new ToolResultView.SearchPathsCard([], Truncated: false, Total: 0),
        };
        Assert.All(search, view => Assert.Equal("search", view.Value switch
        {
            ToolResultView.SearchMatchesCard matches => matches.Card,
            ToolResultView.SearchPathsCard paths => paths.Card,
            null => throw new InvalidOperationException("no content"),
            _ => throw new InvalidOperationException("unexpected card"),
        }));

        var web = new ToolResultView[]
        {
            new ToolResultView.WebSearchCard([], Truncated: false),
            new ToolResultView.WebFetchCard("https://e", 200, Truncated: false),
        };
        Assert.All(web, view => Assert.Equal("web", view.Value switch
        {
            ToolResultView.WebSearchCard searchCard => searchCard.Card,
            ToolResultView.WebFetchCard fetchCard => fetchCard.Card,
            null => throw new InvalidOperationException("no content"),
            _ => throw new InvalidOperationException("unexpected card"),
        }));

        Assert.Equal("generic", new ToolResultView.GenericCard().Card);
        Assert.Equal("terminal", new ToolResultView.TerminalCard().Card);
        Assert.Equal("diff", new ToolResultView.DiffCard([]).Card);
    }

    [Fact]
    public void ReportsTheErrorFlagFromTheResultVariantNotFromAField()
    {
        ToolExecutionResult success = new ToolExecutionResult.Success("v", []);
        ToolExecutionResult failure = new ToolExecutionResult.Failure(new ToolFailure("boom"), []);

        Assert.False(success.Value is ToolExecutionResult.Success { IsError: true });
        Assert.False(Assert.IsType<ToolExecutionResult.Success>(success.Value).IsError);
        Assert.True(Assert.IsType<ToolExecutionResult.Failure>(failure.Value).IsError);
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>作者面的参数 spec：一个必填的 <c>path</c>。</summary>
    private static Dictionary<string, object?> ParameterSpec() =>
        Schema(("path", Schema(("type", "string"), ("required", true))));

    /// <summary>
    /// 上游 <c>defineContentToolFixture</c> 的最小等价物：一个回显参数的工具。
    /// </summary>
    /// <remarks>
    /// 上游那个夹具多出的一件事是"把返回值包成 <see cref="TextBlock"/> 列表"，本片还没有内容
    /// 策略那一层，所以这里只留"参数进、参数出"——判据关心的是定义怎么装配，不是内容怎么渲染。
    /// </remarks>
    private static ToolDefinition Echo(
        int? timeoutMs = null,
        bool deferLoading = false,
        Func<object?, ToolRunContext, Task<object?>>? execute = null,
        Func<object?, bool>? isConcurrencySafe = null,
        Func<object?, ToolCallView?>? presentCall = null,
        Func<object?, ToolResult, ToolResultView?>? presentResult = null) =>
        DefineTool.Create(new DefineToolOptions
        {
            Name = "echo",
            Description = "echo a path",
            Parameters = ParameterSpec(),
            Output = new ToolOutputSpec(Schema(("type", "string")), (_, _) => [new TextBlock("ok")]),
            DeferLoading = deferLoading,
            TimeoutMs = timeoutMs,
            IsConcurrencySafe = isConcurrencySafe,
            Execute = execute ?? ((args, _) => Task.FromResult<object?>(args)),
            PresentCall = presentCall,
            PresentResult = presentResult,
        });

    private static ToolRunContext Context() => new(new ToolExecution(
        new ToolCallId("c1"), new ToolCallId("c1"), "echo", Arguments: null, new AbortController().Signal));

    private static UserMessage User(string id, string text) =>
        new(new MessageId(id), [new TextBlock(text)], UserMessageSource.Instance);

    private static Dictionary<string, object?> Pair(string key, object? value) => Schema((key, value));

    /// <summary>读一个"应该有值"的可空联合，没有就当场判红。</summary>
    /// <param name="value">待读的可空联合。</param>
    /// <param name="what">判据里的那一格名字，用于失败消息。</param>
    /// <returns>拆包后的联合。</returns>
    /// <remarks>
    /// 联合是**值类型**，所以"没有呈现意图"是 <c>Nullable&lt;T&gt;</c> 的 <c>null</c> 而不是
    /// 一个空引用：<c>Assert.NotNull</c> 在这里没有落点（xUnit2002），而
    /// <c>Assert.True(x.HasValue)</c> 又不会把流分析收窄到 <c>.Value</c> 上。
    /// </remarks>
    private static T Require<T>(T? value, string what)
        where T : struct
    {
        Assert.True(value.HasValue, $"{what} 应该有值，实际是 null");
        return value.GetValueOrDefault();
    }

    private static string Path(object? args) =>
        Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(args)["path"] as string
        ?? throw new InvalidOperationException("args has no path");

    private static Dictionary<string, object?> Schema(params (string Key, object? Value)[] entries)
    {
        var schema = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries) schema[key] = value;
        return schema;
    }
}
