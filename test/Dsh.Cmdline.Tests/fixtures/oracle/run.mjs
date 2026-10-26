import { parseDshArgs } from './args.ts'
import { writeFileSync } from 'node:fs'

const S = (s) => s

const cases = []
const add = (argv, manage = false) => cases.push([argv, manage])

// 1. profile boots and shorthand
add(['--profile', 'tui'])
add(['--profile', 'tui', '--patch', 'a.yml', '--patch', 'b.yml'])
add(['--profile', 'rescue', '--from-default-profile', 'web'])
add(['web'])
add(['web', '--patch', 'web.yml'])

// 2. boundary
add(['--profile', 'tui', '--resume', 'abc'])
add(['--profile', 'web', '-h'])
add(['web', '--host', '127.0.0.1', '--port', '8080', '--no-open', '--future-web-flag'])
add(['--profile', 'headless', 'run', 'the', 'tests'])
add(['--profile', 'tui', '--patch', 'a.yml', '--resume', 'b', '--patch', 'late.yml'])
add(['--profile', 'rescue', '--resume', 'abc', '--from-default-profile', 'web'])
add(['web', '--from-default-profile', 'web'])

// 3. shorthand equivalence grid
const profiles = ['web', 'headless', 'sdk', 'sdk-minimal', 'acp', 'tui', 'custom', 'run', 'help']
const tails = [
  [], ['task', 'words'], ['--help'], ['-h'], ['web'],
  ['--patch', 'a.yml', '--patch', 'b.yml'],
  ['--from-default-profile', 'web', '--help'],
  ['--dump-config'], ['--dump-default-config'], ['--dump-config-schema'],
  ['--patch', 'a.yml', '--resume', 'id', '--patch', 'late.yml'],
  ['--', '--help'], ['--', '--', 'task'],
  ['plugin'], ['--', 'plugin'],
]
for (const p of profiles) for (const t of tails) { add([p, ...t]); add(['--profile', p, ...t]) }

// 4. plugin reservation
add(['--profile', 'plugin'])
add(['--profile', 'x', 'plugin', 'add', 'y'])
add(['headless', 'web'])
add(['--patch', 'a.yml', 'tui'])
add(['--', 'tui'])

// 5. invalid shorthand
for (const argv of [[''], ['desktop'], ['Desktop'], ['DESKTOP'],
  ['custom', '--patch='], ['custom', '--from-default-profile='],
  ['custom', '--dump-config', '--dump-default-config'],
  ['custom', '--dump-default-config', '--patch', 'a.yml'],
  ['custom', '--dump-config', 'task']]) add(argv)

// 6. version
for (const flag of ['-V', '--version']) { add(['custom', flag]); add(['custom', 'task', flag]) }

// 7. repeated profile
for (const argv of [['web', '--profile', 'tui'], ['--profile', 'web', '--profile', 'tui'],
  ['--profile=web', '--profile=web'],
  ['plugin', '--profile', 'web', '--profile', 'tui', 'add', 'x']]) add(argv)

add(['web', 'task', '--profile', 'tui'])

// 8. plugin forwarder
for (const argv of [
  ['plugin', '--profile', 'tui', 'add', 'turtle-ui'],
  ['plugin', '--profile', 'tui', 'remove', 'turtle-ui'],
  ['plugin', '--profile', 'tui', 'why', '@deepseek-ai/cordis'],
  ['plugin', '--profile', 'tui', 'add', '--save-dev', 'x'],
  ['plugin', '--profile', 'tui', 'add', '--help'],
  ['plugin', '--profile', 'tui', 'add', '-h', '--profile', 'x'],
  ['plugin', '--profile', 'tui', '--filter', 'x', '--profile', 'y', 'add', 'z'],
  ['plugin', 'add', 'x', '--profile', 'tui'],
  ['plugin', '--filter', 'x', 'add', '--profile', 'tui'],
]) add(argv)

// 9. plugin help
for (const argv of [['plugin', '--help'], ['plugin', '-h'],
  ['plugin', '--profile', 'tui', '--help'],
  ['plugin', '--profile', 'tui', '--filter', 'x', 'add', '--help']]) add(argv)

// 10. desktop plugin management
for (const p of ['desktop', 'Desktop', 'DESKTOP']) {
  add(['plugin', '--profile', p, 'add', 'example-plugin'], true)
  add(['plugin', '--profile', p, 'add', 'example-plugin'])
}

// 11. desktop reserved
for (const argv of [['desktop'], ['--profile', 'Desktop'], ['desktop', '--dump-config'],
  ['DESKTOP', '--dump-default-config'], ['desktop', '--dump-config-schema']]) add(argv, true)

