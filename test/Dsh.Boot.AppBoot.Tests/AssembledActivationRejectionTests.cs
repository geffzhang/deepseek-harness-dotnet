namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Boot.AppBoot;

/// <summary>
/// 启动审计期间的拒绝豁免（上游 <c>assembledActivationRejections</c>，<c>C196</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>裁决者是上游 <c>app-boot.spec.ts:431</c> 那条 <c>it</c>：</b>
/// <c>does not report an activation rejection shared by entries in the boot audit</c>。
/// 它要的是**双向**后果——审计期间的拒绝不报、审计之后同一个拒绝要报。
/// 只判前者的话，"把整个 <c>onRejection</c> 废掉"也全绿。
/// </para>
/// <para>
/// <b>「窗口内」不靠时间让步猜。</b> 上游连着 <c>await Promise.resolve()</c> 两次是为了
/// 让 fire-and-forget 的审计跑到 retain；本仓把第一次拒绝挂在窗口内**已经存在**的
/// <c>warn</c> 回调上（§317「改钉等价后果」）——等价、确定、没有竞态。
/// 窗口外那一半在 <c>await audit</c> 之后，与上游逐字对齐。
/// </para>
/// <para>
/// <b>⚠️ 旧注释说「本仓一件都没有」是 §164 时点的快照。</b>
/// <see cref="StartupAudit"/> 早已落地（<c>StartupAuditTests</c> 20 次执行）、
/// <see cref="FailLoud"/> 也早就在生产路径上；缺的只是那张影子表。
/// 生产者现在是 <see cref="StartupAudit.AuditAsync"/> 的真实失败原因，
/// 不是 <c>C196.decision</c> 拒绝写的「总是空表的接缝」。
/// </para>
/// </remarks>
[Collection("FailLoudAndStartupAudit")]
public sealed class AssembledActivationRejectionTests
{
    private const string BinName = "dsh";

    private static FakeAuditEntry Failed(string id, Exception error) =>
        new() { Id = id, Module = "./plugin.mjs", State = 3, Failure = error };

    /// <summary>上游 <c>:431</c> 一比一：两条 entry 共用同一个原因，窗口内跳过、窗口外致命。</summary>
    [Fact]
    public async Task DoesNotReportAnActivationRejectionSharedByEntriesInTheBootAudit()
    {
        var error = new InvalidOperationException("assembled activation failure");
        var proc = new FakeProcess();
        _ = FailLoud.Install(BinName, proc.Process);

        var warns = new List<string>();
        var duringWritten = -1;
        var duringExits = -1;
        var source = new FakeAuditSource(Failed("broken-a", error), Failed("broken-b", error));

        var audit = StartupAudit.AuditAsync(source, BinName, line =>
        {
            warns.Add(line);
            proc.Rejection(error);
            duringWritten = proc.Written.Count;
            duringExits = proc.Exits.Count;
        });

        await audit;

        // 窗口内：一行都没写、一次都没退出（不是"写了又被谁擦掉"）。
        Assert.Equal(0, duringWritten);
        Assert.Equal(0, duringExits);
        Assert.Contains("assembled activation failure", Assert.Single(warns), StringComparison.Ordinal);

        // 窗口外：同一个原因必须致命，且只报一行。
        proc.Rejection(error);
        Assert.Equal([1], proc.Exits);
        Assert.Single(proc.Written);
        Assert.Contains("fatal load failure", proc.Written[0], StringComparison.Ordinal);
    }

