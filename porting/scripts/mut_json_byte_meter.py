r"""§527 定向变异：JSON 序列化字节计量（JsonByteMeter）。

只改 src/Dsh.Tools/PtcJsonValue.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 字符串预算门槛去掉、M2 引号初始字节改 0、M3 超预算不返回 null、
M4 truncate 预算门槛去掉、M5 truncate 不按预算截断、M6 代理对字节改 6、
M7 引号/反斜杠字节改 4、M8 孤立代理字节改 3、M9 逗号/冒号不计费、
M10 undefined 当 null 处理。

用法：python porting/scripts/mut_json_byte_meter.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"jm": REPO / "src/Dsh.Tools/PtcJsonValue.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T993": "JsonByteMeterTests.FitsAStringWholeAndRejectsBudgetsWithoutJsonQuotes",
    "T994": "JsonByteMeterTests.AccountsEveryEscapeAndCutsOnlyBetweenCompleteCodePoints",
    "T995": "JsonByteMeterTests.BoundsHostileStringsWithoutMaterializingTheEscapedForm",
    "T996": "JsonByteMeterTests.MatchesJsonSerializationForEveryBranchAndStopsAtTheCap",
    "T997": "JsonByteMeterTests.StopsAtEveryStructuralCapBoundary",
    "T998": "JsonByteMeterTests.MeasuresNestedObjectsAndTheirKeyEscapes",
    "T999": "JsonByteMeterTests.AnUndefinedValueFailsRatherThanSerializingAsNull",
    "T1000": "JsonByteMeterTests.MetersDeeplyNestedArraysWithoutRecursiveStackGrowth",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.JsonByteMeterTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

QUOTE_BYTES = "        var bytes = 2; // 两侧引号"
QUOTE_BYTES_OFF = "        var bytes = 0;"
OVER_CAP = "            if (bytes > maxBytes) return null;"
OVER_CAP_OFF = "            if (bytes > maxBytes && false) return null;"
TRUNC_CAP = "            if (bytes + cost > maxBytes) break;"
TRUNC_CAP_OFF = "            if (bytes + cost > maxBytes && false) break;"
PAIR = "        if (character.Length == 2) return 4;"
PAIR_OFF = "        if (character.Length == 2) return 6;"
ESCAPE = '        if (character is "\\"" or "\\\\") return 2;'
ESCAPE_OFF = '        if (character is "\\"" or "\\\\") return 4;'
SURROGATE = "        if (code is >= '\\ud800' and <= '\\udfff') return 6;"
SURROGATE_OFF = "        if (code is >= '\\ud800' and <= '\\udfff') return 3;"
COMMA = "            if (task.Index > 0 && !Add(1)) return null;"
COMMA_OFF = "            if (false && !Add(1)) return null;"
UNDEFINED = "                    case PtcJsonUndefined:\n                        return null;"
UNDEFINED_OFF = "                    case PtcJsonUndefined:\n                        if (!Add(4)) return null;\n                        break;"

MUTATIONS = [
    ("M2", "jm", QUOTE_BYTES, QUOTE_BYTES_OFF, {"T993", "T994", "T996", "T998"}),
    ("M3", "jm", OVER_CAP, OVER_CAP_OFF, {"T993", "T995", "T996"}),
    ("M5", "jm", TRUNC_CAP, TRUNC_CAP_OFF, {"T994", "T995"}),
    ("M6", "jm", PAIR, PAIR_OFF, {"T994", "T996"}),
    ("M7", "jm", ESCAPE, ESCAPE_OFF, {"T994", "T995", "T996"}),
    ("M8", "jm", SURROGATE, SURROGATE_OFF, {"T994"}),
    ("M9", "jm", COMMA, COMMA_OFF, {"T996"}),
    ("M10", "jm", UNDEFINED, UNDEFINED_OFF, {"T999"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.JsonByteMeterTests"],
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
                (RAWS / f"mut527_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 8" in out for _, out in restore_outs)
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
