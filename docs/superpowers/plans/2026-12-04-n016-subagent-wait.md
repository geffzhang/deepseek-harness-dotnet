# N016 Subagent Wait Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Bring SDK `session/wait` descendant convergence into line with the pinned upstream behavior for the subagent lifecycle represented by this repository.

**Architecture:** Add a fiber-scoped lifecycle coordinator in `Dsh.AgentLoop` that tracks create/resume materializations and immutable runtime ancestry while `AgentRegistry` remains the only source of live agents. Make `SubagentWaiter` repeatedly join active descendant work, leave idle parked inboxes resident, and recheck after lifecycle changes; keep the existing SDK outer loop and wire contract unchanged.

**Tech Stack:** C#, .NET SDK, xUnit v3, Cordis `Context`/fiber services, the existing AgentLoop and SDK test projects.

## Global Constraints

- The behavior baseline is DSH commit `687f282e8625c6b8d11ff58211a90524be2e4317`, pinned in `porting/reference-lock.json`.
- Preserve `SdkInitializeHandler.SessionWaitAsync` outer ordering, failure-table behavior, sequence rechecks, and `{}` success response.
- `AgentRegistry` remains the only source of truth for live agents; do not add a parallel live-agent or SDK-session registry.
- Materialization tracking must settle on factory success, exception, and cancellation; failures must not become an empty successful result.
- N016 remains `gap` after this slice. Do not change ACP or N008.
- Follow existing test and porting-ledger conventions; add no package dependencies.

## File Map

- Create `src/Dsh.AgentLoop/SubagentLifecycle.cs` for materialization tracking, ancestry snapshots, lifecycle change notifications, and fiber-scoped teardown.
- Modify `src/Dsh.AgentLoop/AgentRegistry.cs` to notify the coordinator at factory admission, registration, and detachment without changing the registry's live-agent ownership.
- Modify `src/Dsh.AgentLoop/SubagentWaiter.cs` to use stable lifecycle snapshots and upstream convergence conditions.
- Modify `test/Dsh.AgentLoop.Tests/SubagentWaiterTests.cs` for materialization, ancestry, race, and parked-work regressions, retaining existing empty-set and non-idle coverage.
- Modify `test/Dsh.Sdk.Tests/SdkWaitSubagentTests.cs` for the production waiter through `SdkServer.CreateHandlers` and the JSON-RPC `session/wait` entry point.
- Update related comments in `src/Dsh.Sdk/SdkInitializeHandler.cs` and `src/Dsh.AgentLoop/SubagentWaiter.cs`, plus `porting/05-roadmap.md`, `porting/differences.jsonl`, generated `porting/02-differences.md`, and `porting/11-test-baseline.md`.

## Required Coordinator Contract

Keep the coordinator internal to the AgentLoop service surface. Its implementation must provide these operations (exact visibility may follow existing Cordis conventions):

```csharp
internal Materialization BeginMaterialization(IAgent? parent);
internal void AgentEntered(IAgent agent, IAgent? parent);
internal void AgentDetached(IAgent agent);
internal SubagentSnapshot CaptureDescendants(IAgent parent);
internal Task WaitForChangeAsync(long observedVersion, CancellationToken cancellationToken);
```

`SubagentSnapshot` contains the live descendants obtained from `AgentRegistry` plus pending materializations whose captured lineage contains the exact parent object. Lineage uses object identity, includes the parent and its ancestors, and is captured before awaiting a create/resume factory. `Materialization.Dispose()` settles and removes that pending operation on every exit path and signals observers. Lifecycle notifications must be race-safe: a waiter must not miss a registration, detachment, or inbox transition between taking a snapshot and waiting for a change.

The waiter must match the pinned `waitForChildren` behavior:

- Wait for active/non-idle descendant work and pending descendant materializations, then take a fresh snapshot.
- Re-observe descendants after each asynchronous boundary; a child published while another child's idle wait is in progress must not be missed.
- An idle parked child with unclaimed `NextTurn`/`NextStep` input does not hold completion open. Its existence alone does not mean work was joined; the return value means the host should recheck because work was joined.
- Preserve ancestry for a live grandchild when its intermediate parent is detached.
- Propagate `WhenIdleAsync` failures. A failed or cancelled materialization is settled, not converted into an exception-free false result.
- On fiber teardown, stop accepting coordinator work and explicitly settle active coordinator waits; do not leave waiters silently detached.

## Task 1: Add Regression Tests for Materialization and Ancestry Races

**Files:**
- Modify: `test/Dsh.AgentLoop.Tests/SubagentWaiterTests.cs`

