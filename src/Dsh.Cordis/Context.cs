namespace Dsh.Cordis;

using Dsh.Infra;

/// <summary>
/// 依赖容器与插件运行所在的上下文。
/// </summary>
/// <remarks>
/// <para>
/// <b>它与上游最大的差别：没有原型链，也没有 Proxy。</b>
/// 上游的子上下文是一个以父上下文为原型的对象，读 <c>ctx.foo</c> 会穿过原型链并被 Proxy 拦截成服务解析。
/// C# 里这两样都没有，所以：
/// </para>
/// <list type="bullet">
/// <item><description>父子关系是显式的 <c>_parent</c> 与作用域链，不是原型；</description></item>
/// <item><description>服务读取是显式的 <see cref="GetService"/> / <see cref="Get{T}"/>，不是属性访问；</description></item>
/// <item><description>核心服务（<see cref="Events"/> / <see cref="Reflect"/> / <see cref="Registry"/> / <see cref="Logger"/>）
/// 是子上下文<b>共享同一个实例</b>的字段，不是继承来的原型方法。</description></item>
/// </list>
/// <para>
/// 这三条都是可见的差异，逐条登记在 <c>02-differences.md</c>。它们不改变"同样的输入得到同样的结果"，
/// 但改变了插件作者写代码的方式——所以不能当成实现细节藏起来。
/// </para>
/// <para>
/// <b>非线程安全。</b> 与上游一致（Node 单线程）。C# 里真并发必须由调用方串行化。
/// </para>
/// </remarks>
public sealed class Context
{
    private Context? _parent;

    /// <summary>本层自己设置的基址；为空表示"沿用父级"。</summary>
    private string? _baseUrl;

    /// <summary>创建根上下文并装配内建服务。</summary>
    public Context()
    {
        Root = this;
        IsolateMap = new IsolateScope();
        InterceptMap = new InterceptScope();
        Reflect = new ReflectService();
        Registry = new RegistryService(this);
        Events = new EventService(this);
        Logger = new LoggerService(this);

        // 根 fiber 最后建：它是"应用本身"，在它之前建好的服务都要能看见它。
        Fiber = new Fiber(this, config: null, Dsh.Cordis.Plugin.EmptyInject, runtime: null);
    }

    private Context(
        Context parent,
        Fiber fiber,
        IsolateScope isolate,
        InterceptScope intercept,
        Func<Context, bool>? filter)
    {
        _parent = parent;
        Root = parent.Root;
        Events = parent.Events;
        Reflect = parent.Reflect;
        Registry = parent.Registry;
        Logger = parent.Logger;
        IsolateMap = isolate;
        InterceptMap = intercept;
        Fiber = fiber;
        EventFilter = filter;
    }

    /// <summary>父上下文；根上下文为 <see langword="null"/>。</summary>
    public Context? Parent => _parent;

    /// <summary>根上下文（所有子上下文共享）。</summary>
    public Context Root { get; }

    /// <summary>拥有本上下文的 fiber。</summary>
    public Fiber Fiber { get; }

    /// <summary>事件总线（全应用共享一个）。</summary>
    public EventService Events { get; }

    /// <summary>服务解析层。</summary>
    public ReflectService Reflect { get; }

    /// <summary>插件注册表。</summary>
    public RegistryService Registry { get; }

    /// <summary>日志服务。</summary>
    public LoggerService Logger { get; }

    /// <summary>隔离作用域映射。</summary>
    public IsolateScope IsolateMap { get; private set; }

    /// <summary>拦截配置映射。</summary>
    public InterceptScope InterceptMap { get; private set; }

    /// <summary>分发过滤（只有 <c>internal/service</c> 通知会用到）。</summary>
    internal Func<Context, bool>? EventFilter { get; }

