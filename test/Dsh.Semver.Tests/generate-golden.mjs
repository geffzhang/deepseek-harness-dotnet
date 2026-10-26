// 生成 `golden/semver-7.8.5.json`：本仓 `Dsh.Semver` 的对照物。
//
// 期望值**不手写**——全部由真正的 `semver` 算出来，版本钉死在上游 `app-boot/package.json`
// 声明的 `^7.8.5` 解析到的那一个（7.8.5）。重放方式：
//
//   mkdir -p /tmp/semver-golden && cd /tmp/semver-golden
//   npm i semver@7.8.5
//   node <repo>/test/Dsh.Semver.Tests/generate-golden.mjs <repo>/test/Dsh.Semver.Tests/golden/semver-7.8.5.json
//
// 为什么要脚本而不是手抄：`exact` 那一列复刻的是 `profile-compatibility.ts` 的
// `isExactPluginVersion`（`parse` 非空 **且** 原串等于规范写法），它的边界（`v1.2.3` 解析成功
// 但不算精确、`" 1.2.3"` 同理）靠人眼对不出来。

import { createRequire } from 'node:module'
import { writeFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

const require = createRequire(import.meta.url)
const semver = require('semver')

const out = process.argv[2] ?? join(dirname(fileURLToPath(import.meta.url)), 'golden', 'semver-7.8.5.json')

/** 与 `profile-compatibility.ts` 的 `isExactPluginVersion` 逐字等价。 */
function isExact(value) {
  const parsed = semver.parse(value)
  return parsed !== null
    && value === `${parsed.version}${parsed.build.length === 0 ? '' : `+${parsed.build.join('.')}`}`
}

const versions = [
  '0.0.0', '1.2.3', '0.1.7-alpha.1', '0.2.1-rc.2', '1.2.3+build.7', '1.2.3-alpha+build',
  '1.0.0-0', '10.20.30', '9007199254740991.0.0', '9007199254740992.0.0', '1.0.0-x.7.z.92', '1.0.0-alpha', '1.0.0-alpha.1', '1.0.0-alpha.beta',
  '1.0.0-beta', '1.0.0-beta.2', '1.0.0-beta.11', '1.0.0-rc.1', '1.2.3-0a', '1.2.3--',
  'v1.2.3', ' 1.2.3 ', '1.2.3 ', '=1.2.3', 'V1.2.3',
  '', ' ', '1', '1.2', '1.2.3.4', '01.2.3', '1.02.3', '1.2.03', '-1.2.3', '1.2.3-', '1.2.3-alpha..1',
  '1.2.3-01', '1.2.3-+build', '*', '^1.2.3', 'not-semver', '1.2.3-alpha_1',
]

const comparisonChain = [
  '1.0.0-alpha', '1.0.0-alpha.1', '1.0.0-alpha.beta', '1.0.0-beta', '1.0.0-beta.2',
  '1.0.0-beta.11', '1.0.0-rc.1', '1.0.0', '2.0.0', '2.1.0', '2.1.1',
]

const comparisons = []
for (let i = 0; i < comparisonChain.length; i += 1) {
  for (let j = 0; j < comparisonChain.length; j += 1) {
    // 只留对角线两侧各一次，够判传递性且不会把表撑得没人看。
    const left = comparisonChain[i]
    const right = comparisonChain[j]
    const cmp = semver.compare(left, right)
    comparisons.push({ left, right, sign: cmp === 0 ? 0 : cmp < 0 ? -1 : 1 })
  }
}
comparisons.push({ left: '1.2.3+build.7', right: '1.2.3', sign: 0 })
comparisons.push({ left: '1.2.3+build.7', right: '1.2.3+build.9', sign: 0 })
comparisons.push({ left: '1.2.3-alpha', right: '1.2.3-alpha.0', sign: -1 })

const rangeVersions = [
  '0.1.7-alpha.1', '0.1.7-alpha.0', '0.1.7', '0.2.1-rc.2', '0.2.0-0',
  '1.0.0', '1.2.3', '1.2.0-alpha', '1.3.0-alpha', '2.0.0-alpha', '2.0.0', '2.3.4',
  '0.0.0', '0.0.0-0', '0.0.0-alpha', '1.2.4', '1.2.3-alpha',
]

const ranges = [
  // dsh 用例里出现的那些（`plugin-compatibility.spec.ts`）
  '*', '^0.1.0', '~0.1.0', '>=0.1.0 <0.2.0', '0.1.x', '0.1.0 - 0.1.9', '^0.2.0 || ^0.1.0',
  '0.1.7-alpha.1', '^0.2.0', '>=0.1.7', '>=0.1.7-alpha.0', '>=99', '^99', '^99.0.0',
  '<0.1.0', '0.1.7', '>=0.2.0',
  // 非法或「看着像范围」的串：`satisfies` 吞掉返回 false
  'broken', '', ' ', 'workspace:>=0.2.0', 'file:../dsh', 'npm:dsh@*',
  // 脱糖边界
  '1', '1.2', '1.x', '1.2.x', 'X', 'x', '1.2.*',
  '~1.2.3', '~1.2', '~1', '~0.0.3',
  '^0.0.3', '^0.0.x', '^0.x', '^1.x', '^0', '^1',
  '<=1.2', '>1.2', '>=1.2', '<1.2', '=1.2', '=1.2.3', '>1', '<1', '>=1',
  '1.2.3 - 2.3.4', '1.2 - 2.3', '1 - 2', '>=1.2.3 <=2.3.4',
  'v1.2.3', '>= 1.2.3', '~> 1.2.3', '^ 0.1.0', '>=0.1.0 0.2.0', '>=0.1.0   <0.2.0',
  '1.2.3 || >=2.0.0 <2.1.0',
  // 零与空备选：`^0.0.0` 的上界是 <0.0.1-0，`||` 两侧可以是空串
  '^0.0.0', '>=0.0.0', '0.0.0', '<0.0.0', '>0', '>=0', '<=0', '0.x', '0.0.x', '~0', '^0.0',
  '>=1.2.3 <1.2.4', '1.2.3 - 1.2.3', '||1.2.3', '1.2.3 ||', '1.x.3', '>*', '<*', '>=*', '<=*',
]

const satisfied = []
for (const range of ranges) {
  for (const version of rangeVersions) {
    for (const includePrerelease of [true, false]) {
      let value
      try {
        value = semver.satisfies(version, range, { includePrerelease })
      } catch {
        value = 'threw'
      }
      satisfied.push({ version, range, includePrerelease, satisfies: value })
    }
  }
}

const payload = {
  generatedBy: `semver@${require('semver/package.json').version}`,
  versions: versions.map(input => {
    const parsed = semver.parse(input)
    return {
      input,
      valid: semver.valid(input) !== null,
      version: parsed === null ? null : parsed.version,
      build: parsed === null ? [] : parsed.build,
      exact: isExact(input),
    }
  }),
  comparisons,
  ranges: satisfied,
  // 本仓**有意不同**的那一处：超出 Int64 的数字段。上游用 double，`valid` 给得出字符串。
  observations: {
    maxSafeIntegerAccepted: semver.valid('9007199254740991.0.0') !== null,
    maxSafeIntegerPlusOneAccepted: semver.valid('9007199254740992.0.0') !== null,
    beyondInt64Accepted: semver.valid('9223372036854775808.0.0') !== null,
    emptyRangeSatisfies: semver.satisfies('1.2.3', '', { includePrerelease: true }),
  },
}

writeFileSync(out, `${JSON.stringify(payload, null, 2)}\n`, 'utf8')
console.log(`wrote ${out}`)
console.log(`rows: versions=${payload.versions.length} comparisons=${comparisons.length} ranges=${satisfied.length}`)
console.log(`observations: ${JSON.stringify(payload.observations)}`)
