namespace Dsh.Tools.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Session;
using Dsh.SystemPrompt;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>`run_code` 那一族判据共用的装配与观察面。</summary>
/// <remarks>
/// <para>
/// <b>抽出来是因为"取消面"横跨三个入口。</b> 派发前就中止（上游 1928）、运行中途中止
/// （1952）、以及运行结束后信号已中止（结论要改写成 <c>ABORTED</c>）分别落在注册表的三段上，
/// 但它们要的是同一份夹具：一个 <c>mode: 'ptc'</c> 的注册表、一个真会话、一个固定工作目录、
/// 一只会记账的 <c>echo</c>、以及一个能按用例编程的运行时。
/// </para>
/// <para>
/// <b>每个用例都该拿到自己的 <see cref="Setup"/>。</b> 会话、运行时、<c>echo</c> 的记账表
/// 全是可变状态；共享一份会让"这一条看见的"混进"上一条留下的"。<see cref="MountedAsync"/>
/// 每次现造。
/// </para>
/// </remarks>
internal static class RunCodeHarness
{
    /// <summary>`run_code` 在注册表里的名字。</summary>
    internal const string RunCode = ToolRuntime.RunCodeName;

    /// <summary>一次装配的全部可变件。</summary>
    /// <param name="Context">装配它的插件上下文（要加监听器的用例从这里拿）。</param>
    /// <param name="Runtime_">注册表本体（下划线避开下面那个 <paramref name="Runtime"/>）。</param>
    /// <param name="Runtime">可编程的 PTC 运行时。</param>
    /// <param name="Session">真会话（事件留痕读它）。</param>
    /// <param name="Agent">作用域键：只带一个身份。</param>
    /// <param name="EchoCalls">`echo` 真被调用过几次、带什么值。</param>
    /// <remarks>
    /// <b><paramref name="EchoCalls"/> 是并发写的。</b> 工具体跑在驱动道那个线程池线程上，
    /// 并列派发时还会同时有两条在写；用例这一侧又在读，所以写入必须持锁（否则两条并列
    /// `Add` 会丢一条，而丢的那条看起来正好是"背压把它拦住了"）。读侧要么在本线程
    /// 已经等到确定时刻之后读，要么走 <see cref="Quietly"/> 那样的窗口。
    /// </remarks>
    internal sealed record Setup(
        Context Context,
        ToolRuntime Runtime_,
        ScriptedRuntime Runtime,
        Session Session,
        AgentKey Agent,
        List<string> EchoCalls);

