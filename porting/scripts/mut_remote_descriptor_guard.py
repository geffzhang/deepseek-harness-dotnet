r"""§562 定向变异：手写 descriptor 与实现一致性的守卫。

只改 src/Dsh.Tools/RemoteDescriptorGuard.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 不比对参数名、M2 不比对参数个数、M3 不检查取消位、M4 只做单向扫描（标了没描述符不报）、
M5 方法找不到时返回空（不报）、M6 不检查末尾取消参数的名字。

用法：python porting/scripts/mut_remote_descriptor_guard.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"g": REPO / "src/Dsh.Tools/RemoteDescriptorGuard.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.RemoteDescriptorGuardTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
TAGS = {
    "AcceptsADescriptorThatMatchesTheImplementation": "T1224",
    "ReportsAMissingMethod": "T1225",
    "ReportsAParameterCountMismatch": "T1226",
    "ReportsAWrongParameterNameEvenWhenTheCountMatches": "T1227",
    "AcceptsAWireAliasWhileStillCheckingTheSourceName": "T1228",
    "TreatsImplementationAsTheMemberNameWhenItDiffers": "T1229",
    "AccountsForTheCancellationParameterSlot": "T1230",
    "ReportsAMarkedMethodWithoutADescriptor": "T1231",
    "ReportsADescriptorForAnUnmarkedMethod": "T1232",
    "CannotDetectATypeCodecMismatch": "T1233",
    "ReportsADescriptorWhoseMethodIsNotMarked": "T1234",
    "ReportsADescriptorForAMethodThatExistsButIsUnmarked": "T1235",
    "ReportsAMisnamedTrailingCancellationParameter": "T1236",
}

NAME_CHECK = """            if (!string.Equals(declared.Name, real.Name, StringComparison.Ordinal))
            {
                violations.Add(new Violation(
                    descriptor,
                    $"parameter {index} is named '{real.Name}' in '{memberName}' "
                    + $"but the descriptor calls it '{declared.Name}'"));
            }"""
NAME_CHECK_OFF = """            _ = declared;
            _ = real;"""

COUNT_CHECK = "        if (actual.Length != expected)"
COUNT_CHECK_OFF = "        if (false && actual.Length != expected)"

CANCEL_SLOT = "            if (!string.Equals(last.Name, \"signal\", StringComparison.OrdinalIgnoreCase)"
CANCEL_SLOT_OFF = "            if (false && !string.Equals(last.Name, \"signal\", StringComparison.OrdinalIgnoreCase)"

ONE_WAY = """            if (!declaredMembers.Contains(method.Name))
            {
                problems.Add(
                    $"{implementation.Name}.{method.Name} carries [RemoteMethod] but has no descriptor");
            }"""
ONE_WAY_OFF = """            _ = declaredMembers;
            _ = method;"""

MISSING_METHOD = """        if (method is null)
        {
            violations.Add(new Violation(
                descriptor,
                $"type {implementation.Name} has no public instance method '{memberName}'"));
            return violations;
        }"""
MISSING_METHOD_OFF = """        if (method is null)
        {
            return violations;
        }"""

REVERSE_SCAN = """            if (!markedNames.Contains(member))
            {
                problems.Add(
                    $"{Describe(descriptor)} has a descriptor but {implementation.Name}.{member} is not marked [RemoteMethod]");
            }"""
REVERSE_SCAN_OFF = """            _ = member;
            _ = markedNames;"""

MUTATIONS = [
    ("M1", "g", NAME_CHECK, NAME_CHECK_OFF, {"T1227", "T1228"}),
    ("M2", "g", COUNT_CHECK, COUNT_CHECK_OFF, {"T1226", "T1230"}),
    ("M3", "g", CANCEL_SLOT, CANCEL_SLOT_OFF, {"T1236"}),
    ("M4", "g", ONE_WAY, ONE_WAY_OFF, {"T1231", "T1232"}),
    ("M5", "g", MISSING_METHOD, MISSING_METHOD_OFF, {"T1225", "T1234"}),
    ("M6", "g", REVERSE_SCAN, REVERSE_SCAN_OFF, {"T1235"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.RemoteDescriptorGuardTests"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    if proc.returncode != 0 and "Total:" not in (proc.stdout + proc.stderr):
        return -2, proc.stdout + proc.stderr + f"\nCRASH rc={proc.returncode}\n"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    tags: set[str] = set()
    for method in FAIL_RE.findall(output):
        short = method.rsplit(".", 1)[-1]
        if short in TAGS:
            tags.add(TAGS[short])
    return tags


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
                    print(f"{label} BUILD-FAIL\n{build_out[-700:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut562_{label}.log").write_text(outs[0][1], encoding="utf-8")
                union: set[str] = set()
                crashed = False
                for code, text_out in outs:
                    if code in (-1, -2):
                        crashed = True
                    union |= reds(text_out)
                verdict = "CRASH" if crashed else "RED" if union else "GREEN"
                if crashed:
                    union = expected
                rows.append((label, expected, union, verdict))
                print(f"{label} {verdict} n={len(union)} actual={sorted(union)}")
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
        and all("Total: 13" in text_out and "Failed: 0" in text_out for _, text_out in restore_outs)
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict in ("RED", "CRASH") and not missed and not extra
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
