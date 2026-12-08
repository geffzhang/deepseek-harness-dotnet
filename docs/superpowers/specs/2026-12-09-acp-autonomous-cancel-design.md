# ACP Autonomous Cancellation Design

## Context

The ACP bridge registers `session/cancel` as a notification. It currently
cancels a prompt through `AcpPromptCancellation`, but has no control seam for
autonomous Agent work when no ACP prompt is active.

The locked behavior source is
`deepseek-harness@687f282e8625c6b8d11ff58211a90524be2e4317`. In
`packages/acp/acp/src/session.ts`, `AcpSession.cancel()` cancels the inflight
prompt and calls `agent.cancel({ kind: 'user' })` when there is no inflight
prompt. The upstream `turns.spec.ts` case “cancels autonomous running work
without an in-flight prompt” verifies this behavior.

The C# port already has the corresponding pure decision in
`AcpCancelPolicy` and a policy test, but `AcpBridgeHandlers` only invokes the
prompt cancellation registry. The missing behavior is the handler-to-session
cancellation seam, not the policy decision itself.

## Goal

Add a narrow, injectable ACP handler path that delegates cancellation of
autonomous work for a valid session when that session has no active ACP prompt.
Keep ACP transport and session/Agent implementation details separated.

## Design

Keep the existing `AcpBridgeHandlers.Register` and `AcpBridgeHost` constructor
signatures. Add overloads that take a required `Action<string>` for
session-scoped autonomous cancellation. The callback receives the validated
session ID; the callback-enabled host passes it through to the handler.
Reject a null callback when constructing through either new overload.

For `session/cancel`:

1. If the session ID is absent, malformed, or unknown, do nothing, preserving
   the existing notification behavior.
2. If a valid session has an active ACP prompt, cancel only its prompt token.
   Do not call the autonomous-work callback.
3. If a valid session has no active ACP prompt, invoke the callback once for
   that session ID.

Add `AcpPromptCancellation.TryCancel(sessionId)` while preserving the existing
`Cancel(sessionId)` API. `TryCancel` reports whether it found and cancelled an
active prompt. Its decision must be coordinated with prompt start/finish so the
handler does not perform an `IsActive` check followed by a separate cancel
operation; that check-then-act sequence could lose a cancellation at prompt
completion.

The existing overloads remain available and keep their current behavior. A
host must opt into the new overload to provide autonomous cancellation; this
slice does not claim that every existing host has an Agent control callback.
The injected action is synchronous and must not throw, matching the underlying
Agent cancellation control. Because `session/cancel` is a notification, this
design adds no response frame or notification error channel.

## Scope and non-goals

- Do not change `authenticate`, `session/list`, or `session/resume`.
- Do not compose, own, or restore a real ACP `Agent` or persistence session.
- Do not change prompt cancellation, cancellation-versus-error mapping, or
  notification framing.
- Do not redesign notification exception handling or the stdio input loop.
- Do not claim that N008 or B5 is complete; real Agent composition remains a
  separate integration task.

## Validation

Add focused coverage for the callback-enabled path:

1. A valid session with no active prompt invokes the callback once with its ID.
2. Cancelling an active prompt returns the cancelled stop reason and does not
   invoke the callback.
3. An unknown session remains a no-op and produces no response frame.
4. The callback-enabled host routes a wire notification to the callback.
5. Existing handler and host entry points remain usable without source changes.

Run the targeted `Dsh.Acp.Tests` suite. Update the canonical
`porting/differences.jsonl` through `porting/scripts/diff_register.py` and
regenerate `porting/02-differences.md`; do not hand-edit its rendered table.
Record only the handler cancellation seam addressed by this slice, leaving the
real Agent integration boundary explicit.

## Alternatives considered

- **Chosen: callback-enabled overloads.** Preserve existing public entry points
  while making autonomous cancellation an explicit host capability. The seam
  is directly testable without composing a real Agent.
- **Require a callback on every existing entry point.** This makes the
  capability mandatory but changes existing call sites and broadens this
  protocol slice.
- **Integrate the real ACP Agent lifecycle now.** This would provide an
  end-to-end autonomous cancellation test, but also expands into production
  session composition and persistence/resume wiring.
- **Record the gap without implementation.** This preserves the current
  boundary but does not fix the upstream-observed handler behavior.