// 12. dumps
for (const argv of [
  ['--profile', 'web', '--dump-config'], ['--profile', 'web', '--dump-default-config'],
  ['--profile', 'rescue', '--from-default-profile', 'web', '--dump-config'],
  ['--profile', 'tui', '--dump-config', '--patch', 'x.yml'],
  ['web', '--dump-config'], ['web', '--dump-default-config'],
]) add(argv)

// 13. schema dump
for (const argv of [
  ['--profile', 'web', '--dump-config-schema'],
  ['rescue', '--from-default-profile', 'web', '--patch', 'first.yml', '--dump-config-schema', '--patch', 'second.json'],
  ['web', '--port', '8080', '--dump-config-schema'],
]) add(argv)

// 14. competing dumps
for (const flags of [['--dump-config', '--dump-default-config'],
  ['--dump-config', '--dump-config-schema'],
  ['--dump-default-config', '--dump-config-schema'],
  ['--dump-config', '--dump-default-config', '--dump-config-schema']]) {
  add(['web', ...flags]); add(['--profile', 'web', ...[...flags].reverse()])
}

// 15. invalid schema dump inputs
for (const argv of [
  ['--dump-config-schema'], ['desktop', '--dump-config-schema'],
  ['--profile', 'Desktop', '--dump-config-schema'],
  ['web', '--dump-config-schema', 'task'], ['web', '--dump-config-schema', '--port', '8080'],
  ['web', '--dump-config-schema', '--help'],
  ['web', '--dump-config-schema', '--', '--patch', 'late.yml'],
  ['web', '--dump-config-schema', '--patch='],
  ['rescue', '--dump-config-schema', '--from-default-profile='],
]) add(argv)

// 16. the big rejection list
for (const argv of [
  [], ['--config', 'c.yml'], ['-p', 'task'], ['--profile', ''],
  ['--profile', 'x', '--from-default-profile='], ['--profile', 'x', '--from-default-profile'],
  ['--profile', 'x', '--patch='], ['--dump-config'],
  ['--profile', 'x', '--dump-config', '--dump-default-config'],
  ['--profile', 'x', '--dump-default-config', '--patch', 'p.yml'],
  ['--profile', 'x', '--dump-config', 'task'], ['--bogus'],
  ['web', '--dump-config', '--dump-default-config'],
  ['web', '--dump-default-config', '--patch', 'w.yml'], ['web', '--patch='],
  ['web', '--dump-config', '--port', '8080'], ['--profile', 'web', '--dump-config', '-h'],
  ['plugin', 'add', 'x'], ['plugin', '--profile', 'tui'], ['plugin', '--profile', ''],
  ['--profile', 'desktop'], ['--profile', 'Desktop'], ['--profile', 'DESKTOP'],
  ['--profile', 'desktop', '--dump-config'],
  ['plugin', '--profile', 'desktop', 'add', 'x'], ['plugin', '--profile', 'Desktop', 'add', 'x'],
  ['--from-default-profile', 'web', 'plugin', '--profile', 'x', 'add', 'y'],
]) add(argv)

// 17. launcher's own help/version
for (const argv of [['--help'], ['-h'], ['--version']]) add(argv)

const records = []
for (const [argv, manage] of cases) {
  const origOut = process.stdout.write.bind(process.stdout)
  const origErr = process.stderr.write.bind(process.stderr)
  const origExit = process.exit
  let stdout = ''
  let stderr = ''
  process.stdout.write = (c) => { stdout += String(c); return true }
  process.stderr.write = (c) => { stderr += String(c); return true }
  let exit
  process.exit = (code) => { exit = code; throw new Error('__oracle_exit__') }
  let invocation
  let error
  try { invocation = parseDshArgs(argv, '1.2.3', manage) }
  catch (e) { if (e.message !== '__oracle_exit__') error = String(e.message ?? e) }
  finally {
    process.stdout.write = origOut
    process.stderr.write = origErr
    process.exit = origExit
  }
  const rec = { argv, manage }
  if (error !== undefined) rec.crash = error
  else if (exit !== undefined) { rec.exit = exit; rec.stdout = stdout; rec.stderr = stderr }
  else rec.invocation = invocation
  records.push(rec)
}

writeFileSync('oracle.json', JSON.stringify(records, null, 1))
console.log('cases', records.length)
const kinds = {}
for (const r of records) {
  const k = r.crash ? 'crash' : r.exit !== undefined ? `exit${r.exit}` : r.invocation.mode
  kinds[k] = (kinds[k] ?? 0) + 1
}
console.log(JSON.stringify(kinds))
