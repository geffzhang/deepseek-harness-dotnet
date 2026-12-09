# ACP Prompt Single-Flight Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Enforce one in-flight `session/prompt` per ACP session at the handler boundary.

**Architecture:** Reuse `AcpPromptSlot` and coordinate its lease with prompt cancellation registration in `AcpPromptCancellation`. Split session validation from content validation without changing the existing public gate API, then wire reservation, cleanup, and response settlement through `AcpBridgeHandlers`.

**Tech Stack:** C# / .NET 11 (`net11.0`), xunit.v3, `System.Text.Json.Nodes`.

## Global Constraints

- The locked behavior source is `deepseek-harness@687f282e8625c6b8d11ff58211a90524be2e4317`.
- A second concurrent `session/prompt` for the same session fails with JSON-RPC invalid-params code `-32602` and message `a prompt is already in flight for this session`.
- For a known active session, reserve its per-session slot before validating prompt content or starting asynchronous admission.
- Reservation and creation/registration of the linked prompt cancellation source are one coordinated transition.
- The slot lease remains held until the handler has completed its full success or failure path and constructed its result for the JSON-RPC dispatcher.
- If close's bounded drain returns after timeout while the executor is still running, keep the occupied slot across resume.
- Preserve the existing `AcpBridgeHandlers.Register` and `AcpBridgeHost` constructor signatures and the callback-enabled overloads.
- Keep the existing injected `AcpPromptExecutor`; do not compose or own a real ACP Agent.
- Do not change cancellation-versus-error mapping, prompt settlement policy, persistence formats, or resume behavior.

## File Structure

- `src/Dsh.Acp/AcpPromptRequestGate.cs` — separate session admission from prompt-array admission; preserve public `Admit`.
- `src/Dsh.Acp/AcpPromptCancellation.cs` — coordinate per-session slots, linked tokens, close completion tracking, and deferred slot retirement.
- `src/Dsh.Acp/AcpBridgeHandlers.cs` — reserve before content admission, retain the lease through result creation, and retire slot state on rollback/close.
- `test/Dsh.Acp.Tests/AcpBridgeHandlersTests.cs` — wire-level concurrency, precedence, cancellation, failure, and close-timeout/resume regressions.
- `porting/differences.jsonl` and the rendered table in `porting/02-differences.md` — register and resolve the verified upstream behavior gap using `porting/scripts/diff_register.py`.
- `docs/superpowers/specs/2026-12-09-acp-prompt-single-flight-design.md` — approved behavior contract; implementation must remain within it.

---

### Task 1: Lock the Wire-Level Contract With Failing Tests

**Files:**
- Modify: `test/Dsh.Acp.Tests/AcpBridgeHandlersTests.cs`
- Modify: `porting/differences.jsonl`
- Generated: `porting/02-differences.md`

**Interfaces:**
- Consumes: existing `Make`, `SendAsync`, `SendRawAsync`, `PromptFor`, `ImagePromptFor`, and `ImageServices` test helpers.
- Produces: JSON-RPC regression tests proving single-flight behavior and an `N039` gap record.

- [ ] **Step 1: Add a same-session overlap and error-precedence test**

Use explicit request IDs with `SendRawAsync` whenever requests overlap; `SendAsync` derives IDs from the current frame count and is not suitable for concurrent calls.

```csharp
[Fact]
public async Task T400APromptRejectsSecondSameSessionBeforeAdmittingMalformedContent()
{
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var calls = 0;
    var (dispatcher, output, _) = Make(promptExecutor: async (_, _, token) =>
    {
        if (Interlocked.Increment(ref calls) == 1)
        {
            started.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
        }
        return new AcpPromptResult("end_turn");
    });
    var created = await SendAsync(dispatcher, output, "session/new",
        new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
    var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
    var first = SendRawAsync(dispatcher, "single-flight-first", "session/prompt", PromptFor(sessionId));

    try
    {
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await SendRawAsync(dispatcher, "single-flight-second", "session/prompt", PromptFor(sessionId));
        var second = JsonNode.Parse(output.Frames[^1])!.AsObject();
        Assert.Equal(-32602, second["error"]!["code"]!.GetValue<int>());
        Assert.Equal("a prompt is already in flight for this session",
            second["error"]!["message"]!.GetValue<string>());

        await SendRawAsync(dispatcher, "single-flight-malformed", "session/prompt",
            new JsonObject { ["sessionId"] = sessionId, ["prompt"] = "not-an-array" });
        var malformed = JsonNode.Parse(output.Frames[^1])!.AsObject();
        Assert.Equal(-32602, malformed["error"]!["code"]!.GetValue<int>());
        Assert.Equal("a prompt is already in flight for this session",
            malformed["error"]!["message"]!.GetValue<string>());
        Assert.False(first.IsCompleted);
    }
    finally
    {
        release.TrySetResult();
    }

    await first.WaitAsync(TimeSpan.FromSeconds(5));
}
```

