# N016 `session/wait` subagent convergence design

## Context

`Dsh.Sdk` already implements the outer `session/wait` loop: it verifies the parent agent is live, waits for idle, reads the session sequence, asks `ISubagentWaiter` to join descendant work, and rechecks parent liveness, status, sequence, and pending failure.

The current `SubagentWaiter` is intentionally minimal. It discovers descendants from currently registered agents and waits for each agent's `WhenIdleAsync`. It cannot observe an in-progress child materialization before registration, preserve ancestry when an intermediate agent is detached, or coordinate the full wake/drain lifecycle. Those limitations leave the N016 SDK compatibility gap open.

The relevant implementation is in `src/Dsh.AgentLoop/SubagentWaiter.cs`, `src/Dsh.AgentLoop/AgentRegistry.cs`, and `src/Dsh.Sdk/SdkInitializeHandler.cs`. The current wait-loop behavior and its evidence are recorded in `porting/05-roadmap.md` §§612 and 749–750 and in `porting/differences.jsonl` N016.

## Goals

- Implement the upstream `waitForChildren` convergence behavior required by SDK `session/wait`.
- Observe child creation and restoration before their agents become resident.
- Preserve runtime ancestry across descendant creation and lifecycle changes.
- Handle parked inboxes, wake/poke, draining, and concurrent child materialization according to the pinned upstream contract.
- Preserve the existing SDK outer loop, wire response, and failure semantics.
- Keep `AgentRegistry` as the sole source of truth for live agents.

## Out of scope

- Completing every remaining N016 SDK difference or resolving N016.
- Porting the complete upstream subagent package, including provider, descriptor, tool, or user-facing orchestration surfaces unrelated to `waitForChildren`.
- Changing ACP behavior or N008. ACP is a separate follow-up design and implementation batch.
- Replacing the SDK session directory with a second session or agent registry.

## Architecture

Add a lifecycle coordination service in `Dsh.AgentLoop`. It coordinates subagent lifecycle with `AgentRegistry` rather than maintaining a parallel live-agent table.

The service records materializations before `AgentRegistry.CreateAsync` or `ResumeAsync` invokes the registered factory. A successful operation becomes resident when the agent is registered; failed, cancelled, or thrown operations settle their materialization in all cases. Parent-child creation captures an immutable runtime ancestry snapshot so a live grandchild remains discoverable even if an intermediate ancestor is detached.

`SubagentWaiter` uses the lifecycle service for stable snapshots and waits. `SdkInitializeHandler.SessionWaitAsync` retains its existing public contract and outer ordering; it delegates descendant convergence and repeats its current idle/sequence checks after joined work.

The lifecycle service is scoped to the owning Cordis fiber. Teardown must stop new materializations and settle or drain existing wait operations in the order required by the pinned upstream contract.

## Data flow

1. A child create or resume operation begins and registers a materialization associated with its parent and captured ancestry.
2. The factory completes. On success, the child is represented as resident through the existing `AgentRegistry`; on failure or cancellation, the materialization is settled without leaving a permanent waiter.
3. `session/wait` waits for the parent to become idle, reads its sequence, and asks the coordinator to converge all descendant work.
4. The coordinator waits for known materializations, snapshots descendants, and applies the upstream wake/poke, inbox, drain, and idle rules. It repeats after asynchronous boundaries if new descendants or work appeared.
5. Once descendant work is stable, `session/wait` rechecks parent liveness, idle status, sequence, and pending failure. It returns `{}` only when the existing SDK completion conditions hold.

The behavior baseline is the DSH commit pinned in `porting/00-reference.md` and `porting/reference-lock.json`. The exact conditions for poking parked agents, treating pending inbox work, capacity, and descendant drain must be verified against that revision's `waitForChildren` implementation and tests; they are not inferred from `IInbox.HasPending` alone.

## Failure and lifecycle semantics

- A materialization is always settled, including factory exception and cancellation paths.
- A child wait failure propagates as a failure; it is never converted to an empty child set or a success-shaped `{}`.
- Parent detachment continues to be detected by the existing SDK live-agent checks.
- Existing `session/wait` failure-table behavior and sequence rechecks remain unchanged.
- Fiber teardown prevents new lifecycle registration and drains in-flight coordinator work without silently abandoning it.

## Verification

Add behavior tests at two levels:

- Coordinator tests using real `AgentRegistry` create/resume/register/detach paths for empty descendants, in-progress materialization, materialization failure/cancellation, nested ancestry, parked inbox behavior, concurrent new descendants, non-idle children, and wait failures.
- SDK integration tests through `SdkServer.CreateHandlers` and the JSON-RPC `session/wait` request for parent detachment, repeated idle/sequence checks, failure propagation, and the unchanged `{}` success response.

Tests must distinguish the old waiter from the new behavior through externally observable outcomes. They must not pass solely by asserting internal counters, collection contents, or constants.

Run the Release test suites for `Dsh.Sdk.Tests` and `Dsh.AgentLoop.Tests`, the architecture guard suite, and `python porting/scripts/diff_register.py check`.

## Completion criteria

- Wait observes materializations and all runtime descendants required by the pinned upstream contract, including concurrent and nested cases.
- Parked inbox, poke/drain, and teardown behavior match the pinned upstream tests.
- All relevant Release test suites and architecture guards pass.
- N016 is updated with evidence while remaining `gap` until all of its remaining SDK behavior differences are closed.
- No ACP or N008 status is changed by this batch.
