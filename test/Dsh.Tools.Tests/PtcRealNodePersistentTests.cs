namespace Dsh.Tools.Tests;

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Cosmokit;
using Dsh.Infra;
using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// §1152 C313 真实 Node provider 判据：直接以真 <c>node</c> 启动上游已构建的
/// <c>persistent-process.js</c>／<c>process.js</c>（仅控制通道入口与 TS 剥离落点适配），
/// 验证跨求值保留变量、绑定调用、原生输出归因、输出预算、策略消费与停机释放。
/// </summary>
public sealed class PtcRealNodePersistentTests
{
    private static readonly string Cwd = Path.GetFullPath(".");

    [Fact]
    public async Task T2890RealNodeRetainsVariablesAndCapturesConsoleLogsAcrossEvaluations()
    {
        var processes = new FakeProcesses();
        var runtime = RealRuntime(processes);
        await using var _ = runtime;
        var owner = new object();

        var first = await runtime.RunAsync(runtime.Resolve(
            Request("const answer: number = 21; console.log('seeded');", owner))).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(first.Error);
        Assert.Contains("seeded", first.Logs);

        var second = await runtime.RunAsync(runtime.Resolve(
            Request("answer * 2", owner))).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(second.Error);
        Assert.Equal(42, second.Value?.GetValue<int>());

        var third = await runtime.RunAsync(runtime.Resolve(
            Request("Object.keys(process.env).length + ':' + process.version.startsWith('v')", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(third.Error);
        Assert.Equal("0:true", third.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2891RealNodeCallsBindingsAndKeepsCallerAsyncLocalAcrossEvaluations()
    {
        var local = new AsyncLocal<string>();
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["add"] = args => Task.FromResult<JsonNode?>(
                    JsonValue.Create(args!["a"]!.GetValue<int>() + args["b"]!.GetValue<int>())),
                ["current"] = _ => Task.FromResult<JsonNode?>(JsonValue.Create(local.Value ?? "none")),
                ["__proto__"] = _ => Task.FromResult<JsonNode?>(JsonValue.Create("own-proto")),
                ["toString"] = _ => Task.FromResult<JsonNode?>(JsonValue.Create("own-toString")),
            }),
        };
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        local.Value = "first";
        var first = await runtime.RunAsync(runtime.Resolve(Request(
            "const sum = (await tools.add({ a: 20, b: 22 })) + ':' + (await tools.current({})); sum",
            owner, bindings))).WaitAsync(TimeSpan.FromSeconds(30));
        local.Value = "second";
        var second = await runtime.RunAsync(runtime.Resolve(Request(
            "[sum, await tools.current({}), await tools['__proto__']({}), await tools.toString({})]",
            owner, bindings))).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Null(first.Error);
        Assert.Null(second.Error);
        Assert.Equal("42:first", first.Value?.GetValue<string>());
        Assert.Equal("42:first", second.Value?[0]?.GetValue<string>());
        Assert.Equal("second", second.Value?[1]?.GetValue<string>());
        Assert.Equal("own-proto", second.Value?[2]?.GetValue<string>());
        Assert.Equal("own-toString", second.Value?[3]?.GetValue<string>());
    }

    [Fact]
    public async Task T2892RealNodeAttributesRawStreamsToActiveEvaluationOnly()
    {
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        var first = await runtime.RunAsync(runtime.Resolve(Request(
            "process.stdout.write('out-1\\n'); process.stderr.write('err-1\\n'); console.error('log-1'); 1",
            owner))).WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(100);
        var second = await runtime.RunAsync(runtime.Resolve(Request("2", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Null(first.Error);
        Assert.Null(second.Error);
        Assert.Equal(1, first.Value?.GetValue<int>());
        Assert.Contains("out-1\n", first.Logs);
        Assert.Contains("err-1\n", first.Logs);
        Assert.Contains("log-1", first.Logs);
        Assert.Empty(second.Logs);
    }

    [Fact]
    public async Task T2893RealNodeExceptionKeepsEarlierMutationsAndNextRunAlive()
    {
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        var first = await runtime.RunAsync(runtime.Resolve(Request(
            "globalThis.counter = 5; throw new Error('boom')", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PtcFailureKind.Exception, first.Error?.Kind);
        Assert.Contains("boom", first.Error?.Message);

        var second = await runtime.RunAsync(runtime.Resolve(Request("globalThis.counter + 1", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(second.Error);
        Assert.Equal(6, second.Value?.GetValue<int>());
    }

    [Fact]
    public async Task T2894RealNodeOutputBudgetOverflowClearsRetainedVariables()
    {
        var runtime = RealRuntime(
            new FakeProcesses(),
            new PtcNodeConfig
            {
                ExecutionMode = PtcExecutionMode.PersistentInMemory,
                MaxOutputBytes = 512,
                MaxMessageBytes = 1024 * 1024,
                MaxPendingCalls = 8,
                GraceMs = 500,
                TimeoutMs = 15_000,
                MaxTimeoutMs = 60_000,
            });
        await using var _ = runtime;
        var owner = new object();

        var seed = await runtime.RunAsync(runtime.Resolve(Request("const kept = 99;", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(seed.Error);

        var overflow = await runtime.RunAsync(runtime.Resolve(Request(
            "console.log('x'.repeat(4096)); kept", owner))).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PtcFailureKind.OutputLimit, overflow.Error?.Kind);
        Assert.Contains("retained variables were cleared", overflow.Error?.Message);

        var fresh = await runtime.RunAsync(runtime.Resolve(Request("typeof kept", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(fresh.Error);
        Assert.Equal("undefined", fresh.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2895ReleasingRealNodeOwnerTerminatesProcessAndDiscardsState()
    {
        var processes = new FakeProcesses();
        var runtime = RealRuntime(processes);
        await using var _ = runtime;
        var owner = new object();

        var first = await runtime.RunAsync(runtime.Resolve(Request(
            "globalThis.tag = 'alive'; process.pid", owner))).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(first.Error);
        var pid = first.Value!.GetValue<int>();
        Assert.True(HasProcess(pid));

        await runtime.ReleaseAsync(owner).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(WaitUntilGone(pid, TimeSpan.FromSeconds(5)));

        var second = await runtime.RunAsync(runtime.Resolve(Request("typeof globalThis.tag", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(second.Error);
        Assert.Equal("undefined", second.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2896RealNodeProviderConsumesSandboxPolicyAndRejectsUnconfinedRestrictedMode()
    {
        var spawns = 0;
        var processes = new FakeProcesses();
        var runtime = PtcPersistentRuntime.CreateHosted(
            new Context(),
            PtcRealNodeProvider.CreateHostRuntime(),
            processes,
            Cwd,
            new PtcNodeConfig
            {
                ExecutionMode = PtcExecutionMode.PersistentInMemory,
                MaxOutputBytes = 16 * 1024,
                MaxMessageBytes = 1024 * 1024,
                MaxPendingCalls = 8,
                GraceMs = 500,
                TimeoutMs = 15_000,
                MaxTimeoutMs = 60_000,
            },
            Dsh.Session.SandboxMode.DangerFullAccess,
            spawn: options =>
            {
                Interlocked.Increment(ref spawns);
                return PtcOsProcess.Start(options);
            });
        await using var _ = runtime;
        var owner = new object();

        var denied = await runtime.RunAsync(runtime.Resolve(Request("1", owner,
            policy: new SandboxExecutionPolicy(Dsh.Session.SandboxMode.ReadOnly, Cwd))))
            .WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(PtcFailureKind.SandboxUnavailable, denied.Error?.Kind);
        Assert.Equal(0, spawns);

        var allowed = await runtime.RunAsync(runtime.Resolve(Request("2", owner,
            policy: new SandboxExecutionPolicy(Dsh.Session.SandboxMode.DangerFullAccess, Cwd))))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(allowed.Error);
        Assert.Equal(2, allowed.Value?.GetValue<int>());
        Assert.Equal(1, spawns);
    }

    [Fact]
    public async Task T2897RealNodePerCallProviderRunsProcessBundleWithBindings()
    {
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["double"] = args => Task.FromResult<JsonNode?>(JsonValue.Create(args!["n"]!.GetValue<int>() * 2)),
            }),
        };
        var runtime = NodePtcRuntime.CreateHosted(
            new Context(),
            PtcRealNodeProvider.CreateHostRuntime(persistent: false),
            new FakeProcesses(),
            Cwd,
            new PtcNodeConfig
            {
                MaxOutputBytes = 16 * 1024,
                MaxMessageBytes = 1024 * 1024,
                GraceMs = 500,
            });
        await using var _ = runtime;

        var result = await runtime.RunAsync(runtime.Resolve(new PtcRunRequest(
            "const n: number = await tools.double({ n: 21 }); console.log('per-call'); return n;",
            bindings, null, null, default,
            new SandboxExecutionPolicy(Dsh.Session.SandboxMode.DangerFullAccess, Cwd))))
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Null(result.Error);
        Assert.Equal(42, result.Value?.GetValue<int>());
        Assert.Contains("per-call", result.Logs);
    }

    [Fact]
    public async Task T2898RealNodeAssetsAndBootstrapArgsResolveVerbatimUpstreamExecutionBody()
    {
        var host = PtcRealNodeProvider.CreateHostRuntime();
        var nodeScript = Assert.IsType<PtcLaunchConfig.NodeScript>(host.Launch);
        Assert.Equal("node", Path.GetFileNameWithoutExtension(nodeScript.ExecutablePath));
        Assert.EndsWith("ptc-runtime-node/persistent-process.js", nodeScript.BootstrapPath?.Replace('\\', '/'));
        Assert.True(File.Exists(PtcRealNodeProvider.ResolveBootstrapPath(persistent: true)));
        Assert.True(File.Exists(PtcRealNodeProvider.ResolveBootstrapPath(persistent: false)));
        Assert.True(host.UseNamedPipeControl);

        var persistentBody = await File.ReadAllTextAsync(PtcRealNodeProvider.ResolveBootstrapPath());
        Assert.Contains("start({", persistentBody, StringComparison.Ordinal);
        Assert.Contains("new AsyncLocalStorage()", persistentBody, StringComparison.Ordinal);
        Assert.Contains("openControlChannel()", persistentBody, StringComparison.Ordinal);
        Assert.Contains("stripTypeScriptTypes(data.code)", persistentBody, StringComparison.Ordinal);

        var spec = await PtcHostLaunch.ResolveAsync(
            new PtcHostLaunchOptions(
                nodeScript, false, nodeScript.ExecutablePath, host.Fs,
                new PtcNodeConfig { MaxMessageBytes = 1024 * 1024, MaxOldGenerationSizeMb = 256 },
                Cwd, (name, _) => Task.FromResult(name), Persistent: true),
            new SandboxExecutionPolicy(Dsh.Session.SandboxMode.DangerFullAccess, Cwd));
        Assert.Equal("--max-old-space-size=256", spec.Arguments[0]);
        Assert.Equal(nodeScript.BootstrapPath, spec.Arguments[1]);
        Assert.Equal("1048576", spec.Arguments[2]);
    }

    [Fact]
    public async Task T2903RealNodeRetainsDeclarationsClosuresObjectIdentityAndImports()
    {
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        var first = await runtime.RunAsync(runtime.Resolve(Request(
            "const box: { count: number } = { count: 1 }; let alias = box; " +
            "function increment() { return ++box.count }; const path = await import(\"node:path\");", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(first.Error);
        // 真 Node 首次调用 node:module.stripTypeScriptTypes 会在 stderr 发一次实验特性警告；
        // 断言程序自身日志时排除该运行时诊断。
        static string[] ProgramLogs(IReadOnlyList<string> logs) =>
            [.. logs.Where(log => !log.Contains("ExperimentalWarning", StringComparison.Ordinal))];
        Assert.Empty(ProgramLogs(first.Logs));

        var second = await runtime.RunAsync(runtime.Resolve(Request(
            "console.log(\"second call\"); ({ count: increment(), same: box === alias, " +
            "dir: path.basename(process.cwd()), env: Object.keys(process.env) })", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(second.Error);
        Assert.Equal(["second call"], ProgramLogs(second.Logs));
        Assert.Equal(2, second.Value?["count"]?.GetValue<int>());
        Assert.True(second.Value?["same"]?.GetValue<bool>());
        Assert.Equal(Path.GetFileName(Cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            second.Value?["dir"]?.GetValue<string>());
        Assert.Equal(0, second.Value?["env"]?.AsArray().Count);
    }

    [Fact]
    public async Task T2904RealNodeRetainsImplicitGlobalsAndIsolatesLateCallbackException()
    {
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        var seeded = await runtime.RunAsync(runtime.Resolve(Request("implicitValue = 7", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(seeded.Error);
        Assert.Equal(7, seeded.Value?.GetValue<int>());

        var armed = await runtime.RunAsync(runtime.Resolve(Request(
            "let fireLate; let acknowledge;\n" +
            "const fired = new Promise(resolve => { fireLate = resolve });\n" +
            "const acknowledged = new Promise(resolve => { acknowledge = resolve });\n" +
            "void fired.then(() => setImmediate(() => { acknowledge(); throw new Error('completed callback failure') }));",
            owner))).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(armed.Error);

        var firing = await runtime.RunAsync(runtime.Resolve(Request(
            "fireLate(); await acknowledged; implicitValue", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(firing.Error);
        Assert.Empty(firing.Logs);
        Assert.Equal(7, firing.Value?.GetValue<int>());

        // 让域捕获的迟到异常有时间落到已结算求值上，再确认后续求值不受污染。
        await Task.Delay(150);
        var after = await runtime.RunAsync(runtime.Resolve(Request("implicitValue", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(after.Error);
        Assert.Empty(after.Logs);
        Assert.Equal(7, after.Value?.GetValue<int>());
    }

    [Fact]
    public async Task T2905RealNodeUsesCurrentHostBindingsThroughSavedFunctionReferences()
    {
        var calls = 0;
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["value"] = _ =>
                {
                    Interlocked.Increment(ref calls);
                    return Task.FromResult<JsonNode?>(JsonValue.Create("old"));
                },
            }),
        };
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        var first = await runtime.RunAsync(runtime.Resolve(Request(
            "const saved = tools.value; async function query() { return await saved({}) }; await query()",
            owner, bindings))).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(first.Error);
        Assert.Equal("old", first.Value?.GetValue<string>());
        Assert.Equal(1, calls);

        var updated = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["value"] = _ =>
                {
                    Interlocked.Increment(ref calls);
                    return Task.FromResult<JsonNode?>(JsonValue.Create("new"));
                },
            }),
        };
        var second = await runtime.RunAsync(runtime.Resolve(Request("await query()", owner, updated)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(second.Error);
        Assert.Equal("new", second.Value?.GetValue<string>());
        Assert.Equal(2, calls);

        var removed = await runtime.RunAsync(runtime.Resolve(Request(
            "let outcome; try { await query() } catch (error) { outcome = 'unavailable' }; outcome",
            owner, []))).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(removed.Error);
        Assert.Equal("unavailable", removed.Value?.GetValue<string>());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task T2906RealNodeRunsTopLevelAwaitBlocksWithReusableLocalsAndKeepsOuterState()
    {
        var calls = 0;
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["value"] = _ => Task.FromResult<JsonNode?>(JsonValue.Create(++calls == 1 ? 2 : 3)),
            }),
        };
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        var seeded = await runtime.RunAsync(runtime.Resolve(Request("let total = 0;", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(seeded.Error);

        const string block = "{ const amount = await tools.value({}); total += amount; console.log(amount); }";
        var first = await runtime.RunAsync(runtime.Resolve(Request(block, owner, bindings)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        var second = await runtime.RunAsync(runtime.Resolve(Request(block, owner, bindings)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(first.Error);
        Assert.Null(second.Error);
        Assert.Equal(["2"], first.Logs.Where(log => !log.Contains("ExperimentalWarning", StringComparison.Ordinal)));
        Assert.Equal(["3"], second.Logs.Where(log => !log.Contains("ExperimentalWarning", StringComparison.Ordinal)));

        var outer = await runtime.RunAsync(runtime.Resolve(Request("({ total, local: typeof amount })", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(outer.Error);
        Assert.Equal(5, outer.Value?["total"]?.GetValue<int>());
        Assert.Equal("undefined", outer.Value?["local"]?.GetValue<string>());
    }

    [Fact]
    public async Task T2907RealNodeKeepsMutationsBeforeExceptionAndRecoversAfterSyntaxAndOutputErrors()
    {
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        Assert.Null((await runtime.RunAsync(runtime.Resolve(Request("let count = 0;", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30))).Error);

        var thrown = await runtime.RunAsync(runtime.Resolve(Request(
            "count++; throw new Error(\"expected failure\")", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PtcFailureKind.Exception, thrown.Error?.Kind);
        Assert.Contains("expected failure", thrown.Error?.Message);

        var afterThrow = await runtime.RunAsync(runtime.Resolve(Request("count", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(afterThrow.Error);
        Assert.Equal(1, afterThrow.Value?.GetValue<int>());

        var syntax = await runtime.RunAsync(runtime.Resolve(Request("const =", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PtcFailureKind.Exception, syntax.Error?.Kind);

        var lossy = await runtime.RunAsync(runtime.Resolve(Request("() => count", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PtcFailureKind.InvalidOutput, lossy.Error?.Kind);

        var recovered = await runtime.RunAsync(runtime.Resolve(Request("count", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(recovered.Error);
        Assert.Equal(1, recovered.Value?.GetValue<int>());
    }

    [Fact]
    public async Task T2908RealNodeRejectsOverlappingOwnerRunsAndPermitsOtherOwners()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["value"] = _ =>
                {
                    entered.TrySetResult();
                    return proceed.Task;
                },
            }),
        };
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        var pending = runtime.RunAsync(runtime.Resolve(Request("await tools.value({})", owner, bindings)));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            var concurrent = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runtime.RunAsync(runtime.Resolve(Request("1", owner))).WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Contains("concurrent runs", concurrent.Message);

            var concurrentSyntax = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runtime.RunAsync(runtime.Resolve(Request("const =", owner))).WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Contains("concurrent runs", concurrentSyntax.Message);

            var other = await runtime.RunAsync(runtime.Resolve(Request("2", new object())))
                .WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Null(other.Error);
            Assert.Equal(2, other.Value?.GetValue<int>());
        }
        finally
        {
            proceed.TrySetResult(JsonValue.Create("done"));
        }

        var finished = await pending.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(finished.Error);
        Assert.Equal("done", finished.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2909RealNodeUsesCurrentErrorDescriptorThroughSavedBindingAndKeepsConstructorIdentity()
    {
        static PtcBindingNamespace Tools(PtcBindingFunction fail, string? errorName, string? memberProperty) =>
            new("tools",
                new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal) { ["value"] = fail },
                errorName is null ? null : new PtcBindingErrorClass(errorName, memberProperty!));

        PtcBindingFunction fail = _ => Task.FromException<JsonNode?>(new InvalidOperationException("rejected"));
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        var firstBindings = new[] { Tools(fail, "FirstError", "firstMember") };
        var seeded = await runtime.RunAsync(runtime.Resolve(Request(
            "const saved = tools.value; const initialClass = FirstError;", owner, firstBindings)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(seeded.Error);

        var sameClass = await runtime.RunAsync(runtime.Resolve(Request(
            "FirstError === initialClass", owner, firstBindings)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(sameClass.Error);
        Assert.True(sameClass.Value?.GetValue<bool>());

        var secondBindings = new[] { Tools(fail, "SecondError", "secondMember") };
        var observed = await runtime.RunAsync(runtime.Resolve(Request(
            "let observed;\n" +
            "try { await saved({}) } catch (error) {\n" +
            "  observed = { name: error.name, member: error.secondMember, first: 'firstMember' in error,\n" +
            "    current: error instanceof SecondError, previous: error instanceof initialClass };\n" +
            "}\n" +
            "observed", owner, secondBindings)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(observed.Error);
        Assert.Equal("SecondError", observed.Value?["name"]?.GetValue<string>());
        Assert.Equal("value", observed.Value?["member"]?.GetValue<string>());
        Assert.False(observed.Value?["first"]?.GetValue<bool>());
        Assert.True(observed.Value?["current"]?.GetValue<bool>());
        Assert.False(observed.Value?["previous"]?.GetValue<bool>());

        var plainBindings = new[] { Tools(fail, null, null) };
        var plain = await runtime.RunAsync(runtime.Resolve(Request(
            "let plain;\n" +
            "try { await saved({}) } catch (error) { plain = { name: error.name, member: 'secondMember' in error }; }\n" +
            "plain", owner, plainBindings)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(plain.Error);
        Assert.Equal("Error", plain.Value?["name"]?.GetValue<string>());
        Assert.False(plain.Value?["member"]?.GetValue<bool>());
    }

    [Fact]
    public async Task T2910RealNodeSettlesAsynchronousExceptionOnceWhileLaterEvaluationAwaitsTool()
    {
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["value"] = _ => Task.FromResult<JsonNode?>(JsonValue.Create(42)),
            }),
        };
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        var failed = await runtime.RunAsync(runtime.Resolve(Request(
            "let retained = 17; let resume; const paused = new Promise(resolve => { resume = resolve });\n" +
            "setImmediate(() => { throw new Error(\"async failure\") }); await paused; retained", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.NotNull(failed.Error);
        Assert.Contains("async failure", failed.Error?.Message);

        var next = await runtime.RunAsync(runtime.Resolve(Request(
            "resume(); await tools.value({})", owner, bindings)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(next.Error);
        Assert.Empty(next.Logs);
        Assert.Equal(42, next.Value?.GetValue<int>());

        var retained = await runtime.RunAsync(runtime.Resolve(Request("retained", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(retained.Error);
        Assert.Equal(17, retained.Value?.GetValue<int>());
    }

    [Fact]
    public async Task T2911RealNodeRejectsCompletedEvaluationCallbackWithoutConsumingNextBindingIdentity()
    {
        var calls = 0;
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["value"] = _ =>
                {
                    Interlocked.Increment(ref calls);
                    return Task.FromResult<JsonNode?>(JsonValue.Create(42));
                },
            }),
        };
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        var armed = await runtime.RunAsync(runtime.Resolve(Request(
            "let retained = 17; let trigger; let rejection;\n" +
            "const expired = new Promise(resolve => { trigger = resolve });\n" +
            "void expired.then(async () => { try { await tools.value({}) } catch (error) { rejection = error.message } });",
            owner, bindings))).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(armed.Error);

        var expired = await runtime.RunAsync(runtime.Resolve(Request(
            "trigger(); await new Promise(resolve => setImmediate(resolve)); rejection", owner, bindings)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(expired.Error);
        Assert.Contains("evaluation has ended", expired.Value?.GetValue<string>());
        Assert.Equal(0, calls);

        var next = await runtime.RunAsync(runtime.Resolve(Request(
            "({ retained, answer: await tools.value({}) })", owner, bindings)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(next.Error);
        Assert.Equal(17, next.Value?["retained"]?.GetValue<int>());
        Assert.Equal(42, next.Value?["answer"]?.GetValue<int>());
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task T2912RealNodeCapturesInheritedChildStreamsWithoutLosingRetainedVariables()
    {
        var runtime = RealRuntime(new FakeProcesses(), bootstrapPath: SandboxPreservingBootstrap());
        await using var _ = runtime;
        var owner = new object();

        var result = await runtime.RunAsync(runtime.Resolve(Request(
            "let retained = 17; const child = await import(\"node:child_process\"); " +
            "child.execFileSync(process.execPath, [\"-e\", " +
            "\"process.stdout.write('stdout marker'); process.stderr.write('stderr marker')\"], " +
            "{ stdio: \"inherit\" }); retained", owner))).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Null(result.Error);
        Assert.Equal(17, result.Value?.GetValue<int>());
        var logs = string.Concat(result.Logs);
        Assert.Contains("stdout marker", logs);
        Assert.Contains("stderr marker", logs);

        var retained = await runtime.RunAsync(runtime.Resolve(Request("retained", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(retained.Error);
        Assert.Equal(17, retained.Value?.GetValue<int>());
    }

    [Fact]
    public async Task T2913RealNodeReportsDirectExitStatusAndStderrAfterDrainingRawOutput()
    {
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        var exited = await runtime.RunAsync(runtime.Resolve(Request(
            "const nativeFs = await import(\"node:fs\"); nativeFs.writeSync(2, \"fatal fixture\"); process.exit(7)",
            owner))).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(PtcFailureKind.WorkerExit, exited.Error?.Kind);
        Assert.Contains("7", exited.Error?.Message);
        Assert.Contains("fatal fixture", exited.Error?.Message);
        Assert.Contains("fatal fixture", string.Concat(exited.Logs));

        // 已退出的进程不复用：下一次求值换新进程并正常返回。
        var fresh = await runtime.RunAsync(runtime.Resolve(Request("42", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(fresh.Error);
        Assert.Equal(42, fresh.Value?.GetValue<int>());
    }

    [Fact]
    public async Task T2914RealNodeIsolatesOwnersAndUsesFreshStateWithoutOwner()
    {
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        var seeded = await runtime.RunAsync(runtime.Resolve(Request("let privateValue = 7;", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(seeded.Error);

        var other = await runtime.RunAsync(runtime.Resolve(Request("typeof privateValue", new object())))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(other.Error);
        Assert.Equal("undefined", other.Value?.GetValue<string>());

        // 不提供归属者：每次都要一份全新环境，不共享任何状态。
        var temporary = await runtime.RunAsync(runtime.Resolve(Request("let temporary = 8;")))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(temporary.Error);

        var temporaryAgain = await runtime.RunAsync(runtime.Resolve(Request("typeof temporary")))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(temporaryAgain.Error);
        Assert.Equal("undefined", temporaryAgain.Value?.GetValue<string>());

        var original = await runtime.RunAsync(runtime.Resolve(Request("privateValue", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(original.Error);
        Assert.Equal(7, original.Value?.GetValue<int>());
    }

    [Fact]
    public async Task T2915RealNodeReleasesOwnerAndReportsMissingVariablesUntilRecreated()
    {
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        var seeded = await runtime.RunAsync(runtime.Resolve(Request("let app = { ready: true };", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(seeded.Error);

        await runtime.ReleaseAsync(owner).WaitAsync(TimeSpan.FromSeconds(15));

        var missing = await runtime.RunAsync(runtime.Resolve(Request("app.ready", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PtcFailureKind.Exception, missing.Error?.Kind);
        Assert.Contains("app is not defined", missing.Error?.Message);

        var recreated = await runtime.RunAsync(runtime.Resolve(Request(
            "let app = { ready: true }; app.ready", owner))).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(recreated.Error);
        Assert.True(recreated.Value?.GetValue<bool>());

        // 重复释放同一归属者必须幂等无害。
        await runtime.ReleaseAsync(owner).WaitAsync(TimeSpan.FromSeconds(15));
        await runtime.ReleaseAsync(owner).WaitAsync(TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task T2916RealNodeCancelsActiveExecutionAwaitsExitAndClearsVariables()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["value"] = _ =>
                {
                    entered.TrySetResult();
                    return Task.FromResult<JsonNode?>(JsonValue.Create("released"));
                },
            }),
        };
        var controller = new AbortController();
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        var pending = runtime.RunAsync(runtime.Resolve(Request(
            "let app = {}; await tools.value({}); while (true) {}",
            owner, bindings, signal: controller.Signal)));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        controller.Abort("caller canceled");

        var aborted = await pending.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PtcFailureKind.Abort, aborted.Error?.Kind);

        var cleared = await runtime.RunAsync(runtime.Resolve(Request("typeof app", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(cleared.Error);
        Assert.Equal("undefined", cleared.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2917RealNodeResetsTimedOutEnvironmentAndDoesNotReuseExitedProcess()
    {
        var runtime = RealRuntime(new FakeProcesses());
        await using var _ = runtime;
        var owner = new object();

        var seeded = await runtime.RunAsync(runtime.Resolve(Request("let retained = 1;", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(seeded.Error);

        var timedOut = await runtime.RunAsync(runtime.Resolve(Request(
            "while (true) {}", owner, timeoutMs: Optional<double?>.Of(50d))))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PtcFailureKind.Timeout, timedOut.Error?.Kind);

        var cleared = await runtime.RunAsync(runtime.Resolve(Request("typeof retained", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(cleared.Error);
        Assert.Equal("undefined", cleared.Value?.GetValue<string>());

        var exited = await runtime.RunAsync(runtime.Resolve(Request("process.exit(7)", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PtcFailureKind.WorkerExit, exited.Error?.Kind);

        var fresh = await runtime.RunAsync(runtime.Resolve(Request("40 + 2", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(fresh.Error);
        Assert.Equal(42, fresh.Value?.GetValue<int>());
    }

    [Fact]
    public async Task T2918RealNodeDisposesInFlightExecutionAndRemovesServiceOnUnload()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["check"] = _ => Task.FromResult<JsonNode?>(null),
                ["value"] = _ =>
                {
                    entered.TrySetResult();
                    return Task.FromResult<JsonNode?>(null);
                },
            }),
        };
        var ctx = new Context();
        var runtime = PtcPersistentRuntime.CreateHosted(
            ctx,
            PtcRealNodeProvider.CreateHostRuntime(),
            new FakeProcesses(),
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
            });
        var owner = new object();
        var resolved = runtime.Resolve(Request("1", owner));

        // 绑定以 JSON null 结算必须无损过线（与上游 `bindings(async () => null)` 同义）。
        var nullBinding = await runtime.RunAsync(runtime.Resolve(Request(
            "(await tools.check({})) === null", owner, bindings))).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(nullBinding.Error);
        Assert.True(nullBinding.Value?.GetValue<bool>());

        var pending = runtime.RunAsync(runtime.Resolve(Request(
            "await tools.value({}); await new Promise(() => {})", owner, bindings)));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await ctx.Fiber.DisposeAsync();

        var disposed = await pending.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PtcFailureKind.Abort, disposed.Error?.Kind);
        Assert.True(runtime.Disposed);
        Assert.Null(ctx.GetService(PtcRuntime.ServiceName, strict: false));
        Assert.Contains("after disposal", Assert.Throws<InvalidOperationException>(
            () => runtime.Resolve(Request("1", owner))).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => runtime.RunAsync(resolved).WaitAsync(TimeSpan.FromSeconds(10)));
        await runtime.DisposeAsync();
    }

    [Fact]
    public async Task T2919RealNodeResolvesConfinementAndValidatesOptionsBeforeStartingProcess()
    {
        var spawns = 0;
        var runtime = PtcPersistentRuntime.CreateHosted(
            new Context(),
            PtcRealNodeProvider.CreateHostRuntime(),
            new FakeProcesses(),
            Cwd,
            config: null,
            spawn: options =>
            {
                Interlocked.Increment(ref spawns);
                return PtcOsProcess.Start(options);
            });
        await using var _ = runtime;
        var owner = new object();

        Assert.Equal(Dsh.Session.SandboxMode.DangerFullAccess, runtime.SandboxMode);
        Assert.Equal(PtcRuntime.ReplProgramFormat, runtime.ProgramFormat);
        Assert.Equal(new PtcRuntimeTimeout(120_000, 600_000), runtime.Timeout);

        var readOnly = runtime.Resolve(Request(
            "1", owner, policy: new SandboxExecutionPolicy(Dsh.Session.SandboxMode.ReadOnly, Cwd)));
        Assert.Equal(Dsh.Session.SandboxMode.ReadOnly, readOnly.Request.SandboxPolicy?.Mode);
        Assert.Contains("absolute", Assert.Throws<InvalidOperationException>(
            () => runtime.Resolve(Request("1", owner, cwd: "relative"))).Message);
        Assert.Throws<InvalidOperationException>(
            () => runtime.Resolve(Request("1", owner, timeoutMs: Optional<double?>.Of(0d))));

        var reserved = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.RunAsync(runtime.Resolve(Request("1", owner, bindings:
                [new PtcBindingNamespace("console", new Dictionary<string, PtcBindingFunction>())])))
                .WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("reserved", reserved.Message);
        Assert.Equal(0, spawns);

        var abortedController = new AbortController();
        abortedController.Abort("caller canceled");
        var aborted = await runtime.RunAsync(runtime.Resolve(Request("1", owner, signal: abortedController.Signal)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PtcFailureKind.Abort, aborted.Error?.Kind);

        var unlimited = await runtime.RunAsync(runtime.Resolve(Request("42", owner, timeoutMs: Optional<double?>.Of(null))))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(unlimited.Error);
        Assert.Equal(42, unlimited.Value?.GetValue<int>());
    }

    [Fact]
    public async Task T2920RealNodeBoundsParseDiagnosticsAndClearsOwnerAfterParseOutputOverflow()
    {
        var runtime = RealRuntime(new FakeProcesses(), new PtcNodeConfig
        {
            ExecutionMode = PtcExecutionMode.PersistentInMemory,
            MaxOutputBytes = 32,
            MaxMessageBytes = 1024 * 1024,
            MaxPendingCalls = 8,
            GraceMs = 500,
            TimeoutMs = 15_000,
            MaxTimeoutMs = 60_000,
        });
        await using var _ = runtime;
        var owner = new object();

        var seeded = await runtime.RunAsync(runtime.Resolve(Request("let retained = true;", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(seeded.Error);

        var result = await runtime.RunAsync(runtime.Resolve(Request("const =", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PtcFailureKind.OutputLimit, result.Error?.Kind);
        var outputBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result.Logs))
            + Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result.Error?.Message));
        Assert.True(outputBytes <= 32, $"output bytes {outputBytes} exceed 32");

        var cleared = await runtime.RunAsync(runtime.Resolve(Request("typeof retained", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(cleared.Error);
        Assert.Equal("undefined", cleared.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2921RealNodeRejectsPackagedHostWithoutPersistentBootstrapAndAcceptsNodeScript()
    {
        var node = PtcRealNodeProvider.ResolveNodeExecutable();

        // 不提供显式 launch：IsPackaged 使其解析成内嵌 worker，持久 REPL 必须当场拒绝。
        var packaged = new PtcHostRuntimeOptions(
            null!, true, node, new PtcRealNodeProvider.IdentityProcessPathMapper(),
            static (name, _) => Task.FromResult(name), UseNamedPipeControl: true);
        var rejected = Assert.Throws<InvalidOperationException>(() =>
            PtcPersistentRuntime.CreateHosted(new Context(), packaged, new FakeProcesses(), Cwd));
        Assert.Contains("requires a node-script launch", rejected.Message);

        // 显式提供 node-script 启动（即使载体是打包态）即可正常加载并求值。
        var bootstrap = PtcRealNodeProvider.ResolveBootstrapPath(persistent: true);
        var explicitLaunch = new PtcHostRuntimeOptions(
            new PtcLaunchConfig.NodeScript(node, bootstrap), true, node,
            new PtcRealNodeProvider.IdentityProcessPathMapper(),
            static (name, _) => Task.FromResult(name), UseNamedPipeControl: true);
        var runtime = PtcPersistentRuntime.CreateHosted(new Context(), explicitLaunch, new FakeProcesses(), Cwd);
        await using var _ = runtime;
        Assert.Equal(PtcRuntime.ReplProgramFormat, runtime.ProgramFormat);

        var result = await runtime.RunAsync(runtime.Resolve(Request("42")))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(result.Error);
        Assert.Equal(42, result.Value?.GetValue<int>());
    }

    [Fact]
    public async Task T2922RealNodeBoundsOutputAndClearsStateAfterOverflow()
    {
        var runtime = RealRuntime(new FakeProcesses(), new PtcNodeConfig
        {
            ExecutionMode = PtcExecutionMode.PersistentInMemory,
            MaxOutputBytes = 100,
            MaxMessageBytes = 1024 * 1024,
            MaxPendingCalls = 8,
            GraceMs = 500,
            TimeoutMs = 15_000,
            MaxTimeoutMs = 60_000,
        });
        await using var _ = runtime;
        var owner = new object();

        var overflow = await runtime.RunAsync(runtime.Resolve(Request(
            "let retained = true; console.log(\"x\".repeat(1000))", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PtcFailureKind.OutputLimit, overflow.Error?.Kind);

        var cleared = await runtime.RunAsync(runtime.Resolve(Request("typeof retained", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(cleared.Error);
        Assert.Equal("undefined", cleared.Value?.GetValue<string>());
    }

    [Fact]
    public async Task T2923RealNodeRejectsNewRunUntilCancellationCleanupCompletes()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["value"] = _ =>
                {
                    entered.TrySetResult();
                    return Task.FromResult<JsonNode?>(null);
                },
            }),
        };
        var spawns = 0;
        var runtime = PtcPersistentRuntime.CreateHosted(
            new Context(),
            PtcRealNodeProvider.CreateHostRuntime(),
            new FakeProcesses(),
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
            spawn: options =>
            {
                Interlocked.Increment(ref spawns);
                return new GatedExitProcess(PtcOsProcess.Start(options), cleanup, released.Task);
            });
        await using var _ = runtime;
        var owner = new object();
        var controller = new AbortController();
        try
        {
            var pending = runtime.RunAsync(runtime.Resolve(Request(
                "await tools.value({}); await new Promise(() => {})", owner, bindings, signal: controller.Signal)));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            controller.Abort("caller canceled");
            await cleanup.Task.WaitAsync(TimeSpan.FromSeconds(20));

            var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runtime.RunAsync(runtime.Resolve(Request("42", owner))).WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Contains("concurrent runs", rejected.Message);
            Assert.Equal(1, spawns);

            released.TrySetResult();
            var aborted = await pending.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(PtcFailureKind.Abort, aborted.Error?.Kind);
        }
        finally
        {
            released.TrySetResult();
        }

        var after = await runtime.RunAsync(runtime.Resolve(Request("42", owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(after.Error);
        Assert.Equal(42, after.Value?.GetValue<int>());
        Assert.Equal(2, spawns);
    }

    /// <summary>
    /// 仅测试用的引导包装器：上游 bundle 启动时按契约清空进程环境（程序可见 process.env 为空）。
    /// 本仓测试运行在带 LSBOX/SANDBOX 握手变量的沙箱里，清掉这些标记后真 Node 派生出的真子进程
    /// 会被沙箱拒绝（退出码 5）；包装器在 bundle 启动前捕获这些标记、启动后恢复进原环境代理对象，
    /// 不改变程序可见环境为空与上游清理语义。生产引导仍直接使用上游 bundle。
    /// </summary>
    private static string SandboxPreservingBootstrap()
    {
        var bundle = PtcRealNodeProvider.ResolveBootstrapPath();
        var wrapper = Path.Combine(Path.GetTempPath(), "dsh-ptc-sandbox-bootstrap.mjs");
        var quoted = System.Text.Json.JsonSerializer.Serialize(bundle);
        var script = $$"""
            import { pathToFileURL } from "node:url";
            const realEnv = process.env;
            const keep = {};
            for (const key of Object.keys(realEnv)) {
              if (key.startsWith("LSBOX_") || key.startsWith("SANDBOX_")) keep[key] = realEnv[key];
            }
            await import(pathToFileURL({{quoted}}).href);
            for (const [key, value] of Object.entries(keep)) realEnv[key] = value;
            """;
        File.WriteAllText(wrapper, script);
        return wrapper;
    }

    private static PtcPersistentRuntime RealRuntime(
        IPtcPolicyProcesses processes,
        PtcNodeConfig? config = null,
        string? bootstrapPath = null) =>
        PtcPersistentRuntime.CreateHosted(
            new Context(),
            PtcRealNodeProvider.CreateHostRuntime(bootstrapPath: bootstrapPath),
            processes,
            Cwd,
            config ?? new PtcNodeConfig
            {
                ExecutionMode = PtcExecutionMode.PersistentInMemory,
                MaxOutputBytes = 64 * 1024,
                MaxMessageBytes = 1024 * 1024,
                MaxPendingCalls = 8,
                GraceMs = 500,
                TimeoutMs = 15_000,
                MaxTimeoutMs = 60_000,
            },
            Dsh.Session.SandboxMode.DangerFullAccess);

    [Theory]
    [InlineData("_")]
    [InlineData("_error")]
    public async Task T2954RealNodeKeepsUnderscoreAssignmentsAndSubsequentToolsInActiveEvaluation(string name)
    {
        // 上游 persistent.spec.ts:283：_ / _error 赋值与后续绑定调用留在同一次求值中，且跨求值保留。
        var runtime = RealRuntime(new FakeProcesses());
        await using var _runtime = runtime;
        var owner = new object();
        var calls = 0;
        var bindings = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["value"] = _ =>
                {
                    Interlocked.Increment(ref calls);
                    return Task.FromResult<JsonNode?>(JsonValue.Create(7));
                },
            }),
        };

        var first = await runtime.RunAsync(runtime.Resolve(Request(
            $"{name} = 42; await tools.value({{}}); {name}", owner, bindings)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(first.Error);
        Assert.Equal(42, first.Value?.GetValue<int>());
        Assert.Equal(1, calls);

        var second = await runtime.RunAsync(runtime.Resolve(Request(name, owner)))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Null(second.Error);
        Assert.Equal(42, second.Value?.GetValue<int>());
        Assert.Equal(1, calls);
    }

    private static PtcRunRequest Request(
        string program,
        object? owner = null,
        IReadOnlyList<PtcBindingNamespace>? bindings = null,
        SandboxExecutionPolicy? policy = null,
        Optional<double?> timeoutMs = default,
        AbortSignal? signal = null,
        string? cwd = null) =>
        new(program, bindings ?? [], owner, cwd, timeoutMs,
            policy ?? new SandboxExecutionPolicy(Dsh.Session.SandboxMode.DangerFullAccess, Cwd), signal);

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

    private sealed class GatedExitProcess(IPtcHostProcess inner, TaskCompletionSource cleanup, Task release) : IPtcHostProcess
    {
        public IJsonChannelTransport Control => inner.Control!;

        public int? ExitCode => inner.ExitCode;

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

        public void Terminate() => inner.Terminate();

        public async Task WaitForExitAsync()
        {
            await inner.WaitForExitAsync().ConfigureAwait(false);
            cleanup.TrySetResult();
            await release.ConfigureAwait(false);
        }
    }

    private sealed class FakeProcesses : IPtcPolicyProcesses
    {
        public List<(SandboxExecutionPolicy Policy, Func<Task> Release)> Registrations { get; } = [];

        public Action Register(SandboxExecutionPolicy policy, Func<Task> release)
        {
            Registrations.Add((policy, release));
            return () => { };
        }

        public Task WaitAsync(SessionId? sessionId) => Task.CompletedTask;
    }
}
