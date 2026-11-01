namespace Dsh.Tools;

using Dsh.Ai;
using Dsh.Infra;

/// <summary>一个工具声明的**规范输出契约**：成功值长什么样、怎么变成模型内容（上游 <c>ToolOutputDefinition</c>）。</summary>
/// <param name="Schema">对每一个成功值（含被策略替换过的）强制执行的原始 JSON Schema。</param>
/// <param name="Render">从"已校验的入参 + 规范值"到模型 / UI 内容的纯投影。</param>
/// <param name="PresentationMeta">
/// 从同样的输入到一份**可重放**的呈现元数据。读文件那种"渲染文本装不下结构化行号"的工具靠它
/// 把信息随会话日志带下去，再由 <c>PresentResult</c> 收窄回来。省略表示这个工具没有私有元数据。
/// </param>
/// <remarks>
/// 三个成员都是**纯函数**（上游原话："Pure Native/model rendering" / "Pure replayable
/// presentation metadata"）：它们会在实时流式与**会话日志重放**两条路上被调用，输入只有
/// 入参与值。写成纯函数不是风格问题——带状态的实现会在重放时给出与当时不同的内容。
/// </remarks>
public sealed record ToolOutputDefinition(
    JsonSchemaNode Schema,
    Func<object?, object?, IReadOnlyList<ContentBlock>> Render,
    Func<object?, object?, object?>? PresentationMeta = null);

/// <summary>一个**已完成**调用的结果，交给 <see cref="ToolDefinition.PresentResult"/>（上游 <c>ToolResult</c>）。</summary>
/// <param name="Content">最终面向模型的内容（失败时是渲染出来的错误文本）。</param>
/// <param name="IsError">这次调用是否失败。</param>
/// <param name="Meta">工具私有的呈现载荷，由它的输出声明投影而来；没有声明投影器时省略。</param>
public sealed record ToolResult(
    IReadOnlyList<ContentBlock> Content,
    bool IsError,
    object? Meta = null);

/// <summary>一次工具调用的结构性错误元数据（上游 <c>ToolErrorInfo</c>）。</summary>
/// <param name="Name">错误类名。</param>
/// <param name="Code">稳定的机器可路由分类。</param>
/// <param name="Reason">可选的原始人读细节；持久投影保留它，面向模型的内容不包含它。</param>
public sealed record ToolErrorInfo(string Name, string Code, string? Reason = null);

/// <summary>失败调用的规范细节（上游 <c>ToolFailure</c>）。</summary>
/// <param name="Message">人读失败消息，**不带** Native 的 <c>Error: </c> 信封。</param>
/// <param name="Info">策略与持久诊断用的内部错误类 / 分类；省略表示没有。</param>
public sealed record ToolFailure(string Message, ToolErrorInfo? Info = null);

/// <summary>
/// 一次调用在执行管线里的只读身份（上游 <c>ToolExecution</c> 去掉注册表自有的 <c>token</c>）。
/// </summary>
/// <param name="CallId">模型请求的那次调用 id。</param>
/// <param name="RootCallId">拥有这棵执行树的根调用 id；根执行时等于 <paramref name="CallId"/>。</param>
/// <param name="Name">被调用的工具名。</param>
/// <param name="Arguments">已无损快照、已冻结的模型参数（工具自己校验自己的 schema）。</param>
/// <param name="Signal">调用方拥有的取消信号。</param>
/// <remarks>
/// <para>
/// <b><c>token</c> / <c>parent</c> / <c>agent</c> 三格还没落，是缺口不是遗漏。</b>
/// <c>token</c> 是**注册表分配的**身份（上游原话："Registry-assigned identity"），
/// <c>parent</c> 是 PTC 子派发才有的外层令牌，<c>agent</c> 是发起调用的代理——
/// 三格都由注册表在派发时装配，而注册表（`index.ts`，1,993 行）本片还没落。
/// 现在先落一份可构造的只读视图，等注册表落地时补这三格并**同时**补它们的判据，
/// 而不是先画一个没人填的字段（登记在 `C286`）。
/// </para>
/// <para>
/// <b><c>Readonly&lt;T&gt;</c> 在这里不需要对应物。</b> 上游把 <c>Readonly&lt;ToolExecution&gt;</c>
/// 传给投影回调，是因为 TS 的接口默认可变、只是类型层面加了只读视图；本仓的记录本身
/// 不可变，只读视图就是类型本身。
/// </para>
/// </remarks>
public sealed record ToolExecution(
    ToolCallId CallId,
    ToolCallId RootCallId,
    string Name,
    object? Arguments,
    AbortSignal Signal,
    object? Agent = null,
    object? Parent = null);

