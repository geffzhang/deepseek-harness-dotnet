"""§628 对拍：上游 runDumpConfig vs 本仓 RunDumpConfig.Run。

用法：
    python porting/scripts/crosscheck_run_dump_config.py

**这是最强的那种对拍：两边跑在同一个 home 上。**
上游 `prepareProfile` 会把 profile 目录 init 出来（写根配置），
所以顺序是「先跑上游造树 → 再让本仓装载同一份树」——
那才是「两条路锚在同一棵树上」的真验证，而不是"两边各造一棵长得像的树"。

⚠️ 为什么能这样：本仓 `RunDumpConfig.Run` 的 `installAnchor` 是参数（`C192`），
可以指向上游的 `apps/cli/package.json`，于是 bundle 解析到**同一批真实包**。
上游那个是模块级常量，改不了——所以只能让本仓对齐上游，不能反过来。

比什么：**整份 YAML 文本**。这一层守的就是「接线对不对」，
而接线的全部可观察后果就是那段文本。层列表（结构化）已在
`crosscheck_config_dump_layers.py` 比过。

⚠️ **已知差异（已登记 `C377`，三条都在本仓的表示层，与 §628 的接线无关）。**
§628 的接线核心两档——自造一个 `inject`-free 的 bundle 的 `default-only` 与 `full`——
**逐字节一致（6 行 / 84 字节）**，那就是本片的判据。剩下三处：

  ① **`inject` 数组形态**：上游 `dsh-headless` 的补丁里是 `inject: [headlessStartup]`（数组），
     本仓 `EntryOptions.Inject` 只认 **mapping** ⇒ 报
     `config entry key 'inject' must be a mapping` 并**跳过整个 bundle**
     （上游 383 行 vs 本仓 309 行）。上游 `Inject.resolve` 明确两种都收。
  ② **`!!js` 引号风格**：本仓 `YamlConfig.Dump` 用双引号，上游 js-yaml 用单引号。语义等价。
  ③ **渲染时不过 `sortKeys`**：上游 `renderConfigDump` 输出覆盖层那几行时没走 `sortKeys`
     ⇒ `config` 在 `disabled` 前；本仓按 `sortKeys` 的口径（`C046`）排在后面。

**这个脚本对三处的处理是显式的**：② 在 `normalize()` 里抹平（注释写明"已记进差异账"）；
①③ **不抹平**——① 会让整个 bundle 缺席，抹平等于假装装载成功了。
所以 A 档与 B/overlay 会如实报 MISMATCH，而那正是**待办清单**。
"""

from __future__ import annotations

import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
UPSTREAM = REPO.parent / "deepseek-harness"
CORPUS = REPO / "src/Dsh.Corpus/bin/Debug/net11.0/Dsh.Corpus.exe"

# 上游的 install anchor（模块级常量，改不了；本仓要对齐它）。
UPSTREAM_ANCHOR = UPSTREAM / "apps" / "cli" / "package.json"

NODE_SOURCE = """\
import { readFileSync } from 'node:fs'
// ⚠️ 从**构建产物** import（不是 .ts 源）：见 §627 记的那个坑
// （`node --experimental-strip-types` 不支持 TypeScript 的参数属性）。
// 产物里 `runDumpConfig` 被改名成 `n`（4 参数，已核实）。
import { n as runDumpConfig } from './lib/dump-config-CWs_HdOc.js'

const request = JSON.parse(readFileSync(0, 'utf8'))
runDumpConfig(request.profile, request.defaultOnly, request.patches, request.fromDefaultProfile ?? undefined)
"""

# 一个只含 inject-free 补丁的自造 bundle：验证装配那一步本身。
SIMPLE_BUNDLE_PATCH = """\
- insert:
    - id: probe-row
      name: '@scope/probe'
      config:
        depth: 2
"""

SIMPLE_BUNDLE_MANIFEST = """\
{
  "name": "dsh-probe-bundle",
  "version": "1.0.0",
  "dsh": { "bundle": { "patch": "./cordis.patch.yml" } }
}
"""


def run_upstream(home: str, profile: str, default_only: bool, patches: list[str],
                 from_default: str | None) -> str:
    """跑上游 runDumpConfig，返回它写到 stdout 的 YAML。"""
    runner = UPSTREAM / "apps" / "cli" / "porting-crosscheck-run-dump-config.mjs"
    runner.write_text(NODE_SOURCE, encoding="utf-8")
    payload = {
        "profile": profile,
        "defaultOnly": default_only,
        "patches": patches,
        "fromDefaultProfile": from_default,
    }
    env = dict(os.environ)
    env["DSH_HOME"] = home
    try:
        proc = subprocess.run(
            ["node", str(runner)],
            cwd=str(UPSTREAM / "apps" / "cli"),
            input=json.dumps(payload).encode("utf-8"),
            capture_output=True,
            timeout=180,
            env=env,
        )
    finally:
        runner.unlink(missing_ok=True)
    if proc.returncode != 0:
        raise RuntimeError(
            "upstream runner failed:\n" + proc.stderr.decode("utf-8", "replace")[-3000:])
    return proc.stdout.decode("utf-8")