**Interfaces:**
- Consumes: Existing `AgentRegistry.CreateAsync`, `ResumeAsync`, `Enter`, and `IAgent.WhenIdleAsync`.
- Produces: Observable tests proving that a wait cannot return early while a descendant is materializing and that ancestry survives intermediate detachment.

- [ ] **Step 1: Extend the fake factory with deterministic gates**

Add a factory-entry signal and a release gate before `Enter`, and add a way for the fixture to detach a returned handle. Keep the existing default behavior immediate:

```csharp
public TaskCompletionSource FactoryEntered { get; } =
    new(TaskCreationOptions.RunContinuationsAsynchronously);

public TaskCompletionSource ReleaseFactory { get; } =
    new(TaskCreationOptions.RunContinuationsAsynchronously);

public bool PauseBeforeEnter { get; set; }

public async Task<AgentHandle> CreateAgentAsync(Context ownerCtx, CreateAgentOptions options)
{
    if (PauseBeforeEnter)
    {
        FactoryEntered.TrySetResult();
        await ReleaseFactory.Task;
    }

    var agent = new FakeAgent(options.SessionId.Value);
    var detach = registry.Enter(agent, options.ParentAgent);
    BySession[options.SessionId.Value] = agent;
    return new AgentHandle(agent, () =>
    {
        detach();
        return Task.CompletedTask;
    });
}
```

The resume factory uses the same gate before performing its existing registration. Store each returned handle in the fixture so tests can call `handle.Dispose()`.

- [ ] **Step 2: Add the create-materialization regression**

Add `T2554WaitJoinsAChildBeforeItIsPublished`. Start `CreateAsync` for a child, wait for `FactoryEntered`, start `WaitForChildrenAsync(parent.Agent)`, and assert the wait is still incomplete. Release the factory, await creation and the waiter, and assert the waiter returns `true`. This must fail against the current implementation because the child is not yet in `AgentRegistry.List()`.

- [ ] **Step 3: Add the detached-intermediate ancestry regression**

Add `T2555WaitFindsALiveGrandchildAfterItsParentDetaches`. Create root → child → grandchild, detach the child handle while leaving the grandchild registered, and assert `WaitForChildrenAsync(root.Agent)` joins the grandchild and returns `true`.

- [ ] **Step 4: Add failure and cancellation settlement regressions**

Add `T2558CreateFailureSettlesItsMaterialization` and `T2559CancellationSettlesItsMaterialization`. In each test, start a waiter while materialization is pending and assert it remains incomplete. Release the failure/cancellation, assert the create operation reports its original failure, assert the waiter settles with `true` because it joined the materialization, then assert a later wait returns `false`. Neither test may assert internal counters or implementation collections.

- [ ] **Step 5: Add resume and fiber-teardown regressions**

Add `T2560WaitJoinsAResumedChildBeforeItIsPublished` using a gated `ResumeAsync` factory, and `T2561FiberTeardownSettlesAnActiveWait` using a non-idle child. The first must remain pending until the resumed child is published and joined; the second must observe an explicit cancellation outcome when the owning context fiber is disposed.

- [ ] **Step 6: Run the focused tests and confirm the new cases fail for the expected behavior**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentWaiterTests"`

Expected: the existing cases pass; the new materialization and ancestry cases fail because the old waiter returns before publication or loses the detached intermediate. The test project builds successfully.

## Task 2: Track Factory Materializations and Runtime Ancestry

**Files:**
- Create: `src/Dsh.AgentLoop/SubagentLifecycle.cs`
- Modify: `src/Dsh.AgentLoop/AgentRegistry.cs`
- Test: `test/Dsh.AgentLoop.Tests/SubagentWaiterTests.cs`

**Interfaces:**
- Consumes: `CreateAgentOptions.ParentAgent`, `ResumeAgentOptions.ParentAgent`, `AgentRegistry.Enter`, and `AgentRegistry.List`.
- Produces: `SubagentLifecycle.BeginMaterialization(IAgent?)`, `AgentEntered`, `AgentDetached`, and stable descendant/materialization snapshots consumed by `SubagentWaiter`.

- [ ] **Step 1: Add a registry-backed snapshot test for nested live descendants**

Add a test that creates root → child → grandchild and verifies, through the waiter result, that waiting on root includes both descendants. Keep assertions on externally observable completion, not the snapshot's internal contents.

- [ ] **Step 2: Add the lifecycle coordinator and its per-fiber teardown**

Implement `SubagentLifecycle` as a service owned by the `AgentRegistry` context. Keep all mutable coordinator state behind one synchronization boundary; publish a monotonically increasing change version and replaceable asynchronous signal so a waiter cannot miss a change. Store ancestry as reference-identity snapshots, not session IDs. Closing the owning fiber rejects new materialization leases, wakes active wait loops with an explicit cancellation outcome, and waits for their registrations to release.

