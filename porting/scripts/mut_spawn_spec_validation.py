r"""§495 定向变异：spawn 规格校验（SpawnSpecValidation）。

只改 src/Dsh.Tools/SpawnSpecValidation.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 上界改成 >=、M2 去掉 finite 检查、M3 去掉 <=0、M4 常量少 1、
M5 去掉 aborted 检查、M6 reason 的 catch 去掉、M7 null reason 不兜底、
M8 reason fallback 改成空串、M9 argv 空数组不拒、M10 空程序名只判 null、
M11 argv 检查挪到 grace 之前、M12 argv 检查挪到 aborted 之前。

用法：python porting/scripts/mut_spawn_spec_validation.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"ssv": REPO / "src/Dsh.Tools/SpawnSpecValidation.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T721": "SpawnSpecValidationTests.AnInvalidGraceIsRejectedBeforeSpawn",
    "T722": "SpawnSpecValidationTests.TheExactUpperBoundIsAccepted",
    "T723": "SpawnSpecValidationTests.AGraceOfOneMillisecondIsAccepted",
    "T724": "SpawnSpecValidationTests.APreAbortedSignalWithAStringReasonReportsThatReason",
    "T725": "SpawnSpecValidationTests.APreAbortedSignalWithANullReasonUsesTheStableFallback",
    "T726": "SpawnSpecValidationTests.AReasonWhoseStringificationThrowsCannotEscapeTheStableBoundary",
    "T727": "SpawnSpecValidationTests.AReasonlessPreAbortedSignalUsesTheStableFallback",
    "T728": "SpawnSpecValidationTests.ASignalThatIsNotAbortedDoesNotReject",
    "T729": "SpawnSpecValidationTests.AnEmptyArgvIsRejected",
    "T730": "SpawnSpecValidationTests.AnEmptyProgramNameIsRejected",
    "T731": "SpawnSpecValidationTests.AValidSpecPassesAllThreeChecks",
    "T732": "SpawnSpecValidationTests.GraceIsCheckedBeforeAnAbortedSignal",
    "T733": "SpawnSpecValidationTests.AnAbortedSignalIsCheckedBeforeArgv",
    "T734": "SpawnSpecValidationTests.TheTimerCeilingIsPinnedToTheSetTimeoutLimit",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.SpawnSpecValidationTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 上界改成 >=（恰好等于也拒）─────────────────────────────────────
GRACE_UPPER = "grace <= 0 || grace > MaxTimerDelayMs"
GRACE_UPPER_OFF = "grace <= 0 || grace >= MaxTimerDelayMs"

# ── M2 去掉 finite 检查 ────────────────────────────────────────────────
GRACE_FINITE = "!double.IsFinite(grace) || "
GRACE_FINITE_OFF = ""

# ── M3 去掉 <=0 ────────────────────────────────────────────────────────
GRACE_POS = "grace <= 0 || grace > MaxTimerDelayMs"
GRACE_POS_OFF = "grace > MaxTimerDelayMs"

# ── M4 常量少 1 ────────────────────────────────────────────────────────
MAX_CONST = "public const int MaxTimerDelayMs = 2_147_483_647;"
MAX_CONST_OFF = "public const int MaxTimerDelayMs = 2_147_483_646;"

# ── M5 去掉 aborted 检查 ───────────────────────────────────────────────
ABORT_GATE = "if (spec.Signal is { Aborted: true } signal)"
ABORT_GATE_OFF = "if (spec.Signal is { } signal && false)"

# ── M6 reason 的 catch 去掉（ToString 抛就冒出去）──────────────────────
REASON_CATCH = """            catch (Exception)
            {
                // Arbitrary caller-owned reasons cannot escape the stable Error boundary.
            }"""
REASON_CATCH_OFF = """            catch (Exception)
            {
                throw;
            }"""

# ── M7 null reason 不兜底 ──────────────────────────────────────────────
REASON_NULL = """                if (signal.Reason is not null)
                {
                    reason = signal.Reason.ToString() ?? reason;
                }"""
REASON_NULL_OFF = """                reason = signal.Reason?.ToString() ?? "wrong";"""

# ── M8 reason fallback 改成空串 ────────────────────────────────────────
REASON_FALLBACK = '            var reason = "aborted";'
REASON_FALLBACK_OFF = '            var reason = "";'

# ── M10 空程序名只判 null ──────────────────────────────────────────────
ARGV_NAME = "        if (string.IsNullOrEmpty(program))"
ARGV_NAME_OFF = "        if (program is null)"

# ── M11 argv 检查挪到 grace 之前 ───────────────────────────────────────
ORDER_GRACE_FIRST = """        // ① 宽限期必须是正数、有限、且不超过 setTimeout 的钳制边界。"""
ORDER_GRACE_FIRST_OFF = """        // ③ 程序名必须非空（argv[0]）。"""
# 这个不好用简单替换做顺序调整，换成「在 grace 检查前插一段 argv 早返回」
ORDER_INSERT_ANCHOR = """        var grace = spec.GraceMs;"""
ORDER_INSERT_TEXT = """        if (spec.Argv.Count == 0)
        {
            throw new SpawnSpecValidationException("early argv rejection");
        }

        var grace = spec.GraceMs;"""

# ── M12 aborted 检查挪到 grace 之前 ────────────────────────────────────
ORDER_ABORT_EARLY = """        var grace = spec.GraceMs;"""
ORDER_ABORT_EARLY_TEXT = """        if (spec.Signal is { Aborted: true })
        {
            throw new SpawnSpecValidationException("early abort rejection");
        }

        var grace = spec.GraceMs;"""

MUTATIONS = [
    ("M1", "ssv", GRACE_UPPER, GRACE_UPPER_OFF, {"T722"}),
    ("M2", "ssv", GRACE_FINITE, GRACE_FINITE_OFF, {"T721"}),
    ("M3", "ssv", GRACE_POS, GRACE_POS_OFF, {"T721", "T732"}),
    ("M4", "ssv", MAX_CONST, MAX_CONST_OFF, {"T721", "T734"}),
    ("M5", "ssv", ABORT_GATE, ABORT_GATE_OFF, {"T724", "T725", "T726", "T727", "T733"}),
    ("M6", "ssv", REASON_CATCH, REASON_CATCH_OFF, {"T726"}),
    ("M7", "ssv", REASON_NULL, REASON_NULL_OFF, {"T725", "T727"}),
    ("M8", "ssv", REASON_FALLBACK, REASON_FALLBACK_OFF, {"T725", "T726", "T727"}),
    ("M10", "ssv", ARGV_NAME, ARGV_NAME_OFF, {"T730"}),
    ("M11", "ssv", ORDER_INSERT_ANCHOR, ORDER_INSERT_TEXT, {"T729", "T732", "T733"}),
    ("M12", "ssv", ORDER_INSERT_ANCHOR, ORDER_ABORT_EARLY_TEXT, {"T724", "T725", "T726", "T727", "T732", "T733"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT)], cwd=str(REPO), capture_output=True,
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
            [str(EXE), "-class", "Dsh.Tools.Tests.SpawnSpecValidationTests"],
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
                (RAWS / f"mut495_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 19" in out for _, out in restore_outs)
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
