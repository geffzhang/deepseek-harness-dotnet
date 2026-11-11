namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Boot.AppBoot;

/// <summary>
/// <see cref="FailLoud"/>：一次没接住的失败怎么变成一行诊断加一次退出。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游 <c>describe('installFailLoud')</c> 有 10 条 <c>it</c>，本仓现在 10 条全对上。</b>
/// 第 4 条（<c>does not report an activation rejection shared by entries in the boot audit</c>）
/// 由 §366 的 <c>AssembledActivationRejectionTests</c> 一比一落下（真入口双向判据）。
/// ⚠️ **§366 时效标注**：旧版这里写「要 <c>auditStartupEntries</c> ＋ 真 <c>Context</c> ＋
/// 真 Loader，本仓一件都没有 ⇒ 记成 <c>C196</c> 的 gap」。`StartupAudit.cs` 早已落地，
/// `StartupAuditTests` 有 20 次执行；<c>C196</c> 的缺口是那张影子表，不是整个审计。
/// 原文按 §337 保留作历史；「不写一个总是空表的接缝」仍然对 —— 现在生产者是真实的失败原因。
/// </para>
/// <para>
/// <b>一条上游没有的判据：<c>AdmitsWhenItCannotDescribeTheValue</c>。</b> 上游的
/// <c>util.inspect</c> 什么都印得出来；本仓只做三种形状（字符串 / 异常 / 一层映射或序列），
/// 其余显式承认"描述不了"。这条判据守的是"承认了也照常退出 1"——
/// 丢掉诊断可以，丢掉退出不行。
/// </para>
/// <para>
/// <b>所有用例都在假扮的进程面上跑。</b> 真进程上 <c>Exit(1)</c> 之后什么都没有可断言的，
/// 而这里要问的正是"写了几行、写了什么、退出码几、退出发生在释放之前还是之后"。
/// </para>
/// </remarks>
[Collection("FailLoudAndStartupAudit")]
public sealed class FailLoudTests
{
    private const string BinName = "dsh";

    /// <summary>诊断里那两个标签（上游注释说 Web profile 的 e2e 会匹配它们，别改字）。</summary>
    private const string LoadLabel = "fatal load failure";
    private const string UncaughtLabel = "fatal uncaught exception";

    /// <summary>一条错误拒绝 ⇒ 带标签的一行（含栈）＋ 退出 1。</summary>
    [Fact]
    public void WritesOneLabelledLineWithTheStackAndExitsOneOnARejection()
    {
        var proc = new FakeProcess();
        _ = FailLoud.Install(BinName, proc.Process);

        var error = Thrown(new InvalidOperationException("boom"));
        proc.Rejection(error);

        Assert.Single(proc.Written);
        Assert.Contains($"{BinName}: {LoadLabel}: ", proc.Written[0]);
        // 栈是"哪一行抛的"的唯一线索，必须真的在里面。
        Assert.Contains(error.StackTrace!, proc.Written[0]);
        Assert.Equal([1], proc.Exits);
    }

    /// <summary>
    /// 非异常的拒绝值照样成行；没有栈的异常回落到消息。
    /// </summary>
    /// <remarks>
    /// <b>"没有栈"在 C# 里是常态而不是特例。</b> 上游那条用例得手动
    /// <c>delete error.stack</c> 才造得出来；本仓的 <see cref="Exception.StackTrace"/>
    /// 本来就只有抛过之后才有值，所以同一处分支覆盖的是"新建出来还没抛的异常"。
    /// 两件事各用一次安装：一次安装只报第一个失败（闩），不是同一份里的两条断言。
    /// </remarks>
    [Fact]
    public void StringifiesANonErrorRejectionAndFallsBackToTheMessageWithoutAStack()
    {
        var plain = new FakeProcess();
        _ = FailLoud.Install(BinName, plain.Process);
        plain.Rejection("plain failure");
        Assert.Contains("'plain failure'", plain.Written[0]);
        Assert.Equal([1], plain.Exits);

        var bare = new FakeProcess();
        _ = FailLoud.Install(BinName, bare.Process);
        var stackless = new Exception("no stack");
        Assert.Null(stackless.StackTrace);
        bare.Rejection(stackless);
        Assert.Contains("no stack", bare.Written[0]);
        Assert.Equal([1], bare.Exits);
    }

