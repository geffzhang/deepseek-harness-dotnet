"""§774 定向变异：ACP 简单 handler 接线的四条边各有牙齿。

M205 new 没真创建 / M206 close 没真关 / M207 参数错被压成 internal / M208 list 丢 sessions。

用法：python porting/scripts/mut_acp_bridge_handlers.py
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

CREATE = "                sessionId = registry.Create(cwd);"
CREATE_OFF = '                sessionId = "fake";  // 变异 M205'
CLOSE = (
    "                await closings.CloseAsync(sessionId, async id =>\n"
    "                {\n"
    "                    try\n"
    "                    {\n"
    "                        if (closeFlusher is not null) await closeFlusher(id).ConfigureAwait(false);\n"
    "                    }\n"
    "                    finally\n"
    "                    {\n"
    "                        await DisposeOwnedAsync(ownedSessions, id).ConfigureAwait(false);\n"
    "                    }\n"
    "                }).ConfigureAwait(false);"
)
CLOSE_OFF = "                GC.KeepAlive(sessionId);  // 变异 M206"
NEW_ERR = """            catch (ArgumentException error)
            {
                throw AcpProtocolError.InvalidParams(error.Message);
"""
NEW_ERR_OFF = """            catch (ArgumentException error)
            {
                throw AcpProtocolError.Internal(error.Message);  // 变异 M207
"""
SESSIONS = """                    ["sessions"] = new JsonArray(
                        page.Select(entry => (JsonNode?)new JsonObject
                        {
                            ["sessionId"] = entry.SessionId,
                            ["cwd"] = entry.Cwd,
                        }).ToArray()),
"""
SESSIONS_OFF = '                    ["sessions"] = (JsonNode?)null,  // 变异 M208\n'

MUTATIONS = [
    ("M205", CREATE, CREATE_OFF, {"Dsh.Acp.Tests.AcpCliHostTests.CliHostSessionCloseDisposesTheOwnedAgent", "Dsh.Acp.Tests.AcpLiveSelectionTests.SetConfigOptionChangesTheNextPromptRouteOfTheSameSession", "Dsh.Acp.Tests.AcpLiveSelectionTests.SwitchingOneSessionDoesNotMoveAnotherSessionsRoute", "T221", "T222", "T226", "T227", "T234", "T237", "T238", "T239", "T242", "T243", "T244", "T2591", "T2592", "T2593", "T263", "T264", "T265", "T266", "T267", "T268", "T269", "T275", "T276", "T278", "T279", "T281", "T282", "T283", "T285", "T286", "T287", "T289", "T291", "T292", "T293", "T295", "T296", "T298", "T299", "T301", "T302", "T311", "T312", "T313", "T314", "T315", "T316", "T318", "T319", "T320", "T321", "T322", "T323", "T324", "T325", "T326", "T327", "T328", "T329", "T331", "T332", "T333", "T337", "T338", "T341", "T344", "T345", "T346", "T347", "T348", "T349", "T350", "T351", "T355", "T357", "T358", "T361", "T362", "T363", "T373", "T374", "T375", "T376", "T377", "T378", "T379", "T380", "T381", "T386", "T390", "T395", "T398", "T399", "T400", "T401", "T402", "T403", "T404", "T409", "T410", "T412", "T413", "T414", "T415", "T416", "T417", "T418", "T419", "T420", "T421", "Dsh.Acp.Tests.AcpResumeEndToEndTests.CliHostCloseThenResumeRestoresFromTheRealBackend", "Dsh.Acp.Tests.AcpResumeEndToEndTests.ColdContextResumeReadsTheHeaderFromTheRealPersistenceBackend" }),
    ("M206", CLOSE, CLOSE_OFF, {"Dsh.Acp.Tests.AcpCliHostTests.CliHostSessionCloseDisposesTheOwnedAgent", "Dsh.Acp.Tests.AcpProcessHostTests.ProfileConfiguredPageSizeIsUsedBySessionListOnTheWire", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeDropsAnAdapterMaterializedReasoningEffortFromThePersistedHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeRestoresTheRouteFromThePersistedRequestHeader", "Dsh.Acp.Tests.AcpProcessHostTests.ResumeWithoutAPersistedHeaderIgnoresTheInMemorySelectionSnapshot", "T222", "T225", "T234", "T238", "T239", "T267", "T268", "T291", "T292", "T293", "T295", "T296", "T298", "T299", "T302", "T316", "T331", "T332", "T333", "T337", "T341", "T344", "T346", "T347", "T348", "T349", "T350", "T358", "T361", "T362", "T363", "T386", "T390", "T395", "Dsh.Acp.Tests.AcpProcessHostTests.SessionResumeHandsProfileAgentOptionsToResumer", "Dsh.Acp.Tests.AcpProcessHostTests.SessionResumeHandsTheRestoredSelectionRefToResumer", "Dsh.Acp.Tests.AcpResumeEndToEndTests.CliHostCloseThenResumeRestoresFromTheRealBackend", "Dsh.Acp.Tests.AcpResumeEndToEndTests.ColdContextResumeReadsTheHeaderFromTheRealPersistenceBackend" }),
    ("M207", NEW_ERR, NEW_ERR_OFF, { "T223", "T405", "T406" }),
    ("M208", SESSIONS, SESSIONS_OFF, { "Dsh.Acp.Tests.AcpProcessHostTests.ProfileConfiguredPageSizeIsUsedBySessionListOnTheWire", "T222", "T293", "T295", "T296", "T298", "T316", "T331", "T333", "T334", "T335", "T337", "T343", "T344", "T346", "T351", "T354", "T361", "T364", "T387" }),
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
                (LOGDIR / f"mut774_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"Total:\s*507\b", restore_output) is not None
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