    /// <summary>
    /// 解析相对路径的基址（上游 <c>ctx.baseUrl</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>沿父链继承，且子级可以覆盖。</b> 上游这条属性挂在上下文原型链上，
    /// 读的时候自然继承、写的时候只落在那个 context 对象上；本仓没有原型链，
    /// 于是 getter 显式沿 <see cref="Parent"/> 找——<b>不这样写会是一个很难查的偏差</b>：
    /// 文件树把自己的 <c>baseUrl</c> 改成"配置文件所在目录"之后，
    /// 它下面的插件仍然能看到宿主的基址，于是配置里写的相对别名全部解析到错的地方。
    /// </para>
    /// <para>
    /// <b>值的形式是 URL，不是平台路径。</b> 上游写的是 <c>new URL('.', pathToFileURL(file)).href</c>，
    /// 也就是 <c>file:///abs/dir/</c> 这样的字符串。本仓照抄这个形状（不换成
    /// <see cref="System.IO.Path"/> 的东西）：解析相对路径要用 <see cref="Uri"/> 的规则，
    /// 而 Windows 的 <c>\</c> 在 URL 里是转义字符，两种语法混用会得到"看起来对但多了几个百分号"的路径。
    /// </para>
    /// <para>
    /// <b>默认是空。</b> 没有基址时相对路径无法解析，调用方要自己决定是报错还是当作绝对路径——
    /// 这里是"没有就是没有"，不编造一个当前目录：那会让同一个配置文件在不同工作目录下指向不同的插件。
    /// </para>
    /// </remarks>
    public string? BaseUrl
    {
        get => _baseUrl ?? _parent?.BaseUrl;
        set => _baseUrl = value;
    }

    /// <summary>创建一个子上下文，其余一切照旧。</summary>
    /// <returns>子上下文。</returns>
    public Context Extend() => CreateChild(Fiber, IsolateMap, InterceptMap, filter: null);

    /// <summary>创建一个子上下文，并带上"这条分发该不该送到某个监听器"的过滤器。</summary>
    /// <param name="filter">判定函数：参数是<b>某个监听器所在的上下文</b>，返回是否投递。</param>
    /// <returns>子上下文。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="filter"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>这是上游 <c>Context.filter</c> 的替代形状，差异在"过滤器挂在哪"。</b>
    /// 上游把过滤器写成**接收者对象**上的一个符号键方法：<c>ctx.emit(carrier, 'e', …)</c>
    /// 里的 <c>carrier</c> 自己回答"哪些监听器该收到"。那依赖 JS 的属性增强——
    /// 任意对象都能被挂上一个符号键方法，于是"接收者"既可以是上下文，也可以是一个
    /// 专门造出来的不透明载体（`Scoped<T>` 就是后者）。
    /// </para>
    /// <para>
    /// 本仓的 <see cref="Context"/> 是封闭类型，没有属性袋，接收者也不可能被增强。
    /// 但分发路径本来就要读"一个过滤器"，所以把它翻过来的代价只是**制造它的位置**变了：
    /// 上游在接收者上就地造，本仓用一个短命的子上下文承载。分发一侧的语义完全不变——
    /// <see cref="EventService"/> 仍然只问一句"这个过滤器是否放行这个监听器上下文"。
    /// </para>
    /// <para>
    /// <b>带过滤器的上下文不要长期持有。</b> 它记着自己出生时的 fiber 与作用域，
    /// 而 <see cref="Extend"/> 出来的子上下文随时可能随父级重挂。分发是一次性的，
    /// 就按一次用一次造；要缓存的地方（例如会话存储的发布入口）缓存的是过滤器本身。
    /// </para>
    /// <para>
    /// 这条翻转登记为 `C122`（接收者侧同时提成 <c>IEventReceiverFilter</c>）。
    /// </para>
    /// </remarks>
    public Context Filtered(Func<Context, bool> filter)
    {
        ArgumentNullException.ThrowIfNull(filter);

        return CreateChild(Fiber, IsolateMap, InterceptMap, filter);
    }

    /// <summary>
    /// 为某个服务创建独立作用域。
    /// </summary>
    /// <param name="name">服务名。</param>
    /// <param name="label">要加入的作用域标签；为空则新建一个。</param>
    /// <returns>子上下文。</returns>
    /// <remarks>
    /// 传同一个 <paramref name="label"/> 的两次 <c>Isolate</c> 会 join 到同一作用域——
    /// 这正是"两个组件约定共用一份隔离实现"的表达方式。
    /// </remarks>
    public Context Isolate(string name, object? label = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return CreateChild(Fiber, IsolateMap.With(name, label ?? new object()), InterceptMap, filter: null);
    }

