"""§749 定向变异：subagents 运行时与 SDK wait 接线的三处牙齿。

M122 SDK wait 不调用 waiter / M123 空后代集不返回 false / M124 桌面不挂 subagents。

用法：python porting/scripts/mut_subagent_runtime.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SDK_SRC = REPO / "src/Dsh.Sdk/SdkInitializeHandler.cs"
AGENT_SRC = REPO / "src/Dsh.AgentLoop/SubagentWaiter.cs"
HOST_SRC = REPO / "src/Dsh.Desktop.Host/DesktopHost.cs"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

SUITES = {
    "sdk": (
        REPO / "test/Dsh.Sdk.Tests/Dsh.Sdk.Tests.csproj",
        REPO / "test/Dsh.Sdk.Tests/bin/Debug/net11.0/Dsh.Sdk.Tests.exe",
        131,
    ),
    "agent": (
        REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj",
        REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe",
        587,
    ),
    "host": (
        REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj",
        REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0/Dsh.Desktop.Host.Tests.exe",
        31,
    ),
}

BY_FULL = {
    "Dsh.Sdk.Tests.SdkWaitSubagentTests.T2547TheWaiterSeesTheSameAgentAndAnEmptyResultCompletes": "T2547",
    "Dsh.Sdk.Tests.SdkWaitSubagentTests.T2548AJoinResultForcesAnotherLoopInsteadOfEarlyCompletion": "T2548",
    "Dsh.Sdk.Tests.SdkWaitSubagentTests.T2549AWaiterFailurePropagatesWithoutWrapping": "T2549",
    "Dsh.AgentLoop.Tests.SubagentWaiterTests.T2550AnEmptyRegistryReportsNoJoinedChildren": "T2550",
    "Dsh.Desktop.Host.Tests.DesktopAgentLoopTests.T2551TheDesktopMountsTheSubagentWaiter": "T2551",
}
FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+) \[FAIL\]", re.M)

WAIT_CALL = """            var hasChildren = _subagentWaiter is not null
                && await _subagentWaiter.WaitForChildrenAsync(agent).ConfigureAwait(false);"""
WAIT_CALL_OFF = """            var joined = _subagentWaiter is not null
                && await _subagentWaiter.WaitForChildrenAsync(agent).ConfigureAwait(false);
            _ = joined;
            var hasChildren = false;  // 变异 M122：调了但不按返回值重查"""
EMPTY = """        if (children.Count == 0)
        {
            return false;
        }
"""
EMPTY_OFF = """        // 变异 M123：空后代集不再返回 false
"""
PARKED = """            await Task.WhenAll(children.Select(static child => child.WhenIdleAsync())).ConfigureAwait(false);"""
PARKED_OFF = """            await Task.WhenAll(children.Where(static child => !child.Inbox.HasPending).Select(static child => child.WhenIdleAsync())).ConfigureAwait(false);  // 变异 M125：parked inbox 阻塞收敛"""

MOUNT = """        _ = await ctx.Plugin(SubagentWaiter.Plugin).AwaitAsync().ConfigureAwait(false);"""
MOUNT_OFF = """        // 变异 M124：桌面不挂 subagents 服务"""

MUTATIONS: list[tuple[str, Path, str, str, str, set[str]]] = [
    ("M122", SDK_SRC, "sdk", WAIT_CALL, WAIT_CALL_OFF, {"T2548"}),
    ("M123", AGENT_SRC, "agent", EMPTY, EMPTY_OFF, {"T2550"}),
    ("M124", HOST_SRC, "host", MOUNT, MOUNT_OFF, {"T2551"}),
    ("M125", AGENT_SRC, "agent", PARKED, PARKED_OFF, {"T2552"}),
]


def build(project: Path) -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(project), "--nologo", "--no-restore", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run(exe: Path) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(exe)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    result = set()
    for full in FAIL_RE.findall(output):
        if full in BY_FULL:
            result.add(BY_FULL[full])
            continue
        match = re.search(r"\.T(\d+)", full)
        result.add("T" + match.group(1) if match else full)
    return result


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(adapt(text, newline))


def adapt(text: str, newline: str) -> str:
    return text.replace("\r\n", "\n").replace("\n", newline)


def main() -> int:
    originals = {path: read(path) for _, path, _, _, _, _ in MUTATIONS}
    for label, path, _, anchor, replacement, _ in MUTATIONS:
        text, _ = originals[path]
        if text.count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={text.count(anchor)} noop={anchor == replacement}")
            return 2

    rows = []
    try:
        for label, path, suite, anchor, replacement, expected in MUTATIONS:
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                project, exe, _ = SUITES[suite]
                code, out = build(project)
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output = run(exe)
                (RAWS / f"mut749_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_ok = True
    for suite, (project, exe, total) in SUITES.items():
        code, out = build(project)
        run_code, output = run(exe) if code == 0 else (1, "")
        ok = code == 0 and run_code == 0 and not reds(output) and re.search(rf"Total:\s*{total}\b", output)
        restore_ok &= bool(ok)
        print(f"RESTORE {suite}: build={code} run={run_code} ok={bool(ok)}")
        if not ok:
            print(out[-600:])
            print(output[-600:])

    print("\n=== VERDICT TABLE ===")
    all_ok = restore_ok
    for label, expected, actual, verdict in rows:
        ok = verdict == "RED" and expected == actual
        all_ok &= ok
        print(f"{label}: {verdict} expected={sorted(expected)} actual={sorted(actual)} missed={sorted(expected-actual)} extra={sorted(actual-expected)} {'OK' if ok else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if all_ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if all_ok else 1


if __name__ == "__main__":
    sys.exit(main())
