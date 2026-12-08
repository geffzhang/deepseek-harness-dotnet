# SDK JSON-RPC Host Design

## Context

The repository already has a generic newline-delimited JSON-RPC transport in
`Dsh.Sdk.Protocol`, and `Dsh.Sdk` has production handler construction through
`SdkServer.CreateHandlers`. Today callers still connect the transport,
`SdkRequestDispatcher`, and handlers manually. The ACP host is separate and is
not the SDK server entry point.

## Goal

Provide a small production composition boundary for serving SDK JSON-RPC
requests, while preserving the existing transport, handler semantics, and
explicit event-bridge ownership.

## Design

Add `SdkJsonRpcHost` in `Dsh.Sdk`. Its constructor accepts the existing
`Context`, `IJsonRpcInput`, and `IJsonRpcOutput`, plus an optional image store.
It constructs production handlers with `SdkServer.CreateHandlers`, connects
them through `SdkRequestDispatcher` to a `JsonRpcLineTransport`, and exposes an
`ISdkNotificationSink` backed by that same transport.

`Start` subscribes the transport to the input and is idempotent. The host is
one-shot: after disposal it cannot be restarted. `Dispose` closes the transport,
detaches its input listeners, and rejects in-flight transport requests. It does
not dispose the supplied streams or the `Context`; the caller owns both.
`IJsonRpcInput` is push-based, so starting the underlying read loop remains the
caller's responsibility. A previously obtained notification sink rejects writes
after host disposal with `ObjectDisposedException`.

Notification event bridges remain explicit. Callers mount the existing
`SdkServer.Mount...Bridge` methods with the host's notification sink and retain
their returned handles. The host neither mounts nor disposes those bridges.

## Scope and non-goals

- Do not change JSON-RPC framing, error mapping, handler behavior, or ACP.
- Do not add a Console/stdin/stdout adapter or take ownership of stream reads.
- Do not automatically mount notification bridges or dispose the host
  `Context`.
- Do not implement the remaining `N016` business-handler gaps.

## Validation

Add focused `Dsh.Sdk.Tests` coverage using paired in-memory JSON-RPC endpoints
and a real `Context`:

1. A request traverses host → dispatcher → production handlers and returns the
   expected initialize result.
2. The exposed notification sink emits a notification frame without an `id`.
3. Repeated `Start` does not duplicate input subscriptions.
4. Disposal stops further input dispatch and leaves caller-owned input/output
   and `Context` usable.

Keep the existing protocol and ACP test suites as regression coverage.

## Alternatives considered

- **Handler-injected host:** accepts `ISdkRequestHandlers`, leaving production
  callers to construct and connect handlers themselves. This keeps the host
  more generic but does not close the observed production wiring gap.
- **Context-managed host:** automatically mounts event bridges and manages
  context-level disposers. This is more turnkey but expands the host's
  lifecycle ownership into shared context services.
- **Chosen: thin Context-backed host:** wires production request handling while
  keeping streams, context, and event-bridge lifetimes explicit.
