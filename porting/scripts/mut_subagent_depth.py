"""§447 定向变异：委派深度账（subagent/src/depth.ts ＋ child-agent.ts 的 resolveChildDepth）。

只改 src/Dsh.AgentLoop/SubagentDepth.cs，只跑 Dsh.AgentLoop.Tests.exe。
M1 打运行时深度的负值门、M2 打「头部是单调地板」（max → 运行时优先）、
M3 打子深度溢出门、M4 打 maxDepth 上限的严格大于、M5 打上限校验的负值门、
M6 打 maxDepth 错误消息的两个分量。

⚠️ 本片脚本跑 Dsh.AgentLoop.Tests 工程，与其它动 Dsh.AgentLoop 的脚本共用工程
⇒ build 会互相踩，必须串行。
⚠️ 本片不做进变异表的分支：subagent 整包其余 18 个源文件（服务本体、生命周期、
投影、跨进程）。

用法：python porting/scripts/mut_subagent_depth.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "depth": REPO / "src/Dsh.AgentLoop/SubagentDepth.cs",
}
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T209": "SubagentDepthTests.RejectsAnInvalidRuntimeDepth",
    "T210": "SubagentDepthTests.RejectsAChildDepthBeyondTheExactIntegerRange",
    "T211": "SubagentDepthTests.KeepsThePersistedHeaderAsAMonotoneFloor",
    "T212": "SubagentDepthTests.EnforcesTheOptionalMaxDepthCap",
    "T213": "SubagentDepthTests.ValidatesTheConfiguredMaxDepth",
}
BY_FULL = {"Dsh.AgentLoop.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.AgentLoop\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

# ── 运行时深度的负值门 ──────────────────────────────────────────────────────
RUNTIME_NEGATIVE = (
    "        if (runtime is { } value && value < 0)\n"
    "        {\n"
    "            throw new SubagentDepthException(\n"
    "                \"agent subagentDepth must be a non-negative safe integer\",\n"
    "                SubagentDepthFailureKind.InvalidRuntimeDepth);\n"
    "        }\n"
)
# ⚠️ 不用 if (false)：那会让后面读到 runtime 的分支变成不可达代码（CS0162）。
# 改成「只有 -1 才算非法」，-100 那档就漏了。
RUNTIME_NEGATIVE_OFF = (
    "        if (runtime is { } value && value == -1)\n"
    "        {\n"
    "            throw new SubagentDepthException(\n"
    "                \"agent subagentDepth must be a non-negative safe integer\",\n"
    "                SubagentDepthFailureKind.InvalidRuntimeDepth);\n"
    "        }\n"
)

# ── 头部是单调地板（max → 运行时优先）──────────────────────────────────────
MONOTONE = "        return (int)Math.Max(header, runtime ?? 0);\n"
# 运行时优先 ⇒ 「头部 3、运行时 1」会被算成 1（恢复的子代理当自己是顶层）。
MONOTONE_OFF = "        return (int)(runtime ?? header);\n"

# ── 子深度溢出门 ────────────────────────────────────────────────────────────
OVERFLOW = (
    "        if (childDepth > int.MaxValue)\n"
    "        {\n"
    "            throw new SubagentDepthException(\n"
    "                \"subagent child depth exceeds the safe-integer range\",\n"
    "                SubagentDepthFailureKind.ExceedsSafeRange);\n"
    "        }\n"
)
# 门失效：溢出被静默截断成 int（回绕）。
OVERFLOW_OFF = (
    "        if (childDepth > long.MaxValue)\n"
    "        {\n"
    "            throw new SubagentDepthException(\n"
    "                \"subagent child depth exceeds the safe-integer range\",\n"
    "                SubagentDepthFailureKind.ExceedsSafeRange);\n"
    "        }\n"
)

# ── maxDepth 上限的严格大于 ─────────────────────────────────────────────────
MAX_CAP = "        if (maxDepth is { } cap && childDepth > cap)\n"
# 放开一格 ⇒ 恰好等于上限也被拒（正对照那条会红）。
MAX_CAP_OFF = "        if (maxDepth is { } cap && childDepth >= cap)\n"

# ── 上限校验的负值门 ────────────────────────────────────────────────────────
ASSERT_NEGATIVE = (
    "        if (maxDepth is { } value && value < 0)\n"
    "        {\n"
    "            throw new SubagentDepthException(\n"
    "                \"subagent maxDepth must be a non-negative safe integer\",\n"
    "                SubagentDepthFailureKind.InvalidRuntimeDepth);\n"
    "        }\n"
)
# 只拒 < -1 ⇒ `-1` 本身漏过（按实测 **RED**：T213 正是拿 -1 做拒绝档；
# 首轮注释曾预判「本片判据只给 -1 故 GREEN」，实测证伪 —— 记在这里）。
ASSERT_NEGATIVE_OFF = (
    "        if (maxDepth is { } value && value < -1)\n"
    "        {\n"
    "            throw new SubagentDepthException(\n"
    "                \"subagent maxDepth must be a non-negative safe integer\",\n"
    "                SubagentDepthFailureKind.InvalidRuntimeDepth);\n"
    "        }\n"
)

# ── maxDepth 错误消息的两个分量 ─────────────────────────────────────────────
CAP_MESSAGE = (
    "            throw new SubagentDepthException(\n"
    "                $\"subagent depth {childDepth} exceeds maxDepth {cap}\",\n"
)
# 消息里少一个分量 ⇒ 判据逐字钉的那句变。
CAP_MESSAGE_OFF = (
    "            throw new SubagentDepthException(\n"
    "                $\"subagent depth {childDepth} exceeds maxDepth\",\n"
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # 负值门只拒 -1：T209 的 -100 档漏过。
    ("M1", "depth", RUNTIME_NEGATIVE, RUNTIME_NEGATIVE_OFF, {"T209"}),
    # 运行时优先：T211 的「头部 3、运行时 1 ⇒ 3」变。
    ("M2", "depth", MONOTONE, MONOTONE_OFF, {"T211"}),
    # 溢出门失效：T210 的 int.MaxValue 父深度被回绕。
    ("M3", "depth", OVERFLOW, OVERFLOW_OFF, {"T210"}),
    # 上限放开一格：T212 的「恰好等于上限 ⇒ 放行」红。
    ("M4", "depth", MAX_CAP, MAX_CAP_OFF, {"T212"}),
    # 上限校验只拒 < -1：本片判据给的是 -1 ⇒ 会 GREEN（预期内，按实测记账）。
    ("M5", "depth", ASSERT_NEGATIVE, ASSERT_NEGATIVE_OFF, {"T213"}),
    # 消息少一个分量：T212 的逐字断言红。
    ("M6", "depth", CAP_MESSAGE, CAP_MESSAGE_OFF, {"T212"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=180,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {
        BY_FULL.get(full, full)
        for full in FAIL_RE.findall(output)
        if full not in UNSTABLE
    }


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    path.write_bytes(raw.encode("utf-8"))


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
        count = originals[key].count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2
    if "--check" in sys.argv:
        print("ANCHOR CHECK OK")
        return 0

    only = ""
    if "--only" in sys.argv:
        only = sys.argv[sys.argv.index("--only") + 1]
    mutations = [row for row in MUTATIONS if not only or row[0] == only]

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, key, anchor, replacement, expected in mutations:
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut447_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut447_{label}_timeout1.log").write_text(
                        output + "\n=== SECOND RUN ===\n" + output_2, encoding="utf-8")
                    run_code, output = run_all()
                    run_code_2, output_2 = run_all()
                actual = reds(output) & reds(output_2)
                verdict = (
                    "TIMEOUT" if run_code == -1 or run_code_2 == -1
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    _, restore_output_2 = run_all() if restore_code == 0 else (1, "")
    restore_reds = reds(restore_output) & reds(restore_output_2)
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not restore_reds
        and "Total: 552" in restore_output
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_discriminating &= ok
        if ok:
            red += 1
        elif verdict == "GREEN":
            green += 1
        else:
            other += 1
        print(
            f"{label}: {verdict} expected={sorted(expected)} actual={sorted(actual)} "
            f"missed={missed} extra={extra} {'OK' if ok else 'NOT-DISCRIMINATING'}"
        )
    print(
        f"RED={red} GREEN={green} OTHER={other} "
        f"{'ALL DISCRIMINATING' if all_discriminating else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_discriminating and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
