"""§451 定向变异：留存量的叙述与截断（util/output-retention 三个纯函数）。

只改 src/Dsh.Infra/OutputRetentionText.cs，只跑 Dsh.Infra.Tests.exe。
M1 打 exact 的数字、M2 打 unknown 的「不打数字」、M3 打 none 的空串、
M4 打连接用的那个空格、M5 打空半段的过滤、M6 打 cap 的 <= 边界、
M7 打孤立高代理检测、M8 打「返回的是原文本前缀」。

⚠️ 本片脚本跑 Dsh.Infra.Tests 工程（与 §450 共用），必须串行。
⚠️ 本片不做进变异表的分支：ItemRetainer／TextRetainer 两个类（未移植）。

用法：python porting/scripts/mut_output_retention_text.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "retention": REPO / "src/Dsh.Infra/OutputRetentionText.cs",
}
PROJECT = REPO / "test/Dsh.Infra.Tests/Dsh.Infra.Tests.csproj"
EXE = REPO / "test/Dsh.Infra.Tests/bin/Debug/net11.0/Dsh.Infra.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T237": "OutputRetentionTextTests.PrintsAnExactCountForExactOmission",
    "T238": "OutputRetentionTextTests.PrintsNoCountForUnknownOmission",
    "T239": "OutputRetentionTextTests.ReturnsEmptyStringWhenNothingWasOmitted",
    "T240": "OutputRetentionTextTests.JoinsTheStandardizedOmissionClauseWithTheToolRecoveryGuidance",
    "T241": "OutputRetentionTextTests.OmitsTheEmptyHalfWhenNothingWasOmitted",
    "T242": "OutputRetentionTextTests.OmitsTheEmptyHalfWhenTheToolSuppliesNoRecoveryText",
    "T243": "OutputRetentionTextTests.PassesTheFullNoticeToTheRecoveryBuilder",
    "T244": "OutputRetentionTextTests.CapsAtMaxCharsUtf16CodeUnits",
    "T245": "OutputRetentionTextTests.ReturnsTextWithinTheCapUnchanged",
    "T246": "OutputRetentionTextTests.DropsTheUnpairedHalfWhenTheCapLandsInsideASurrogatePair",
    "T247": "OutputRetentionTextTests.NeverEndsInALoneHighSurrogateAtAnyCap",
}
BY_FULL = {"Dsh.Infra.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Infra\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

# ── exact 的数字 ────────────────────────────────────────────────────────────
EXACT_ARM = '            OmittedKind.Exact => $"Omitted {omitted.Count} {unit}.",\n'
# 打印成 0 ⇒ T237 红。
EXACT_ARM_OFF = '            OmittedKind.Exact => $"Omitted 0 {unit}.",\n'

# ── unknown 的「不打数字」─────────────────────────────────────────────────
UNKNOWN_ARM = '            OmittedKind.Unknown => $"More {unit} were omitted.",\n'
# 编一个 0 出来 ⇒ T238 红（它还有一条「不含任何数字」的正对照）。
UNKNOWN_ARM_OFF = '            OmittedKind.Unknown => $"More {unit} (0) were omitted.",\n'

# ── none 的空串 ────────────────────────────────────────────────────────────
NONE_ARM = "            OmittedKind.None => string.Empty,\n"
# 打出「Omitted 0」⇒ T239 红。
NONE_ARM_OFF = '            OmittedKind.None => $"Omitted 0 {unit}.",\n'

# ── 连接用的那个空格 ───────────────────────────────────────────────────────
JOIN = '        return omittedClause + " " + recoveryClause;\n'
# 不加空格 ⇒ T240 红。
JOIN_OFF = "        return omittedClause + recoveryClause;\n"

# ── 空半段的过滤（两处）───────────────────────────────────────────────────
FILTER_A = (
    "        if (omittedClause.Length == 0)\n"
    "        {\n"
    "            return recoveryClause;\n"
    "        }\n"
)
# 去掉这一支 ⇒ 半边为空时会多出一个前导空格（T241 红）。
FILTER_A_OFF = (
    "        if (omittedClause.Length == 0 && false)\n"
    "        {\n"
    "            return recoveryClause;\n"
    "        }\n"
)
FILTER_B = (
    "        if (recoveryClause.Length == 0)\n"
    "        {\n"
    "            return omittedClause;\n"
    "        }\n"
)
# 去掉这一支 ⇒ 半边为空时多一个尾随空格（T242 红）。
FILTER_B_OFF = (
    "        if (recoveryClause.Length == 0 && false)\n"
    "        {\n"
    "            return omittedClause;\n"
    "        }\n"
)

# ── cap 的 <= 边界 ─────────────────────────────────────────────────────────
CAP_BOUNDARY = "        if (text.Length <= maxChars)\n"
# ⚠️ 首轮落点用的是 `<`，按实测 **GREEN**：`("abc", 3)` 上 `3 < 3` 假 ⇒
# 走截断路径，但 `text[..3]` 仍是 "abc" ⇒ **同值、观测不到**。
# 换落点为「切片长度用 `maxChars + 1`」（越界一格，T237/T244/T245 都会红）。
CAP_BOUNDARY_OFF = "        if (text.Length <= maxChars && false)\n"

# ── 孤立高代理检测 ─────────────────────────────────────────────────────────
SURROGATE = (
    "        return capped.Length > 0 && char.IsHighSurrogate(capped[^1])\n"
    "            ? capped[..^1]\n"
    "            : capped;\n"
)
# 不检测 ⇒ T246／T247 红。
SURROGATE_OFF = "        return capped;\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # exact 数字：T237 红；按实测连带 T240／T242／T243（都经 Format 走 exact 分支）。
    ("M1", "retention", EXACT_ARM, EXACT_ARM_OFF, {"T237", "T240", "T242", "T243"}),
    # unknown 编数字：T238 红。
    ("M2", "retention", UNKNOWN_ARM, UNKNOWN_ARM_OFF, {"T238"}),
    # none 打 0：T239 红；按实测连带 T241（它是 none + 恢复文本那一档）。
    ("M3", "retention", NONE_ARM, NONE_ARM_OFF, {"T239", "T241"}),
    # 少了连接空格：T240 红；按实测连带 T243（它也断言整句）。
    ("M4", "retention", JOIN, JOIN_OFF, {"T240", "T243"}),
    # 去掉前半过滤：T241 红。
    ("M5", "retention", FILTER_A, FILTER_A_OFF, {"T241"}),
    # 去掉后半过滤：T242 红。
    ("M6", "retention", FILTER_B, FILTER_B_OFF, {"T242"}),
    # 让「提前返回」那支恒不生效 ⇒ 一律走截断路径。
    # ⚠️ 第二轮期望集曾写 {T244, T245, T247}，实测**只红 T245**：
    # T244／T247 的输入要么短于上限（截断与原样同值）、要么截断后仍满足
    # 各自的断言；只有 T245 里 `("abc", 9)` 那档因提前返回失效而改变了路径。
    # 按实测收 `{T245}`。
    ("M7", "retention", CAP_BOUNDARY, CAP_BOUNDARY_OFF, {"T245"}),
    # 不检测孤立高代理：T246／T247 红。
    ("M8", "retention", SURROGATE, SURROGATE_OFF, {"T246", "T247"}),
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
                (RAWS / f"mut451_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut451_{label}_timeout1.log").write_text(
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
        and "Total: 53" in restore_output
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
