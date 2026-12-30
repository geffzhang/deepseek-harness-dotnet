#!/usr/bin/env node
/**
 * Scripted stand-in for an ACP agent subprocess, driven entirely by env vars —
 * no model, no network, no harness imports. Port of upstream
 * `packages/subagent/subagent-acp/tests/mock-acp-server.ts` to bare NDJSON-RPC
 * so Node 22 native type stripping can run it without @agentclientprotocol/sdk.
 *
 * Wire methods (ACP 1.x):
 *   requests:  initialize, session/new, session/prompt, session/request_permission (client -> agent)
 *   notifications: session/cancel (client -> agent), session/update (agent -> client)
 *
 * Script vocabulary (all optional):
 * - MOCK_TEXT: assistant text streamed as one agent_message_chunk (default `mock child answer`).
 * - MOCK_ECHO_ENV: stream that env variable's value (or `<NAME unset>`) instead of MOCK_TEXT.
 * - MOCK_ECHO_CWD: if `1`, stream `process.cwd() + "\n" + sessionCwd`.
 * - MOCK_STOP: ACP StopReason returned from session/prompt (default `end_turn`).
 * - MOCK_HANG: if `1`, prompt never resolves until session/cancel.
 * - MOCK_IGNORE_CANCEL: if `1` (with MOCK_HANG), ignore session/cancel entirely.
 * - MOCK_PERMISSION: if `1`, request permission before answering.
 * - MOCK_NO_ALLOW: with MOCK_PERMISSION, offer only a reject-shaped option.
 * - MOCK_PERMISSION_IGNORE_DECISION: with MOCK_PERMISSION, continue after a denial.
 * - MOCK_TOOL_KIND: toolCall.kind in the permission request.
 * - MOCK_THOUGHT: emit a non-message agent_thought_chunk before the answer.
 * - MOCK_CRASH_ON_INITIALIZE / MOCK_CRASH_ON_PROMPT / MOCK_CRASH_ON_CANCEL / MOCK_CRASH_AFTER_CHUNK.
 * - MOCK_READY_FILE: touch once prompt is in flight (condition-based synchronization).
 * - MOCK_PROMPT_HOLD: wait while this file exists before answering.
 * - MOCK_MISSING_SESSION_ID: return `{}` from session/new (startup rollback probe).
 * - MOCK_NEWSESSION_READY + MOCK_NEWSESSION_GO: gate session/new deterministically.
 * - MOCK_ECHO_INIT / MOCK_ECHO_PROMPT: append params JSONL for wire assertions.
 * - MOCK_FLUSH_ON_EOF (+ MOCK_FLUSH_DELAY_MS): touch the marker and exit after stdin EOF.
 * - MOCK_IGNORE_EOF (+ MOCK_SIGTERM_FILE): stay alive past EOF, exit on SIGTERM.
 * - MOCK_TRAP_SIGTERM: with MOCK_IGNORE_EOF, survive SIGTERM to force SIGKILL.
 * - MOCK_STDERR: write one line to stderr at boot (diagnostic-leak probe).
 */

import { appendFileSync, existsSync, watch, writeFileSync } from 'node:fs'
import { dirname } from 'node:path'
import process from 'node:process'
import { createInterface } from 'node:readline'

const env = process.env

if (env.MOCK_STDERR !== undefined) process.stderr.write(`${env.MOCK_STDERR}\n`)

const ECHO_CWD = env.MOCK_ECHO_CWD === '1'
const ECHO_ENV_NAMES = (env.MOCK_ECHO_ENV ?? '').split(',').filter(name => name.length > 0)

function assistantText(): string {
  const parts = []
  if (ECHO_CWD) parts.push(`${process.cwd()}\n${sessionCwd ?? ''}`)
  for (const name of ECHO_ENV_NAMES) {
    parts.push(`${name}=${env[name] ?? `<${name} unset>`}`)
  }
  parts.push(env.MOCK_TEXT ?? 'mock child answer')
  return parts.join('\n')
}
const STOP = env.MOCK_STOP ?? 'end_turn'
const HANG = env.MOCK_HANG === '1'
const WANT_PERMISSION = env.MOCK_PERMISSION === '1'
const IGNORE_PERMISSION_DECISION = env.MOCK_PERMISSION_IGNORE_DECISION === '1'
const NO_ALLOW = env.MOCK_NO_ALLOW === '1'
const THOUGHT = env.MOCK_THOUGHT === '1'
const CRASH_ON_INITIALIZE = env.MOCK_CRASH_ON_INITIALIZE === '1'
const CRASH_ON_CANCEL = env.MOCK_CRASH_ON_CANCEL === '1'
const CRASH_ON_PROMPT = env.MOCK_CRASH_ON_PROMPT === '1'
const CRASH_AFTER_CHUNK = env.MOCK_CRASH_AFTER_CHUNK === '1'
const IGNORE_CANCEL = env.MOCK_IGNORE_CANCEL === '1'
const TOOL_KIND = env.MOCK_TOOL_KIND
const READY_FILE = env.MOCK_READY_FILE
const FLUSH_ON_EOF = env.MOCK_FLUSH_ON_EOF

let resolveCancel = null
let sessionCwd = undefined

function write(message) {
  process.stdout.write(`${JSON.stringify(message)}\n`)
}

function notify(method, params) {
  write({ jsonrpc: '2.0', method, params })
}

function respond(id, result) {
  write({ jsonrpc: '2.0', id, result })
}

function request(id, method, params) {
  return new Promise((resolve) => {
    pending.set(id, resolve)
    write({ jsonrpc: '2.0', id, method, params })
  })
}

const pending = new Map()

