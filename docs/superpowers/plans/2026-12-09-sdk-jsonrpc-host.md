# SDK JSON-RPC Host Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a production SDK JSON-RPC host that composes the existing transport, dispatcher, and `SdkServer` handlers.

**Architecture:** Add `SdkJsonRpcHost` to `Dsh.Sdk`; it creates production handlers from the caller's `Context`, binds `SdkRequestDispatcher` to `JsonRpcLineTransport`, and exposes a notification sink backed by that transport. The host owns only the transport subscription: streams, context, and event-bridge handles remain caller-owned.

**Tech Stack:** C# / .NET 11, `System.Text.Json.Nodes`, existing `Dsh.Sdk.Protocol` transport, xUnit v3.

## Global Constraints

- Do not change JSON-RPC framing, error mapping, handler behavior, or ACP.
- Do not add a Console/stdin/stdout adapter or take ownership of stream reads.
- Do not automatically mount notification bridges or dispose the host `Context`.
- Do not implement the remaining `N016` business-handler gaps.
- `IJsonRpcInput` is push-based, so starting the underlying read loop remains the caller's responsibility.

---

### Task 1: Add the production SDK JSON-RPC host

**Files:**
- Create: `src\Dsh.Sdk\SdkJsonRpcHost.cs`
- Modify: `test\Dsh.Sdk.Tests\SdkProductionWiringTests.cs`

**Interfaces:**
- Consumes: `SdkServer.CreateHandlers(Context, ISdkImageStore?)`, `SdkRequestDispatcher.HandleAsync(string, JsonObject?)`, `JsonRpcLineTransport`, `IJsonRpcInput`, `IJsonRpcOutput`, and `JsonRpcNotificationSink`.
- Produces:
  - `SdkJsonRpcHost(Context context, IJsonRpcInput input, IJsonRpcOutput output, ISdkImageStore? imageStore = null)`
  - `ISdkNotificationSink NotificationSink { get; }`
  - Idempotent `Start()` and idempotent `Dispose()`.
  - `Start()` after disposal throws `ObjectDisposedException`; the exposed notification sink also rejects post-disposal writes with `ObjectDisposedException`.
  - `Dispose()` closes the transport without disposing input, output, or context.

- [ ] **Step 1: Add the end-to-end host assertions**

In `SdkProductionWiringTests`, extract the existing context setup into this helper:

```csharp
private static Context CreateContext()
{
    var ctx = new Context();
    var llm = new LlmRuntime(ctx);
    llm.RegisterAdapter(["mock"], new MinimalAdapter());
    _ = new AgentRegistry(ctx);
    return ctx;
}
```

Replace `T2423TheProductionFactoryWiresTheResumeAndDirectorySetHandlers` with:

```csharp
[Fact]
public async Task T2423TheProductionFactoryWiresTheResumeAndDirectorySetHandlers()
{
    var ctx = CreateContext();
    var pair = Pair.Create();
    var host = new SdkJsonRpcHost(ctx, pair.AInput, pair.AOutput);
    host.Start();
    pair.B.Start();
    try
    {
        Assert.Equal(
            ServerInfoJson,
            (await pair.B.RequestAsync("initialize", new JsonObject
            {
                ["cwd"] = ".", ["provider"] = "mock", ["model"] = "mock",
            }))?.ToJsonString());

        var resume = await FailureAsync(pair, "session/resume", new JsonObject { ["sessionId"] = "s" });
        Assert.Equal("no agent factory registered (load an agent-loop plugin)", resume);

        var set = await FailureAsync(pair, "session/working-directory/set", new JsonObject
        {
            ["sessionId"] = "s", ["path"] = ".",
        });
        Assert.Equal("unknown SDK session: s", set);
    }
    finally
    {
        host.Dispose();
        pair.Close();
        await ctx.Fiber.DisposeAsync();
    }
}
```

Add these two tests to the same class. They use the existing `Pair`, `PassThroughInput`, `WireOutput`, and `MinimalAdapter` fixtures:

```csharp
[Fact]
public async Task NotificationSinkWritesAOneWayFrameWithoutAnId()
{
    var ctx = CreateContext();
    var pair = Pair.Create();
    var host = new SdkJsonRpcHost(ctx, pair.AInput, pair.AOutput);
    var received = new List<(string Method, JsonObject Parameters)>();
    pair.B.OnNotification((method, parameters) => received.Add((method, parameters)));
    host.Start();
    pair.B.Start();
    try
    {
        host.NotificationSink.Notify(
            "session.status",
            new JsonObject { ["sessionId"] = "s" });

        Assert.Single(received);
        Assert.Equal("session.status", received[0].Method);
        Assert.Equal("{\"sessionId\":\"s\"}", received[0].Parameters.ToJsonString());
        Assert.Equal(
            "{\"jsonrpc\":\"2.0\",\"method\":\"session.status\",\"params\":{\"sessionId\":\"s\"}}",
            pair.AOutput.Chunks[0].TrimEnd('\n'));
        Assert.DoesNotContain("\"id\"", pair.AOutput.Chunks[0]);
    }
    finally
    {
        host.Dispose();
        pair.Close();
        await ctx.Fiber.DisposeAsync();
    }
}

[Fact]
public async Task StartIsIdempotentAndDisposeDetachesWithoutOwningTheContextOrStreams()
{
    var ctx = CreateContext();
    var pair = Pair.Create();
    var host = new SdkJsonRpcHost(ctx, pair.AInput, pair.AOutput);
    var notificationSink = host.NotificationSink;
    try
    {
        host.Start();
        host.Start();
        Assert.Equal(1, pair.AInput.Subscriptions);

        host.Dispose();
        host.Dispose();
        Assert.Equal(0, pair.AInput.Subscriptions);

        var outputCount = pair.AOutput.Chunks.Count;
        Assert.Throws<ObjectDisposedException>(
            () => notificationSink.Notify("after.dispose", new JsonObject()));
        Assert.Equal(outputCount, pair.AOutput.Chunks.Count);

        pair.AInput.Feed("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"shutdown\"}\n");
        Assert.Equal(outputCount, pair.AOutput.Chunks.Count);

        pair.AOutput.Write("still-open");
        Assert.Equal("still-open", pair.AOutput.Chunks[^1]);

        var marker = new object();
        _ = ctx.Provide("after-host", marker);
        Assert.Same(marker, ctx.Get<object>("after-host"));
        Assert.Throws<ObjectDisposedException>(host.Start);
    }
    finally
    {
        host.Dispose();
        pair.Close();
        await ctx.Fiber.DisposeAsync();
    }
}
```

- [ ] **Step 2: Run the focused tests and confirm the missing-host failure**

Run:

```powershell
dotnet test test\Dsh.Sdk.Tests\Dsh.Sdk.Tests.csproj -c Release --filter FullyQualifiedName~SdkProductionWiringTests
```

Expected: compilation fails because `SdkJsonRpcHost` does not exist yet. Do not treat this compile failure as the final result.

- [ ] **Step 3: Implement the host with one-shot, non-owning lifecycle**

Create `src\Dsh.Sdk\SdkJsonRpcHost.cs`:

```csharp
namespace Dsh.Sdk;

using Dsh.Cordis;
using Dsh.Sdk.Protocol;

public sealed class SdkJsonRpcHost : IDisposable
{
    private readonly JsonRpcLineTransport _transport;
    private bool _started;
    private bool _disposed;

    /// <summary>Creates an SDK JSON-RPC endpoint over caller-owned input/output.</summary>
    public SdkJsonRpcHost(
        Context context,
        IJsonRpcInput input,
        IJsonRpcOutput output,
        ISdkImageStore? imageStore = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);

        _transport = new JsonRpcLineTransport(input, output);
        var dispatcher = new SdkRequestDispatcher(SdkServer.CreateHandlers(context, imageStore));
        _transport.OnRequest(dispatcher.HandleAsync);
        NotificationSink = new JsonRpcNotificationSink(_transport);
    }

    /// <summary>Notification output that writes through this host's transport.</summary>
    public ISdkNotificationSink NotificationSink { get; }

    /// <summary>Starts receiving JSON-RPC frames. Repeated calls are harmless.</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started) return;

        _transport.Start();
        _started = true;
    }

    /// <summary>Closes this host's transport without disposing caller-owned input/output or Context.</summary>
    public void Dispose()
    {
        if (_disposed) return;

        _disposed = true;
        _transport.Close();
    }
}
```

Keep the file's normal namespace/import ordering consistent with neighboring C# files. Do not add stream ownership or event-bridge mounting to this type.

- [ ] **Step 4: Run the focused SDK service tests**

Run:

```powershell
dotnet test test\Dsh.Sdk.Tests\Dsh.Sdk.Tests.csproj -c Release --filter FullyQualifiedName~SdkProductionWiringTests
```

Expected: all selected tests pass with zero failures; initialize traverses the host, notification frames omit `id`, and lifecycle assertions pass.

- [ ] **Step 5: Run protocol and ACP regression suites**

Run:

```powershell
dotnet test test\Dsh.Sdk.Protocol.Tests\Dsh.Sdk.Protocol.Tests.csproj -c Release
dotnet test test\Dsh.Acp.Tests\Dsh.Acp.Tests.csproj -c Release
```

Expected: both suites pass with zero failures; no transport framing or ACP behavior changes.

- [ ] **Step 6: Commit the implementation**

```powershell
git add -- src\Dsh.Sdk\SdkJsonRpcHost.cs test\Dsh.Sdk.Tests\SdkProductionWiringTests.cs
git commit -m "feat: add SDK JSON-RPC host" -m "Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```
