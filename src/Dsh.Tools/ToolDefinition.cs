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
/// 一次调用在执行管线里的身份（上游 <c>ToolExecution</c>）。
/// </summary>
/// <param name="CallId">模型请求的那次调用 id。</param>
/// <param name="RootCallId">拥有这棵执行树的根调用 id；根执行时等于 <paramref name="callId"/>。</param>
/// <param name="Name">被调用的工具名。</param>
/// <param name="Arguments">已无损快照、已冻结的模型参数（工具自己校验自己的 schema）。</param>
/// <param name="signal">调用方拥有的取消信号；派发期间可被环绕包装器**替换**，见 <see cref="Signal"/>。</param>
/// <param name="Agent">发起调用的代理（作用域键）；省略表示没有主体。</param>
/// <param name="Parent">PTC 子派发的外层令牌；省略表示这不是嵌套派发。</param>
/// <param name="schema">绑定期声明：只有 PTC 内层派发带，见 <see cref="Schema"/>。</param>
/// <remarks>
/// <para>
/// <b>为什么从 <c>record</c> 改成 <c>class</c>。</b> 上游的 <c>exec</c> 是**同一只可变对象**：
/// 环绕包装器（超时、重试）拿到它之后可以把 <c>signal</c> 换成自己的，注册表在调体之前
/// 再把调用方那条**融合**回去，跑完还原。记录不是不行——但记录的位置参数生成只读属性，
/// 想开一个可写属性就得把整个位置参数表拆掉。这里选的是"一个显式构造 + 只读属性 +
/// 一格可写信号"，形状与上游一一对应，代价是失去值相等（本仓没有一处按值比较执行身份，
/// 身份是 <see cref="Token"/>）。
/// </para>
/// <para>
/// <b>可写的只有 <see cref="Signal"/> 一格。</b> 上游原话是"包装器只能改 <c>exec.signal</c>，
/// 调用身份不可变"：改名字或改参数会让"日志里那一份"与"真正跑的那一份"分岔，而改信号
/// 只是把"这次调用什么时候可以被放弃"讲得更细。守卫与策略看到的是同一条可写信号。
/// </para>
/// </remarks>
public sealed class ToolExecution(
    ToolCallId callId,
    ToolCallId rootCallId,
    string name,
    object? arguments,
    AbortSignal signal,
    object? agent = null,
    object? parent = null,
    ToolSchema? schema = null,
    object? agentSession = null)
    : Dsh.Fs.ObservationPolicy.IFsObservationActor
{
    /// <summary>模型请求的那次调用 id。</summary>
    public ToolCallId CallId { get; } = callId;

    /// <summary>拥有这棵执行树的根调用 id。</summary>
    public ToolCallId RootCallId { get; } = rootCallId;

    /// <summary>被调用的工具名。</summary>
    public string Name { get; } = name;

    /// <summary>已无损快照的模型参数。</summary>
    public object? Arguments { get; } = arguments;

    /// <summary>调用方拥有的取消信号。</summary>
    /// <remarks>
    /// <b>这一格可写，且只有这一格。</b> 环绕包装器在它委派的那一段里换掉它；注册表调体前
    /// 把调用方信号融合进去，跑完在 <c>finally</c> 里换回包装器给的那条。
    /// </remarks>
    public AbortSignal Signal { get; set; } = signal;

    /// <summary>发起调用的代理（作用域键）；<see langword="null"/> 表示没有主体。</summary>
    public object? Agent { get; } = agent;

    /// <summary>
    /// 这个主体的会话键；<see langword="null"/> 表示没有（或调用方没给）。
    /// </summary>
    /// <remarks>
    /// <b>为什么由调用方给，而不是工具层从 <see cref="Agent"/> 里拆。</b> 代理在这里是
    /// **不可解释的作用域键**（`C309`）：工具层不认识代理类型，拆它就成了一条反向边。
    /// 知道"这个代理属于哪个会话"的那一层（装配处）把它交进来，文件工具的观测才记得到
    /// 正确的 owner 名下（`C393` 在这条路径上的闭合）。
    /// </remarks>
    public object? AgentSession { get; } = agentSession;

    /// <summary>PTC 子派发的外层令牌；<see langword="null"/> 表示这不是嵌套派发。</summary>
    public object? Parent { get; } = parent;

    /// <summary>这次内层派发**绑定时**那一份工具声明；<see langword="null"/> 表示不是嵌套派发。</summary>
    /// <remarks>
    /// <para>
    /// <b>它是快照，不是引用。</b> 程序启动时 <c>registry.schemas(agent)</c> 给出一份，之后
    /// 注册表再被改动也不影响这次运行里已经绑定好的那一份——两条并发的运行因此各自读到自己
    /// 那一份（上游 938 判的就是这件事，实现见 <c>PtcRunBridge.Bindings</c> 只在建绑定表时读一次）。
    /// </para>
    /// <para>
    /// <b>它永不落盘。</b> <c>tool/ptc-dispatch-start</c> 与 <c>tool/ptc-dispatch</c> 都不得带
    /// <c>schema</c>／<c>description</c>／<c>parameters</c> 三个键：声明是**调用方**的可见集，
    /// 一旦写进会话日志，回放时会看到当时并不存在的工具面。
    /// </para>
    /// </remarks>
    public ToolSchema? Schema { get; } = schema;

    /// <summary>注册表分配的相关性令牌：同一次调用的每一段拿到的都是它。</summary>
    /// <remarks>
    /// <b>为什么它不是 <see cref="ToolExecution"/> 本身。</b> 上游用的是
    /// <c>Symbol('dsh.tool.execution')</c>：一个**只能被比较、不能被解释**的值。把执行对象
    /// 本身当令牌会让监听器顺手从令牌上读可变状态（信号），于是"身份"和"当前状态"混成一个东西。
    /// 本仓用一个不透明的 <see cref="object"/> 实例，判据只判 <c>ReferenceEquals</c>。
    /// </remarks>
    public object Token { get; } = new();
}

