namespace Dsh.Ptc.Runtime;

using System.Text.Encodings.Web;
using System.Text.RegularExpressions;

using Dsh.Cordis;
using Dsh.Cosmokit;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// PTC 执行能力这个接缝的**服务定义**（上游 <c>ctx.ptcRuntime</c>）：
/// 一次运行 = 一份程序 ＋ 一组宿主绑定 ＋ 一个目录与死线，拿回捕获输出与最终结论。
/// </summary>
/// <remarks>
/// <para>
/// <b>运行时对工具和会话一无所知，那些是消费者的事。</b> 上游模块注释第一句就是这个分工：
/// "<c>Runtimes know nothing about tools or sessions; consumers own those concerns.</c>"
/// 于是这个抽象类里既没有 <c>ToolRuntime</c> 也没有 <c>Session</c>——它只认"程序、绑定、目录、
/// 预算、信号"，剩下的（哪些工具可见、结果怎么进历史、图像块要不要挂到外层）全部在
/// <c>ptc.ts</c> 那一侧。把工具概念漏进来，等于让每一个 provider（Node 子进程、CPython
/// 子进程、将来的容器）都要理解一遍工具注册表。
/// </para>
/// <para>
/// <b>契约误用才抛，程序失败不抛。</b> 上游原话："Program, budget, abort, and substrate failures
/// resolve in <see cref="PtcRunResult"/>; only Service Definition contract misuse rejects."
/// 分辨这两件事是这一层的全部纪律：一次跑坏的程序是**正常业务**（模型写的代码第一次不通是常态），
/// 而"传了一个不支持的选项"是调用方的 bug。把前者变成异常会让每一处调用点都要 <c>try</c>，
/// 而真正的契约误用就淹没在同一个异常类型里。
/// </para>
/// <para>
/// <b>实现方要担的六件事（上游把清单写在同一段注释里）：</b>
/// ① 桥接 structured-clone 能过的绑定；② 为每个声明的命名空间**物化**它的拒绝类；③ 把程序当成
/// 敌对的对方；④ 把不同的状态归属者隔离；⑤ 卸载时终止**并等待**在飞的运行；⑥ 只报
/// <see cref="PtcRunResult"/> 里的结论。
/// </para>
/// <para>
/// <b>这个包不提供任何 provider。</b> 上游把它叫作 Service Definition，实现分散在
/// <c>ptc-runtime-node</c>（6,253 行）与实验性的 <c>ptc-runtime-python</c>（10,335 行）里。
/// 本仓 B6+ 才有执行侧；今天这一层存在，是为了让 <c>ptc.ts</c> 的 schema 生成与派发桥
/// 能按上游那样对着一个**类型**写，而不是对着一个还没定的形状猜。
/// </para>
/// </remarks>
public abstract partial class PtcRuntime
{
    /// <summary>服务名（<c>ctx.get('ptcRuntime')</c>，上游 <c>super(ctx, 'ptcRuntime')</c>）。</summary>
    public const string ServiceName = "ptcRuntime";

    /// <summary>程序是一段 async 函数体：顶层 <c>await</c> 与 <c>return</c> 都可用（上游 <c>'function-body'</c>）。</summary>
    public const string FunctionBodyProgramFormat = "function-body";

    /// <summary>程序是一段 REPL 片段：顶层声明、<c>await</c>、以及最后一个表达式（上游 <c>'repl'</c>）。</summary>
    public const string ReplProgramFormat = "repl";

