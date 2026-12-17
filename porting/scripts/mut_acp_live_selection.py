r"""§1075 定向变异：会话级可变选择合一（控制器 SelectionRef 与 agent 作用域同一份 ref）。

判据：Dsh.Acp.Tests 502 条中的 7 条 §1075 判据（另含受同一因影响的既有判据）：

  T_LIVE_CHANGE   AcpLiveSelectionTests.SetConfigOptionChangesTheNextPromptRouteOfTheSameSession
  T_LIVE_ISO      AcpLiveSelectionTests.SwitchingOneSessionDoesNotMoveAnotherSessionsRoute
  T_REF_TURN      AcpTurnOverrideTests.InstalledSelectionRefTracksPinReleaseAndSelectedWrites
  T_REF_SET       AcpModelSetTests.ASelectedChangeReachesTheInstalledSelectionRef
  T_SHARED        AcpSessionTests.SharedSelectionRefIsInstalledAndDrivesTheNextRequest
  T_HANDOFF_NEW   AcpProcessHostTests.SessionNewHandsTheControllerSelectionRefToCreator
  T_HANDOFF_RESUME AcpProcessHostTests.SessionResumeHandsTheRestoredSelectionRefToResumer

  M1075-A 构造器不同步初始选择到 ref → 装配读取的 ref 丢初始路由。
  M1075-B PinTurn 不把钉住路由写进 ref → 钉住期间装配仍读 selected。
  M1075-C ReleaseTurn 不把 selected 恢复进 ref → 释放后装配残留旧钉住路由。
  M1075-D SetSelected 不同步进 ref → set_config_option 改选后下一回合仍读旧路由。
  M1075-E AcpSession 忽略传入的共享 ref（按 agentOptions 另造） → 共享联动断链。
  M1075-F handler session/new 不把控制器的 SelectionRef 交给创建工厂 → 装配连的是另一份 ref。
  M1075-G handler session/resume 不把控制器的 SelectionRef 交给恢复工厂 → 恢复工厂拿到 null。
  M1075-H ProcessHost 默认工厂不按 sessionId 缓存（每次 new 控制器） → set 与下一回合不同实例。
  M1075-I ProcessHost 默认工厂全局共享一个控制器（忽略 sessionId） → 跨会话串路由。
  M1075-J WireFactory create 丢弃共享选择（传 null） → 组合期 setup 装不上控制器 ref。
  M1075-K WireFactory resume 丢弃共享选择 → 无 resume 端到端判据覆盖（§1072/§1074 同因），不列。

用法：python porting/scripts/mut_acp_live_selection.py [M1075-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
MODEL = REPO / "src/Dsh.Acp/AcpModelControl.cs"
SESSION = REPO / "src/Dsh.Acp/AcpSession.cs"
HANDLERS = REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs"
HOST = REPO / "src/Dsh.Acp/AcpProcessHost.cs"
CLIHOST = REPO / "src/Dsh.Acp/AcpCliHost.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"

T_LIVE_CHANGE = "AcpLiveSelectionTests.SetConfigOptionChangesTheNextPromptRouteOfTheSameSession"
T_LIVE_ISO = "AcpLiveSelectionTests.SwitchingOneSessionDoesNotMoveAnotherSessionsRoute"
T_REF_TURN = "AcpTurnOverrideTests.InstalledSelectionRefTracksPinReleaseAndSelectedWrites"
T_REF_SET = "AcpModelSetTests.ASelectedChangeReachesTheInstalledSelectionRef"
T_SHARED = "AcpSessionTests.SharedSelectionRefIsInstalledAndDrivesTheNextRequest"
T_HANDOFF_NEW = "AcpProcessHostTests.SessionNewHandsTheControllerSelectionRefToCreator"
T_HANDOFF_RESUME = "AcpProcessHostTests.SessionResumeHandsTheRestoredSelectionRefToResumer"

INIT_SYNC = "        _selection = new ModelSelectionRef { Current = initial };"
INIT_SYNC_OFF = "        _selection = new ModelSelectionRef();"

PIN_SYNC = (
    "        _turnSelection = new AcpPinnedTurn(turn, selection with { });\n"
    "        _selection.Current = _turnSelection.Selection;"
)
PIN_SYNC_OFF = "        _turnSelection = new AcpPinnedTurn(turn, selection with { });"

RELEASE_SYNC = (
    "            _turnSelection = null;\n"
    "            _selection.Current = _selected;"
)
RELEASE_SYNC_OFF = "            _turnSelection = null;"

SET_SYNC = (
    "        _selected = value;\n"
    "        if (_turnSelection is null)\n"
    "        {\n"
    "            _selection.Current = value;\n"
    "        }"
)
SET_SYNC_OFF = "        _selected = value;"

SESSION_SHARED = "        var installed = selection;"
SESSION_SHARED_OFF = "        var installed = (ModelSelectionRef?)null;"

HANDLER_NEW_REF = "                        sessionId, cwd, agentOptions, mcpServers, control?.SelectionRef)"
HANDLER_NEW_REF_OFF = "                        sessionId, cwd, agentOptions, mcpServers, null)"
HANDLER_RESUME_REF = "                            sessionId, resumeCwd, agentOptions, mcpServers, control?.SelectionRef)"
HANDLER_RESUME_REF_OFF = "                            sessionId, resumeCwd, agentOptions, mcpServers, null)"

HOST_CACHE = (
    "            var controls = new ConcurrentDictionary<string, AcpModelControl>(StringComparer.Ordinal);\n"
    "            modelControlFactory = sessionId =>\n"
    "                controls.GetOrAdd(sessionId, _ => new AcpModelControl(catalog, initial));"
)
HOST_NO_CACHE_OFF = "            modelControlFactory = _ => new AcpModelControl(catalog, initial);"
HOST_GLOBAL_CACHE = (
    "                controls.GetOrAdd(sessionId, _ => new AcpModelControl(catalog, initial));"
)
HOST_GLOBAL_CACHE_OFF = (
    "                controls.GetOrAdd(\"shared\", _ => new AcpModelControl(catalog, initial));"
)

WIRE_CREATE = (
    "                await AcpSession.CreateAsync(\n"
    "                    ctx, agents, sessionId, cwd, agentOptions, mcpServers, mcpPlugin, selection)"
)
WIRE_CREATE_OFF = (
    "                await AcpSession.CreateAsync(\n"
    "                    ctx, agents, sessionId, cwd, agentOptions, mcpServers, mcpPlugin, null)"
)

MUTATIONS = [
    ("M1075-A", MODEL, INIT_SYNC, INIT_SYNC_OFF, {
        "AcpBridgeHandlersTests.T311AMidTurnConfigChangeOnlyAffectsTheFollowingTurn",
        "AcpBridgeHandlersTests.T313AFailedPromptReleasesTheTurnPin",
        "AcpBridgeHandlersTests.T314TurnPinsArePerSession",
        "AcpBridgeHandlersTests.T323MixedImagePromptKeepsWireOrderAndHidesRawBytes",
        "AcpBridgeHandlersTests.T324AnImagePromptRequiresADeclaredImageRoute",
        "AcpBridgeHandlersTests.T328ADurableImageWriteFailureIsAnInternalPromptFailure",
        "AcpBridgeHandlersTests.T329ACodedAttachmentPolicyFailureStaysInvalidParams",
        "AcpBridgeHandlersTests.T381ImageAdmissionAndRoutingShareOnePromptSelection",
        "AcpBridgeHandlersTests.T401PersonaHeadsThePromptWithTheSelectedModel",
        "AcpBridgeHandlersTests.T403CancelDuringImageAdmissionTargetsThePrompt",
        "AcpBridgeHandlersTests.T403PersonaUsesThePromptSelectionNotAMidTurnChange",
        T_LIVE_CHANGE, T_LIVE_ISO,
        "AcpModelControlTests.ExposesProviderDefaultAndDropsNonSelectionCallConfigFields",
        T_REF_SET, "AcpModelSetTests.RejectsUnadvertisedEffortsAndAcceptsLaterValidChanges",
        "AcpModelSetTests.RejectsUnknownModelAndConfigIdsWithoutMutating",
        "AcpProcessHostTests.ProfilePersonaTemplateIsRenderedBeforeThePromptHitsTheExecutor",
        "AcpProcessHostTests.ProfileRouteSeedsPromptPersonaWithoutHostFactory", T_HANDOFF_NEW,
        T_REF_TURN,
    }),
    ("M1075-B", MODEL, PIN_SYNC, PIN_SYNC_OFF, {
        "AcpModelControlTests.T382APinnedTurnKeepsACopyOfTheSelection",
        "AcpModelControlTests.T383ReleaseTurnOnlyReleasesTheExactTurn", T_REF_SET, T_REF_TURN,
        "AcpTurnOverrideTests.PinningATurnOverridesTheConsumedRouteUntilItsExactRelease",
        "AcpTurnOverrideTests.RepeatedPinsReplaceTheEarlierTurnOverride",
        "AcpTurnOverrideTests.SnapshotAndOptionsStayOnTheSelectedRouteWhileATurnIsPinned",
        "AcpTurnOverrideTests.ThePinnedRouteIsADetachedCopyOfTheInput",
        "AcpTurnOverrideTests.WritingTheConsumedRouteUpdatesTheSelectedState",
    }),
    ("M1075-C", MODEL, RELEASE_SYNC, RELEASE_SYNC_OFF, {
        "AcpBridgeHandlersTests.T311AMidTurnConfigChangeOnlyAffectsTheFollowingTurn",
        "AcpBridgeHandlersTests.T381ImageAdmissionAndRoutingShareOnePromptSelection",
        "AcpBridgeHandlersTests.T403PersonaUsesThePromptSelectionNotAMidTurnChange",
        "AcpModelControlTests.T383ReleaseTurnOnlyReleasesTheExactTurn", T_REF_SET, T_REF_TURN,
        "AcpTurnOverrideTests.PinningATurnOverridesTheConsumedRouteUntilItsExactRelease",
        "AcpTurnOverrideTests.RepeatedPinsReplaceTheEarlierTurnOverride",
        "AcpTurnOverrideTests.SnapshotAndOptionsStayOnTheSelectedRouteWhileATurnIsPinned",
        "AcpTurnOverrideTests.ThePinnedRouteIsADetachedCopyOfTheInput",
        "AcpTurnOverrideTests.WritingTheConsumedRouteUpdatesTheSelectedState",
    }),
    ("M1075-D", MODEL, SET_SYNC, SET_SYNC_OFF, {
        "AcpBridgeHandlersTests.T313AFailedPromptReleasesTheTurnPin",
        "AcpBridgeHandlersTests.T314TurnPinsArePerSession", T_LIVE_CHANGE, T_LIVE_ISO,
        "AcpModelControlTests.T369SelectingLowIsVisibleToTheNextTurn",
        "AcpModelControlTests.T384TheUnpinnedSelectionFollowsLaterChanges", T_REF_SET,
        "AcpModelSetTests.RejectsNonSelectValuesAndAnAbsentRouteBeforeMutation",
        "AcpModelSetTests.RejectsUnadvertisedEffortsAndAcceptsLaterValidChanges",
        "AcpModelSetTests.RejectsUnknownModelAndConfigIdsWithoutMutating",
        "AcpModelSetTests.RestoresTheProviderOwnedReasoningDefault",
        "AcpModelSetTests.SerializesInReceiveOrderAndNeverWedgesAfterRejection",
        T_HANDOFF_RESUME,
    }),
    ("M1075-E", SESSION, SESSION_SHARED, SESSION_SHARED_OFF, {
        T_LIVE_CHANGE, T_LIVE_ISO,
        "AcpSessionTests.ComposeSetupIsAbsentOnlyWhenBothRouteAndServersAreAbsent", T_SHARED,
    }),
    ("M1075-F", HANDLERS, HANDLER_NEW_REF, HANDLER_NEW_REF_OFF,
     {T_LIVE_CHANGE, T_LIVE_ISO, T_HANDOFF_NEW}),
    ("M1075-G", HANDLERS, HANDLER_RESUME_REF, HANDLER_RESUME_REF_OFF,
     {T_HANDOFF_RESUME}),
    ("M1075-H", HOST, HOST_CACHE, HOST_NO_CACHE_OFF,
     {T_LIVE_CHANGE, T_LIVE_ISO}),
    ("M1075-I", HOST, HOST_GLOBAL_CACHE, HOST_GLOBAL_CACHE_OFF,
     {T_LIVE_ISO}),
    ("M1075-J", CLIHOST, WIRE_CREATE, WIRE_CREATE_OFF,
     {T_LIVE_CHANGE, T_LIVE_ISO}),
]

FAIL_RE = re.compile(r"失败\s+Dsh\.Acp\.Tests\.([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)")


def replace_once(text: str, old: str, new: str) -> str:
    if text.count(old) != 1:
        raise SystemExit(f"anchor count {text.count(old)} for {old[:80]!r}")
    return text.replace(old, new, 1)


def build() -> tuple[int, str]:
    result = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "-m:1",
         "-nodeReuse:false", "-v", "quiet"],
        cwd=REPO, capture_output=True, text=True, encoding="utf-8", errors="replace",
        timeout=600, env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"},
    )
    return result.returncode, result.stdout + result.stderr


def run() -> tuple[int, str]:
    result = subprocess.run(
        ["dotnet", "test", str(PROJECT), "--no-build", "--nologo",
         "-m:1", "-nodeReuse:false", "-v", "minimal"],
        cwd=REPO, capture_output=True, text=True, encoding="utf-8", errors="replace",
        timeout=600, env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"},
    )
    return result.returncode, result.stdout + result.stderr


def red_cases(output: str) -> set[str]:
    found: set[str] = set()
    for line in output.splitlines():
        if "失败 " not in line and "[FAIL]" not in line:
            continue
        match = FAIL_RE.search(line)
        if match:
            cls, method = match.groups()
            found.add(f"{cls}.{method}")
    return found


def read(path: Path) -> tuple[str, str]:
    raw = path.read_bytes()
    newline = "\r\n" if b"\r\n" in raw else "\n"
    return raw.decode("utf-8").replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    payload = text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")
    tmp = path.with_name(path.name + ".muttmp")
    tmp.write_bytes(payload)
    os.replace(tmp, path)


def main() -> int:
    originals = {path: read(path) for path in {m[1] for m in MUTATIONS}}
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1075")}
    rows = []
    try:
        for label, path, old, new, expected in MUTATIONS:
            if only and label not in only:
                continue
            base, newline = originals[path]
            write(path, replace_once(base, old, new), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, "INVALID_BUILD", set(), expected, set()))
                    print(f"{label} INVALID_BUILD\n{out[-1200:]}")
                    continue
                run_code, output = run()
                actual = red_cases(output)
                verdict = "TIMEOUT" if run_code < 0 else "RED" if actual else "FAKE_GREEN"
                missed = expected - actual
                rows.append((label, verdict, actual, expected, missed))
                print(f"{label} {verdict} actual={sorted(actual)} missed={sorted(missed)}")
            finally:
                write(path, base, newline)
    finally:
        for path, (base, newline) in originals.items():
            write(path, base, newline)

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0 and run_code == 0
        and "已通过!" in output
        and "失败:     0" in output
        and re.search(r"总计:\s*502", output) is not None
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-800:])
        print(output[-800:])

    ok = baseline_ok
    for label, verdict, actual, expected, missed in rows:
        good = verdict == "RED" and not missed
        ok &= good
        print(f"{label}: {verdict} missed={sorted(missed)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