    /// <summary>返回的动作把两条处理函数都摘掉；省略进程面时接真进程。</summary>
    /// <remarks>
    /// <b>后半句（真进程那一边）只判到"挂上再摘掉不抛"。</b> 上游用
    /// <c>process.listenerCount(...)</c> 数出 <c>+1 / 回到原值</c>，而 .NET 的
    /// <see cref="AppDomain.UnhandledException"/> 与 <see cref="TaskScheduler.UnobservedTaskException"/>
    /// 都没有"数我挂了几个"的公开面 ⇒ 那半条判据不可移植，登记在 <c>C195</c>。
    /// 这里不留一条假装在数的断言。
    /// </remarks>
    [Fact]
    public void ReturnsAnUninstallerThatRemovesBothHandlers()
    {
        var proc = new FakeProcess();
        var uninstall = FailLoud.Install(BinName, proc.Process);
        Assert.Equal(2, proc.HandlerCount);

        uninstall();
        Assert.Equal(0, proc.HandlerCount);

        // 真进程那一支：能挂能摘、不抛；测试进程本身不能退出（没有失败发生）。
        var uninstallReal = FailLoud.Install(BinName);
        uninstallReal();
    }

    /// <summary>退出要等释放钩子跑完（终端持有者用它把终端还回去）。</summary>
    /// <remarks>
    /// <para>
    /// <b>"还没兑现"这句话只能靠一道闸，不能靠 <c>Task.Yield</c>。</b> 第一版把释放钩子写成
    /// <c>async () => { await Task.Yield(); … }</c>，再在触发之后立刻断言
    /// <c>Assert.Empty(proc.Exits)</c>——那不是判据，是赌测试线程比线程池快。升到 .NET 11
    /// 之后这两条当场红了（<c>Collection: [1]</c>，连跑 10 次 10 红），而实现一个字都没动。
    /// 探针量到的是：<b>触发那一次调用本身要 ~9 ms</b>（首调 JIT ＋ 拼诊断行），而
    /// <c>Task.Yield</c> 的续体只要一次线程池跳（~0.7 ms，落在另一个线程上）⇒
    /// "释放跑完＋退出兑现"必然发生在 <c>Rejection</c> 返回<b>之前</b>（探针序号：续体 #4、
    /// 退出 #5、handler 返回 #6），所以这句断言对这个夹具**不可能**成立，不是"偶尔运气不好"。
    /// 闸关着时"退出不许兑现"是确定的，开闸之后才允许来——这句话到这里才第一次真的被判住。
    /// </para>
    /// <para>
    /// <b>顺手把"等的是释放而不是那个 2 秒定时器"也钉住。</b> 只判"最终退出了"的话，
    /// 一个改成"无论如何先睡满超时再退"的实现照样能过；开闸到退出的耗时必须在超时之内。
    /// </para>
    /// </remarks>
    [Fact]
    public async Task AwaitsTheReleaseHookBeforeExiting()
    {
        var proc = new FakeProcess();
        var order = new List<string>();
        var gate = new TaskCompletionSource();
        _ = FailLoud.Install(BinName, proc.Process, async () =>
        {
            await gate.Task;
            order.Add("released");
        });

        proc.Rejection(Thrown(new Exception("sibling entry rejected")));

        Assert.Contains($"{BinName}: {LoadLabel}: ", proc.Written[0]);
        // 闸还关着：释放没跑完，退出就不许兑现。这一句是"等"这件事的判据本身。
        Assert.Empty(proc.Exits);

        var opened = System.Diagnostics.Stopwatch.GetTimestamp();
        gate.SetResult();

        Assert.True(await WaitForAsync(() => proc.Exits.Count > 0), "exit never committed");
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(opened);

        Assert.Equal([1], proc.Exits);
        // 顺序：先释放、后退出。"先退出再跑释放"在这两句上各红一次。
        Assert.Equal(["released"], order);
        Assert.True(
            elapsed < TimeSpan.FromMilliseconds(FailLoud.ReleaseTimeoutMs - 200),
            $"exit followed the timeout, not the release ({elapsed.TotalMilliseconds:F0} ms)");
    }

