r"""§522 定向变异：菜单候选子序列排序（SubsequenceRanker）。

只改 src/Dsh.Tools/SubsequenceRanker.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 空 query 返回副本、M2 不做小写归一、M3 boundary bonus 恒 0、
M4 相邻接续不算、M5 跳字接续不算、M6 prefix 不算、
M7 多键取较弱分、M8 排序不按 prefix 优先、M9 tiebreaker 反序、M10 丢 label 键。

用法：python porting/scripts/mut_subsequence_ranker.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"sr": REPO / "src/Dsh.Tools/SubsequenceRanker.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T957": "SubsequenceRankerTests.ReturnsTheInputListItselfForAnEmptyQuery",
    "T958": "SubsequenceRankerTests.MatchesCaseInsensitiveSubsequencesAndRanksByBoundaryAdjacencyGapsThenSourceOrder",
    "T959": "SubsequenceRankerTests.APrefixHitOutranksAStrongerNonPrefixAlignment",
    "T960": "SubsequenceRankerTests.TakesTheStrongerOfAdjacentAndGappedAlignments",
    "T961": "SubsequenceRankerTests.MatchesTheDisplayLabelAsASecondKeyAndKeepsTheStrongerAlignment",
    "T962": "SubsequenceRankerTests.ReturnsTheRankedItemsWithTheirPayloadIntact",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.SubsequenceRankerTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

EMPTY_QUERY = "        if (query.Length == 0) return items;"
EMPTY_QUERY_OFF = "        if (query.Length == 0) return items.ToArray();"
LOWER_QUERY = "        var query = rawQuery.ToLowerInvariant();"
LOWER_QUERY_OFF = "        var query = rawQuery;"
BOUNDARY = "        index == 0 || name[index - 1] is '-' or '_' ? 8 : 0;"
BOUNDARY_OFF = "        0;"
ADJACENT = "                        score = left + bonus + 4; // 相邻接续"
ADJACENT_OFF = "                        score = noMatch; // 相邻接续"
GAPPED = "                        score = Math.Max(score, bestGapped + bonus + 1 - index); // 跳字接续"
GAPPED_OFF = "                        _ = bestGapped; // 跳字接续"
PREFIX = "                prefix |= lower.StartsWith(query, StringComparison.Ordinal);"
PREFIX_OFF = "                _ = query;"
STRONGER = "                score = score is null ? keyScore : Math.Max(score.Value, keyScore.Value);"
STRONGER_OFF = "                score = score is null ? keyScore : Math.Min(score.Value, keyScore.Value);"
BY_PREFIX = "            var byPrefix = r.Prefix.CompareTo(l.Prefix);"
BY_PREFIX_OFF = "            var byPrefix = 0;"
TIEBREAK = "            return byScore != 0 ? byScore : l.Index.CompareTo(r.Index);"
TIEBREAK_OFF = "            return byScore != 0 ? byScore : r.Index.CompareTo(l.Index);"
LABEL_KEY = "            string[] keys = item.Label is null ? [item.Name] : [item.Name, item.Label];"
LABEL_KEY_OFF = "            string[] keys = [item.Name];"

MUTATIONS = [
    ("M1", "sr", EMPTY_QUERY, EMPTY_QUERY_OFF, {"T957"}),
    ("M2", "sr", LOWER_QUERY, LOWER_QUERY_OFF, {"T958"}),
    ("M3", "sr", BOUNDARY, BOUNDARY_OFF, {"T958", "T959"}),
    ("M4", "sr", ADJACENT, ADJACENT_OFF, {"T958", "T959", "T960", "T961", "T962"}),
    ("M5", "sr", GAPPED, GAPPED_OFF, {"T958", "T959"}),
    ("M6", "sr", PREFIX, PREFIX_OFF, {"T958", "T959"}),
    ("M7", "sr", STRONGER, STRONGER_OFF, {"T961"}),
    ("M8", "sr", BY_PREFIX, BY_PREFIX_OFF, {"T958", "T959"}),
    ("M9", "sr", TIEBREAK, TIEBREAK_OFF, {"T958", "T961"}),
    ("M10", "sr", LABEL_KEY, LABEL_KEY_OFF, {"T961"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--no-restore"], cwd=str(REPO), capture_output=True,
        text=True, encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def wait_writable(path: Path, attempts: int = 40) -> None:
    for _ in range(attempts):
        try:
            with path.open("ab"):
                pass
            return
        except PermissionError:
            time.sleep(0.25)
    raise TimeoutError(f"{path} stayed locked")


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE), "-class", "Dsh.Tools.Tests.SubsequenceRankerTests"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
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
    payload = raw.encode("utf-8")
    last: Exception | None = None
    for attempt in range(12):
        try:
            path.write_bytes(payload)
            return
        except PermissionError as error:
            last = error
            time.sleep(0.25 * (attempt + 1))
    raise last if last is not None else RuntimeError("write failed")


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for row in MUTATIONS:
        label, key, anchor, replacement = row[0], row[1], row[2], row[3]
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
        for row in mutations:
            label, key, anchor, replacement, expected = row[0], row[1], row[2], row[3], row[4]
            wait_writable(SOURCES[key])
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut522_{label}.log").write_text(outs[0][1], encoding="utf-8")
                actual = reds(outs[0][1]) & reds(outs[1][1])
                verdict = (
                    "TIMEOUT" if any(c == -1 for c, _ in outs)
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    wait_writable(path)
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            wait_writable(path)
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(2)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 6" in out for _, out in restore_outs)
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