/// <summary>发起一次调用的输入（上游 <c>ToolExecutionInput</c>）：注册表在派发前补齐身份。</summary>
/// <param name="CallId">模型请求的那次调用 id；同时是默认的根 id。</param>
/// <param name="Name">被调用的工具名。</param>
/// <param name="Arguments">模型给的参数（本片不校验，校验在工具自己的 schema 里）。</param>
/// <param name="Signal">调用方拥有的取消信号。</param>
/// <param name="RootCallId">拥有这棵执行树的根调用 id；省略表示这就是根。</param>
/// <param name="Agent">发起调用的代理（作用域键）；省略表示没有主体。</param>
/// <param name="Parent">PTC 子派发的外层令牌；省略表示这不是嵌套派发。</param>
/// <remarks>
/// <b><paramref name="Agent"/> 与 <paramref name="Parent"/> 是本片补上的两格</b>（`C286` 收窄）：
/// 它们改变的是**注册表怎么解析这个调用**——可见性按 <paramref name="Agent"/> 的作用域算，
/// 而 <c>ptc</c> 的折叠只对"模型直呼、且不是嵌套派发"成立。少了任一格，
/// 一个受限代理或一次 SDK 子派发都会被当成全局直呼。
/// </remarks>
public sealed record ToolExecutionInput(
    ToolCallId CallId,
    string Name,
    object? Arguments,
    AbortSignal Signal,
    ToolCallId? RootCallId = null,
    object? Agent = null,
    object? Parent = null)
{
    /// <summary>转成执行视图，并补上根调用 id 的缺省。</summary>
    /// <returns>注册表内部使用的只读执行身份。</returns>
    public ToolExecution ToExecution() =>
        new(CallId, RootCallId ?? CallId, Name, Arguments, Signal, Agent, Parent);
}

/// <summary>注册表接受一次执行之后交给工具实现的运行上下文（上游 <c>ToolRunContext</c>）。</summary>
/// <param name="Execution">这次执行的只读身份。</param>
/// <remarks>
/// <para>
/// <b>为什么是组合而不是继承。</b> 上游的 <c>ToolRunContext extends ToolExecution</c>，
/// 多出的只有两个"影响本次结果"的方法：<see cref="DeferContext"/> 与
/// <see cref="ConcludeTurn"/>。而 <c>ProjectContent</c> / <c>FinalizeContent</c> 收到的是
/// **只读的执行视图**——上游故意不给它们这两项能力。用记录继承表达，那两个回调就能
/// 顺手调上 <see cref="ConcludeTurn"/>，"这段代码有没有这个权利"从类型上消失。
/// 组合让两个能力级别各自是一个类型，代价是转发五个属性。
/// </para>
/// <para>
/// <b>两个方法都是"改动本次结果"，所以它们只累积事实、不做 IO。</b>
/// <see cref="DeferContext"/> 按调用序记下；<see cref="ConcludeTurn"/> 只置一个标记。
/// 真正的合并（把上下文挂到结果上、把"结束本回合"写进成功结果）属于注册表。
/// </para>
/// </remarks>
public sealed class ToolRunContext(ToolExecution execution)
{
    /// <summary>这次执行的只读身份。</summary>
    public ToolExecution Execution { get; } = execution;

    /// <summary>模型请求的那次调用 id。</summary>
    public ToolCallId CallId => Execution.CallId;

    /// <summary>拥有这棵执行树的根调用 id。</summary>
    public ToolCallId RootCallId => Execution.RootCallId;

    /// <summary>被调用的工具名。</summary>
    public string Name => Execution.Name;

    /// <summary>已无损快照、已冻结的模型参数。</summary>
    public object? Arguments => Execution.Arguments;