- [ ] **Step 3: Hook materialization before factory invocation**

Wrap the `RequireFactory().CreateAgentAsync(...)` and `RequireFactory().ResumeAsync(...)` calls in a materialization lease that captures `ParentAgent` ancestry before the first await and disposes in `finally`. Keep the existing no-factory exception timing and exact factory exception identity unchanged.

- [ ] **Step 4: Hook registration and detachment**

Have `Enter` report the exact agent and owner to `SubagentLifecycle` after the live registry insertion succeeds. Have the matching detach path report removal only after the exact `AgentEntry` is removed. Do not let lifecycle history become a second source for `Get`, `List`, `Roots`, or `IsOwnedBy`.

- [ ] **Step 5: Run the focused regression tests**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentWaiterTests"`

Expected: create-materialization, failed/cancelled materialization, nested descendant, and detached-intermediate cases pass; all existing AgentLoop waiter cases remain green.

## Task 3: Implement Stable `waitForChildren` Convergence

**Files:**
- Modify: `src/Dsh.AgentLoop/SubagentWaiter.cs`
- Modify: `test/Dsh.AgentLoop.Tests/SubagentWaiterTests.cs`

**Interfaces:**
- Consumes: `SubagentLifecycle.CaptureDescendants` and `WaitForChangeAsync`.
- Produces: `ISubagentWaiter.WaitForChildrenAsync(IAgent)` with the existing return contract: `true` only when descendant work was joined and the SDK host must recheck.

- [ ] **Step 1: Correct the parked-only return-value test**

Update `T2552ARegisteredChildIsJoinedEvenWithParkedInbox` to separate "the parked inbox did not block" from "work was joined." For an idle child with pending `NextTurn` input and no active descendant work, assert the wait completes and returns `false`. Keep an assertion that the child remains registered and its inbox is unchanged.

- [ ] **Step 2: Add a concurrent sibling-revival regression**

Add `T2556WaitRechecksARevivedSiblingAfterAnotherChildBecomesIdle`. Gate one child's `WhenIdleAsync`, revive a parked sibling while that wait is pending, and assert the waiter remains incomplete until the revived sibling becomes idle. This follows the observable race in the pinned `parked-wait.spec.ts`.

- [ ] **Step 3: Add the unpublished-grandchild publish/rollback regression**

Add `T2557WaitTracksAnUnpublishedGrandchildUntilPublishOrRollback` with two outcomes: publish a live grandchild below a parked child, or fail its materialization. In both outcomes, the root waiter must remain pending while the materialization is unresolved; after publish it must join the grandchild, and after rollback it must settle without leaving a stale pending operation.

- [ ] **Step 4: Implement the snapshot/wait/recheck loop**

Replace the current one-snapshot descendant traversal with a loop that captures the coordinator version and descendants, awaits current idle observations and pending materializations, applies the upstream parked-inbox rule using `NextTurn` and `NextStep`, then rechecks the version and snapshot before returning. Do not infer queue state from `IInbox.HasPending`; do not catch child idle failures or return success-shaped `false` on errors.

- [ ] **Step 5: Run the waiter tests**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentWaiterTests"`

Expected: all waiter tests pass, including the empty-set `false`, parked-only `false`, joined-active-work `true`, and non-idle blocking cases.

## Task 4: Preserve SDK Wire Behavior and Verify Production Wiring

**Files:**
- Modify: `test/Dsh.Sdk.Tests/SdkWaitSubagentTests.cs`
- Modify: `src/Dsh.Sdk/SdkInitializeHandler.cs`
- Modify: `src/Dsh.AgentLoop/SubagentWaiter.cs`

**Interfaces:**
- Consumes: `SdkServer.CreateHandlers`, the context-registered `ISubagentWaiter`, and the JSON-RPC `session/wait` entry point.
- Produces: An end-to-end SDK test for the production waiter; unchanged `{}` success response and failure propagation.

- [ ] **Step 1: Add a production-wiring JSON-RPC test**

Add `T2562SessionWaitJoinsProductionSubagentMaterialization`. Create a context with `AgentRegistry`, its gated factory, and the production `SubagentWaiter`; construct handlers through `SdkServer.CreateHandlers(ctx)`, initialize the JSON-RPC pair, and issue `session/wait` while a child materialization is gated. Assert the request remains pending until the descendant is published and joined, then assert the response is exactly `{}`.

- [ ] **Step 2: Retain and run SDK outer-loop regression cases**