    /// <summary>构造即注册：服务名与生命周期都由这一句决定。</summary>
    /// <param name="ctx">挂载上下文；服务的生命周期跟着它的 fiber。</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">同一个作用域里已经有 provider 注册过这个名字。</exception>
    /// <remarks>
    /// <para>
    /// <b>注册写在基类构造里，是上游 <c>super(ctx, 'ptcRuntime')</c> 的等价物。</b> 让每个子类
    /// 自己写一遍 <c>ctx.Provide("ptcRuntime", this)</c> 的代价不是重复四行，而是**服务名会有两份
    /// 真相**：某一天有人把其中一处改成 <c>"ptc-runtime"</c>，症状是"provider 装上了，但
    /// <c>ptc.ts</c> 找不到它"。
    /// </para>
    /// <para>
    /// <b>它是"构造即注册"，所以重名会当场抛。</b> 本仓的 <c>Provide</c> 在同作用域重名时抛
    /// （消息里带 <c>has been registered</c>），这与上游 cordis 的 <c>Service</c> 语义一致：
    /// 静默覆盖会让两个组件各自以为自己在提供同一个服务，而只有一个生效——症状是"某功能时好时坏"，
    /// 取决于加载顺序。
    /// </para>
    /// </remarks>
    protected PtcRuntime(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        ctx.Provide(ServiceName, this);
    }

    /// <summary>
    /// <see cref="RunAsync"/> 期望程序用哪种语言写，小写标识符。
    /// </summary>
    /// <remarks>
    /// <b>它是信息，不是闸门。</b> 上游原话："Informational, not gating — a consumer that generates
    /// language-specific presentation (typed SDK stubs, usage instructions) switches on it and
    /// fails loud on a language it cannot present." 已知值：<c>typescript</c>（已发布的后端）与
    /// <c>python</c>（实验性、私有）。消费者认不出某种语言时**自己**响亮地失败，而不是让运行时
    /// 假装能跑。
    /// </remarks>
    public abstract string Language { get; }

    /// <summary>
    /// 执行底座是什么，小写标识符。
    /// </summary>
    /// <remarks>
    /// <b>它是描述，不是安全声明。</b> 上游把这句话写死了："a descriptor so deployments and
    /// diagnostics can tell backends apart, not a security claim." 已知值：
    /// <c>worker-thread</c> / <c>process</c> / <c>container</c>。拿它当"这个后端隔离得更好"的
    /// 证据，是这一格最容易被误用的一种读法。
    /// </remarks>
    public abstract string Isolation { get; }

    /// <summary>
    /// 源码的求值形态，与"provider 是否为某个归属者保留状态"无关。
    /// </summary>
    /// <remarks>
    /// <b>返回上游那两个字符串字面量，而不是再造一个枚举。</b> 消费侧（<c>Dsh.Tools</c> 的
    /// <c>SdkProgramFormat</c>）已经有自己的两值枚举——它是**渲染器**的词表，与"provider 报什么"
    /// 不是一件事。这里再定义一个枚举只会让同一件事有两个词表，而它们之间的两格映射本来就要显式
    /// 写在 <c>ptc.ts</c> 里（那一侧认不出来时要响亮失败）。
    /// </remarks>
    public virtual string ProgramFormat => FunctionBodyProgramFormat;

    /// <summary>
    /// 释放某个归属者保留的环境，并等待它的执行资源全部收尾。
    /// </summary>
    /// <param name="owner">与请求里 <see cref="PtcRunRequest.StateOwner"/> 同一个对象。</param>
    /// <returns>资源释放完成。</returns>
    /// <exception cref="InvalidOperationException">有托管的清理失败。</exception>
    /// <remarks>
    /// <b>无状态的 provider 没有要释放的东西，所以默认是空实现。</b> 上游："Stateless providers
    /// have no retained resources to release." 有状态的 provider 覆写它，并且要**等**——上游注释
    /// 写的是 "await its execution resources"，调用方在这之后才认为那个归属者结束了。
    /// </remarks>
    public virtual Task ReleaseAsync(object owner)
    {
        _ = owner;
        return Task.CompletedTask;
    }

    /// <summary>provider 自己的程序用法说明，供消费者与语言一起展示。</summary>
    /// <remarks>
    /// <b>默认是空串，而不是"通用说明"。</b> 上游："Provider-owned program usage guidance."
    /// 谁最懂某个底座的限制（能跨哪些边界、有没有启动开销、哪些 API 不可用）谁写——写成一段
    /// 放在服务定义里的通用说明，等于把"某个底座的限制"冒充成"所有底座的限制"。
    /// </remarks>
    public virtual string ExecutionInstructions => string.Empty;

