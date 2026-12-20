namespace Dsh.Acp.Tests;

using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>
/// §1097 判据：上游 `bridge.spec.ts:434`「rolls back new and resume when configuration
/// discovery fails」——配置发现（<c>configOptions</c> 的目录解析）失败时，新建与恢复都必须
/// 回滚活代理与桥记录，而新建失败前由工厂建出的耐久日志仍留在持久化后端里。
/// </summary>
public sealed class AcpConfigDiscoveryRollbackTests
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
        var path = Path.Combine(Path.GetTempPath(), "dsh-acp-rollback-" + Guid.NewGuid().ToString("N"));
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

    private static async Task DisposeContextAsync(Context ctx)
    {
        try
        {
            await ctx.Fiber.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (TimeoutException)
        {
        }
    }

    private static AcpModelCatalog FlakyCatalog(Func<bool> failing) => new(
        () => [new LlmProviderInfo("profile-provider", "profile-provider")],
        _ => new ValueTask<IReadOnlyList<LlmModelInfo>>(
            [new LlmModelInfo { Provider = "profile-provider", Id = "profile-model", Name = "profile-model" }]),
        (selection, _) => failing()
            ? throw new IOException("catalog resolution failed")
            : new ValueTask<LlmCallConfig>(new LlmCallConfig
            {
                Provider = selection.Provider,
                Model = selection.Model,
                ReasoningEffort = selection.ReasoningEffort,
            }),
        (provider, model, _) => new ValueTask<LlmResolvedModelInfo>(
            new LlmResolvedModelInfo { Provider = provider, Id = model, Name = model }));

    private static AcpModelControl ControlFor(AcpModelCatalog catalog) =>
        new(catalog, new ModelSelection { Provider = "profile-provider", Model = "profile-model" });

    /// <summary>用独立宿主生命期建一条会话并正常关闭，留下可恢复的耐久日志。</summary>
    private static async Task SeedClosedSessionAsync(string root, string cwd, AcpProfileConfig profile)
    {
        var ctx = new Context();
        var input = new StagedInputStream();
        var output = new MemoryStream();
        var run = AcpCliHost.RunAsync(
            ctx,
            input,
            output,
            new AcpProcessHostOptions(
                ProfileConfig: profile,
                ModelControlFactory: _ => ControlFor(FlakyCatalog(static () => false))),
            installAgentFactory: true,
            sessionsRoot: root);
        try
        {
            var created = await SendAsync(
                input, output, "new", "session/new", new JsonObject { ["cwd"] = cwd });
            Assert.True(created["error"] is null, created["error"]?.ToJsonString());
            Assert.Equal("sess_000001", created["result"]!["sessionId"]!.GetValue<string>());
            var closed = await SendAsync(
                input, output, "close", "session/close",
                new JsonObject { ["sessionId"] = "sess_000001" });
            Assert.True(closed["error"] is null, closed["error"]?.ToJsonString());
            input.Finish();
            Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(20)));
        }
        finally
        {
            input.Finish();
            await DisposeContextAsync(ctx);
        }
    }

    /// <summary>
    /// 新建成功返回前先过持久化 flush 屏障：上游 <c>index.ts:232-233</c>「The attached log
    /// writer's flush materializes an empty session durably」——不发送 <c>session/close</c>
    /// 时不仅在进程内可列出刚建出的会话，磁盘上还必须已经落出该会话的日志文件（未 flush 的
    /// 待物化会话没有磁盘足迹，仅靠 <c>ListAsync</c> 的待物化表分不出两态）；随后仍可正常 close。
    /// </summary>
    [Fact]
    public async Task SuccessfulNewFlushesDurableLogBeforeReturning()
    {
        var root = CreateTempDirectory();
        var cwd = Path.GetTempPath();
        var profile = AcpProfileConfig.Create(provider: "profile-provider", model: "profile-model");
        var ctx = new Context();
        var input = new StagedInputStream();
        var output = new MemoryStream();
        var run = AcpCliHost.RunAsync(
            ctx,
            input,
            output,
            new AcpProcessHostOptions(
                ProfileConfig: profile,
                ModelControlFactory: _ => ControlFor(FlakyCatalog(static () => false))),
            installAgentFactory: true,
            sessionsRoot: root);
        try
        {
            var created = await SendAsync(
                input, output, "new", "session/new", new JsonObject { ["cwd"] = cwd });
            Assert.True(created["error"] is null, created["error"]?.ToJsonString());
            Assert.Equal("sess_000001", created["result"]!["sessionId"]!.GetValue<string>());

            // 未发送 session/close：flush 已把空会话物化到持久化后端并落出磁盘日志。
            var persistence = ctx.Get<SessionPersistence>(SessionPersistence.ServiceName)!;
            var listed = await persistence.ListAsync(CancellationToken.None);
            Assert.Single(listed, snapshot => snapshot.Header.Id.Value == "sess_000001");
            var files = Directory.Exists(root)
                ? Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                : [];
            Assert.Contains(files, path => path.Contains("sess_000001", StringComparison.Ordinal));

            var closed = await SendAsync(
                input, output, "close", "session/close",
                new JsonObject { ["sessionId"] = "sess_000001" });
            Assert.True(closed["error"] is null, closed["error"]?.ToJsonString());

            input.Finish();
            Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(20)));
        }
        finally
        {
            input.Finish();
            await DisposeContextAsync(ctx);
            TryDelete(root);
        }
    }

    /// <summary>
    /// 新建的配置发现失败：<c>session/new</c> 报 <c>-32603</c>、活代理与桥记录回滚，
    /// 但工厂建出的耐久日志仍留在持久化后端（上游注释：只回滚活代理与桥记录）。
    /// 同一宿主随后的正常 <c>session/new</c> 仍可成功。
    /// </summary>
    [Fact]
    public async Task FailedNewConfigDiscoveryRollsBackLiveAgentButKeepsDurableLog()
    {
        var root = CreateTempDirectory();
        var cwd = Path.GetTempPath();
        var profile = AcpProfileConfig.Create(provider: "profile-provider", model: "profile-model");
        var failing = true;
        var catalog = FlakyCatalog(() => failing);
        var ctx = new Context();
        var input = new StagedInputStream();
        var output = new MemoryStream();
        var run = AcpCliHost.RunAsync(
            ctx,
            input,
            output,
            new AcpProcessHostOptions(
                ProfileConfig: profile,
                ModelControlFactory: _ => ControlFor(catalog)),
            installAgentFactory: true,
            sessionsRoot: root);
        try
        {
            var failed = await SendAsync(
                input, output, "new-fail", "session/new", new JsonObject { ["cwd"] = cwd });

            Assert.Equal(-32603, failed["error"]!["code"]!.GetValue<int>());
            Assert.Equal("catalog resolution failed", failed["error"]!["message"]!.GetValue<string>());

            // 活代理与桥记录回滚：注册表里没有造出来的代理。
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            Assert.Null(agents.Get(new SessionId("sess_000001")));

            // 工厂建出的耐久日志仍在持久化后端里。
            var persistence = ctx.Get<SessionPersistence>(SessionPersistence.ServiceName)!;
            var listed = await persistence.ListAsync(CancellationToken.None);
            Assert.Single(listed, snapshot => snapshot.Header.Id.Value == "sess_000001");

            // 回滚后同一宿主仍能正常新建（rollback 不楔住注册表或持久化后端）。
            failing = false;
            var created = await SendAsync(
                input, output, "new-ok", "session/new", new JsonObject { ["cwd"] = cwd });
            Assert.True(created["error"] is null, created["error"]?.ToJsonString());
            var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
            Assert.NotEqual("sess_000001", sessionId);
            Assert.NotNull(agents.Get(new SessionId(sessionId)));

            input.Finish();
            Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(20)));
        }
        finally
        {
            input.Finish();
            await DisposeContextAsync(ctx);
            TryDelete(root);
        }
    }

    /// <summary>
    /// 恢复的配置发现失败：<c>session/resume</c> 报 <c>-32603</c> 且活代理回滚，
    /// 盘上会话仍可被下一次恢复（失败的回滚归还写所有权与占用，不破坏可恢复性）。
    /// </summary>
    [Fact]
    public async Task FailedResumeConfigDiscoveryRollsBackLiveAgentAndLeavesSessionResumable()
    {
        var root = CreateTempDirectory();
        var cwd = Path.GetTempPath();
        var profile = AcpProfileConfig.Create(provider: "profile-provider", model: "profile-model");
        try
        {
            var ctx1 = new Context();
            var input1 = new StagedInputStream();
            var output1 = new MemoryStream();
            var run1 = AcpCliHost.RunAsync(
                ctx1,
                input1,
                output1,
                new AcpProcessHostOptions(
                    ProfileConfig: profile,
                    ModelControlFactory: _ => ControlFor(
                        FlakyCatalog(static () => false))),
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
                await DisposeContextAsync(ctx1);
            }

            var failing = true;
            var catalog = FlakyCatalog(() => failing);
            var ctx2 = new Context();
            var input2 = new StagedInputStream();
            var output2 = new MemoryStream();
            var run2 = AcpCliHost.RunAsync(
                ctx2,
                input2,
                output2,
                new AcpProcessHostOptions(
                    ProfileConfig: profile,
                    ModelControlFactory: _ => ControlFor(catalog)),
                installAgentFactory: true,
                sessionsRoot: root);
            try
            {
                var failed = await SendAsync(
                    input2, output2, "resume-fail", "session/resume",
                    new JsonObject
                    {
                        ["sessionId"] = "sess_000001",
                        ["cwd"] = cwd,
                        ["mcpServers"] = new JsonArray(),
                    });
                Assert.Equal(-32603, failed["error"]!["code"]!.GetValue<int>());
                Assert.Equal("catalog resolution failed", failed["error"]!["message"]!.GetValue<string>());

                // 活代理回滚：恢复造出的代理没有留在注册表里。
                var agents = ctx2.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
                Assert.Null(agents.Get(new SessionId("sess_000001")));

                // 盘上会话仍可恢复：下一次配置发现正常时恢复成功。
                failing = false;
                var resumed = await SendAsync(
                    input2, output2, "resume-ok", "session/resume",
                    new JsonObject
                    {
                        ["sessionId"] = "sess_000001",
                        ["cwd"] = cwd,
                        ["mcpServers"] = new JsonArray(),
                    });
                Assert.True(resumed["error"] is null, resumed["error"]?.ToJsonString());
                Assert.NotNull(agents.Get(new SessionId("sess_000001")));

                input2.Finish();
                Assert.Equal(0, await run2.WaitAsync(TimeSpan.FromSeconds(20)));
            }
            finally
            {
                input2.Finish();
                await DisposeContextAsync(ctx2);
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    /// <summary>
    /// 恢复的配置发现失败也必须走 close 编排（上游 <c>index.ts:288-291</c> 的
    /// <c>sessions.delete</c> + <c>record.close('session/resume option discovery failed')</c>）：
    /// 关闭路径对活会话执行持久化 flush，而不是只释放代理句柄。
    /// </summary>
    [Fact]
    public async Task FailedResumeConfigDiscoveryRunsCloseFlushBeforeReturning()
    {
        var root = CreateTempDirectory();
        var cwd = Path.GetTempPath();
        var profile = AcpProfileConfig.Create(provider: "profile-provider", model: "profile-model");
        try
        {
            await SeedClosedSessionAsync(root, cwd, profile);

            var failing = true;
            var catalog = FlakyCatalog(() => failing);
            var ctx = new Context();
            var input = new StagedInputStream();
            var output = new MemoryStream();
            var flushes = 0;
            _ = ctx.On(SessionStore.FlushEvent, _ =>
            {
                Interlocked.Increment(ref flushes);
                return Task.CompletedTask;
            });
            var run = AcpCliHost.RunAsync(
                ctx,
                input,
                output,
                new AcpProcessHostOptions(
                    ProfileConfig: profile,
                    ModelControlFactory: _ => ControlFor(catalog)),
                installAgentFactory: true,
                sessionsRoot: root);
            try
            {
                var before = Volatile.Read(ref flushes);
                var failed = await SendAsync(
                    input, output, "resume-fail", "session/resume",
                    new JsonObject
                    {
                        ["sessionId"] = "sess_000001",
                        ["cwd"] = cwd,
                        ["mcpServers"] = new JsonArray(),
                    });
                Assert.Equal(-32603, failed["error"]!["code"]!.GetValue<int>());
                Assert.Equal("catalog resolution failed", failed["error"]!["message"]!.GetValue<string>());

                // close 编排已跑：失败返回前对恢复出的活会话做过持久化 flush。
                Assert.True(
                    Volatile.Read(ref flushes) > before,
                    "failed session/resume must run the close flush before returning its error");
                var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
                Assert.Null(agents.Get(new SessionId("sess_000001")));

                input.Finish();
                Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(20)));
            }
            finally
            {
                input.Finish();
                await DisposeContextAsync(ctx);
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    /// <summary>
    /// 恢复的配置发现失败后 close 自身失败（flush 抛错）：上游 <c>await record.close(...)</c>
    /// 紧随 catch 之后，close 的失败替代原配置错误上报（本仓协调器包成
    /// <c>session close failed: …</c>），且恢复占用仍被回滚、句柄仍被释放。
    /// </summary>
    [Fact]
    public async Task FailedResumeConfigDiscoveryReportsCloseFlushFailureOverDiscoveryError()
    {
        var root = CreateTempDirectory();
        var cwd = Path.GetTempPath();
        var profile = AcpProfileConfig.Create(provider: "profile-provider", model: "profile-model");
        try
        {
            await SeedClosedSessionAsync(root, cwd, profile);

            var catalog = FlakyCatalog(static () => true);
            var ctx = new Context();
            _ = ctx.On(SessionStore.FlushEvent, _ => Task.FromException(new IOException("resume flush failed")));
            var input = new StagedInputStream();
            var output = new MemoryStream();
            var run = AcpCliHost.RunAsync(
                ctx,
                input,
                output,
                new AcpProcessHostOptions(
                    ProfileConfig: profile,
                    ModelControlFactory: _ => ControlFor(catalog)),
                installAgentFactory: true,
                sessionsRoot: root);
            try
            {
                var failed = await SendAsync(
                    input, output, "resume-fail", "session/resume",
                    new JsonObject
                    {
                        ["sessionId"] = "sess_000001",
                        ["cwd"] = cwd,
                        ["mcpServers"] = new JsonArray(),
                    });
                Assert.Equal(-32603, failed["error"]!["code"]!.GetValue<int>());
                Assert.Equal(
                    "session close failed: ACP session persistence flush failed: resume flush failed",
                    failed["error"]!["message"]!.GetValue<string>());
                var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
                Assert.Null(agents.Get(new SessionId("sess_000001")));

                input.Finish();
                Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(20)));
            }
            finally
            {
                input.Finish();
                await DisposeContextAsync(ctx);
            }
        }
        finally
        {
            TryDelete(root);
        }
    }
}
