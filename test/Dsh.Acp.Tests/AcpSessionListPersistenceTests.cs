namespace Dsh.Acp.Tests;

using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Sdk.Protocol;
using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>
/// §1078 判据：<c>session/list</c> 接真持久化后端 <see cref="SessionPersistence.ListAsync"/>——
/// 冷进程（全新 <see cref="Context"/>、空注册表）能列出盘上已关闭的会话；不可恢复的头
/// （子代理／fork／无 cwd／相对 cwd）被过滤；工作区过滤、游标分页、非法参数先于后端校验；
/// 进程内别处活着的会话（<c>ctx.sessions.get</c> 对应物）不出现在列表里且不可被他处恢复。
/// </summary>
public sealed class AcpSessionListPersistenceTests
{
    /// <summary>可读可写的输入流：按阶段 Feed，等响应期间不断连。</summary>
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

    private sealed class RecordingOutput : IJsonRpcOutput
    {
        private readonly List<string> _frames = [];

        public IReadOnlyList<string> Frames
        {
            get
            {
                lock (_frames) return _frames.ToArray();
            }
        }

        public void Write(string chunk, Action<Exception?>? callback = null)
        {
            lock (_frames) _frames.Add(chunk);
            callback?.Invoke(null);
        }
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

    private static async Task<JsonObject> DispatchAsync(
        AcpJsonRpcDispatcher dispatcher,
        RecordingOutput output,
        string id,
        string method,
        JsonObject parameters)
    {
        await dispatcher.HandleLineAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        }.ToJsonString());
        return JsonNode.Parse(output.Frames.Last(frame =>
            JsonNode.Parse(frame)?["id"]?.GetValue<string>() == id))!.AsObject();
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "dsh-acp-list-" + Guid.NewGuid().ToString("N"));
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

    private static async Task WritePersistedHeaderAsync(
        SessionPersistence persistence,
        SessionHeader header,
        SessionLogOffset? inheritedEventCount = null)
    {
        var handle = await persistence.CreateAsync(header, inheritedEventCount);
        await handle.FlushAsync();
        await handle.CloseAsync();
    }

    private static string[] Ids(JsonObject response) =>
        response["result"]!["sessions"]!.AsArray()
            .Select(item => item!["sessionId"]!.GetValue<string>())
            .ToArray();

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

    /// <summary>
    /// 冷进程能列出盘上已关闭会话：生命期 1 经真 RPC 链 <c>session/new → session/close</c>
    /// 把会话落到真 JSONL 后端；生命期 2 全新 Context 空注册表下 <c>session/list</c> 仍能列出它；
    /// 恢复成功后它变为活跃会话，不再出现在列表里。
    /// </summary>
    [Fact]
    public async Task ColdContextListsPersistedSessionsFromTheRealBackend()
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
                await DisposeContextAsync(ctx1);
            }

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
                var listed = await SendAsync(
                    input2, output2, "list", "session/list", new JsonObject());
                Assert.True(listed["error"] is null, listed["error"]?.ToJsonString());
                var entry = Assert.Single(listed["result"]!["sessions"]!.AsArray())!.AsObject();
                Assert.Equal("sess_000001", entry["sessionId"]!.GetValue<string>());
                Assert.Equal(cwd, entry["cwd"]!.GetValue<string>());

                var resumed = await SendAsync(
                    input2, output2, "resume", "session/resume",
                    new JsonObject { ["sessionId"] = "sess_000001", ["cwd"] = cwd });
                Assert.True(resumed["error"] is null, resumed["error"]?.ToJsonString());

                var afterResume = await SendAsync(
                    input2, output2, "list2", "session/list", new JsonObject());
                Assert.True(afterResume["error"] is null, afterResume["error"]?.ToJsonString());
                Assert.Empty(afterResume["result"]!["sessions"]!.AsArray());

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
    /// 冷进程的列表沿用上游 <c>index.ts:308-325</c> 的过滤：子代理、fork 血缘、无 cwd、
    /// 相对 cwd 的头都不列出；<c>cwd</c> 过滤按同目录语义；同刻按会话 id 升序；非法 cwd／
    /// 非法游标报 <c>-32602</c>。
    /// </summary>
    [Fact]
    public async Task ColdContextListFiltersPersistedHeadersAndPaginates()
    {
        var root = CreateTempDirectory();
        var cwd = Path.GetTempPath();
        var other = Path.Combine(cwd, "list-other");
        try
        {
            var ctx1 = new Context();
            try
            {
                _ = await AgentFactoryBootstrap.InstallAsync(ctx1, root);
                var persistence = ctx1.Get<SessionPersistence>(SessionPersistence.ServiceName)!;
                await WritePersistedHeaderAsync(persistence, new SessionHeader
                {
                    Id = new SessionId("list-newest"),
                    CreatedAt = 20,
                    Cwd = cwd,
                    IsSeeded = false,
                });
                await WritePersistedHeaderAsync(persistence, new SessionHeader
                {
                    Id = new SessionId("valid-b"),
                    CreatedAt = 10,
                    Cwd = cwd,
                    IsSeeded = false,
                });
                await WritePersistedHeaderAsync(persistence, new SessionHeader
                {
                    Id = new SessionId("valid-a"),
                    CreatedAt = 10,
                    Cwd = cwd,
                    IsSeeded = false,
                });
                await WritePersistedHeaderAsync(persistence, new SessionHeader
                {
                    Id = new SessionId("other-work"),
                    CreatedAt = 30,
                    Cwd = other,
                    IsSeeded = false,
                });
                await WritePersistedHeaderAsync(persistence, new SessionHeader
                {
                    Id = new SessionId("subagent-head"),
                    CreatedAt = 40,
                    Cwd = cwd,
                    IsSeeded = false,
                    IsSubagentOrigin = true,
                });
                await WritePersistedHeaderAsync(
                    persistence,
                    new SessionHeader
                    {
                        Id = new SessionId("fork-head"),
                        CreatedAt = 50,
                        Cwd = cwd,
                        IsSeeded = true,
                        ParentSession = new SessionId("list-newest"),
                    },
                    new SessionLogOffset(0));
                await WritePersistedHeaderAsync(persistence, new SessionHeader
                {
                    Id = new SessionId("no-cwd"),
                    CreatedAt = 60,
                    Cwd = null,
                    IsSeeded = false,
                });
            }
            finally
            {
                await DisposeContextAsync(ctx1);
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
                var all = await SendAsync(input2, output2, "all", "session/list", new JsonObject());
                Assert.True(all["error"] is null, all["error"]?.ToJsonString());
                Assert.Equal(
                    ["other-work", "list-newest", "valid-a", "valid-b"], Ids(all));
                Assert.Null(all["result"]!["nextCursor"]);

                var filtered = await SendAsync(
                    input2, output2, "here", "session/list",
                    new JsonObject { ["cwd"] = cwd });
                Assert.True(filtered["error"] is null, filtered["error"]?.ToJsonString());
                Assert.Equal(["list-newest", "valid-a", "valid-b"], Ids(filtered));

                var relative = await SendAsync(
                    input2, output2, "relative", "session/list",
                    new JsonObject { ["cwd"] = "relative" });
                Assert.Equal(-32602, relative["error"]!["code"]!.GetValue<int>());
                Assert.Contains(
                    "absolute path", relative["error"]!["message"]!.GetValue<string>());

                var badCursor = await SendAsync(
                    input2, output2, "cursor", "session/list",
                    new JsonObject { ["cursor"] = "not-a-cursor" });
                Assert.Equal(-32602, badCursor["error"]!["code"]!.GetValue<int>());
                Assert.Equal(
                    "session/list cursor is invalid",
                    badCursor["error"]!["message"]!.GetValue<string>());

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
    /// handler 层接缝：持久化列表头与内存镜像按 id 合并（同 id 以持久化头为准，内存补缺席 id），
    /// 合并后仍走同一组可恢复头过滤与游标分页；非法 cwd／游标在调用后端之前就被拒绝。
    /// </summary>
    [Fact]
    public async Task ListReadsInjectedPersistedHeadersAfterValidatingRequest()
    {
        var cwd = Path.GetTempPath();
        var other = Path.Combine(cwd, "list-other");
        var calls = 0;
        IReadOnlyList<AcpPersistedHeader> persisted =
        [
            new AcpPersistedHeader("remote-new", cwd, 10),
            new AcpPersistedHeader("sess_000002", cwd, 99),
            new AcpPersistedHeader("subagent", cwd, 8, Origin: "subagent"),
            new AcpPersistedHeader("fork", cwd, 7, ParentSession: "parent"),
            new AcpPersistedHeader("no-cwd", null, 6),
            new AcpPersistedHeader("relative", "relative", 5),
            new AcpPersistedHeader("other", other, 4),
        ];
        var registry = new AcpSessionRegistry();
        var table = new AcpHandlerTable();
        AcpBridgeHandlers.Register(
            table,
            registry,
            sessionListPageSize: 2,
            persistedHeaderList: _ =>
            {
                calls++;
                return Task.FromResult(persisted);
            });
        var output = new RecordingOutput();
        var dispatcher = new AcpJsonRpcDispatcher(table, output);

        await DispatchAsync(dispatcher, output, "n1", "session/new",
            new JsonObject { ["cwd"] = cwd, ["mcpServers"] = new JsonArray() });
        await DispatchAsync(dispatcher, output, "c1", "session/close",
            new JsonObject { ["sessionId"] = "sess_000001" });
        await DispatchAsync(dispatcher, output, "n2", "session/new",
            new JsonObject { ["cwd"] = cwd, ["mcpServers"] = new JsonArray() });
        await DispatchAsync(dispatcher, output, "c2", "session/close",
            new JsonObject { ["sessionId"] = "sess_000002" });

        var first = await DispatchAsync(dispatcher, output, "l1", "session/list", new JsonObject());
        Assert.True(first["error"] is null, first["error"]?.ToJsonString());
        Assert.Equal(["sess_000002", "remote-new"], Ids(first));
        var next = Assert.IsType<string>(first["result"]!["nextCursor"]!.GetValue<string>());

        var second = await DispatchAsync(
            dispatcher, output, "l2", "session/list", new JsonObject { ["cursor"] = next });
        Assert.True(second["error"] is null, second["error"]?.ToJsonString());
        Assert.Equal(["other", "sess_000001"], Ids(second));
        Assert.Null(second["result"]!["nextCursor"]);

        var filtered = await DispatchAsync(
            dispatcher, output, "l3", "session/list", new JsonObject { ["cwd"] = cwd });
        Assert.Equal(["sess_000002", "remote-new"], Ids(filtered));
        var filteredNext = Assert.IsType<string>(
            filtered["result"]!["nextCursor"]!.GetValue<string>());
        var filteredSecond = await DispatchAsync(
            dispatcher, output, "l4", "session/list",
            new JsonObject { ["cwd"] = cwd, ["cursor"] = filteredNext });
        Assert.Equal(["sess_000001"], Ids(filteredSecond));
        Assert.Null(filteredSecond["result"]!["nextCursor"]);

        var callsBeforeInvalid = calls;
        var relative = await DispatchAsync(
            dispatcher, output, "l5", "session/list", new JsonObject { ["cwd"] = "relative" });
        Assert.Equal(-32602, relative["error"]!["code"]!.GetValue<int>());
        Assert.Contains("absolute path", relative["error"]!["message"]!.GetValue<string>());

        var badCursor = await DispatchAsync(
            dispatcher, output, "l6", "session/list", new JsonObject { ["cursor"] = "not-a-cursor" });
        Assert.Equal(-32602, badCursor["error"]!["code"]!.GetValue<int>());
        Assert.Equal("session/list cursor is invalid",
            badCursor["error"]!["message"]!.GetValue<string>());
        Assert.Equal(callsBeforeInvalid, calls);
    }
}
