namespace Dsh.Acp.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// §1099 判据：上游 <c>index.ts:274-279</c> 在 <c>AcpSession.resume</c> 返回后复核
/// <c>record.agent.session.header.cwd</c> 与请求 <c>cwd</c> 是否同一目录；不一致时以
/// <c>session/resume cwd mismatch</c> 走 close 编排（取消/等退场/flush/释放句柄）再报
/// <c>invalidParams</c>（<c>session cwd does not match: …</c>）。入口门只校验持久化头，
/// 正常工厂恢复同一头不会触发，这一格由恢复工厂返回不同头的会话钉住。
/// </summary>
public sealed class AcpResumeCwdVerificationTests
{
    private static async Task InstallMinimalChainAsync(Context ctx)
    {
        _ = await AgentFactoryBootstrap.InstallAsync(ctx);
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "dsh-acp-resume-cwd-" + Guid.NewGuid().ToString("N"));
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
    /// 恢复工厂交回的代理会话头 cwd 与请求 cwd 不同：拒绝为 <c>invalidParams</c>
    /// （<c>session cwd does not match: &lt;cwd&gt;</c>），返回前对恢复出的会话执行 close
    /// 编排（closeFlusher 被调用）、代理句柄被释放，而持久化头仍留在注册表里可恢复。
    /// </summary>
    [Fact]
    public async Task ResumeCwdMismatchClosesRestoredRecordAndRejects()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = CreateTempDirectory();
        var otherCwd = CreateTempDirectory();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var registry = new AcpSessionRegistry();
            var sessionId = registry.Create(cwd);
            Assert.True(registry.Close(sessionId));
            var flushes = 0;
            var table = new AcpHandlerTable();
            AcpBridgeHandlers.Register(
                table,
                registry,
                configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
                closeFlusher: _ =>
                {
                    Interlocked.Increment(ref flushes);
                    return Task.CompletedTask;
                },
                agentResumer: async (resumedId, _, agentOptions, mcpServers, selection, cancellationToken) =>
                    await AcpSession.CreateAsync(
                        ctx, agents, resumedId, otherCwd, agentOptions, mcpServers,
                        selection: selection, cancellationToken: cancellationToken).ConfigureAwait(false));

            var error = await Assert.ThrowsAsync<AcpRequestException>(
                () => table.DispatchAsync("session/resume", new JsonObject
                {
                    ["sessionId"] = sessionId,
                    ["cwd"] = cwd,
                    ["mcpServers"] = new JsonArray(),
                }));

            Assert.True(error.IsInvalidParams);
            Assert.Equal($"session cwd does not match: {cwd}", error.Message);
            Assert.Equal(1, Volatile.Read(ref flushes));
            Assert.Null(agents.Get(new SessionId(sessionId)));
            Assert.False(registry.Contains(sessionId));
            Assert.True(registry.IsPersisted(sessionId));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            TryDelete(cwd);
            TryDelete(otherCwd);
        }
    }

    /// <summary>
    /// cwd 不匹配时 close 自身失败（close flush 抛错）：close 的失败替代
    /// <c>invalidParams</c> 上报（<c>-32603</c>／<c>session close failed: …</c>），
    /// 但仍回滚恢复占用并释放代理句柄。
    /// </summary>
    [Fact]
    public async Task ResumeCwdMismatchReportsCloseFlushFailureOverMismatch()
    {
        var ctx = new Context();
        await InstallMinimalChainAsync(ctx);
        var cwd = CreateTempDirectory();
        var otherCwd = CreateTempDirectory();
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var registry = new AcpSessionRegistry();
            var sessionId = registry.Create(cwd);
            Assert.True(registry.Close(sessionId));
            var table = new AcpHandlerTable();
            AcpBridgeHandlers.Register(
                table,
                registry,
                configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
                closeFlusher: _ => Task.FromException(new IOException("mismatch flush failed")),
                agentResumer: async (resumedId, _, agentOptions, mcpServers, selection, cancellationToken) =>
                    await AcpSession.CreateAsync(
                        ctx, agents, resumedId, otherCwd, agentOptions, mcpServers,
                        selection: selection, cancellationToken: cancellationToken).ConfigureAwait(false));

            var error = await Assert.ThrowsAsync<AcpRequestException>(
                () => table.DispatchAsync("session/resume", new JsonObject
                {
                    ["sessionId"] = sessionId,
                    ["cwd"] = cwd,
                    ["mcpServers"] = new JsonArray(),
                }));

            Assert.Equal(AcpProtocolError.InternalErrorCode, error.Code);
            Assert.Equal("session close failed: ACP session persistence flush failed: mismatch flush failed", error.Message);
            Assert.Null(agents.Get(new SessionId(sessionId)));
            Assert.False(registry.Contains(sessionId));
            Assert.True(registry.IsPersisted(sessionId));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            TryDelete(cwd);
            TryDelete(otherCwd);
        }
    }
}
