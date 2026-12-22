r"""§1114 变异：会话表本体 + sessionCreations 并发合并与失败重试。

判据：Dsh.Sdk.Tests 本刀新增的 5 条（SdkSessionCoordinatorTests）。
按用户口径只实跑本脚本必要子集，其余既有 SDK 脚本未跑单列。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SRC = REPO / "src/Dsh.Sdk"
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")

TARGETS = {
    "sdk": (
        REPO / "test/Dsh.Sdk.Tests/Dsh.Sdk.Tests.csproj",
        "Dsh.Sdk.Tests",
        None,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


SUITE = "SdkSessionCoordinatorTests"
COALESCE = f"{SUITE}.ConcurrentCreationsForTheSameIdShareOneTaskAndOneRecord"
RETRY = f"{SUITE}.AFailedCreationIsClearedFromThePendingTableAndRetried"
DISTINCT = f"{SUITE}.DistinctIdsDoNotShareCreationTasks"
SETTLE = f"{SUITE}.WaitingForCreationsSettlesAllOfThemAndTakingRecordsEmptiesTheTable"
ATTACH = f"{SUITE}.AttachingTheSameContextTwiceReturnsTheSameTable"

SOURCE = SRC / "SdkSessionCoordinator.cs"

# A：去掉「在建表」那一格，同一 id 的第二次调用会另开一次创建。
PENDING_LOOKUP = """            if (_creations.TryGetValue(sessionId, out var pending))
            {
                return pending;
            }
"""
PENDING_LOOKUP_REMOVED = """            // MUTATION: coalescing branch removed
"""

# B：失败（与成功）都不清在建表 —— 一条失败会焊死那个 id。
CLEAR_PENDING = """            lock (_gate)
            {
                _creations.Remove(sessionId);
            }
"""
CLEAR_PENDING_REMOVED = """            // MUTATION: pending table not cleared
"""

# C：TakeRecords 不清建成表 —— shutdown 拿出记录后表仍在场。
TAKE_CLEAR = """            var records = _sessions.Values.ToArray();
            _sessions.Clear();
            return records;
"""
TAKE_CLEAR_REMOVED = """            var records = _sessions.Values.ToArray();
            // MUTATION: sessions table not cleared
            return records;
"""

# B 的红集按实测定稿：不清在建表会让所有断言 PendingCount==0 的判据一起红
# （同因 collateral）；SETTLE 那条自己调 WaitForCreationsAsync 会清表，所以不红。
MUTATIONS = [
    ("M1114-A", SOURCE, PENDING_LOOKUP, PENDING_LOOKUP_REMOVED, {COALESCE}),
    ("M1114-B", SOURCE, CLEAR_PENDING, CLEAR_PENDING_REMOVED, {RETRY, COALESCE, DISTINCT}),
    ("M1114-C", SOURCE, TAKE_CLEAR, TAKE_CLEAR_REMOVED, {SETTLE}),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def build(target: str) -> tuple[int, str]:
    project, _, _ = TARGETS[target]
    cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(
        cmd, cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run(target: str) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(exe_of(target))], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=180,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(target: str, output: str) -> set[str]:
    _, name, _ = TARGETS[target]
    prefix = f"{name}."
    result = set()
    for full in FAIL_RE.findall(output):
        found = full[len(prefix):] if full.startswith(prefix) else full
        result.add(found)
    return result


def total_of(output: str) -> int | None:
    m = re.search(r"Total:\s*(\d+),", output)
    return int(m.group(1)) if m else None


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        raw = handle.read()
    newline = "\r\n" if "\r\n" in raw else "\n"
    return raw.replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {p: read(p) for p in {entry[1] for entry in MUTATIONS}}
    for label, src, anchor, replacement, _ in MUTATIONS:
        if originals[src][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[src][0].count(anchor)} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build("sdk")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("sdk")
                (LOGDIR / f"mut1114_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("sdk", output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build("sdk")
    run_code, output = run("sdk") if restore_code == 0 else (1, "")
    baseline_total = total_of(output)
    baseline_ok = restore_code == 0 and run_code == 0 and not reds("sdk", output)
    print(f"RESTORE sdk build={restore_code} run={run_code} baseline_ok={baseline_ok} total={baseline_total}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(output[-800:])
    restore_ok = baseline_ok

    ok = restore_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(
            f"{label}: {verdict} missed={sorted(expected-actual)} "
            f"extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}"
        )
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