    /// <summary>释放钩子自己失败时照样退出 1。</summary>
    [Fact]
    public async Task StillExitsWhenTheReleaseHookRejects()
    {
        var proc = new FakeProcess();
        _ = FailLoud.Install(BinName, proc.Process, () => Task.FromException(new Exception("terminal stop failed")));

        proc.Rejection(Thrown(new Exception("boom")));

        Assert.True(await WaitForAsync(() => proc.Exits.Count > 0), "exit never committed");
        Assert.Equal([1], proc.Exits);
        // 真原因只有一行；拆除自己那条不许盖上来。
        Assert.Single(proc.Written);
    }

    /// <summary>释放钩子永不 settle 时，等满 <see cref="FailLoud.ReleaseTimeoutMs"/> 就走。</summary>
    /// <remarks>
    /// <b>这条用例真的等 2 秒。</b> 上游用假时钟把 2000ms 拨过去；本仓没有内建的假时钟
    /// （引一个测试用的 time provider 只为了这一条不划算），于是老老实实等一次，
    /// 顺手把"常量就是 2000"这件事**用时间**而不是用常量本身钉住——
    /// 拿常量断言常量等于没断言。
    /// </remarks>
    [Fact]
    public async Task ExitsWithoutWaitingWhenAReleaseHookNeverSettles()
    {
        var proc = new FakeProcess();
        var never = new TaskCompletionSource();
        _ = FailLoud.Install(BinName, proc.Process, () => never.Task);

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        proc.Rejection(Thrown(new Exception("boom")));

        Assert.Empty(proc.Exits);
        Assert.True(await WaitForAsync(() => proc.Exits.Count > 0, 10_000), "exit never committed");
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);

