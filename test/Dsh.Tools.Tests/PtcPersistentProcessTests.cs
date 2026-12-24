using System.Collections.Concurrent;
using System.Threading.Channels;

using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

namespace Dsh.Tools.Tests;

/// <summary>
/// 持久 REPL 子进程服务判据（§1143，上游 <c>persistent-process.ts</c> 的 <c>runPersistentMain</c>
/// 与 <c>tests/persistent-process.spec.ts</c>）：进程环境隔离、跨求值状态保留与绑定/流捕获分离、
/// 过期异步回调不污染后续求值、前导花括号语句块、cwd 失败与输出溢出归属、并发 run 拒绝、
/// 写预算超限关通道、结束后忽略迟到输出与工具调用、未完成绑定等待拒绝、空闲停机、错误类缓存
/// 以及与宿主 <see cref="PtcPersistentKernelControl"/> 的端到端线格式联测。
/// </summary>
public sealed class PtcPersistentProcessTests
{
    private static readonly string Cwd = Path.GetFullPath(".");

    [Theory]
    [InlineData(0)]
    [InlineData(1.5)]
    [InlineData(4294967296d)]
    public async Task T2849RejectsInvalidControlLimit(double limit)
    {
        var pipe = new DuplexPipe();
        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            PtcPersistentProcess.RunPersistentMainAsync(pipe.Child, limit, State(), NoopEvaluator()));
        Assert.Contains("invalid control message limit", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T2850KeepsInjectedProcessLocalToReplWhileRunningAndAfterClose()
    {
        var state = State();
        var nativeEnvironment = state.Env;
        var nativeWrites = new List<string>();
        state = new PtcPersistentProcessState
        {
            Env = state.Env,
            Stdout = new PtcProgramStream((text, callback) => { nativeWrites.Add(text); callback?.Invoke(); return true; }),
            Stderr = new PtcProgramStream(),
            Chdir = _ => { },
        };
        var h = await Harness.CreateAsync(state, (ctx, ct) =>
        {
            Assert.Same(state, ctx.Globals["process"]);
            Assert.Same(state, ctx.Process);
            return Task.FromResult<PtcJsonValue?>(new PtcJsonNumber(ctx.Process.Env.Count));
        });

        var result = await h.RunAsync("Object.keys(process.env)");
        Assert.Equal(0, ((PtcJsonNumber)DecodeValue(result)!).Value);
        Assert.Empty(state.Env);
        Assert.Equal("/native", nativeEnvironment["PATH"]);
        Assert.False(nativeEnvironment.ContainsKey("FIXTURE_SECRET"));

        await h.CloseAsync();
        Assert.Empty(state.Env);
        Assert.Equal("/native", nativeEnvironment["PATH"]);
        // 服务结束后原生流写槽恢复原实现，不再进入已释放的日志汇。
        state.Stdout.Write("after-close");
        Assert.Contains("after-close", nativeWrites);
    }

    [Fact]
    public async Task T2851CapturesStreamsLogsAndBindingRepliesSeparatelyWhileRetainingState()
    {
        var state = State();
        var nativeEnvironment = state.Env;
        var declarations = Namespaces(("tools", ["echo"], "ToolCallError", "toolName"));
        var h = await Harness.CreateAsync(state, async (ctx, ct) =>
        {
            var count = ctx.Globals.TryGetValue("count", out var savedCount) ? (int)savedCount! : 0;
            if (ctx.Code.StartsWith("let count", StringComparison.Ordinal))
            {
                ctx.Globals["count"] = 1;
                ctx.Globals["saved"] = ctx.Namespaces["tools"]["echo"];
                return null;
            }

            if (ctx.Code.StartsWith("count++", StringComparison.Ordinal))
            {
                count++;
                ctx.Globals["count"] = count;
                ctx.Stdout.Write("raw");
                ctx.Console.Log("value", count);
                return await ctx.Namespaces["tools"]["echo"](Obj());
            }

            if (ctx.Code == "throw") throw new InvalidOperationException("failed");
            if (ctx.Code == "syntax") throw new InvalidOperationException("Unexpected token =");
            return new PtcJsonNumber(count);
        });

        await h.RunAsync("let count = 1; const saved = tools.echo;", declarations);
        var second = await h.RunAsync(
            "count++; process.stdout.write('raw'); console.log('value', count); await saved({})", declarations);
        Assert.Equal(42, ((PtcJsonNumber)DecodeValue(second)!).Value);
        Assert.Equal(["raw", "value 2"], h.SeenPayloads("log").Select(p => ((PtcJsonString)p.Entries["text"]).Value).ToArray());
        Assert.Empty(state.Env);
        Assert.Equal("/native", nativeEnvironment["PATH"]);

        var failed = await h.RunAsync("throw");
        Assert.Equal("exception", ((PtcJsonString)Failure(failed).Entries["kind"]).Value);
        Assert.Contains("failed", ((PtcJsonString)Failure(failed).Entries["message"]).Value, StringComparison.Ordinal);

        var syntax = await h.RunAsync("syntax");
        Assert.Equal("exception", ((PtcJsonString)Failure(syntax).Entries["kind"]).Value);

        var countAfter = await h.RunAsync("count");
        Assert.Equal(2, ((PtcJsonNumber)DecodeValue(countAfter)!).Value);
        await h.CloseAsync();
    }

    [Fact]
    public async Task T2852DoesNotLetOldAsynchronousExceptionFinishLaterEvaluation()
    {
        var state = State();
        var declarations = Namespaces(("tools", ["echo"], null, null));
        var h = await Harness.CreateAsync(state, async (ctx, ct) =>
        {
            if (ctx.Code == "run1")
            {
                ctx.Globals["count"] = 1;
                var pause = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ctx.Globals["resume"] = (Action)(() => pause.TrySetResult());
                var replOutput = ctx.ReplOutput;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(40).ConfigureAwait(false);
                    replOutput.Write("Error: async failure");
                });
                await pause.Task.ConfigureAwait(false);
                return new PtcJsonNumber((int)ctx.Globals["count"]!);
            }

            if (ctx.Code == "run2")
            {
                ((Action)ctx.Globals["resume"]!)();
                return await ctx.Namespaces["tools"]["echo"](Obj());
            }

            return new PtcJsonNumber((int)ctx.Globals["count"]!);
        });

