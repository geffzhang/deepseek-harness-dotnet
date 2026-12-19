"""§784 定向变异：ACP configOptions 投影的四条边各有牙齿。

M245 id 丢 / M246 currentValue 丢 / M247 分组丢 / M248 session/new 不用工厂。

用法：python porting/scripts/mut_acp_config_options_wire.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
WIRE = REPO / "src/Dsh.Acp/AcpConfigOptionWire.cs"
BRIDGE = REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

ID = '            ["id"] = option.Id,'
ID_OFF = '            ["id"] = "private_option",  // 变异 M245'
CURRENT = '            ["currentValue"] = option.CurrentValue,'
CURRENT_OFF = '            ["currentValue"] = "",  // 变异 M246'
GROUPS = '                    ["group"] = group.Group,'
GROUPS_OFF = '                    ["group"] = "private",  // 变异 M247'
FACTORY = """                options = owned is not null && owned.ModelControl is not null
                    ? await owned.ConfigOptionsAsync().ConfigureAwait(false)
                    : configOptionsFactory is null
                        ? []
                        : await configOptionsFactory(sessionId).ConfigureAwait(false);
"""
FACTORY_OFF = """                options = Array.Empty<AcpConfigOption>();  // 变异 M248
"""

MUTATIONS = [
    ("M245", WIRE, ID, ID_OFF, { "Dsh.Acp.Tests.AcpProcessHostTests.AdapterTopologyChangePublishesCompleteConfigOptionsToTheActiveSession", "Dsh.Acp.Tests.AcpProcessHostTests.HostFactoryStillWinsOverProfileFallback", "Dsh.Acp.Tests.AcpProcessHostTests.ProfileRouteSeedsSessionNewConfigOptions", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeDropsAnAdapterMaterializedReasoningEffortFromThePersistedHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeRestoresTheRouteFromThePersistedRequestHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeWithoutAPersistedHeaderIgnoresTheInMemorySelectionSnapshot", "T259", "T260", "T261", "T263", "T267", "T303", "T347", "T348", "T350", "Dsh.Acp.Tests.AcpProcessHostTests.OwnedSessionConfigSurfaceRejectsSetConfigWhileClosing", "Dsh.Acp.Tests.AcpProcessHostTests.OwnedSessionPublishesTopologyChange", "Dsh.Acp.Tests.AcpSessionTests.TopologyChangedQueuesConfigUpdateBehindPendingOutput" }),
    ("M246", WIRE, CURRENT, CURRENT_OFF, { "Dsh.Acp.Tests.AcpProcessHostTests.ExplicitEmptyRouteStillSeedsSessionNewFromAgentOptions", "Dsh.Acp.Tests.AcpProcessHostTests.HostFactoryStillWinsOverProfileFallback", "Dsh.Acp.Tests.AcpProcessHostTests.ProfileRouteSeedsSessionNewConfigOptions", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeDropsAnAdapterMaterializedReasoningEffortFromThePersistedHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeRestoresTheRouteFromThePersistedRequestHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeWithoutAPersistedHeaderIgnoresTheInMemorySelectionSnapshot", "T259", "T263", "T303", "T305", "T347", "T348", "T350", "T377", "Dsh.Acp.Tests.AcpProcessHostTests.OwnedSessionConfigSurfaceRejectsSetConfigWhileClosing", "Dsh.Acp.Tests.AcpProcessHostTests.OwnedSessionPublishesTopologyChange", "Dsh.Acp.Tests.AcpSessionTests.TopologyChangedQueuesConfigUpdateBehindPendingOutput" }),
    ("M247", WIRE, GROUPS, GROUPS_OFF, { "Dsh.Acp.Tests.AcpProcessHostTests.AdapterTopologyChangePublishesCompleteConfigOptionsToTheActiveSession", "T259" }),
    ("M248", BRIDGE, FACTORY, FACTORY_OFF, { "Dsh.Acp.Tests.AcpProcessHostTests.ExplicitEmptyRouteStillSeedsSessionNewFromAgentOptions", "Dsh.Acp.Tests.AcpProcessHostTests.HostFactoryStillWinsOverProfileFallback", "Dsh.Acp.Tests.AcpProcessHostTests.ProfileRouteSeedsSessionNewConfigOptions", "T261", "T312", "T343", "T358", "Dsh.Acp.Tests.AcpProcessHostTests.OwnedSessionConfigSurfaceRejectsSetConfigWhileClosing" }),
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


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {path: read(path) for path in {entry[1] for entry in MUTATIONS}}
    for label, path, anchor, replacement, _ in MUTATIONS:
        if originals[path][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[path][0].count(anchor)} noop={anchor == replacement}")
            return 2

    rows = []
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut784_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"Total:\s*612\b", restore_output) is not None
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
