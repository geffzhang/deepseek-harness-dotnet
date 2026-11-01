namespace Dsh.Tools;

using Dsh.Ai;

/// <summary>一个工具的输出声明（上游 <c>DefineToolOptions.output</c> 那一格）。</summary>
/// <param name="Schema">规范输出 schema，用作者面的 DSL 写（例如 <c>{ type: 'object', … }</c>）。</param>
/// <param name="Render">从"已校验入参 + 规范值"到模型内容的纯投影。</param>
/// <param name="PresentationMeta">从同样的输入到可重放的呈现元数据；省略表示没有。</param>
public sealed record ToolOutputSpec(
    object? Schema,
    Func<object?, object?, IReadOnlyList<ContentBlock>> Render,
    Func<object?, object?, object?>? PresentationMeta = null);

/// <summary>定义一个第一方工具所需的全部输入（上游 <c>DefineToolOptions</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么这些格是属性而不是构造参数。</b> 上游是一个带 8 个可选键的对象字面量；
/// 本仓用 <c>required</c> ＋ <c>init</c> 表达同一件事：前四格没写是编译错误（上游靠
/// <c>satisfies</c>），后七格不写就是 <see langword="null"/>（上游靠 <c>Object.hasOwn</c>
/// 分辨"没挂"与"挂了"）。这样 <c>DefineTool.Create</c> 里不需要任何"这个键在不在"的判断。
/// </para>
/// <para>
/// <b>泛型推断没有被移植，这是缺口而不是疏漏。</b> 上游的
/// <c>defineTool&lt;const S extends ParameterSchemaSpec, const O extends ValueSchemaSpec&gt;</c>
/// 让 <c>args</c> 与 <c>value</c> 在回调里是**推断出来的类型**（<c>InferArgs&lt;S&gt;</c> /
/// <c>InferValue&lt;O&gt;</c>）。C# 没有"从值字面量推断类型的模式"，作者面 schema 在本仓
/// 就是一棵 <see cref="object"/> 字典树（`C276`），所以回调里拿到的是
/// <see cref="object"/>；要类型安全只能另写一套 <c>record</c> 镜像，那会变成同一份契约
/// 的第二个真相。登记在 `C288`。
/// </para>
/// </remarks>
public sealed record DefineToolOptions
{
    /// <summary>工具名（必须唯一）。</summary>
    public required string Name { get; init; }

    /// <summary>发给模型的人读描述。</summary>
    public required string Description { get; init; }

    /// <summary>逐属性的参数 schema，编译成一个**隐式开放**的对象根。</summary>
    public required object? Parameters { get; init; }

    /// <summary>规范输出 schema，加上纯 Native 与呈现两种投影。</summary>
    public required ToolOutputSpec Output { get; init; }

    /// <summary>请求延迟装载这个工具定义。</summary>
    public bool DeferLoading { get; init; }

    /// <summary>协作式超时预算（毫秒）；省略表示没有截止时间。</summary>
    /// <remarks>必须是正值；非正值在 <see cref="DefineTool.Create"/> 当场抛。</remarks>
    public int? TimeoutMs { get; init; }

    /// <summary>兄弟重叠的纯分类器；省略表示这次调用恒互斥。</summary>
    public Func<object?, bool>? IsConcurrencySafe { get; init; }

    /// <summary>参数校验通过之后跑工具体。</summary>
    public required Func<object?, ToolRunContext, Task<object?>> Execute { get; init; }

    /// <summary>在结果策略之前装入执行期准备好的内容；省略表示不装。</summary>
    public Func<ToolExecution, ToolExecutionResult, IReadOnlyList<ContentBlock>?>? ProjectContent { get; init; }

    /// <summary>每一条规范结局的最后一程内容变换；省略表示不动。</summary>
    public Func<ToolExecution, ToolExecutionResult, IReadOnlyList<ContentBlock>?>? FinalizeContent { get; init; }

    /// <summary>待执行状态的呈现意图；省略表示走通用卡片。</summary>
    public Func<object?, ToolCallView?>? PresentCall { get; init; }

    /// <summary>完成状态的呈现意图；省略表示保留待执行标题、渲染原始结果内容。</summary>
    public Func<object?, ToolResult, ToolResultView?>? PresentResult { get; init; }
}