    /// <summary>调用方拥有的取消信号。</summary>
    public AbortSignal Signal => Execution.Signal;

    private readonly List<UserMessage> _deferredContexts = [];

    /// <summary>
    /// 把一条上下文**推迟**到这次工具的最终结果到达代理循环时再附上。
    /// </summary>
    /// <param name="context">要附上的用户消息。</param>
    /// <remarks>
    /// 两种典型用法：复合工具把嵌套派发带回来的上下文**转运**到外层结果上；
    /// 叶子工具新铸一条插件来源的指令。上下文各自保留来源与元数据，按调用序发出。
    /// </remarks>
    public void DeferContext(UserMessage context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _deferredContexts.Add(context);
    }

    /// <summary>按调用序排好的、被推迟的上下文。</summary>
    public IReadOnlyList<UserMessage> DeferredContexts => _deferredContexts;

    private bool _concludesTurn;

    /// <summary>把这次成功的最终结果标记为"本回合到此结束"。</summary>
    /// <remarks>
    /// 标记只跟着这次执行**自己的**成功结果走。复合工具在派发嵌套调用之后要像转运上下文
    /// 那样把它转运出来——于是只有权威的嵌套成功才能结束外层这一次运行。
    /// </remarks>
    public void ConcludeTurn() => _concludesTurn = true;

    /// <summary>是否已经要求结束本回合。</summary>
    public bool ConcludesTurn => _concludesTurn;
}

/// <summary>一次工具调用的判别式、执行局部的结局（上游 <c>ToolExecutionResult</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么是联合。</b> 两个事例的字段名相同而类型相反（成功的 <c>value</c> 与失败的
/// <c>error</c> 互斥，上游写成 <c>value?: never</c> / <c>error?: never</c>）。用一条记录 +
/// 可空字段表达，会让"失败的调用带没带成功值"变成一个运行期才能发现的状态；联合下
/// 根本构造不出那种值，消费方漏一支是 <c>CS8509</c>。
/// </para>
/// <para>
/// <b><c>isError</c> 是常量属性，不是构造参数。</b> 上游两支持有 <c>isError: false</c> /
/// <c>isError: true</c> 字面量。本仓让它由事例类型决定（<c>=&gt; false</c> / <c>=&gt; true</c>），
/// 于是"判别值与事例不符"这个状态不存在——写成可赋值的字段等于给同一件事留两个入口。
/// </para>
/// </remarks>
public union ToolExecutionResult(ToolExecutionResult.Success, ToolExecutionResult.Failure)
{
    /// <summary>成功的规范结局，含它的模型 / UI 投影。</summary>
    /// <param name="Value">执行局部的规范值；**故意不进持久事件**。</param>
    /// <param name="Content">面向模型的内容。</param>
    /// <param name="Meta">工具私有的呈现载荷；省略表示没有。</param>
    /// <param name="AdditionalContexts">要附到下一次请求上的上下文；省略表示没有。</param>
    /// <param name="ConcludesTurn">代理循环在提交这批成功结果之后停下。</param>
    public sealed record Success(
        object? Value,
        IReadOnlyList<ContentBlock> Content,
        object? Meta = null,
        IReadOnlyList<UserMessage>? AdditionalContexts = null,
        bool ConcludesTurn = false)
    {
        /// <summary>恒为 <see langword="false"/>。</summary>
        public bool IsError => false;
    }

    /// <summary>失败的规范结局；失败永远不带成功值。</summary>
    /// <param name="Error">失败细节。</param>
    /// <param name="Content">面向模型的内容（渲染出来的错误文本）。</param>
    /// <param name="Meta">工具私有的呈现载荷；省略表示没有。</param>
    /// <param name="AdditionalContexts">要附到下一次请求上的上下文；省略表示没有。</param>
    public sealed record Failure(
        ToolFailure Error,
        IReadOnlyList<ContentBlock> Content,
        object? Meta = null,
        IReadOnlyList<UserMessage>? AdditionalContexts = null)
    {
        /// <summary>恒为 <see langword="true"/>。</summary>
        public bool IsError => true;
    }
}

