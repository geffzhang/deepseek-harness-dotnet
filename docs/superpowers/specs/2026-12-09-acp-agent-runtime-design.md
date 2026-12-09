# ACP Agent Runtime Design

## Context

The behavior reference is locked to
`deepseek-harness@687f282e8625c6b8d11ff58211a90524be2e4317`. The ACP bridge
already handles protocol messages, prompt admission, cancellation, settlement,
and resume through injected seams. It does not yet compose those seams with a
real Dsh Agent and the production session persistence service.

The repository already provides `AgentRegistry.CreateAsync` and
`ResumeAsync`, `IAgent.Followup` and `Cancel`, session event observation and
flush, persistence list/stat operations, and ACP update/settlement helpers.
The production path should connect these components rather than introduce a
second agent loop or persistence catalog.

## Goal

Add an explicit production runtime composition path that supports the first
usable persisted ACP session loop:

`session/new -> session/prompt -> session/update -> cancel/close -> session/list or session/resume -> session/prompt`

Keep the existing callback-based `AcpBridgeHost` and handler registration APIs
available for current callers and tests.

## Design

### Runtime ownership and sources of truth

Add an `AcpAgentSessionRuntime` composition component used by a new explicit
production host entry point. It receives the owning Cordis `Context`,
`AgentRegistry`, `SessionPersistence`, and the existing ACP configuration and
MCP-mount seams. It owns the in-process session lifecycle records, each
containing the `AgentHandle`, `IAgent`, model-selection control, prompt slot,
event subscriptions, and any tracked output-drain task.

`SessionPersistence` is the only persistent source for production `list`,
`stat`, and `resume`. ACP runtime records are transient reservations and
ownership state only; they do not persist a second session header/catalog.
Existing non-production registry/store APIs remain available for compatibility
and their current tests.

Use UUIDv4 session identifiers on the production creation path, matching the
locked upstream behavior. Keep the existing deterministic registry identifier
path for existing callers and tests.

The production composition installs model selection on each Agent through
`ModelSelectionInstaller`. `AcpModelControl` remains the configuration
authority: a pinned selection governs its current prompt, while configuration
changes apply to subsequent unpinned prompts. Resume restores the ACP selection
from the persisted request header using `AcpSessionSelection.Restore`.

### Create, list, and resume

For `session/new`, validate the request before creating resources. Create the
Agent through `AgentRegistry.CreateAsync`, set the requested cwd in session
metadata, install model selection and existing configured seams, and flush the
session before reporting success. If setup or flush fails, dispose any created
handle, release the active reservation, and preserve the original failure
(including cleanup failures).

Production `session/list` and `session/resume` query `SessionPersistence`.
Apply the existing ACP eligibility and filtering rules, plus in-process
reservations so a session being resumed or deferred-close is not offered as
available. Resume reserves the session before calling
`AgentRegistry.ResumeAsync`, restores model selection, then publishes the
active record. A failed resume releases the reservation and disposes any
partially created handle so a later retry is possible.

### Prompt and event flow

The handler retains the existing admission order and single-flight gate. After
session admission and prompt-content validation, convert admitted blocks to a
`UserMessage` and submit it using `IAgent.Followup`. Correlate the accepted
message to its exact turn from the Agent inbox-claimed event; only events
belonging to that turn may settle the request.

Observe committed session events and Agent status/error events. Project
assistant and tool output through the existing ACP update helpers, preserving
source event order. Track the asynchronous output tail explicitly so a
notification write failure is surfaced by the owning prompt rather than
silently lost in a fire-and-forget callback.

Settle only after the root Agent is idle, descendants have drained through the
existing AgentRegistry/subagent-waiter APIs, and the output tail is drained.
Recheck turn ownership before final settlement. Preserve the existing
`AcpPromptLifecycle`, `AcpTurnCorrelation`, and `AcpSettlementPolicy`
priorities for cancellation, Agent errors, output errors, and successful
completion.

### Cancel, close, and deferred cleanup

`session/cancel` cancels the active Agent prompt using the explicit user-cancel
cause. It must not be reported as an Agent failure. Existing cancel behavior
for sessions without an active prompt and unknown sessions remains unchanged.

Close is idempotent and owns cancellation, root/descendant drain, output-tail
drain, session flush, and handle disposal. It waits at most five seconds, as
previously approved. If that bound expires, keep the old handle and prompt slot
owned by a closing runtime record, hide the session from available list/resume
results, and reject resume. Do not dispose or release the slot while old work
can still run. Once the Agent is truly idle and output is drained, finish
flush/disposal and make the persisted session eligible for resume. Aggregate
teardown failures rather than silently discarding them.

The production runtime is scoped to its owning Context and exposes asynchronous
shutdown. Shutdown stops new admissions, cancels active prompts, then awaits
true Agent/output quiescence before flushing and disposing owned sessions; it
does not apply the per-session five-second response bound or force-dispose a
still-running handle. The legacy synchronous host API retains its existing
behavior.

### Errors and compatibility

- Preserve existing JSON-RPC validation errors and error precedence, including
  the exact same-session in-flight prompt error.
- Map user cancellation to the existing `cancelled` prompt outcome.
- Surface Agent, persistence, setup, and output failures as errors; do not
  return success-shaped results or swallow failures during cleanup.
- Preserve existing `AcpBridgeHost` constructors, callback-based handler
  registration, and test seams. The real runtime is an additive composition
  path.
- Do not add a separate Agent loop, persistent ACP header store, MCP client,
  token-meter, or attachment backend. Continue using existing injected seams.
- This is a first vertical runtime slice, not a claim that B5 or N008 is
  complete. Official ACP SDK interoperability remains a later acceptance step.

## Tests

Use a fake AgentFactory/runtime and fake `SessionPersistence`; no model
credentials or external service calls are required. Exercise the production
host path at the JSON-RPC boundary and cover:

1. `session/new` flushes before success; setup/flush failure disposes and
   releases reservations.
2. A prompt yields correctly ordered `session/update` notifications and a
   matching final response; unrelated or late-turn events cannot settle it.
3. User cancel, Agent error, persistence error, and output-write failure remain
   distinguishable and release prompt ownership correctly.
4. Close drains and flushes once; after the five-second timeout the session is
   hidden and resume is rejected until the old Agent and output tail settle.
5. After deferred cleanup, list/resume succeeds from persisted state and a new
   prompt works; concurrent resume and failed-resume retry are safe.
6. Model selection restored on resume is used for the next prompt, while
   changes during a pinned prompt affect only later prompts.
7. Runtime shutdown prevents new work and drains owned sessions to quiescence
   without changing legacy host behavior.

Retain the existing ACP handler, lifecycle, cancellation, and persistence
tests. Run the focused new runtime tests and the complete `Dsh.Acp.Tests`
project.

## Alternatives considered

- **Chosen: add an explicit runtime composition component.** This connects the
  real Agent and persistence through existing seams while preserving the
  protocol handler's testability and compatibility APIs.
- **Put Agent creation, persistence, and event ownership directly in the
  existing handlers.** Rejected because it mixes transport dispatch with
  runtime lifetime and makes failures harder to isolate and test.
- **Keep the injected prompt executor as the only path.** Rejected because it
  leaves the production Agent/persistence loop unconnected.
