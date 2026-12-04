# N016 Local Subagent Activation Result Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [x]`) syntax for tracking.

**Goal:** Implement the first local-only `subagents.startActivation` slice with a result task and exact-instance disposal, while preserving `AgentRegistry` as the sole live-agent source.

**Architecture:** Add a `SubagentRuntime` service that creates local children through `AgentRegistry`, submits their initial `UserMessage`, captures the child-owned session suffix into the existing `SubagentResult`, and disposes the exact `AgentHandle` after stable settlement. `SubagentLifecycle` will expose a short-lived close-settlement lease so `SubagentWaiter` can wait through registry detachment without treating parked resident activations as pending work.

**Tech Stack:** C# / .NET 11, xUnit, existing `Dsh.AgentLoop`, `Dsh.Sdk`, `Dsh.Session`, and Python `porting/scripts/diff_register.py`.

## Global Constraints

- Keep `AgentRegistry` as the sole live-agent truth.
- Do not add external providers, provider registration, capacity pools, structured output, cold-resume activation, parent-delivery notices, or caller-versus-parent delivery routing.
- Do not implement `failureAt`; do not treat `WhenIdleAsync` as evidence for an unpersisted failure.
- Preserve `session/wait` wire behavior, ACP behavior, and N008 status.
- Update N016 evidence while keeping its status `gap`.
- Use test-first development and keep each change within the listed files.

---

## File map

- Create `src/Dsh.AgentLoop/SubagentRuntime.cs`: service registration, local activation start, exact activation receipt, natural settle/dispose coordination.
- Create `src/Dsh.AgentLoop/SubagentRunResult.cs`: project an activation-owned event suffix to the existing `SubagentResult`.
- Modify `src/Dsh.AgentLoop/SubagentLifecycle.cs`: track activation-close leases with captured parent ancestry; do not track live agents here.
- Modify `src/Dsh.AgentLoop/AgentRegistry.cs`: signal inbox insertion and route lifecycle changes needed to fence settlement.
- Modify `src/Dsh.AgentLoop/SubagentWaiter.cs`: await pending materializations and close leases from a stable snapshot.
- Modify `src/Dsh.Desktop.Host/DesktopHost.cs`: mount the local runtime after `AgentRegistry`.
- Create `test/Dsh.AgentLoop.Tests/SubagentRuntimeTests.cs`: local start, result, settlement, disposal, and rollback behavior.
- Create `test/Dsh.AgentLoop.Tests/SubagentLifecycleTests.cs`: detached ancestry retention and pruning behavior.
- Create `test/Dsh.AgentLoop.Tests/SubagentRunResultTests.cs`: durable stop-reason and output projection.
- Modify `test/Dsh.AgentLoop.Tests/SubagentWaiterTests.cs`: expose its existing fake registry helpers to the runtime tests and cover waits through activation close and cleanup.
- Modify `test/Dsh.Desktop.Host.Tests/DesktopAgentLoopTests.cs`: host mounts the runtime service.
- Modify `test/Dsh.Sdk.Tests/SdkWaitSubagentTests.cs`: exercise `session/wait` through production runtime and JSON-RPC.
- Modify `porting/05-roadmap.md`, `porting/11-test-baseline.md`, and `porting/differences.jsonl`; regenerate `porting/02-differences.md` only with `diff_register.py`.

## Interfaces fixed by this plan

```csharp
public interface ISubagentRuntime
{
    Task<SubagentActivation> StartLocalAsync(
        Context ownerCtx,
        IAgent parent,
        CreateAgentOptions options,
        UserMessage initialMessage);
}

public sealed class SubagentActivation
{
    public SessionId ChildId { get; }
    public Task<SubagentResult> Result { get; }
    public Task DisposeAsync();
}
```

`StartLocalAsync` overwrites `options.ParentAgent` with the supplied exact parent, rejects a parent that is no longer the instance registered under its id, and returns only after `Followup(initialMessage)` succeeds. `DisposeAsync` is idempotent for that receipt and never looks up a replacement child by id for disposal.

### Task 1: Add the local activation receipt and start/rollback path