    /// <summary>为某个服务追加拦截配置。</summary>
    /// <param name="name">服务名。</param>
    /// <param name="config">配置。</param>
    /// <returns>子上下文。</returns>
    public Context WithIntercept(string name, object? config)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return CreateChild(Fiber, IsolateMap, InterceptMap.With(name, config), filter: null);
    }

    /// <summary>读一个服务。</summary>
    /// <param name="name">服务名。</param>
    /// <param name="strict">是否只接受已就绪的实现。</param>
    /// <returns>服务值；未提供时为 <see langword="null"/>。</returns>
    public object? GetService(string name, bool strict = true) => Reflect.Get(this, name, strict);

    /// <summary>读一个服务并转成指定类型。</summary>
    /// <typeparam name="T">目标类型。</typeparam>
    /// <param name="name">服务名。</param>
    /// <param name="strict">是否只接受已就绪的实现。</param>
    /// <returns>服务值；未提供或类型不符时为 <see langword="null"/>。</returns>
    public T? Get<T>(string name, bool strict = true)
        where T : class =>
        Reflect.Get<T>(this, name, strict);

    /// <summary>注册一个随本 fiber 卸载而移除的监听器。</summary>
    /// <param name="name">事件名。</param>
    /// <param name="callback">回调。</param>
    /// <param name="prepend">是否插到最前。</param>
    /// <param name="global">是否无视上下文过滤。</param>
    /// <returns>移除句柄。</returns>
    public IEffectHandle On(string name, EventCallback callback, bool prepend = false, bool global = false) =>
        Events.On(this, name, callback, prepend, global);

    /// <summary>注册一个只触发一次的监听器。</summary>
    /// <param name="name">事件名。</param>
    /// <param name="callback">回调。</param>
    /// <param name="prepend">是否插到最前。</param>
    /// <param name="global">是否无视上下文过滤。</param>
    /// <returns>移除句柄。</returns>
    public IEffectHandle Once(string name, EventCallback callback, bool prepend = false, bool global = false) =>
        Events.Once(this, name, callback, prepend, global);

    /// <summary>同步分发。</summary>
    /// <param name="name">事件名。</param>
    /// <param name="args">参数。</param>
    public void Emit(string name, params object?[] args) => Events.Emit(this, name, args);

    /// <summary>同步顺序分发，遇 bail 值即停。</summary>
    /// <param name="name">事件名。</param>
    /// <param name="args">参数。</param>
    /// <returns>第一个 bail 值。</returns>
    public object? Bail(string name, params object?[] args) => Events.Bail(this, name, args);

    /// <summary>顺序分发并逐个等待，遇 bail 值即停。</summary>
    /// <param name="name">事件名。</param>
    /// <param name="args">参数。</param>
    /// <returns>第一个 bail 值。</returns>
    public Task<object?> SerialAsync(string name, params object?[] args) => Events.SerialAsync(this, name, args);

    /// <summary>并发分发并等待全部结束。</summary>
    /// <param name="name">事件名。</param>
    /// <param name="args">参数。</param>
    /// <returns>全部分发完成。</returns>
    public Task ParallelAsync(string name, params object?[] args) => Events.ParallelAsync(this, name, args);

    /// <summary>环绕组合分发。</summary>
    /// <param name="name">事件名。</param>
    /// <param name="args">参数。</param>
    /// <param name="next">最内层行为。</param>
    /// <returns>最外层监听器的返回值。</returns>
    public object? Waterfall(string name, object?[] args, Func<object?> next) =>
        Events.Waterfall(this, name, args, next);

    /// <summary>在本 fiber 上注册一个带清理的 effect。</summary>
    /// <param name="execute">effect 体。</param>
    /// <param name="label">诊断标签。</param>
    /// <returns>销毁句柄。</returns>
    public IEffectHandle Effect(Func<Effect> execute, string label = "anonymous") =>
        Fiber.Effect(execute, label);

    /// <summary>解析一次 <c>emit</c> 分发的监听器快照，<b>不调用</b>。</summary>
    /// <param name="name">事件名。</param>
    /// <param name="args">监听器参数。</param>
    /// <returns>监听器快照，按注册序；含本上下文的过滤器。</returns>
    /// <remarks>
    /// 上游是 <c>ctx.events.dispatch('emit', args)</c>，本仓的两个参数分开写。
    /// "先快照、后调用"是 <c>session/event</c> 的发布纪律（见 <c>ISessionPublication</c>），
    /// 而 <see cref="Emit"/> 把两步合成一步，所以这里需要一条能只要前一步的路。
    /// </remarks>
    public IReadOnlyList<EventCallback> ResolveListeners(string name, params object?[] args) =>
        Events.Resolve(DispatchMode.Emit, name, args, this);

    /// <summary>按指定模式解析一次分发的监听器快照，<b>不调用</b>。</summary>
    /// <param name="mode">分发模式（<c>session/flush</c> 用 <see cref="DispatchMode.Parallel"/>）。</param>
    /// <param name="name">事件名。</param>
    /// <param name="args">监听器参数。</param>
    /// <returns>监听器快照，按注册序。</returns>
    public IReadOnlyList<EventCallback> ResolveListeners(
        DispatchMode mode,
        string name,
        params object?[] args) =>
        Events.Resolve(mode, name, args, this);

    /// <summary>在本上下文中加载一个插件。</summary>
    /// <param name="plugin">插件声明。</param>
    /// <param name="config">原始配置。</param>
    /// <returns>新建的 fiber。</returns>
    public Fiber Plugin(Plugin plugin, object? config = null) => Registry.Plugin(this, plugin, config);

    /// <summary>以依赖声明的方式加载一个插件回调。</summary>
    /// <param name="inject">依赖声明。</param>
    /// <param name="callback">入口。</param>
    /// <param name="name">显示名。</param>
    /// <returns>新建的 fiber。</returns>
    public Fiber Inject(
        IReadOnlyDictionary<string, object?> inject,
        PluginCallback callback,
        string? name = null) =>
        Registry.Inject(this, inject, callback, name);

    /// <summary>提供一个服务。</summary>
    /// <param name="name">服务名。</param>
    /// <param name="value">服务值。</param>
    /// <param name="check">可用性判定（参数是<b>问话的那个依赖者</b>的上下文）。</param>
    /// <returns>撤下句柄。</returns>
    public IEffectHandle Provide(string name, object? value, Func<Context, bool>? check = null) =>
        Reflect.Provide(this, name, value, check);

    /// <summary>覆盖一个已提供服务的值。</summary>
    /// <param name="name">服务名。</param>
    /// <param name="value">新值。</param>
    public void SetService(string name, object? value) => Reflect.Set(this, name, value);

    /// <summary>内部：创建一个子上下文（供 <see cref="ReflectService.Notify"/> 构造带过滤的上下文）。</summary>
    internal Context CreateChild(
        Fiber fiber,
        IsolateScope isolate,
        InterceptScope intercept,
        Func<Context, bool>? filter) =>
        new(this, fiber, isolate, intercept, filter);

    /// <summary>内部：把本上下文改挂到另一个父上下文之下。</summary>
    /// <param name="newParent">新的父上下文。</param>
    /// <remarks>
    /// <para>
    /// <b>这是上游 <c>Object.setPrototypeOf(ctx, parent.ctx)</c> 的等价物，也是本类唯一的可变状态。</b>
    /// 它存在的原因很具体：loader 的 entry 可以在组之间移动（<c>tree.update(id, options, parent)</c>），
    /// 移动之后它的上下文必须挂到新组下面——否则隔离作用域继承的还是旧组，
    /// 而"父换了、作用域没换"是最难查的一类串味。
    /// </para>
    /// <para>
    /// <b>它只换父，不碰作用域映射。</b> 这一点照抄上游：<c>setPrototypeOf</c> 改的是上下文自己的原型，
    /// 而 ctx 上的隔离映射是<b>自有属性</b>，换原型不会动它。作用域的重建是另一件事，由
    /// loader 的 <c>patch-context</c> 钩子先做完（<see cref="IsolateScope.Reset"/>）。
    /// 两件事合成一件做（"换父时顺手重建作用域"）看起来更省事，实际会绕开"先重建后重载"的顺序：
    /// 重载过程中新建的 fiber 必须能看到<b>新</b>作用域，而顺手重建发生在重载之后。
    /// </para>
    /// <para>
    /// 只允许框架内部调用（loader）。插件作者拿不到它——上游那里 <c>setPrototypeOf</c> 是语言自带的，
    /// 谁都能写；这里显式收窄成内部能力，是因为"运行期换父"在 C# 里没有语言级的语义约束，
    /// 放开给插件就会变成一类无声的上下文错乱。
    /// </para>
    /// </remarks>
    internal void Reparent(Context newParent)
    {
        ArgumentNullException.ThrowIfNull(newParent);
        _parent = newParent;
    }

    /// <summary>
    /// 内部：给本上下文配上"自己的一层"作用域（上游 <c>loader/entry-init</c> 钩子）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>为什么要有一层自己的。</b> <see cref="Extend"/> 造出来的子上下文<b>共用</b>父的作用域对象，
    /// 这在"只读继承"时没问题；但 loader 的节点需要在自己的作用域上就地改内容
    /// （<see cref="IsolateScope.Reset"/>），共用的对象一改就把父的映射也改了。
    /// 上游的做法是在 <c>entry-init</c> 里给 ctx 补上 <c>Object.create(parent[isolate])</c> 两个自有属性；
    /// 这里做同一件事。
    /// </para>
    /// <para>
    /// <b>只能在还没有子上下文时调用。</b> 它换的是对象身份（不是内容），已经建立的子链会停在旧对象上。
    /// 节点刚创建、还没加载任何插件时正好满足这个前提——上游的钩子也挂在同一个时刻。
    /// </para>
    /// </remarks>
    internal void GiveOwnScopes()
    {
        IsolateMap = IsolateScope.Build(IsolateMap, []);
        InterceptMap = InterceptScope.Build(InterceptMap, []);
    }

    /// <summary>供诊断用的显示文本。</summary>
    /// <returns>形如 <c>Context &lt;root&gt;</c>。</returns>
    public override string ToString() => $"Context <{Fiber.Name}>";
}

