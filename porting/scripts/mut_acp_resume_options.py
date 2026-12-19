"""§786 定向变异：ACP resume 回显的四条边各有牙齿。

M257 永远不执行 / M258 不调用工厂 / M259 丢回显 / M260 入口门被摘。

用法：python porting/scripts/mut_acp_resume_options.py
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

GUARD = """            if (configOptionsFactory is null && modelControlFactory is null)
            {
                throw AcpProtocolError.Internal("session/resume execution is not implemented");
"""
GUARD_OFF = """            if (configOptionsFactory is null && modelControlFactory is null || DateTime.UtcNow.Ticks > 0)  // 变异 M257：永远不执行
            {
                throw AcpProtocolError.Internal("session/resume execution is not implemented");
"""
CALL = """                options = ownedResume is not null && ownedResume.ModelControl is not null
                    ? await ownedResume.ConfigOptionsAsync().ConfigureAwait(false)
                    : control is not null
                        ? await control.OptionsAsync().ConfigureAwait(false)
                        : await configOptionsFactory!(sessionId).ConfigureAwait(false);
"""
CALL_OFF = """                options = Array.Empty<AcpConfigOption>();  // 变异 M258
"""
RESULT = """            registry.EndResume(sessionId, activated: true);
            return (JsonNode?)new JsonObject
            {
                ["configOptions"] = AcpConfigOptionWire.ToJsonArray(options),
"""
RESULT_OFF = """            registry.EndResume(sessionId, activated: true);
            return (JsonNode?)new JsonObject
            {
                ["configOptions"] = new JsonArray(),  // 变异 M259
"""
GATE = """            await AcpResumeRequestGate.AdmitAsync(
                registry, parameters, realPath, isLiveElsewhere, persistedHeaderStat, cancellationToken)
                .ConfigureAwait(false);"""
GATE_OFF = "            // 变异 M260：不查 resume 入口门"

T_COLD_OK = "Dsh.Acp.Tests.AcpResumeEndToEndTests.ColdContextResumeReadsTheHeaderFromTheRealPersistenceBackend"
T_COLD_REJECT = "Dsh.Acp.Tests.AcpResumeEndToEndTests.ColdContextResumeGateRejectsNonResumablePersistedHeaders"

MUTATIONS = [
    ("M257", GUARD, GUARD_OFF, { "Dsh.Acp.Tests.AcpProcessHostTests.ResumeDropsAnAdapterMaterializedReasoningEffortFromThePersistedHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeRestoresTheRouteFromThePersistedRequestHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeWithoutAPersistedHeaderIgnoresTheInMemorySelectionSnapshot", "T267", "T299", "T302", "T316", "T331", "T332", "T333", "T334", "T337", "T341", "T344", "T345", "T347", "T348", "T349", "T350", "T362", "T386", "T390", "T395", "T404" , "Dsh.Acp.Tests.AcpProcessHostTests.SessionResumeHandsProfileAgentOptionsToResumer", "Dsh.Acp.Tests.AcpProcessHostTests.SessionResumeHandsTheRestoredSelectionRefToResumer", "Dsh.Acp.Tests.AcpResumeEndToEndTests.CliHostCloseThenResumeRestoresFromTheRealBackend", T_COLD_OK, "Dsh.Acp.Tests.AcpSessionListPersistenceTests.ColdContextListsPersistedSessionsFromTheRealBackend" }),
    ("M258", CALL, CALL_OFF, { "Dsh.Acp.Tests.AcpProcessHostTests.ResumeDropsAnAdapterMaterializedReasoningEffortFromThePersistedHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeRestoresTheRouteFromThePersistedRequestHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeWithoutAPersistedHeaderIgnoresTheInMemorySelectionSnapshot", "T267", "T331", "T332", "T333", "T344", "T347", "T348", "T350", "T358", T_COLD_OK }),
    ("M259", RESULT, RESULT_OFF, { "Dsh.Acp.Tests.AcpProcessHostTests.ResumeDropsAnAdapterMaterializedReasoningEffortFromThePersistedHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeRestoresTheRouteFromThePersistedRequestHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeWithoutAPersistedHeaderIgnoresTheInMemorySelectionSnapshot", "T267", "T347", "T348", "T350", T_COLD_OK }),
    ("M260", GATE, GATE_OFF, { "T237", "T239", "T240", "T270", "T300", "T336", "T339", "T340", "T342", "T353", "T408", T_COLD_OK, T_COLD_REJECT, "Dsh.Acp.Tests.AcpProcessHostTests.LiveSessionOutsideTheBridgeIsExcludedFromListAndResume", "Dsh.Acp.Tests.AcpSessionListPersistenceTests.ColdContextListsPersistedSessionsFromTheRealBackend" }),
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
    for label, anchor, replacement, _ in MUTATIONS:
        if original.count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={original.count(anchor)} noop={anchor == replacement}")
            return 2

    rows = []
    try:
        for label, anchor, replacement, expected in MUTATIONS:
            write(original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut786_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"Total:\s*571\b", restore_output) is not None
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
