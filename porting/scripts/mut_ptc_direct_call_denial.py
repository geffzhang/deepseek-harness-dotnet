"""§425 定向变异：证明 PTC 直呼真入口的三条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.AgentLoop.Tests.exe`（535 条）/ `[FAIL]` 未映射全名计入 `extra` /
每轮双跑 exe 取红单交集（§252）+ 一次 TIMEOUT 自愈重跑（§261）。

⚠️ 只改 `src/Dsh.Tools` 下两个生产文件，落在**四条不同的接缝**上：
  `Collapses`（折叠判定）、`WireSchemas`（PTC 分支的 model 可见表）、
  `CreateExecution` 的折叠结局（StepKind / 错误类型 / 文案）、
  `ToolNotFoundError.ErrorCode`（稳定的机器可路由码）。
⚠️ M1 把折叠判定恒置 false，是最窄的一条：PTC 档工具体真跑。
M2 改的是 `ToolRegistry.cs` 的错误码常量 —— ⚠️ 第一版把 `Collapses`
恒置 true 想让 native 正对照也折叠，实测会 TIMEOUT（本工程有闸门判据
等工具体放行，工具体不跑就死等 4×120s）⇒ 按 §198「TIMEOUT 换落点」
改成只碰错误码字面量，不动任何工具执行路径。
M3 只碰 header.tools，M5／M7 只碰拒绝文案／错误码，都是窄证据；
M4／M6 是宽变异，按 §198 由实测红单逐位补进 `expected`、不收窄。

用法：python porting/scripts/mut_ptc_direct_call_denial.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "tools": REPO / "src/Dsh.Tools/ToolRuntime.cs",
    "registry": REPO / "src/Dsh.Tools/ToolRegistry.cs",
}
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T113": "PtcDirectCallDenialTests.APTCDirectCallNeverRunsTheToolBodyWhileANativeOneDoes",
    "T114": "PtcDirectCallDenialTests.APTCDenialIsRecordedAsTheOnlyUnknownToolResult",
    "T115": "PtcDirectCallDenialTests.TheDeniedTurnSettlesAndTheModelSeesTheDenial",
}
BY_FULL = {"Dsh.AgentLoop.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.AgentLoop\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE = {
    "Dsh.AgentLoop.Tests.ConfiguredStartFailureEdgesTests.SuppressesAConfiguredResumeFailureThatLandsAfterTeardown",
    "Dsh.AgentLoop.Tests.RequestErrorActionShapeTests.RetryAndNoRetryAreConcreteRecordsThatSurviveTheObjectBoundary",
    "Dsh.AgentLoop.Tests.RequestErrorActionShapeTests.TheWaterfallTurnsAbsenceAndWrongShapesIntoNamedErrors",
    "Dsh.AgentLoop.Tests.ReactLoopAgentTests.CancelWithoutKeepInboxClearsTheQueueAndDropsTheLatch",
    "Dsh.AgentLoop.Tests.AbortedFinishEntryChainTests.AnAdapterReportedAbortWithoutACancelledSignalEndsTheTurnAsACodedError",
}

COLLAPSES = (
    "    private bool Collapses(string name, object? scope, bool nested) =>\n"
    "        !nested\n"
    "        && ModeFor(scope) == ToolPresentationMode.Ptc\n"
    "        && !string.Equals(name, RunCodeName, StringComparison.Ordinal);"
)
# M1：恒不折叠 ⇒ PTC 档工具体真跑。
COLLAPSES_NEVER = (
    "    private bool Collapses(string name, object? scope, bool nested) =>\n"
    "        !nested\n"
    "        && false\n"
    "        && !string.Equals(name, RunCodeName, StringComparison.Ordinal);"
)
# M2：只把稳定的机器可路由码换掉（不碰任何工具执行路径，不会 TIMEOUT）。
ERROR_CODE = '    public const string ErrorCode = "UNKNOWN_TOOL";'
ERROR_CODE_BAD = '    public const string ErrorCode = "NOT_A_TOOL";'

WIRE_FILTER = (
    "            if (string.Equals(schema.Name, RunCodeName, StringComparison.Ordinal))\n"
    "            {\n"
    "                ptc.Add(schema);\n"
    "            }"
)
WIRE_FILTER_BAD = (
    "            if (true)\n"
    "            {\n"
    "                ptc.Add(schema);\n"
    "            }"
)

DENIAL_TEXT = (
    "                    $\"only `{RunCodeName}` is callable directly — "
    "call `{input.Name}` from inside a `{RunCodeName}` program instead\")));"
)
DENIAL_TEXT_SHORT = "                    \"denied by policy\")));"

FOLDED_OUTCOME = (
    "            input.Signal.IsAborted\n"
    "                ? ToolOutcomes.AbortedBeforeDispatch()\n"
    "                : ToolOutcomes.Failure(new ToolNotFoundError(\n"
    "                    input.Name,\n"
    + DENIAL_TEXT
)
FOLDED_OUTCOME_ABORTED = "            ToolOutcomes.AbortedBeforeDispatch());"
FOLDED_OUTCOME_OTHER_ERROR = (
    "            input.Signal.IsAborted\n"
    "                ? ToolOutcomes.AbortedBeforeDispatch()\n"
    "                : ToolOutcomes.Failure(new ArgumentException(\"denied\")));"
)

FOLDED_RETURN = (
    "        return new ScheduledStep(\n"
    "            StepKind.FinalResult,\n"
    "            run,\n"
    + FOLDED_OUTCOME
)
FOLDED_RETURN_READY = (
    "        return new ScheduledStep(\n"
    "            StepKind.Ready,\n"
    "            run);"
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "tools", COLLAPSES, COLLAPSES_NEVER, {"T113", "T114", "T115"}),
    ("M2", "registry", ERROR_CODE, ERROR_CODE_BAD, {"T114"}),
    ("M3", "tools", WIRE_FILTER, WIRE_FILTER_BAD, {"T113", "T115"}),
    ("M4", "tools", FOLDED_RETURN, FOLDED_RETURN_READY, {"T114", "T115"}),
    ("M5", "tools", DENIAL_TEXT, DENIAL_TEXT_SHORT, {"T114", "T115"}),
    ("M6", "tools", FOLDED_OUTCOME, FOLDED_OUTCOME_OTHER_ERROR, {"T114", "T115"}),
    ("M7", "tools", FOLDED_OUTCOME, FOLDED_OUTCOME_ABORTED, {"T114", "T115"}),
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
    # ⚠️ `ToolRuntime.cs` 在工作区是 CRLF，而本片多行锚点写的是 LF ⇒ 读入时归一。
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


# 还原按**原始行尾**写回（§425：不让工作树留下「内容没变却显示 M」的假变更）。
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

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, key, anchor, replacement, expected in MUTATIONS:
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut425_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut425_{label}_timeout1.log").write_text(
                        output + "\n=== SECOND RUN ===\n" + output_2, encoding="utf-8")
                    run_code, output = run_all()
                    run_code_2, output_2 = run_all()
                actual = reds(output) & reds(output_2)
                verdict = (
                    "TIMEOUT" if run_code == -1 or run_code_2 == -1
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            write(path, originals[restore_key])

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    _, restore_output_2 = run_all() if restore_code == 0 else (1, "")
    restore_reds = reds(restore_output) & reds(restore_output_2)
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not restore_reds
        and "Total: 535" in restore_output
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