/// <summary>一条日志记录。</summary>
/// <param name="Level">级别。</param>
/// <param name="Message">消息。</param>
/// <param name="Error">异常；可为空。</param>
public sealed record LogEntry(LogLevel Level, string Message, Exception? Error = null);

/// <summary>日志级别。</summary>
public enum LogLevel
{
    /// <summary>调试。</summary>
    Debug,

    /// <summary>信息。</summary>
    Information,

    /// <summary>警告。</summary>
    Warning,

    /// <summary>错误。</summary>
    Error,
}

/// <summary>日志输出的去处。</summary>
public interface ILogSink
{
    /// <summary>写一条。</summary>
    /// <param name="entry">记录。</param>
    void Write(LogEntry entry);
}

/// <summary>
/// 日志服务。
/// </summary>
/// <remarks>
/// <para>
/// B0 只做一件必须做对的事：<b>框架内部的失败不能静默消失</b>。
/// 卸载时某个清理抛错、观察者抛错、依赖者加载失败——这些都不该让流程中断（那是上面的纪律），
/// 但也绝不能就这么没了：不然"测试全绿"只是因为错误被吞掉。
/// </para>
/// <para>
/// 所以这里<b>默认就留痕</b>（<see cref="Errors"/>），即使一个 sink 都没装。
/// 留痕有上限：一个长期运行的进程里无界收集异常就是一个内存泄漏，
/// 而"最近 256 条"足以定位问题。
/// </para>
/// </remarks>
public sealed class LoggerService
{
    private const int MaxRetainedErrors = 256;

