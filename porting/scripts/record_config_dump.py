"""用参照实现录 config-dump 语料的驱动脚本。

策略：把 runner 临时写进上游仓的 apps/cli 目录（那里能解析 workspace 依赖），
用 tsx 跑，产出 stdout 作为 .expected.json 的来源。跑完删除临时 runner。

这是"用参照实现录语料"的合规途径：期望值由上游 renderConfigDump 产出。
"""

from __future__ import annotations

import json
import subprocess
import sys
from pathlib import Path

UPSTREAM = Path(r"E:\GitHub\deepseek-harness")
RUNNER_DIR = UPSTREAM / "apps" / "cli"
RUNNER = RUNNER_DIR / "corpus-runner.tmp.mts"

RUNNER_SOURCE = """\
import { mkdtempSync, readFileSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { loadOverlayPatches, renderConfigDump } from '../../packages/boot/app-boot/src/index.ts'

const request = JSON.parse(readFileSync(0, 'utf8'))
const dir = mkdtempSync(join(tmpdir(), 'dsh-corpus-'))
const basePath = join(dir, 'base.yml')
writeFileSync(basePath, request.base)

const layers = (request.layers ?? []).map((layer) => {
  const path = join(dir, layer.label)
  writeFileSync(path, layer.content)
  return { label: layer.label, patches: loadOverlayPatches('dsh-corpus', path) }
})

const dump = renderConfigDump('dsh-corpus', basePath, layers, () => {})
// 录制时把临时目录换成稳定占位符：否则每次录出的期望值都带不同的绝对路径，
// 语料就不可复现（上游判据也是动态拼 pathToFileURL 比对的）。
// 只替换临时目录的**绝对路径**部分，保留 file:// 前缀与后面的文件名结构：
// 期望值里应看到 `file:///.../{{corpus-dir}}/noop.mjs` 的稳定形态。
const backslash = String.fromCharCode(92)
const portable = dir.split(backslash).join('/')
process.stdout.write(dump.split(portable).join('{{corpus-dir}}'))
"""


def main() -> int:
    # ⚠️ **从 stdin 读 payload，不从 argv**（§636）。`diff_corpus.py` 是把 `payload`
    # 序列化后送进**被测程序的 stdin**（`corpus/README.md` 的输入约定），
    # 驱动脚本因此也得吃 stdin —— 否则接不上 `verify`（旧版读 `sys.argv[1]`，
    # 一次 `verify` 里它必然 `IndexError`，那两条 config 语料因此从来没过过 verify）。
    payload = json.loads(sys.stdin.buffer.read().decode("utf-8"))
    RUNNER.write_text(RUNNER_SOURCE, encoding="utf-8")
    try:
        proc = subprocess.run(
            [str(UPSTREAM / "node_modules" / ".bin" / "tsx.CMD"), str(RUNNER)],
            cwd=str(UPSTREAM),
            input=json.dumps(payload).encode("utf-8"),
            capture_output=True,
            timeout=120,
        )
        if proc.returncode != 0:
            print("FAIL", proc.returncode, file=sys.stderr)
            print(proc.stderr.decode("utf-8", "replace")[:2000], file=sys.stderr)
            return 1
        sys.stdout.buffer.write(proc.stdout)
        return 0
    finally:
        RUNNER.unlink(missing_ok=True)


if __name__ == "__main__":
    sys.exit(main())