- [ ] **Step 2: Add a cross-session concurrency test**

Create two sessions, start each prompt with `SendRawAsync` and unique IDs, and use one release gate in the executor. Wait for both executor-entry signals before releasing either prompt; assert both request tasks are still pending. This proves the guard is per-session rather than global.

```csharp
[Fact]
public async Task T401PromptsInDifferentSessionsRunConcurrently()
{
    var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var firstSessionId = string.Empty;
    var secondSessionId = string.Empty;
    var (dispatcher, output, _) = Make(promptExecutor: async (sessionId, _, _) =>
    {
        if (sessionId == firstSessionId) firstStarted.TrySetResult();
        if (sessionId == secondSessionId) secondStarted.TrySetResult();
        await release.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        return new AcpPromptResult("end_turn");
    });
    var firstCreated = await SendAsync(dispatcher, output, "session/new",
        new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
    var secondCreated = await SendAsync(dispatcher, output, "session/new",
        new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
    firstSessionId = firstCreated["result"]!["sessionId"]!.GetValue<string>();
    secondSessionId = secondCreated["result"]!["sessionId"]!.GetValue<string>();
    var first = SendRawAsync(dispatcher, "parallel-first", "session/prompt", PromptFor(firstSessionId));
    var second = SendRawAsync(dispatcher, "parallel-second", "session/prompt", PromptFor(secondSessionId));

    try
    {
        await Task.WhenAll(firstStarted.Task, secondStarted.Task).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted);
    }
    finally
    {
        release.TrySetResult();
    }

    await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
}
```

- [ ] **Step 3: Add a failure-release test**

Use an executor that returns `Task.FromException<AcpPromptResult>(new IOException("boom"))` on its first call and `Task.FromResult(new AcpPromptResult("end_turn"))` on its second. Assert the first response is `-32603` and the next prompt succeeds.

```csharp
[Fact]
public async Task T402FailedPromptReleasesItsSingleFlightSlot()
{
    var calls = 0;
    var (dispatcher, output, _) = Make(promptExecutor: (_, _, _) =>
        Interlocked.Increment(ref calls) == 1
            ? Task.FromException<AcpPromptResult>(new IOException("boom"))
            : Task.FromResult(new AcpPromptResult("end_turn")));
    await SendAsync(dispatcher, output, "session/new",
        new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

    var failed = await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));
    Assert.Equal(-32603, failed["error"]!["code"]!.GetValue<int>());

    var retry = await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));
    Assert.Equal("end_turn", retry["result"]!["stopReason"]!.GetValue<string>());
}
```

- [ ] **Step 4: Add admission-cancellation and close-timeout/resume tests**

For admission cancellation, configure `Make` with `imagePromptEnabled: true`, `cancelAutonomousWork`, and `ImageServices(true, [], save)` where `save` signals entry and waits on the supplied cancellation token. Send an image prompt, wait for the save callback, send `session/cancel`, await the prompt, assert the autonomous callback count is zero, and verify a later text prompt succeeds.

