namespace Dsh.Acp.Tests;

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Scope;
using Dsh.Tools;
using Dsh.Ai;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PromptService = Dsh.SystemPrompt.SystemPrompt;
using SystemPromptConfig = Dsh.SystemPrompt.SystemPromptConfig;

/// <summary>
/// §1085 判据：MCP 客户端连接监督器——有界指数退避重连、世代保护的工具重同步、
/// <c>list_changed</c> 刷新、预算耗尽清场、稳定性窗口、关闭屏障与卸载静默。
/// </summary>
/// <remarks>
/// 夹具用进程内 <c>McpServer</c>↔<c>McpClient</c> 真 JSON-RPC，每个连接尝试新建一对传输；
/// 传输工厂、重连等待与关闭窗口是唯一接缝，不替换连接／同步／重连语义。
/// </remarks>
public sealed class AcpMcpConnectionSupervisorTests
{
    [Fact]
    public async Task ReconnectAfterDropResyncsToolsRecomputesDelayAndIgnoresLateClose()
    {
        var (ctx, runtime) = CreateRuntime();
        await using var server = new TestServer { Tools = ["remote"] };
        var delays = new List<int>();
        var delayGate = new object();
        var options = new AcpMcpPluginOptions
        {
            TransportFactory = server.CreateTransport,
            ReconnectDelay = (ms, ct) =>
            {
                lock (delayGate)
                {
                    delays.Add(ms);
                }

                return Task.Delay(1, ct);
            },
        };
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx, Config(), Policy(initial: 5, max: 40, attempts: 5), options, runtime);
        try
        {
            var outcome = await supervisor.Ready;
            Assert.Null(outcome.Error);
            Assert.NotNull(runtime.Get("mcp__srv__remote"));
            Assert.Equal(1, server.ConnectionAttempts);

            // 重连后服务端换了一份工具表：换代必须换掉上一代注册。
            server.Tools = ["revived"];
            var first = server.Current;
            first.Server.KillClient();

            await WaitUntilAsync(
                () => runtime.Get("mcp__srv__revived") is not null && runtime.Get("mcp__srv__remote") is null,
                "revived tool registration after reconnect");
            Assert.Equal(2, server.ConnectionAttempts);
            lock (delayGate)
            {
                Assert.Equal([5], delays);
            }

            Assert.True(
                HasLog(ctx, LogLevel.Warning, "mcp-client(srv): connection lost; reconnecting in 5ms (attempt 1/5)"),
                "missing reconnecting warning");
            Assert.True(
                HasLog(ctx, LogLevel.Information, "mcp-client(srv): reconnected and re-synced tools (attempt 1/5)"),
                "missing reconnected info");
            Assert.Equal("revived ok", AssertSuccess(await ExecuteAsync(runtime, "mcp__srv__revived")));

            // 旧世代迟到的关闭信号被世代门忽略：不再新建连接。
            first.Server.KillClient();
            await Task.Delay(40);
            Assert.Equal(2, server.ConnectionAttempts);
        }
        finally
        {
            await supervisor.DisposeAsync();
        }
    }

    [Fact]
    public async Task GivesUpAtCapUnregistersToolsAndStopsRetrying()
    {
        var (ctx, runtime) = CreateRuntime();
        await using var server = new TestServer { Tools = ["remote"] };
        var calls = 0;
        var delays = new List<int>();
        var options = new AcpMcpPluginOptions
        {
            TransportFactory = config =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    return server.CreateTransport(config);
                }

                throw new InvalidOperationException("server gone");
            },
            ReconnectDelay = (ms, ct) =>
            {
                lock (delays)
                {
                    delays.Add(ms);
                }

                return Task.Delay(1, ct);
            },
        };
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx, Config(), Policy(initial: 2, max: 8, attempts: 2), options, runtime);
        try
        {
            Assert.Null((await supervisor.Ready).Error);
            Assert.NotNull(runtime.Get("mcp__srv__remote"));

            server.Current.Server.KillClient();

            await WaitUntilAsync(
                () => HasLog(ctx, LogLevel.Error, "giving up after 2 consecutive failed reconnect attempts"),
                "give-up error log");
            await WaitUntilAsync(() => runtime.Get("mcp__srv__remote") is null, "tool unregistration");

            // 初次连接 + 恰好 maxAttempts 次重试，之后不再尝试。
            Assert.Equal(3, calls);
            lock (delays)
            {
                Assert.Equal([2, 4], delays);
            }

            Assert.True(
                HasLog(ctx, LogLevel.Warning, "connection failed; retrying in 4ms (attempt 2/2)"),
                "missing second retry warning");
            Assert.True(
                HasLog(ctx, LogLevel.Warning, "server gone"),
                "missing attempt failure diagnostic");
            await Task.Delay(40);
            Assert.Equal(3, calls);
        }
        finally
        {
            await supervisor.DisposeAsync();
        }
    }

    [Fact]
    public async Task StabilityWindowResetsAttemptBudgetOnNextDisconnect()
    {
        var (ctx, runtime) = CreateRuntime();
        await using var server = new TestServer { Tools = ["remote"] };
        var options = new AcpMcpPluginOptions
        {
            TransportFactory = server.CreateTransport,
            ReconnectDelay = (_, ct) => Task.Delay(1, ct),
        };
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx, Config(), Policy(initial: 1, max: 30, attempts: 1), options, runtime);
        try
        {
            Assert.Null((await supervisor.Ready).Error);
            server.Current.Server.KillClient();
            await WaitUntilAsync(() => server.ConnectionAttempts == 2, "first reconnect");
            await WaitUntilAsync(() => runtime.Get("mcp__srv__remote") is not null, "tool restored");

            // 连接稳定超过 maxDelayMs（= 稳定性窗口）后再次断开：预算重置，仍能再连一次。
            await Task.Delay(80);
            server.Current.Server.KillClient();
            await WaitUntilAsync(() => server.ConnectionAttempts == 3, "post-window reconnect");
            await WaitUntilAsync(() => runtime.Get("mcp__srv__remote") is not null, "tools restored again");

            Assert.False(
                HasLog(ctx, LogLevel.Error, "giving up after"),
                "stability window must reset the attempt budget");
        }
        finally
        {
            await supervisor.DisposeAsync();
        }
    }

    [Fact]
    public async Task BrieflySuccessfulConnectDoesNotLaunderTheAttemptBudget()
    {
        var (ctx, runtime) = CreateRuntime();
        await using var server = new TestServer { Tools = ["remote"] };
        var options = new AcpMcpPluginOptions
        {
            TransportFactory = server.CreateTransport,
            ReconnectDelay = (_, ct) => Task.Delay(1, ct),
        };
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx, Config(), Policy(initial: 1, max: 10_000, attempts: 1), options, runtime);
        try
        {
            Assert.Null((await supervisor.Ready).Error);
            server.Current.Server.KillClient();
            await WaitUntilAsync(() => server.ConnectionAttempts == 2, "first reconnect");
            await WaitUntilAsync(() => runtime.Get("mcp__srv__remote") is not null, "tool restored");

            // 恢复后很快又崩（远短于稳定性窗口）：成功连接不能洗掉已用预算。
            server.Current.Server.KillClient();
            await WaitUntilAsync(
                () => HasLog(ctx, LogLevel.Error, "giving up after 1 consecutive failed reconnect attempts"),
                "give-up after crash loop");
            await WaitUntilAsync(() => runtime.Get("mcp__srv__remote") is null, "tool removal");
            await Task.Delay(40);
            Assert.Equal(2, server.ConnectionAttempts);
        }
        finally
        {
            await supervisor.DisposeAsync();
        }
    }

    [Fact]
    public async Task ReconnectDisabledAfterDropKeepsToolsAndReportsManualRecovery()
    {
        var (ctx, runtime) = CreateRuntime();
        await using var server = new TestServer { Tools = ["remote"] };
        var options = new AcpMcpPluginOptions { TransportFactory = server.CreateTransport };
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx, Config(), Policy(enabled: false, initial: 1, max: 10, attempts: 3), options, runtime);
        try
        {
            Assert.Null((await supervisor.Ready).Error);
            server.Current.Server.KillClient();

            await WaitUntilAsync(
                () => HasLog(
                    ctx,
                    LogLevel.Error,
                    "connection lost and reconnect is disabled — registered tools will fail until an HMR reload or Host restart"),
                "disabled reconnect error");
            await Task.Delay(30);
            Assert.Equal(1, server.ConnectionAttempts);
            Assert.NotNull(runtime.Get("mcp__srv__remote"));
        }
        finally
        {
            await supervisor.DisposeAsync();
        }

        Assert.Null(runtime.Get("mcp__srv__remote"));
    }

    [Fact]
    public async Task ReconnectDisabledAfterInitialFailureReportsNoRegisteredTools()
    {
        var (ctx, runtime) = CreateRuntime();
        var options = new AcpMcpPluginOptions
        {
            TransportFactory = _ => throw new InvalidOperationException("refused"),
        };
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx, Config(), Policy(enabled: false, initial: 1, max: 10, attempts: 3), options, runtime);
        try
        {
            var outcome = await supervisor.Ready;
            Assert.IsType<InvalidOperationException>(outcome.Error);
            Assert.Contains("refused", outcome.Error!.Message, StringComparison.Ordinal);
            Assert.Equal(string.Empty, supervisor.Instructions);
            Assert.True(
                HasLog(
                    ctx,
                    LogLevel.Error,
                    "connection failed and reconnect is disabled — no tools were registered; reload the plugin or restart the Host to connect"),
                "missing no-tools disabled message");
            Assert.Null(runtime.Get("mcp__srv__remote"));

            await Task.Delay(30);
            Assert.False(HasLog(ctx, LogLevel.Warning, "retrying"), "disabled reconnect must not arm a retry");
        }
        finally
        {
            await supervisor.DisposeAsync();
        }
    }

    [Fact]
    public async Task ToolListChangedResyncsAndFailedResyncKeepsPreviousGeneration()
    {
        var (ctx, runtime) = CreateRuntime();
        await using var server = new TestServer { Tools = ["remote"] };
        var options = new AcpMcpPluginOptions
        {
            TransportFactory = server.CreateTransport,
            ReconnectDelay = (_, ct) => Task.Delay(1, ct),
        };
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx, Config(), Policy(initial: 1, max: 10, attempts: 5), options, runtime);
        try
        {
            Assert.Null((await supervisor.Ready).Error);
            Assert.NotNull(runtime.Get("mcp__srv__remote"));

            server.Tools = ["updated"];
            await server.SendToolListChangedAsync();
            await WaitUntilAsync(
                () => runtime.Get("mcp__srv__updated") is not null && runtime.Get("mcp__srv__remote") is null,
                "refreshed tool registration");
            Assert.True(
                HasLog(ctx, LogLevel.Information, "mcp-client(srv): tool list changed, re-syncing"),
                "missing re-sync info log");

            // 重同步抓取失败：错误日志可见，上一代工具保持不动。
            server.ListFailure = "flaky server";
            await server.SendToolListChangedAsync();
            await WaitUntilAsync(
                () => HasLog(ctx, LogLevel.Error, "tool re-sync failed"),
                "re-sync failure log");
            Assert.True(HasLog(ctx, LogLevel.Error, "tool re-sync failed: ModelContextProtocol.McpProtocolException"), "missing underlying sync error");
            Assert.NotNull(runtime.Get("mcp__srv__updated"));
            Assert.Null(runtime.Get("mcp__srv__remote"));

            // 服务端恢复后再通知：换到新一代。
            server.ListFailure = null;
            server.Tools = ["final"];
            await server.SendToolListChangedAsync();
            await WaitUntilAsync(
                () => runtime.Get("mcp__srv__final") is not null && runtime.Get("mcp__srv__updated") is null,
                "second successful refresh");
        }
        finally
        {
            await supervisor.DisposeAsync();
        }
    }

    [Fact]
    public async Task DisposeCancelsPendingBackoffAndUnregistersTools()
    {
        var (ctx, runtime) = CreateRuntime();
        await using var server = new TestServer { Tools = ["remote"] };
        var delays = new List<int>();
        var delayCanceled = false;
        var options = new AcpMcpPluginOptions
        {
            TransportFactory = server.CreateTransport,
            ReconnectDelay = (ms, ct) =>
            {
                lock (delays)
                {
                    delays.Add(ms);
                }

                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ct.Register(() =>
                {
                    delayCanceled = true;
                    gate.TrySetResult();
                });
                return gate.Task;
            },
        };
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx, Config(), Policy(initial: 60_000, max: 60_000, attempts: 5), options, runtime);
        try
        {
            Assert.Null((await supervisor.Ready).Error);
            server.Current.Server.KillClient();
            await WaitUntilAsync(
                () =>
                {
                    lock (delays)
                    {
                        return delays.Count == 1
                            && HasLog(ctx, LogLevel.Warning, "connection lost; reconnecting in 60000ms (attempt 1/5)");
                    }
                },
                "backoff armed");
            lock (delays)
            {
                Assert.Equal([60_000], delays);
            }

            await supervisor.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(delayCanceled, "dispose must cancel the pending backoff wait");
            Assert.Null(runtime.Get("mcp__srv__remote"));
            await Task.Delay(30);
            Assert.Equal(1, server.ConnectionAttempts);
        }
        finally
        {
            await supervisor.DisposeAsync();
        }
    }

    [Fact]
    public async Task DisposeDuringInitialDiscoveryWithdrawsInstructionsAndClearsLateTools()
    {
        var (ctx, runtime) = CreateRuntime();
        await using var server = new TestServer
        {
            Tools = ["late"],
            Instructions = "Instructions after discovery.",
        };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.ListGate = _ => gate.Task;
        var options = new AcpMcpPluginOptions
        {
            TransportFactory = server.CreateTransport,
            GenerationCloseTimeoutMs = 150,
        };
        // 客户端传输释放挂在屏障上：卸载无法确认关闭，但首连发现仍在途。
        server.HangClientDispose = true;
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx, Config(), Policy(initial: 1, max: 10, attempts: 5), options, runtime);
        try
        {
            await server.ListStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var disposing = supervisor.DisposeAsync();
            await Task.Delay(20);
            gate.TrySetResult();
            await disposing.WaitAsync(TimeSpan.FromSeconds(5));

            // 卸载中断初始发现：归属指令保持撤下，晚到的发现不会留下任何工具。
            Assert.Equal(string.Empty, supervisor.Instructions);
            Assert.Null(runtime.Get("mcp__srv__late"));
            Assert.True(
                HasLog(ctx, LogLevel.Error, "server shutdown may be incomplete"),
                "missing bounded-close diagnostic");
        }
        finally
        {
            gate.TrySetResult();
            await supervisor.DisposeAsync();
        }
    }

    [Fact]
    public async Task FailedGenerationCloseBarrierTimeoutStopsReconnect()
    {
        var (ctx, runtime) = CreateRuntime();
        await using var server = new TestServer { Tools = ["remote"], HangClientDispose = true };
        server.ListFailure = "network down";
        var retries = 0;
        var options = new AcpMcpPluginOptions
        {
            TransportFactory = server.CreateTransport,
            ReconnectDelay = (_, ct) =>
            {
                Interlocked.Increment(ref retries);
                return Task.Delay(1, ct);
            },
            GenerationCloseTimeoutMs = 60,
        };
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx, Config(), Policy(initial: 1, max: 4, attempts: 3), options, runtime);
        try
        {
            var outcome = await supervisor.Ready.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotNull(outcome.Error);
            Assert.True(
                HasLog(ctx, LogLevel.Error, "reconnect stopped to avoid overlapping server processes"),
                "missing unclosed-generation stop diagnostic");
            await Task.Delay(120);
            Assert.Equal(0, retries);
            Assert.Equal(1, server.ConnectionAttempts);
            Assert.Equal(string.Empty, supervisor.Instructions);
        }
        finally
        {
            await supervisor.DisposeAsync();
        }
    }

    [Fact]
    public async Task InitialContainedFailureRetriesUntilServerRecovers()
    {
        var (ctx, runtime) = CreateRuntime();
        await using var server = new TestServer
        {
            Tools = ["revived"],
            Instructions = "recovered instructions",
        };
        var calls = 0;
        var delays = new List<int>();
        var options = new AcpMcpPluginOptions
        {
            TransportFactory = config =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    throw new InvalidOperationException("network down");
                }

                return server.CreateTransport(config);
            },
            ReconnectDelay = (ms, ct) =>
            {
                lock (delays)
                {
                    delays.Add(ms);
                }

                return Task.Delay(1, ct);
            },
        };
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx, Config(), Policy(initial: 1, max: 5, attempts: 3), options, runtime);
        try
        {
            var outcome = await supervisor.Ready;
            Assert.IsType<InvalidOperationException>(outcome.Error);
            Assert.Contains("network down", outcome.Error!.Message, StringComparison.Ordinal);
            Assert.Null(runtime.Get("mcp__srv__revived"));

            await WaitUntilAsync(
                () => runtime.Get("mcp__srv__revived") is not null,
                "recovery after failed initial connect");
            Assert.Equal(2, calls);
            lock (delays)
            {
                Assert.Equal([1], delays);
            }

            Assert.Equal("### MCP server: srv\n\nrecovered instructions", supervisor.Instructions);
            Assert.True(
                HasLog(ctx, LogLevel.Warning, "mcp-client(srv): connection failed; retrying in 1ms (attempt 1/3)"),
                "missing retry warning");
            Assert.True(
                HasLog(ctx, LogLevel.Information, "mcp-client(srv): reconnected and re-synced tools (attempt 1/3)"),
                "missing recovery info");
        }
        finally
        {
            await supervisor.DisposeAsync();
        }
    }

    [Fact]
    public async Task GiveUpCleanupRunsBehindInFlightResyncAndRemovesLateTools()
    {
        var (ctx, runtime) = CreateRuntime();
        await using var server = new TestServer { Tools = ["remote"] };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        AcpMcpConnectionSupervisor? supervisor = null;
        var options = new AcpMcpPluginOptions
        {
            TransportFactory = config =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    return server.CreateTransport(config);
                }

                throw new InvalidOperationException("server gone");
            },
            ReconnectDelay = (_, ct) => Task.Delay(1, ct),
        };
        supervisor = new AcpMcpConnectionSupervisor(
            ctx, Config(), Policy(initial: 1, max: 4, attempts: 1), options, runtime);
        try
        {
            Assert.Null((await supervisor.Ready).Error);
            Assert.NotNull(runtime.Get("mcp__srv__remote"));

            // 通知触发一次阻塞中的重同步，随后连接崩溃并把预算（1）耗尽。
            server.ListGate = _ => gate.Task;
            server.Tools = ["late"];
            var beforeRefresh = server.ListCalls;
            await server.SendToolListChangedAsync();
            await WaitUntilAsync(() => server.ListCalls > beforeRefresh, "refresh in flight before crash");
            server.Current.Server.KillClient();

            await WaitUntilAsync(
                () => HasLog(ctx, LogLevel.Error, "giving up after 1 consecutive failed reconnect attempts"),
                "give-up log behind in-flight sync");

            // 放行在途同步：它先发布 late，随后排队的清场把两代工具都注销。
            gate.TrySetResult();
            await WaitUntilAsync(
                () => runtime.Get("mcp__srv__late") is null && runtime.Get("mcp__srv__remote") is null,
                "give-up cleanup after in-flight sync");
        }
        finally
        {
            gate.TrySetResult();
            await supervisor.DisposeAsync();
        }
    }

    [Fact]
    public async Task FailedResyncDuringDisposeStaysSilent()
    {
        var (ctx, runtime) = CreateRuntime();
        await using var server = new TestServer { Tools = ["remote"] };
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx, Config(), Policy(initial: 1, max: 10, attempts: 5),
            new AcpMcpPluginOptions { TransportFactory = server.CreateTransport }, runtime);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Assert.Null((await supervisor.Ready).Error);
            var beforeRefresh = server.ListCalls;
            server.ListFailure = "flaky server";
            server.ListGate = _ => gate.Task;
            await server.SendToolListChangedAsync();
            await WaitUntilAsync(() => server.ListCalls > beforeRefresh, "refresh entered list gate");

            var disposing = supervisor.DisposeAsync();
            await Task.Delay(20);
            gate.TrySetResult();
            await disposing.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(
                HasLog(ctx, LogLevel.Error, "tool re-sync failed"),
                "failure caused by disposal must not be reported as a re-sync error");
            Assert.Null(runtime.Get("mcp__srv__remote"));
        }
        finally
        {
            gate.TrySetResult();
            await supervisor.DisposeAsync();
        }
    }

    [Fact]
    public async Task PendingNotificationDuringNegotiationRunsContainedRefreshBeforeStrictStartupSync()
    {
        var (ctx, runtime) = CreateRuntime();
        await using var server = new TestServer
        {
            Tools = ["remote"],
            InjectListChangedBeforeFirstResponse = true,
        };
        _ = runtime.Register(NativeTool("mcp__srv__remote", "squatter"), ctx);
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx,
            Config(failOnStartupError: true),
            Policy(initial: 1, max: 5, attempts: 3),
            new AcpMcpPluginOptions
            {
                TransportFactory = server.CreateTransport,
                // 拒绝后的重连停在待定等待：判据只看首连握手那两轮 tools/list。
                ReconnectDelay = (_, ct) => Task.Delay(Timeout.Infinite, ct),
            },
            runtime);
        try
        {
            var outcome = await supervisor.Ready;
            Assert.NotNull(outcome.Error);
            // 握手期间的 list_changed 先按 contain 跑一轮（占位冲突被容纳并记日志），
            // 随后的严格启动同步再按 throw 失败：总计两次 tools/list。
            await WaitUntilAsync(() => server.ListCalls >= 2, "contained refresh plus strict startup sync");
            Assert.True(
                HasLog(ctx, LogLevel.Error, "tool registration failed, no tools registered"),
                "missing contained refresh conflict log");
            Assert.False(
                HasLog(ctx, LogLevel.Error, "tool re-sync failed"),
                "pending refresh must run with contain options, not throw");
            Assert.Equal("squatter", AssertSuccess(await ExecuteAsync(runtime, "mcp__srv__remote")));
        }
        finally
        {
            await supervisor.DisposeAsync();
        }
    }

    [Fact]
    public async Task ResourceOnlyServerSkipsToolDiscoveryAndRoutesAllResourceOperations()
    {
        var (ctx, tools) = CreateRuntime();
        var resources = new AcpMcpResourceRuntime(ctx);
        await using var server = new TestServer { ToolsCapability = false, ResourcesEnabled = true };
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx,
            Config(),
            Policy(),
            new AcpMcpPluginOptions { TransportFactory = server.CreateTransport },
            tools);
        try
        {
            var outcome = await supervisor.Ready;
            Assert.Null(outcome.Error);
            // 资源专用服务端没有 tools 能力：客户端不发 tools/list，也不注册任何工具。
            Assert.Equal(0, server.ListCalls);

            _ = resources.Register("srv", supervisor.Resources);

            var listed = SuccessOf(await ExecuteAsync(
                tools, "list_mcp_resources", Args(("server", "srv"))));
            var listedText = Assert.IsType<Dsh.Ai.TextBlock>(Assert.Single(listed.Content)).Text;
            Assert.StartsWith("MCP server: srv\n", listedText, StringComparison.Ordinal);
            var listedJson = JsonNode.Parse(listedText["MCP server: srv\n".Length..])!.AsObject();
            var resource = listedJson["resources"]!.AsArray()[0]!.AsObject();
            Assert.Equal("readme", (string?)resource["name"]);
            Assert.Equal("Readme", (string?)resource["title"]);
            Assert.Equal("memo://readme", (string?)resource["uri"]);
            Assert.Equal("Readme doc", (string?)resource["description"]);
            Assert.Equal("text/plain", (string?)resource["mimeType"]);
            Assert.Equal(4, (long?)resource["size"]);
            Assert.Equal(["user"], resource["annotations"]!["audience"]!.AsArray().Select(item => (string?)item));
            Assert.Equal(0.5f, (float?)resource["annotations"]!["priority"]);
            Assert.Equal("2026-01-02T03:04:05+00:00", (string?)resource["annotations"]!["lastModified"]);
            Assert.Equal("https://example.test/icon.png", (string?)resource["icons"]![0]!["src"]);
            Assert.Equal("image/png", (string?)resource["icons"]![0]!["mimeType"]);
            Assert.Equal(["16x16"], resource["icons"]![0]!["sizes"]!.AsArray().Select(item => (string?)item));
            Assert.Equal("light", (string?)resource["icons"]![0]!["theme"]);
            Assert.Equal("list", (string?)resource["_meta"]!["origin"]);
            Assert.Equal(1500, (long?)listedJson["ttlMs"]);
            Assert.Equal("public", (string?)listedJson["cacheScope"]);
            Assert.Equal("opaque-page", (string?)listedJson["nextCursor"]);
            Assert.Equal("t1", (string?)listedJson["_meta"]!["trace"]);
            Assert.Equal("result", (string?)listedJson["resultType"]);

            var listedAgain = SuccessOf(await ExecuteAsync(
                tools, "list_mcp_resources", Args(("server", "srv"), ("cursor", "opaque-page"))));
            Assert.DoesNotContain("nextCursor", Assert.IsType<Dsh.Ai.TextBlock>(Assert.Single(listedAgain.Content)).Text, StringComparison.Ordinal);

            _ = SuccessOf(await ExecuteAsync(
                tools, "list_mcp_resource_templates", Args(("server", "srv"))));
            var templatesPage = SuccessOf(await ExecuteAsync(
                tools, "list_mcp_resource_templates", Args(("server", "srv"), ("cursor", "opaque-page"))));
            var templatesText = Assert.IsType<Dsh.Ai.TextBlock>(Assert.Single(templatesPage.Content)).Text;
            var templatesJson = JsonNode.Parse(templatesText["MCP server: srv\n".Length..])!.AsObject();
            var template = templatesJson["resourceTemplates"]!.AsArray()[0]!.AsObject();
            Assert.Equal("memo", (string?)template["name"]);
            Assert.Equal("Memo", (string?)template["title"]);
            Assert.Equal("memo://{id}", (string?)template["uriTemplate"]);
            Assert.Equal("Memo template", (string?)template["description"]);
            Assert.Equal("text/plain", (string?)template["mimeType"]);
            Assert.Equal(["assistant"], template["annotations"]!["audience"]!.AsArray().Select(item => (string?)item));
            Assert.Equal(1.5f, (float?)template["annotations"]!["priority"]);
            Assert.Equal("https://example.test/template.png", (string?)template["icons"]![0]!["src"]);
            Assert.Equal("template", (string?)template["_meta"]!["origin"]);
            Assert.Equal("private", (string?)templatesJson["cacheScope"]);

            var read = SuccessOf(await ExecuteAsync(
                tools, "read_mcp_resource", Args(("server", "srv"), ("uri", "memo://readme"))));
            var readText = Assert.IsType<Dsh.Ai.TextBlock>(Assert.Single(read.Content)).Text;
            Assert.StartsWith(
                "MCP server: srv\n{\"contents\":[{\"uri\":\"memo://readme\",\"mimeType\":\"text/plain\",\"text\":\"memo\",\"_meta\":{\"origin\":\"read\"",
                readText,
                StringComparison.Ordinal);

            Assert.Equal<string?>([null, "opaque-page"], server.ResourceCursors);
            Assert.Equal<string?>([null, "opaque-page"], server.TemplateCursors);
            Assert.Equal(["memo://readme"], server.ReadUris);
        }
        finally
        {
            await supervisor.DisposeAsync();
        }
    }

    [Fact]
    public async Task ResourceRequestFailsOnTimeoutAndWhenDisconnected()
    {
        var (ctx, tools) = CreateRuntime();
        var resources = new AcpMcpResourceRuntime(ctx);
        var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new TestServer
        {
            ToolsCapability = false,
            ResourcesEnabled = true,
            ReadResourceHandler = async (parameters, ct) =>
            {
                if (parameters!.Uri == "memo://readme")
                {
                    return new ReadResourceResult
                    {
                        Contents =
                        [
                            new TextResourceContents
                            {
                                Uri = "memo://readme",
                                MimeType = "text/plain",
                                Text = "memo",
                            },
                        ],
                    };
                }

                await readStarted.Task.WaitAsync(ct).ConfigureAwait(false);
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                throw new InvalidOperationException("unreachable");
            },
        };
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx,
            Config() with { ToolCallTimeoutMs = 100 },
            Policy(),
            new AcpMcpPluginOptions
            {
                TransportFactory = server.CreateTransport,
                // 超时后的重连停在等待里：本判据只看请求失败与断线拒绝。
                ReconnectDelay = (_, ct) => Task.Delay(Timeout.Infinite, ct),
            },
            tools);
        try
        {
            Assert.Null((await supervisor.Ready).Error);
            _ = resources.Register("srv", supervisor.Resources);

            var read = SuccessOf(await ExecuteAsync(
                tools, "read_mcp_resource", Args(("server", "srv"), ("uri", "memo://readme"))));
            var readText = Assert.IsType<Dsh.Ai.TextBlock>(Assert.Single(read.Content)).Text;
            Assert.StartsWith(
                "MCP server: srv\n{\"contents\":[{\"uri\":\"memo://readme\",\"mimeType\":\"text/plain\",\"text\":\"memo\"}],\"ttlMs\":0,\"cacheScope\":\"private\"",
                readText,
                StringComparison.Ordinal);

            readStarted.TrySetResult();
            var timedOut = await ExecuteAsync(
                tools, "read_mcp_resource", Args(("server", "srv"), ("uri", "memo://slow")));
            var timeoutFailure = FailureOf(timedOut);
            Assert.Contains(
                "mcp-client(srv): resource request timed out after 100ms",
                timeoutFailure.Error.Message,
                StringComparison.Ordinal);
        }
        finally
        {
            await supervisor.DisposeAsync();
        }

        var disconnected = await ExecuteAsync(tools, "list_mcp_resources", Args(("server", "srv")));
        Assert.Contains(
            "mcp-client(srv): server is disconnected",
            FailureOf(disconnected).Error.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResourceRequestDuringHandshakeIsRejectedAsDisconnected()
    {
        var (ctx, tools) = CreateRuntime();
        var resources = new AcpMcpResourceRuntime(ctx);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new TestServer
        {
            ToolsCapability = true,
            ResourcesEnabled = true,
            ListGate = _ => gate.Task,
        };
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx,
            Config(),
            Policy(),
            new AcpMcpPluginOptions
            {
                TransportFactory = server.CreateTransport,
                ReconnectDelay = (_, ct) => Task.Delay(Timeout.Infinite, ct),
            },
            tools);
        try
        {
            _ = resources.Register("srv", supervisor.Resources);
            // 连接已经建立但初始工具同步卡在 ListGate：世代尚未发布，资源请求必须前置拒绝。
            await server.ListStarted.Task.WaitAsync(TimeSpan.FromSeconds(4));
            var result = await ExecuteAsync(tools, "list_mcp_resources", Args(("server", "srv")));
            Assert.Contains(
                "mcp-client(srv): server is disconnected",
                FailureOf(result).Error.Message,
                StringComparison.Ordinal);
        }
        finally
        {
            gate.TrySetResult();
            await supervisor.DisposeAsync();
        }
    }

    [Fact]
    public async Task ResourceRequestPreservesCallerCancellation()
    {
        var (ctx, tools) = CreateRuntime();
        await using var server = new TestServer { ToolsCapability = false, ResourcesEnabled = true };
        var supervisor = new AcpMcpConnectionSupervisor(
            ctx,
            Config(),
            Policy(),
            new AcpMcpPluginOptions { TransportFactory = server.CreateTransport },
            tools);
        try
        {
            Assert.Null((await supervisor.Ready).Error);
            var controller = new AbortController();
            _ = controller.Abort("cancelled");
            var exec = new ToolExecution(
                new ToolCallId("cancel-1"),
                new ToolCallId("cancel-1"),
                "list_mcp_resources",
                new Dictionary<string, object?>(StringComparer.Ordinal),
                controller.Signal);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await supervisor.Resources.RequestAsync(new AcpMcpResourceRequest.ListResources(), exec));
            Assert.Empty(server.ResourceCursors);
        }
        finally
        {
            await supervisor.DisposeAsync();
        }
    }

    // ── 夹具 ──────────────────────────────────────────────────────────────────

    private static AcpMcpStdioConfig Config(bool failOnStartupError = false) =>
        new(
            "srv",
            Environment.ProcessPath!,
            [],
            new Dictionary<string, string>(StringComparer.Ordinal),
            Path.GetTempPath(),
            failOnStartupError);

    private static AcpMcpResolvedReconnectPolicy Policy(
        bool enabled = true,
        int initial = 1,
        int max = 10,
        int attempts = 5) =>
        AcpMcpClient.ResolveReconnectPolicy(
            new AcpMcpReconnectConfig(enabled, initial, max, attempts),
            "mcp-client(srv): reconnect");

    private static (Context Ctx, ToolRuntime Runtime) CreateRuntime()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        return (ctx, new ToolRuntime(ctx, new ToolRuntimeConfig()));
    }

    private static bool HasLog(Context ctx, LogLevel level, string fragment) =>
        ctx.Logger.Errors.Any(entry =>
            entry.Level == level && entry.Message.Contains(fragment, StringComparison.Ordinal));

    private static async Task WaitUntilAsync(Func<bool> condition, string because, int timeoutMs = 4_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail($"timed out waiting for {because}");
            }

            await Task.Delay(10);
        }
    }

    private static ToolDefinition NativeTool(string name, string text) =>
        new(
            new ToolSchema(
                name,
                "Native",
                new Dictionary<string, object?> { ["type"] = "object" }),
            new ToolOutputDefinition(
                Dsh.Tools.JsonSchemaGuard.AssertSupportedJsonSchema(
                    new Dictionary<string, object?> { ["type"] = "string" }),
                (_, value) => [new TextBlock((string)value!)]),
            (_, _) => Task.FromResult<object?>(text));

    private static Task<ToolExecutionResult> ExecuteAsync(
        ToolRuntime runtime,
        string name,
        object? arguments = null) =>
        runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("call-1"),
            name,
            arguments ?? new Dictionary<string, object?>(StringComparer.Ordinal),
            new AbortController().Signal));

    private static Dictionary<string, object?> Args(params (string Key, object? Value)[] pairs)
    {
        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            args[key] = value;
        }

        return args;
    }

    private static ToolExecutionResult.Success SuccessOf(ToolExecutionResult result)
    {
        if (result is ToolExecutionResult.Success success)
        {
            return success;
        }

        var detail = result is ToolExecutionResult.Failure failure ? failure.Error.Message : "unknown result";
        Assert.Fail($"expected success, got failure: {detail}");
        throw new InvalidOperationException();
    }

    private static ToolExecutionResult.Failure FailureOf(ToolExecutionResult result)
    {
        if (result is ToolExecutionResult.Failure failure)
        {
            return failure;
        }

        Assert.Fail("expected failure, got success");
        throw new InvalidOperationException();
    }

    private static string AssertSuccess(ToolExecutionResult result)
    {
        if (result is ToolExecutionResult.Success success
            && success.Content.Count == 1
            && success.Content[0] is TextBlock text)
        {
            return text.Text;
        }

        Assert.Fail($"expected one text block, got {result.GetType().Name}");
        return string.Empty;
    }

    private sealed class TestServer : IAsyncDisposable
    {
        private readonly object _gate = new();
        private readonly List<ServerConnection> _connections = [];
        private readonly List<CancellationTokenSource> _cancellations = [];

        public int ConnectionAttempts;

        public int ListCalls;

        public IReadOnlyList<string> Tools { get; set; } = ["remote"];

        public bool ToolsCapability { get; init; } = true;

        public bool ResourcesEnabled { get; init; }

        public List<string?> ResourceCursors { get; } = [];

        public List<string?> TemplateCursors { get; } = [];

        public List<string> ReadUris { get; } = [];

        public Func<ReadResourceRequestParams, CancellationToken, ValueTask<ReadResourceResult>>? ReadResourceHandler { get; init; }

        public string? ListFailure { get; set; }

        public string? Instructions { get; set; }

        public Func<CancellationToken, Task>? ListGate { get; set; }

        public bool HangClientDispose { get; set; }

        public bool InjectListChangedBeforeFirstResponse { get; set; }

        public TaskCompletionSource ListStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ServerConnection Current
        {
            get
            {
                lock (_gate)
                {
                    return _connections[^1];
                }
            }
        }

        public IClientTransport CreateTransport(AcpMcpClientConfig config)
        {
            var index = Interlocked.Increment(ref ConnectionAttempts);
            var (client, server) = PairTransport.CreatePair();
            client.HangOnDispose = HangClientDispose;
            if (InjectListChangedBeforeFirstResponse)
            {
                server.InjectToolListChangedBeforeNextSend();
            }

            var handlers = new McpServerHandlers
            {
                ListResourcesHandler = (context, _) =>
                {
                    var cursor = context.Params?.Cursor;
                    lock (ResourceCursors)
                    {
                        ResourceCursors.Add(cursor);
                    }

                    return ValueTask.FromResult(new ListResourcesResult
                    {
                        Resources =
                        [
                            new Resource
                            {
                                Name = "readme",
                                Title = "Readme",
                                Uri = "memo://readme",
                                Description = "Readme doc",
                                MimeType = "text/plain",
                                Size = 4,
                                Annotations = new Annotations
                                {
                                    Audience = [Role.User],
                                    Priority = 0.5f,
                                    LastModified = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
                                },
                                Icons =
                                [
                                    new Icon
                                    {
                                        Source = "https://example.test/icon.png",
                                        MimeType = "image/png",
                                        Sizes = ["16x16"],
                                        Theme = "light",
                                    },
                                ],
                                Meta = new JsonObject { ["origin"] = "list" },
                            },
                        ],
                        NextCursor = cursor is null ? "opaque-page" : null,
                        TimeToLive = TimeSpan.FromMilliseconds(1500),
                        CacheScope = CacheScope.Public,
                        ResultType = "result",
                        Meta = new JsonObject { ["trace"] = "t1" },
                    });
                },
                ListResourceTemplatesHandler = (context, _) =>
                {
                    var cursor = context.Params?.Cursor;
                    lock (TemplateCursors)
                    {
                        TemplateCursors.Add(cursor);
                    }

                    return ValueTask.FromResult(new ListResourceTemplatesResult
                    {
                        ResourceTemplates =
                        [
                            new ResourceTemplate
                            {
                                Name = "memo",
                                Title = "Memo",
                                UriTemplate = "memo://{id}",
                                Description = "Memo template",
                                MimeType = "text/plain",
                                Annotations = new Annotations
                                {
                                    Audience = [Role.Assistant],
                                    Priority = 1.5f,
                                },
                                Icons = [new Icon { Source = "https://example.test/template.png" }],
                                Meta = new JsonObject { ["origin"] = "template" },
                            },
                        ],
                        NextCursor = cursor is null ? "opaque-page" : null,
                        CacheScope = CacheScope.Private,
                    });
                },
                ReadResourceHandler = (context, ct) =>
                {
                    var uri = context.Params!.Uri;
                    lock (ReadUris)
                    {
                        ReadUris.Add(uri);
                    }

                    if (ReadResourceHandler is { } handler)
                    {
                        return handler(context.Params!, ct);
                    }

                    return ValueTask.FromResult(new ReadResourceResult
                    {
                        Contents =
                        [
                            new TextResourceContents
                            {
                                Uri = uri,
                                MimeType = "text/plain",
                                Text = "memo",
                                Meta = new JsonObject { ["origin"] = "read" },
                            },
                        ],
                    });
                },
            };
            if (ToolsCapability)
            {
                handlers.ListToolsHandler = async (_, ct) =>
                {
                    Interlocked.Increment(ref ListCalls);
                    ListStarted.TrySetResult();
                    if (ListGate is { } gate)
                    {
                        await gate(ct).ConfigureAwait(false);
                    }

                    if (ListFailure is { } failure)
                    {
                        throw new InvalidOperationException(failure);
                    }

                    return new ListToolsResult
                    {
                        Tools =
                        [
                            .. Tools.Select(name => new Tool
                            {
                                Name = name,
                                Description = $"{name} tool",
                                InputSchema = JsonDocument.Parse("{\"type\":\"object\"}").RootElement.Clone(),
                            }),
                        ],
                    };
                };
                handlers.CallToolHandler = (context, _) => ValueTask.FromResult(new CallToolResult
                {
                    Content = [new TextContentBlock { Text = $"{context.Params?.Name} ok" }],
                });
            }
            var serverOptions = new McpServerOptions
            {
                ServerInfo = new Implementation { Name = "fixture", Version = "1.0.0" },
                ServerInstructions = Instructions,
                Capabilities = new ServerCapabilities
                {
                    Tools = ToolsCapability ? new ToolsCapability() : null,
                    Resources = ResourcesEnabled ? new ResourcesCapability() : null,
                },
                Handlers = handlers,
            };
            var cts = new CancellationTokenSource();
            var running = McpServer.Create(server, serverOptions).RunAsync(cts.Token);
            _ = running.ContinueWith(
                static task => { _ = task.Exception; },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            var connection = new ServerConnection(index, server, cts);
            lock (_gate)
            {
                _connections.Add(connection);
                _cancellations.Add(cts);
            }

            return new PairClientTransport(client);
        }

        public Task SendToolListChangedAsync() =>
            Current.Server.SendFromServerAsync(new JsonRpcNotification
            {
                Method = NotificationMethods.ToolListChangedNotification,
            });

        public async ValueTask DisposeAsync()
        {
            CancellationTokenSource[] cancellations;
            lock (_gate)
            {
                cancellations = [.. _cancellations];
            }

            foreach (var cts in cancellations)
            {
                cts.Cancel();
                cts.Dispose();
            }

            await Task.CompletedTask;
        }
    }

    private sealed record ServerConnection(int Index, PairTransport Server, CancellationTokenSource Cts);

    private sealed class PairClientTransport(PairTransport transport) : IClientTransport
    {
        public string Name => "fixture";

        public Task<ITransport> ConnectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ITransport>(transport);
    }

    private sealed class PairTransport : ITransport
    {
        private readonly Channel<JsonRpcMessage> _incoming =
            Channel.CreateUnbounded<JsonRpcMessage>(new UnboundedChannelOptions { SingleReader = true });

        private PairTransport? _peer;
        private int _completed;
        private int _injectListChangedBeforeNextSend;

        public bool HangOnDispose { get; set; }

        public int DisposeCalls;

        public string SessionId => "fixture";

        public ChannelReader<JsonRpcMessage> MessageReader => _incoming.Reader;

        public static (PairTransport Client, PairTransport Server) CreatePair()
        {
            var client = new PairTransport();
            var server = new PairTransport();
            client._peer = server;
            server._peer = client;
            return (client, server);
        }

        public async Task SendMessageAsync(JsonRpcMessage message, CancellationToken cancellationToken = default)
        {
            message.JsonRpc = "2.0";
            if (Interlocked.Exchange(ref _injectListChangedBeforeNextSend, 0) == 1)
            {
                await _peer!._incoming.Writer.WriteAsync(
                    new JsonRpcNotification
                    {
                        JsonRpc = "2.0",
                        Method = NotificationMethods.ToolListChangedNotification,
                    },
                    cancellationToken).ConfigureAwait(false);
            }

            await _peer!._incoming.Writer.WriteAsync(message, cancellationToken).ConfigureAwait(false);
        }

        public void InjectToolListChangedBeforeNextSend() =>
            Interlocked.Exchange(ref _injectListChangedBeforeNextSend, 1);

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref DisposeCalls);
            if (HangOnDispose)
            {
                return new ValueTask(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously).Task);
            }

            CompleteIncoming();
            return default;
        }

        public void KillClient() => _peer!.CompleteIncoming();

        public Task SendFromServerAsync(JsonRpcMessage message)
        {
            message.JsonRpc = "2.0";
            return _peer!._incoming.Writer.WriteAsync(message).AsTask();
        }

        private void CompleteIncoming()
        {
            if (Interlocked.Exchange(ref _completed, 1) == 0)
            {
                _incoming.Writer.TryComplete();
            }
        }
    }
}