    /// <summary>两段审计窗口重叠时，先结束的那段不许把另一段的豁免一起抹掉（引用计数）。</summary>
    /// <remarks>
    /// <b>同步占线程是有意的。</b> <c>warn</c> 是同步回调，两个窗口各用一个 TCS 闸门卡住自己的
    /// 收尾，才造得出"两个 lease 同时活着"；换成异步等待就退化成"看起来重叠"。
    /// 主流程用 <c>WaitAsync(5s)</c> 有界等，挂住就是红、不会把整份测试拖死。
    /// </remarks>
    [Fact]
    public async Task AnOverlappingAuditWindowKeepsTheSharedReasonSuppressed()
    {
        var error = new InvalidOperationException("shared across audits");
        var proc = new FakeProcess();
        _ = FailLoud.Install(BinName, proc.Process);

        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // ⚠️ `AuditAsync` 会**同步**跑到 `warn`（失败任务是已完成的），于是在测试线程上
        // 直接调用它会被闸门卡住、第二个窗口永远起不来。两个窗口各放一个线程池任务，
        // 闸门占的是那两个线程，主流程才等得到 `firstEntered`/`secondEntered`。
        var first = Task.Run(() => StartupAudit.AuditAsync(
            new FakeAuditSource(Failed("a", error)), BinName, _ =>
            {
                firstEntered.TrySetResult();
                releaseFirst.Task.GetAwaiter().GetResult();
            }));
        var second = Task.Run(() => StartupAudit.AuditAsync(
            new FakeAuditSource(Failed("b", error)), BinName, _ =>
            {
                secondEntered.TrySetResult();
                releaseSecond.Task.GetAwaiter().GetResult();
            }));

        await Task.WhenAll(firstEntered.Task, secondEntered.Task)
            .WaitAsync(TimeSpan.FromSeconds(5));

        releaseFirst.TrySetResult();
        await first;

        // 第一段窗口已经释放，共享原因的计数应当是 1，不是 0。
        proc.Rejection(error);
        Assert.Empty(proc.Written);
        Assert.Empty(proc.Exits);

        releaseSecond.TrySetResult();
        await second;

        proc.Rejection(error);
        Assert.Equal([1], proc.Exits);
        Assert.Single(proc.Written);
    }

    /// <summary>正对照：窗口内一个**没登记**的拒绝仍然致命（挡"跳过分支恒真"）。</summary>
    [Fact]
    public async Task AnUnregisteredRejectionStillFailsLoudInsideTheAuditWindow()
    {
        var folded = new InvalidOperationException("already in the audit");
        var other = new InvalidOperationException("a different rejection");
        var proc = new FakeProcess();
        _ = FailLoud.Install(BinName, proc.Process);

        var duringWritten = -1;
        var audit = StartupAudit.AuditAsync(
            new FakeAuditSource(Failed("broken", folded)), BinName, _ =>
            {
                proc.Rejection(other);
                duringWritten = proc.Written.Count;
            });

        await audit;

        Assert.Equal(1, duringWritten);
        Assert.Equal([1], proc.Exits);
        Assert.Contains("a different rejection", Assert.Single(proc.Written), StringComparison.Ordinal);
    }

    /// <summary>正对照：<c>uncaughtException</c> 那一支不看影子表（挡"两条路都跳过"）。</summary>
    [Fact]
    public async Task UncaughtExceptionsNeverConsultTheShadowTable()
    {
        var folded = new InvalidOperationException("already in the audit");
        var proc = new FakeProcess();
        _ = FailLoud.Install(BinName, proc.Process);

        var duringWritten = -1;
        var audit = StartupAudit.AuditAsync(
            new FakeAuditSource(Failed("broken", folded)), BinName, _ =>
            {
                proc.Exception(folded);
                duringWritten = proc.Written.Count;
            });

        await audit;

        Assert.Equal(1, duringWritten);
        Assert.Equal([1], proc.Exits);
        Assert.Contains("fatal uncaught exception", Assert.Single(proc.Written), StringComparison.Ordinal);
    }

    /// <summary>只实现 <c>FailLoud</c> 要的那四个动作；退出只记数，不真退出。</summary>
    private sealed class FakeProcess
    {
        private readonly Dictionary<FailLoudEvent, Action<object?>> _handlers = [];

        public List<string> Written { get; } = [];

        public List<int> Exits { get; } = [];

        public Action<object?> Rejection => _handlers[FailLoudEvent.UnhandledRejection];

        public Action<object?> Exception => _handlers[FailLoudEvent.UncaughtException];

        public FailLoudProcess Process => new()
        {
            On = (@event, handler) => _handlers[@event] = handler,
            Off = (@event, _) => _handlers.Remove(@event),
            WriteStderr = text => Written.Add(text),
            Exit = code => Exits.Add(code),
        };
    }
}