/// <summary>
/// 一个已注册的工具：它的 schema、它的输出契约、以及执行函数（上游 <c>ToolDefinition</c>）。
/// </summary>
/// <param name="Schema">模型看到的声明（名字、描述、参数 schema、是否延迟装载）。</param>
/// <param name="Output">强制的规范输出声明。</param>
/// <param name="Execute">跑一次已被接受的调用，只返回规范的无损 JSON 值。</param>
/// <param name="ProjectContent">
/// 在 <c>tools/post-execute</c> 策略**之前**装入执行期准备好的内容。策略的替换仍然权威；
/// 绕过 post-execute 的管线失败会跳过它。
/// </param>
/// <param name="FinalizeContent">
/// 面向模型内容的同步最后一程：每一条规范结局（**包括**绕过 <c>tools/post-execute</c> 的
/// 管线失败）在无损物化之前都会恰好调用一次。返回 <see langword="null"/> 表示保留原内容。
/// 这个回调必须是全函数且不许抛。
/// </param>
/// <param name="TimeoutMs">
/// 协作式调用的超时预算（毫秒），省略表示没有截止时间。由 <c>tools/execute</c> 包装器执行，
/// **永不发给模型**——<c>schemas()</c> 只白名单 name/description/parameters。声明它就等于
/// 断言这个工具会把 <c>exec.signal</c> 转发给一个能在取消后到达静默的实现。
/// </param>
/// <param name="IsConcurrencySafe">
/// 判断这次调用能否与兄弟调用重叠的纯分类器。只有返回 <see langword="true"/> 才算加入；
/// 省略、抛异常、返回非真值都按互斥处理。这份元数据永远对模型不可见。
/// </param>
/// <param name="PresentCall">待执行状态的呈现意图；省略表示走通用卡片。</param>
/// <param name="PresentResult">完成状态的呈现意图；省略表示保留待执行标题、直接渲染原始结果内容。</param>
/// <remarks>
/// <para>
/// <b>不继承 <c>ToolSchema</c>，改成持有它。</b> 上游 <c>ToolDefinition extends ToolSchema</c>
/// 意味着"一个工具定义**就是**一份工具声明再多几格"。本仓的 <see cref="Ai.ToolSchema"/> 是
/// <c>sealed record</c>，不能继承；照抄成"复制四个字段"会让名字 / 描述 / 参数 schema 有
/// 两份可以各自漂的存放处。于是这里持有一份 <see cref="Schema"/>，需要声明时读它
/// （`C286`）。
/// </para>
/// <para>
/// <b>可选成员用 <see langword="null"/> 表示"没有"，不用 <c>HasValue</c> 式的开关。</b>
/// 上游靠 <c>Object.hasOwn</c> 分辨"这个方法没挂"与"挂了"，<c>schemas()</c> 与
/// <c>defineTool</c> 的软校验都读这个差别；本仓的可空委托就是那个差别本身，
/// 不存在"挂了但值是 null"这种状态。
/// </para>
/// </remarks>
public sealed record ToolDefinition(
    ToolSchema Schema,
    ToolOutputDefinition Output,
    Func<object?, ToolRunContext, Task<object?>> Execute,
    Func<ToolExecution, ToolExecutionResult, IReadOnlyList<ContentBlock>?>? ProjectContent = null,
    Func<ToolExecution, ToolExecutionResult, IReadOnlyList<ContentBlock>?>? FinalizeContent = null,
    int? TimeoutMs = null,
    Func<object?, bool>? IsConcurrencySafe = null,
    Func<object?, ToolCallView?>? PresentCall = null,
    Func<object?, ToolResult, ToolResultView?>? PresentResult = null)
{
    /// <summary>工具名；**唯一来源是 <see cref="Schema"/> 里那一份**。</summary>
    /// <remarks>
    /// 上游写 <c>definition.name</c>（`ToolDefinition extends ToolSchema`），所以名字只有一个位置。
    /// 本仓不继承（`ToolSchema` 是 <see langword="sealed"/> 记录，派生会改相等语义，`C286`），
    /// 于是这里**转发**而不是复制一份——复制一份就会有两个"工具叫什么"的答案，
    /// 而注册表的去重、撤销与查找全都只认其中一份。
    /// </remarks>
    public string Name => Schema.Name;
}