    /// <summary>部署的文件策略模式；provider 不支持约束时为 <see langword="null"/>。</summary>
    /// <remarks>
    /// <b><see langword="null"/> 的意思是"我没有约束能力"，不是"没有约束"。</b> 消费者据此决定
    /// 要不要在 <c>run_code</c> 的参数里提供 <c>sandbox_permissions</c> 那一组升级字段
    /// （<c>ptc.ts</c> 的 <c>controlParameters</c> 就按这一格分叉）；读成"没有约束"会让一次需要
    /// 升级审批的程序被静默放行。
    /// </remarks>
    public virtual SandboxMode? SandboxMode => null;

    /// <summary>配置的数值预算默认值与上限；provider 不支持逐次覆盖时为 <see langword="null"/>。</summary>
    /// <remarks>
    /// 同 <see cref="SandboxMode"/>：<see langword="null"/> 表示"我这一格没有选项可给"，
    /// 而不是"默认零"。
    /// </remarks>
    public virtual PtcRuntimeTimeout? Timeout => null;

    /// <summary>
    /// 执行之前把支持的选项与 provider 默认值解析出来。
    /// </summary>
    /// <param name="request">程序、绑定、取消，以及可选的执行选项。</param>
    /// <returns>完整的目录、死线与受支持的权限。</returns>
    /// <exception cref="InvalidOperationException">显式给的选项非法，或这个 provider 不支持。</exception>
    /// <remarks>
    /// <b>"解析"这一步必须能失败，且失败是抛。</b> 上游："<c>@throws When an explicit choice is
    /// invalid or unsupported by this provider.</c>" 一次显式给了预算却被静默换成默认值的运行，
    /// 症状是"这个程序有时候跑不完"——而调用方以为自己已经设了上限。
    /// </remarks>
    public abstract PtcRunSpec Resolve(PtcRunRequest request);

    /// <summary>
    /// provider 共用的策略前置闸门：按本 provider 声明的 <see cref="SandboxMode"/> 解释请求里的
    /// <see cref="PtcRunRequest.SandboxPolicy"/>，并解析出绝对工作目录。
    /// </summary>
    /// <remarks>
    /// <b>不支持约束的 provider 收到策略必须拒，声明了约束的 provider 缺策略也必须拒。</b>
    /// 两种静默放行都会让 run_code 的审批结果失去意义：前者假装执行了受限程序，
    /// 后者把一次待审批的运行当普通程序跑。
    /// <para>
    /// 这里只做“契约前置”，不做 confinement 本身；真正执行隔离仍是具体 provider 的事。
    /// </para>
    /// </remarks>
    protected PtcRunSpec ResolveWithPolicy(PtcRunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _ = ValidateBindings(request);

        if (SandboxMode is not null)
        {
            var policy = request.SandboxPolicy
                ?? throw new InvalidOperationException("run requires a resolved sandbox policy");
            var confinedCwd = request.Cwd ?? policy.WorkspaceRoot;
            if (!Path.IsPathFullyQualified(confinedCwd))
            {
                throw new InvalidOperationException("cwd must be absolute");
            }

            return new PtcRunSpec(request, confinedCwd, ResolveTimeout(request.TimeoutMs));
        }

        if (request.SandboxPolicy is not null)
        {
            throw new InvalidOperationException(
                "runtime does not support confinement but received a sandbox policy");
        }

        if (string.IsNullOrWhiteSpace(request.Cwd) || !Path.IsPathFullyQualified(request.Cwd))
        {
            throw new InvalidOperationException("cwd must be absolute");
        }

        return new PtcRunSpec(request, request.Cwd, ResolveTimeout(request.TimeoutMs));
    }