    /// <summary>装一份 `mode: 'ptc'` 的注册表；会话、目录、一只会记账的 <c>echo</c> 都在。</summary>
    /// <param name="sessionId">会话标识（只影响日志，不影响判据）。</param>
    /// <param name="mode">呈现模式；默认 PTC。</param>
    /// <param name="maxParallelSubCalls">同时可跑的嵌套子调用上限（上游 <c>maxParallelSubCalls</c>）。</param>
    /// <returns>装配好的服务。</returns>
    /// <remarks>
    /// <b>上限同时是"待写日志"的上限。</b> 上限只写 10 的时候，背压那条规则（写不动的日志
    /// 不许让滞留结论无界增长）根本不会被触发——判它必须把它压到 1。见
    /// `BoundsPendingLogWritesWithoutWithholdingSettledValuesFromTheProgram`。
    /// </remarks>
    internal static async Task<Setup> MountedAsync(
        string sessionId = "run-code-harness",
        string mode = "ptc",
        int maxParallelSubCalls = 10)
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        _ = await ctx.Plugin(ToolRuntime.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["mode"] = mode,
            ["maxParallelSubCalls"] = maxParallelSubCalls,
        }).AwaitAsync();

        var runtime = new ScriptedRuntime(ctx, "typescript");
        var runtime_ = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!;
        var session = Session.Create(new SessionId(sessionId));
        _ = ctx.Provide(ToolRuntime.AgentSessionServiceName, new RecordingSession(session));
        _ = ctx.Provide(ToolRuntime.WorkingDirectoryServiceName, new FixedDirectory("/workspace"));

        var echoCalls = new List<string>();
        runtime_.At(ctx).Register(DefineTool.Create(new DefineToolOptions
        {
            Name = "echo",
            Description = "Echo tool.",
            Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["value"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "string",
                    ["required"] = true,
                },
            },
            Output = new ToolOutputSpec(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "string" },
                (_, value) => [new TextBlock((string)value!)]),
            Execute = (args, _) =>
            {
                var value = (string)((IReadOnlyDictionary<string, object?>)args!)["value"]!;

                // 并列派发时这里有两条同时在写；不持锁会丢一条，而丢的那条看起来
                // 正好是"被背压拦住了"——一个假绿。
                lock (echoCalls)
                {
                    echoCalls.Add(value);
                }

                return Task.FromResult<object?>($"echo:{value}");
            },
        }));

        return new Setup(ctx, runtime_, runtime, session, new AgentKey("owner"), echoCalls);
    }

    /// <summary>上游那条判据里那张参数树：外层一个对象根，内层一个带描述的字符串。</summary>
    /// <param name="inner">内层 <c>description</c> 的值。</param>
    /// <returns>新造的一份（每次调用都独立，好让"替换"真的是替换）。</returns>
    internal static IReadOnlyDictionary<string, object?> ParameterSchema(string inner) =>
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["value"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "string",
                    ["description"] = inner,
                },
            },
        };

    /// <summary>从一份声明里取内层那个 `description`（"参数树也是快照"的观察点）。</summary>
    /// <param name="schema">被观察的声明。</param>
    /// <returns>内层描述。</returns>
    internal static object? InnerDescription(ToolSchema schema) =>
        Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(schema.Parameters["properties"])["value"])["description"];

    /// <summary>有界等待：超时就**变红**，不是让整份判据挂住（§213 的教训）。</summary>
    /// <param name="task">在等的那个事件。</param>
    /// <param name="what">等的是什么（写进失败消息）。</param>
    /// <returns>那个事件。</returns>
    internal static async Task Within(Task task, string what)
    {
        if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false) != task)
        {
            throw new InvalidOperationException($"timed out waiting for {what}");
        }

        await task.ConfigureAwait(false);
    }

    /// <summary>有界等待，带结果（<c>await</c> 一个可能永不落定的任务时用它）。</summary>
    /// <param name="task">在等的那个事件。</param>
    /// <param name="what">等的是什么（写进失败消息）。</param>
    /// <typeparam name="T">结果类型。</typeparam>
    /// <returns>那个事件的结果。</returns>
    /// <remarks>
    /// <b>为什么需要泛型这一支。</b> 一条 <c>run_code</c> 在驱动道里抛异常时，程序的等待
    /// **永远不会落定**（`Outcome` 只在派发落定或放弃时被写），于是裸 <c>await</c> 的症状是
    /// 整份判据挂住、没有汇总行。有界等待把那个形态换成一条 <c>[FAIL]</c>——
    /// 这是变异能"红"而不是"挂住"的前提。
    /// </remarks>
    internal static async Task<T> Within<T>(Task<T> task, string what)
    {
        await Within((Task)task, what).ConfigureAwait(false);
        return await task.ConfigureAwait(false);
    }

    /// <summary>等到 <c>echo</c> 真的被调用到第 <paramref name="count"/> 次；超时即失败。</summary>
    /// <param name="setup">这次装配。</param>
    /// <param name="count">要等到几条。</param>
    /// <param name="what">等的是什么（写进失败消息）。</param>
    /// <returns>到位之后的完成。</returns>
    /// <remarks>
    /// <b>正向断言（"某条**该**开工"）用它，不许用 <see cref="Quietly"/>。</b> 200 毫秒的窗口
    /// 只够判"还没"；拿它判"该来的来了"会在机器忙时随机红（§225 实测：同一个变异下
    /// 对照判据一次绿一次红，差的只是前面刚跑过三次构建）。
    /// </remarks>
    internal static async Task WaitForEchoCalls(Setup setup, int count, string what)
    {
        var deadline = TimeSpan.FromSeconds(10);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            int seen;
            lock (setup.EchoCalls)
            {
                seen = setup.EchoCalls.Count;
            }

            if (seen >= count)
            {
                return;
            }

            if (clock.Elapsed > deadline)
            {
                throw new InvalidOperationException(
                    $"timed out waiting for {what} (saw {seen} of {count})");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(5)).ConfigureAwait(false);
        }
    }

    /// <summary>等到某个可观察量成立；超时即失败。</summary>
    /// <param name="condition">要成立的那个条件（轮询，不许阻塞）。</param>
    /// <param name="what">等的是什么（写进失败消息）。</param>
    /// <returns>成立之后的完成。</returns>
    /// <remarks>
    /// <para>
    /// <b>上游用 <c>await Promise.resolve()</c> 等一轮微任务，本仓没有等价物（`C335`）。</b>
    /// JS 里"程序发一次子调用 ⇒ 监听器跑过 ⇒ 工具体跑起来"是同一 tick 内的微任务链，
    /// 一轮 <c>await</c> 正好把它推完；C# 里这一段要过驱动道的若干次线程池调度，
    /// "一轮 <c>Task.Yield</c>"早得离谱——于是正向断言会随机红（§225 实测到过一次），
    /// 而反向断言会随机绿（看着像"背压拦住了"，其实只是还没轮到）。
    /// </para>
    /// <para>
    /// <b>"值到手 ⇒ 监听器已经跑过"在 C# 里也是假话。</b> <c>Settle</c> 先把值交给程序，
    /// 再起那条不挡它的耐久记录（先给值、再记账），所以 `logs` 的自增可以晚于程序的下一行。
    /// </para>
    /// </remarks>
    internal static async Task WaitForFlag(Func<bool> condition, string what)
    {
        var deadline = TimeSpan.FromSeconds(10);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed > deadline)
            {
                throw new InvalidOperationException($"timed out waiting for {what}");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(5)).ConfigureAwait(false);
        }
    }

    /// <summary>安静窗口：这 <paramref name="window"/> 之内不许有任何新进展。</summary>
    /// <param name="window">窗口长度。</param>
    /// <returns>窗口走完的完成。</returns>
    /// <remarks>
    /// <b>它只能用来判"还没"。</b> 窗口里没事发生既可能是被拦住了，也可能是还没轮到——
    /// 所以用它造出来的判据必须同时有**两条**支撑，缺一不可：
    /// ① 同一条判据里紧跟一次"开闸之后就来了"（那不是时钟论证，是因果论证）；
    /// ② 一份变异：删掉背压循环（`porting/scripts/mut_run_code_backpressure.py` 的 M2）时
    /// 这条判据必须红——那证明这个窗口足够长，长到"没被拦住的话早就该来了"。
    /// **别拿它去判"该来的来了"**：机器一忙它就会红（§225 实测过一次）。
    /// </remarks>
    internal static Task Quietly(TimeSpan? window = null) =>
        Task.Delay(window ?? TimeSpan.FromMilliseconds(200));

    /// <summary>跑一次 `run_code`。</summary>
    /// <param name="setup">这次装配。</param>
    /// <param name="code">程序正文。</param>
    /// <param name="agent">作用域键；省略表示"没有主体的程序"。</param>
    /// <param name="signal">调用方那条信号；省略表示一条永不中止的。</param>
    /// <param name="callId">调用标识。</param>
    /// <returns>注册表的结论。</returns>
    internal static Task<ToolExecutionResult> RunAsync(
        Setup setup,
        string code,
        object? agent = null,
        AbortSignal? signal = null,
        string callId = "call-1")
    {
        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["code"] = code,
            ["description"] = "Run the test program",
        };

        return setup.Runtime_.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId(callId),
            RunCode,
            arguments,
            signal ?? new AbortController().Signal,
            Agent: agent));
    }

    /// <summary>会话里某一类事件的留痕。</summary>
    /// <param name="setup">这次装配。</param>
    /// <param name="type">事件类型。</param>
    /// <returns>按落盘顺序。</returns>
    internal static IReadOnlyList<SessionEvent> Events(Setup setup, string type) =>
        [.. setup.Session.SnapshotEvents().Where(@event => @event.Type == type)];

    /// <summary>取一条匿名会话事件的数据面。</summary>
    /// <param name="event">那条事件。</param>
    /// <returns>数据表。</returns>
    internal static IReadOnlyDictionary<string, object?> Data(SessionEvent @event) =>
        Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            Assert.IsType<UnknownSessionEvent>(@event).Data);

    /// <summary>取结论的内容块（成败两支同形）。</summary>
    /// <param name="result">注册表的结论。</param>
    /// <returns>内容块。</returns>
    internal static IReadOnlyList<ContentBlock> ContentOf(ToolExecutionResult result) => result.Value switch
    {
        ToolExecutionResult.Success success => success.Content,
        ToolExecutionResult.Failure failure => failure.Content,
        _ => throw new InvalidOperationException("unexpected result shape"),
    };

    /// <summary>取结论里第一个文本块。</summary>
    /// <param name="result">注册表的结论。</param>
    /// <returns>那段文本（失败结论带 `Error: ` 信封）。</returns>
    internal static string TextOf(ToolExecutionResult result) =>
        Assert.IsType<TextBlock>(ContentOf(result)[0]).Text;

    /// <summary>作用域键：只带一个身份（与 §215／§216 的夹具同形）。</summary>
    /// <param name="Id">身份标识。</param>
    internal sealed record AgentKey(string Id);

    /// <summary>会话接缝的替身：一个真会话，谁问都给这一份。</summary>
    /// <param name="session">那份会话。</param>
    internal sealed class RecordingSession(Session session) : IAgentSessionSeam
    {
        /// <inheritdoc />
        public Session SessionOf(object agent) => session;
    }

    /// <summary>目录接缝的替身：一个固定目录（有代理的 <c>run_code</c> 必须问得到它）。</summary>
    /// <param name="directory">那个目录。</param>
    internal sealed class FixedDirectory(string directory) : IWorkingDirectorySeam
    {
        /// <inheritdoc />
        public Task<string> EnsureAsync(object agent, AbortSignal signal) => Task.FromResult(directory);
    }

    /// <summary>可编程的运行时：<c>Behavior</c> 决定这次程序做什么。</summary>
    /// <param name="ctx">插件上下文。</param>
    /// <param name="language">声明的语言。</param>
    internal sealed class ScriptedRuntime(Context ctx, string language) : PtcRuntime(ctx)
    {
        /// <summary>这次运行的行为；省略等于"什么都不做、空日志"。</summary>
        public Func<PtcRunRequest, Task<PtcRunResult>> Behavior { get; set; } =
            _ => Task.FromResult(new PtcRunResult([]));

        /// <summary>最近一次的请求（"没派发"的唯一证据）。</summary>
        public PtcRunRequest? LastRequest { get; private set; }

        /// <inheritdoc />
        public override string Language => language;

        /// <inheritdoc />
        public override string Isolation => "scripted";

        /// <inheritdoc />
        public override PtcRunSpec Resolve(PtcRunRequest request)
        {
            LastRequest = request;
            return new PtcRunSpec(
                request,
                request.Cwd ?? "/workspace",
                request.TimeoutMs.HasValue ? request.TimeoutMs.Value : 120_000);
        }

        /// <inheritdoc />
        public override Task<PtcRunResult> RunAsync(PtcRunSpec spec)
        {
            LastRequest = spec.Request;
            return Behavior(spec.Request);
        }
    }
}