function notifyMessage(sessionId, text) {
  notify('session/update', {
    sessionId,
    update: {
      sessionUpdate: 'agent_message_chunk',
      content: { type: 'text', text },
    },
  })
}

async function handlePrompt(params) {
  if (CRASH_ON_PROMPT) process.exit(1)
  const sessionId = params.sessionId
  const hold = env.MOCK_PROMPT_HOLD
  if (hold !== undefined) {
    const released = new Promise((resolve) => {
      const check = () => { if (!existsSync(hold)) resolve() }
      const watcher = watch(dirname(hold), check)
      watcher.on('error', () => resolve())
      check()
    })
    await released
  }
  if (WANT_PERMISSION) {
    const options = NO_ALLOW
      ? [{ optionId: 'no', name: 'Reject', kind: 'reject_once' }]
      : [
          { optionId: 'yes', name: 'Allow', kind: 'allow_once' },
          { optionId: 'no', name: 'Reject', kind: 'reject_once' },
        ]
    const toolCall = { toolCallId: 'mock-call', title: 'mock side effect' }
    if (TOOL_KIND !== undefined) toolCall.kind = TOOL_KIND
    const decision = await request('perm_1', 'session/request_permission', {
      sessionId,
      toolCall,
      options,
    })
    const outcome = decision?.outcome?.outcome
    if (outcome === 'cancelled' && !IGNORE_PERMISSION_DECISION) {
      return { stopReason: 'cancelled' }
    }
  }
  if (THOUGHT) {
    notify('session/update', {
      sessionId,
      update: {
        sessionUpdate: 'agent_thought_chunk',
        content: { type: 'text', text: 'thinking…' },
      },
    })
  }
  const text = assistantText()
  notifyMessage(sessionId, text)
  if (CRASH_AFTER_CHUNK) {
    await new Promise((resolve) => { setImmediate(resolve) })
    process.exit(17)
  }
  if (READY_FILE !== undefined) writeFileSync(READY_FILE, 'ready')
  if (HANG) {
    return new Promise((resolve) => {
      resolveCancel = (reason) => { resolve({ stopReason: reason }) }
    })
  }
  return { stopReason: STOP }
}

const reader = createInterface({ input: process.stdin })
reader.on('line', (line) => {
  if (line.trim().length === 0) return
  const frame = JSON.parse(line)
  if (frame.id !== undefined && frame.method !== undefined) {
    const params = frame.params ?? {}
    switch (frame.method) {
      case 'initialize':
        if (CRASH_ON_INITIALIZE) process.exit(11)
        if (env.MOCK_ECHO_INIT !== undefined) appendFileSync(env.MOCK_ECHO_INIT, `${JSON.stringify(params)}\n`)
        respond(frame.id, {
          protocolVersion: 1,
          agentCapabilities: { promptCapabilities: { image: false, audio: false, embeddedContext: false } },
          authMethods: [],
        })
        return
      case 'session/new':
        sessionCwd = params.cwd
        if (env.MOCK_NEWSESSION_READY !== undefined && env.MOCK_NEWSESSION_GO !== undefined) {
          writeFileSync(env.MOCK_NEWSESSION_READY, 'at-newSession')
          const go = env.MOCK_NEWSESSION_GO
          const id = frame.id
          const poll = setInterval(() => {
            if (!existsSync(go)) return
            clearInterval(poll)
            respond(id, { sessionId: 'mock-session' })
          }, 5)
          return
        }
        if (env.MOCK_MISSING_SESSION_ID === '1') {
          respond(frame.id, {})
          return
        }
        respond(frame.id, { sessionId: env.MOCK_SESSION_ID ?? 'mock-session' })
        return
      case 'session/prompt':
        if (env.MOCK_ECHO_PROMPT !== undefined) appendFileSync(env.MOCK_ECHO_PROMPT, `${JSON.stringify(params)}\n`)
        void handlePrompt(params).then(
          (result) => respond(frame.id, result),
          (error) => write({ jsonrpc: '2.0', id: frame.id, error: { code: -32603, message: String(error) } }),
        )
        return
      default:
        write({ jsonrpc: '2.0', id: frame.id, error: { code: -32601, message: `unknown method: ${frame.method}` } })
        return
    }
  }
  if (frame.id !== undefined && frame.method === undefined) {
    const resolve = pending.get(frame.id)
    if (resolve !== undefined) {
      pending.delete(frame.id)
      resolve(frame.result)
    }
    return
  }
  if (frame.method === 'session/cancel') {
    if (CRASH_ON_CANCEL) process.exit(1)
    if (!IGNORE_CANCEL) resolveCancel?.('cancelled')
    return
  }
})

if (env.MOCK_TRAP_SIGTERM === '1') {
  process.on('SIGTERM', () => { /* trapped: refuse to exit on the graceful signal */ })
  setInterval(() => { /* stay alive until SIGKILL */ }, 1_000)
  if (READY_FILE !== undefined) writeFileSync(READY_FILE, 'trap-armed')
}

if (FLUSH_ON_EOF !== undefined) {
  const flushDelayMs = Number(env.MOCK_FLUSH_DELAY_MS ?? '150')
  process.stdin.on('end', () => {
    setTimeout(() => {
      writeFileSync(FLUSH_ON_EOF, 'flushed')
      process.exit(0)
    }, flushDelayMs)
  })
}

if (env.MOCK_IGNORE_EOF === '1') {
  const sigtermFile = env.MOCK_SIGTERM_FILE
  process.on('SIGTERM', () => {
    if (sigtermFile !== undefined) writeFileSync(sigtermFile, 'sigterm')
    process.exit(0)
  })
  setInterval(() => { /* stay alive past EOF until SIGTERM */ }, 1_000)
  if (READY_FILE !== undefined) writeFileSync(READY_FILE, 'ignore-eof-armed')
}