/// <summary>发起一次调用的输入（上游 <c>ToolExecutionInput</c>）：注册表在派发前补齐身份。</summary>
/// <param name="CallId">模型请求的那次调用 id；同时是默认的根 id。</param>
/// <param name="Name">被调用的工具名。</param>
/// <param name="Arguments">模型给的参数（本片不校验，校验在工具自己的 schema 里）。</param>
/// <param name="Signal">调用方拥有的取消信号。</param>
/// <param name="RootCallId">拥有这棵执行树的根调用 id；省略表示这就是根。</param>
/// <param name="Agent">发起调用的代理（作用域键）；省略表示没有主体。</param>
/// <param name="Parent">PTC 子派发的外层令牌；省略表示这不是嵌套派发。</param>
/// <param name="Schema">
/// **绑定期**的工具声明：只有 PTC 内层派发才带，**永不落盘**。策略层读它，是为了在
/// 参数已经进过会话日志、已经给用户看过卡片之后，仍然能知道自己正在拦的是哪一份声明。
/// </param>
/// <remarks>
/// <para>
/// <b><paramref name="Agent"/> 与 <paramref name="Parent"/> 是本片补上的两格</b>（`C286` 收窄）：
/// 它们改变的是**注册表怎么解析这个调用**——可见性按 <paramref name="Agent"/> 的作用域算，
/// 而 <c>ptc</c> 的折叠只对"模型直呼、且不是嵌套派发"成立。少了任一格，
/// 一个受限代理或一次 SDK 子派发都会被当成全局直呼。
/// </para>
/// <para>
/// <b><paramref name="Schema"/> 是 §218 补的第三格。</b> 上游把它写在 <c>name</c> 后面、
/// 注释只有一句"binding-time tool schema for a PTC inner call; frozen by its producer and
/// never logged"。§216 移植桥时**漏了这一格**，于是 <c>tools/pre-execute</c> 的监听器
/// 在嵌套派发上看不到声明——上游 938／1224 两条判据正是读它。本仓的 <see cref="ToolSchema"/>
/// 是不可变记录（没有 <c>Object.freeze</c>，`C011`／`C075`），所以"冻结"在这里由类型兑现。
/// </para>
/// <para>
/// <b>没有 <c>ToExecution()</c> 了（§218 删）。</b> §215 留过一个"转成执行视图"的便利方法，
/// 全仓零调用，而且它把 <paramref name="Arguments"/> **原样**交出去——真正的路径
/// （<c>ToolRuntime.RunOf</c>）必须先过 <c>JsonValues.TrySnapshot</c> 才能造身份。
/// 一个"看起来能做这件事、实际会跳过快照"的方法比没有更危险。
/// </para>
/// </remarks>
public sealed record ToolExecutionInput(
    ToolCallId CallId,
    string Name,
    object? Arguments,
    AbortSignal Signal,
    ToolCallId? RootCallId = null,
    object? Agent = null,
    object? Parent = null,
    ToolSchema? Schema = null,
    // ⚠️ **观测归属（`C393`）**：文件系统策略按"谁看过这个文件"记账，
    //    而调用主体是作用域键（`Agent`），不是会话。少了这一格，`ToolExecution.AgentSession`
    //    永远是 null ⇒ 观测记不下来 ⇒ `edit` 报 `FS_NOT_OBSERVED`，即使刚刚读过一遍。
    object? AgentSession = null);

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

    /// <summary>调用方原本那条信号（派发期间会被环绕包装器替换，这条不变）。</summary>
    /// <remarks>
    /// <b>它必须与 <see cref="Execution"/> 上那条分开存。</b> <see cref="ToolExecution.Signal"/> 在
    /// 派发期间是"包装器给的那条"，而"调用方能不能放弃这次调用"只由这条决定——
    /// 取消判据、取消结局、以及派发前的最后一道检查都读它。
    /// </remarks>
    internal AbortSignal CallerSignal { get; init; } = null!;

    /// <summary>工具体是否已经开始执行；取消结局选中哪一支由它决定。</summary>
    internal bool BodyInvoked { get; set; }

    /// <summary>这次调用开始时快照下来的内容收尾回调。</summary>
    /// <remarks>
    /// <b>上游把它存在注册表的 <c>WeakMap</c> 里，本仓存在这里，理由是"谁能改它"变了。</b>
    /// 上游那只 <c>exec</c> 对象同时被监听器与守卫持有，所以"回调属于哪次执行"的外挂账
    /// 必须由注册表拿着；本仓给监听器的是 <see cref="Execution"/>（一个没有这两格的类型），
    /// 于是快照放在运行上下文上就够了——但**快照时机不变**：调用一开始就取，之后不再读注册表。
    /// </remarks>
    internal Func<ToolExecution, ToolExecutionResult, IReadOnlyList<ContentBlock>?>? FinalizeContent { get; set; }

    /// <summary>这次调用开始时快照下来的内容投影回调（被折叠取消时为空）。</summary>
    internal Func<ToolExecution, ToolExecutionResult, IReadOnlyList<ContentBlock>?>? ProjectContent { get; set; }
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
/// <param name="EmitSchema">
/// **投影这一刻**才求值的声明；省略表示就用 <paramref name="Schema"/> 那一份快照。
/// </param>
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
/// <para>
/// <b><see cref="EmitSchema"/> 是"属性 getter"在 C# 里的落点（`C317`）。</b> 上游的
/// <c>run_code</c> 把 <c>description</c> / <c>parameters</c> 写成 `Object.defineProperty` 的
/// **可枚举 getter**，于是同一份定义在挂上另一个运行时之后、或者根本没挂运行时的时候，
/// **读它**才求值（一次抛、一次降级）。本仓的 <see cref="Schema"/> 是值快照，冻结在注册时刻；
/// 冻结的后果不是"文案旧了"，而是那两条判据失去落点：该抛的那次在 `get()` 里就抛了、
/// 该降级的那次永远读不到运行时。于是留一格委托，**只有** <c>run_code</c> 挂它，
/// 其余工具全是 <see langword="null"/>（读的还是那一份快照）。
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
    Func<object?, ToolResult, ToolResultView?>? PresentResult = null,
    Func<ToolSchema>? EmitSchema = null)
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
