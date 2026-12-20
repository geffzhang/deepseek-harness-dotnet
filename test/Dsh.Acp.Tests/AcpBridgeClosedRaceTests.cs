using System.Text;
using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Sdk.Protocol;
using Dsh.Session;

namespace Dsh.Acp.Tests;

/// <summary>
/// §1100 判据：上游 <c>index.ts:224-227</c>／<c>281-284</c> 在 <c>AcpSession.create</c>／
/// <c>AcpSession.resume</c> 返回后复核 <c>closed</c>（桥已卸载）：建会话/恢复途中桥卸载时
/// 先 <c>record.close('connection closed during session/new|resume')</c>，再报同文
/// <c>internalError</c>，不把会话写入桥表；<c>session/new</c> 在选项发现后与 flush 后还
/// 各自 <c>assertOpen()</c>（卸载竞态走 <c>session/new activation failed</c> 的 catch 编排）。
/// </summary>
public sealed class AcpBridgeClosedRaceTests
{
    private sealed class FakeInput : IJsonRpcInput
    {
        public event Action<ReadOnlyMemory<byte>>? Data;
        public event Action<Exception>? Error;
        public event Action? End;

        public void Feed(string line) => Data?.Invoke(Encoding.UTF8.GetBytes(line + "\n"));

        public void Fail(Exception error) => Error?.Invoke(error);

        public void Finish() => End?.Invoke();
    }

    private sealed class RecordingOutput : IJsonRpcOutput
    {
        private readonly List<string> _frames = [];
        private readonly object _gate = new();

        public IReadOnlyList<string> Frames
        {
            get
            {
                lock (_gate) return _frames.ToArray();
            }
        }

        public void Write(string chunk, Action<Exception?>? callback = null)
        {
            lock (_gate) _frames.Add(chunk);
        }
    }

    private static async Task InstallMinimalChainAsync(Context ctx)
    {
        _ = await AgentFactoryBootstrap.InstallAsync(ctx);
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "dsh-acp-closed-race-" + Guid.NewGuid().ToString("N"));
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

    /// <summary>
    /// <c>session/new</c> 建会话途中桥卸载：已建出的会话按 close 编排释放句柄并 flush
    /// （<c>closeFlusher</c> 计数 1），注册表回滚（不活跃、不留下可恢复头），错误为
    /// <c>-32603</c>／<c>connection closed during session/new</c>。
    /// </summary>
    [Fact]
    public async Task NewClosedDuringCreateClosesSessionAndReportsConnectionClosed()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = CreateTempDirectory();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var registry = new AcpSessionRegistry();
            var closed = 0;
            var flushes = 0;
            var table = new AcpHandlerTable();
            AcpBridgeHandlers.Register(
                table,
                registry,
                isBridgeDisposed: () => Volatile.Read(ref closed) != 0,
                closeFlusher: _ =>
                {
                    Interlocked.Increment(ref flushes);
                    return Task.CompletedTask;
                },
                agentCreator: async (sessionId, realCwd, agentOptions, mcpServers, selection, cancellationToken) =>
                {
                    Volatile.Write(ref closed, 1);
                    return await AcpSession.CreateAsync(
                        ctx, agents, sessionId, realCwd, agentOptions, mcpServers,
                        selection: selection, cancellationToken: cancellationToken).ConfigureAwait(false);
                });

            var error = await Assert.ThrowsAsync<AcpRequestException>(
                () => table.DispatchAsync("session/new", new JsonObject
                {
                    ["cwd"] = cwd,
                    ["mcpServers"] = new JsonArray(),
                }));