        Assert.Equal([1], proc.Exits);
        Assert.True(
            elapsed >= TimeSpan.FromMilliseconds(1_800),
            $"exited after {elapsed.TotalMilliseconds:F0} ms, expected to wait about {FailLoud.ReleaseTimeoutMs} ms");
        Assert.True(
            elapsed < TimeSpan.FromMilliseconds(9_000),
            $"exited after {elapsed.TotalMilliseconds:F0} ms, the wait did not stop");
        GC.KeepAlive(never);
    }

    /// <summary>一次安装只报第一个失败；释放期间的后续失败不盖上来，处理函数也不摘。</summary>
    /// <remarks>
    /// <b>两个"不许"在这里合成一条：</b> 不许报第二个（真原因只有一个），不许摘处理函数
    /// （摘了之后第二个失败会变成"没人接"，进程在拆到一半时被杀——那正是这套机制要防的）。
    /// </remarks>
    [Fact]
    public async Task ReportsOnlyTheFirstFailureAndKeepsHandlingLaterOnesDuringTheRelease()
    {
        var proc = new FakeProcess();
        var released = false;
        _ = FailLoud.Install(BinName, proc.Process, async () =>
        {
            await Task.Yield();
            released = true;
        });

        proc.Rejection(Thrown(new Exception("first rejection")));
        proc.Rejection(Thrown(new Exception("second rejection")));
        proc.Exception(Thrown(new Exception("exception during teardown")));

        Assert.Equal(2, proc.HandlerCount);
        Assert.Single(proc.Written);
        Assert.Contains("first rejection", proc.Written[0]);

        Assert.True(await WaitForAsync(() => proc.Exits.Count > 0), "exit never committed");
        Assert.Equal([1], proc.Exits);
        Assert.True(released, "release hook never ran");
    }

    /// <summary>未捕获异常 ⇒ 另一个标签 ＋ 它的可枚举属性 ＋ 退出 1。</summary>
    /// <remarks>
    /// <b>属性这一段是这条用例的全部意义。</b> 上游注释写得很清楚：<c>node:fs</c> 的
    /// <c>code</c>/<c>syscall</c>/<c>path</c> 都在可枚举属性里，<c>stack</c> 那一行一个都没有，
    /// 而它们恰是崩溃报告最需要的东西。C# 里的载体是 <see cref="Exception.Data"/>。
    /// </remarks>
    [Fact]
    public void TurnsAnUncaughtExceptionIntoALabelledDiagnosticWithItsEnumerableProperties()
    {
        var proc = new FakeProcess();
        _ = FailLoud.Install(BinName, proc.Process);

        var error = Thrown(new Exception("ENOENT: no such file or directory, open '/tmp/dsh-subprocess-x/out.log'"));
        error.Data["errno"] = -2;
        error.Data["code"] = "ENOENT";
        error.Data["syscall"] = "open";
        error.Data["path"] = "/tmp/dsh-subprocess-x/out.log";

        proc.Exception(error);

        Assert.Single(proc.Written);
        Assert.Contains($"{BinName}: {UncaughtLabel}: ", proc.Written[0]);
        Assert.Contains(error.StackTrace!, proc.Written[0]);
        // 引号是判据的一部分：`util.inspect` 用单引号。
        Assert.Contains("syscall: 'open'", proc.Written[0]);
        Assert.Contains("path: '/tmp/dsh-subprocess-x/out.log'", proc.Written[0]);
        Assert.Contains("errno: -2", proc.Written[0]);
        Assert.Equal([1], proc.Exits);
    }

    /// <summary>原因链要跟着走。</summary>
    [Fact]
    public void IncludesTheCauseChainInTheDiagnostic()
    {
        var proc = new FakeProcess();
        _ = FailLoud.Install(BinName, proc.Process);

        proc.Exception(Thrown(new Exception("wrapper", new Exception("root cause"))));

        Assert.Contains("[cause]: Exception: root cause", proc.Written[0]);
        Assert.Equal([1], proc.Exits);
    }

    /// <summary>未捕获异常也一样先等释放。</summary>
    /// <remarks>用闸门而不是 <c>Task.Yield</c>：理由见 <see cref="AwaitsTheReleaseHookBeforeExiting"/>。</remarks>
    [Fact]
    public async Task AwaitsTheReleaseHookForAnUncaughtException()
    {
        var proc = new FakeProcess();
        var gate = new TaskCompletionSource();
        var released = false;
        _ = FailLoud.Install(BinName, proc.Process, async () =>
        {
            await gate.Task;
            released = true;
        });

        proc.Exception(Thrown(new Exception("listener threw")));

        Assert.Contains(UncaughtLabel, proc.Written[0]);
        Assert.Empty(proc.Exits);

        gate.SetResult();

        Assert.True(await WaitForAsync(() => proc.Exits.Count > 0), "exit never committed");
        Assert.True(released, "release hook never ran");
        Assert.Equal([1], proc.Exits);
    }

    /// <summary>描述不了的形状：写一行"不认识"的说明，但**照样退出 1**。</summary>
    /// <remarks>
    /// <b>这条判据守的是"丢掉诊断可以、丢掉退出不行"。</b> 上游的 <c>util.inspect</c> 什么都印得出来，
    /// 本仓只做三种形状；子集之外写一句显式承认（而不是一个"尽力而为"的近似打印），
    /// 然后走同一条退出路径。差别登记在 <c>C195</c>。
    /// </remarks>
    [Fact]
    public void AdmitsWhenItCannotDescribeTheValue()
    {
        var proc = new FakeProcess();
        _ = FailLoud.Install(BinName, proc.Process);

        proc.Exception(new Uri("https://example.com/not-a-fail-loud-shape"));

        Assert.Single(proc.Written);
        Assert.Contains("undiagnosable value of type System.Uri", proc.Written[0]);
        Assert.Equal([1], proc.Exits);
    }

    /// <summary>诊断里那几种标量的写法（引号、真假、空值、整数）。</summary>
    /// <param name="value">值。</param>
    /// <param name="expected">期望文本。</param>
    /// <remarks>
    /// <b>单引号这一条只能这样钉。</b> 上游靠 <c>toContain("syscall: 'open'")</c> 间接钉住它，
    /// 而"字符串一律双引号"的实现同样能过那条（<c>path</c> 那条会红，但如果只写一条就不会）。
    /// 这里把四种形状各写一行，红的时候一眼看得出是哪一种。
    /// </remarks>
    [Theory]
    [InlineData("plain failure", "'plain failure'")]
    [InlineData("", "''")]
    [InlineData(true, "true")]
    [InlineData(null, "null")]
    public void RendersTheScalarShapesTheDiagnosticNeeds(object? value, string expected)
    {
        Assert.Equal(expected, FailLoudDiagnostic.Describe(value));
    }

    // ── 夹具 ────────────────────────────────────────────────────────────────

    /// <summary>抛一次再抓住：这样才拿得到 <see cref="Exception.StackTrace"/>。</summary>
    /// <param name="error">要抛的异常。</param>
    /// <returns>同一个异常实例，带着栈。</returns>
    private static Exception Thrown(Exception error)
    {
        try
        {
            throw error;
        }
        catch (Exception caught)
        {
            return caught;
        }
    }

    /// <summary>等到条件成立；超时返回 <see langword="false"/>（**不抛**，好让断言写原因）。</summary>
    /// <param name="condition">条件。</param>
    /// <param name="timeoutMs">最多等多久。</param>
    /// <returns>等到了。</returns>
    private static async Task<bool> WaitForAsync(Func<bool> condition, int timeoutMs = 5_000)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromMilliseconds(timeoutMs))
        {
            if (condition()) return true;
            await Task.Delay(5);
        }

        return condition();
    }

    /// <summary>假扮的进程面：记下写了什么、退了几次、挂着几个处理函数。</summary>
    private sealed class FakeProcess
    {
        private readonly Dictionary<FailLoudEvent, Action<object?>> _registered = [];

        /// <summary>写到 stderr 的每一段。</summary>
        public List<string> Written { get; } = [];

        /// <summary>每一次 <c>exit</c> 的码。</summary>
        public List<int> Exits { get; } = [];

        /// <summary>现在挂着几个处理函数。</summary>
        public int HandlerCount => _registered.Count;

        /// <summary>"未处理的拒绝"那个处理函数。</summary>
        public Action<object?> Rejection => _registered[FailLoudEvent.UnhandledRejection];

        /// <summary>"未捕获的异常"那个处理函数。</summary>
        public Action<object?> Exception => _registered[FailLoudEvent.UncaughtException];

        /// <summary>交给产品的那份进程面。</summary>
        /// <remarks>
        /// <b><c>Off</c> 按委托相等判</b>（与产品那一侧同）：C# 里把本地函数转成委托每次都
        /// 是新实例，按引用判会让"摘掉"静默不生效——第一版就是这么红的。
        /// </remarks>
        public FailLoudProcess Process => new()
        {
            On = (@event, handler) => _registered[@event] = handler,
            Off = (@event, handler) =>
            {
                if (_registered.TryGetValue(@event, out var current) && Equals(current, handler))
                    _registered.Remove(@event);
            },
            WriteStderr = Written.Add,
            Exit = Exits.Add,
        };
    }
}
