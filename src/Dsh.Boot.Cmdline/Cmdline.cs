namespace Dsh.Boot.Cmdline;

using Dsh.Cordis;

/// <summary>启动器交给应用的那条命令行：提供事实、解析参数、绑 stdio 寿命。</summary>
/// <remarks>
/// <para>
/// 上游是三个自由函数（<c>provideCmdline</c> / <c>parseCmdline</c> / <c>exitOnStdinEnd</c>）。
/// 本仓收在一个静态类里：C# 没有模块级的自由函数，而三者的共同点正是"都作用在同一组服务上"。
/// </para>
/// <para>
/// <b>没有任何一行代码知道 profile、Loader 或配置。</b> 这一层只把启动器给的三样事实
/// 转成应用能用的形状，所以它可以被一条<trivial>上下文驱动——不是"顺手能测"，是"没有别的入口"。
/// </para>
/// </remarks>
public static class Cmdline
{
    /// <summary>把启动器的事实放到宿主上下文上（在树挂载之前）。</summary>
    /// <param name="ctx">树将挂载其下的宿主上下文。</param>
    /// <param name="host">内层参数、退出请求、可选的启动就绪信号。</param>
    /// <remarks>
    /// <b>提供时就把参数复制一份。</b> 是快照不是引用：宿主在 <see cref="Provide"/> 之后改它自己那份列表，
    /// 必须不影响任何解析器。这条有专门用例（先提供、再改调用方的列表、最后读快照）。
    /// </remarks>
    public static void Provide(Context ctx, CmdlineHost host)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(host);