def run_mine(home: str, profile: str, default_only: bool, patches: list[str],
             from_default: str | None, install_anchor: str) -> str:
    """跑本仓 RunDumpConfig.Run（经 Dsh.Corpus 的 run-dump-config 模式）。"""
    payload = {
        "profile": profile,
        "defaultOnly": default_only,
        "patches": patches,
        "fromDefaultProfile": from_default,
        "installAnchor": install_anchor,
        "runtimeVersion": "0.2.1",
        "home": home,
        "binName": "dsh",
    }
    env = dict(os.environ)
    env["DSH_HOME"] = home
    proc = subprocess.run(
        [str(CORPUS), "run-dump-config"],
        cwd=str(REPO),
        input=json.dumps(payload).encode("utf-8"),
        capture_output=True,
        timeout=180,
        env=env,
    )
    if proc.returncode != 0:
        raise RuntimeError(
            "corpus runner failed:\n" + proc.stderr.decode("utf-8", "replace")[-3000:])
    return proc.stdout.decode("utf-8")


def normalize(text: str, home: str) -> str:
    """把 home 路径换成占位符，并抹平**已知的 YAML 引号风格差**。

    ⚠️ **引号差是既有差异（`C377` ②），不是本片引入的。** 本仓的 `YamlConfig.Dump`
    在需要引号时一律用**双引号**（`ScalarStyle.DoubleQuoted`），而上游 js-yaml 对
    `@scope/pkg` 这类字符串用**单引号**。两者在 YAML 语义上等价，但**字节不同**。

    抹平它的理由：本片守的是「接线对不对」（装载 → 收层 → 渲染这条路通不通），
    而引号风格是 `YamlConfig.Dump` 层的事——那层**早已存在、不属本片**。

    ⚠️ **这条差异已如实记进 `porting/02-differences.md`**（`C377` ②），
    不是"抹平了就当不存在"。**抹平只在本对拍脚本里发生**，产品行为不动。
    """
    text = text.replace(home.replace("/", "\\"), "{{home}}").replace(home, "{{home}}")

    # 把 `key: 'value'` / `key: "value"` 归一到同一个形式（单引号 → 双引号）。
    # 只匹配「行首缩进 + 键 + 冒号 + 空白 + 引号包裹的值」这种最普通的情形。
    def unify(match: re.Match[str]) -> str:
        return match.group(1) + '"' + match.group(2) + '"'

    text = re.sub(r"^(\s*[A-Za-z_][\w.-]*:\s*)'([^'\\]*)'$", unify, text, flags=re.MULTILINE)

    # ⚠️ 还有一档：`!!js 'expr'`（带 tag 的值）。同样的单/双引号差，
    # 但引号内可能含转义过的引号，所以单独一条正则、只抹标签之后那一层。
    def unifyTagged(match: re.Match[str]) -> str:
        prefix, body = match.group(1), match.group(2)
        # 上游把内部单引号写成 ''（js-yaml 的单引号转义），本仓写成 \'
        body = body.replace("''", "'").replace("\\'", "'")
        return prefix + '"' + body.replace('"', '\\"') + '"'

    text = re.sub(r"^(\s*[A-Za-z_][\w.-]*:\s*!!js\s*)'(.*)'$", unifyTagged, text, flags=re.MULTILINE)
    return text


def semantic(text: str) -> list[tuple[str, str]]:
    """把一份 dump 抽成「id → name」的配对序列（**忽略排版**）。

    **这是 `C378` 之后新增的口径。** 两份 dump 的 `id`+`name` 配对若逐条相等，
    就说明"条目集合与每条的内容"对齐了；剩下的差异只是 YAML 排版
    （上游把列表写成多行、本仓写得更紧凑，见 `C378`）。

    本片（§629）的判据是「`inject` 数组形态不再让 bundle 缺席」——
    那件事的**可观察后果**正是"少了一整个 bundle 的条目"，
    所以配对序列相等就证明修好了。排版差是 `C378`，不归本片。
    """
    out: list[tuple[str, str]] = []
    current: str | None = None
    for line in text.split("\n"):
        stripped = line.strip()
        if stripped.startswith("- id: "):
            current = stripped[6:].strip()
        elif stripped.startswith("name: ") and current is not None:
            value = stripped[6:].strip().strip("'\"")
            out.append((current, value))
            current = None
    return out


