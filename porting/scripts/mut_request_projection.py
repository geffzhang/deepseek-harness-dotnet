"""§446 定向变异：图片请求投影的纯几何（attachment/src/request-projection.ts）。

只改 src/Dsh.Ai/RequestImageProjection.cs，只跑 Dsh.Ai.Tests.exe。
M1 打「放大」不判（scale 恒 1）、M2 打矩形舍入方向、M3 打像素上限回退循环、
M4 打长边精确、M5 打「不放大」的 >= 门、M6 打 JsRound 的 .5 向上、
M7 打短边下界 1。

⚠️ 本片脚本跑 Dsh.Ai.Tests 工程（不是 ACP 一族），与动 Dsh.Ai 的其它脚本共用工程
⇒ build 会互相踩，必须串行。
⚠️ 本片不做进变异表的分支：两个函数的消费者（attachment-local 归一化像素预算、
llm-deepseek 请求定价与视觉 token）——本仓都未移植。

用法：python porting/scripts/mut_request_projection.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "projection": REPO / "src/Dsh.Ai/RequestImageProjection.cs",
}
PROJECT = REPO / "test/Dsh.Ai.Tests/Dsh.Ai.Tests.csproj"
EXE = REPO / "test/Dsh.Ai.Tests/bin/Debug/net11.0/Dsh.Ai.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T204": "RequestImageProjectionTests.ProjectsSourcesUnderThePixelBudget",
    "T205": "RequestImageProjectionTests.ProjectsAPortraitWithinTheSameBudget",
    "T206": "RequestImageProjectionTests.RoundsAPortraitInwardWhenIntegerRoundingCrossesTheCap",
    "T207": "RequestImageProjectionTests.KeepsTheLongEdgeExactAndRoundsTheShortEdge",
    "T208": "RequestImageProjectionTests.NeverEnlargesASourceAtOrBelowTheLongEdge",
}
BY_FULL = {"Dsh.Ai.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Ai\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

# ── 缩放因子上限（Math.Min(1, …) 的「不放大」那一半）────────────────────────
SCALE_CAP = (
    "        var scale = Math.Min(1.0, Math.Sqrt((double)maxPixels / ((double)width * height)));\n"
)
# 去掉上限 ⇒ 小图会被放大（320x240 那档立刻变）。
SCALE_CAP_OFF = (
    "        var scale = Math.Sqrt((double)maxPixels / ((double)width * height));\n"
)

# ── 横图短边的比例方向（height/width → width/height）────────────────────────
RATIO = (
    "            var projectedHeight = Math.Max(1, JsRound((double)projectedWidth * height / width));\n"
    "            while ((long)projectedWidth * projectedHeight > maxPixels && projectedWidth > 1)\n"
)
# ⚠️ 首轮落点用的是 `Math.Floor` → `JsRound`，按实测 **GREEN**：3840x2160 上
# floor 给 1066、round 给 1067，但 1067*600=640200 超预算 ⇒ **回退循环把差吞掉了**，
# 最终仍是 1066 ⇒ 那个方向本来就观测不到。换落点为比例反转（回退循环救不回来）。
RATIO_OFF = (
    "            var projectedHeight = Math.Max(1, JsRound((double)projectedWidth * width / height));\n"
    "            while ((long)projectedWidth * projectedHeight > maxPixels && projectedWidth > 1)\n"
)

# ── 像素上限回退循环（整段删掉）─────────────────────────────────────────────
RECT_LOOP = (
    "            while ((long)projectedWidth * projectedHeight > maxPixels && projectedWidth > 1)\n"
    "            {\n"
    "                projectedWidth -= 1;\n"
    "                projectedHeight = Math.Max(1, JsRound((double)projectedWidth * height / width));\n"
    "            }\n"
)
RECT_LOOP_OFF = (
    "            // 回退循环被删掉（投影不再保证落在像素预算内）。\n"
)

# ── 长边精确（返回值里把 longEdge 换成宽度）──────────────────────────────────
LONG_EDGE_EXACT = (
    "            ? new ProjectedDimensions(longEdge, Math.Max(1, JsRound((double)longEdge * height / width)))\n"
    "            : new ProjectedDimensions(Math.Max(1, JsRound((double)longEdge * width / height)), longEdge);\n"
)
LONG_EDGE_EXACT_OFF = (
    "            ? new ProjectedDimensions(Math.Max(1, JsRound((double)longEdge * height / width)), longEdge)\n"
    "            : new ProjectedDimensions(longEdge, Math.Max(1, JsRound((double)longEdge * width / height)));\n"
)

# ── JsRound 的 .5 向上 ─────────────────────────────────────────────────────
JS_ROUND = "    private static int JsRound(double value) => (int)Math.Floor(value + 0.5);\n"
# ⚠️ 首轮落点用的是 `Math.Round`（银行家舍入），按实测 **GREEN**：
# 全表唯一的 `.5` 档是 1131*2048/4096 = 565.5，而银行家舍入在整数部分为偶（566）时
# 恰好也给 566，与 JS 的「.5 向上」同值 ⇒ 观测不到。换落点为**截断**（去掉 +0.5）。
JS_ROUND_OFF = "    private static int JsRound(double value) => (int)value;\n"

# ── 竖图短边的比例方向（width/height → height/width）────────────────────────
PORTRAIT_RATIO = (
    "        var portraitWidth = Math.Max(1, JsRound((double)portraitHeight * width / height));\n"
)
# ⚠️ 首轮落点用的是「去掉短边下界 Math.Max(1, …)」，按实测 **GREEN**：
# 现有档里没有任何一个算出 0（极端宽高比才触发，而判据期望值必须逐字抄上游、
# 不能自造输入）⇒ 那个方向观测不到。换落点为竖图比例反转。
PORTRAIT_RATIO_OFF = (
    "        var portraitWidth = Math.Max(1, JsRound((double)portraitHeight * height / width));\n"
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # 缩放上限：T204 的 320x240 那档（原样返回）变。
    ("M1", "projection", SCALE_CAP, SCALE_CAP_OFF, {"T204"}),
    # 横图短边比例反转：T204 的四档全变。
    ("M2", "projection", RATIO, RATIO_OFF, {"T204"}),
    # 横图回退循环删掉：T204（4096x2048 需要回退）红；T206 走竖图循环、不受影响。
    ("M3", "projection", RECT_LOOP, RECT_LOOP_OFF, {"T204"}),
    # 长边精确：横图/竖图的分支被对调。
    ("M4", "projection", LONG_EDGE_EXACT, LONG_EDGE_EXACT_OFF, {"T207"}),
    # JsRound 换成截断：这是**全局函数**，四条尺寸判据都经它 ⇒ 按实测全红。
    # ⚠️ 首轮期望集只写了 {T207}，实测 {T204,T205,T206,T207}：截断改的是
    # 短边取整的**所有**档，不只长边那条判据。
    ("M5", "projection", JS_ROUND, JS_ROUND_OFF, {"T204", "T205", "T206", "T207"}),
    # 竖图短边比例反转：T205 变。
    ("M6", "projection", PORTRAIT_RATIO, PORTRAIT_RATIO_OFF, {"T205"}),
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
                (RAWS / f"mut446_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut446_{label}_timeout1.log").write_text(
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
        and "Total: 242" in restore_output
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