        ctx.Provide(CmdlineServices.Args, new CmdlineArgsSnapshot(host.Args));
        ctx.Provide(CmdlineServices.Exit, host.Exit);
        if (host.Ready is not null)
        {
            ctx.Provide(CmdlineServices.Ready, host.Ready);
        }
    }

    /// <summary>用应用自己的旗标家族解析内层参数；帮助/版本/用法错误都变成"请求退出"。</summary>
    /// <param name="ctx">带着 <c>cmdlineArgs</c> 与 <c>appExit</c> 的插件上下文。</param>
    /// <param name="program">应用的命令行（旗标、描述、动作、子命令都已声明）。</param>
    /// <exception cref="InvalidOperationException">
    /// 启动器没提供命令行或退出请求；或程序里没有任何命令声明动作。
    /// </exception>
    /// <exception cref="System.Exception">动作自己抛的非"请求退出"异常，原样上抛。</exception>
    /// <remarks>
    /// <para>
    /// <b>两处检查都在解析之前，顺序是判据。</b> 先查服务（缺了就没法把结局交出去），
    /// 再查动作（缺了会"解析成功但什么都不发布"）。反过来会让"没有动作"的诊断被
    /// "没有服务"盖掉，而两者处置完全不同：前者是应用写错了，后者是启动器接错了。
    /// </para>
    /// <para>
    /// <b>只接一种异常。</b> <see cref="AppExitRequestedException"/> 交给 <c>appExit</c>；
    /// 其它一切原样抛——把应用自己的崩溃翻译成"退出码 1"会让它长得像一次用法错误。
    /// </para>
    /// </remarks>
    public static void Parse(Context ctx, IAppProgram program)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(program);

        // 非 strict：上游走的是全局服务表（ctx.get），因为 appExit 是可选宿主值、
        // 插件只注入 cmdlineArgs。本仓的 Get 不声明注入，所以那条理由自然消失，
        // 但"读不到就返回 null 而不是抛"这一点要保住——缺服务时要报自己的那句话。
        var args = ctx.Get<ICmdlineArgs>(CmdlineServices.Args, strict: false);
        var exit = ctx.Get<AppExit>(CmdlineServices.Exit, strict: false);
        if (args is null || exit is null)
        {
            throw new InvalidOperationException(
                $"{program.Name}: the launcher must provide ctx.cmdlineArgs and ctx.appExit before the tree mounts");
        }

        if (!program.HasAction)
        {
            throw new InvalidOperationException(
                $"{program.Name}: no command in the program declares an action; parseCmdline runs "
                + "the invoked command's action on a successful parse, and app code there publishes its service");
        }

        try
        {
            program.Parse(args.Get());
        }
        catch (AppExitRequestedException requested)
        {
            exit(requested.Code);
        }
    }

    /// <summary>让 stdin 的 EOF 在启动成功提交之后请求有界退出。</summary>
    /// <param name="ctx">带着启动器退出请求与就绪信号的应用插件上下文。</param>
    /// <param name="label">effect 标签，指明是哪个应用装了这个寿命绑定。</param>
    /// <exception cref="InvalidOperationException">两个服务有缺，或宿主没装 stdin 接缝。</exception>
    /// <remarks>
    /// <para>
    /// <b>为什么不是"EOF 一到就退"。</b> EOF 可能比启动完成先到（客户端写完就关）。
    /// 直接退会把"正在失败的启动"改写成"正常退出 0"——于是崩溃被静默成成功。
    /// 所以走 <see cref="IAppReady.OnReady"/>：<b>就绪之后才退</b>，启动的失败仍然是进程的结局。
    /// </para>
    /// <para>
    /// <b>调用时机由调用方负责：只在动作接受了这次调用之后调。</b>
    /// 帮助与用法错误不该开始一段传输寿命。
    /// </para>
    /// <para>
    /// <b>不读 stdin。</b> 这个监听器只订阅 EOF；EOF 之前到达的字节留给协议传输
    /// （它挂载后照原样读得到）。拆卸时摘掉监听器并取消一个尚未执行的就绪回调。
    /// </para>
    /// </remarks>
    public static void ExitOnStdinEnd(Context ctx, string label)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentException.ThrowIfNullOrEmpty(label);

        var exit = ctx.Get<AppExit>(CmdlineServices.Exit, strict: false);
        var ready = ctx.Get<IAppReady>(CmdlineServices.Ready, strict: false);
        if (exit is null || ready is null)
        {
            throw new InvalidOperationException(
                "stdio app: the launcher must provide ctx.appExit and ctx.appReady before the tree mounts");
        }

        var stdin = CmdlineInternals.Stdin
            ?? throw new InvalidOperationException(
                "stdio app: no stdin seam is installed; the host must provide one before binding the lifetime");

        var active = true;
        var ended = false;
        IDisposable cancelReady = NoopDisposable.Instance;

        void OnEnd()
        {
            // `ended` 挡住重复 EOF（有的流会连着报）；`active` 挡住拆卸之后的迟到回调。
            if (!active || ended)
            {
                return;
            }

            ended = true;
            cancelReady = ready.OnReady(() => exit(0));
        }

        // 先注册 effect 再订阅：反过来的话，两步之间发生拆卸就会留下一个没人摘的监听器。
        ctx.Effect(
            () => new Effect.Disposer(() =>
            {
                active = false;
                cancelReady.Dispose();
                stdin.OffEnd(OnEnd);
                return default;
            }),
            label);

        stdin.OnceEnd(OnEnd);

        // EOF 已经在绑定之前发生过时，事件不会再来第二次——补一次延迟检查。
        // 延迟而不是立即：让"刚绑上就被拆掉"那种情形有插队的机会（此时 active 已是 false）。
        if (stdin.ReadableEnded)
        {
            CmdlineInternals.Schedule(OnEnd);
        }
    }

    /// <summary>空清理条目。</summary>
    /// <remarks>
    /// 不塞 <see langword="null"/> 是为了让 <see cref="IDisposable.Dispose"/> 的调用点不必判空——
    /// "还没装上就绪回调"是常态（EOF 没来之前），不是异常状态。
    /// </remarks>
    private sealed class NoopDisposable : IDisposable
    {
        /// <summary>共享实例。</summary>
        internal static NoopDisposable Instance { get; } = new();

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }
}