        var first = await h.RunAsync("run1", declarations);
        Assert.Equal("exception", ((PtcJsonString)Failure(first).Entries["kind"]).Value);
        Assert.Contains("async failure", ((PtcJsonString)Failure(first).Entries["message"]).Value, StringComparison.Ordinal);

        var second = await h.RunAsync("run2", declarations);
        Assert.Equal(42, ((PtcJsonNumber)DecodeValue(second)!).Value);
        var third = await h.RunAsync("count", declarations);
        Assert.Equal(1, ((PtcJsonNumber)DecodeValue(third)!).Value);
        await Task.Delay(150);

        Assert.Equal(3, h.SeenPayloads("done").Count);
        Assert.Equal(3, h.DoneIds.Distinct().Count());
        await h.CloseAsync();
    }

    [Fact]
    public async Task T2853TreatsLeadingBracesAsStatementBlockWithReusableLocals()
    {
        var state = State();
        var sources = new List<string>();
        var h = await Harness.CreateAsync(state, (ctx, ct) =>
        {
            sources.Add(ctx.Source);
            if (ctx.Code.StartsWith("let count", StringComparison.Ordinal))
            {
                ctx.Globals["count"] = 0;
                return Task.FromResult<PtcJsonValue?>(null);
            }

            if (ctx.Source.StartsWith(';'))
            {
                var current = (int)ctx.Globals["count"]!;
                ctx.Globals["count"] = current + 2;
                return Task.FromResult<PtcJsonValue?>(null);
            }

            return Task.FromResult<PtcJsonValue?>(new PtcJsonObject(new Dictionary<string, PtcJsonValue>
            {
                ["count"] = new PtcJsonNumber((int)ctx.Globals["count"]!),
                ["hasLocal"] = new PtcJsonBool(ctx.Globals.ContainsKey("local")),
            }));
        });

        await h.RunAsync("let count = 0;");
        var block = "{ const local = 2; count += local; }";
        await h.RunAsync(block);
        await h.RunAsync(block);
        var inspected = DecodeValue(await h.RunAsync("({ count })")) as PtcJsonObject;

        Assert.NotNull(inspected);
        Assert.Equal(4, ((PtcJsonNumber)inspected.Entries["count"]).Value);
        Assert.False(((PtcJsonBool)inspected.Entries["hasLocal"]).Value);
        Assert.Equal("let count = 0;\n", sources[0]);
        Assert.Equal(";" + block + "\n", sources[1]);
        Assert.Equal(";" + block + "\n", sources[2]);
        Assert.Equal("({ count })\n", sources[3]);
        await h.CloseAsync();
    }

    [Fact]
    public async Task T2854ContainsDirectoryFailuresAndOutputOverflowInActiveEvaluation()
    {
        var failChdir = true;
        var state = State(chdir: directory =>
        {
            if (failChdir && directory == "/bad") throw new InvalidOperationException("directory missing");
        });
        var h = await Harness.CreateAsync(state, (ctx, ct) =>
            Task.FromResult<PtcJsonValue?>(new PtcJsonString("ok")));

        var failed = await h.RunAsync("1", cwd: "/bad");
        Assert.Equal("exception", ((PtcJsonString)Failure(failed).Entries["kind"]).Value);
        Assert.Contains("directory missing", ((PtcJsonString)Failure(failed).Entries["message"]).Value, StringComparison.Ordinal);

        failChdir = false;
        var next = await h.RunAsync("1");
        Assert.Equal("ok", ((PtcJsonString)DecodeValue(next)!).Value);
        await h.CloseAsync();

        var overflow = await Harness.CreateAsync(State(), (ctx, ct) =>
        {
            ctx.Console.Log(new string('x', 100));
            return Task.FromResult<PtcJsonValue?>(null);
        });
        await overflow.RunAsync("\"x\".repeat(100)", maxOutputBytes: 20);
        Assert.Single(overflow.SeenPayloads("output-limit"));
        var prefix = Assert.Single(overflow.SeenPayloads("log"));
        var text = ((PtcJsonString)prefix.Entries["text"]).Value;
        Assert.NotEmpty(text);
        Assert.True(text.Length < 100);
        await overflow.CloseAsync();
    }

    [Fact]
    public async Task T2855RefusesOverlappingHostEvaluationsAndSettlesTransportShutdown()
    {
        var state = State();
        var h = await Harness.CreateAsync(state, async (ctx, ct) =>
        {
            await ctx.Namespaces["tools"]["echo"](Obj());
            return new PtcJsonString("unreachable");
        });
        h.OnCall = (envelopeId, _) => h.HostSend(Obj(
            ("type", Text("run")),
            ("id", new PtcJsonNumber(envelopeId + 100)),
            ("cwd", Text("/")),
            ("data", Obj(
                ("code", Text("1")),
                ("namespaces", new PtcJsonArray([])),
                ("maxOutputBytes", new PtcJsonNumber(1000))))));

        var first = h.RunAsync("await tools.echo({})", Namespaces(("tools", ["echo"], null, null)));
        await h.MainTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(h.MainTask.IsCompletedSuccessfully);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task T2856ClosesProcessChannelWhenTerminalResultCannotFitItsWriteBudget()
    {
        var h = await Harness.CreateAsync(
            State(),
            (_, _) => Task.FromResult<PtcJsonValue?>(new PtcJsonString(new string('x', 2000))),
            limit: 1024);

        var run = h.RunAsync("\"x\".repeat(2000)", maxOutputBytes: 8000);
        await h.MainTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(h.MainTask.IsCompletedSuccessfully);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task T2857IgnoresOutputAndRejectsToolCallsFromCompletedEvaluation()
    {
        var state = State();
        var declarations = Namespaces(("tools", ["echo"], null, null));
        var h = await Harness.CreateAsync(state, (ctx, ct) =>
        {
            if (ctx.Code == "start")
            {
                var trigger = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var backgroundDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ctx.Globals["trigger"] = trigger;
                ctx.Globals["backgroundDone"] = backgroundDone;
                var captured = ctx;
                _ = trigger.Task.ContinueWith(async token =>
                {
                    try
                    {
                        captured.Console.Log("late");
                        await captured.Namespaces["tools"]["echo"](Obj()).ConfigureAwait(false);
                    }
                    catch (Exception error)
                    {
                        captured.Globals["old"] = error.Message;
                    }
                    finally
                    {
                        backgroundDone.TrySetResult();
                    }
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return Task.FromResult<PtcJsonValue?>(null);
            }

            if (ctx.Code == "trigger")
            {
                ((TaskCompletionSource)ctx.Globals["trigger"]!).TrySetResult();
                return WaitBackgroundAndReadOldAsync(ctx, cancellationToken: CancellationToken.None);
            }

            return CallEchoAsync(ctx);
        });

        await h.RunAsync("start", declarations);
        var triggered = await h.RunAsync("trigger", declarations);
        Assert.Contains("evaluation has ended", ((PtcJsonString)DecodeValue(triggered)!).Value, StringComparison.Ordinal);
        Assert.Empty(h.SeenPayloads("log"));
        Assert.Empty(h.SeenPayloads("call"));

        var result = await h.RunAsync("await tools.echo({})", declarations);
        Assert.Equal(42, ((PtcJsonNumber)DecodeValue(result)!).Value);
        var call = Assert.Single(h.SeenPayloads("call"));
        Assert.Equal(1, ((PtcJsonNumber)call.Entries["id"]).Value);
        await h.CloseAsync();
    }

    [Fact]
    public async Task T2858RejectsUnfinishedBindingWaitsWhenProgramReturns()
    {
        var state = State();
        var declarations = Namespaces(("tools", ["echo"], null, null));
        var h = await Harness.CreateAsync(state, async (ctx, ct) =>
        {
            if (ctx.Code == "start")
            {
                var rejected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                ctx.Globals["rejectedTcs"] = rejected;
                var callTask = ctx.Namespaces["tools"]["echo"](Obj());
                _ = callTask.ContinueWith(
                    task => rejected.TrySetResult(task.Exception?.GetBaseException().Message ?? string.Empty),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                return null;
            }

            return new PtcJsonString(await ((TaskCompletionSource<string>)ctx.Globals["rejectedTcs"]!).Task);
        });
        h.OnCall = (_, _) => { };

        await h.RunAsync("start", declarations);
        var result = await h.RunAsync("rejected", declarations);
        Assert.Contains("ended before the binding completed", ((PtcJsonString)DecodeValue(result)!).Value, StringComparison.Ordinal);
        await h.CloseAsync();
    }

    [Fact]
    public async Task T2859ShutsDownIdleReplWithoutCreatingAnEvaluation()
    {
        var h = await Harness.CreateAsync(State(), (_, _) => Task.FromResult<PtcJsonValue?>(null));
        await h.CloseAsync();
        Assert.Empty(h.SeenPayloads("done"));
        Assert.True(h.MainTask.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task T2860CachesBindingErrorClassesAndWrapsBindingRejections()
    {
        PtcPersistentEvaluationContext? lastContext = null;
        var withErrorClass = Namespaces(("tools", ["echo"], "ToolCallError", "toolName"));
        var changedProp = Namespaces(("tools", ["echo"], "ToolCallError", "memberTool"));
        var withoutErrorClass = Namespaces(("tools", ["echo"], null, null));
        var h = await Harness.CreateAsync(State(), async (ctx, ct) =>
        {
            lastContext = ctx;
            try
            {
                await ctx.Namespaces["tools"]["echo"](Obj());
                return new PtcJsonString("unexpected-success");
            }
            catch (PtcBindingCallException error)
            {
                return Obj(
                    ("kind", Text("typed")),
                    ("prop", Text(error.MemberNameProperty)),
                    ("message", Text(error.Message)));
            }
            catch (InvalidOperationException error)
            {
                return Obj(("kind", Text("plain")), ("message", Text(error.Message)));
            }
        });
        h.OnCall = (_, payload) => h.HostSend(Obj(
            ("type", Text("reply")),
            ("id", payload.Entries["id"]),
            ("ok", new PtcJsonBool(false)),
            ("message", Text("boom"))));

        var first = await h.RunAsync("tools.echo({})", withErrorClass);
        Assert.NotNull(lastContext);
        var ctor1 = lastContext.Globals["ToolCallError"];
        var firstValue = DecodeValue(first) as PtcJsonObject;
        Assert.NotNull(firstValue);
        Assert.Equal("typed", ((PtcJsonString)firstValue.Entries["kind"]).Value);
        Assert.Contains("boom", ((PtcJsonString)firstValue.Entries["message"]).Value, StringComparison.Ordinal);

        await h.RunAsync("tools.echo({})", withErrorClass);
        Assert.Same(ctor1, lastContext.Globals["ToolCallError"]);

        var changed = await h.RunAsync("tools.echo({})", changedProp);
        Assert.NotSame(ctor1, lastContext.Globals["ToolCallError"]);
        Assert.Equal("memberTool", ((PtcJsonString)(DecodeValue(changed) as PtcJsonObject)!.Entries["prop"]).Value);

        var plain = await h.RunAsync("tools.echo({})", withoutErrorClass);
        Assert.Equal("plain", ((PtcJsonString)(DecodeValue(plain) as PtcJsonObject)!.Entries["kind"]).Value);
        await h.CloseAsync();
    }

    [Fact]
    public async Task T2861InteroperatesWithHostPersistentKernelControlEndToEnd()
    {
        var pipe = new DuplexPipe();
        PtcPersistentKernelControl control = null!;
        var hostChannel = new JsonChannel(
            pipe.Host,
            1024 * 1024,
            (raw, bytes) => control.HandleFrame(raw, bytes),
            (error, kind) => control.ChannelFailure(error, kind));

        control = new PtcPersistentKernelControl(new PtcPersistentKernelControlOptions(
            new PtcNodeConfig
            {
                ExecutionMode = PtcExecutionMode.PersistentInMemory,
                MaxOutputBytes = 4096,
                MaxMessageBytes = 1024 * 1024,
                MaxPendingCalls = 8,
                GraceMs = 200,
                TimeoutMs = 5000,
                MaxTimeoutMs = 60_000,
            },
            frame => hostChannel.SendAsync(frame),
            failure =>
            {
                if (failure is not null) hostChannel.Close();
                return Task.FromResult(true);
            },
            YieldFrames: () => Task.CompletedTask));

        var main = PtcPersistentProcess.RunPersistentMainAsync(
            pipe.Child,
            1024 * 1024,
            State(),
            new DelegateEvaluator(async (ctx, ct) => ctx.Code switch
            {
                "set" => Save(ctx, 20),
                "get" => new PtcJsonNumber((int)ctx.Globals["n"]! + 1),
                "bind" => await ctx.Namespaces["tools"]["test"](new PtcJsonString("ping")),
                _ => null,
            }));

        var bindings = new Dictionary<string, IReadOnlyDictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>>(StringComparer.Ordinal)
        {
            ["tools"] = new Dictionary<string, Func<PtcJsonValue, Task<PtcJsonValue?>>>(StringComparer.Ordinal)
            {
                ["test"] = args => Task.FromResult<PtcJsonValue?>(new PtcJsonString("pong:" + ((PtcJsonString)args).Value)),
            },
        };
        var bindingNamespaces = new[]
        {
            new PtcBindingNamespace("tools", new Dictionary<string, PtcBindingFunction>(StringComparer.Ordinal)
            {
                ["test"] = _ => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(null),
            }),
        };
        var policy = new SandboxExecutionPolicy(SandboxMode.ReadOnly, Cwd);

        try
        {
            var first = await control.BeginAsync(
                new PtcRunSpec(new PtcRunRequest("set", bindingNamespaces, null, Cwd, default, policy, null), Cwd, 5000),
                "set", bindings).WaitAsync(TimeSpan.FromSeconds(10));
            var second = await control.BeginAsync(
                new PtcRunSpec(new PtcRunRequest("get", bindingNamespaces, null, Cwd, default, policy, null), Cwd, 5000),
                "get", bindings).WaitAsync(TimeSpan.FromSeconds(10));
            var third = await control.BeginAsync(
                new PtcRunSpec(new PtcRunRequest("bind", bindingNamespaces, null, Cwd, default, policy, null), Cwd, 5000),
                "bind", bindings).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Null(first.Error);
            Assert.Equal("set-ok", first.Value?.GetValue<string>());
            Assert.Null(second.Error);
            Assert.Equal(21, second.Value?.GetValue<double>());
            Assert.Null(third.Error);
            Assert.Equal("pong:ping", third.Value?.GetValue<string>());
        }
        finally
        {
            hostChannel.Close();
            await main.WaitAsync(TimeSpan.FromSeconds(5));
        }

        static PtcJsonValue? Save(PtcPersistentEvaluationContext ctx, int value)
        {
            ctx.Globals["n"] = value;
            return new PtcJsonString("set-ok");
        }
    }

    private static async Task<PtcJsonValue?> WaitBackgroundAndReadOldAsync(
        PtcPersistentEvaluationContext ctx,
        CancellationToken cancellationToken)
    {
        await ((TaskCompletionSource)ctx.Globals["backgroundDone"]!).Task.WaitAsync(cancellationToken);
        return new PtcJsonString((string)ctx.Globals["old"]!);
    }

    private static IPtcPersistentReplEvaluator NoopEvaluator() =>
        new DelegateEvaluator((_, _) => Task.FromResult<PtcJsonValue?>(null));

    private static async Task<PtcJsonValue?> CallEchoAsync(PtcPersistentEvaluationContext ctx) =>
        await ctx.Namespaces["tools"]["echo"](Obj());

    private static PtcJsonValue? DecodeValue(PtcJsonObject done) =>
        done.Entries.TryGetValue("value", out var wire) ? PtcJsonWireCodec.Decode(wire) : null;

    private static PtcJsonObject Failure(PtcJsonObject done) =>
        (PtcJsonObject)done.Entries["error"];

    private static PtcPersistentProcessState State(Action<string>? chdir = null) => new()
    {
        Env = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["FIXTURE_SECRET"] = "test",
            ["PATH"] = "/native",
        },
        Stdout = new PtcProgramStream(),
        Stderr = new PtcProgramStream(),
        Chdir = chdir ?? (_ => { }),
    };

    private static PtcJsonArray Namespaces(params (string Global, string[] Names, string? ErrorName, string? Prop)[] items)
    {
        var list = new List<PtcJsonValue>();
        foreach (var (global, names, errorName, prop) in items)
        {
            var map = new Dictionary<string, PtcJsonValue>(StringComparer.Ordinal)
            {
                ["global"] = Text(global),
                ["names"] = new PtcJsonArray(names.Select(name => (PtcJsonValue)Text(name)).ToArray()),
            };
            if (errorName is not null && prop is not null)
            {
                map["errorClass"] = Obj(("name", Text(errorName)), ("memberNameProperty", Text(prop)));
            }

            list.Add(new PtcJsonObject(map));
        }

        return new PtcJsonArray(list.ToArray());
    }

    private static PtcJsonString Text(string value) => new(value);

    private static PtcJsonObject Obj(params (string Key, PtcJsonValue Value)[] entries) =>
        new(entries.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal));

    private sealed class DelegateEvaluator(Func<PtcPersistentEvaluationContext, CancellationToken, Task<PtcJsonValue?>> fn)
        : IPtcPersistentReplEvaluator
    {
        public Task<PtcJsonValue?> EvaluateAsync(PtcPersistentEvaluationContext context, CancellationToken cancellationToken) =>
            fn(context, cancellationToken);
    }

    private sealed class DuplexPipe
    {
        public DuplexPipe()
        {
            Child = new DuplexTransport();
            Host = new DuplexTransport();
            Child.Peer = Host;
            Host.Peer = Child;
            _ = Child.PumpAsync();
            _ = Host.PumpAsync();
        }

        public DuplexTransport Child { get; }

        public DuplexTransport Host { get; }
    }

    private sealed class DuplexTransport : IJsonChannelTransport
    {
        private readonly Channel<byte[]> _incoming = Channel.CreateUnbounded<byte[]>();
        private readonly object _gate = new();
        private IJsonChannelSink? _sink;
        private int _destroyed;

        public DuplexTransport Peer { get; set; } = null!;

        public void Attach(IJsonChannelSink sink)
        {
            lock (_gate) _sink = sink;
        }

        public void Detach()
        {
            lock (_gate) _sink = null;
        }

        public Task WriteAsync(ReadOnlyMemory<byte> frame)
        {
            if (Volatile.Read(ref _destroyed) != 0)
            {
                return Task.FromException(new IOException("transport is closed"));
            }

            Peer._incoming.Writer.TryWrite(frame.ToArray());
            return Task.CompletedTask;
        }

        public void Destroy()
        {
            if (Interlocked.Exchange(ref _destroyed, 1) != 0) return;
            _incoming.Writer.TryComplete();
            Peer._incoming.Writer.TryComplete();
        }

        public async Task PumpAsync()
        {
            await foreach (var bytes in _incoming.Reader.ReadAllAsync())
            {
                IJsonChannelSink? sink;
                lock (_gate) sink = _sink;
                sink?.OnData(bytes);
            }

            IJsonChannelSink? finalSink;
            lock (_gate) finalSink = _sink;
            finalSink?.OnEnd();
        }
    }

    private sealed class Harness
    {
        private readonly JsonChannel _peer;
        private readonly ConcurrentDictionary<long, TaskCompletionSource<PtcJsonObject>> _pending = new();
        private readonly List<(long EnvelopeId, PtcJsonObject Payload)> _seen = [];
        private readonly object _gate = new();
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _sequence;

        private Harness(
            PtcPersistentProcessState state,
            Func<PtcPersistentEvaluationContext, CancellationToken, Task<PtcJsonValue?>> evaluator,
            double limit)
        {
            State = state;
            var pipe = new DuplexPipe();
            _peer = new JsonChannel(pipe.Host, (int)limit, OnPeerFrame, OnPeerFailure);
            MainTask = PtcPersistentProcess.RunPersistentMainAsync(
                pipe.Child, limit, state, new DelegateEvaluator(evaluator));
        }

        public PtcPersistentProcessState State { get; }

        public Task MainTask { get; }

        public Action<long, PtcJsonObject>? OnCall { get; set; }

        public static async Task<Harness> CreateAsync(
            PtcPersistentProcessState state,
            Func<PtcPersistentEvaluationContext, CancellationToken, Task<PtcJsonValue?>> evaluator,
            double limit = 4096)
        {
            var harness = new Harness(state, evaluator, limit);
            await harness._ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return harness;
        }

        public void HostSend(PtcJsonValue frame) => _ = _peer.SendAsync(frame);

        public async Task<PtcJsonObject> RunAsync(
            string code,
            PtcJsonArray? namespaces = null,
            double maxOutputBytes = 1024,
            string cwd = "/")
        {
            var id = Interlocked.Increment(ref _sequence);
            var completion = new TaskCompletionSource<PtcJsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = completion;
            await _peer.SendAsync(Obj(
                ("type", Text("run")),
                ("id", new PtcJsonNumber(id)),
                ("cwd", Text(cwd)),
                ("data", Obj(
                    ("code", Text(code)),
                    ("namespaces", namespaces ?? new PtcJsonArray([])),
                    ("maxOutputBytes", new PtcJsonNumber(maxOutputBytes)))))).ConfigureAwait(false);
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }

        public List<PtcJsonObject> SeenPayloads(string type)
        {
            lock (_gate) return _seen.Where(entry => IsType(entry.Payload, type)).Select(entry => entry.Payload).ToList();
        }

        public List<long> DoneIds
        {
            get { lock (_gate) return _seen.Where(entry => IsType(entry.Payload, "done")).Select(entry => entry.EnvelopeId).ToList(); }
        }

        public async Task CloseAsync()
        {
            _peer.Close();
            CancelPending();
            await MainTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }

        private static bool IsType(PtcJsonObject obj, string type) =>
            obj.Entries.TryGetValue("type", out var value) && value is PtcJsonString { Value: var found } && found == type;

        private void OnPeerFrame(PtcJsonValue raw, int bytes)
        {
            if (raw is not PtcJsonObject obj) return;
            if (IsType(obj, "ready"))
            {
                _ready.TrySetResult();
                return;
            }

            if (!obj.Entries.TryGetValue("id", out var idValue) || idValue is not PtcJsonNumber { Value: var idNumber } ||
                !obj.Entries.TryGetValue("payload", out var payloadValue) || payloadValue is not PtcJsonObject payload)
            {
                return;
            }

            var id = (long)idNumber;
            lock (_gate) _seen.Add((id, payload));

            if (IsType(payload, "done") && _pending.TryRemove(id, out var completion))
            {
                completion.TrySetResult(payload);
            }

            if (IsType(payload, "call"))
            {
                if (OnCall is { } handler)
                {
                    handler(id, payload);
                }
                else
                {
                    HostSend(Obj(
                        ("type", Text("reply")),
                        ("id", payload.Entries["id"]),
                        ("ok", new PtcJsonBool(true)),
                        ("value", new PtcJsonArray(PtcJsonWireCodec.Encode(new PtcJsonNumber(42)).ToArray()))));
                }
            }
        }

        private void OnPeerFailure(Exception error, JsonChannelFailureKind kind) => CancelPending();

        private void CancelPending()
        {
            foreach (var pair in _pending.ToArray())
            {
                if (_pending.TryRemove(pair.Key, out var completion)) completion.TrySetCanceled();
            }
        }
    }
}