    // **这把锁是"拆树是真并发"换来的。** 上游的 logger 跑在单线程事件循环上，一个数组上同时
    // append 与 remove 是不可能的；本仓每个 fiber 的清理各跑各的 continuation，可能落在不同
    // 线程上，而它们全都往这里写。没有锁时的症状不是崩溃而是**偶发**：`List.RemoveAt(0)` 撞上
    // 别人刚删空 → `ArgumentOutOfRange`；`ToArray()` 撞上 `Remove` → 撕裂的数组。
    // §156 的十连跑里它表现为"测试主机进程不再退出"（约每五次一次）。
    private readonly Lock _gate = new();

    private readonly List<LogEntry> _entries = [];
    private readonly List<ILogSink> _sinks = [];
    private int _dropped;

    internal LoggerService(Context ctx) => Ctx = ctx;

    /// <summary>所属上下文。</summary>
    public Context Ctx { get; }

    /// <summary>保留的错误记录（最多 256 条）。</summary>
    /// <remarks>
    /// <b>它是一份快照，不是活视图。</b> 每次读都复制一份：调用方（测试、诊断报告）都是
    /// "事情做完之后回头看一眼"，没有一个需要"边写边看"。而活视图会让遍历撞上另一个线程的
    /// append——那正是 `DisposableList` 那条注释里说的同一个病。
    /// </remarks>
    public IReadOnlyList<LogEntry> Errors
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    /// <summary>因为超出上限而被丢弃的条数。</summary>
    public int Dropped
    {
        get
        {
            lock (_gate)
            {
                return _dropped;
            }
        }
    }

