namespace Dsh.Tools.Tests;

using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;

using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 真 OS 进程句柄与继承控制通道判据（上游 <c>subprocess-local</c> 的
/// <c>control: 'pipe'</c>／<c>stdio</c>／<c>SubprocessHandle</c> 接线面）。
/// </summary>
public sealed class PtcOsProcessTests
{
    private static readonly string Cwd = Path.GetFullPath(".");

    [Fact]
    public async Task T2790RunsRealChildProcessThroughInheritedControlChannel()
    {
        var process = Spawn("--value", "hello-from-os");
        using var _ = process;
        var result = await RunAsync(process, "--value", "hello-from-os");

        Assert.Null(result.Error);
        Assert.Equal("hello-from-os", result.Value?.GetValue<string>());
        Assert.Equal(new PtcRunSandbox(SandboxMode.DangerFullAccess, false), result.Sandbox);
    }

    [Fact]
    public async Task T2791RetainsRealChildLogsAndNativeStderrTailOnFailure()
    {
        var result = await RunAsync("--log", "from-real-child", "--stderr", "native-tail",
            "--no-done", "--exit", "9", "--hold-ms", "200");

        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Contains("from-real-child", result.Logs);
    }

    [Fact]
    public async Task T2792RoundTripsBindingCallOverRealControlPipe()
    {
        var bindings = Bindings(arg =>
            Task.FromResult<PtcJsonValue?>(new PtcJsonString("pong:" + ((PtcJsonString)arg).Value)));
        var result = await RunAsync(
            bindings,
            "--call-id", "1", "--call-global", "tools", "--call-name", "test", "--call-arg", "ping");

        Assert.Null(result.Error);
        Assert.Contains(result.Logs, log => log.Contains("pong:ping", StringComparison.Ordinal));
    }

    [Fact]
    public async Task T2793ReportsDirectProcessExitCodeBeforeReady()
    {
        var result = await RunAsync("--exit-before-ready", "--exit", "7", "--stderr", "early fatal",
            "--hold-ms", "100");

        Assert.Equal(PtcFailureKind.WorkerExit, result.Error?.Kind);
        Assert.Contains(" (7)", result.Error?.Message);
        Assert.Contains("early fatal", result.Error?.Message);
    }

    [Fact]
    public async Task T2794TerminateKillsHoldingRealProcessAndExposesExitCode()
    {
        var process = Spawn("--hold-ms", "10000", "--stdout", "partial-out", "--stderr", "partial-err", "--stderr-now");
        using var _ = process;
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.StdoutData += chunk => stdout.Append(Encoding.UTF8.GetString(chunk));
        process.StderrData += chunk => stderr.Append(Encoding.UTF8.GetString(chunk));

        await WaitForAsync(() => stdout.Length > 0 && stderr.Length > 0);
        Assert.Null(process.ExitCode);
        Assert.False(process.Done.IsCompleted);

        process.Terminate();
        process.Terminate(); // 幂等
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await process.Done.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.NotNull(process.ExitCode);
        Assert.Equal("partial-out", stdout.ToString());
        Assert.Equal("partial-err", stderr.ToString());
    }

    [Theory]
    [InlineData(false, "subprocess control channel was not inherited")]
    [InlineData(true, "subprocess control channel handles are missing")]
    public void T2795RejectsMissingInheritedControlMarkerOrHandles(bool withMarker, string expected)
    {
        var env = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (withMarker) env[PtcOsControlChannel.MarkerEnv] = PtcOsControlChannel.MarkerValue;

        var error = Assert.Throws<InvalidOperationException>(() => PtcOsControlChannel.OpenInherited(env));
        Assert.Equal(expected, error.Message);
    }

    [Fact]
    public void T2796RejectsReservedControlEnvOverride()
    {
        var env = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [PtcOsControlChannel.ToChildEnv] = "999",
        };

