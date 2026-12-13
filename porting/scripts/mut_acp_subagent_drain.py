"""§1041 定向变异：continuable subagent drain 三条判据各有牙齿。

M2191 drain 移到 owned 会话 teardown 之后 / M2192 drain 移到取消 own prompt 之前 /
M2193 drain 失败改为重抛（跳过 owned 会话收口）。

用法：python porting/scripts/mut_acp_subagent_drain.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
HOST = REPO / "src/Dsh.Acp/AcpBridgeHost.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

DRAIN_BLOCK = """        // continuable subagent 森林比拥有它的 session 更长寿：先排空 descendant，
        // 再 dispose 那些 session。排空失败只记告警，不能卡住 owned 会话收口。
        if (_descendantDrainer is not null)
        {
            var owned = Sessions.ActiveSessionIds();
            try
            {
                await _descendantDrainer(owned).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                SubagentDrainWarning =
                    $"{AcpTeardownFailures.SubagentDrainFailurePrefix}: {error.Message}";
            }
        }
"""
CANCEL = "        await _registration.Cancellations.CancelAllAndWaitAsync().ConfigureAwait(false);"
WHENALL = "        await Task.WhenAll(disposals).ConfigureAwait(false);"
TOSS = """                SubagentDrainWarning =
                    $"{AcpTeardownFailures.SubagentDrainFailurePrefix}: {error.Message}";"""
ABORT = """                SubagentDrainWarning =
                    $"{AcpTeardownFailures.SubagentDrainFailurePrefix}: {error.Message}";
                throw new InvalidOperationException("mutant abort owned teardown");  // 变异 M2193"""


def move_after(text: str, block: str, anchor: str) -> str:
    without = text.replace(block + "\n", "", 1)
    return without.replace(anchor, anchor + "\n" + block, 1)


def move_before(text: str, block: str, anchor: str) -> str:
    without = text.replace(block + "\n", "", 1)
    return without.replace(anchor, block + "\n" + anchor, 1)


def toss_to_throw(text: str) -> str:
    return text.replace(TOSS, ABORT, 1)


MUTATIONS = [
    ("M2191", lambda s: move_after(s, DRAIN_BLOCK, WHENALL), {"T413"}),
    ("M2192", lambda s: move_before(s, DRAIN_BLOCK, CANCEL), {"T414"}),
    ("M2193", toss_to_throw, {"T415"}),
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
            [str(EXE)],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
        return proc.returncode, proc.stdout + proc.stderr
    except subprocess.TimeoutExpired as error:
        return -1, (error.stdout or "") + (error.stderr or "")


def reds(output: str) -> set[str]:
    found = set()
    for full in FAIL_RE.findall(output):
        match = re.search(r"T\d+", full)
        if match:
            found.add(match.group(0))
    return found


def read(path: Path) -> tuple[str, str]:
    raw = path.read_bytes()
    return raw.decode("utf-8"), "\r\n" if b"\r\n" in raw else "\n"


def write(path: Path, text: str, newline: str) -> None:
    path.write_bytes(text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8"))


def main() -> int:
    original, newline = read(HOST)
    if original.count(DRAIN_BLOCK) != 1 or original.count(TOSS) != 1:
        print(f"ANCHOR drain={original.count(DRAIN_BLOCK)} toss={original.count(TOSS)}")
        return 2

    rows = []
    try:
        for label, transform, expected in MUTATIONS:
            mutated = transform(original)
            if mutated == original:
                rows.append((label, expected, set(), "NOOP"))
                print(f"{label} NOOP")
                continue
            write(HOST, mutated, newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "INVALID_BUILD"))
                    print(f"{label} INVALID_BUILD\n{out[-1200:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1041_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = "TIMEOUT" if run_code < 0 else "RED" if actual else "FAKE_GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(HOST, original, newline)
    finally:
        write(HOST, original, newline)

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0
        and run_code == 0
        and "Total: 368, Errors: 0, Failed: 0" in output
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-1200:])
        print(output[-1200:])

    ok = baseline_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and actual == expected
        ok &= good
        print(
            f"{label}: {verdict} missed={sorted(expected - actual)} "
            f"extra={sorted(actual - expected)} {'OK' if good else 'NOT-DISCRIMINATING'}"
        )
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
