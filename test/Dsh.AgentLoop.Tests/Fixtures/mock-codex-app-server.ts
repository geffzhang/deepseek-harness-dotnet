/**
 * Scriptable Codex app-server stdio fixture (Node 22 native type stripping).
 * Ported from the upstream `subagent-codex` keyless real-subprocess test harness:
 * speaks real line-delimited JSON-RPC 2.0 over real stdio, with no SDK dependency,
 * no model and no credentials.
 */
import { existsSync, readFileSync, writeFileSync, appendFileSync } from 'node:fs'

type Obj = Record<string, any>

const env: Obj = process.env
const MOCK_TEXT = env.MOCK_TEXT ?? 'mock codex answer'
const ECHO_CWD = env.MOCK_ECHO_CWD === '1'
const ECHO_ENV_NAMES = (env.MOCK_ECHO_ENV ?? '').split(',').filter(Boolean)
const STOP = env.MOCK_STOP ?? 'completed'
const ERROR_INFO = env.MOCK_ERROR_INFO
const HTTP_STATUS = env.MOCK_HTTP_STATUS
const PHASE = env.MOCK_PHASE ?? 'final_answer'
const APPROVAL = env.MOCK_APPROVAL ?? ''
const APPROVAL_DECISIONS = (env.MOCK_APPROVAL_DECISIONS ?? 'cancel,decline').split(',').filter(Boolean)
const READY_FILE = env.MOCK_READY_FILE
const PROMPT_HOLD = env.MOCK_PROMPT_HOLD
const NEWSESSION_READY = env.MOCK_NEWSESSION_READY
const NEWSESSION_GO = env.MOCK_NEWSESSION_GO
const ECHO_INIT = env.MOCK_ECHO_INIT
const ECHO_THREAD = env.MOCK_ECHO_THREAD
const ECHO_TURN = env.MOCK_ECHO_TURN
const ECHO_DECISION = env.MOCK_ECHO_DECISION
const FLUSH_ON_EOF = env.MOCK_FLUSH_ON_EOF

let threadId: string | undefined
let turnId: string | undefined
let interrupted = false
let stdinEnded = false

function send(frame: Obj): void {
  process.stdout.write(JSON.stringify(frame) + '\n')
}

function respond(id: any, result: Obj): void {
  send({ jsonrpc: '2.0', id, result })
}

function fail(id: any, code: number, message: string): void {
  send({ jsonrpc: '2.0', id, error: { code, message } })
}

function notify(method: string, params: Obj): void {
  send({ jsonrpc: '2.0', method, params })
}

function request(method: string, params: Obj): Promise<Obj> {
  const id = 'srv_' + Math.random().toString(36).slice(2)
  return new Promise((resolve) => {
    pending.set(id, resolve)
    send({ jsonrpc: '2.0', id, method, params })
  })
}

const pending = new Map<string, (result: Obj) => void>()

function line(text: string): void {
  let frame: Obj
  try {
    frame = JSON.parse(text)
  } catch {
    return
  }
  if (frame && typeof frame === 'object' && 'id' in frame && 'method' in frame) {
    void handleRequest(frame.id, frame.method, frame.params ?? {})
    return
  }
  if (frame && typeof frame === 'object' && 'id' in frame && 'result' in frame) {
    const resolve = pending.get(String(frame.id))
    if (resolve) {
      pending.delete(String(frame.id))
      resolve(frame.result ?? {})
    }
    return
  }
  if (frame && typeof frame === 'object' && 'method' in frame) {
    handleNotification(frame.method, frame.params ?? {})
  }
}

function assistantText(): string {
  const parts: string[] = []
  if (ECHO_CWD) parts.push(`${process.cwd()}\n${threadCwd ?? ''}`)
  for (const name of ECHO_ENV_NAMES) {
    parts.push(`${name}=${env[name] ?? `<${name} unset>`}`)
  }
  parts.push(MOCK_TEXT)
  return parts.join('\n')
}

let threadCwd: string | undefined

