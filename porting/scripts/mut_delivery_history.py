r"""§517 定向变异：投递历史追加裁剪（DeliveryHistory.Append）。

只改 src/Dsh.Tools/DeliveryHistory.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 legacy 单条不回填、M2 legacy 不标 unavailable、M3 天窗口过滤去掉、
M4 条数上限去掉、M5 pruned 标志恒 false、M6 unavailable 标志只取裁剪结果
（丢掉 legacy sticky）、M7 pruned 标志只取裁剪结果（丢掉 sticky）、
M8 新记录用旧 prompt（找不到则空）、M9 floor 从旧记录而非新确认算起。

用法：python porting/scripts/mut_delivery_history.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"dh": REPO / "src/Dsh.Tools/DeliveryHistory.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T926": "DeliveryHistoryTests.RetainsTheConfiguredWindowAndCapWhenAnAcknowledgmentIsAppended",
    "T927": "DeliveryHistoryTests.DoesNotInferPruningFromLegacyUnavailability",
    "T928": "DeliveryHistoryTests.DropsTheOldestRecordsPastTheCapAndMarksEarlierRecordsUnavailable",
    "T929": "DeliveryHistoryTests.DropsRecordsOutsideTheDayWindowAndKeepsTheFlagOnceSet",
    "T930": "DeliveryHistoryTests.AMissingHistoryFallsBackToTheSingleLegacyReceipt",
    "T931": "DeliveryHistoryTests.TheAppendedRecordCarriesTheCurrentTaskPromptNotAnOldSnapshot",
    "T932": "DeliveryHistoryTests.AnEmptyTaskHasNoLegacyReceiptToReconstruct",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.DeliveryHistoryTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 legacy 单条不回填 ───────────────────────────────────────────
LEGACY_FALLBACK = """            lastDelivery is null
                ? []
                : [new DeliveryRecord(lastDelivery.ScheduledAt, lastDelivery.DeliveredAt, lastDelivery.MessageId)],"""
LEGACY_FALLBACK_OFF = "            [],"

# ── M2 legacy 不标 unavailable ─────────────────────────────────────
LEGACY_UNAVAILABLE = "            EarlierRecordsUnavailable: true);"
LEGACY_UNAVAILABLE_OFF = "            EarlierRecordsUnavailable: false);"

# ── M3 天窗口过滤去掉 ─────────────────────────────────────────────
DAY_FILTER = "            .Where(record => ParseMs(record.DeliveredAt) >= floor)"
DAY_FILTER_OFF = "            .Where(record => true)"

# ── M4 条数上限去掉 ───────────────────────────────────────────────
CAP = "            .Skip(Math.Max(0, appended.Count - bounds.Records))"
CAP_OFF = "            .Skip(0)"

# ── M5 pruned 标志恒 false ─────────────────────────────────────────
PRUNED_FLAG = "            effective.EarlierRecordsPruned || prunedByThisAppend));"
PRUNED_FLAG_OFF = "            false));"

# ── M6 unavailable 只取裁剪结果 ───────────────────────────────────
UNAVAILABLE_FLAG = "                effective.EarlierRecordsUnavailable || prunedByThisAppend,"
UNAVAILABLE_FLAG_OFF = "                prunedByThisAppend,"

# ── M7 pruned 只取裁剪结果 ─────────────────────────────────────────
PRUNED_STICKY = "            effective.EarlierRecordsPruned || prunedByThisAppend));"
PRUNED_STICKY_OFF = "            prunedByThisAppend));"

# ── M8 新记录用空 prompt ───────────────────────────────────────────
PROMPT = "            new(receipt.ScheduledAt, receipt.DeliveredAt, receipt.MessageId, taskPrompt),"
PROMPT_OFF = "            new(receipt.ScheduledAt, receipt.DeliveredAt, receipt.MessageId, null),"

# ── M9 floor 从最后一条旧记录算起 ─────────────────────────────────
FLOOR = "        var floor = ParseMs(receipt.DeliveredAt) - bounds.Days * DayMs;"
FLOOR_OFF = "        var floor = (effective.Records.Count == 0 ? ParseMs(receipt.DeliveredAt) : ParseMs(effective.Records[^1].DeliveredAt)) - bounds.Days * DayMs;"

MUTATIONS = [
    ("M1", "dh", LEGACY_FALLBACK, LEGACY_FALLBACK_OFF, {"T930"}),
    ("M2", "dh", LEGACY_UNAVAILABLE, LEGACY_UNAVAILABLE_OFF, {"T930"}),
    ("M3", "dh", DAY_FILTER, DAY_FILTER_OFF, {"T929"}),
    ("M4", "dh", CAP, CAP_OFF, {"T928"}),
    ("M5", "dh", PRUNED_FLAG, PRUNED_FLAG_OFF, {"T928", "T929"}),
    ("M6", "dh", UNAVAILABLE_FLAG, UNAVAILABLE_FLAG_OFF, {"T927", "T930"}),
    ("M7", "dh", PRUNED_STICKY, PRUNED_STICKY_OFF, {"T929"}),
    ("M8", "dh", PROMPT, PROMPT_OFF, {"T931"}),
    ("M9", "dh", FLOOR, FLOOR_OFF, {"T929"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.DeliveryHistoryTests"],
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
                (RAWS / f"mut517_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