```csharp
[Fact]
public async Task T403CancelDuringImageAdmissionTargetsThePrompt()
{
    var admissionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var autonomousCalls = 0;
    var services = ImageServices(true, [], async (_, token) =>
    {
        admissionStarted.TrySetResult();
        await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
        return Array.Empty<ImageAttachmentRef>();
    });
    var control = NewControl(Route("high"), includePlainModel: true);
    var (dispatcher, output, _) = Make(
        imagePromptEnabled: true,
        modelControlFactory: _ => control,
        promptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")),
        admissionServices: services,
        cancelAutonomousWork: _ => Interlocked.Increment(ref autonomousCalls));
    await SendAsync(dispatcher, output, "session/new",
        new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

    var prompt = SendRawAsync(dispatcher, "admission-prompt", "session/prompt",
        ImagePromptFor("sess_000001", "AQ=="));
    await admissionStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
    await SendNotificationAsync(dispatcher, "session/cancel",
        new JsonObject { ["sessionId"] = "sess_000001" });
    await prompt.WaitAsync(TimeSpan.FromSeconds(5));

    Assert.Equal(0, autonomousCalls);
    var retry = await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));
    Assert.Equal("end_turn", retry["result"]!["stopReason"]!.GetValue<string>());
}
```

For close timeout, configure `configOptionsFactory` to return an empty options list and an executor that ignores its token while waiting on a release signal. Start a prompt, close its session (the existing drain timeout is five seconds), resume the session, and assert a second prompt receives the exact in-flight error. Release and await the original prompt, then assert a later prompt succeeds.

```csharp
[Fact]
public async Task T404ResumeRetainsAnOccupiedSlotAfterCloseDrainTimeout()
{
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var calls = 0;
    var (dispatcher, output, _) = Make(
        configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
        promptExecutor: async (_, _, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                started.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            return new AcpPromptResult("end_turn");
        });
    var created = await SendAsync(dispatcher, output, "session/new",
        new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
    var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
    var first = SendRawAsync(dispatcher, "surviving-prompt", "session/prompt", PromptFor(sessionId));

    try
    {
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await SendRawAsync(dispatcher, "close-after-timeout", "session/close",
            new JsonObject { ["sessionId"] = sessionId }).WaitAsync(TimeSpan.FromSeconds(8));
        await SendRawAsync(dispatcher, "resume-after-timeout", "session/resume",
            new JsonObject { ["sessionId"] = sessionId, ["cwd"] = Path.GetTempPath() });
        await SendRawAsync(dispatcher, "overlapping-after-resume", "session/prompt", PromptFor(sessionId));
        var rejected = JsonNode.Parse(output.Frames[^1])!.AsObject();
        Assert.Equal(-32602, rejected["error"]!["code"]!.GetValue<int>());
        Assert.Equal("a prompt is already in flight for this session",
            rejected["error"]!["message"]!.GetValue<string>());
    }
    finally
    {
        release.TrySetResult();
    }

    await first.WaitAsync(TimeSpan.FromSeconds(5));
    var retry = await SendAsync(dispatcher, output, "session/prompt", PromptFor(sessionId));
    Assert.Equal("end_turn", retry["result"]!["stopReason"]!.GetValue<string>());
}
```

- [ ] **Step 5: Run the new tests and confirm the expected red result**

Run: `dotnet test test\Dsh.Acp.Tests\Dsh.Acp.Tests.csproj -c Release --filter "FullyQualifiedName~T400|FullyQualifiedName~T401|FullyQualifiedName~T402|FullyQualifiedName~T403|FullyQualifiedName~T404"`

Expected: compilation succeeds; the same-session and close-timeout assertions fail because the handler does not yet reserve `AcpPromptSlot`. Cross-session independence and the existing active-prompt cancellation behavior remain green.

- [ ] **Step 6: Register the verified gap**

Run:

```powershell
python -X utf8 porting\scripts\diff_register.py new --prefix N --title "ACP session prompts are not single-flight" --what "The locked upstream rejects a second in-flight prompt per session with -32602 and the message a prompt is already in flight for this session; the bridge does not connect AcpPromptSlot to its prompt handler." --cause "AcpPromptSlot exists as an isolated helper, while RegisterCore validates content and starts/replaces the active cancellation record without reserving that slot." --decision "Record as a gap until the handler reserves the existing slot before content admission, atomically registers the linked cancellation token, and retains occupancy across a close-drain timeout and resume." --test "test/Dsh.Acp.Tests/AcpBridgeHandlersTests.cs" --status gap
```

