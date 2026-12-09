# ACP Autonomous Cancellation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make callback-enabled ACP hosts delegate `session/cancel` to autonomous session work when no ACP prompt is active.

**Architecture:** Preserve the existing registration and host constructor signatures, and add overloads that require an `Action<string>` for autonomous cancellation. The handler atomically chooses between cancelling an active prompt and invoking the callback; a test-only fake callback verifies the protocol seam without composing a real Agent.

**Tech Stack:** C# 15, .NET SDK 11.0.100, xUnit v3, `Dsh.Acp`.

## Global Constraints

- Keep the existing `AcpBridgeHandlers.Register` and `AcpBridgeHost` constructor signatures.
- New callback-enabled overloads require a non-null `Action<string>`.
- The injected action is synchronous and must not throw.
- Unknown sessions remain no-op notifications; notifications emit no response frame.
- Do not compose, own, or restore a real ACP Agent or persistence session.
- Do not claim N008 or B5 is complete.

---

## File Map

| File | Responsibility |
|---|---|
| `src/Dsh.Acp/AcpPromptCancellation.cs` | Coordinate active prompt cancellation with prompt start and finish; expose `TryCancel`. |
| `src/Dsh.Acp/AcpBridgeHandlers.cs` | Preserve the old registration API and add callback-enabled cancellation dispatch. |
| `src/Dsh.Acp/AcpBridgeHost.cs` | Preserve the old host constructor and forward the new callback-enabled overload. |
| `test/Dsh.Acp.Tests/AcpBridgeHandlersTests.cs` | Verify prompt-vs-autonomous cancellation and unknown-session behavior. |
| `test/Dsh.Acp.Tests/AcpBridgeHostTests.cs` | Verify a wire notification reaches the callback-enabled host action. |
| `porting/differences.jsonl` | Record the exact ACP handler cancellation seam as resolved for the callback-enabled path. |
| `porting/02-differences.md` | Regenerate the rendered ledger; do not edit the rendered table by hand. |

## Task 1: Add race-safe prompt cancellation result

**Files:**
- Modify: `src/Dsh.Acp/AcpPromptCancellation.cs`
- Test: `test/Dsh.Acp.Tests/AcpBridgeHandlersTests.cs`

**Interfaces:**
- Produces: `bool AcpPromptCancellation.TryCancel(string sessionId)`.
- Preserves: `void AcpPromptCancellation.Cancel(string sessionId)`.

- [ ] **Step 1: Verify the upstream reference lock**

Run before changing source or tests:

```powershell
python C:\Users\geffz\.copilot\skills\cross-lang-porting\scripts\reference_lock.py check --repo E:\GitHub\deepseek-harness --dest porting\reference-lock.json
```

Expected: `OK` for commit `687f282e8625c6b8d11ff58211a90524be2e4317`.

- [ ] **Step 2: Add the failing `TryCancel` test**

Add this test beside the existing direct cancellation tests:

```csharp
[Fact]
public void T2590TryCancelReportsWhetherPromptWasActive()
{
    var cancellations = new AcpPromptCancellation();
    var token = cancellations.Start("sess_000001", CancellationToken.None);

    Assert.True(cancellations.TryCancel("sess_000001"));
    Assert.True(token.IsCancellationRequested);

    cancellations.Finish("sess_000001");
    Assert.False(cancellations.TryCancel("sess_000001"));
}
```

- [ ] **Step 3: Run the test and verify it fails because `TryCancel` does not exist**

Run:

```powershell
dotnet test test\Dsh.Acp.Tests\Dsh.Acp.Tests.csproj --filter "FullyQualifiedName~T2590TryCancelReportsWhetherPromptWasActive"
```

Expected: compilation fails with the missing `TryCancel` member.

- [ ] **Step 4: Implement the cancellation result without changing `Cancel`**

Add a private gate and coordinate access to `_active` in `Start`, `TryCancel`, `Finish`, and `IsActive`. Keep `_running` and `CancelAndWaitAsync` behavior unchanged. The new method and compatibility wrapper are:

