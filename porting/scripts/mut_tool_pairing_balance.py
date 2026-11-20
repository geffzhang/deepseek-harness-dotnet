r"""§515 定向变异：会话表面的工具配对平衡（ToolPairingBalance）。

只改 src/Dsh.Tools/ToolPairingBalance.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 assistant 不算 tool-call、M2 result 不算 -1、M3 中性节点也算 delta、
M4 负数不拒（孤立 result 放过）、M5 cut 恒记不平衡、M6 缓存长度回退不触发重建、
M7 表面增长不增量折叠（永远用旧缓存）、M8 不写 indexBySeq（seq 永远找不到）、
M9 before/after offset 对调、M10 不在表面的 seq 不抛。

用法：python porting/scripts/mut_tool_pairing_balance.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"tpb": REPO / "src/Dsh.Tools/ToolPairingBalance.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T910": "ToolPairingBalanceTests.ClassifiesClosedAndOpenSingleCallSteps",
    "T911": "ToolPairingBalanceTests.RequiresEveryResultFromAMultipleCallAssistantMessage",
    "T912": "ToolPairingBalanceTests.NeutralNodesInsideAnOpenPairStayUnbalancedAndFreeNodesBalanced",
    "T913": "ToolPairingBalanceTests.RejectsSeqsRemovedFromCurrentMembership",
    "T914": "ToolPairingBalanceTests.AnswersRepeatedQueriesFromTheCache",
    "T915": "ToolPairingBalanceTests.AnOrphanResultDuringIncrementalFoldThrowsWithoutCommittingPartialState",
    "T916": "ToolPairingBalanceTests.CountsToolCallsInAssistantContentOnly",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.ToolPairingBalanceTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 assistant 不算 tool-call ────────────────────────────────────
ASSISTANT_DELTA = "        AssistantMessageEvent message => message.Message.Content.OfType<ToolCallBlock>().Count(),"
ASSISTANT_DELTA_OFF = "        AssistantMessageEvent => 0,"

# ── M2 result 不算 -1 ──────────────────────────────────────────────
RESULT_DELTA = "        ToolResultEvent => -1,"
RESULT_DELTA_OFF = "        ToolResultEvent => 0,"

# ── M3 中性节点也算 delta ─────────────────────────────────────────
NEUTRAL_DELTA = "        _ => 0,"
NEUTRAL_DELTA_OFF = "        _ => 1,"

# ── M4 负数不拒 ───────────────────────────────────────────────────
NEGATIVE_GUARD = "            if (inProgress < 0)"
NEGATIVE_GUARD_OFF = "            if (inProgress < -1000000)"

# ── M5 cut 恒记不平衡 ─────────────────────────────────────────────
CUT_BALANCED = "            pendingCuts.Add(inProgress == 0);"
CUT_BALANCED_OFF = "            pendingCuts.Add(false);"

# ── M7 表面增长不增量折叠 ─────────────────────────────────────────
GROWTH = "            return cached.CutBalanced.Length - 1 == seqs.Count\n                ? cached\n                : Extend(session, cached, seqs);"
GROWTH_OFF = "            return cached;"

# ── M8 不写 indexBySeq ────────────────────────────────────────────
INDEX_WRITE = "            cache.IndexBySeq[seq] = processed + offset;"
INDEX_WRITE_OFF = "            _ = processed;"

# ── M9 before/after offset 对调 ───────────────────────────────────
BEFORE_OFFSET = "public static bool Before(global::Dsh.Session.Session session, global::Dsh.Session.SessionSeq seq) => CutBalance(Cache(session), seq, offset: 0);"
BEFORE_OFFSET_OFF = "public static bool Before(global::Dsh.Session.Session session, global::Dsh.Session.SessionSeq seq) => CutBalance(Cache(session), seq, offset: 1);"

# ── M10 不在表面的 seq 不抛 ───────────────────────────────────────
ABSENT_THROW = '            throw new InvalidOperationException($"tool-pairing balance: surface seq {seq} not found");'
ABSENT_THROW_OFF = '            return false;'

MUTATIONS = [
    ("M1", "tpb", ASSISTANT_DELTA, ASSISTANT_DELTA_OFF, {"T910", "T911", "T912", "T913", "T914", "T915", "T916"}),
    ("M2", "tpb", RESULT_DELTA, RESULT_DELTA_OFF, {"T912", "T915", "T916"}),
    ("M3", "tpb", NEUTRAL_DELTA, NEUTRAL_DELTA_OFF, {"T912"}),
    ("M4", "tpb", NEGATIVE_GUARD, NEGATIVE_GUARD_OFF, {"T915"}),
    ("M5", "tpb", CUT_BALANCED, CUT_BALANCED_OFF, {"T912", "T916"}),
    ("M7", "tpb", GROWTH, GROWTH_OFF, {"T912", "T916"}),
    ("M8", "tpb", INDEX_WRITE, INDEX_WRITE_OFF, {"T910", "T911", "T912", "T913", "T914", "T915", "T916"}),
    ("M9", "tpb", BEFORE_OFFSET, BEFORE_OFFSET_OFF, {"T910", "T911", "T913", "T914", "T915", "T916"}),
    ("M10", "tpb", ABSENT_THROW, ABSENT_THROW_OFF, {"T913"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.ToolPairingBalanceTests"],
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
                (RAWS / f"mut515_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 7" in out for _, out in restore_outs)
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
