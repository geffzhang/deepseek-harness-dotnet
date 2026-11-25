"""用参照实现录 `config-dump-profile` 语料（§635）。

**这条语料守的是「完整 dump 链路」**：装载 profile → 收集带 label 的层 → 渲染，
而不是 §541 那两条只走 `renderConfigDump` 纯函数的部分。

⚠️ **为什么不能直接用真实 `headless` profile**：
它会解析 `@deepseek-ai/dsh-base`（529 行补丁）与 `@deepseek-ai/dsh-headless`（43 行），
依赖上游 `apps/cli/node_modules` 里那批包——语料不能依赖外部路径。

**做法：空 bundles + profile 用户层 insert。**
`package.json` 的 `dsh.profile.bundles` 设成 `[]` ⇒ 不需要解析任何 bundle 包；
要守的东西全部写进 profile 自己的 `cordis.patch.yml`。语料因此**完全自包含**。

守的东西逐条（都是 §629–§634 刚对齐的）：
  ① `inject: [- beta]` 数组形态（`C377` ①）
  ② `!!js` 表达式的引号选择：裸写 / 单引号（`C377` ②）
  ③ 嵌套序列缩进 2（`C378` ①）
  ④ 长表达式的折叠与断行（`C378` ③）
  ⑤ `config` 与 `disabled` 的键序（`C377` ③）
  ⑥ 组标量里制表符的两字符转义（`C378` ④，见下面 tab 那一行）
"""

from __future__ import annotations

import json
import subprocess
import sys
from pathlib import Path

UPSTREAM = Path(r"E:\GitHub\deepseek-harness")
RUNNER_DIR = UPSTREAM / "apps" / "cli"
RUNNER = RUNNER_DIR / "corpus-runner.tmp.mjs"

RUNNER_SOURCE = """\
import { mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { n as runDumpConfig } from './lib/dump-config-CWs_HdOc.js'

const request = JSON.parse(readFileSync(0, 'utf8'))
const dir = mkdtempSync(join(tmpdir(), 'dsh-corpus-profile-'))
process.env.DSH_HOME = dir

const profileDir = join(dir, 'profiles', request.profile)
mkdirSync(profileDir, { recursive: true })

// bundles 为空 —— 语料不该依赖任何 node_modules。
writeFileSync(join(profileDir, 'package.json'), JSON.stringify({
  name: `dsh-profile-${request.profile}`,
  private: true,
  dependencies: {},
  dsh: { profile: { bundles: [] } },
}, null, 2))
writeFileSync(join(profileDir, 'pnpm-workspace.yaml'), 'packages: []\\nnodeLinker: hoisted\\n')
writeFileSync(join(profileDir, 'cordis.patch.yml'), request.patch)

// 捕获 stdout：runDumpConfig 内部用 process.stdout.write。
const chunks = []
const original = process.stdout.write.bind(process.stdout)
process.stdout.write = chunk => { chunks.push(chunk); return true }
try {
  runDumpConfig(request.profile, request.defaultOnly, request.patches ?? [], undefined)
} finally {
  process.stdout.write = original
}

const dump = Buffer.concat(chunks.map(c => Buffer.isBuffer(c) ? c : Buffer.from(c))).toString('utf8')
// ⚠️ **归一化必须同时处理两种分隔符，而且要处理整段路径。**
// label 是 profile 补丁文件的**绝对路径**：Windows 上反斜杠、Linux 上正斜杠。
// 直接录进语料会让 `.expected.json` 带平台相关字节，换个机器就红 ——
// 而现有两条 config 语料刻意只用 `base.yml` 这种无目录的 label，正是为了避开它。
//
// 做法：把整个 home 目录的两种形态都换成 `{{home}}`，再把**紧随其后的那段**
// `profiles/<name>/cordis.patch.yml` 里的分隔符统一成正斜杠。
// 值里的反斜杠在 YAML 里已被转义成两个字符（`\\\\`），不会被这条误伤。
const bs = String.fromCharCode(92)
const forward = dir.split(bs).join('/')
let normalized = dump.split(forward).join('{{home}}').split(dir).join('{{home}}')
// `{{home}}` 之后那一段永远是 `<sep>profiles<sep><name><sep>cordis.patch.yml`。
normalized = normalized.replace(
  /\\{\\{home\\}\\}([^\\n]*)/g,
  (_match, rest) => '{{home}}' + rest.split(bs).join('/'),
)
original(normalized)
rmSync(dir, { recursive: true, force: true })
"""


def main() -> int:
    # ⚠️ **从 stdin 读 payload，不从 argv。** `diff_corpus.py` 是把 `payload` 序列化后
    # 送进被测程序的 stdin（`corpus/README.md` 的输入约定），参照实现的驱动脚本
    # 因此也得吃 stdin，否则挂不上那套流程。
    payload = json.loads(sys.stdin.buffer.read().decode("utf-8"))
    RUNNER.write_text(RUNNER_SOURCE, encoding="utf-8")
    try:
        proc = subprocess.run(
            ["node", str(RUNNER)],
            cwd=str(RUNNER_DIR),
            input=json.dumps(payload).encode("utf-8"),
            capture_output=True,
            timeout=180,
        )
        if proc.returncode != 0:
            print("FAIL", proc.returncode, file=sys.stderr)
            print(proc.stderr.decode("utf-8", "replace")[:3000], file=sys.stderr)
            return 1
        sys.stdout.buffer.write(proc.stdout)
        return 0
    finally:
        RUNNER.unlink(missing_ok=True)


if __name__ == "__main__":
    sys.exit(main())