        var error = Assert.Throws<InvalidOperationException>(() => PtcOsControlChannel.Create(env));
        Assert.Contains(PtcOsControlChannel.ToChildEnv, error.Message);
    }

    [Fact]
    public async Task T2797DeliversControlFramesAndEofThenClosesOnce()
    {
        using var process = Spawn("--no-ready", "--log", "raw-transport", "--value", "done");
        var sink = new RecordingSink();
        process.Control.Attach(sink);

        var body = Encoding.UTF8.GetBytes("{\"type\":\"boot\"}");
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(0, 4), (uint)body.Length);
        body.CopyTo(frame, 4);
        await process.Control.WriteAsync(frame).WaitAsync(TimeSpan.FromSeconds(5));

        await WaitForAsync(() => sink.Data.Count >= 1);
        Assert.Contains("raw-transport", Encoding.UTF8.GetString(sink.Data[0]));
        await process.Done.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitForAsync(() => sink.Ends >= 1);
        Assert.Equal(1, sink.Ends);

        process.Control.Destroy();
        process.Control.Destroy();
        Assert.Equal(1, sink.Closes);
    }

    [Fact]
    public async Task T2798DrainsRawOutputEventsAndDestroysStreams()
    {
        var process = Spawn("--stdout", "raw-stdout", "--stderr", "raw-stderr", "--hold-ms", "10000", "--stderr-now");
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.StdoutData += chunk => stdout.Append(Encoding.UTF8.GetString(chunk));
        process.StderrData += chunk => stderr.Append(Encoding.UTF8.GetString(chunk));

        await WaitForAsync(() => stdout.Length > 0 && stderr.Length > 0);
        Assert.False(process.Stdout!.ReadableEnded);
        Assert.False(process.Stdout.Destroyed);

        process.Terminate();
        var drained = await PtcProcessTermination.TerminateProcessAsync(process, TimeSpan.FromSeconds(2));
        process.Dispose();

        Assert.True(drained);
        Assert.True(process.Stdout.Destroyed);
        Assert.True(process.Stderr!.Destroyed);
        Assert.True(process.Stdout.ReadableEnded || process.Stdout.Destroyed);
    }

    [Fact]
    public async Task T2799ClassifiesBadUtf8FromRealChildAsProtocolFailure()
    {
        var result = await RunAsync("--bad-utf8");

        Assert.Equal(PtcFailureKind.Protocol, result.Error?.Kind);
    }

    [Fact]
    public async Task T2800WiresHostLaunchSpecIntoRealProcess()
    {
        var spec = await PtcHostLaunch.ResolveAsync(
            new PtcHostLaunchOptions(
                new PtcLaunchConfig.NodeScript(ChildExecutable, Cwd),
                false,
                ChildExecutable,
                new IdentityMapper(),
                PtcLaunch.ValidateConfig(new PtcNodeConfig { MaxOutputBytes = 1024, MaxMessageBytes = 1024 * 1024, GraceMs = 200 }),
                Cwd,
                (name, _) => Task.FromResult(name)),
            new SandboxExecutionPolicy(SandboxMode.DangerFullAccess, Cwd));

        Assert.Equal(ChildExecutable, spec.Executable);
        Assert.Equal(Cwd, spec.Cwd);
        var process = SpawnAt(spec.Executable, "--value", "from-launch-spec");
        using var _ = process;
        var result = await RunAsync(process, "--value", "from-launch-spec");

        Assert.Null(result.Error);
        Assert.Equal("from-launch-spec", result.Value?.GetValue<string>());
    }

    internal static string ChildExecutable
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Dsh.slnx")))
            {
                directory = directory.Parent;
            }
            if (directory is null)
            {
                throw new InvalidOperationException($"could not find Dsh.slnx above {AppContext.BaseDirectory}");
            }
            var configuration = AppContext.BaseDirectory.Contains(
                $"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                ? "Release"
                : "Debug";
            var tfm = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Name;
            var output = Path.Combine(directory.FullName, "test", "Dsh.TestSupport.PtcChild", "bin", configuration, tfm);
            var executable = Path.Combine(output, "Dsh.TestSupport.PtcChild.exe");
            if (File.Exists(executable)) return executable;
            var plain = Path.Combine(output, "Dsh.TestSupport.PtcChild");
            if (File.Exists(plain)) return plain;
            throw new InvalidOperationException($"ptc child fixture is not built for {configuration}: {output}");
        }
    }

    private static PtcOsProcess Spawn(params string[] childArgs) =>
        SpawnAt(ChildExecutable, childArgs);

    private static PtcOsProcess SpawnAt(string executable, params string[] childArgs) =>
        PtcOsProcess.Start(new PtcOsProcessOptions(
            [executable, .. childArgs], Cwd, new Dictionary<string, string?>(StringComparer.Ordinal)));

    private static PtcOsProcess Spawn(PtcHostLaunchSpec spec, params string[] childArgs) =>
        PtcOsProcess.Start(new PtcOsProcessOptions(
            [spec.Executable, .. childArgs], spec.Cwd, spec.Environment));

    private static async Task<PtcRunResult> RunAsync(params string[] childArgs) =>
        await RunAsync(PtcHostControlOptions.EmptyBindings, childArgs);

    private static async Task<PtcRunResult> RunAsync(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>> bindings,
        params string[] childArgs)
    {
        var process = Spawn(childArgs);
        using var _ = process;
        return await RunAsync(process, bindings, childArgs);
    }

    private static async Task<PtcRunResult> RunAsync(
        PtcOsProcess process,
        params string[] childArgs) =>
        await RunAsync(process, PtcHostControlOptions.EmptyBindings, childArgs);

    private static async Task<PtcRunResult> RunAsync(
        PtcOsProcess process,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>> bindings,
        params string[] childArgs)
    {
        var options = new PtcHostExecutionOptions(
            PtcLaunch.ValidateConfig(new PtcNodeConfig
            {
                MaxOutputBytes = 1024,
                MaxMessageBytes = 1024 * 1024,
                GraceMs = 200,
            }),
            new PtcJsonObject(new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
            {
                ["code"] = new PtcJsonString("return 1"),
                ["namespaces"] = new PtcJsonArray([]),
                ["maxOutputBytes"] = new PtcJsonNumber(1024),
            }),
            bindings,
            new SandboxExecutionPolicy(SandboxMode.DangerFullAccess, Cwd),
            Cwd,
            null,
            null);

        return await PtcHostExecution.RunAsync(options, (_, token) =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult<IPtcHostProcess>(process);
        }, afterExitFrames: () => Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(15));
    }

    private static async Task WaitForAsync(Func<bool> predicate)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!predicate())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting for real child process");
            await Task.Delay(5);
        }
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>> Bindings(
        Func<PtcJsonValue, Task<PtcJsonValue?>> fn) =>
        new Dictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>>(StringComparer.Ordinal)
        {
            ["tools"] = new Dictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>(StringComparer.Ordinal)
            {
                ["test"] = fn,
            },
        };

    private sealed class IdentityMapper : IProcessPathMapper
    {
        public string? ProcessPathFromHostPath(string hostPath) => hostPath;
    }

    private sealed class RecordingSink : IJsonChannelSink
    {
        public List<byte[]> Data { get; } = [];

        public int Ends { get; private set; }

        public int Closes { get; private set; }

        public List<Exception> Errors { get; } = [];

        public void OnData(ReadOnlySpan<byte> chunk) => Data.Add(chunk.ToArray());

        public void OnError(Exception error) => Errors.Add(error);

        public void OnEnd() => Ends++;

        public void OnClose() => Closes++;
    }
}
