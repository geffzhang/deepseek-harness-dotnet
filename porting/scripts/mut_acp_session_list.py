"""§440 定向变异：index.ts 尾部的会话列表游标、排序与 workspace 校验。

只改 src/Dsh.Acp/AcpSessionList.cs，只跑 Dsh.Acp.Tests.exe。
M1 打游标数组形状门、M2 打非负门、M3 打安全整数上界门、M4 打空 id 门、
M5 打规范形态门、M6/M7 打排序方向与同刻次序、M8/M9 打游标续接方向与
同刻续接档、M10/M11 打分页条数与下一页游标取项、M12 打 workspace
绝对路径门、M13 打额外目录门、M14 打页大小门。

⚠️ 首轮一条「游标字母表门」按实测 GREEN 并删除：它被「规范形态」门完全
吞掉——任何含 '+' 或 '/' 的游标，重编码后必然不等于原串 ⇒ 规范形态门会
拒它、抛的是同一条消息（上游同样如此：Node 的 base64url 解码器也接受
'+'/'/'，但上游的规范形态比较照样拒）。按 §198「变异挑的东西本来就观测
不到」不造无牙齿变异，落进账本而非变异表。
⚠️ 本片不做进变异表的分支：sameDirectory（需要真实路径实体的 realpath
语义，无纯函数等价面）、bridge 本体与 AcpSession 类（依赖四个包叠加）。
⚠️ 与 mut_acp_turn.py / mut_acp_model.py / mut_acp_set.py 共用 Dsh.Acp 工程
（不是同一生产文件，但 build 会互相踩），必须串行运行。

用法：python porting/scripts/mut_acp_session_list.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "list": REPO / "src/Dsh.Acp/AcpSessionList.cs",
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
    "T167": "AcpModelSetTests.RejectsUnadvertisedEffortsAndAcceptLaterValidChanges",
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
}
BY_FULL = {"Dsh.Acp.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

# ── 游标解码门 ───────────────────────────────────────────────────────────────
ALPHABET_GATE = (
    "        if (!IsCursorAlphabet(value))\n"
    "        {\n"
    "            throw new FormatException(\"session/list cursor is invalid\");\n"
    "        }\n"
)
# ⚠️ 首轮 M1 用的「整段删掉」按实测 **GREEN**：'*' 那个档即使没有字母表门
# 也会被 Convert.FromBase64String 拒掉 ⇒ 那个方向本来就观测不到。
# 按 §198 换落点：上游正则 ^[A-Za-z0-9_-]+$ 只许 URL-safe，**不含 '+' 与 '/'**，
# 而 Convert.FromBase64String 接受标准字母表 ⇒ 放宽字母表门会放过一个
# 用 '+' 编码的游标，这才是真落差。
ALPHABET_GATE_WIDE = (
    "        if (!IsCursorAlphabet(value) && !value.Contains('+') && !value.Contains('/'))\n"
    "        {\n"
    "            throw new FormatException(\"session/list cursor is invalid\");\n"
    "        }\n"
)

ARRAY_GATE = "            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() != 2)\n"
ARRAY_GATE_OFF = "            if (false)\n"

NEGATIVE_GATE = "                || createdAtValue < 0\n"
NEGATIVE_GATE_OFF = ""

SAFE_GATE = "                || createdAtValue > MaxSafeInteger\n"
SAFE_GATE_OFF = ""

EMPTY_ID_GATE = "                || sessionId.GetString() is not { Length: > 0 } sessionIdText)\n"
EMPTY_ID_GATE_OFF = "                || sessionId.GetString() is not { } sessionIdText)\n"

CANONICAL_GATE = (
    "            var canonical = EncodeCursor(new AcpSessionListCursor(createdAtValue, sessionIdText));\n"
    "            if (!string.Equals(canonical, value, StringComparison.Ordinal))\n"
    "            {\n"
    "                throw new FormatException(\"session/list cursor is invalid\");\n"
    "            }\n"
)
CANONICAL_GATE_OFF = ""

# ── 排序与分页 ───────────────────────────────────────────────────────────────
SORT_TIME = "            var byTime = right.CreatedAt.CompareTo(left.CreatedAt);\n"
SORT_TIME_ASC = "            var byTime = left.CreatedAt.CompareTo(right.CreatedAt);\n"

SORT_TIE = "            return byTime != 0 ? byTime : CompareSessionIds(left.SessionId, right.SessionId);\n"
SORT_TIE_OFF = "            return byTime;\n"

AFTER_TIME = "        return entry.CreatedAt < cursor.CreatedAt\n"
AFTER_TIME_GE = "        return entry.CreatedAt <= cursor.CreatedAt\n"

AFTER_TIE = "                && CompareSessionIds(entry.SessionId, cursor.SessionId) > 0);\n"
AFTER_TIE_OFF = "                && CompareSessionIds(entry.SessionId, cursor.SessionId) >= 0);\n"

PAGE_TAKE = "        var page = remaining.Take(pageSize).ToArray();\n"
PAGE_TAKE_OFF = "        var page = remaining.ToArray();\n"

NEXT_CURSOR = "        var next = remaining.Count > page.Length ? page[^1] : null;\n"
NEXT_CURSOR_OFF = "        var next = remaining.Count > page.Length ? page[0] : null;\n"

# ── workspace ────────────────────────────────────────────────────────────────
ABSOLUTE_GATE = (
    "        if (!Path.IsPathRooted(cwd))\n"
    "        {\n"
    "            throw new ArgumentException($\"cwd must be an absolute path: {cwd}\", nameof(cwd));\n"
    "        }\n"
)
ABSOLUTE_GATE_OFF = (
    "        if (false)\n"
    "        {\n"
    "            throw new ArgumentException($\"cwd must be an absolute path: {cwd}\", nameof(cwd));\n"
    "        }\n"
)

ADDITIONAL_GATE = (
    "        if (additionalDirectories is { Count: > 0 })\n"
    "        {\n"
    "            throw new ArgumentException(\"additionalDirectories is not supported\", nameof(additionalDirectories));\n"
    "        }\n"
)
ADDITIONAL_GATE_OFF = (
    "        if (false)\n"
    "        {\n"
    "            throw new ArgumentException(\"additionalDirectories is not supported\", nameof(additionalDirectories));\n"
    "        }\n"
)

PAGESIZE_GATE = (
    "        if (resolved < 1)\n"
    "        {\n"
    "            throw new ArgumentOutOfRangeException(\n"
    "                nameof(value), resolved, \"acp: sessionListPageSize must be a positive safe integer\");\n"
    "        }\n"
)
PAGESIZE_GATE_OFF = (
    "        if (false)\n"
    "        {\n"
    "            throw new ArgumentOutOfRangeException(\n"
    "                nameof(value), resolved, \"acp: sessionListPageSize must be a positive safe integer\");\n"
    "        }\n"
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # ⚠️ 首轮 M1「整段删掉字母表门」与「M1 放宽成标准 base64 字母表」两版
    # 按实测都 **GREEN**：字母表门被「规范形态」门完全吞掉——任何含 '+' 或 '/'
    # 的游标，重编码后必然不等于原串 ⇒ 规范形态门会拒它、抛的是同一条消息。
    # 上游同样如此（Node 的 base64url 解码器也接受 '+'/'/'，但上游的规范形态
    # 比较照样拒）。按 §198「变异挑的东西本来就观测不到」不造无牙齿变异，
    # 落进账本而非变异表。
    # 数组形状门：'null' 与 '[]' 两档靠它拒。
    ("M1", "list", ARRAY_GATE, ARRAY_GATE_OFF, {'T175'}),
    # 负数档：'[-1,"id"]' 靠它拒。
    ("M2", "list", NEGATIVE_GATE, NEGATIVE_GATE_OFF, {'T175'}),
    # 安全整数上界门：超上界那一档靠它拒。
    ("M3", "list", SAFE_GATE, SAFE_GATE_OFF, {'T177'}),
    # 空会话 id 档：'[1,""]' 靠它拒。
    ("M4", "list", EMPTY_ID_GATE, EMPTY_ID_GATE_OFF, {'T175'}),
    # 规范形态门：非规范编码那档靠它拒。
    ("M5", "list", CANONICAL_GATE, CANONICAL_GATE_OFF, {'T176'}),
    # 排序方向：新到旧换成旧到新。
    ("M6", "list", SORT_TIME, SORT_TIME_ASC, {'T178', 'T179'}),
    # 同刻次序：去掉会话 id 次序 ⇒ 同刻次序不定。
    ("M7", "list", SORT_TIE, SORT_TIE_OFF, {'T179'}),
    # 续接方向：把「排在游标之后」改成「不早于游标」⇒ 边界条目重复。
    ("M8", "list", AFTER_TIME, AFTER_TIME_GE, {'T178'}),
    # 同刻续接档：比较值 > 0 改成 > 1。
    ("M9", "list", AFTER_TIE, AFTER_TIE_OFF, {'T178'}),
    # 分页条数：忽略 pageSize。
    ("M10", "list", PAGE_TAKE, PAGE_TAKE_OFF, {'T178'}),
    # 下一页游标取错条目。
    ("M11", "list", NEXT_CURSOR, NEXT_CURSOR_OFF, {'T178'}),
    # workspace 绝对路径门。
    ("M12", "list", ABSOLUTE_GATE, ABSOLUTE_GATE_OFF, {'T180'}),
    # 额外目录门。
    ("M13", "list", ADDITIONAL_GATE, ADDITIONAL_GATE_OFF, {'T180'}),
    # 每页条数门。
    ("M14", "list", PAGESIZE_GATE, PAGESIZE_GATE_OFF, {'T181'}),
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
                (RAWS / f"mut440_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut440_{label}_timeout1.log").write_text(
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
        and "Total: 66" in restore_output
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
