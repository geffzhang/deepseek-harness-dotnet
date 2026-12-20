namespace Dsh.Acp.Tests;

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.SystemPrompt;

/// <summary>
/// §1076 判据：把真 JSONL 持久化后端接进 ACP 最小链后，resume 端到端走通——
/// 新建会话经工厂落盘，关闭释放写所有权后，恢复经真后端从盘上读回日志，
/// 组合期从恢复出的请求头重建选择、把声明的 MCP 服务挂进 agent 作用域，并把恢复的
/// 选择写回共享 ref（桥的 <c>AcpModelControl.SelectionRef</c>）。
/// </summary>
public sealed class AcpResumeEndToEndTests
{
    /// <summary>可读可写的输入流：按阶段 Feed，等待响应期间不断连。</summary>
    private sealed class StagedInputStream : Stream
    {
        private readonly Channel<byte[]> _chunks = Channel.CreateUnbounded<byte[]>();
        private byte[]? _current;
        private int _offset;

        public void Feed(string text) => _chunks.Writer.TryWrite(Encoding.UTF8.GetBytes(text));

        public void Finish() => _chunks.Writer.TryComplete();

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            while (true)
            {
                if (_current is { } current && _offset < current.Length)
                {
                    var count = Math.Min(buffer.Length, current.Length - _offset);
                    current.AsMemory(_offset, count).CopyTo(buffer);
                    _offset += count;
                    return count;
                }

                if (!await _chunks.Reader.WaitToReadAsync(cancellationToken))
                {
                    return 0;
                }

                _current = await _chunks.Reader.ReadAsync(cancellationToken);
                _offset = 0;
            }
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static UserMessageEvent UserMessage(string text) =>
        new(Messages.CreateUserMessage([new TextBlock(text)])) { SurfaceOp = SurfaceOp.Append };

    private static async Task<JsonObject> WaitForResponseAsync(MemoryStream output, string id)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var frame = Encoding.UTF8.GetString(output.ToArray())
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(chunk => JsonNode.Parse(chunk)!.AsObject())
                .FirstOrDefault(candidate => candidate["id"]?.GetValue<string>() == id);
            if (frame is not null)
            {
                return frame;
            }

            await Task.Delay(5);
        }