Expected: the script assigns `N039` and renders `porting/02-differences.md`. Do not hand-edit the rendered table.

- [ ] **Step 7: Commit the tests and gap record**

```powershell
git add -- "test\Dsh.Acp.Tests\AcpBridgeHandlersTests.cs" "porting\differences.jsonl" "porting\02-differences.md"
git commit -m "test: cover ACP prompt single-flight behavior"
```

---

### Task 2: Coordinate Slot Admission, Cancellation, and Handler Settlement

**Files:**
- Modify: `src/Dsh.Acp/AcpPromptRequestGate.cs`
- Modify: `src/Dsh.Acp/AcpPromptCancellation.cs`
- Modify: `src/Dsh.Acp/AcpBridgeHandlers.cs`
- Test: `test/Dsh.Acp.Tests/AcpBridgeHandlersTests.cs`

**Interfaces:**
- Consumes: approved spec and the failing wire tests from Task 1.
- Produces: internal `AcpPromptRequestGate.RequireSession`, internal `AcpPromptRequestGate.AdmitPrompt`, `AcpPromptCancellation.StartSingleFlight(string, CancellationToken, Task)`, and `AcpPromptCancellation.RetireSessionSlot(string)`. Existing public methods remain unchanged.

- [ ] **Step 1: Split prompt session and content admission**

Keep the existing public `Admit(AcpSessionRegistry, JsonObject)` signature and have it call two internal helpers in the same original order:

```csharp
internal static string RequireSession(AcpSessionRegistry registry, JsonObject parameters)
{
    ArgumentNullException.ThrowIfNull(registry);
    ArgumentNullException.ThrowIfNull(parameters);
    if (parameters["sessionId"] is not JsonValue sessionNode
        || sessionNode.GetValueKind() != JsonValueKind.String)
    {
        throw AcpProtocolError.InvalidParams("sessionId requires a string");
    }

    var sessionId = sessionNode.GetValue<string>();
    if (!registry.Contains(sessionId))
    {
        throw AcpProtocolError.InvalidParams($"unknown session: {sessionId}");
    }
    return sessionId;
}

internal static IReadOnlyList<string> AdmitPrompt(JsonObject parameters)
{
    ArgumentNullException.ThrowIfNull(parameters);
    if (parameters["prompt"] is not JsonArray prompt)
    {
        throw AcpProtocolError.InvalidParams("session/prompt requires a prompt array");
    }

    var types = new List<string>(prompt.Count);
    foreach (var node in prompt)
    {
        if (node is not JsonObject block
            || block["type"] is not JsonValue typeNode
            || typeNode.GetValueKind() != JsonValueKind.String)
        {
            throw AcpProtocolError.InvalidParams("prompt content block requires a string type");
        }
        types.Add(typeNode.GetValue<string>());
    }
    return types;
}
```

Implement public `Admit` as `RequireSession(registry, parameters); return AdmitPrompt(parameters);` so callers retain the same validation behavior and API.

- [ ] **Step 2: Add one coordinated start transition**

In `AcpPromptCancellation`, keep `Start`, `Track`, `TryCancel`, `Finish`, and `IsActive` compatible. Add a private per-session slot map, a map of active slot leases, and a set of slots marked for retirement. Access those three collections only under `_activeGate`.

Implement:

```csharp
internal CancellationToken StartSingleFlight(
    string sessionId,
    CancellationToken requestToken,
    Task completion)
```

Under one `_activeGate` lock, get or create the session's `AcpPromptSlot`, call `slot.Enter()`, create the linked cancellation source, and register the source, lease, and completion task before returning the token. Clear a deferred-retirement marker only after entry and registration succeed; if `slot.Enter()` rejects a resumed prompt because an old handler still holds the slot, preserve the marker so the old handler's `Finish` can reclaim that closed-session slot. If source creation or registration throws, dispose the new source if present, release the slot lease, and rethrow. `TryCancel` uses the same lock, so it can observe only no prompt or a fully registered cancellable prompt.

- [ ] **Step 3: Add safe slot retirement**

