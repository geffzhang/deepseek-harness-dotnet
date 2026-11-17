"""§439 定向变异：model-control.ts 的 pinTurn/releaseTurn 回合覆盖。

只改 src/Dsh.Acp/AcpModelControl.cs，只跑 Dsh.Acp.Tests.exe。
M1 打 pin 的回合号、M2/M3 打 release 的精确回合门与清空、M4 打 pin 赋值、
M5/M7/M8 打对外读点与 selected 的边界、M6 打视图 setter 同步、
M9 打重复 pin 的替换语义。

⚠️ 首轮「存引用而非副本」一条按实测 GREEN 并删除：上游 `{ ...selection }`
副本防的是改写入参对象，本仓 ModelSelection 是不可变 record、`with` 产生
新实例 ⇒ 副本与引用在 C# 观察面上无落差，按 §198 不造无牙齿变异。
⚠️ 与 mut_acp_model.py / mut_acp_set.py 共用同一生产文件，必须串行运行。
⚠️ 本片不做进变异表的分支：install()（上游 spec 零判据）、可选 signal、
视图的 Assembled（上游 assembled: undefined，本仓不落）。

用法：python porting/scripts/mut_acp_turn.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "model": REPO / "src/Dsh.Acp/AcpModelControl.cs",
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

PIN_COMMIT = (
    "        _turnSelection = new AcpPinnedTurn(turn, selection with { });\n"
)
PIN_WRONG_TURN = (
    "        _turnSelection = new AcpPinnedTurn(-1, selection with { });\n"
)
PIN_NO_COMMIT = ""
PIN_KEEP_EARLIER = (
    "        _turnSelection ??= new AcpPinnedTurn(turn, selection with { });\n"
)

RELEASE_GATE = "        if (_turnSelection?.Turn == turn)\n"
RELEASE_GATE_ANY = "        if (_turnSelection is not null)\n"

RELEASE_CLEAR = "            _turnSelection = null;\n"
RELEASE_KEEP = "            _ = _turnSelection;\n"

SNAPSHOT_DETACHED = (
    "    public ModelSelection? Snapshot() => _selected is null ? null : _selected with { };\n"
)
SNAPSHOT_ALIAS = (
    "    public ModelSelection? Snapshot() => _selected is null ? null : _selected;\n"
)
SNAPSHOT_TURN_AWARE = (
    "    public ModelSelection? Snapshot() => Selection.Current is null ? null : Selection.Current with { };\n"
)

VIEW_SETTER = "            value => _selected = value);\n"
VIEW_SETTER_DEAD = "            value => { });\n"

STATE_READ = "        var selected = _selected;\n"
STATE_READ_TURN_AWARE = "        var selected = Selection.Current;\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # ⚠️ 首轮还有一条「存引用而非副本」（PIN_BY_REF）按实测 **GREEN**：
    # 上游 `{ ...selection }` 副本防的是「调用方随后改写入参对象」，而本仓
    # ModelSelection 是不可变 record、`with` 产生新实例 ⇒ 副本与引用在
    # C# 观察面上无任何落差。按 §198「变异挑的东西本来就观测不到」
    # 不造无牙齿变异，落进账本而非变异表。
    # pin 的回合号与赋值：任何 release 语义档都经过它，五格共享读点。
    ("M1", "model", PIN_COMMIT, PIN_WRONG_TURN,
     {'T170', 'T171', 'T172', 'T173', 'T174'}),
    ("M2", "model", RELEASE_GATE, RELEASE_GATE_ANY, {'T170', 'T173'}),
    # release 不清空与 pin 整体失效：同一批判据的两个方向（互补改写）。
    ("M3", "model", RELEASE_CLEAR, RELEASE_KEEP,
     {'T170', 'T171', 'T172', 'T173', 'T174'}),
    ("M4", "model", PIN_COMMIT, PIN_NO_COMMIT,
     {'T170', 'T171', 'T172', 'T173', 'T174'}),
    # snapshot 脱钩是 §437 与 §439 共享的观察点：T171 用逐值 Equal 不红，
    # 只有 §437 的 NotSame（对引用身份）才红。
    ("M5", "model", SNAPSHOT_DETACHED, SNAPSHOT_ALIAS, {'T163'}),
    # 外部写不同步 selected：§437 判据 1、§438 判据 1 的正对照与 §439 档都经过它。
    ("M6", "model", VIEW_SETTER, VIEW_SETTER_DEAD,
     {'T160', 'T165', 'T174'}),
    ("M7", "model", SNAPSHOT_DETACHED, SNAPSHOT_TURN_AWARE, {'T171'}),
    ("M8", "model", STATE_READ, STATE_READ_TURN_AWARE, {'T171'}),
    # 重复 pin 替换更早覆盖：改成「仅当无覆盖时才赋值」就打掉替换语义。
    ("M9", "model", PIN_COMMIT, PIN_KEEP_EARLIER, {'T173'}),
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
                (RAWS / f"mut439_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut439_{label}_timeout1.log").write_text(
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