    /// <summary>
    /// 校验宿主绑定表：全局名与错误类名必须是可移植标识符，后端自用槽与保留字不能占用，
    /// 同一个全局不能被声明两次，错误对象的成员名也不能撞协议保留名或 dunder 形式。
    /// </summary>
    protected IReadOnlyDictionary<string, PtcBindingNamespace> ValidateBindings(PtcRunRequest request)
    {
        var bindings = new Dictionary<string, PtcBindingNamespace>(StringComparer.Ordinal);
        foreach (var ns in request.Bindings)
        {
            RequireUsableIdentifier(ns.Global, "binding global");
            if (PortableIdentifiers.ReservedBindingGlobals.Contains(ns.Global))
            {
                throw new InvalidOperationException($"reserved binding global {Quote(ns.Global)}");
            }

            if (!bindings.TryAdd(ns.Global, ns))
            {
                throw new InvalidOperationException($"duplicate binding global {Quote(ns.Global)}");
            }
        }

        var errorClassNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ns in request.Bindings)
        {
            if (ns.ErrorClass is not { } descriptor)
            {
                continue;
            }

            RequireUsableIdentifier(descriptor.Name, "binding error class");
            if (PortableIdentifiers.ReservedBindingGlobals.Contains(descriptor.Name))
            {
                throw new InvalidOperationException($"reserved binding global {Quote(descriptor.Name)}");
            }

            if (bindings.ContainsKey(descriptor.Name) || !errorClassNames.Add(descriptor.Name))
            {
                throw new InvalidOperationException($"duplicate injected global {Quote(descriptor.Name)}");
            }

            var member = descriptor.MemberNameProperty;
            if (member.Length == 0
                || PortableIdentifiers.ReservedErrorMembers.Contains(member)
                || PortableIdentifiers.DunderMember.IsMatch(member))
            {
                throw new InvalidOperationException($"binding error member property {Quote(member)} is not usable");
            }
        }

        return bindings;
    }

    private static void RequireUsableIdentifier(string name, string role)
    {
        if (!BindingIdentifier().IsMatch(name) || PortableIdentifiers.ReservedWords.Contains(name))
        {
            throw new InvalidOperationException($"{role} {Quote(name)} is not a usable identifier");
        }
    }

    private static string Quote(string value) =>
        "\"" + JavaScriptEncoder.Default.Encode(value) + "\"";

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex BindingIdentifier();

    /// <summary>
    /// 三态死线解析：未设置取 provider 默认并与上限取小；显式 null 是无死线；
    /// 显式正数封顶；非正/非有限数拒绝。provider 没有 <see cref="Timeout"/> 时不支持逐次覆盖。
    /// </summary>
    private double? ResolveTimeout(Optional<double?> requested)
    {
        if (Timeout is null)
        {
            if (requested.HasValue)
            {
                throw new InvalidOperationException("per-call timeout is unsupported");
            }

            return null;
        }

        if (!requested.HasValue)
        {
            return Math.Min(Timeout.DefaultMs, Timeout.MaxMs);
        }

        var value = requested.Value;
        if (value is null)
        {
            return null;
        }

        if (!double.IsFinite(value!.Value) || value.Value <= 0)
        {
            throw new InvalidOperationException("timeoutMs must be a positive finite number");
        }

        return Math.Min(value.Value, Timeout.MaxMs);
    }

    /// <summary>
    /// 执行已解析的输入；程序的结果作为结果对象的字段回来。
    /// </summary>
    /// <param name="spec">目录、死线、程序、绑定、取消，以及受支持的策略。</param>
    /// <returns>捕获的输出与执行结论。</returns>
    /// <remarks>
    /// <b>这个方法不抛"程序失败"。</b> 见类备注：失败是 <see cref="PtcRunResult.Error"/> 那一格。
    /// 唯一会从这里漏出来的是**契约误用**（例如 <paramref name="spec"/> 里缺了必填格），
    /// 而那是本仓类型系统已经在编译期挡掉的一部分。
    /// </remarks>
    public abstract Task<PtcRunResult> RunAsync(PtcRunSpec spec);
}
