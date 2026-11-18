r"""§470 定向变异：字面量编辑与行尾规范化（fs-local 的 fsio 纯函数部分）。

只改 src/Dsh.Tools/LiteralEdit.cs，只跑 Dsh.Tools.Tests.exe。

M1 空查找串不先拒（IndexOf("") 死循环）、M2 不规范化 oldString、M3 不规范化 newString、
M4 零匹配不抛、M5 多处匹配不抛、M6 计数重叠、M7 RestoreLineEndings 的 LF 档不做恒等、
M8 NormalizeLineEndings 连孤立 CR 也改。

用法：python porting/scripts/mut_literal_edit.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "le": REPO / "src/Dsh.Tools/LiteralEdit.cs",
}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T440": "LiteralEditTests.ReplacesAUniqueMatch",
    "T441": "LiteralEditTests.RejectsZeroMatches",
    "T442": "LiteralEditTests.RejectsAnEmptyOldStringWithoutScanningForever",
    "T443": "LiteralEditTests.RejectsMultipleMatchesWithoutReplaceAll",
    "T444": "LiteralEditTests.ReplacesAllMatchesWithReplaceAll",
    "T445": "LiteralEditTests.MatchesAcrossNormalizedLineEndings",
    "T446": "LiteralEditTests.RoundTripsCrlfMatchingOnLfAndWritingBackCrlf",
    "T447": "LiteralEditTests.MatchesACrlfSearchStringAgainstLfContent",
    "T448": "LiteralEditTests.CountsNonOverlappingOccurrencesLikeReplaceDoes",
    "T449": "LiteralEditTests.RestoreLineEndingsIsIdentityForLfAndKeepsBlankLines",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Tools\.Tests\.LiteralEditTests\.[A-Za-z0-9_]+) \[FAIL\]", re.M)

# ── M1 空查找串不先拒 ─────────────────────────────────────────────────────
EMPTY_GUARD = '        if (oldNormalized.Length == 0)\n        {\n            throw new FsError("old_string must be a non-empty string", "FS_EDIT_NOT_FOUND");\n        }\n'
EMPTY_GUARD_OFF = '        if (oldNormalized.Length == 0 && false)\n        {\n            throw new FsError("old_string must be a non-empty string", "FS_EDIT_NOT_FOUND");\n        }\n'

# ── M2 不规范化 oldString ─────────────────────────────────────────────────
OLD_NORM = "        var oldNormalized = NormalizeLineEndings(oldString);\n"
OLD_NORM_OFF = "        var oldNormalized = oldString;\n"

# ── M3 按 §198 删条：`newString` 不规范化**不可观测**——下游 `RestoreLineEndings`
# 在 CRLF 档上会先 `NormalizeLineEndings` 再 `replace`，把多余的 CRLF 吃掉。

# ── M4 零匹配不抛 ─────────────────────────────────────────────────────────
ZERO_GUARD = "        if (replacements == 0)\n"
ZERO_GUARD_OFF = "        if (replacements == 0 && false)\n"

# ── M5 多处匹配不抛 ───────────────────────────────────────────────────────
AMBIG_GUARD = "        if (!replaceAll && replacements > 1)\n"
AMBIG_GUARD_OFF = "        if (!replaceAll && replacements > 1 && false)\n"

# ── M6 计数重叠 ───────────────────────────────────────────────────────────
COUNT_STEP = "            index = found + needle.Length;\n"
COUNT_STEP_OFF = "            index = found + 1;\n"

# ── M7 按 §198 删条：LF 档改调 `NormalizeLineEndings` 对**已是 LF 的输入**是恒等，
# 而判据喂进去的全是 LF 内容 ⇒ 不可观测。

# ── M8 NormalizeLineEndings 连孤立 CR 也改 ────────────────────────────────
NORMALIZE_CR = '        return content.Replace("\\r\\n", "\\n", StringComparison.Ordinal);\n'
NORMALIZE_CR_OFF = '        return content.Replace("\\r", "\\n", StringComparison.Ordinal);\n'

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "le", EMPTY_GUARD, EMPTY_GUARD_OFF, {"T442"}),
    ("M2", "le", OLD_NORM, OLD_NORM_OFF, {"T447"}),
    ("M4", "le", ZERO_GUARD, ZERO_GUARD_OFF, {"T441"}),
    ("M5", "le", AMBIG_GUARD, AMBIG_GUARD_OFF, {"T443"}),
    ("M6", "le", COUNT_STEP, COUNT_STEP_OFF, {"T448"}),
    ("M8", "le", NORMALIZE_CR, NORMALIZE_CR_OFF, {"T446", "T447", "T449"}),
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
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL[m] for m in FAIL_RE.findall(output) if m in BY_FULL}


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
                (RAWS / f"mut470_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = (
                    "TIMEOUT" if run_code == -1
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
    restore_outs = [run_all() for _ in range(2)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 399" in out for _, out in restore_outs)
        and not (reds(restore_outs[0][1]) & reds(restore_outs[1][1]))
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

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
