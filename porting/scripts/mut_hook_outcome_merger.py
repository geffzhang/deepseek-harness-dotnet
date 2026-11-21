r"""§525 定向变异：hook 输出合并（HookOutcomeMerger）。

只改 src/Dsh.Tools/HookOutcomeMerger.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 deny/block 不排最高、M2 ask 降为 allow、M3 allow 不表态、
M4 maxRank 改成末个而非最严格、M5 reason 收集放宽到所有档、
M6 reason 只在 deny 收、M7 stop 不粘（后写覆盖）、M8 stopReason 不取、
M9 context 空串也收、M10 systemMessage 不收、M11 reason 用单换行连接、
M12 获胜档 reason 取空。

用法：python porting/scripts/mut_hook_outcome_merger.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"hm": REPO / "src/Dsh.Tools/HookOutcomeMerger.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T971": "HookOutcomeMergerTests.EmptyListYieldsANeutralOutcome",
    "T972": "HookOutcomeMergerTests.ASingleAllowYieldsAllow",
    "T973": "HookOutcomeMergerTests.DenyBeatsAskBeatsAllowRegardlessOfOrder",
    "T974": "HookOutcomeMergerTests.NoDecisionAnywhereYieldsNone",
    "T975": "HookOutcomeMergerTests.JoinsBlockingReasonsWithABlankLineAndSkipsAllowReasons",
    "T976": "HookOutcomeMergerTests.NoReasonWhenNothingBlocked",
    "T977": "HookOutcomeMergerTests.SurfacesOnlyTheWinningRanksReason",
    "T978": "HookOutcomeMergerTests.StopIsStickyOnTheFirstContinueFalse",
    "T979": "HookOutcomeMergerTests.NoStopWhenEveryHookContinuesAndAFalseWithoutStopReasonStops",
    "T980": "HookOutcomeMergerTests.CollectsContextAndSystemMessagesInHookOrderSkippingEmpties",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.HookOutcomeMergerTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

RANK_DENY = '        "deny" or "block" => 3,'
RANK_DENY_OFF = '        "deny" or "block" => 1,'
RANK_ASK = '        "ask" => 2,'
RANK_ASK_OFF = '        "ask" => 1,'
RANK_ALLOW = '        "approve" or "allow" => 1,'
RANK_ALLOW_OFF = '        "approve" or "allow" => 0,'
MAX_RANK = "            if (rank > maxRank) maxRank = rank;"
MAX_RANK_OFF = "            maxRank = rank;"
REASON_GATE = "            if ((rank == 3 || rank == 2) && !string.IsNullOrEmpty(output.Reason))"
REASON_DENY_ONLY = "            if ((rank == 3 || rank == 2) && !string.IsNullOrEmpty(output.Reason))"
REASON_DENY_ONLY_OFF = "            if (rank == 3 && !string.IsNullOrEmpty(output.Reason))"
STOP_STICKY = "            if (output.Continue == false && !stop)"
STOP_STICKY_OFF = "            if (output.Continue == false)"
STOP_REASON = "                if (output.StopReason is not null) stopReason = output.StopReason;"
STOP_REASON_OFF = "                _ = output.StopReason;"
CONTEXT = "            if (!string.IsNullOrEmpty(output.AdditionalContext)) additionalContext.Add(output.AdditionalContext);"
CONTEXT_OFF = "            if (output.AdditionalContext is not null) additionalContext.Add(output.AdditionalContext);"
SYSTEM = "            if (!string.IsNullOrEmpty(output.SystemMessage)) systemMessages.Add(output.SystemMessage);"
SYSTEM_OFF = "            _ = output.SystemMessage;"
JOIN = '            reasons.Count == 0 ? null : string.Join("\\n\\n", reasons),'
JOIN_OFF = '            reasons.Count == 0 ? null : string.Join("\\n", reasons),'
WINNING = "        var reasons = reasonsByRank.TryGetValue(maxRank, out var winning) ? winning : [];"
WINNING_OFF = "        var reasons = reasonsByRank.TryGetValue(0, out var winning) ? winning : [];"

MUTATIONS = [
    ("M1", "hm", RANK_DENY, RANK_DENY_OFF, {"T973", "T975", "T977"}),
    ("M2", "hm", RANK_ASK, RANK_ASK_OFF, {"T973", "T977"}),
    ("M3", "hm", RANK_ALLOW, RANK_ALLOW_OFF, {"T972"}),
    ("M4", "hm", MAX_RANK, MAX_RANK_OFF, {"T973"}),
    ("M6", "hm", REASON_DENY_ONLY, REASON_DENY_ONLY_OFF, {"T977"}),
    ("M7", "hm", STOP_STICKY, STOP_STICKY_OFF, {"T978"}),
    ("M8", "hm", STOP_REASON, STOP_REASON_OFF, {"T978"}),
    ("M9", "hm", CONTEXT, CONTEXT_OFF, {"T980"}),
    ("M10", "hm", SYSTEM, SYSTEM_OFF, {"T980"}),
    ("M11", "hm", JOIN, JOIN_OFF, {"T975"}),
    ("M12", "hm", WINNING, WINNING_OFF, {"T975", "T977"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.HookOutcomeMergerTests"],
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
                (RAWS / f"mut525_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 10" in out for _, out in restore_outs)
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