**Files:**
- Create: `src/Dsh.AgentLoop/SubagentRuntime.cs`
- Create: `test/Dsh.AgentLoop.Tests/SubagentRuntimeTests.cs`

**Interfaces:**
- Consumes: `AgentRegistry.CreateAsync(Context, CreateAgentOptions)`, `AgentHandle`, `IAgent.Followup(UserMessage)`.
- Produces: `ISubagentRuntime.StartLocalAsync(...)`, `SubagentActivation.ChildId`, `SubagentActivation.Result`, and `SubagentActivation.DisposeAsync()`.

- [x] **Step 1: Write a failing start test**

Add a test that uses the existing fake registry fixture from `SubagentWaiterTests.cs`, creates a registered parent, starts a child, and asserts the exact parent was passed to creation, the initial message reached the child, and the returned child id matches the created child. Change `CreateRegistry`, `NewOptions`, `ParkedMessage`, and the nested fake factory/agent visibility to `internal`; add `FakeFactory.LastCreateOptions` and set it on each create call so the test can assert parent identity without duplicating an `IAgent` implementation.

```csharp
[Fact]
public async Task T2568StartLocalReturnsTheChildAfterInitialFollowup()
{
    var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
    var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
    var message = SubagentWaiterTests.ParkedMessage("initial");
    var runtime = new SubagentRuntime(ctx);

    var activation = await runtime.StartLocalAsync(
        ctx, parent.Agent, SubagentWaiterTests.NewOptions("child"), message);

    Assert.Equal(new SessionId("child"), activation.ChildId);
    Assert.Same(parent.Agent, factory.LastCreateOptions!.ParentAgent);
    Assert.Contains(message, factory.BySession["child"].Inbox.NextTurn);
    await activation.DisposeAsync();
    await ctx.Fiber.DisposeAsync();
}
```

- [x] **Step 2: Run the new test and confirm it fails because the runtime API is absent**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter FullyQualifiedName~T2568StartLocalReturnsTheChildAfterInitialFollowup`

Expected: compilation/test failure identifying the missing `SubagentRuntime` API.

- [x] **Step 3: Add the receipt and minimal runtime**

Create `SubagentRuntime` with service name `subagents/runtime`, register it through the bound `Context`, and implement `StartLocalAsync` by checking `ReferenceEquals(registry.Get(parent.Id), parent)`, calling `CreateAsync` with `options with { ParentAgent = parent }`, recording the session offset before delivery, and invoking `handle.Agent.Followup(initialMessage)`.

Create `SubagentActivation` as an exact-handle wrapper. Its `DisposeAsync` delegates to one shared task so repeated calls cannot dispose a same-id replacement.

- [x] **Step 4: Add rollback coverage, then implement rollback**

Add `T2569InitialFollowupFailureDisposesTheCreatedHandleAndPreservesTheFailure`. Configure the fake child so `Followup` throws a known exception. Assert that `StartLocalAsync` throws that same exception and that `registry.Get(childId)` is null. If disposal also throws, preserve the start exception and explicitly report the cleanup exception using the repository's logger.

- [x] **Step 5: Run the focused runtime tests**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter FullyQualifiedName~SubagentRuntimeTests`

Expected: all selected runtime tests pass.

### Task 2: Project an activation-owned session suffix to a terminal result

**Files:**
- Create: `src/Dsh.AgentLoop/SubagentRunResult.cs`
- Create: `test/Dsh.AgentLoop.Tests/SubagentRunResultTests.cs`
- Modify: `src/Dsh.AgentLoop/SubagentRuntime.cs`

**Interfaces:**
- Consumes: `SubagentAssistantOutput.Final`, `ConsumedWorkFold.Fold`, `TurnEndReason`, `SubagentResult`.
- Produces: `SubagentRunResult.Capture(IReadOnlyList<SessionEvent>)`.

- [x] **Step 1: Write a failing projection test**

Add `T2570CaptureUsesOnlyTheActivationSuffixAndMapsItsTerminalReason`. Build a `SessionEvent` list containing a prior completed turn followed by an activation-owned assistant message and an `ErrorTurnEnd`; assert that only the suffix output is included and the stop reason is `SubagentStopReason.Error`.