```csharp
public bool TryCancel(string sessionId)
{
    ArgumentNullException.ThrowIfNull(sessionId);
    lock (_activeGate)
    {
        if (!_active.TryGetValue(sessionId, out var source)) return false;
        source.Cancel();
        return true;
    }
}

public void Cancel(string sessionId) => TryCancel(sessionId);
```

`Start` must acquire the same gate before assigning `_active[sessionId]` and returning `source.Token`. `Finish` must acquire it before removing and disposing the active source. `IsActive` must read `_active` under that gate. This makes the returned `TryCancel` result agree with the active-prompt state rather than relying on a separate check followed by cancellation.

- [ ] **Step 5: Run the focused test and verify it passes**

Run:

```powershell
dotnet test test\Dsh.Acp.Tests\Dsh.Acp.Tests.csproj --filter "FullyQualifiedName~T2590TryCancelReportsWhetherPromptWasActive"
```

Expected: 1 passed, 0 failed.

- [ ] **Step 6: Commit the independently tested change**

```powershell
git add -- src\Dsh.Acp\AcpPromptCancellation.cs test\Dsh.Acp.Tests\AcpBridgeHandlersTests.cs
git commit -m "fix: expose ACP prompt cancellation outcome" -m "Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```

## Task 2: Delegate idle-session cancellation from handlers

**Files:**
- Modify: `src/Dsh.Acp/AcpBridgeHandlers.cs`
- Test: `test/Dsh.Acp.Tests/AcpBridgeHandlersTests.cs`

**Interfaces:**
- Consumes: `bool AcpPromptCancellation.TryCancel(string sessionId)` from Task 1.
- Produces: a `Register` overload with required `Action<string> cancelAutonomousWork`.

- [ ] **Step 1: Add the failing idle-session callback test**

Extend the local `Make` helper with a final optional test-only parameter named `cancelAutonomousWork`. Keep its current parameter list and append this parameter:

```csharp
Action<string>? cancelAutonomousWork = null
```

After constructing `table` and `registry`, keep the existing `AcpBridgeHandlers.Register` call when the callback is null. When it is non-null, call the overload with `cancelAutonomousWork` as the third argument and forward the same remaining values in the existing order:

```csharp
if (cancelAutonomousWork is null)
{
    AcpBridgeHandlers.Register(
        table, registry, imagePromptEnabled, configOptionsFactory, modelControlFactory,
        promptExecutor, sessionUpdateSink, closeFlusher, realPath, admissionServices,
        isLiveElsewhere, mcpMounter, personaRenderer);
}
else
{
    AcpBridgeHandlers.Register(
        table, registry, cancelAutonomousWork, imagePromptEnabled, configOptionsFactory,
        modelControlFactory, promptExecutor, sessionUpdateSink, closeFlusher, realPath,
        admissionServices, isLiveElsewhere, mcpMounter, personaRenderer);
}
```

The existing call uses the original overload with `imagePromptEnabled` as the third argument.

Add:

```csharp
[Fact]
public async Task T2591CancelWithoutAnActivePromptDelegatesToAutonomousWork()
{
    var cancelledSessions = new List<string>();
    var (dispatcher, output, _) = Make(cancelAutonomousWork: cancelledSessions.Add);
    var created = await SendAsync(dispatcher, output, "session/new",
        new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
    var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
    var frameCount = output.Frames.Count;

    await SendNotificationAsync(
        dispatcher, "session/cancel", new JsonObject { ["sessionId"] = sessionId });

    Assert.Equal(sessionId, Assert.Single(cancelledSessions));
    Assert.Equal(frameCount, output.Frames.Count);
}
```

- [ ] **Step 2: Run the focused test and verify it fails before implementation**

Run:

```powershell
dotnet test test\Dsh.Acp.Tests\Dsh.Acp.Tests.csproj --filter "FullyQualifiedName~T2591CancelWithoutAnActivePromptDelegatesToAutonomousWork"
```

