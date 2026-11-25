r"""`config-dump-profile` 语料的**本仓侧** verify 程序（§644）。

⚠️ **为什么需要这个脚本**：README 的验收命令此前把 config 系三条的 RHS 指到
`record_config_dump*.py`——那些脚本驱动的是**上游参照实现**。verify 的语义是
「被测程序产出 vs 参照实现录出的期望」，被测程序与期望的生成方必须是**两个不同实现**；
RHS 指回生成方就是「上游对上游」，恒真 ⇒ 那三条的 verify 是空转
（真正的跨实现比对一直在测试工程里：`RunDumpConfigCorpusTests` 每次跑批都跑）。

**本脚本 = 被测程序**：吃 payload（stdin，与 `.input.json` 的 `payload` 同形），
按同一输入**重建 profile 布局**，调 `Dsh.Corpus run-dump-config`（完整链路：
装载 → 收层 → 渲染），把输出归一化成录制时的形态（绝对路径 → `{{home}}`、
分隔符折正斜杠）后写到 stdout。

布局与上游 runner（`record_config_dump_profile.py` 的 `RUNNER_SOURCE`）同形：
`<home>/profiles/<name>/{package.json(bundles:[]), pnpm-workspace.yaml, cordis.patch.yml}`，
外加 `<home>/install/package.json`（空锚点，bundles 为空 ⇒ 不会被真解析）。
"""

from __future__ import annotations

import json
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
CORPUS_EXE = REPO / "src" / "Dsh.Corpus" / "bin" / "Debug" / "net11.0" / "Dsh.Corpus.exe"


def build_layout(home: Path, payload: dict) -> None:
    profile_dir = home / "profiles" / payload["profile"]
    profile_dir.mkdir(parents=True, exist_ok=True)

    # 与上游 runner 同形：bundles 为空 ⇒ 语料不依赖任何 node_modules。
    (profile_dir / "package.json").write_text(
        json.dumps(
            {
                "name": f"dsh-profile-{payload['profile']}",
                "private": True,
                "dependencies": {},
                "dsh": {"profile": {"bundles": []}},
            },
            indent=2,
        ),
        encoding="utf-8",
    )
    (profile_dir / "pnpm-workspace.yaml").write_text(
        "packages: []\nnodeLinker: hoisted\n", encoding="utf-8"
    )
    (profile_dir / "cordis.patch.yml").write_text(payload["patch"], encoding="utf-8")

    install_dir = home / "install"
    install_dir.mkdir(parents=True, exist_ok=True)
    (install_dir / "package.json").write_text("{}\n", encoding="utf-8")


def normalize(text: str, home: Path) -> str:
    # ⚠️ 归一化必须同时处理两种分隔符（判据 RunDumpConfigCorpusTests 同款）：
    #    label 是 profile 补丁文件的绝对路径；expected 里是 `{{home}}` 与正斜杠。
    #    `{{home}}` 之后到行尾的分隔符也要折成正斜杠 —— 上游 runner 的正则同款。
    backslash = chr(92)
    forward = home.as_posix()
    normalized = text.replace(str(home), "{{home}}").replace(forward, "{{home}}")
    return re.sub(
        r"\{\{home\}\}([^\n]*)",
        lambda match: "{{home}}" + match.group(1).replace(backslash, "/"),
        normalized,
    )


def main() -> int:
    payload = json.loads(sys.stdin.buffer.read().decode("utf-8"))
    home = Path(tempfile.mkdtemp(prefix="dsh-corpus-verify-"))
    try:
        build_layout(home, payload)

        request = {
            "profile": payload["profile"],
            "defaultOnly": payload["defaultOnly"],
            "patches": [],
            "fromDefaultProfile": None,
            "installAnchor": str(home / "install" / "package.json"),
            "runtimeVersion": payload.get("runtimeVersion", "0.2.1"),
            "home": str(home),
            "binName": "dsh",
        }

        proc = subprocess.run(
            [str(CORPUS_EXE), "run-dump-config"],
            input=json.dumps(request).encode("utf-8"),
            capture_output=True,
            timeout=120,
        )
        if proc.returncode != 0:
            print("FAIL", proc.returncode, file=sys.stderr)
            print(proc.stderr.decode("utf-8", "replace")[:3000], file=sys.stderr)
            return 1

        dump = proc.stdout.decode("utf-8")
        sys.stdout.buffer.write(normalize(dump, home).encode("utf-8"))
        return 0
    finally:
        shutil.rmtree(home, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())