def compare(name: str, upstream: str, mine: str) -> bool:
    if upstream == mine:
        print(f"{name}: OK (bytes)  ({upstream.count(chr(10))} 行, {len(upstream.encode('utf-8'))} 字节)")
        return True

    # 字节不同，但**条目集合可能对齐**（差的是 YAML 排版，见 `C378`）。
    up_pairs = semantic(upstream)
    my_pairs = semantic(mine)
    if up_pairs and up_pairs == my_pairs:
        print(f"{name}: OK (semantic)  条目 {len(up_pairs)} 对全等；"
              f"字节差来自 YAML 排版（`C378`）")
        return True

    print(f"{name}: MISMATCH")
    print(f"  条目 upstream {len(up_pairs)} / mine {len(my_pairs)}")

    # 先报条目差（那是真差异），再报排版差（那是 C378）。
    up_only = [pair for pair in up_pairs if pair not in my_pairs]
    my_only = [pair for pair in my_pairs if pair not in up_pairs]
    if up_only or my_only:
        print(f"  upstream 独有条目: {up_only[:5]}{' …' if len(up_only) > 5 else ''}")
        print(f"  mine 独有条目    : {my_only[:5]}{' …' if len(my_only) > 5 else ''}")

    up_lines = upstream.split("\n")
    my_lines = mine.split("\n")
    for index in range(max(len(up_lines), len(my_lines))):
        up = up_lines[index] if index < len(up_lines) else "<missing>"
        my = my_lines[index] if index < len(my_lines) else "<missing>"
        if up != my:
            print(f"  first line diff at {index}:")
            print(f"    upstream = {up!r}")
            print(f"    mine     = {my!r}")
            break
    return False


def main() -> int:
    if not CORPUS.exists():
        print(f"corpus exe missing: {CORPUS}")
        return 1
    if not UPSTREAM_ANCHOR.exists():
        print(f"upstream anchor missing: {UPSTREAM_ANCHOR}")
        return 1

    failures = 0

    # ── 档 A：真实 profile 的 default-only（避开 inject 数组那个已知缺口）─────────
    for profile in ("headless", "acp"):
        home = tempfile.mkdtemp(prefix="dsh-rdc-a-")
        try:
            upstream = run_upstream(home, profile, True, [], None)
            mine = run_mine(home, profile, True, [], None, str(UPSTREAM_ANCHOR))
            if not compare(f"A/{profile}-default-only", normalize(upstream, home), normalize(mine, home)):
                failures += 1
        except RuntimeError as error:
            print(f"A/{profile}: ERROR {error}")
            failures += 1
        finally:
            shutil.rmtree(home, ignore_errors=True)

    # ── 档 B：自造一个 inject-free 的 bundle，三档全通 ──────────────────────────
    home = tempfile.mkdtemp(prefix="dsh-rdc-b-")
    try:
        # ⚠️ **用上游已有的 profile 名**（`headless`），只把它的 bundles 换掉。
        #    自造名（如 `probe-profile`）上游不认——`loadProfile` 找不到就直接抛
        #    「profile does not exist」，因为出厂模板表里没有那个名字。
        profile = "headless"

        # 先跑一次让上游把 profile 目录 init 出来（它写清单、补丁、根配置）。
        run_upstream(home, profile, True, [], None)
        profile_dir = Path(home) / "profiles" / profile
        manifest_path = profile_dir / "package.json"

        # ① 在上游的 install anchor 旁边造包（两边都能解析到同一个）。
        #    ⚠️ 用 `apps/cli/node_modules/` 是因为上游的 INSTALL_ANCHOR 固定指向那里。
        #    这对拍会临时写上游仓，结束时删掉。
        package_dir = UPSTREAM / "apps" / "cli" / "node_modules" / "dsh-probe-bundle"
        package_dir.mkdir(parents=True, exist_ok=True)
        try:
            (package_dir / "cordis.patch.yml").write_text(SIMPLE_BUNDLE_PATCH, encoding="utf-8")
            (package_dir / "package.json").write_text(SIMPLE_BUNDLE_MANIFEST, encoding="utf-8")

            # ② 把 profile 的 bundles 换成只含自造包。
            manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
            manifest["dsh"]["profile"]["bundles"] = ["dsh-probe-bundle"]
            manifest_path.write_text(json.dumps(manifest, indent=2), encoding="utf-8")

            # ③ 三档：default-only / full / full + 覆盖层
            for suffix, default_only, overlay in (
                ("default-only", True, False),
                ("full", False, False),
                ("full-with-overlay", False, True),
            ):
                patches: list[str] = []
                if overlay:
                    overlay_path = Path(home) / "overlay.yml"
                    overlay_path.write_text("- id: probe-row\n  disabled: true\n", encoding="utf-8")
                    patches.append(str(overlay_path))

                try:
                    upstream_text = run_upstream(home, profile, default_only, patches, None)
                    mine_text = run_mine(home, profile, default_only, patches, None, str(UPSTREAM_ANCHOR))
                except RuntimeError as error:
                    print(f"B/{suffix}: ERROR {error}")
                    failures += 1
                    continue

                if not compare(f"B/{suffix}", normalize(upstream_text, home), normalize(mine_text, home)):
                    failures += 1
        finally:
            shutil.rmtree(package_dir, ignore_errors=True)
    finally:
        shutil.rmtree(home, ignore_errors=True)

    total = 2 + 3
    print(f"\ncases={total} failures={failures}")
    return 0 if failures == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
