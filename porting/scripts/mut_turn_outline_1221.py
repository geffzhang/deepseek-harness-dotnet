r"""§1221 N037 turnOutline 投影单元（session-turn-outline／projection 对应物）加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.Session.TurnOutline.Tests.TurnOutlineProjectionTests），
仅 RESTORE 跑 Dsh.Session.TurnOutline.Tests 全量作为无隐藏 collateral 兜底。

变异设计（19 路，每路唯一锚点）：
- M1221-A：turn/start 顺序守卫从 <= 放宽到 <（允许同回合号边界）→ T3401/T3412 应红。
- M1221-B：assistant 同草稿静默守卫去掉（重复草稿返回新状态）→ T3400 应红。
- M1221-C：user/message 来源守卫去掉（非人类来源也当提示）→ T3397/T3413 应红。
- M1221-D：user/message 仅填首发提示守卫去掉（steering 覆盖首提示）→ T3393/T3398/T3413 应红。
- M1221-E：turn/end 同回复静默守卫去掉（相等回复也重建条目）→ T3400 应红。
- M1221-F：turn/end 无草稿早退守卫去掉（空草稿边界仍造新状态）→ T3413 应红。
- M1221-G：turn/start 不清草稿（沿用旧草稿）→ T3412 应红。
- M1221-H：preview 循环顶端预算闸门失效（不提前标记未读完）→ T3400/T3411 应红。
- M1221-I：preview 块间连接去掉空格（两块直接拼接）→ T3410 应红。
- M1221-J：preview 空白折叠整体跳过（直接用原始拼接文本，纯空白提示不再归一成空）→ T3396/T3399/T3400/T3410/T3411/T3413 应红。
- M1221-K：preview 空白集合从 JS 换成 .NET char.IsWhiteSpace → T3410 应红。
- M1221-L：preview 截断切片长度从 limit-1 错成 limit → T3395/T3396/T3411 应红。
- M1221-M：preview 未读完分支的省略号错成叹号 → T3400/T3411 应红。
- M1221-N：条目 schema 精确键集退化成只数数量（放过多余键）→ T3407/T3408 应红。
- M1221-O：条目 schema 严格递增守卫从 <= 放宽到 <（允许相等回合号）→ T3404/T3407/T3408 应红。
- M1221-P：条目 schema 提示预算从 50 放宽到 51 → T3407 应红。
- M1221-R：单元只改草稿时不再复用视图引用（把视图缓存记录整块拿掉）→ T3398/T3400/T3405 应红。
- M1221-S：状态版本从 2 错成 1 → T3391/T3404/T3405 应红。
- M1221-T：插件注册漏传 caller（卸载插件后键仍在）→ T3403 应红。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
FOLD = REPO / "src/Dsh.Session.TurnOutline/TurnOutlineFold.cs"
PREVIEW = REPO / "src/Dsh.Session.TurnOutline/TurnOutlinePreview.cs"
SCHEMAS = REPO / "src/Dsh.Session.TurnOutline/TurnOutlineSchemas.cs"
UNIT = REPO / "src/Dsh.Session.TurnOutline/TurnOutlineProjectionUnit.cs"
PLUGIN = REPO / "src/Dsh.Session.TurnOutline/TurnOutlinePlugin.cs"
PROJECT = REPO / "test/Dsh.Session.TurnOutline.Tests/Dsh.Session.TurnOutline.Tests.csproj"
EXE = REPO / "test/Dsh.Session.TurnOutline.Tests/bin/Debug/net11.0/Dsh.Session.TurnOutline.Tests.exe"
CLASSES = [
    "Dsh.Session.TurnOutline.Tests.TurnOutlineProjectionTests",
]
BASELINE_TOTAL = 49

T3391 = "T3391ServesAnEmptyOutlineAndItsCheckpointRowBeforeAnyTurnStarts"
T3393 = "T3393FoldsEachTurnWithItsBoundarySeqFirstPromptAndTurnEndResponse"
T3395 = "T3395ReadsABoundedSliceOfOneOversizedTextBlockInsteadOfTheWholePayload"
T3396 = "T3396CollapsesWhitespaceAndCapsPreviewsAtTheirCardBudgetsWithAnEllipsis"
T3397 = "T3397IgnoresNonHumanUserMessageSourcesAndPreTurnPrompts"
T3398 = "T3398PushesAtMostThreeTimesPerTurnBoundaryPromptAndSettledResponse"
T3399 = "T3399KeepsQuietOnADraftlessTurnEndAndAnEmptyInTurnPrompt"
T3400 = "T3400BoundsPreviewReadingAndKeepsRepeatedOrEmptyDraftsQuiet"
T3401 = "T3401SkipsABoundaryThatDoesNotAdvanceTheTurnNumber"
T3403 = "T3403HasNoTurnOutlineKeyWithoutThePluginAndDropsItWhenThePluginUnloads"
T3404 = "T3404RejectsAPersistedCheckpointWhoseTurnsAreNotStrictlyIncreasing"
T3405 = "T3405DeclaresItsSharedKeyVersionInitShapeAndTurnsOnlyWireView"
T3407 = "T3407StateSchemaRejectsIncompleteExtraOrImpossibleRows"
T3408 = "T3408ViewSchemaRejectsMalformedOutOfBudgetOrUnsortedEntries"
T3410 = "T3410PreviewJoinsTextBlocksSkipsNonTextAndCollapsesJsWhitespace"
T3411 = "T3411PreviewCapsAtItsBudgetSliceTrimEndAndMarksUnreadRemainder"
T3412 = "T3412StartsANewTurnResettingDraftAndRejectsNonAdvancingBoundaries"
T3413 = "T3413LeavesIgnoredPromptsAndDraftlessTurnEndsUntouched"

MUTATIONS = [
    (
        "M1221-A", FOLD,
        "                if (last is not null && start.Turn <= last.Turn)",
        "                if (last is not null && start.Turn < last.Turn)",
        {T3401, T3412},
    ),
    (
        "M1221-B", FOLD,
        "                if (draft.Length == 0 || draft == state.Draft)",
        "                if (draft.Length == 0)",
        {T3400},
    ),
    (
        "M1221-C", FOLD,
        "                if (user.Message.Source.Kind != \"user\")\n"
        "                {\n"
        "                    return state;\n"
        "                }\n\n",
        "",
        {T3397, T3413},
    ),
    (
        "M1221-D", FOLD,
        "                if (last.Prompt.Length != 0)\n"
        "                {\n"
        "                    return state;\n"
        "                }\n\n",
        "",
        {T3393, T3398, T3413},
    ),
    (
        "M1221-E", FOLD,
        "                if (last is null || last.Response == state.Draft)",
        "                if (last is null)",
        {T3400},
    ),
    (
        "M1221-F", FOLD,
        "                if (state.Draft.Length == 0)\n"
        "                {\n"
        "                    return state;\n"
        "                }\n\n",
        "",
        {T3413},
    ),
    (
        "M1221-G", FOLD,
        "                return new TurnOutlineState(turns, string.Empty);\n"
        "            }\n\n"
        "            case UserMessageEvent user:",
        "                return new TurnOutlineState(turns, state.Draft);\n"
        "            }\n\n"
        "            case UserMessageEvent user:",
        {T3412},
    ),
    (
        "M1221-H", PREVIEW,
        "            if (text.Length >= limit * 2)",
        "            if (text.Length >= int.MaxValue)",
        {T3400, T3411},
    ),
    (
        "M1221-I", PREVIEW,
        "            text += text.Length == 0 ? chunk : \" \" + chunk;",
        "            text += chunk;",
        {T3410},
    ),
    (
        "M1221-J", PREVIEW,
        "        var normalized = CollapseWhitespace(text);",
        "        var normalized = text;",
        {T3396, T3399, T3400, T3410, T3411, T3413},
    ),
    (
        "M1221-K", PREVIEW,
        "            if (JsText.IsWhitespace(c))\n"
        "            {\n"
        "                pendingSpace = true;\n"
        "                continue;\n"
        "            }",
        "            if (char.IsWhiteSpace(c))\n"
        "            {\n"
        "                pendingSpace = true;\n"
        "                continue;\n"
        "            }",
        {T3410},
    ),
    (
        "M1221-L", PREVIEW,
        "            return TrimEnd(JsText.Slice(normalized, 0, limit - 1)) + \"…\";",
        "            return TrimEnd(JsText.Slice(normalized, 0, limit)) + \"…\";",
        {T3395, T3396, T3411},
    ),
    (
        "M1221-M", PREVIEW,
        "        return unread ? normalized + \"…\" : normalized;",
        "        return unread ? normalized + \"!\" : normalized;",
        {T3400, T3411},
    ),
    (
        "M1221-N", SCHEMAS,
        "            if (item is not JsonObject entry || !TurnOutlineJson.HasExactKeys(entry, TurnOutlineJson.EntryKeys))",
        "            if (item is not JsonObject entry || entry.Count < TurnOutlineJson.EntryKeys.Length)",
        {T3407, T3408},
    ),
    (
        "M1221-O", SCHEMAS,
        "            if (turn <= previous)",
        "            if (turn < previous)",
        {T3404, T3407, T3408},
    ),
    (
        "M1221-P", SCHEMAS,
        "            if (prompt.Length > TurnOutlinePreview.PromptPreviewLimit)",
        "            if (prompt.Length > TurnOutlinePreview.PromptPreviewLimit + 1)",
        {T3407},
    ),
    (
        "M1221-R", UNIT,
        "        if (state is not null && ReferenceEquals(next.Turns, current.Turns))\n"
        "        {\n"
        "            var view = ViewOf(state);\n"
        "            if (view is not null)\n"
        "            {\n"
        "                _views.Add(nextNode, view);\n"
        "            }\n"
        "        }\n\n",
        "",
        {T3398, T3400, T3405},
    ),
    (
        "M1221-S", UNIT,
        "    public const int ProjectionStateVersion = 2;",
        "    public const int ProjectionStateVersion = 1;",
        {T3391, T3404, T3405},
    ),
    (
        "M1221-T", PLUGIN,
        "            _ = projections.Register(TurnOutlineProjectionUnit.Instance, ctx);",
        "            _ = projections.Register(TurnOutlineProjectionUnit.Instance);",
        {T3403},
    ),
]

FAIL_RE = re.compile(r"^\s+([A-Za-z0-9_.]+?)(?:\(.*\))? \[FAIL\]", re.M)


def build() -> tuple[int, str, float]:
    started = time.monotonic()
    cmd = ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore",
           "-nodeReuse:false", "-p:UseSharedCompilation=false"]
    proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                          encoding="utf-8", errors="replace", timeout=600)
    return proc.returncode, proc.stdout + proc.stderr, time.monotonic() - started


def run_one(fast: bool, log_name: str) -> tuple[int, str, float, int | None]:
    cmd = [str(EXE)]
    if fast:
        for name in CLASSES:
            cmd += ["-class", name]
    started = time.monotonic()
    output = ""
    proc_code = -1
    for attempt in range(2):
        try:
            proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                                  encoding="utf-8", errors="replace", timeout=420)
            output = proc.stdout + proc.stderr
            proc_code = proc.returncode
            break
        except subprocess.TimeoutExpired:
            if attempt == 1:
                raise
            output = "TIMEOUT-RETRY"
    (LOGDIR / f"{log_name}.log").write_text(output, encoding="utf-8")
    match = re.search(r"Total:\s*(\d+),", output)
    return proc_code, output, time.monotonic() - started, (int(match.group(1)) if match else None)


def reds(output: str) -> set[str]:
    return {full.rsplit(".", 1)[-1] for full in FAIL_RE.findall(output)}


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        raw = handle.read()
    newline = "\r\n" if "\r\n" in raw else "\n"
    return raw.replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {path: read(path) for _, path, _, _, _ in MUTATIONS}
    for label, path, anchor, replacement, _ in MUTATIONS:
        hits = originals[path][0].count(anchor)
        if hits != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={hits} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    started = time.monotonic()
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, build_out, build_s = build()
                if code != 0:
                    rows.append((label, expected, None, "BUILD-FAIL", build_s, 0.0))
                    print(f"{label} BUILD-FAIL\n{build_out[-1000:]}")
                    continue
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1221_{label}_scope")
                actual = reds(output)
                verdict = "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict, build_s, run_s))
                print(f"{label} build={build_s:.1f}s run={run_s:.1f}s total={total} "
                      f"actual={sorted(actual)} expected={sorted(expected)}", flush=True)
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out, restore_build_s = build()
    restore_run_code, output, restore_run_s, baseline_total = run_one(
        fast=False, log_name="mut1221_RESTORE_full")
    baseline_reds = reds(output)
    restore_ok = (
        restore_code == 0
        and restore_run_code == 0
        and not baseline_reds
        and baseline_total == BASELINE_TOTAL
    )
    print(f"RESTORE build={restore_code} run={restore_run_code} baseline_ok={restore_ok} "
          f"build_s={restore_build_s:.1f}s run_s={restore_run_s:.1f}s "
          f"total={baseline_total} reds={sorted(baseline_reds)}", flush=True)
    if not restore_ok:
        print(restore_out[-800:])
        print(output[-800:])

    ok = restore_ok
    for label, expected, actual, verdict, build_s, run_s in rows:
        if verdict == "BUILD-FAIL":
            ok = False
            print(f"{label}: BUILD-FAIL")
            continue
        missed = expected - actual
        extra = actual - expected
        good = verdict == "RED" and not missed and not extra
        ok &= good
        print(f"{label} {verdict} missed={sorted(missed)} extra={sorted(extra)} "
              f"elapsed={build_s + run_s:.1f}s {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"TOTAL elapsed={time.monotonic() - started:.1f}s")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
