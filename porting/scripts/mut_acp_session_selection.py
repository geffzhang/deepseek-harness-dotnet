"""§441 定向变异：session.ts 的 selectionFor（恢复日志里的路由）。

只改 src/Dsh.Acp/AcpSessionSelection.cs，只跑 Dsh.Acp.Tests.exe。
M1 打「日志缺席 ⇒ 退回部署配置」门、M2 打 provider 门、M3 打 model 门、
M4 打「effort 缺席 ⇒ 不带」门、M5 打「适配器物化 ⇒ 不带」门、
M6 打物化判定的方向、M7 打 fallback 直通语义。

⚠️ 与 mut_acp_session_list.py / mut_acp_turn.py / mut_acp_model.py /
mut_acp_set.py 共用 Dsh.Acp 工程（不是同一生产文件，但 build 会互相踩），
必须串行运行。
⚠️ 本片不做进变异表的分支：AcpSession 类（prompt 准入／回合结算／取消／
teardown，依赖 cordis／agent／mcp-client／token-meter 四包叠加）。

用法：python porting/scripts/mut_acp_session_selection.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "selection": REPO / "src/Dsh.Acp/AcpSessionSelection.cs",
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
}
BY_FULL = {"Dsh.Acp.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

# ── 恢复路由的三态 ───────────────────────────────────────────────────────────
LOGGED_GATE = "            return fallback;\n"
# ⚠️ 首轮 M1 的落点用的是「把 if 换成 if (false)」，按实测 **BUILD-FAIL**：
# 本工程把警告当错误，空 if 体让 return 变成不可达代码（CS0162），
# 编译器随即认为 logged 可能为空（CS8602）⇒ 换落点为「退回 null」。
LOGGED_GATE_OFF = "            return null;\n"

# 「两边都没有 ⇒ 没有路由」这一支：首轮它被 M1 的落点吞掉（fallback 为 null
# 时两版都是 null ⇒ 那个方向本来就观测不到），单独拆一条：空档也造一条空路由。
# ⚠️ 锚点必须与 M1 的**不同**，否则两条变异改同一处、互相顶掉。
LOGGED_BLOCK = (
    "        if (logged is null)\n"
    "        {\n"
    "            return fallback;\n"
    "        }\n"
)
LOGGED_BLOCK_OFF = (
    "        if (logged is null)\n"
    "        {\n"
    "            return fallback ?? new ModelSelection { Provider = \"none\", Model = \"none\" };\n"
    "        }\n"
)

PROVIDER_ASSIGN = "            Provider = config.Provider,\n"
PROVIDER_ASSIGN_OFF = "            Provider = fallback?.Provider ?? config.Provider,\n"

MODEL_ASSIGN = "            Model = config.Model,\n"
MODEL_ASSIGN_OFF = "            Model = fallback?.Model ?? config.Model,\n"

EFFORT_ASSIGN = (
    "            ReasoningEffort = config.ReasoningEffort is { } effort && !materialized\n"
    "                ? effort\n"
    "                : null,\n"
)
# 抹掉「effort 缺席 ⇒ 不带」这一支。
# ⚠️ 首轮落点用的是「无脑照抄 config.ReasoningEffort」，按实测 **GREEN**：
# effort 缺席时照抄出来仍是 null ⇒ 那个方向本来就观测不到。
# 按 §198 换落点为「缺席时从部署配置取」——那正是这条门要防的渗入。
EFFORT_ASSIGN_FALLBACK = (
    "            ReasoningEffort = (config.ReasoningEffort ?? fallback?.ReasoningEffort) is { } effort && !materialized\n"
    "                ? effort\n"
    "                : null,\n"
)

MATERIALIZED_GATE = "        var materialized = logged.AdapterDefaults?.ReasoningEffort == true;\n"
# 物化判定的方向反过来 ⇒ 物化的那档反而被带回来。
MATERIALIZED_GATE_INVERTED = "        var materialized = logged.AdapterDefaults?.ReasoningEffort != true;\n"

# 「物化 ⇒ 不带」这一支单独摘掉：只要 effort 有值就带上。
EFFORT_KEEP_ALWAYS = (
    "            ReasoningEffort = config.ReasoningEffort,\n"
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # 「日志里没有请求头 ⇒ 整条退回部署配置」这一支。
    ("M1", "selection", LOGGED_GATE, LOGGED_GATE_OFF, {'T182'}),
    # 「两边都没有 ⇒ 没有路由」这一支。
    ("M2", "selection", LOGGED_BLOCK, LOGGED_BLOCK_OFF, {'T183'}),
    # provider 取自日志而不是部署配置。
    # ⚠️ 首轮期望集只写了 T182/T184，按实测要补 T185/T186：
    # 那两条判据也断言了 provider。
    ("M3", "selection", PROVIDER_ASSIGN, PROVIDER_ASSIGN_OFF, {'T182', 'T184', 'T185', 'T186'}),
    # model 取自日志而不是部署配置（期望集同上）。
    ("M4", "selection", MODEL_ASSIGN, MODEL_ASSIGN_OFF, {'T182', 'T184', 'T185', 'T186'}),
    # 「日志里的 effort 缺席 ⇒ 恢复出的路由也不带」这一支。
    ("M5", "selection", EFFORT_ASSIGN, EFFORT_ASSIGN_FALLBACK, {'T185'}),
    # 「适配器物化的 effort ⇒ 恢复时不带」这一支。
    ("M6", "selection", EFFORT_ASSIGN, EFFORT_KEEP_ALWAYS, {'T186'}),
    # 物化判定的方向。
    # ⚠️ 首轮期望集只写了 T186/T187，按实测要补 T184/T188：
    # 反转后「没物化」也被当成物化 ⇒ 所有 effort 都被丢掉。
    ("M7", "selection", MATERIALIZED_GATE, MATERIALIZED_GATE_INVERTED,
     {'T184', 'T186', 'T187', 'T188'}),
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
                (RAWS / f"mut441_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut441_{label}_timeout1.log").write_text(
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