Keep `T2547TheWaiterSeesTheSameAgentAndAnEmptyResultCompletes`, `T2548AJoinResultForcesAnotherLoopInsteadOfEarlyCompletion`, and `T2549AWaiterFailurePropagatesWithoutWrapping`. Update only assumptions invalidated by the production waiter's exact joined-work return value; do not change the handler's idle/sequence/failure ordering.

- [ ] **Step 3: Update the directly related implementation remarks**

Remove stale comments claiming that `session/wait` treats the child set as empty or that the coordinator has no materialization/ancestry support. State that the outer SDK loop remains unchanged and that full N016 remains open.

- [ ] **Step 4: Run SDK and AgentLoop suites**

Run:

```powershell
dotnet test test\Dsh.Sdk.Tests\Dsh.Sdk.Tests.csproj -c Release
dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release
```

Expected: both commands exit 0 with nonzero executed test counts and zero failures.

## Task 5: Record Evidence Without Closing N016

**Files:**
- Modify: `porting/05-roadmap.md`
- Modify: `porting/differences.jsonl`
- Regenerate: `porting/02-differences.md`
- Modify: `porting/11-test-baseline.md`

- [ ] **Step 1: Add a dated roadmap entry**

Append the next available roadmap section describing the materialization barrier, preserved ancestry, stable wait loop, test evidence, and remaining N016 gaps. Explicitly state that this slice does not implement the complete subagent runtime.

- [ ] **Step 2: Update N016 evidence and keep its status**

Use the canonical script to append the new test references to the existing N016 `test` evidence, preserving all prior references and keeping `"status": "gap"`:

```powershell
@'
import json
import subprocess
import sys
from pathlib import Path

entry = next(
    json.loads(line)
    for line in Path(r"porting\differences.jsonl").read_text(encoding="utf-8").splitlines()
    if json.loads(line).get("id") == "N016"
)
added = [
    "Dsh.AgentLoop.Tests/SubagentWaiterTests.cs::T2554WaitJoinsAChildBeforeItIsPublished",
    "Dsh.AgentLoop.Tests/SubagentWaiterTests.cs::T2555WaitFindsALiveGrandchildAfterItsParentDetaches",
    "Dsh.AgentLoop.Tests/SubagentWaiterTests.cs::T2556WaitRechecksARevivedSiblingAfterAnotherChildBecomesIdle",
    "Dsh.AgentLoop.Tests/SubagentWaiterTests.cs::T2557WaitTracksAnUnpublishedGrandchildUntilPublishOrRollback",
    "Dsh.AgentLoop.Tests/SubagentWaiterTests.cs::T2558CreateFailureSettlesItsMaterialization",
    "Dsh.AgentLoop.Tests/SubagentWaiterTests.cs::T2559CancellationSettlesItsMaterialization",
    "Dsh.AgentLoop.Tests/SubagentWaiterTests.cs::T2560WaitJoinsAResumedChildBeforeItIsPublished",
    "Dsh.AgentLoop.Tests/SubagentWaiterTests.cs::T2561FiberTeardownSettlesAnActiveWait",
    "Dsh.Sdk.Tests/SdkWaitSubagentTests.cs::T2562SessionWaitJoinsProductionSubagentMaterialization",
]
test = entry["test"] + ";" + ";".join(added)
subprocess.run(
    [sys.executable, "porting/scripts/diff_register.py", "update", "N016", "--test", test],
    check=True,
)
'@ | python -
```

Expected: the script reports `已更新 N016` and regenerates `porting/02-differences.md`; do not hand-edit its rendered table.

- [ ] **Step 3: Refresh the per-project test baseline**

Run the AgentLoop and SDK test projects in Release and update only their rows in `porting/11-test-baseline.md`, preserving the existing per-project count convention.

- [ ] **Step 4: Run architecture and difference-ledger guards**

Run:

```powershell
dotnet test test\Dsh.Architecture.Tests\Dsh.Architecture.Tests.csproj -c Release
python porting/scripts/diff_register.py check
git diff --check
```

Expected: architecture tests pass, the difference ledger reports zero hard errors, and `git diff --check` reports no whitespace errors.

## Self-Review Checklist

- [ ] Every requirement in `docs/superpowers/specs/2026-12-04-n016-subagent-wait-design.md` is covered by Tasks 1–5.
- [ ] The materialization lease settles on success, failure, cancellation, and fiber teardown.
- [ ] The lifecycle coordinator never becomes a parallel live-agent or SDK-session table.
- [ ] Parked-only waits return the correct joined-work boolean and preserve queued input.
- [ ] SDK failure semantics and outer loop are unchanged.
- [ ] N016 remains `gap`; ACP and N008 are untouched.
- [ ] Record measured test counts and final test method names in the roadmap and test baseline.
