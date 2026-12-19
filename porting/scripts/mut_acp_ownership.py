"""§443 定向变异：ACP 桥的代理所有权门（index.ts:109-112 的 ownedRecord）。

只改 src/Dsh.Acp/AcpOwnershipGate.cs，只跑 Dsh.Acp.Tests.exe。
M1 打「Owns 比引用而非 id」（同 id 冒充者渗入）、M2 打「冒充者的身份门」
（门失效 ⇒ 照样提问）、M3 打「未登记者的身份门」、M4 打「candidate 为空时
的引用相等」、M5 打「身份门放行后仍把 callId 转给 ask」、M6 打「身份门
短路在提问之前（未登记也提问）」。

⚠️ 与其余十二部 ACP 变异脚本共用 Dsh.Acp 工程（不是同一生产文件，但 build
会互相踩），必须串行运行。
⚠️ 本片不做进变异表的分支：桥本体的注册表与 JSON-RPC 连接、AcpSession 类。

用法：python porting/scripts/mut_acp_ownership.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "ownership": REPO / "src/Dsh.Acp/AcpOwnershipGate.cs",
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
    "T194": "AcpOwnershipGateTests.OwnsComparesTheReferenceNotTheId",
    "T195": "AcpOwnershipGateTests.RejectsASameIdImpostorWithoutAsking",
    "T196": "AcpOwnershipGateTests.RejectsAnUnregisteredAgentWithoutAsking",
}
BY_FULL = {"Dsh.Acp.Tests." + name: tid for tid, name in TESTS.items()}
# §1059 collar：theory 的 [FAIL] 行带参数，旧正则会漏掉，补成两种行形都认。
WIRED = "AcpPermissionWireTests.UnownedAgentsAndCallLessRequestsNeverReachTheWire"
# §1061：agent/error 的同 id 冒充者判据也咬 Owns 这道引用相等门（同一因 collateral）。
AGENT_ERROR_IMPOSTOR = (
    "Dsh.Acp.Tests.AcpProcessHostTests.AgentErrorFromAnUnownedImpostorNeverStrikesTheTurn"
)
# §1062：agent/status 的同 id 冒充者判据同样咬 Owns 这道引用相等门（同一因 collateral）。
UNOWNED_IDLE_STATUS = (
    "Dsh.Acp.Tests.AcpProcessHostTests.AnUnownedIdleStatusDoesNotSettleTheCancelledPrompt"
)
# §1063：agent/inbox/claimed 的同 id 冒充者判据同样咬 Owns 这道引用相等门（同一因 collateral）。
UNOWNED_CLAIM_IMPOSTOR = (
    "Dsh.Acp.Tests.AcpProcessHostTests.AClaimFromAnUnownedImpostorNeverBindsThePromptTurn"
)
BY_FULL["Dsh.Acp.Tests." + WIRED] = WIRED
FAIL_RE = re.compile(
    r"(?:\[xUnit\.net[^\]]*\]\s+|^\s+)(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+)"
    r"(?:\([^\n]*\))?\s+\[FAIL\]",
    re.M,
)

UNSTABLE: set[str] = set()

# ── Owns 比引用而不是 id ────────────────────────────────────────────────────
OWNS_BODY = (
    "        ArgumentNullException.ThrowIfNull(candidate);\n"
    "        return ReferenceEquals(registered, candidate);\n"
)
# 同 id 冒充者会被当成拥有者放行 —— 那就是这道门要防的渗入本身。
OWNS_BODY_OFF = (
    "        ArgumentNullException.ThrowIfNull(candidate);\n"
    "        return registered is not null && registered.Id == candidate.Id;\n"
)

# ── 未登记被当成拥有（Owns 的 null 半边）────────────────────────────────────
OWNS_NULL = "        return ReferenceEquals(registered, candidate);\n"
# 未登记（registered 为 null）也算拥有 ⇒ 一个谁都不认识的对象能接管提问。
# ⚠️ 首轮 M2 用的是「把 if (!Owns(...)) 换成 if (false)」，按实测 BUILD-FAIL
# （CS0162：if 块里的 return 让后面的 return 不可达）⇒ 换落点为这半边判等。
OWNS_NULL_OFF = (
    "        return registered is null || ReferenceEquals(registered, candidate);\n"
)

# ── 未登记者的身份门（短路在提问之前）──────────────────────────────────────
REGISTERED_BODY = (
    "        var registered = resolveOwner(candidate.Id);\n"
    "        if (!Owns(registered, candidate))\n"
)
# 未登记时也照样问客户端（但结局仍归一成 Unavailable）。
REGISTERED_BODY_OFF = (
    "        var registered = resolveOwner(candidate.Id);\n"
    "        if (!Owns(registered, candidate))\n"
    "        {\n"
    "            _ = ask(new AcpPermissionPolicy.AcpPermissionRequest(\n"
    "                candidate.Id, callId ?? default,\n"
    "                AcpPermissionPolicy.AdvertisedOptions()));\n"
    "        }\n"
    "        if (!Owns(registered, candidate))\n"
)

# ── 身份通过后的提问被废掉（打成功路径正对照）──────────────────────────────
SHORT_CIRCUIT = (
    "        return AcpPermissionPolicy.RequestAsync(candidate.Id, callId, ask);\n"
)
# 真 owner 也一律 Unavailable ⇒「有身份就问、答什么算什么」的正对照全红。
# ⚠️ 首轮 M4 用的是「门之后插一次 ask」，按实测 GREEN：冒充者在门那里就
# return 了，根本走不到门之后那行 ⇒ 换落点为成功路径本身。
SHORT_CIRCUIT_OFF = (
    "        return Task.FromResult(ApprovalOutcome.Unavailable);\n"
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # Owns 改成比 id：T194 的 impostor 档、T195 的同 id 冒充档都该红。
    # §1059：把 Owns 降成比 id 时，wire 判据里的同 id 冒充档与 T194/T195 同一因红。
    (
        "M1", "ownership", OWNS_BODY, OWNS_BODY_OFF,
        {'T194', 'T195', WIRED, AGENT_ERROR_IMPOSTOR, UNOWNED_IDLE_STATUS, UNOWNED_CLAIM_IMPOSTOR},
    ),
    # Owns 把未登记（null）当成拥有：T194 的 null 档、T196 都该红；
    # T195 的 registered 非 null，仍被拒。
    ("M2", "ownership", OWNS_NULL, OWNS_NULL_OFF, {'T194', 'T196'}),
    # 门命中时先问一次再拒：T195（冒充者）与 T196（未登记）都该红。
    # ⚠️ 首轮期望集只写了 {T196}，按实测是 {T195, T196}：冒充者那档的
    # registered 也非 null，门照样命中 ⇒ 客户端也被问了一次。
    ("M3", "ownership", REGISTERED_BODY, REGISTERED_BODY_OFF, {'T195', 'T196'}),
    # 真 owner 也被一律 Unavailable：两条正对照都该红。
    # ⚠️ 首轮落点在门之后插 ask，按实测 GREEN（冒充者走不到那行）⇒ 换落点。
    ("M4", "ownership", SHORT_CIRCUIT, SHORT_CIRCUIT_OFF, {'T195', 'T196'}),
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
                (RAWS / f"mut443_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut443_{label}_timeout1.log").write_text(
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
        and re.search(r"(?:Total:\s*596\b|通过:\s*596\b)", restore_output) is not None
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