- [x] **Step 2: Run the test and confirm the projection API is missing**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter FullyQualifiedName~T2570CaptureUsesOnlyTheActivationSuffixAndMapsItsTerminalReason`

Expected: compilation/test failure for the missing projection.

- [x] **Step 3: Implement the result projection**

Implement `SubagentRunResult.Capture(events)` using `SubagentAssistantOutput.Final(events) ?? []` and `ConsumedWorkFold.Fold(events)`. Map the consumed terminal reason exactly as the pinned upstream `epochStopReason`: `max-tokens` to `MaxTokens`; `aborted` and `interrupted` to `Aborted`; `error` to `Error`; `blocked` to `Refusal`; `completed` or no terminal to `Completed` unless `DroppedUnrun` is true, in which case return `Aborted`; unknown/forked terminal reasons map to `Error`.

- [x] **Step 4: Add a no-output and dropped-work test**

Add `T2571EmptyOutputAndDroppedUnrunWorkAreNotReportedAsCompleted`. Assert empty output stays an empty list and an unrun accepted message maps to `Aborted`, rather than a false successful completion.

- [x] **Step 5: Run the focused projection tests**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter FullyQualifiedName~SubagentRunResultTests`

Expected: all projection tests pass.

### Task 3: Add natural settlement and explicit disposal ordering

**Files:**
- Modify: `src/Dsh.AgentLoop/SubagentRuntime.cs`
- Modify: `test/Dsh.AgentLoop.Tests/SubagentRuntimeTests.cs`
- Modify: `src/Dsh.AgentLoop/SubagentLifecycle.cs`
- Modify: `src/Dsh.AgentLoop/AgentRegistry.cs`
- Create: `test/Dsh.AgentLoop.Tests/SubagentLifecycleTests.cs`

**Interfaces:**
- Consumes: `AgentRegistry.SubagentLifecycle`, `IAgent.WhenIdleAsync`, `IAgent.Inbox`, `SubagentRunResult.Capture`.
- Produces: per-activation natural settlement and cleanup; `SubagentLifecycle.BeginSettlement(IAgent child)` returns a lease with a settled task and captured lineage, held in lifecycle state until cleanup completes.

- [x] **Step 1: Write a failing result-order test**

Add `T2572ResultCompletesOnlyAfterTheExactHandleIsDisposed`. Hold the fake handle disposal behind a `TaskCompletionSource`, allow the child to become idle with an empty inbox, and assert the result task stays incomplete until the disposal gate is released.

