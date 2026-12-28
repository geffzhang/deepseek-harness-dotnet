namespace Dsh.Tools.Tests;

using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

using Dsh.Cordis;
using Dsh.Cosmokit;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// §1153 C313 真 Node provider 上的控制帧协议与部署边界判据（上游
/// <c>persistent-host.spec.ts:458</c>／<c>:464</c>／<c>:412</c>）：损坏帧在求值器之前拒绝、
/// 空闲非请自来的控制帧触发协议失败并等待保留进程退出、非法已解析输入与部署配置当场拒绝。
/// </summary>
public sealed class PtcRealNodeProtocolTests
{
    private static readonly string Cwd = Path.GetFullPath(".");

    [Fact]
    public async Task T2899RealNodeRejectsCorruptFramedTrafficBeforeEvaluator()
    {
        var processes = new FakeProcesses();
        TransportFaultProbe? probe = null;
        var runtime = RealRuntime(processes, options =>
        {
            probe = new TransportFaultProbe(PtcOsProcess.Start(options))
            {
                CorruptFrame = [0, 0, 0, 1, 255],
            };
            return probe;
        });
        await using var _ = runtime;
        var owner = new object();

        var result = await runtime.RunAsync(runtime.Resolve(Request("1", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(PtcFailureKind.Protocol, result.Error?.Kind);
        Assert.Empty(result.Logs);
        Assert.NotNull(probe);
        await probe.Done.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(probe.ExitCode);
    }

    [Theory]
    [InlineData("log")]
    [InlineData("ready")]
    public async Task T2900UnsolicitedIdleTrafficFailsProtocolAndAwaitsRetainedExit(string frameKind)
    {
        var processes = new FakeProcesses();
        TransportFaultProbe? probe = null;
        var runtime = RealRuntime(processes, options =>
        {
            probe = new TransportFaultProbe(PtcOsProcess.Start(options));
            return probe;
        });
        await using var _ = runtime;
        var owner = new object();

        var first = await runtime.RunAsync(runtime.Resolve(Request("globalThis.seeded = 7; process.pid", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(first.Error);
        var pid = first.Value!.GetValue<int>();
        Assert.True(HasProcess(pid));

        var payload = frameKind == "log"
            ? """{"type":"log","text":"late"}"""
            : """{"type":"ready"}""";
        Assert.NotNull(probe);
        probe.EmitRaw(Frame(payload));

        // 上游 :464：非请自来的空闲帧触发协议失败并终止保留进程，等待退出结算；
        // 迟到的 log 文本不得并进已结算的首次求值日志。
        await probe.Done.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(WaitUntilGone(pid, TimeSpan.FromSeconds(5)));
        Assert.NotNull(probe.ExitCode);
        Assert.DoesNotContain("late", first.Logs);
    }

    [Fact]
    public async Task T2901RejectsInvalidResolvedInputsAndDeploymentBounds()
    {
        var runtime = RealRuntime(new FakeProcesses(), static options => PtcOsProcess.Start(options));
        await using var _ = runtime;
        Assert.Contains("Variables, functions, and imported modules remain in memory", runtime.ExecutionInstructions);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await runtime.RunAsync(new PtcRunSpec(Request("1"), ".", null)));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await runtime.RunAsync(new PtcRunSpec(Request("1"), Cwd, double.PositiveInfinity)));

        Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig { TimeoutMs = 0 }));
        Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig { MaxMessageBytes = 0x1_0000_0000 }));
        Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig { MaxOutputBytes = 3 }));
        Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig { GraceMs = 2_147_483_648 }));
        Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig
        {
            Launch = new PtcLaunchConfig.NodeScript(string.Empty),
        }));
        Assert.Throws<ArgumentException>(() => PtcLaunch.ValidateConfig(new PtcNodeConfig
        {
            Launch = new PtcLaunchConfig.NodeScript(PtcRealNodeProvider.ResolveNodeExecutable(), "relative/bootstrap.js"),
        }));
    }

    private static PtcPersistentRuntime RealRuntime(
        IPtcPolicyProcesses processes,
        Func<PtcOsProcessOptions, IPtcHostProcess> spawn) =>
        PtcPersistentRuntime.CreateHosted(
            new Context(),
            PtcRealNodeProvider.CreateHostRuntime(),
            processes,
            Cwd,
            new PtcNodeConfig
            {
                ExecutionMode = PtcExecutionMode.PersistentInMemory,
                MaxOutputBytes = 64 * 1024,
                MaxMessageBytes = 1024 * 1024,
                MaxPendingCalls = 8,
                GraceMs = 500,
                TimeoutMs = 15_000,
                MaxTimeoutMs = 60_000,
            },
            Dsh.Session.SandboxMode.DangerFullAccess,
            spawn: spawn);

    private static PtcRunRequest Request(
        string program,
        object? owner = null,
        Optional<double?> timeout = default) =>
        new(program, [], owner, null, timeout,
            new SandboxExecutionPolicy(Dsh.Session.SandboxMode.DangerFullAccess, Cwd));

    private static byte[] Frame(string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(0, 4), checked((uint)body.Length));
        body.CopyTo(frame, 4);
        return frame;
    }

    private static bool HasProcess(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool WaitUntilGone(int pid, TimeSpan budget)
    {
        var deadline = DateTime.UtcNow + budget;
        while (DateTime.UtcNow < deadline)
        {
            if (!HasProcess(pid)) return true;
            Thread.Sleep(50);
        }

        return !HasProcess(pid);
    }

    /// <summary>在真 Node 命名管道控制通道上按测试要求注入损坏字节或空闲期非请自来的帧。</summary>
    private sealed class TransportFaultProbe(IPtcHostProcess inner) : IPtcHostProcess, IJsonChannelTransport
    {
        private IJsonChannelSink? _sink;

        public byte[]? CorruptFrame { get; init; }

        public IJsonChannelTransport Control => this;

        public IManagedRawOutputStream? Stdout => inner.Stdout;

        public IManagedRawOutputStream? Stderr => inner.Stderr;

        public event Action<byte[]>? StdoutData
        {
            add => inner.StdoutData += value;
            remove => inner.StdoutData -= value;
        }

        public event Action<byte[]>? StderrData
        {
            add => inner.StderrData += value;
            remove => inner.StderrData -= value;
        }

        public Task Done => inner.Done;

        public int? ExitCode => inner.ExitCode;

        public void Attach(IJsonChannelSink sink)
        {
            _sink = sink;
            inner.Control!.Attach(sink);
            if (CorruptFrame is { } corrupt)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(120).ConfigureAwait(false);
                    sink.OnData(corrupt);
                });
            }
        }

        public void Detach()
        {
            _sink = null;
            inner.Control!.Detach();
        }

        public void EmitRaw(byte[] frame) => _sink?.OnData(frame);

        public Task WriteAsync(ReadOnlyMemory<byte> frame) => inner.Control!.WriteAsync(frame);

        public void Destroy() => inner.Control!.Destroy();

        public void Terminate() => inner.Terminate();

        public Task WaitForExitAsync() => inner.WaitForExitAsync();
    }

    private sealed class FakeProcesses : IPtcPolicyProcesses
    {
        public Action Register(SandboxExecutionPolicy policy, Func<Task> release) => () => { };

        public Task WaitAsync(SessionId? sessionId) => Task.CompletedTask;
    }
}