async function handleRequest(id: any, method: string, params: Obj): Promise<void> {
  switch (method) {
    case 'initialize': {
      if (env.MOCK_CRASH_ON_INITIALIZE) {
        process.exit(9)
      }
      if (ECHO_INIT) writeFileSync(ECHO_INIT, JSON.stringify(params) + '\n')
      respond(id, {})
      if (READY_FILE) writeFileSync(READY_FILE, 'ready')
      return
    }
    case 'thread/start': {
      if (env.MOCK_CRASH_ON_THREAD) {
        process.exit(13)
      }
      if (ECHO_THREAD) writeFileSync(ECHO_THREAD, JSON.stringify(params) + '\n')
      if (NEWSESSION_READY) writeFileSync(NEWSESSION_READY, 'ready')
      if (NEWSESSION_GO) {
        for (let i = 0; i < 600 && !existsSync(NEWSESSION_GO); i++) {
          await sleep(10)
        }
      }
      threadCwd = params.cwd
      threadId = env.MOCK_NO_THREAD_ID ? undefined : 'thread-1'
      respond(id, { thread: { id: threadId ?? '', ephemeral: params.ephemeral === true } })
      return
    }
    case 'turn/start': {
      if (env.MOCK_CRASH_ON_PROMPT) {
        process.exit(17)
      }
      if (ECHO_TURN) writeFileSync(ECHO_TURN, JSON.stringify(params) + '\n')
      turnId = 'turn-1'
      respond(id, { turn: { id: turnId } })
      notify('turn/started', { threadId, turn: { id: turnId } })
      if (PROMPT_HOLD) {
        for (let i = 0; i < 600 && !existsSync(PROMPT_HOLD); i++) {
          await sleep(10)
        }
      }
      void runTurn()
      return
    }
    case 'turn/interrupt': {
      interrupted = true
      respond(id, {})
      if (env.MOCK_IGNORE_CANCEL) return
      await sleep(60)
      emitTurnCompleted('interrupted')
      return
    }
    default:
      fail(id, -32601, 'unsupported method: ' + method)
  }
}

function handleNotification(method: string, params: Obj): void {
  if (method === 'initialized') {
    if (env.MOCK_READY_ON_INITIALIZED && READY_FILE) writeFileSync(READY_FILE, 'ready')
  }
}

function emitTurnCompleted(status: string): void {
  const turn: Obj = { id: turnId, status }
  if (status === 'failed') {
    turn.error = { message: 'mock failure' }
    if (ERROR_INFO) turn.error.codexErrorInfo = ERROR_INFO
    if (HTTP_STATUS !== undefined) {
      turn.error.codexErrorInfo = {
        httpConnectionFailed: { httpStatusCode: Number(HTTP_STATUS) },
      }
    }
  }
  notify('turn/completed', { threadId, turn })
}

async function runApproval(kind: string, order: number): Promise<void> {
  const base: Obj = {
    threadId,
    turnId,
    availableDecisions: APPROVAL_DECISIONS,
  }
  let method: string
  let params: Obj = base
  switch (kind) {
    case 'command':
      method = 'item/commandExecution/requestApproval'
      break
    case 'file':
      method = 'item/fileChange/requestApproval'
      break
    case 'permissions':
      method = 'item/permissions/requestApproval'
      break
    case 'user_input':
      method = 'item/tool/requestUserInput'
      break
    case 'elicitation':
      method = 'mcpServer/elicitation/request'
      params = { threadId, turnId: null }
      break
    default:
      return
  }
  const response = await request(method, params)
  if (ECHO_DECISION) {
    appendFileSync(ECHO_DECISION, JSON.stringify({ method, order, response }) + '\n')
  }
}

async function runTurn(): Promise<void> {
  if (APPROVAL !== '') {
    const kinds = APPROVAL.split(',')
    for (let i = 0; i < kinds.length; i++) {
      await runApproval(kinds[i], i)
    }
  }
  if (env.MOCK_DECLINED_ITEM) {
    notify('item/completed', {
      threadId,
      turnId,
      item: { type: env.MOCK_DECLINED_ITEM, status: 'declined' },
    })
  }
  const phaseValue = PHASE === 'null' ? null : PHASE
  notify('item/completed', {
    threadId,
    turnId,
    item: { type: 'agentMessage', text: assistantText(), phase: phaseValue },
  })
  if (env.MOCK_CRASH_AFTER_CHUNK) {
    process.exit(19)
  }
  if (env.MOCK_HANG || interrupted) return
  emitTurnCompleted(STOP)
}

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms))
}

process.stdin.setEncoding('utf8')
let buffer = ''
process.stdin.on('data', (chunk: string) => {
  buffer += chunk
  for (;;) {
    const newline = buffer.indexOf('\n')
    if (newline < 0) return
    const text = buffer.slice(0, newline).trim()
    buffer = buffer.slice(newline + 1)
    if (text.length > 0) line(text)
  }
})
process.stdin.on('end', () => {
  stdinEnded = true
  if (FLUSH_ON_EOF) {
    setTimeout(() => emitTurnCompleted(STOP), 20)
  }
  if (!env.MOCK_IGNORE_EOF) {
    setTimeout(() => process.exit(0), 80)
  }
})
if (env.MOCK_STDERR) {
  process.stderr.write(env.MOCK_STDERR + '\n')
}
if (env.MOCK_TRAP_SIGTERM) {
  process.on('SIGTERM', () => {
    setTimeout(() => process.exit(0), 60)
  })
}