Expected: compilation fails because the helper and callback-enabled registration overload do not yet accept the callback.

- [ ] **Step 3: Add the compatible registration overload and branch**

Keep the current public `Register` signature and make it forward to a private `RegisterCore` with a null cancellation action. Add this overload, which forwards to the same core after validating the callback:

```csharp
public static void Register(
    AcpHandlerTable table,
    AcpSessionRegistry registry,
    Action<string> cancelAutonomousWork,
    bool imagePromptEnabled = false,
    Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory = null,
    Func<string, AcpModelControl>? modelControlFactory = null,
    AcpPromptExecutor? promptExecutor = null,
    Action<string, JsonObject>? sessionUpdateSink = null,
    Func<string, Task>? closeFlusher = null,
    Func<string, string>? realPath = null,
    AcpAdmissionServices? admissionServices = null,
    Func<string, bool>? isLiveElsewhere = null,
    Func<string, IReadOnlyList<AcpMcpServer>, string, ValueTask>? mcpMounter = null,
    Func<ModelSelection, string?>? personaRenderer = null)
{
    ArgumentNullException.ThrowIfNull(cancelAutonomousWork);
    RegisterCore(
        table, registry, cancelAutonomousWork, imagePromptEnabled, configOptionsFactory,
        modelControlFactory, promptExecutor, sessionUpdateSink, closeFlusher, realPath,
        admissionServices, isLiveElsewhere, mcpMounter, personaRenderer);
}
```

Define `RegisterCore` with the same parameters as the existing `Register` method, plus a nullable `Action<string>? cancelAutonomousWork` as its third parameter and without optional defaults. Move the current registration body into it unchanged except for the `session/cancel` branch below.

The public legacy overload forwards its parameters in this order:
`table`, `registry`, `null`, `imagePromptEnabled`, `configOptionsFactory`,
`modelControlFactory`, `promptExecutor`, `sessionUpdateSink`, `closeFlusher`,
`realPath`, `admissionServices`, `isLiveElsewhere`, `mcpMounter`,
`personaRenderer`.

In the notification handler, retain the current string/session validation, then use the result of `TryCancel`:

```csharp
var sessionId = sessionNode.GetValue<string>();
if (!registry.Contains(sessionId)) return;
if (!cancellations.TryCancel(sessionId)) cancelAutonomousWork?.Invoke(sessionId);
```

- [ ] **Step 4: Extend the active-prompt and unknown-session tests**

Add this regression test using the existing prompt executor pattern:

```csharp
[Fact]
public async Task T2592CancelOfActivePromptDoesNotDelegateAutonomousWork()
{
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var cancelledSessions = new List<string>();
    var (dispatcher, output, _) = Make(
        promptExecutor: async (_, _, token) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new AcpPromptResult("cancelled");
            }

            return new AcpPromptResult("end_turn");
        },
        cancelAutonomousWork: cancelledSessions.Add);
    var created = await SendAsync(dispatcher, output, "session/new",
        new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
    var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
    var promptTask = SendAsync(dispatcher, output, "session/prompt", new JsonObject
    {
        ["sessionId"] = sessionId,
        ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hang" }),
    });
    await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

    await SendNotificationAsync(
        dispatcher, "session/cancel", new JsonObject { ["sessionId"] = sessionId });

    var response = await promptTask.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal("cancelled", response["result"]!["stopReason"]!.GetValue<string>());
    Assert.Empty(cancelledSessions);
}
```

Update `T288CancellingAnUnknownSessionIsANoOp` as follows, keeping its existing notification payload:

```csharp
var cancelledSessions = new List<string>();
var (dispatcher, output, _) = Make(cancelAutonomousWork: cancelledSessions.Add);

await SendNotificationAsync(
    dispatcher, "session/cancel", new JsonObject { ["sessionId"] = "sess_missing" });

Assert.Empty(cancelledSessions);
Assert.Empty(output.Frames);
```