    /// <summary>当前挂着的输出去处个数。</summary>
    /// <remarks>
    /// <para>
    /// <b>这个数字是判据要用的观测面，不是给人看的统计。</b> 上游的启动器挂一个
    /// <c>logger.exporter</c> 收集告警，靠"成功之后处理器的条数少一"来证明它<b>摘掉了</b>
    /// （<c>logger.exporters.size</c>）。本仓的 <see cref="AddSink"/> 返回一个移除动作，
    /// 于是"摘没摘"只能从计数上看出来——没有这个属性，那条判据就只能改成"看后续还有没有
    /// 日志进来"，而那是<b>另一件事</b>（它证明的是过滤，不是解绑）。
    /// </para>
    /// <para>
    /// 它不参与任何生产逻辑：多一个去处少一个去处都不该改变谁来读这个数。
    /// </para>
    /// </remarks>
    public int SinkCount
    {
        get
        {
            lock (_gate)
            {
                return _sinks.Count;
            }
        }
    }

    /// <summary>加一个输出去处。</summary>
    /// <param name="sink">去处。</param>
    /// <returns>移除去处的动作。</returns>
    public Action AddSink(ILogSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);

        lock (_gate)
        {
            _sinks.Add(sink);
        }

        return () =>
        {
            lock (_gate)
            {
                _sinks.Remove(sink);
            }
        };
    }

    /// <summary>记一条错误。</summary>
    /// <param name="error">异常。</param>
    public void Error(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        Write(new LogEntry(LogLevel.Error, error.Message, error));
    }

    /// <summary>记一条。</summary>
    /// <param name="level">级别。</param>
    /// <param name="message">消息。</param>
    public void Log(LogLevel level, string message) => Write(new LogEntry(level, message));

    private void Write(LogEntry entry)
    {
        ILogSink[] targets;

        lock (_gate)
        {
            if (_entries.Count >= MaxRetainedErrors)
            {
                _entries.RemoveAt(0);
                _dropped++;
            }

            _entries.Add(entry);
            targets = [.. _sinks];
        }

        // **派发在锁外。** 一个 sink 可能回头再写日志（诊断类 sink 常这么干），
        // 在锁里派发就把"写日志要不要重入"这个问题留给了别人。
        foreach (var sink in targets)
        {
            try
            {
                sink.Write(entry);
            }
            catch (Exception)
            {
                // sink 自己炸了不能再引发一次日志——那会变成无限递归。
                // 唯一能做的就是把这条记下来，然后继续。
                lock (_gate)
                {
                    _dropped++;
                }
            }
        }
    }
}

/// <summary>把日志写成一行文本的去处（供 CLI 与测试使用）。</summary>
public sealed class TextLogSink : ILogSink
{
    private readonly Action<string> _write;

    /// <summary>创建去处。</summary>
    /// <param name="write">写一行的动作。</param>
    public TextLogSink(Action<string> write) => _write = write;

    /// <inheritdoc />
    public void Write(LogEntry entry) =>
        _write($"{entry.Level.ToString().ToLowerInvariant()}: {entry.Message}");
}

/// <summary>把环境能力挂到上下文上的扩展。</summary>
/// <remarks>
/// <b>环境不是通过服务名查找的。</b> 它必须在任何插件加载之前就存在，
/// 否则"第一个插件用什么时钟"就没有答案。所以它是构造时注入的字段，
/// 而不是运行时 <c>Provide</c> 的服务——这两者的生命周期完全不同。
/// </remarks>
public static class ContextEnvironmentExtensions
{
    /// <summary>建议的服务名。</summary>
    public const string ServiceName = "environment";

    /// <summary>把环境作为服务提供出去（供后续插件按名依赖）。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="environment">环境。</param>
    /// <returns>撤下句柄。</returns>
    public static IEffectHandle ProvideEnvironment(this Context ctx, IEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(environment);
        return ctx.Provide(ServiceName, environment);
    }

    /// <summary>读环境。</summary>
    /// <param name="ctx">上下文。</param>
    /// <returns>环境；未提供时为 <see langword="null"/>。</returns>
    public static IEnvironment? GetEnvironment(this Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.Get<IEnvironment>(ServiceName);
    }
}
