"""§726 定向变异：working_directory 工具三条真分支各有牙齿。

M57 去无主体闸门 / M58 省略 cd 时不走 ensure 接缝 / M59 不投通知。

用法：python porting/scripts/mut_working_directory_tool.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCE = REPO / "src/Dsh.Tools.Fs/WorkingDirectoryToolDefinition.cs"
PROJECT = REPO / "test/Dsh.Tools.Fs.Tests/Dsh.Tools.Fs.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Fs.Tests/bin/Debug/net11.0/Dsh.Tools.Fs.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

PREFIX = "Dsh.Tools.Fs.Tests.WorkingDirectoryToolTests."
TESTS = {
    "T2435": PREFIX + "T2435TheToolHasOneOptionalParameter",
    "T2436": PREFIX + "T2436ACallWithoutAnAgentFailsLoudly",
    "T2437": PREFIX + "T2437OmittingCdUsesTheEnsureSeamWithTheSameAgentAndSignal",
    "T2438": PREFIX + "T2438PassingCdCommitsAndNotifiesThroughTheSeams",
}
BY_FULL = {name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Tools\.Fs\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

AGENT_GATE = """                var agent = runCtx.Execution.Agent
                    ?? throw new InvalidOperationException("working_directory requires an agent Session");"""
AGENT_GATE_OFF = """                var agent = runCtx.Execution.Agent ?? new object();  // 变异 M57"""
ENSURE_BRANCH = """                if (cd is null)
                {
                    var seam = ctx.Get<IWorkingDirectorySeam>(ToolRuntime.WorkingDirectorySeamName, strict: false)
                        ?? throw new InvalidOperationException(
                            "working_directory requires a workingDirectory seam");
                    var cwd = await seam.EnsureAsync(agent, signal).ConfigureAwait(false);
                    return new Dictionary<string, object?>(StringComparer.Ordinal) { ["cwd"] = cwd };
                }
"""
ENSURE_BRANCH_OFF = """                if (cd is null)
                {
                    // 变异 M58：只读投影，不走 ensure 接缝。
                    var cwd = directories.Get(session);
                    return new Dictionary<string, object?>(StringComparer.Ordinal) { ["cwd"] = cwd };
                }
"""
NOTIFY = "                    notice is null ? null : text => notice.Notify(agent, text),"
NOTIFY_OFF = "                    null,  // 变异 M59：不投通知"

MUTATIONS: list[tuple[str, str, str, set[str]]] = [
    ("M57", AGENT_GATE, AGENT_GATE_OFF, {"T2436"}),
    ("M58", ENSURE_BRANCH, ENSURE_BRANCH_OFF, {"T2437"}),
    ("M59", NOTIFY, NOTIFY_OFF, {"T2438"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(output)}


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read()


def write(path: Path, text: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text)


def main() -> int:
    original = read(SOURCE)
    problems = 0
    for label, anchor, replacement, _ in MUTATIONS:
        count = original.count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, anchor, replacement, expected in MUTATIONS:
            write(SOURCE, original.replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1500:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut726_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}")
            finally:
                write(SOURCE, original)
    finally:
        write(SOURCE, original)

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"(?:Total:|总计:)\s*73\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-1000:])
        print(restore_output[-1000:])

    print("\n=== VERDICT TABLE ===")
    all_ok = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_ok &= ok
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
        f"{'ALL DISCRIMINATING' if all_ok else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_ok and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