- [x] **Step 2: Run the focused test and confirm the premature/missing settlement behavior**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter FullyQualifiedName~T2572ResultCompletesOnlyAfterTheExactHandleIsDisposed`

Expected: the assertion fails because the current runtime does not coordinate result completion with handle cleanup.

- [x] **Step 3: Implement stable natural settlement**

After initial follow-up, observe the exact child until it is idle, has no pending inbox work, has no live descendants in a stable `SubagentLifecycle` snapshot, and the snapshot version remains current. If work or descendants remain, wait for the lifecycle version signal and retry. Parked inbox messages keep the activation resident and its result pending.

- [x] **Step 4: Add a settlement lease before registry detach**

Add a close-settlement lease to `SubagentLifecycle`. Capture the child's existing ancestry under the lifecycle lock, signal the lifecycle version when the lease is added or released, and release it only after result capture, handle cleanup, and ownership cleanup finish. The lease is not held for a parked resident activation.

- [x] **Step 5: Implement the shared close path**

Use one idempotent close task for natural completion and explicit disposal. Capture the result before disposal; if result capture throws, reject `Result` with the same exception. If capture succeeds but disposal fails, preserve the captured result and make explicit `DisposeAsync` report the disposal failure; natural settlement reports cleanup failure through the runtime context logger. Do not silently convert either failure into an empty successful result.

- [x] **Step 6: Add focused disposal and nested-descendant tests**

Add four separate facts using real `AgentRegistry` registration/detach paths and
`TaskCompletionSource` gates:

1. `T2573ParkedInputKeepsTheActivationResidentUntilNewWorkSettles`: enqueue a
   parked message after initial acceptance; assert `Result` stays incomplete and
   the child remains registered. Claim and finish that message; assert the result
   completes and the child is detached.
2. `T2574LiveDescendantsPreventNaturalActivationSettlement`: start an activation,
   register a grandchild with the child as parent, and let the child become idle.
   Assert the activation result remains incomplete until the grandchild is
   detached.
3. `T2575ConcurrentDisposeCallsShareTheSameActivationClose`: pause the fake
   handle's dispose delegate, call `DisposeAsync` twice, and assert the delegate
   is entered once and neither call targets a replacement registered under the
   same id.
4. `T2576DisposalFailureDoesNotEraseCapturedResult`: make result capture succeed
   and the fake dispose delegate throw a known exception. Assert `Result` still
   yields the captured `SubagentResult`, explicit disposal throws that exact
   exception, and natural cleanup emits a warning through the configured
   `WarningSink`.
5. `T2580SettlementFailureDoesNotCompleteResultBeforeCleanup`: shut down the
   lifecycle while a child is parked and pause handle cleanup; assert the
   result remains pending until cleanup, then reports the settlement failure.
6. `T2581SettlementLeaseRejectsNewDescendantMaterialization`: acquire a
   settlement lease and assert a new materialization under that ancestor is
   rejected without leaving lifecycle drain signals pending.
7. `T2582DetachedAncestryIsPrunedAfterTheLastDescendantDetaches`: keep a
   detached parent tracked while its child is live, then assert its lineage is
   pruned when the child detaches.
8. `T2583InputInsertedAfterSettlementFailsTheResultAfterCleanup`: insert input
   after a settlement lease starts and assert cleanup finishes before `Result`
   faults rather than returning a successful result.

Add the fake dispose gates and invocation counter to the test factory in this
task; keep all waits bounded with `WaitAsync(TimeSpan.FromSeconds(2))`.

- [x] **Step 7: Run focused runtime tests**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter FullyQualifiedName~SubagentRuntimeTests`
and `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter FullyQualifiedName~SubagentLifecycleTests`

Expected: all runtime and lifecycle tests pass.

### Task 4: Make descendant waits observe activation close leases

**Files:**
- Modify: `src/Dsh.AgentLoop/SubagentLifecycle.cs`
- Modify: `src/Dsh.AgentLoop/SubagentWaiter.cs`
- Modify: `test/Dsh.AgentLoop.Tests/SubagentWaiterTests.cs`

**Interfaces:**
- Consumes: the settlement leases produced in Task 3.
- Produces: `SubagentWaiter.WaitForChildrenAsync` remains pending while a descendant activation is closing, even after its agent has detached; parked-only descendants continue not to block.

- [x] **Step 1: Write a failing waiter regression**

Add `T2577WaitJoinsAnActivationThroughHandleCleanup`. Begin a parent wait, close an idle child activation with disposal paused, and assert the wait remains pending after the child is absent from `AgentRegistry`; release disposal and assert wait completes with `true`.

- [x] **Step 2: Run the test and confirm it returns too early**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter FullyQualifiedName~T2577WaitJoinsAnActivationThroughHandleCleanup`

Expected: failure because the current snapshot only represents materializations and live agents.

- [x] **Step 3: Include settlement leases in stable snapshots**

Add a separate `Settlements` snapshot collection, filtered by captured lineage. In `SubagentWaiter`, await both `Pending` materializations and `Settlements`, then continue the existing fresh-snapshot loop. Do not include an activation lease while the child is simply parked and resident.

- [x] **Step 4: Preserve existing waiter edge behavior**

Run the complete `SubagentWaiterTests` class and verify the existing parked-only, poke, nested-owner, error propagation, and teardown tests still pass alongside T2577.

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter FullyQualifiedName~SubagentWaiterTests`

Expected: all waiter tests pass.

### Task 5: Mount the runtime and verify the SDK path

**Files:**
- Modify: `src/Dsh.Desktop.Host/DesktopHost.cs`
- Modify: `test/Dsh.Desktop.Host.Tests/DesktopAgentLoopTests.cs`
- Modify: `test/Dsh.Sdk.Tests/SdkWaitSubagentTests.cs`

