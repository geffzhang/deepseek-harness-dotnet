namespace Dsh.Tools.Tests;

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// §1161 C313 真实 Node 单次进程判据：以真 <c>node</c> 启动上游已构建的
/// <c>process.js</c>（每次调用全新进程），验证可擦除 TypeScript、目录与环境、
/// 绑定值与类型化拒绝、原生 stdout/stderr、程序失败、无序输出拒绝与输出上限。
/// </summary>
public sealed class PtcRealNodeProgramTests
{
    private static readonly string Cwd = Path.GetFullPath(".");

    [Fact]
    public async Task T2924RealNodeProgramRunsErasableTypeScriptInResolvedDirectoryWithEmptyEnvironment()
    {
        var root = Path.Combine(Path.GetTempPath(), "dsh-ptc-program-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var runtime = Runtime(root: root);
            var result = await RunAsync(runtime, root,
                "const n: number = 6; console.log(\"ready\"); return { n: n * 7, cwd: process.cwd(), env: { ...process.env } };")
                .WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Null(result.Error);
            Assert.Equal(["ready"], result.Logs);
            Assert.Equal(Dsh.Session.SandboxMode.DangerFullAccess, result.Sandbox?.Mode);
            Assert.False(result.Sandbox?.Denied ?? true);
            var value = Assert.IsType<JsonObject>(result.Value);
            Assert.Equal(42, value["n"]!.GetValue<int>());
            Assert.True(
                string.Equals(Path.GetFullPath(value["cwd"]!.GetValue<string>()), root, StringComparison.OrdinalIgnoreCase),
                $"expected cwd {root}, got {value["cwd"]}");
            Assert.Empty(Assert.IsType<JsonObject>(value["env"]));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task T2925RealNodeProgramReturnsBindingValuesAndPreservesTypedRejection()
    {
        var bindings = new[]
        {
            new PtcBindingNamespace(
                "tools",
                new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
                {
                    ["echo"] = args => Task.FromResult<JsonNode?>(args?.DeepClone()),
                    ["fail"] = _ => Task.FromException<JsonNode?>(new InvalidOperationException("denied")),
                },
                new PtcBindingErrorClass("ToolCallError", "toolName")),
        };
        await using var runtime = Runtime();
        var result = await RunAsync(runtime, Cwd,
            "const value = await tools.echo({ n: 42 }); let rejected; try { await tools.fail({}) } catch (e) { rejected = [e instanceof ToolCallError, e.name, e.toolName, e.message]; } return {value,rejected};",
            bindings).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Null(result.Error);
        var value = Assert.IsType<JsonObject>(result.Value);
        Assert.Equal(42, value["value"]?["n"]?.GetValue<int>());
        var rejected = Assert.IsType<JsonArray>(value["rejected"]);
        Assert.Equal(4, rejected.Count);
        Assert.True(rejected[0]!.GetValue<bool>());
        Assert.Equal("ToolCallError", rejected[1]!.GetValue<string>());
        Assert.Equal("fail", rejected[2]!.GetValue<string>());
        Assert.Equal("denied", rejected[3]!.GetValue<string>());
    }

    [Fact]
    public async Task T2926RealNodeProgramKeepsRawNativeStdoutAndStderrSeparateFromControlFrames()
    {
        await using var runtime = Runtime();
        var result = await RunAsync(runtime, Cwd,
            "const fs = await import(\"node:fs\"); fs.writeSync(1,\"native-out你好\"); fs.writeSync(2,\"native-err🙂\"); return 42;")
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Null(result.Error);
        Assert.Equal(42, result.Value?.GetValue<int>());
        var logs = string.Concat(result.Logs);
        Assert.Contains("native-out你好", logs, StringComparison.Ordinal);
        Assert.Contains("native-err🙂", logs, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("throw new Error(\"broken\")")]
    [InlineData("enum E { A }")]
    public async Task T2927RealNodeProgramReportsFailureForThrownErrorAndNonErasableSyntax(string program)
    {
        await using var runtime = Runtime();
        var result = await RunAsync(runtime, Cwd, program).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(PtcFailureKind.Exception, result.Error?.Kind);
    }

    [Fact]
    public async Task T2928RealNodeProgramRejectsLossyProgramOutput()
    {
        await using var runtime = Runtime();
        var result = await RunAsync(runtime, Cwd, "return { value: undefined }").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(PtcFailureKind.InvalidOutput, result.Error?.Kind);
    }

    [Fact]
    public async Task T2929RealNodeProgramEnforcesCombinedOutputCap()
    {
        await using var runtime = Runtime(new PtcNodeConfig
        {
            MaxOutputBytes = 80,
            MaxMessageBytes = 1024 * 1024,
            MaxPendingCalls = 8,
            GraceMs = 500,
            TimeoutMs = 15_000,
            MaxTimeoutMs = 60_000,
        });
        var result = await RunAsync(runtime, Cwd, "console.log(\"x\".repeat(500)); return 42;")
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
        var bytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result.Logs)) +
                    Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result.Error!.Message));
        Assert.True(bytes <= 80, $"expected bounded diagnostics <= 80 bytes, got {bytes}");
    }

    private static NodePtcRuntime Runtime(PtcNodeConfig? config = null, string? root = null) =>
        NodePtcRuntime.CreateHosted(
            new Context(),
            PtcRealNodeProvider.CreateHostRuntime(persistent: false),
            new FakeProcesses(),
            root ?? Cwd,
            config ?? new PtcNodeConfig
            {
                MaxOutputBytes = 64 * 1024,
                MaxMessageBytes = 1024 * 1024,
                MaxPendingCalls = 8,
                GraceMs = 500,
                TimeoutMs = 15_000,
                MaxTimeoutMs = 60_000,
            },
            Dsh.Session.SandboxMode.DangerFullAccess);

    private static Task<PtcRunResult> RunAsync(
        NodePtcRuntime runtime,
        string root,
        string program,
        IReadOnlyList<PtcBindingNamespace>? bindings = null) =>
        runtime.RunAsync(runtime.Resolve(new PtcRunRequest(
            program,
            bindings ?? [],
            null,
            null,
            default,
            new SandboxExecutionPolicy(Dsh.Session.SandboxMode.DangerFullAccess, root))));

    private sealed class FakeProcesses : IPtcPolicyProcesses
    {
        public Action Register(SandboxExecutionPolicy policy, Func<Task> release) => () => { };

        public Task WaitAsync(SessionId? sessionId) => Task.CompletedTask;
    }
}
