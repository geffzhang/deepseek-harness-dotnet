# ACP Prompt Single-Flight Design

## Context

The locked behavior source is
`deepseek-harness@687f282e8625c6b8d11ff58211a90524be2e4317`.
In `packages/acp/acp/src/session.ts`, `AcpSession.prompt()` checks
`this.inflight` and rejects a second prompt for that session with
`invalidParams('a prompt is already in flight for this session')` before
admitting prompt content. It reserves the in-flight state before its first
asynchronous admission step.

The C# port already has `AcpPromptSlot`, with pure tests for same-session
exclusion, cross-session independence, and idempotent lease release.
`AcpBridgeHandlers.RegisterCore`, however, does not use that slot. Its prompt
handler can start overlapping work for the same session and replace the
session's active cancellation source.

The previous ACP slice added callback-enabled cancellation overloads. A
prompt's reservation and cancellation-token registration must therefore be
coordinated: `session/cancel` must not observe a reserved prompt before its
token is registered and mistakenly delegate to autonomous-work cancellation.

## Goal

Enforce the upstream one-in-flight-prompt-per-session contract on the ACP
handler path while retaining the existing prompt executor and cancellation
boundaries.

## Design

### Admission and reservation

For a known active session, the handler reserves its per-session
`AcpPromptSlot` before validating prompt content or starting asynchronous
admission. This preserves upstream precedence: while a prompt is in flight, a
second request is rejected as already in flight even if its prompt content is
also malformed.

The reservation and creation/registration of the linked prompt cancellation
source are one coordinated transition. The cancellation handler must observe
either no in-flight prompt or a fully cancellable prompt; it must never mistake
the short reservation/start window for autonomous idle work.

The slot lease remains held until the handler has completed its full success or
failure path and constructed its result for the JSON-RPC dispatcher. It is
released on every exit, including invalid content, image-admission failure,
executor failure, and cancellation. A failed second request does not cancel,
replace, or release the first prompt's state.

### Observable behavior

1. A second concurrent `session/prompt` for the same session fails with JSON-RPC
   invalid-params code `-32602` and message
   `a prompt is already in flight for this session`.
2. Prompts for different sessions remain independent and may run concurrently.
3. After the first prompt settles or fails, a subsequent prompt for that
   session can be admitted.
4. `session/cancel` continues to cancel an active prompt token. With no active
   prompt it uses the optional autonomous-work callback; unknown sessions
   remain a no-op and the notification produces no response frame.

Per-session slot state is scoped to the bridge and follows session lifetime.
It is reclaimed when a newly created session is rolled back or when a closed
session has no prompt handler still running. The existing close drain is
bounded; if it returns after timeout while the executor is still running, keep
the occupied slot across resume. A prompt sent after that resume is rejected
as already in flight until the old handler settles. The slot can then be
reclaimed, and a later prompt can acquire a fresh slot.

### Compatibility and scope

- Preserve the existing `AcpBridgeHandlers.Register` and `AcpBridgeHost`
  constructor signatures and the callback-enabled overloads.
- Keep the existing injected `AcpPromptExecutor`; do not compose or own a real
  ACP Agent.
- Do not change cancellation-versus-error mapping, prompt settlement policy,
  persistence formats, or resume behavior.
- Do not claim that N008 or B5 is complete.

## Tests

Add focused handler/wire coverage that proves:

1. With one prompt held in the injected executor, a second same-session prompt
   gets the exact invalid-params result and leaves the first prompt running.
2. Two different sessions can hold prompts concurrently.
3. The next prompt is accepted after success, execution failure, and
   cancellation; no path leaves the slot occupied.
4. A malformed second prompt still receives the in-flight error while the
   first prompt is active.
5. Cancellation during asynchronous admission targets the active prompt and
   does not invoke the autonomous-work callback.
6. If close's bounded drain returns while a cancellation-ignoring prompt is
   still running, resume cannot admit another prompt until the old handler
   settles.

Retain the existing pure `AcpPromptSlot` tests and cancellation regression
tests. Run the focused ACP handler/host tests and the complete
`Dsh.Acp.Tests` project.

## Alternatives considered

- **Chosen: connect the existing single-flight slot to the handler.** This
  closes the verified wire-path gap with the smallest behavior change and
  reuses existing state and tests.
- **Integrate the full `AcpPromptLifecycle` state machine into the handler.**
  This would also re-home settlement, turn correlation, and error state; it
  broadens the slice beyond the one-in-flight contract and overlaps existing
  handler behavior.
- **Leave the slot as a pure helper and defer to full Agent composition.**
  This avoids a handler change but leaves the already verified protocol
  contract unenforced at the current wire boundary.