- [ ] **Step 5: Run all handler cancellation tests**

Run:

```powershell
dotnet test test\Dsh.Acp.Tests\Dsh.Acp.Tests.csproj --filter "FullyQualifiedName~T2590|FullyQualifiedName~T2591|FullyQualifiedName~T2592|FullyQualifiedName~T287|FullyQualifiedName~T288|FullyQualifiedName~T289"
```

Expected: all selected tests pass; the callback is used only for a valid session without an active prompt.

- [ ] **Step 6: Commit the independently tested handler change**

```powershell
git add -- src\Dsh.Acp\AcpBridgeHandlers.cs test\Dsh.Acp.Tests\AcpBridgeHandlersTests.cs
git commit -m "fix: delegate ACP idle cancellation" -m "Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```

## Task 3: Expose the callback through the assembled host

**Files:**
- Modify: `src/Dsh.Acp/AcpBridgeHost.cs`
- Test: `test/Dsh.Acp.Tests/AcpBridgeHostTests.cs`

**Interfaces:**
- Consumes: the callback-enabled `AcpBridgeHandlers.Register` overload from Task 2.
- Produces: an `AcpBridgeHost` constructor overload that requires `Action<string> cancelAutonomousWork`.

- [ ] **Step 1: Add the failing assembled-host wire test**

Add this test to `AcpBridgeHostTests`:

```csharp
[Fact]
public async Task T2593AnAssembledBridgeDelegatesIdleCancellation()
{
    var input = new FakeInput();
    var output = new RecordingOutput();
    var cancelledSessions = new List<string>();
    using var host = new AcpBridgeHost(input, output, cancelledSessions.Add);

    input.Feed(new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = "new",
        ["method"] = "session/new",
        ["params"] = new JsonObject
        {
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(),
        },
    }.ToJsonString());
    await host.DrainAsync();
    var sessionId = JsonNode.Parse(output.Frames[0])!["result"]!["sessionId"]!.GetValue<string>();
    var frameCount = output.Frames.Count;

    input.Feed(new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["method"] = "session/cancel",
        ["params"] = new JsonObject { ["sessionId"] = sessionId },
    }.ToJsonString());
    await host.DrainAsync();

    Assert.Equal(sessionId, Assert.Single(cancelledSessions));
    Assert.Equal(frameCount, output.Frames.Count);
}
```

- [ ] **Step 2: Run the focused host test and verify it fails before implementation**

Run:

```powershell
dotnet test test\Dsh.Acp.Tests\Dsh.Acp.Tests.csproj --filter "FullyQualifiedName~T2593AnAssembledBridgeDelegatesIdleCancellation"
```

Expected: compilation fails because `AcpBridgeHost` has no constructor overload accepting the callback.

- [ ] **Step 3: Add the host overload while preserving the original constructor**

Keep the existing public constructor signature. Add a public overload with `Action<string> cancelAutonomousWork` as the required third argument and validate it. Use a private nested wrapper to let both public constructors delegate to one private constructor without changing the existing optional parameter list:

```csharp
private sealed record AutonomousCancellation(Action<string>? Callback);

public AcpBridgeHost(
    IJsonRpcInput input,
    IJsonRpcOutput output,
    bool imagePromptEnabled = false,
    Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory = null,
    Func<string, AcpModelControl>? modelControlFactory = null,
    AcpPromptExecutor? promptExecutor = null,
    Func<string, Task>? closeFlusher = null,
    Func<string, string>? realPath = null,
    AcpAdmissionServices? admissionServices = null,
    Func<string, bool>? isLiveElsewhere = null,
    Func<string, IReadOnlyList<AcpMcpServer>, string, ValueTask>? mcpMounter = null,
    Func<ModelSelection, string?>? personaRenderer = null)
    : this(input, output, new AutonomousCancellation(null), imagePromptEnabled,
        configOptionsFactory, modelControlFactory, promptExecutor, closeFlusher, realPath,
        admissionServices, isLiveElsewhere, mcpMounter, personaRenderer)
{
}

public AcpBridgeHost(
    IJsonRpcInput input,
    IJsonRpcOutput output,
    Action<string> cancelAutonomousWork,
    bool imagePromptEnabled = false,
    Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory = null,
    Func<string, AcpModelControl>? modelControlFactory = null,
    AcpPromptExecutor? promptExecutor = null,
    Func<string, Task>? closeFlusher = null,
    Func<string, string>? realPath = null,
    AcpAdmissionServices? admissionServices = null,
    Func<string, bool>? isLiveElsewhere = null,
    Func<string, IReadOnlyList<AcpMcpServer>, string, ValueTask>? mcpMounter = null,
    Func<ModelSelection, string?>? personaRenderer = null)
    : this(input, output,
        new AutonomousCancellation(cancelAutonomousWork
            ?? throw new ArgumentNullException(nameof(cancelAutonomousWork))),
        imagePromptEnabled, configOptionsFactory, modelControlFactory, promptExecutor,
        closeFlusher, realPath, admissionServices, isLiveElsewhere, mcpMounter, personaRenderer)
{
}
```

Add a private constructor whose third parameter is `AutonomousCancellation` and whose remaining parameters match the existing constructor, with optional defaults removed. Keep the current initialization order there: validate input and output; create the session-update sink; optionally create `ConfigCatalog`; call the legacy or callback-enabled `Register` overload according to `cancellation.Callback`; assign `Dispatcher` and `InputBridge`; start the bridge and then the startable input.

- [ ] **Step 4: Run assembled-host and legacy-constructor tests**

Run:

```powershell
dotnet test test\Dsh.Acp.Tests\Dsh.Acp.Tests.csproj --filter "FullyQualifiedName~T2593|FullyQualifiedName~T233|FullyQualifiedName~T234|FullyQualifiedName~T235"
```

Expected: the callback-enabled notification reaches the injected action, and existing host initialization, session flow, and legacy construction tests remain green.

- [ ] **Step 5: Commit the independently tested host change**

```powershell
git add -- src\Dsh.Acp\AcpBridgeHost.cs test\Dsh.Acp.Tests\AcpBridgeHostTests.cs
git commit -m "feat: expose ACP autonomous cancellation host seam" -m "Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```

## Task 4: Record the porting difference and validate the ACP project

**Files:**
- Modify: `porting/differences.jsonl`
- Regenerate: `porting/02-differences.md`

- [ ] **Step 1: Register the exact cancellation seam**

Run:

```powershell
python porting\scripts\diff_register.py new --prefix N --title "ACP session/cancel delegates autonomous work" --what "A valid session with no active ACP prompt previously had no handler action corresponding to upstream AcpSession.cancel() calling agent.cancel({ kind: 'user' })." --cause "The handler owned prompt cancellation state but had no injected session-level cancellation action." --decision "Resolved for callback-enabled Register and Host overloads; existing overloads remain prompt-only, and real Agent composition remains out of scope." --test "AcpBridgeHandlersTests.T2591,T2592,T287,T288; AcpBridgeHostTests.T2593" --status resolved --created 2026-12-09
```

Expected: the script allocates the next unused `N` identifier and adds one record to `porting/differences.jsonl`.

- [ ] **Step 2: Render and lint the canonical difference ledger**

Run:

```powershell
python porting\scripts\diff_register.py render
python porting\scripts\diff_register.py check
```

Expected: both commands succeed; the generated `02-differences.md` render matches `differences.jsonl`.

- [ ] **Step 3: Run the complete ACP test project**

Run:

```powershell
dotnet test test\Dsh.Acp.Tests\Dsh.Acp.Tests.csproj -c Release
```

Expected: the ACP project reports zero failed tests.

- [ ] **Step 4: Commit the ledger and generated render**

```powershell
git add -- porting\differences.jsonl porting\02-differences.md
git commit -m "docs: record ACP autonomous cancellation parity" -m "Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```