Implement `RetireSessionSlot(string sessionId)` under `_activeGate`: remove an unoccupied slot immediately; if an active slot lease exists, mark it for removal when `Finish` releases that lease. Update `Finish` to release the slot lease and remove the slot only when its session is still marked for retirement. A resumed prompt that encounters the old occupied slot is rejected without clearing the retirement marker; after the old handler settles, the slot is removed and a later prompt creates a fresh one.

- [ ] **Step 4: Wire the handler and preserve the lease through result creation**

In `AcpBridgeHandlers.RegisterCore`, after the existing closing check, call `RequireSession`, create the completion signal, and call `StartSingleFlight` before `AdmitPrompt`. Call `AdmitPrompt` before checking whether `promptExecutor` is configured, preserving the existing invalid-content-versus-unimplemented error precedence. Move turn selection/pinning, content parsing/admission, executor invocation, stop-reason validation, session updates, and JSON result construction inside the lease-protected `try/finally`. Keep the existing `AcpContentException` and `NotSupportedException` mappings scoped to the same content/executor operations; in `finally`, release the turn pin, signal completion, and call `Finish`.

Call `RetireSessionSlot` after each `registry.RollbackNew(sessionId)`. After `closings.CloseAsync` completes or throws, retire the slot only if `registry.Contains(sessionId)` is false; this keeps the slot when a prompt outlives the bounded close drain.

- [ ] **Step 5: Run the core regression tests**

Run: `dotnet test test\Dsh.Acp.Tests\Dsh.Acp.Tests.csproj -c Release --filter "FullyQualifiedName~T400|FullyQualifiedName~T401|FullyQualifiedName~T402|FullyQualifiedName~T403|FullyQualifiedName~T404"`

Expected: all selected tests pass, including exact error text and code, independent session concurrency, cancellation routing, failure release, and close-timeout/resume exclusion.

- [ ] **Step 6: Commit the implementation**

```powershell
git add -- "src\Dsh.Acp\AcpPromptRequestGate.cs" "src\Dsh.Acp\AcpPromptCancellation.cs" "src\Dsh.Acp\AcpBridgeHandlers.cs" "test\Dsh.Acp.Tests\AcpBridgeHandlersTests.cs"
git commit -m "feat: enforce ACP prompt single-flight admission"
```

---

### Task 3: Resolve the Difference Record and Run ACP Acceptance Checks

**Files:**
- Modify: `porting/differences.jsonl`
- Generated: `porting/02-differences.md`
- Verify: `src/Dsh.Acp/Dsh.Acp.csproj`
- Verify: `test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj`

**Interfaces:**
- Consumes: the implementation and regression tests from Task 2.
- Produces: a resolved `N039` ledger entry and passing ACP build/test checks.

- [ ] **Step 1: Mark N039 resolved with executable evidence**

Run:

```powershell
python -X utf8 porting\scripts\diff_register.py update N039 --status resolved --decision "Resolved by reserving the existing per-session slot before prompt content admission, registering slot/token/completion together, and retaining occupancy across close timeout and resume until the original handler settles." --test "test/Dsh.Acp.Tests/AcpBridgeHandlersTests.cs"
python -X utf8 porting\scripts\diff_register.py check
```

Expected: `N039` is shown as resolved, the renderer updates `porting/02-differences.md`, and `check` exits successfully. Do not edit the rendered table by hand.

- [ ] **Step 2: Build the ACP library with warnings treated as errors**

Run: `dotnet build src\Dsh.Acp\Dsh.Acp.csproj -c Release`

Expected: build succeeds with zero warnings and zero errors.

- [ ] **Step 3: Run the complete ACP test project**

Run: `dotnet test test\Dsh.Acp.Tests\Dsh.Acp.Tests.csproj -c Release`

Expected: the command exits successfully and reports a nonzero test count with zero failures.

- [ ] **Step 4: Check the final patch formatting and commit the ledger**

Run: `git diff --check`

Then commit:

```powershell
git add -- "porting\differences.jsonl" "porting\02-differences.md"
git commit -m "docs: resolve ACP prompt single-flight difference"
```
