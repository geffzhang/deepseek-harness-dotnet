"""§442 定向变异：ACP 桥的机器权限策略面（index.ts:159-177）。

只改 src/Dsh.Acp/AcpPermissionPolicy.cs，只跑 Dsh.Acp.Tests.exe。
M1 打「只有 allow-once 能放行」门（未知选项渗入）、M2 打「广告过的拒绝 id
不得被当成放行」、M3 打「取消 ⇒ 取消（不是拒绝）」门、M4 打「没有协议工具
调用身份 ⇒ 不提问」门、M5 打「客户端报错 ⇒ 失败关闭」门、M6 打「两个选项
的广告」、M7 打「提问请求带着工具调用身份」。

⚠️ 与 mut_acp_session_list.py / mut_acp_turn.py / mut_acp_model.py /
mut_acp_set.py / mut_acp_session_selection.py 共用 Dsh.Acp 工程
（不是同一生产文件，但 build 会互相踩），必须串行运行。
⚠️ 本片不做进变异表的分支：ACP 桥本体（八方法 + stdio + cordis 事件接线）、
`session.ts` 的 `AcpSession` 类、`sameDirectory` 的物理身份半边
（上游无直接判据，且本机造不出目录符号链接）。

用法：python porting/scripts/mut_acp_permission.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "permission": REPO / "src/Dsh.Acp/AcpPermissionPolicy.cs",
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
}
BY_FULL = {"Dsh.Acp.Tests." + name: tid for tid, name in TESTS.items()}
# §1059 collar：xUnit v3 的 theory 失败行带参数且 [FAIL] 在 [xUnit.net …] 前缀之后，
# 旧正则只认行首方法名 + 紧跟 [FAIL]，会把 theory 的一格失败整条漏掉。
WIRE_TESTS = (
    "AcpPermissionWireTests.AnAllowedOnceClientAnswerWritesTheRealRequestAndMapsBackToAllowedOnce",
    "AcpPermissionWireTests.ClientSelectionsAndCancellationMapToTheUpstreamClosedVocabulary",
    "AcpPermissionWireTests.AClientErrorResponseFailsTheQuestionClosed",
    "AcpPermissionWireTests.UnownedAgentsAndCallLessRequestsNeverReachTheWire",
)
for _wire in WIRE_TESTS:
    BY_FULL["Dsh.Acp.Tests." + _wire] = _wire
FAIL_RE = re.compile(
    r"(?:\[xUnit\.net[^\]]*\]\s+|^\s+)(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+)"
    r"(?:\([^\n]*\))?\s+\[FAIL\]",
    re.M,
)

UNSTABLE: set[str] = set()

# ── 只有 allow-once 能放行 ───────────────────────────────────────────────────
ALLOW_GATE = (
    "        return string.Equals(answer.OptionId, AllowOnceOptionId, StringComparison.Ordinal)\n"
    "            ? ApprovalOutcome.AllowedOnce\n"
    "            : ApprovalOutcome.Rejected;\n"
)
# ⚠️ 上游那句注释：never infers a durable grant from an unknown client response。
# 这一版让**任何**选项 id 都放行 ⇒ 未知选项 id 的渗入被抓住。
ALLOW_GATE_OFF = (
    "        return string.Equals(answer.OptionId, RejectOnceOptionId, StringComparison.Ordinal)\n"
    "            ? ApprovalOutcome.Rejected\n"
    "            : ApprovalOutcome.AllowedOnce;\n"
)

# ── 广告过的拒绝 id 不得被当成放行 ───────────────────────────────────────────
REJECT_ID = '    public const string RejectOnceOptionId = "reject-once";\n'
REJECT_ID_OFF = '    public const string RejectOnceOptionId = "allow-once";\n'

# ── 取消 ⇒ 取消（不是拒绝） ─────────────────────────────────────────────────
CANCEL_GATE = (
    "        if (answer.Outcome == AcpPermissionOutcome.Cancelled)\n"
    "        {\n"
    "            return ApprovalOutcome.Cancelled;\n"
    "        }\n"
)
# 取消被当成普通选项（⇒ 落到「不是 allow-once 就是拒绝」那一支）。
CANCEL_GATE_OFF = (
    "        if (answer.Outcome == AcpPermissionOutcome.Cancelled)\n"
    "        {\n"
    "            return ApprovalOutcome.Rejected;\n"
    "        }\n"
)

# ── 没有协议工具调用身份 ⇒ 不提问 ───────────────────────────────────────────
CALLID_GATE = (
    "        // 没有协议工具调用身份 ⇒ 失败关闭（上游不发起权限请求）。\n"
    "        if (callId is null)\n"
    "        {\n"
    "            return ApprovalOutcome.Unavailable;\n"
    "        }\n"
)
# 那道门失效 ⇒ 没有身份也照样问客户端（但仍不放行）。
# ⚠️ 首轮落点用的是「把 if 换成 if (false)」，按实测 **BUILD-FAIL**：
# 本工程把警告当错误，空 if 体让下面的 `callId.Value` 变成不可达代码
# （CS0162），编译器随即认为它可为 null（CS8629）⇒ 换落点为
# 「没有身份也照样问、但不放行」——那正是这条门要防的渗入。
CALLID_GATE_OFF = (
    "        // 没有协议工具调用身份 ⇒ 失败关闭（上游不发起权限请求）。\n"
    "        if (callId is null)\n"
    "        {\n"
    "            await ask(\n"
    "                new AcpPermissionRequest(sessionId, default, AdvertisedOptions())).ConfigureAwait(false);\n"
    "            return ApprovalOutcome.Unavailable;\n"
    "        }\n"
)

# ── 客户端报错 ⇒ 失败关闭 ───────────────────────────────────────────────────
FAILCLOSED = (
    "        catch (Exception)\n"
    "        {\n"
    "            // 客户端报错 ⇒ 失败关闭（上游那条判据：fails closed when the client errors）。\n"
    "            return ApprovalOutcome.Unavailable;\n"
    "        }\n"
)
# 客户端报错时被当成放行（最危险的一条：网络错误 ⇒ 无条件放行）。
FAILCLOSED_OFF = (
    "        catch (Exception)\n"
    "        {\n"
    "            // 客户端报错 ⇒ 失败关闭（上游那条判据：fails closed when the client errors）。\n"
    "            return ApprovalOutcome.AllowedOnce;\n"
    "        }\n"
)

# ── 广告的那两个选项 ───────────────────────────────────────────────────────
REJECT_KIND = '    public const string RejectOnceOptionKind = "reject_once";\n'
REJECT_KIND_OFF = '    public const string RejectOnceOptionKind = "allow_once";\n'

# ── 提问请求带着工具调用身份 ───────────────────────────────────────────────
REQUEST_CALLID = (
    "                new AcpPermissionRequest(sessionId, callId.Value, AdvertisedOptions())).ConfigureAwait(false);\n"
)
# 请求里不带工具调用 id ⇒ 客户端无法把这次许可绑到那一次调用上。
REQUEST_CALLID_OFF = (
    "                new AcpPermissionRequest(sessionId, default, AdvertisedOptions())).ConfigureAwait(false);\n"
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # 「只有 allow-once 能放行」这一门。
    # ⚠️ 首轮期望集写了 {T189, T190}，按实测 T189 不打它：那条判据断言的是
    # **广告的选项**与两个映射，而 M1 只改映射那一支 ⇒ 期望集收成 {T190}。
    # §1059：未知选项 id 的 wire 判据与 T190 同一因，按实测进 expected。
    ("M1", "permission", ALLOW_GATE, ALLOW_GATE_OFF, {
        'T190',
        'AcpPermissionWireTests.ClientSelectionsAndCancellationMapToTheUpstreamClosedVocabulary',
    }),
    # 广告过的拒绝 id 不得被当成放行。
    # ⚠️ 首轮期望集写了 {T189, T190}，按实测是 {T189, T193}：
    # 改掉 RejectOnceOptionId 会连带 T193（那条也断言了两个选项 id），
    # 而 T190 那条用的是 'reject-once' 之外的 id，不受这次改动影响。
    ("M2", "permission", REJECT_ID, REJECT_ID_OFF, {'T189', 'T193'}),
    # 「取消 ⇒ 取消」这一门。
    # §1059：取消被压成拒绝时，wire 判据里的 cancelled 一格同因红。
    ("M3", "permission", CANCEL_GATE, CANCEL_GATE_OFF, {
        'T190',
        'AcpPermissionWireTests.ClientSelectionsAndCancellationMapToTheUpstreamClosedVocabulary',
    }),
    # 「没有协议工具调用身份 ⇒ 不提问」这一门。
    # ⚠️ 首轮落点用的是「把 if 换成 if (false)」，按实测 **BUILD-FAIL**：
    # 本工程把警告当错误，空 if 体让下面的 `callId.Value` 变成不可达代码
    # （CS0162），编译器随即认为它可为 null（CS8629）⇒ 换落点为
    # 「没有身份也照样问、但不放行」——那正是这条门要防的渗入。
    ("M4", "permission", CALLID_GATE, CALLID_GATE_OFF, {'T192'}),
    # 「客户端报错 ⇒ 失败关闭」这一门。
    # §1059：客户端报错放行时，真 wire 的 fail-closed 判据同因红。
    ("M5", "permission", FAILCLOSED, FAILCLOSED_OFF, {
        'T191',
        'AcpPermissionWireTests.AClientErrorResponseFailsTheQuestionClosed',
    }),
    # 广告的选项类别。
    ("M6", "permission", REJECT_KIND, REJECT_KIND_OFF, {'T189'}),
    # 提问请求带着工具调用身份。
    # §1059：提问请求丢工具调用身份时，wire 帧里的 toolCallId 判据同因红。
    ("M7", "permission", REQUEST_CALLID, REQUEST_CALLID_OFF, {
        'T193',
        'AcpPermissionWireTests.AnAllowedOnceClientAnswerWritesTheRealRequestAndMapsBackToAllowedOnce',
    }),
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
                (RAWS / f"mut442_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut442_{label}_timeout1.log").write_text(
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
        and re.search(r"(?:Total:\s*483\b|通过:\s*483\b)", restore_output) is not None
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
