namespace Dsh.Tools.Tests;

using Dsh.Cordis;
using Dsh.Sandbox;
using Dsh.Session;
using Dsh.Tools;
using Xunit;

/// <summary>
/// <c>packages/shell/shell/tests/service.spec.ts</c> 的 <c>ShellExecutor</c> 接缝（3 条）。
/// </summary>
/// <remarks>
/// 这三条钉的是**抽象接缝本身**：具体子类注册成 <c>ctx.shell</c> 并服务抽象 API、
/// 基类不假装有沙箱模式、一个上下文只能有一个实现。它们不需要真起进程——
/// 上游的 <c>StubExecutor</c> 就是「这个接缝欠实现者什么」的最小示范。
/// </remarks>
public sealed class ShellExecutorTests
{
    /// <summary>一比一 <c>:58</c>：具体子类注册成 <c>ctx.shell</c> 并服务抽象 API。</summary>
    [Fact]
    public async Task AConcreteSubclassRegistersAndServesTheAbstractApi()
    {
        var ctx = new Context();
        var executor = new StubExecutor(ctx);

        var spec = executor.Resolve(new ShellExecRequest("echo hi"));

        // resolve 把省略的字段填成本实现的默认值。
        Assert.Equal("echo hi", spec.Command);
        Assert.Equal("/stub", spec.Workdir);
        Assert.Equal(1000, spec.TimeoutMs);
        Assert.Equal(ShellExpiryPolicy.Kill, spec.OnExpiry);
        Assert.Null(spec.SandboxPolicy);

        // 一次执行、两个视图：前台结果投影……
        var execution = await executor.ExecuteAsync(spec);
        var result = await execution.ResultAsync();
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("ok", result.Stdout.Text);

        // ……以及活的句柄本身。
        var process = await executor.ExecuteAsync(spec with { OnExpiry = ShellExpiryPolicy.None });
        Assert.Equal(ShellProcessStatus.Running, process.Status);
        Assert.Equal(new ShellProcessRead(string.Empty, false), process.ReadOutput());
        Assert.True(process.Kill());
        Assert.False(process.Kill()); // 已结算 → no-op
        await process.Done;

        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>一比一 <c>:86</c>：这个 task-free 的基类接缝不报任何默认沙箱模式。</summary>
    [Fact]
    public async Task ReportsNoDefaultSandboxModeFromTheBaseSeam()
    {
        var ctx = new Context();
        var executor = new StubExecutor(ctx);

        Assert.Null(executor.SandboxMode);

        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>一比一 <c>:92</c>：装载第二个实现抛错（一个上下文一个 shell 服务）。</summary>
    [Fact]
    public async Task LoadingASecondImplementationThrows()
    {
        var ctx = new Context();
        _ = new StubExecutor(ctx);

        // 上游是 cordis 的「service "shell" has been registered」；
        // 本仓 Provide 对同名重复注册同样抛。
        var duplicate = Assert.Throws<InvalidOperationException>(
            () => ctx.Provide(ShellExecutor.ServiceName, new SecondExecutor()));
        Assert.Contains("shell", duplicate.Message, StringComparison.Ordinal);

        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>
    /// 最小具体执行器：预设的前台结果 ＋ 手搓的进程句柄。
    /// </summary>
    /// <remarks>
    /// 接缝是 **task-free** 的（<c>execute</c> 返回活句柄；作业语义在 <c>ctx.jobs</c>），
    /// 所以这个桩就是「一个实现欠抽象类的全部」。
    /// </remarks>
    private sealed class StubExecutor : ShellExecutor
    {
        public StubExecutor(Context ctx)
        {
            ctx.Provide(ServiceName, this);
        }

        public override ShellExecSpec Resolve(ShellExecRequest request)
            => new(
                request.Command,
                request.Workdir ?? "/stub",
                request.TimeoutMs ?? 1000,
                request.OnExpiry ?? ShellExpiryPolicy.Kill,
                request.Signal,
                request.SandboxPolicy);

        public override Task<IShellExecution> ExecuteAsync(ShellExecSpec spec)
            => Task.FromResult<IShellExecution>(new StubExecution(spec));
    }

    private sealed class SecondExecutor : ShellExecutor
    {
        public override ShellExecSpec Resolve(ShellExecRequest request)
            => throw new NotSupportedException();

        public override Task<IShellExecution> ExecuteAsync(ShellExecSpec spec)
            => throw new NotSupportedException();
    }

    private sealed class StubExecution : IShellExecution
    {
        private readonly ShellExecSpec _spec;
        private ShellProcessStatus _status = ShellProcessStatus.Running;

        public StubExecution(ShellExecSpec spec) => _spec = spec;

        public ShellProcessStatus Status => _status;

        public int? ExitCode => _status == ShellProcessStatus.Completed ? 0 : null;

        public string? Signal => null;

        public Task Done => Task.CompletedTask;

        public ShellProcessRead ReadOutput() => new(string.Empty, false);

        public bool Kill()
        {
            if (_status != ShellProcessStatus.Running)
            {
                return false;
            }

            _status = ShellProcessStatus.Killed;
            return true;
        }

        public Task<ShellRunResult> ResultAsync()
            => Task.FromResult(new ShellRunResult(
                ExitCode: 0,
                Signal: null,
                TimedOut: false,
                Aborted: false,
                TimeoutMs: _spec.TimeoutMs,
                Stdout: new CollectedOutput("ok", false),
                Stderr: new CollectedOutput(string.Empty, false)));
    }
}