/// <summary>把作者面的声明变成注册表能用的工具定义（上游 <c>defineTool</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它做四件事，每件都能单独红。</b>
/// ① 两棵作者面 schema **只编译一次**（参数一棵、输出一棵），编译失败原样抛
/// （作者得改）；
/// ② <see cref="ToolDefinition.Execute"/> 先校验再进工具体，参数不合法抛
/// <see cref="ToolArgsError"/> 而不是让工具体自己发现；
/// ③ 三个"软"回调（<see cref="ToolDefinition.PresentCall"/> /
/// <see cref="ToolDefinition.PresentResult"/> / <see cref="ToolDefinition.IsConcurrencySafe"/>）
/// 在参数不合法时**退化成"没有呈现意图" / "互斥"**，绝不抛——它们会在**会话日志重放**时
/// 拿到任意历史参数（可能来自一个更老的 schema），抛出去等于一次重放就把 UI 打死；
/// ④ 七个可选项只在给了的时候才挂（上游靠 <c>Object.hasOwn</c>，本仓靠可空委托）。
/// </para>
/// <para>
/// <b>"只编译一次"在本仓是可观测的吗。</b> 不是——每次重编译出来的 schema 与第一次相等，
/// 行为逐字相同。所以这一条**不造假变异**（`C289`），它存在的理由是上游把
/// <c>validate</c> 定义在编译结果之上；照抄过来是因为"校验用的 schema 与交给模型的
/// schema 是同一棵树"这件事只该有一个来源，而不是因为能测出来。
/// </para>
/// </remarks>
public static class DefineTool
{
    /// <summary>定义第一方工具。</summary>
    /// <param name="options">工具定义。</param>
    /// <returns>注册表就绪的工具定义。</returns>
    /// <exception cref="InvalidOperationException">
    /// <see cref="DefineToolOptions.TimeoutMs"/> 不是正数。上游抛的是普通 <c>Error</c>，
    /// 本仓按 `C248` 映射成 <see cref="InvalidOperationException"/>，文案逐字照抄。
    /// </exception>
    /// <exception cref="JsonSchemaError">参数或输出 schema 不在受支持子集里。</exception>
    public static ToolDefinition Create(DefineToolOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.TimeoutMs is { } timeoutMs && timeoutMs <= 0)
        {
            throw new InvalidOperationException(
                $"defineTool({options.Name}): timeoutMs must be a positive finite number");
        }

        var parameters = AuthorSchema.CompileParameterSpec(options.Parameters);
        var outputSchema = AuthorSchema.CompileValueSpec(options.Output.Schema);

        IReadOnlyList<string> Validate(object? args) =>
            JsonSchemaValueValidation.Validate(parameters, args, path: string.Empty);

        var definition = new ToolDefinition(
            Schema: new ToolSchema(
                options.Name,
                options.Description,
                ParametersOf(parameters),
                options.DeferLoading),
            Output: new ToolOutputDefinition(
                outputSchema,
                options.Output.Render,
                options.Output.PresentationMeta),
            Execute: async (args, exec) =>
            {
                var violations = Validate(args);
                if (violations.Count > 0) throw new ToolArgsError(violations);
                return await options.Execute(args, exec).ConfigureAwait(false);
            },
            ProjectContent: options.ProjectContent,
            FinalizeContent: options.FinalizeContent,
            TimeoutMs: options.TimeoutMs,
            // 呈现是"只给人看"的，会跑在**重放**任意历史参数的路上（可能来自更老的 schema），
            // 所以它绝不能抛：软校验，不合法就退回通用呈现，而不是 execute 那条硬 `ToolArgsError`。
            IsConcurrencySafe: options.IsConcurrencySafe is { } concurrencySafe
                ? args => Validate(args).Count == 0 && concurrencySafe(args)
                : null,
            PresentCall: options.PresentCall is { } presentCall
                ? args => Validate(args).Count == 0 ? presentCall(args) : null
                : null,
            PresentResult: options.PresentResult is { } presentResult
                ? (args, result) => Validate(args).Count == 0 ? presentResult(args, result) : null
                : null);

        return definition;
    }

    /// <summary>把编译好的对象根读回"参数 map"容器。</summary>
    /// <param name="parameters">已断言过的参数 schema。</param>
    /// <returns>同一棵树，容器视图。</returns>
    /// <remarks>
    /// <b>这是一次强转，而且是上游式的那次强转。</b> 上游写的是
    /// <c>parameters as unknown as Record&lt;string, unknown&gt;</c>：编译器的
    /// <c>ParameterJsonSchema</c>（带 <c>properties</c>）与 <c>ToolSchema.parameters</c>
    /// （裸记录）之间没有声明过的关系，作者用断言把它们接上。本仓的
    /// <see cref="JsonSchemaNode"/> 本来就是"断言之后的句柄"，根一定是
    /// <see cref="AuthorSchema.CompileParameterSpec"/> 造出来的对象根，所以这里读得出来。
    /// 写成"复制一份字典"会让同一棵 schema 有两个实例，改一处不影响另一处。
    /// </remarks>
    private static IReadOnlyDictionary<string, object?> ParametersOf(JsonSchemaNode parameters) =>
        parameters.Raw as IReadOnlyDictionary<string, object?>
        ?? throw new InvalidOperationException("compiled parameter schema is not an object root");
}
