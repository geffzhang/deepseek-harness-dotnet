import { parseDshArgs } from './args.ts'
import { readFileSync, writeFileSync } from 'node:fs'

const extra = [
  ['--profile=web'],
  ['--profile'],
  ['--profile', 'tui', '--'],
  ['--profile', 'tui', '--', '--resume', 'x'],
  ['--profile', 'tui', '--patch'],
  ['--patch=a.yml', 'tui'],
  ['--profile', 'tui', '--dump-config', '--'],
  ['--profile', 'tui', '--from-default-profile', 'web', '--from-default-profile', 'x'],
  ['--profile', 'tui', '--dump-config', '--dump-config'],
  ['plugin'],
  ['plugin', '--profile'],
  ['plugin', '--profile=tui', 'add', 'x'],
  ['--profile', 'tui', '-V', '--resume'],
  ['web', '-V'],
  ['-h', 'web'],
  ['--profile', 'tui', '--version', 'x'],
  ['--profile', 'tui', '--help'],
  ['--profile', 'tui', '--', '-h'],
  ['--profile', 'tui', '--patch', 'a.yml', '--patch'],
  ['--dump-config', 'web'],
  ['--profile', 'tui', '--from-default-profile=web'],
  ['', 'web'],
  ['--profile', 'tui', '--patch', ''],
  ['--profile', 'x', '--dump-config', '--'],
  ['plugin', '--profile', 'tui', 'add'],
  ['plugin', '--profile', 'tui', '--', 'add'],
  ['plugin', '-V'],
  ['plugin', '--version'],
  ['--profile', 'tui', '-V'],
  ['-V'],
  ['--', '--help'],
]

const run = (argv, manage) => {
  const origOut = process.stdout.write.bind(process.stdout)
  const origErr = process.stderr.write.bind(process.stderr)
  const origExit = process.exit
  let stdout = '', stderr = '', exit, invocation, error
  process.stdout.write = (c) => { stdout += String(c); return true }
  process.stderr.write = (c) => { stderr += String(c); return true }
  process.exit = (code) => { exit = code; throw new Error('__oracle_exit__') }
  try { invocation = parseDshArgs(argv, '1.2.3', manage) }
  catch (e) { if (e.message !== '__oracle_exit__') error = String(e.message ?? e) }
  finally { process.stdout.write = origOut; process.stderr.write = origErr; process.exit = origExit }
  const rec = { argv, manage: !!manage }
  if (error !== undefined) rec.crash = error
  else if (exit !== undefined) { rec.exit = exit; rec.stdout = stdout; rec.stderr = stderr }
  else rec.invocation = invocation
  return rec
}

const records = JSON.parse(readFileSync('oracle.json', 'utf8'))
const seen = new Set(records.map(r => JSON.stringify([r.argv, r.manage])))
for (const argv of extra) {
  const key = JSON.stringify([argv, false])
  if (seen.has(key)) continue
  records.push(run(argv, false))
}

// Appended last so every earlier row keeps its position and bytes: these probe the
// JSON.stringify half of the "config dumps take no app arguments" message.
for (const arg of ['a"b', 'a\\b', 'a\tb', 'a\nb', 'a\rb', 'a\bb', 'a\fb',
  'a\u0001b', 'a\u001fb', 'a\u2028b', '\u2029', '—', "it's"]) {
  const argv = ['--profile', 'x', '--dump-config', arg]
  const key = JSON.stringify([argv, false])
  if (seen.has(key)) continue
  seen.add(key)
  records.push(run(argv, false))
}
{
  const argv = ['--profile', 'x', '--dump-config', 'a"b', 'c\\d', '', 'e f']
  const key = JSON.stringify([argv, false])
  if (!seen.has(key)) { seen.add(key); records.push(run(argv, false)) }
}

// Negative numbers are NOT unknown options on a command without subcommands, so they
// land in the operand bucket and a following -h is forwarded rather than printed.
for (const argv of [
  ['plugin', '--profile', 'tui', '-5', '-h'],
  ['plugin', '--profile', 'tui', '-1.5e3', '--help'],
  ['plugin', '--profile', 'tui', '-.5', '-h'],
  ['plugin', '--profile', 'tui', '-5.', '-h'],
  ['plugin', '--profile', 'tui', '-x', '-h'],
  ['plugin', '--profile', 'tui', '--', '-h'],
  ['plugin', '--profile', 'tui', '-1e', '-h'],
]) {
  const key = JSON.stringify([argv, false])
  if (seen.has(key)) continue
  seen.add(key)
  records.push(run(argv, false))
}

// Grouped short flags: commander iterates the characters of `-abc` and fires each.
for (const argv of [
  ['-hx'],
  ['-Vx'],
  ['plugin', '-hx'],
  ['plugin', '--profile', 'tui', '-hx'],
  ['plugin', '--profile', 'tui', '-Vx'],
  ['plugin', '-v'],
]) {
  const key = JSON.stringify([argv, false])
  if (seen.has(key)) continue
  seen.add(key)
  records.push(run(argv, false))
}
writeFileSync('oracle.json', JSON.stringify(records, null, 1))
console.log('cases', records.length)