        throw new TimeoutException($"no response frame for {id}");
    }

    private static async Task<JsonObject> SendAsync(
        Stream input,
        MemoryStream output,
        string id,
        string method,
        JsonObject parameters)
    {
        var frame = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        };
        ((StagedInputStream)input).Feed(frame.ToJsonString() + "\n");
        return await WaitForResponseAsync(output, id);
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "dsh-acp-resume-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static AcpModelCatalog SingleRouteCatalog(string provider, string model) => new(
        () => [new LlmProviderInfo(provider, provider)],
        id => new ValueTask<IReadOnlyList<LlmModelInfo>>(
            id == provider
                ? [new LlmModelInfo { Provider = provider, Id = model, Name = model }]
                : []),
        (selection, _) => new ValueTask<LlmCallConfig>(new LlmCallConfig
        {
            Provider = selection.Provider,
            Model = selection.Model,
            ReasoningEffort = selection.ReasoningEffort,
        }),
        (p, m, _) => new ValueTask<LlmResolvedModelInfo>(
            new LlmResolvedModelInfo { Provider = p, Id = m, Name = m }));

    private static async Task<LlmCallConfig> RoutedRequestAsync(IAgent agent, LlmCallConfig seed)
    {
        var prompt = agent.Ctx.Get<SystemPrompt>(SystemPrompt.ServiceName)
            ?? throw new InvalidOperationException("agent ctx lost systemPrompt service");
        _ = prompt.Assemble(new AssembleContext { Scope = agent, Agent = agent });
        return await AgentEvents.For(agent.Ctx, agent).RequestAsync(
            1, 0, CancellationToken.None, () => Task.FromResult(seed));
    }

    private static List<JsonObject> Frames(byte[] bytes) =>
        Encoding.UTF8.GetString(bytes)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(chunk => JsonNode.Parse(chunk)!.AsObject())
            .ToList();

    /// <summary>
    /// 冷恢复：生命期 1 经真工厂建会话、追加一条已落盘的请求头并 flush/关闭；
    /// 生命期 2 用全新 <see cref="Context"/> 重挂同一会话根，经 <see cref="AcpCliHost.WireFactory"/>
    /// 的 resume 调用点从磁盘恢复。组合期必须：
    /// ① 从恢复出的日志头重建路由（覆盖部署兜底）；
    /// ② 把这路由写进传进来的共享 ref；
    /// ③ 装进 agent 作用域，使该 agent 的下一次请求走恢复出的路由；
    /// ④ 把声明的 MCP 服务挂到恢复出的 agent 作用域。
    /// </summary>
    [Fact]
    public async Task ColdResumeRestoresHeaderSelectionAndMountsMcpIntoAgentScope()
    {
        var root = CreateTempDirectory();
        var cwd = Path.GetTempPath();
        try
        {
            // 生命期 1：真工厂建会话、落一条请求头、flush、释放写所有权。
            var ctx1 = new Context();
            try
            {
                _ = await AgentFactoryBootstrap.InstallAsync(ctx1, root);
                var sessions1 = ctx1.Get<SessionStore>(SessionStore.ServiceName)!;
                var agents1 = ctx1.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
                var wired1 = AcpCliHost.WireFactory(new AcpProcessHostOptions(), ctx1, agents1);
                var shared1 = new ModelSelectionRef
                {
                    Current = new ModelSelection { Provider = "profile-provider", Model = "profile-model" },
                };
                var created = await wired1.AgentCreator!(
                    "resume-e2e",
                    cwd,
                    new AgentOptions { Provider = "profile-provider", Model = "profile-model" },
                    [],
                    shared1);
                Assert.NotNull(created);

                var live = sessions1.Get(new SessionId("resume-e2e"));
                Assert.NotNull(live);
                live!.Append(new TurnStartEvent(1));
                live.Append(UserMessage("hello"));
                live.Append(new RequestHeaderEvent(
                    new EpochHeader
                    {
                        Config = new LlmCallConfig
                        {
                            Provider = "logged-provider",
                            Model = "logged-model",
                            ReasoningEffort = new ReasoningEffortId("high"),
                        },
                    },
                    RequestHeaderReason.Initial));
                live.Append(new TurnEndEvent(1, new CompletedTurnEnd()));
                Assert.True(await sessions1.FlushAsync(live));
                await created!.DisposeAsync();
            }
            finally
            {
                await ctx1.Fiber.DisposeAsync();
            }

            Assert.NotEmpty(Directory.GetFiles(root, "*.jsonl", SearchOption.AllDirectories));

            // 生命期 2：全新上下文重挂同一会话根（等价重启后的进程），从盘上恢复。
            var ctx2 = new Context();
            try
            {
                _ = await AgentFactoryBootstrap.InstallAsync(ctx2, root);
                var agents2 = ctx2.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
                Context? mountedCtx = null;
                AcpMcpClientConfig? mountedConfig = null;
                var wired2 = AcpCliHost.WireFactory(
                    new AcpProcessHostOptions(McpPlugin: (agentCtx, config) =>
                    {
                        mountedCtx = agentCtx;
                        mountedConfig = config;
                        return default;
                    }),
                    ctx2,
                    agents2);
                var control2 = new AcpModelControl(
                    SingleRouteCatalog("profile-provider", "profile-model"),
                    new ModelSelection { Provider = "profile-provider", Model = "profile-model" });
                Assert.Equal("profile-provider", control2.Selection.Current?.Provider);
                var mcpServers = new AcpMcpServer[]
                {
                    new AcpMcpStdioServer(
                        "resume-fixture", Environment.ProcessPath!, new[] { "resume.js" }, []),
                };

                var resumed = await wired2.AgentResumer!(
                    "resume-e2e",
                    cwd,
                    new AgentOptions { Provider = "profile-provider", Model = "profile-model" },
                    mcpServers,
                    control2.SelectionRef);
                Assert.NotNull(resumed);
                var agent = agents2.Get(new SessionId("resume-e2e"));
                Assert.NotNull(agent);

                // ① 日志头从磁盘读回。
                var header = agent!.Session.RequestHeader();
                Assert.NotNull(header);
                Assert.Equal("logged-provider", header!.Config.Provider);
                Assert.Equal("logged-model", header.Config.Model);
                Assert.Equal("high", header.Config.ReasoningEffort?.Value);

                // ② 恢复的选择写回共享 ref（遮挡部署兜底），控制器的快照与配置投影跟着观察同一份。
                Assert.NotNull(control2.Selection.Current);
                Assert.Equal("logged-provider", control2.Selection.Current!.Provider);
                Assert.Equal("logged-model", control2.Selection.Current.Model);
                Assert.Equal("high", control2.Selection.Current.ReasoningEffort?.Value);
                var snapshot = control2.Snapshot();
                Assert.NotNull(snapshot);
                Assert.Equal("logged-provider", snapshot!.Provider);
                Assert.Equal("logged-model", snapshot.Model);
                var modelOption = Assert.IsType<AcpModelConfigOption>(
                    Assert.Single(await control2.OptionsAsync()));
                Assert.Equal("[\"logged-provider\",\"logged-model\"]", modelOption.CurrentValue);

                // 恢复后的首回合钉住再释放，仍回到恢复出的路由（不是部署兜底）。
                control2.PinTurn(1, new ModelSelection { Provider = "pinned", Model = "pinned" });
                control2.ReleaseTurn(1);
                Assert.Equal("logged-provider", control2.Selection.Current?.Provider);

                // ③ 装进作用域后的下一次请求走恢复出的路由（不是部署兜底、也不是 seed）。
                var routed = await RoutedRequestAsync(
                    agent, new LlmCallConfig { Provider = "seed", Model = "seed" });
                Assert.Equal("logged-provider", routed.Provider);
                Assert.Equal("logged-model", routed.Model);
                Assert.Equal("high", routed.ReasoningEffort?.Value);

                // ④ 声明的 MCP 服务挂到恢复代理的作用域。
                Assert.Same(agent.Ctx, mountedCtx);
                var stdio = Assert.IsType<AcpMcpStdioConfig>(mountedConfig);
                Assert.Equal("resume-fixture", stdio.ServerName);
                Assert.Equal(Environment.ProcessPath, stdio.Command);
                Assert.Equal("resume.js", Assert.Single(stdio.Args));
                Assert.Equal(cwd, stdio.Cwd);

                await resumed!.DisposeAsync();
            }
            finally
            {
                await ctx2.Fiber.DisposeAsync();
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    /// <summary>
    /// RPC 全链：同一宿主里 <c>session/new → session/close → session/resume</c>。
    /// close 先 flush 再释放代理句柄（写所有权归还），resume 经真后端从盘上读回并重新发布代理：
    /// 无日志头时选择退回 profile 兜底并装进作用域，resume 请求里声明的 MCP 服务挂在
    /// 恢复出的 agent 作用域上（new 请求未声明，挂载只可能来自 resume 的组合期）。
    /// </summary>
    [Fact]
    public async Task CliHostCloseThenResumeRestoresFromTheRealBackend()
    {
        var ctx = new Context();
        var root = CreateTempDirectory();
        var cwd = Path.GetTempPath();
        var profile = AcpProfileConfig.Create(provider: "profile-provider", model: "profile-model");
        var mounted = new List<Context>();
        AcpMcpClientConfig? mountedConfig = null;
        var input = new StagedInputStream();
        var output = new MemoryStream();
        var run = AcpCliHost.RunAsync(
            ctx,
            input,
            output,
            new AcpProcessHostOptions(
                ProfileConfig: profile,
                ModelCatalog: SingleRouteCatalog("profile-provider", "profile-model"),
                McpPlugin: (agentCtx, config) =>
                {
                    mounted.Add(agentCtx);
                    mountedConfig = config;
                    return default;
                }),
            installAgentFactory: true,
            sessionsRoot: root);
        try
        {
            var created = await SendAsync(
                input,
                output,
                "new",
                "session/new",
                new JsonObject { ["cwd"] = cwd });
            Assert.True(created["error"] is null, created["error"]?.ToJsonString());
            Assert.Equal("sess_000001", created["result"]!["sessionId"]!.GetValue<string>());

            var closed = await SendAsync(
                input,
                output,
                "close",
                "session/close",
                new JsonObject { ["sessionId"] = "sess_000001" });
            Assert.True(closed["error"] is null, closed["error"]?.ToJsonString());
            Assert.NotNull(closed["result"]);

            var resumed = await SendAsync(
                input,
                output,
                "resume",
                "session/resume",
                new JsonObject
                {
                    ["sessionId"] = "sess_000001",
                    ["cwd"] = cwd,
                    ["mcpServers"] = new JsonArray(new JsonObject
                    {
                        ["name"] = "fixture",
                        ["command"] = Environment.ProcessPath!,
                        ["args"] = new JsonArray("resume.js"),
                    }),
                });
            Assert.True(resumed["error"] is null, resumed["error"]?.ToJsonString());
            Assert.NotNull(resumed["result"]!["configOptions"]);

            input.Finish();
            var code = await run.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(0, code);

            // 真 JSONL 后端确实落了盘。
            Assert.NotEmpty(Directory.GetFiles(root, "*.jsonl", SearchOption.AllDirectories));

            // resume 从盘上重新发布了代理，且 MCP 挂载只发生在 resume 的组合期。
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var agent = agents.Get(new SessionId("sess_000001"));
            Assert.NotNull(agent);
            var mountedCtx = Assert.Single(mounted);
            Assert.Same(agent!.Ctx, mountedCtx);
            var stdio = Assert.IsType<AcpMcpStdioConfig>(mountedConfig);
            Assert.Equal("fixture", stdio.ServerName);
            Assert.Equal("resume.js", Assert.Single(stdio.Args));
            Assert.Equal(cwd, stdio.Cwd);

            // 日志里没有请求头：恢复的选择退回 profile 兜底并装进 agent 作用域。
            var routed = await RoutedRequestAsync(
                agent, new LlmCallConfig { Provider = "seed", Model = "seed" });
            Assert.Equal("profile-provider", routed.Provider);
            Assert.Equal("profile-model", routed.Model);
        }
        finally
        {
            input.Finish();
            try
            {
                await ctx.Fiber.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (TimeoutException)
            {
                // 输入结束信号被吞（如流不吐 End）时宿主收不了尾：让判据按失败收场而不是卡死整轮测试。
            }

            TryDelete(root);
        }
    }

    /// <summary>
    /// §1077 判据：跨进程（全新 Context / 空注册表）的 <c>session/resume</c> 能通过入口门。
    /// 生命期 1 经真 RPC 链 <c>session/new → session/close</c> 把会话落到真 JSONL 后端；
    /// 生命期 2 用全新 Context 重挂同一会话根：桥内注册表为空、内存没有这条头，门必须经
    /// <see cref="SessionPersistence.StatAsync"/> 从盘上取回头（并把头补登记进注册表，
    /// 后续占用才成立），resume 成功且代理从盘上重新发布。
    /// </summary>
    [Fact]
    public async Task ColdContextResumeReadsTheHeaderFromTheRealPersistenceBackend()
    {
        var root = CreateTempDirectory();
        var cwd = Path.GetTempPath();
        var profile = AcpProfileConfig.Create(provider: "profile-provider", model: "profile-model");
        try
        {
            // 生命期 1：真 RPC 链建会话并 close（flush 后落盘）。
            var ctx1 = new Context();
            var input1 = new StagedInputStream();
            var output1 = new MemoryStream();
            var run1 = AcpCliHost.RunAsync(
                ctx1,
                input1,
                output1,
                new AcpProcessHostOptions(
                    ProfileConfig: profile,
                    ModelCatalog: SingleRouteCatalog("profile-provider", "profile-model")),
                installAgentFactory: true,
                sessionsRoot: root);
            try
            {
                var created = await SendAsync(
                    input1, output1, "new", "session/new", new JsonObject { ["cwd"] = cwd });
                Assert.True(created["error"] is null, created["error"]?.ToJsonString());
                Assert.Equal("sess_000001", created["result"]!["sessionId"]!.GetValue<string>());

                var closed = await SendAsync(
                    input1, output1, "close", "session/close",
                    new JsonObject { ["sessionId"] = "sess_000001" });
                Assert.True(closed["error"] is null, closed["error"]?.ToJsonString());

                input1.Finish();
                Assert.Equal(0, await run1.WaitAsync(TimeSpan.FromSeconds(20)));
            }
            finally
            {
                input1.Finish();
                try
                {
                    await ctx1.Fiber.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch (TimeoutException)
                {
                }
            }

            Assert.NotEmpty(Directory.GetFiles(root, "*.jsonl", SearchOption.AllDirectories));

            // 生命期 2：全新 Context（等价重启后的进程），新桥注册表为空。
            var ctx2 = new Context();
            var input2 = new StagedInputStream();
            var output2 = new MemoryStream();
            var run2 = AcpCliHost.RunAsync(
                ctx2,
                input2,
                output2,
                new AcpProcessHostOptions(
                    ProfileConfig: profile,
                    ModelCatalog: SingleRouteCatalog("profile-provider", "profile-model")),
                installAgentFactory: true,
                sessionsRoot: root);
            try
            {
                var resumed = await SendAsync(
                    input2, output2, "resume", "session/resume",
                    new JsonObject { ["sessionId"] = "sess_000001", ["cwd"] = cwd });
                Assert.True(resumed["error"] is null, resumed["error"]?.ToJsonString());
                Assert.NotEmpty(resumed["result"]!["configOptions"]!.AsArray());

                input2.Finish();
                Assert.Equal(0, await run2.WaitAsync(TimeSpan.FromSeconds(20)));

                var agents2 = ctx2.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
                Assert.NotNull(agents2.Get(new SessionId("sess_000001")));
            }
            finally
            {
                input2.Finish();
                try
                {
                    await ctx2.Fiber.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch (TimeoutException)
                {
                }
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    /// <summary>
    /// §1077 判据：冷进程的门对盘上头沿用上游 <c>index.ts:245-256</c> 的三条拒绝：
    /// 不存在、子代理（<c>origin === 'subagent'</c>）、fork 血缘（<c>parentSession</c> 非空）
    /// 都报 <c>session is not resumable</c>；cwd 不匹配报 <c>session cwd does not match</c>。
    /// </summary>
    [Fact]
    public async Task ColdContextResumeGateRejectsNonResumablePersistedHeaders()
    {
        var root = CreateTempDirectory();
        var cwd = Path.GetTempPath();
        var other = Path.Combine(cwd, "cold-resume-other");
        try
        {
            var ctx1 = new Context();
            try
            {
                _ = await AgentFactoryBootstrap.InstallAsync(ctx1, root);
                var persistence = ctx1.Get<SessionPersistence>(SessionPersistence.ServiceName)!;
                await WritePersistedHeaderAsync(persistence, new SessionHeader
                {
                    Id = new SessionId("cold-subagent"),
                    CreatedAt = 10,
                    Cwd = cwd,
                    IsSeeded = false,
                    IsSubagentOrigin = true,
                });
                await WritePersistedHeaderAsync(
                    persistence,
                    new SessionHeader
                    {
                        Id = new SessionId("cold-fork"),
                        CreatedAt = 11,
                        Cwd = cwd,
                        IsSeeded = true,
                        ParentSession = new SessionId("cold-top"),
                    },
                    new SessionLogOffset(0));
                await WritePersistedHeaderAsync(persistence, new SessionHeader
                {
                    Id = new SessionId("cold-other"),
                    CreatedAt = 12,
                    Cwd = cwd,
                    IsSeeded = false,
                });
            }
            finally
            {
                await ctx1.Fiber.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }

            var ctx2 = new Context();
            var input2 = new StagedInputStream();
            var output2 = new MemoryStream();
            var run2 = AcpCliHost.RunAsync(
                ctx2,
                input2,
                output2,
                options: null,
                installAgentFactory: true,
                sessionsRoot: root);
            try
            {
                var missing = await SendAsync(
                    input2, output2, "r1", "session/resume",
                    new JsonObject { ["sessionId"] = "missing", ["cwd"] = cwd });
                AssertInvalidParams(missing, "session is not resumable: missing");

                var subagent = await SendAsync(
                    input2, output2, "r2", "session/resume",
                    new JsonObject { ["sessionId"] = "cold-subagent", ["cwd"] = cwd });
                AssertInvalidParams(subagent, "session is not resumable: cold-subagent");

                var fork = await SendAsync(
                    input2, output2, "r3", "session/resume",
                    new JsonObject { ["sessionId"] = "cold-fork", ["cwd"] = cwd });
                AssertInvalidParams(fork, "session is not resumable: cold-fork");

                var mismatch = await SendAsync(
                    input2, output2, "r4", "session/resume",
                    new JsonObject { ["sessionId"] = "cold-other", ["cwd"] = other });
                AssertInvalidParams(mismatch, $"session cwd does not match: {other}");

                input2.Finish();
                Assert.Equal(0, await run2.WaitAsync(TimeSpan.FromSeconds(20)));
            }
            finally
            {
                input2.Finish();
                try
                {
                    await ctx2.Fiber.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch (TimeoutException)
                {
                }
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    /// <summary>
    /// §1096：<c>AcpSession.ResumeAsync(..., signal)</c> 把请求取消桥成
    /// <c>ResumeAgentOptions.Signal</c>：已取消的请求在装载持久化前就中止恢复、不发布代理
    /// （上游 <c>AcpSession.resume</c> → <c>ctx.agents.resume({ signal })</c>）。
    /// </summary>
    [Fact]
    public async Task ResumeForwardsPreCancelledRequestTokenToAgentResumeSignal()
    {
        var root = CreateTempDirectory();
        var cwd = Path.GetTempPath();
        try
        {
            var ctx = new Context();
            try
            {
                _ = await AgentFactoryBootstrap.InstallAsync(ctx, root);
                var persistence = ctx.Get<SessionPersistence>(SessionPersistence.ServiceName)!;
                await WritePersistedHeaderAsync(persistence, new SessionHeader
                {
                    Id = new SessionId("resume-cancel-signal"),
                    CreatedAt = 10,
                    Cwd = cwd,
                    IsSeeded = false,
                });
                var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
                using var cts = new CancellationTokenSource();
                cts.Cancel();

                var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => AcpSession.ResumeAsync(
                        ctx, agents, "resume-cancel-signal", cwd,
                        new AgentOptions { Provider = "p", Model = "m" }, [],
                        cancellationToken: cts.Token));

                Assert.Equal(cts.Token, error.CancellationToken);
                Assert.Null(agents.Get(new SessionId("resume-cancel-signal")));
            }
            finally
            {
                await ctx.Fiber.DisposeAsync();
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static async Task WritePersistedHeaderAsync(
        SessionPersistence persistence,
        SessionHeader header,
        SessionLogOffset? inheritedEventCount = null)
    {
        var handle = await persistence.CreateAsync(header, inheritedEventCount);
        await handle.FlushAsync();
        await handle.CloseAsync();
    }

    private static void AssertInvalidParams(JsonObject response, string message)
    {
        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal(message, response["error"]!["message"]!.GetValue<string>());
    }
}