**Interfaces:**
- Consumes: `SubagentRuntime.Plugin`, runtime service name `subagents/runtime`, and production `SubagentWaiter`.
- Produces: desktop host exposes the local runtime, and JSON-RPC `session/wait` waits through exact activation cleanup while retaining `{}` on success.

- [x] **Step 1: Write a failing desktop mount test**

Add a test parallel to `T2551TheDesktopMountsTheSubagentWaiter` that boots the desktop host and asserts `ctx.Get<ISubagentRuntime>(SubagentRuntime.ServiceName, strict: false)` is the production runtime.

- [x] **Step 2: Run the test and confirm the service is not mounted**

Run: `dotnet test test\Dsh.Desktop.Host.Tests\Dsh.Desktop.Host.Tests.csproj -c Release --filter FullyQualifiedName~DesktopAgentLoopTests`

Expected: the new assertion fails because `DesktopHost` currently mounts only `SubagentWaiter`.

- [x] **Step 3: Mount `SubagentRuntime.Plugin`**

Register it after `AgentRegistry.ServiceName` and before `SubagentWaiter.ServiceName` in `DesktopHost`'s `PluginTable`.

- [x] **Step 4: Add the production SDK wait integration test**

Add `T2578SessionWaitWaitsForLocalActivationCleanup`. Start a local activation through the production service, issue `session/wait` through the existing JSON-RPC fixture, hold the exact child handle's disposal, and assert the response remains pending until cleanup completes and then equals `{}`.

- [x] **Step 5: Run targeted desktop and SDK tests**

Run:

```powershell
dotnet test test\Dsh.Desktop.Host.Tests\Dsh.Desktop.Host.Tests.csproj -c Release --filter FullyQualifiedName~DesktopAgentLoopTests
dotnet test test\Dsh.Sdk.Tests\Dsh.Sdk.Tests.csproj -c Release --filter FullyQualifiedName~SdkWaitSubagentTests
```

Expected: both commands pass; the SDK response remains the existing empty object.

### Task 6: Update N016 evidence and run release gates

**Files:**
- Modify: `porting/05-roadmap.md`
- Modify: `porting/11-test-baseline.md`
- Modify: `porting/differences.jsonl`
- Generated: `porting/02-differences.md`

- [x] **Step 1: Append a roadmap entry**

Record the local-only activation entry, result capture, cleanup ordering, settlement lease, new test IDs, and explicit exclusions. State that N016 remains `gap`, `failureAt` is not implemented, and ACP/N008 are unchanged.

- [x] **Step 2: Update the canonical difference ledger**

Use `python porting/scripts/diff_register.py update N016 --decision "<verified behavior and remaining gaps>" --test "<new fully qualified test names>"`, then run `python porting/scripts/diff_register.py render`. Do not hand-edit the rendered table in `02-differences.md`.

- [x] **Step 3: Record test baselines**

Append fresh Release counts for the AgentLoop, SDK, Desktop Host, and Architecture test projects to `porting/11-test-baseline.md`; do not reuse prior counts as current evidence.

- [x] **Step 4: Run required verification**

Run:

```powershell
dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release
dotnet test test\Dsh.Sdk.Tests\Dsh.Sdk.Tests.csproj -c Release
dotnet test test\Dsh.Desktop.Host.Tests\Dsh.Desktop.Host.Tests.csproj -c Release
dotnet test test\Dsh.Architecture.Tests\Dsh.Architecture.Tests.csproj -c Release
python porting\scripts\diff_register.py check
git diff --check
```

Expected: all selected tests pass with nonzero executed counts, the ledger reports zero hard errors, and `git diff --check` exits 0.

- [x] **Step 5: Commit the verified implementation slice**

Stage only the files listed in this plan and commit with:

```text
feat: add local subagent activation results

Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>
```

## Self-review against the approved design

- Local start, initial input, exact receipt disposal, durable output/stop reason, natural settlement, parked input, owned descendants, cleanup failures, and waiter/SDK integration each have implementation and test tasks.
- `failureAt`, external providers, capacity, structured output, cold resume, delivery routing, ACP, and N008 remain explicitly out of scope.
- Every planned public signature is declared above and reused consistently in the tasks.