            Assert.Equal(AcpProtocolError.InternalErrorCode, error.Code);
            Assert.Equal("connection closed during session/new", error.Message);
            Assert.Equal(1, Volatile.Read(ref flushes));
            Assert.Null(agents.Get(new SessionId("sess_000001")));
            Assert.Empty(registry.ActiveSessionIds());
            Assert.False(registry.Contains("sess_000001"));
            Assert.False(registry.IsPersisted("sess_000001"));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            TryDelete(cwd);
        }
    }

    /// <summary>
    /// <c>session/new</c> 途中桥卸载且 close 自身失败（close flush 抛错）：close 的失败替代
    /// <c>connection closed during session/new</c> 上报（<c>-32603</c>／
    /// <c>session close failed: …</c>），但仍回滚注册表并释放代理句柄。
    /// </summary>
    [Fact]
    public async Task NewClosedDuringCreateReportsCloseFlushFailureOverConnectionClosed()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = CreateTempDirectory();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var registry = new AcpSessionRegistry();
            var closed = 0;
            var flushes = 0;
            var table = new AcpHandlerTable();
            AcpBridgeHandlers.Register(
                table,
                registry,
                isBridgeDisposed: () => Volatile.Read(ref closed) != 0,
                closeFlusher: _ =>
                {
                    Interlocked.Increment(ref flushes);
                    return Task.FromException(new IOException("closed race flush failed"));
                },
                agentCreator: async (sessionId, realCwd, agentOptions, mcpServers, selection, cancellationToken) =>
                {
                    Volatile.Write(ref closed, 1);
                    return await AcpSession.CreateAsync(
                        ctx, agents, sessionId, realCwd, agentOptions, mcpServers,
                        selection: selection, cancellationToken: cancellationToken).ConfigureAwait(false);
                });

            var error = await Assert.ThrowsAsync<AcpRequestException>(
                () => table.DispatchAsync("session/new", new JsonObject
                {
                    ["cwd"] = cwd,
                    ["mcpServers"] = new JsonArray(),
                }));

            Assert.Equal(AcpProtocolError.InternalErrorCode, error.Code);
            Assert.Equal("session close failed: ACP session persistence flush failed: closed race flush failed", error.Message);
            Assert.Equal(1, Volatile.Read(ref flushes));
            Assert.Null(agents.Get(new SessionId("sess_000001")));
            Assert.Empty(registry.ActiveSessionIds());
            Assert.False(registry.Contains("sess_000001"));
            Assert.False(registry.IsPersisted("sess_000001"));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            TryDelete(cwd);
        }
    }

    /// <summary>
    /// <c>session/resume</c> 恢复途中桥卸载：恢复出的会话按 close 编排释放句柄并 flush
    /// （<c>closeFlusher</c> 计数 1），resume 占用释放（不活跃）但持久化头保留可恢复，
    /// 错误为 <c>-32603</c>／<c>connection closed during session/resume</c>。
    /// </summary>
    [Fact]
    public async Task ResumeClosedDuringResumeClosesRestoredSessionAndReportsConnectionClosed()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = CreateTempDirectory();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var registry = new AcpSessionRegistry();
            var sessionId = registry.Create(cwd);
            Assert.True(registry.Close(sessionId));
            var closed = 0;
            var flushes = 0;
            var table = new AcpHandlerTable();
            AcpBridgeHandlers.Register(
                table,
                registry,
                isBridgeDisposed: () => Volatile.Read(ref closed) != 0,
                configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
                closeFlusher: _ =>
                {
                    Interlocked.Increment(ref flushes);
                    return Task.CompletedTask;
                },
                agentResumer: async (resumedId, realCwd, agentOptions, mcpServers, selection, cancellationToken) =>
                {
                    Volatile.Write(ref closed, 1);
                    return await AcpSession.CreateAsync(
                        ctx, agents, resumedId, realCwd, agentOptions, mcpServers,
                        selection: selection, cancellationToken: cancellationToken).ConfigureAwait(false);
                });

            var error = await Assert.ThrowsAsync<AcpRequestException>(
                () => table.DispatchAsync("session/resume", new JsonObject
                {
                    ["sessionId"] = sessionId,
                    ["cwd"] = cwd,
                    ["mcpServers"] = new JsonArray(),
                }));

            Assert.Equal(AcpProtocolError.InternalErrorCode, error.Code);
            Assert.Equal("connection closed during session/resume", error.Message);
            Assert.Equal(1, Volatile.Read(ref flushes));
            Assert.Null(agents.Get(new SessionId(sessionId)));
            Assert.Empty(registry.ActiveSessionIds());
            Assert.False(registry.Contains(sessionId));
            Assert.True(registry.IsPersisted(sessionId));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            TryDelete(cwd);
        }
    }

    /// <summary>
    /// <c>session/new</c> 选项发现后桥卸载：<c>assertOpen()</c> 抛
    /// <c>ACP bridge is disposed</c>，不进入成功路径的 flush（只有 catch 的
    /// <c>session/new activation failed</c> close 编排 flush 一次），注册表回滚。
    /// </summary>
    [Fact]
    public async Task NewDisposedDuringOptionDiscoveryRejectsAsDisposedBeforeFlush()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = CreateTempDirectory();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var registry = new AcpSessionRegistry();
            var closed = 0;
            var flushes = 0;
            var table = new AcpHandlerTable();
            AcpBridgeHandlers.Register(
                table,
                registry,
                isBridgeDisposed: () => Volatile.Read(ref closed) != 0,
                configOptionsFactory: _ =>
                {
                    Volatile.Write(ref closed, 1);
                    return Task.FromResult<IReadOnlyList<AcpConfigOption>>([]);
                },
                closeFlusher: _ =>
                {
                    Interlocked.Increment(ref flushes);
                    return Task.CompletedTask;
                },
                agentCreator: async (sessionId, realCwd, agentOptions, mcpServers, selection, cancellationToken) =>
                    await AcpSession.CreateAsync(
                        ctx, agents, sessionId, realCwd, agentOptions, mcpServers,
                        selection: selection, cancellationToken: cancellationToken).ConfigureAwait(false));

            var error = await Assert.ThrowsAsync<AcpRequestException>(
                () => table.DispatchAsync("session/new", new JsonObject
                {
                    ["cwd"] = cwd,
                    ["mcpServers"] = new JsonArray(),
                }));

            Assert.Equal(AcpProtocolError.InternalErrorCode, error.Code);
            Assert.Equal(AcpBridgeLifecycle.DisposedMessage, error.Message);
            Assert.Equal(1, Volatile.Read(ref flushes));
            Assert.Null(agents.Get(new SessionId("sess_000001")));
            Assert.Empty(registry.ActiveSessionIds());
            Assert.False(registry.Contains("sess_000001"));
            Assert.False(registry.IsPersisted("sess_000001"));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            TryDelete(cwd);
        }
    }

    /// <summary>
    /// <c>session/new</c> flush 物化后桥卸载：<c>assertOpen()</c> 抛
    /// <c>ACP bridge is disposed</c>，catch 按 <c>session/new activation failed</c> 走 close
    /// 编排（close 再 flush 一次），句柄释放、注册表回滚。
    /// </summary>
    [Fact]
    public async Task NewDisposedDuringFlushClosesSessionAsActivationFailure()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = CreateTempDirectory();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var registry = new AcpSessionRegistry();
            var closed = 0;
            var flushes = 0;
            var table = new AcpHandlerTable();
            AcpBridgeHandlers.Register(
                table,
                registry,
                isBridgeDisposed: () => Volatile.Read(ref closed) != 0,
                closeFlusher: _ =>
                {
                    if (Interlocked.Increment(ref flushes) == 1) Volatile.Write(ref closed, 1);
                    return Task.CompletedTask;
                },
                agentCreator: async (sessionId, realCwd, agentOptions, mcpServers, selection, cancellationToken) =>
                    await AcpSession.CreateAsync(
                        ctx, agents, sessionId, realCwd, agentOptions, mcpServers,
                        selection: selection, cancellationToken: cancellationToken).ConfigureAwait(false));

            var error = await Assert.ThrowsAsync<AcpRequestException>(
                () => table.DispatchAsync("session/new", new JsonObject
                {
                    ["cwd"] = cwd,
                    ["mcpServers"] = new JsonArray(),
                }));

            Assert.Equal(AcpProtocolError.InternalErrorCode, error.Code);
            Assert.Equal(AcpBridgeLifecycle.DisposedMessage, error.Message);
            Assert.Equal(2, Volatile.Read(ref flushes));
            Assert.Null(agents.Get(new SessionId("sess_000001")));
            Assert.Empty(registry.ActiveSessionIds());
            Assert.False(registry.Contains("sess_000001"));
            Assert.False(registry.IsPersisted("sess_000001"));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            TryDelete(cwd);
        }
    }

    /// <summary>
    /// 整桥装配接线：<c>AcpBridgeHost.DisposeAsync</c> 置卸载态后，在途的
    /// <c>session/new</c> 完成创建即按 <c>connection closed during session/new</c> 关闭会话
    /// 并回 <c>-32603</c>，不留下活跃会话或孤儿代理。
    /// </summary>
    [Fact]
    public async Task HostDisposalDuringNewSessionReportsConnectionClosed()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = CreateTempDirectory();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var flushes = 0;
            var input = new FakeInput();
            var output = new RecordingOutput();
            var host = new AcpBridgeHost(
                input,
                output,
                closeFlusher: _ =>
                {
                    Interlocked.Increment(ref flushes);
                    return Task.CompletedTask;
                },
                agentCreator: async (sessionId, realCwd, agentOptions, mcpServers, selection, cancellationToken) =>
                {
                    entered.TrySetResult();
                    await release.Task.ConfigureAwait(false);
                    return await AcpSession.CreateAsync(
                        ctx, agents, sessionId, realCwd, agentOptions, mcpServers,
                        selection: selection, cancellationToken: cancellationToken).ConfigureAwait(false);
                });

            input.Feed(new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = "new-1",
                ["method"] = "session/new",
                ["params"] = new JsonObject
                {
                    ["cwd"] = cwd,
                    ["mcpServers"] = new JsonArray(),
                },
            }.ToJsonString());
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var disposing = host.DisposeAsync().AsTask();
            release.TrySetResult();
            await disposing.WaitAsync(TimeSpan.FromSeconds(5));

            var response = JsonNode.Parse(Assert.Single(output.Frames))!;
            Assert.Equal("new-1", response["id"]!.GetValue<string>());
            Assert.Equal(AcpProtocolError.InternalErrorCode, response["error"]!["code"]!.GetValue<int>());
            Assert.Equal(
                "connection closed during session/new",
                response["error"]!["message"]!.GetValue<string>());
            Assert.Equal(1, Volatile.Read(ref flushes));
            Assert.Empty(host.Sessions.ActiveSessionIds());
            Assert.Null(agents.Get(new SessionId("sess_000001")));
            Assert.Equal(0, host.TeardownOutcome.Count);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            TryDelete(cwd);
        }
    }
}
