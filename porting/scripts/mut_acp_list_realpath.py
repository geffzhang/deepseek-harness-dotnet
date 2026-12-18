"""§793 定向变异：ACP list realPath 接缝的四条边各有牙齿。

M285 不传 realPath / M286 cwd 取错字段 / M287 回写 cwd 被改写 / M288 注入函数被忽略。

用法：python porting/scripts/mut_acp_list_realpath.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SOURCE = REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

PASS = """                var (page, nextCursor) = registry.ListWithCursor(
                    cwd, decodedCursor, realPath, pageSize: sessionListPageSize,
                    isLiveElsewhere: isLiveElsewhere,
                    persistedHeaders: persistedHeaders);
"""
PASS_OFF = """                var (page, nextCursor) = registry.ListWithCursor(  // 变异 M285
                    cwd, decodedCursor, null, pageSize: sessionListPageSize,
                    isLiveElsewhere: isLiveElsewhere,
                    persistedHeaders: persistedHeaders);
"""
CWD = '            var cwd = OptionalString(parameters, "cwd");'
CWD_OFF = '            var cwd = OptionalString(parameters, "cursor");  // 变异 M286'
RETURN = '                            ["cwd"] = entry.Cwd,'
RETURN_OFF = '                            ["cwd"] = realPath is null ? entry.Cwd : realPath(entry.Cwd),  // 变异 M287'
INJECT = """                var (page, nextCursor) = registry.ListWithCursor(
                    cwd, decodedCursor, realPath, pageSize: sessionListPageSize,
                    isLiveElsewhere: isLiveElsewhere,
                    persistedHeaders: persistedHeaders);
"""
INJECT_OFF = """                var (page, nextCursor) = registry.ListWithCursor(  // 变异 M288
                    cwd, decodedCursor, Path.GetFullPath, pageSize: sessionListPageSize,
                    isLiveElsewhere: isLiveElsewhere,
                    persistedHeaders: persistedHeaders);
"""

MUTATIONS = [
    ("M285", SOURCE, PASS, PASS_OFF, { "T295", "T296" }),
    ("M286", SOURCE, CWD, CWD_OFF, { "T297", "T352", "T354", "Dsh.Acp.Tests.AcpSessionListPersistenceTests.ColdContextListFiltersPersistedHeadersAndPaginates", "Dsh.Acp.Tests.AcpSessionListPersistenceTests.ListReadsInjectedPersistedHeadersAfterValidatingRequest" }),
    ("M287", SOURCE, RETURN, RETURN_OFF, { "T298" }),
    ("M288", SOURCE, INJECT, INJECT_OFF, { "T295", "T296" }),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    result = set()
    for full in FAIL_RE.findall(output):
        m = re.search(r"\.T(\d+)", full)
        result.add("T" + m.group(1) if m else full)
    return result


def read() -> tuple[str, str]:
    with SOURCE.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def write(text: str, newline: str) -> None:
    with SOURCE.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    original, newline = read()
    for label, _, anchor, replacement, _ in MUTATIONS:
        if original.count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={original.count(anchor)} noop={anchor == replacement}")
            return 2

    rows = []
    try:
        for label, _, anchor, replacement, expected in MUTATIONS:
            write(original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut793_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(original, newline)
    finally:
        write(original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"Total:\s*512\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(restore_output[-800:])

    ok = baseline_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(f"{label}: {verdict} missed={sorted(expected-actual)} extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={baseline_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
