"""§748 定向变异：桌面不装 agent-loop 时，真实 factory 判据必须红。

M121 不装 agent-loop 插件。

用法：python porting/scripts/mut_desktop_agent_factory.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SOURCE = REPO / "src/Dsh.Desktop.Host/DesktopHost.cs"
PROJECT = REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj"
EXE = REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0/Dsh.Desktop.Host.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

PREFIX = "Dsh.Desktop.Host.Tests.DesktopAgentLoopTests."
BY_FULL = {
    PREFIX + "T2546TheDesktopRegistersTheRealAgentFactory": "T2546",
}
FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+) \[FAIL\]", re.M)

ANCHOR = """        _ = await ctx.Plugin(AgentLoop.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal))
            .AwaitAsync().ConfigureAwait(false);"""
OFF = """        // 变异 M121：不装 agent-loop，注册表里没有真实 factory。"""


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
        if full in BY_FULL:
            result.add(BY_FULL[full])
            continue
        match = re.search(r"\.T(\d+)", full)
        result.add("T" + match.group(1) if match else full)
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
    if original.count(ANCHOR) != 1:
        print(f"ANCHOR expected 1 hit, got {original.count(ANCHOR)}")
        return 2

    try:
        write(original.replace(ANCHOR, OFF, 1), newline)
        build_code, build_out = build()
        if build_code != 0:
            print(f"BUILD-FAIL\n{build_out[-1200:]}")
            return 1
        run_code, output = run()
        (RAWS / "mut748_M121.log").write_text(output, encoding="utf-8")
        actual = reds(output)
        print(f"M121 run={run_code} actual={sorted(actual)}")
    finally:
        write(original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"Total:\s*30\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(restore_output[-800:])
    # 不装 agent-loop 是共同依赖：所有依赖桌面六件套的判据都该红，逐条写实。
    expected = {
        "T2368", "T2369", "T2375", "T2379", "T2380", "T2381", "T2382", "T2383",
        "T2386", "T2387", "T2392", "T2394", "T2396", "T2397", "T2398", "T2400",
        "T2402", "T2427", "T2439", "T2445", "T2461", "T2494", "T2545", "T2546",
    }
    ok = baseline_ok and actual == expected
    print(f"expected={sorted(expected)} actual={sorted(actual)} {'OK' if ok else 'NOT-DISCRIMINATING'}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
