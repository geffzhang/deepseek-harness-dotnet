"""§445 定向变异：固定密度启发式 token 定价（token-meter/src/estimate.ts）。

只改 src/Dsh.Ai/TokenEstimate.cs，只跑 Dsh.Ai.Tests.exe。
M1 打 CHARS_PER_TOKEN 密度、M2 打 BLOCK_OVERHEAD、M3 打 ROLE_OVERHEAD、
M4 打 text/reasoning 分支合并、M5 打 tool-call 双段相加、M6 打 system 空内容归 0、
M7 打 estimateMessage 的 system 路由、M8 打工具 schema 空列表归 0、
M9 打 ceil 的舍入方向。

⚠️ 本片脚本跑 Dsh.Ai.Tests 工程（不是 ACP 一族），但仍与其它动 Dsh.Ai 的脚本
共用工程 ⇒ build 会互相踩，必须串行。
⚠️ 本片不做进变异表的分支：token-meter 整包其余 7 个文件（服务本体与投影）。

用法：python porting/scripts/mut_token_estimate.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "estimate": REPO / "src/Dsh.Ai/TokenEstimate.cs",
}
PROJECT = REPO / "test/Dsh.Ai.Tests/Dsh.Ai.Tests.csproj"
EXE = REPO / "test/Dsh.Ai.Tests/bin/Debug/net11.0/Dsh.Ai.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T200": "TokenEstimateTests.PricesEveryContentBlockShapeUnderTheFixedHeuristic",
    "T201": "TokenEstimateTests.PricesUnrecognizedStructuresByTheirStructuralJson",
    "T202": "TokenEstimateTests.PricesTheSystemNodeWithoutBlockOverheadAndAnEmptyPromptToZero",
    "T203": "TokenEstimateTests.PricesTheEnvelopeToolSchemasAndAbsentToolsToZero",
}
BY_FULL = {"Dsh.Ai.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Ai\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

# ── 密度常数 ────────────────────────────────────────────────────────────────
CHARS_PER_TOKEN = (
    "    public const int CharsPerToken = 4;\n"
)
# 每 token 变成 3 个字符 ⇒ 所有文本分支的价都变。
CHARS_PER_TOKEN_OFF = (
    "    public const int CharsPerToken = 3;\n"
)

# ── 块结构开销 ──────────────────────────────────────────────────────────────
BLOCK_OVERHEAD = (
    "    public const int BlockOverhead = 4;\n"
)
BLOCK_OVERHEAD_OFF = (
    "    public const int BlockOverhead = 5;\n"
)

# ── 角色框架开销 ────────────────────────────────────────────────────────────
ROLE_OVERHEAD = (
    "    public const int RoleOverhead = 4;\n"
)
ROLE_OVERHEAD_OFF = (
    "    public const int RoleOverhead = 5;\n"
)

# ── text 与 reasoning 分支合并（丢掉 reasoning 那一段）──────────────────────
REASONING_BRANCH = (
    "                case ReasoningBlock reasoning:\n"
    "                    tokens += CeilDivide(reasoning.Text.Length, CharsPerToken) + BlockOverhead;\n"
    "                    break;\n"
)
# reasoning 掉到 default（结构 JSON 价）⇒ T200 的 6 变。
REASONING_BRANCH_OFF = (
    "                case ReasoningBlock reasoning:\n"
    "                    tokens += CeilDivide(reasoning.Text.Length, CharsPerToken);\n"
    "                    break;\n"
)

# ── tool-call 双段相加（丢掉名字那一段）────────────────────────────────────
TOOLCALL_BRANCH = (
    "                    tokens += CeilDivide(call.Name.Length, CharsPerToken)\n"
    "                        + CeilDivide(call.Arguments.Length, CharsPerToken)\n"
    "                        + BlockOverhead;\n"
)
TOOLCALL_BRANCH_OFF = (
    "                    tokens += CeilDivide(call.Arguments.Length, CharsPerToken)\n"
    "                        + BlockOverhead;\n"
)

# ── system 空内容归 0 ───────────────────────────────────────────────────────
SYSTEM_EMPTY = (
    "        if (message.Content.Count == 0)\n"
    "        {\n"
    "            return 0;\n"
    "        }\n"
)
# 空内容也加角色框架 ⇒ 空提示词不再是 0。
SYSTEM_EMPTY_OFF = (
    "        if (message.Content.Count == 1 && message.Content[0] is null)\n"
    "        {\n"
    "            return 0;\n"
    "        }\n"
)

# ── estimateMessage 的 system 路由 ──────────────────────────────────────────
SYSTEM_ROUTE = (
    "        return message.Role == \"system\"\n"
    "            ? EstimateSystemMessage(message)\n"
    "            : EstimateContent(message.Content) + RoleOverhead;\n"
)
# system 也走内容分支 ⇒ 少了「不带块开销」那条语义（T202 会红）。
SYSTEM_ROUTE_OFF = (
    "        return EstimateContent(message.Content) + RoleOverhead;\n"
)

# ── 工具 schema 空列表归 0 ──────────────────────────────────────────────────
TOOLS_EMPTY = (
    "        if (tools is null || tools.Count == 0)\n"
    "        {\n"
    "            return 0;\n"
    "        }\n"
)
# 空列表不短路 ⇒ 会返回 BlockOverhead（T203 会红）。
TOOLS_EMPTY_OFF = (
    "        if (tools is null)\n"
    "        {\n"
    "            return 0;\n"
    "        }\n"
)

# ── ceil 的舍入方向 ─────────────────────────────────────────────────────────
CEIL = "    private static int CeilDivide(int value, int divisor) => (value + divisor - 1) / divisor;\n"
CEIL_OFF = "    private static int CeilDivide(int value, int divisor) => value / divisor;\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # 密度常数：T200 的 text(5)/reasoning(6)/toolcall(7)/多块(10) 全变；
    # 按实测 T202 的 system 价（ceil(8/4)+4）也跟着变 ⇒ 连带 T202。
    ("M1", "estimate", CHARS_PER_TOKEN, CHARS_PER_TOKEN_OFF, {"T200", "T202"}),
    # 块开销：T200 三条全变；按实测 T202（user 正对照）也跟着变。
    # ⚠️ 首轮期望集写了 {T200, T201}，实测 T201 不红：那三条断言的是**相对关系**
    # （>= BlockOverhead+1、offloaded 相等、file > 0），常数加一后仍成立 ⇒ 改记 T202。
    ("M2", "estimate", BLOCK_OVERHEAD, BLOCK_OVERHEAD_OFF, {"T200", "T202"}),
    # 角色框架：T202 的 user 正对照 9 变。
    ("M3", "estimate", ROLE_OVERHEAD, ROLE_OVERHEAD_OFF, {"T202"}),
    # reasoning 分支：T200 的 6 变（落到 default 的结构价）。
    ("M4", "estimate", REASONING_BRANCH, REASONING_BRANCH_OFF, {"T200"}),
    # tool-call 双段：T200 的 7 变。
    ("M5", "estimate", TOOLCALL_BRANCH, TOOLCALL_BRANCH_OFF, {"T200"}),
    # system 空内容：T202 的 0 变。
    ("M6", "estimate", SYSTEM_EMPTY, SYSTEM_EMPTY_OFF, {"T202"}),
    # system 路由：T202 里 system 那两档变（少了「不带块开销」）。
    ("M7", "estimate", SYSTEM_ROUTE, SYSTEM_ROUTE_OFF, {"T202"}),
    # 工具空列表：T203 的 0 变。
    ("M8", "estimate", TOOLS_EMPTY, TOOLS_EMPTY_OFF, {"T203"}),
    # ceil 方向：向下取整。
    # ⚠️ 首轮期望集写了四条，按实测只红 T200：其余档的字符数恰好被 4 整除
    # （abcd=4、abcdefgh=8），向下取整不变；只有 tool-call 的 ceil(7/4) 变。
    ("M9", "estimate", CEIL, CEIL_OFF, {"T200"}),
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
                (RAWS / f"mut445_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut445_{label}_timeout1.log").write_text(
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
        and "Total: 237" in restore_output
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
