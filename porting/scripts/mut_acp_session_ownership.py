"""§444 定向变异：ACP 桥的会话所有权门（session.ts:188-190 的 ownsSession）。

只改 src/Dsh.Acp/AcpSessionOwnership.cs，只跑 Dsh.Acp.Tests.exe。
M1 打「OwnsSession 比引用而非 id」、M2 打「未登记被当成拥有」、
M3 打「门命中时仍分发事件」、M4 打「门通过后不分发（正对照失败）」。

⚠️ 与其余十三部 ACP 变异脚本共用 Dsh.Acp 工程（不是同一生产文件，但 build
会互相踩），必须串行运行。
⚠️ 本片不做进变异表的分支：三个无直接判据的 agent 事件分发点、
桥本体的输出投影（assistantUpdates/toolCallUpdate/notify）。

用法：python porting/scripts/mut_acp_session_ownership.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "session_ownership": REPO / "src/Dsh.Acp/AcpSessionOwnership.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T160": "AcpModelControlTests.AnAbsentRouteProjectsNoOptionsAndDoesNotTouchTheCatalog",
    "T161": "AcpModelControlTests.SynthesizesAnUnlistedRouteAndExposesReasoningDescriptions",
    "T162": "AcpModelControlTests.KeepsTheSelectedRouteWhenItsProviderCatalogIsUnavailable",
    "T163": "AcpModelControlTests.ExposesProviderDefaultAndDropsNonSelectionCallConfigFields",
    "T164": "AcpModelControlTests.AFirstResolutionFailureThrowsButALaterOneFallsBackToTheRoute",
    "T165": "AcpModelSetTests.RejectsNonSelectValuesAndAnAbsentRouteBeforeMutation",
    "T166": "AcpModelSetTests.RejectsUnknownModelAndConfigIdsWithoutMutating",
    "T167": "AcpModelSetTests.RejectsUnadvertisedEffortsAndAcceptsLaterValidChanges",
    "T168": "AcpModelSetTests.RestoresTheProviderOwnedReasoningDefault",
    "T169": "AcpModelSetTests.SerializesInReceiveOrderAndNeverWedgesAfterRejection",
    "T170": "AcpTurnOverrideTests.PinningATurnOverridesTheConsumedRouteUntilItsExactRelease",
    "T171": "AcpTurnOverrideTests.SnapshotAndOptionsStayOnTheSelectedRouteWhileATurnIsPinned",
    "T172": "AcpTurnOverrideTests.ThePinnedRouteIsADetachedCopyOfTheInput",
    "T173": "AcpTurnOverrideTests.RepeatedPinsReplaceTheEarlierTurnOverride",
    "T174": "AcpTurnOverrideTests.WritingTheConsumedRouteUpdatesTheSelectedState",
    "T175": "AcpSessionListTests.RejectsEveryMalformedDecodedListCursor",
    "T176": "AcpSessionListTests.RejectsInvalidAndNonCanonicalCursorEncodings",
    "T177": "AcpSessionListTests.RejectsACreatedAtOutsideTheSafeIntegerRange",
    "T178": "AcpSessionListTests.PaginatesResumableSessionsWithAnOpaqueDeterministicCursor",
    "T179": "AcpSessionListTests.OrdersNewestFirstAndBreaksTiesBySessionId",
    "T180": "AcpSessionListTests.RequiresOneAbsolutePrimaryWorkspace",
    "T181": "AcpSessionListTests.ResolvesOnlyPositivePageSizes",
    "T182": "AcpSessionSelectionTests.FallsBackToTheDeploymentSelectionWhenNoRequestHeaderWasLogged",
    "T183": "AcpSessionSelectionTests.HasNoSelectionWhenNeitherTheLogNorTheDeploymentHasOne",
    "T184": "AcpSessionSelectionTests.RestoresAnExplicitlySelectedReasoningEffort",
    "T185": "AcpSessionSelectionTests.RestoresTheRouteWithoutReasoningEffortWhenTheLogHasNone",
    "T186": "AcpSessionSelectionTests.DropsAnAdapterMaterializedReasoningEffort",
    "T187": "AcpSessionSelectionTests.KeepsTheReasoningEffortWhenOnlyTokenLimitsWereMaterialized",
    "T188": "AcpSessionSelectionTests.RestoresTheLoggedRouteVerbatimWithoutMutatingTheLoggedHeader",
    "T189": "AcpPermissionPolicyTests.MapsTheTwoAdvertisedOneShotChoices",
    "T190": "AcpPermissionPolicyTests.MapsCancellationAndUnknownChoicesWithoutGrantingAccess",
    "T191": "AcpPermissionPolicyTests.FailsClosedWhenTheClientErrorsThePermissionRequest",
    "T192": "AcpPermissionPolicyTests.DelegatesRequestsThatHaveNoProtocolToolCallIdentity",
    "T193": "AcpPermissionPolicyTests.SendsTheSessionAndTheToolCallIdentityWithTheAdvertisedOptions",
    "T197": "AcpSessionOwnershipTests.OwnsSessionComparesTheReferenceNotTheId",
    "T198": "AcpSessionOwnershipTests.IgnoresEventsFromSessionsTheBridgeDoesNotOwn",
    "T199": "AcpSessionOwnershipTests.IgnoresEventsWhenNoSessionIsRegistered",
    "T194": "AcpOwnershipGateTests.OwnsComparesTheReferenceNotTheId",
    "T195": "AcpOwnershipGateTests.RejectsASameIdImpostorWithoutAsking",
    "T196": "AcpOwnershipGateTests.RejectsAnUnregisteredAgentWithoutAsking",
}
BY_FULL = {"Dsh.Acp.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

# ── OwnsSession 比引用而不是 id ───────────────────────────────────────────
OWNS_BODY = (
    "        ArgumentNullException.ThrowIfNull(candidate);\n"
    "        return ReferenceEquals(registered, candidate);\n"
)
# 同 id 的伪造会话会被当成拥有者 ⇒ 本门要防的渗入本身。
OWNS_BODY_OFF = (
    "        ArgumentNullException.ThrowIfNull(candidate);\n"
    "        return registered is not null && registered.Id == candidate.Id;\n"
)

# ── 未登记被当成拥有（OwnsSession 的 null 半边）────────────────────────────
OWNS_NULL = '        return ReferenceEquals(registered, candidate);\n'
OWNS_NULL_OFF = (
    '        return registered is null || ReferenceEquals(registered, candidate);\n'
)

# ── 门命中时仍分发事件 ─────────────────────────────────────────────────────
GATE = (
    '        if (!OwnsSession(registered, candidate))\n'
    '        {\n'
    '            return false;\n'
    '        }\n'
)
# 门失效：非拥有会话也照样 dispatch。
# ⚠️ 不用 if (false) —— 那会让 return false 变成不可达代码 CS0162。
GATE_OFF = (
    '        if (registered is null && candidate is null)\n'
    '        {\n'
    '            return false;\n'
    '        }\n'
)

# ── 门通过后不分发（打成功路径正对照）─────────────────────────────────────
DISPATCH = (
    '        dispatch(candidate);\n'
    '        return true;\n'
)
DISPATCH_OFF = (
    '        return true;\n'
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # OwnsSession 改成比 id：T197 的 impostor 档、T198 的 impostor 正对照都该红。
    ("M1", "session_ownership", OWNS_BODY, OWNS_BODY_OFF, {'T197', 'T198'}),
    # OwnsSession 把未登记（null）当成拥有：T197 的 null 档、T199 都该红。
    # ⚠️ 首轮期望集只写了 {T197, T199}，按实测多了 T198：
    # foreign 档的 resolve 也返回 null ⇒ 那半边一放宽，冒充会话照样分发。
    ("M2", "session_ownership", OWNS_NULL, OWNS_NULL_OFF, {'T197', 'T198', 'T199'}),
    # 门失效：非拥有会话也分发 ⇒ T198（foreign + impostor）与 T199 都该红。
    ("M3", "session_ownership", GATE, GATE_OFF, {'T198', 'T199'}),
    # 真 owner 也不分发 ⇒ T198/T199 的正对照都该红。
    ("M4", "session_ownership", DISPATCH, DISPATCH_OFF, {'T198', 'T199'}),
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
    return {
        BY_FULL.get(full, full)
        for full in FAIL_RE.findall(output)
        if full not in UNSTABLE
    }


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    path.write_bytes(raw.encode("utf-8"))


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
        count = originals[key].count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2
    if "--check" in sys.argv:
        print("ANCHOR CHECK OK")
        return 0

    only = ""
    if "--only" in sys.argv:
        only = sys.argv[sys.argv.index("--only") + 1]
    mutations = [row for row in MUTATIONS if not only or row[0] == only]

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, key, anchor, replacement, expected in mutations:
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut444_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut444_{label}_timeout1.log").write_text(
                        output + "\n=== SECOND RUN ===\n" + output_2, encoding="utf-8")
                    run_code, output = run_all()
                    run_code_2, output_2 = run_all()
                actual = reds(output) & reds(output_2)
                verdict = (
                    "TIMEOUT" if run_code == -1 or run_code_2 == -1
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    _, restore_output_2 = run_all() if restore_code == 0 else (1, "")
    restore_reds = reds(restore_output) & reds(restore_output_2)
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not restore_reds
        and "Total: 72" in restore_output
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_discriminating &= ok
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
        f"{'ALL DISCRIMINATING' if all_discriminating else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_discriminating and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
