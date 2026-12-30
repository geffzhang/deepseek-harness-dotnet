/**
 * Scriptable Claude Code CLI stream-json fixture (Node 22 native type stripping).
 * Speaks the real one-shot CLI stdio protocol: NDJSON user message on stdin,
 * system/init, assistant, system/permission_denied and result frames on stdout.
 * No SDK, no model, no credentials.
 */
import { appendFileSync, existsSync, writeFileSync } from 'node:fs'

type Obj = Record<string, any>

const env: Obj = process.env
const MOCK_TEXT = env.MOCK_TEXT ?? 'mock claude answer'
const RESULT_SUBTYPE = env.MOCK_RESULT_SUBTYPE ?? 'success'
const IS_ERROR = env.MOCK_IS_ERROR === '1'
const ECHO_PROMPT = env.MOCK_ECHO_PROMPT
const ECHO_ARGS = env.MOCK_ECHO_ARGS
const ECHO_CWD = env.MOCK_ECHO_CWD === '1'
const ECHO_ENV = env.MOCK_ECHO_ENV
const READY_FILE = env.MOCK_READY_FILE
function send(frame: Obj): void {
  process.stdout.write(JSON.stringify(frame) + '\n')
}

function answerText(): string {
  const parts: string[] = []
  if (ECHO_CWD) parts.push(process.cwd())
  if (ECHO_ENV) {
    for (const name of ECHO_ENV.split(',').filter(Boolean)) {
      parts.push(`${name}=${env[name] ?? `<${name} unset>`}`)
    }
  }
  parts.push(MOCK_TEXT)
  return parts.join('\n')
}

function emitResult(): void {
  if (env.MOCK_NO_RESULT) return
  const frame: Obj = {
    type: 'result',
    subtype: RESULT_SUBTYPE,
    is_error: IS_ERROR,
    duration_ms: 1,
    num_turns: 1,
  }
  if (RESULT_SUBTYPE === 'success') {
    frame.result = answerText()
  } else {
    frame.errors = ['fixture failure']
  }
  send(frame)
}

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms))
}

async function handleUserLine(text: string): Promise<void> {
  let frame: Obj
  try {
    frame = JSON.parse(text)
  } catch {
    return
  }
  if (ECHO_PROMPT) appendFileSync(ECHO_PROMPT, text + '\n')
  if (ECHO_ARGS) writeFileSync(ECHO_ARGS, JSON.stringify(process.argv.slice(2)))
  if (frame.type !== 'user') return

  if (env.MOCK_CRASH_ON_INIT) {
    process.exit(9)
  }
  if (env.MOCK_INIT_HOLD) {
    for (let i = 0; i < 600 && !existsSync(env.MOCK_INIT_HOLD); i++) {
      await sleep(10)
    }
  }
  send({ type: 'system', subtype: 'init', cwd: process.cwd(), permissionMode: 'dontAsk' })
  if (READY_FILE) writeFileSync(READY_FILE, 'ready')
  if (env.MOCK_CRASH_AFTER_INIT) {
    process.exit(11)
  }
  if (env.MOCK_PERMISSION_DENIED) {
    send({
      type: 'system',
      subtype: 'permission_denied',
      tool_name: 'Bash',
      tool_use_id: 'tool-secret',
      decision_reason_type: 'mode',
      decision_reason: 'contains SECRET_TOKEN',
      message: 'command with SECRET_TOKEN was denied',
    })
  }
  if (!env.MOCK_NO_ASSISTANT) {
    send({
      type: 'assistant',
      message: {
        id: 'msg_mock',
        type: 'message',
        role: 'assistant',
        model: 'fixture-model',
        content: [{ type: 'text', text: answerText() }],
        stop_reason: 'end_turn',
      },
    })
  }
  if (env.MOCK_CRASH_AFTER_ASSISTANT) {
    process.exit(19)
  }
  if (env.MOCK_FLUSH_ON_EOF) return
  if (env.MOCK_HANG) return
  emitResult()
  if (env.MOCK_CRASH_AFTER_RESULT) {
    process.exit(23)
  }
  if (!env.MOCK_IGNORE_EOF) {
    setTimeout(() => process.exit(0), 60)
  }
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
    if (text.length > 0) void handleUserLine(text)
  }
})
process.stdin.on('end', () => {
  if (env.MOCK_FLUSH_ON_EOF) {
    setTimeout(() => emitResult(), 20)
  }
  if (!env.MOCK_IGNORE_EOF && !env.MOCK_HANG && !env.MOCK_INIT_HOLD) {
    setTimeout(() => process.exit(0), 80)
  }
})
if (env.MOCK_STDERR) {
  process.stderr.write(env.MOCK_STDERR + '\n')
}
