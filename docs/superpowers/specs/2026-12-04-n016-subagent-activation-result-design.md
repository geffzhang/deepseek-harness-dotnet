# N016 local subagent activation result design

## Context

The pinned upstream `startActivation` exposes a child id, a result task, and disposal
of that exact activation. For local children, the result is captured after the child
and its owned descendants settle, then the handle is disposed, ownership is released,
and settlement notifications finish. A cleanup failure is reported separately from
an already captured execution result.

This repository already has `AgentRegistry` as the live-agent source of truth,
`AgentHandle` for child ownership, `SubagentLifecycle` for materialization and
ancestry, `SubagentAssistantOutput` for final output selection, and
`SubagentResult`/`SubagentStopReason` for terminal data. It does not yet have a
production activation entry point or result lifecycle. `IAgent.WhenIdleAsync` alone
does not prove an activation's result and cleanup have settled.

## Goals

- Add a minimal production entry point for starting a local child activation from
  an exact live parent and an initial `UserMessage`.
- Return an activation receipt with the child identity, a result task, and
  idempotent disposal of that exact activation.
- Capture output from the child's own session-event suffix using the existing
  output projection and represent its durable terminal outcome with the existing
  subagent result types.
- Keep the activation result pending until child settlement and handle cleanup have
  completed; preserve the execution result if later cleanup fails, while reporting
  cleanup failure explicitly through disposal.
- Let descendant waiting observe activation settlement, not merely child idleness.
- Keep `AgentRegistry` as the sole live-agent truth. Activation records may track
  per-run result and disposal, but must not become a parallel agent/session registry.

## Out of scope

- External subagent providers, provider registration, capacity pools, structured
  output, cold-resume activation, and the complete upstream `subagents` API.
- Parent-delivery notices or caller-versus-parent delivery routing.
- `failureAt` observation for an `agent/error` event without a subsequent durable
  terminal event. That behavior remains a separate N016 slice; this design must not
  pretend `WhenIdleAsync` supplies that missing observation.
- Changing the SDK `session/wait` wire shape, ACP, or N008.

## Architecture and behavior

The local activation runtime accepts a parent, child creation options, and an
initial `UserMessage`. It verifies the exact parent is still registered, creates
the child through the existing `AgentRegistry` factory path with that parent, and
delivers the initial message with the existing follow-up operation. It returns a
receipt only after creation and initial delivery succeed. If either step fails,
the new handle is disposed and the original failure is surfaced; cleanup failure
must not turn the failed start into success.

The receipt is bound to the exact activation instance, not only its child id. Its
result captures the final assistant output from the activation's session suffix
and the durable terminal stop reason. Natural settlement requires the local child
to be idle with no pending turn/step input and no owned live descendants. An idle
child with parked input remains resident. After the final state is revalidated,
the runtime closes admission, disposes the exact `AgentHandle`, releases activation
ownership, and completes the result. Disposal is idempotent and shares the same
closing operation across concurrent callers.

If execution-result capture fails, the result task rejects with that original
failure. If result capture succeeds but handle disposal fails, the result remains
available and disposal reports the cleanup failure; errors must not be silently
discarded or converted into a success-shaped result. `SubagentWaiter` must continue
to re-snapshot after asynchronous boundaries and wait for an activation that is
closing, so `session/wait` cannot return before activation cleanup settles.

The runtime may retain activation-specific state and parent-child ownership, but
live membership and exact-instance checks always go through `AgentRegistry`.
`SubagentLifecycle` remains responsible for materialization and ancestry rather
than becoming another live-agent table.

## Verification

Add focused Release tests for:

- Successful local start returns the created child and does not complete its
  result before the child has settled and its handle has been disposed.
- Initial delivery failure rolls back the created handle and propagates the
  original failure.
- Final output is taken only from the child's activation suffix and the durable
  stop reason is preserved.
- Parked input and live descendants prevent natural settlement; descendant
  completion wakes the owner and allows settlement.
- Repeated or concurrent disposal targets the same activation and does not
  dispose a replacement agent with the same id.
- Cleanup failure is observable and does not erase a previously captured result.
- `session/wait` remains pending until activation cleanup finishes.

Run the targeted `Dsh.AgentLoop.Tests` and `Dsh.Sdk.Tests` Release suites,
`Dsh.Architecture.Tests`, `python porting/scripts/diff_register.py check`, and
`git diff --check`. Update N016 evidence while keeping its status `gap`.
