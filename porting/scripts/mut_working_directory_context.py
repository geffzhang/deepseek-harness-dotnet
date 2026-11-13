"""§405 定向变异：证明「working-directory:current 上下文贡献」六条新判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按原始字节还原 / 显式 LF 读写 /
`[FAIL]` 未映射全名计入 `extra`。

⚠️ 只改一个生产文件 `WorkingDirectoryService.cs`，只跑一个 exe
   `Dsh.WorkingDirectory.Tests`（12 条 = §404 的 6 条 + §405 的 6 条）。
   `TESTS` 把 12 条全部登记，避免「变异顺带红了旧判据」被误报成 `extra`。
⚠️ M6 只把 `prompt.Context(..., caller)` 的 `caller` 去掉，是最窄的一条：
   注册改挂全局层，卸载插件 fiber 后上下文仍在 ⇒ 只该红 T6。

用法：python porting/scripts/mut_working_directory_context.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCE = REPO / "src/Dsh.WorkingDirectory/WorkingDirectoryService.cs"
PROJECT = REPO / "test/Dsh.WorkingDirectory.Tests/Dsh.WorkingDirectory.Tests.csproj"
EXE = REPO / "test/Dsh.WorkingDirectory.Tests/bin/Debug/net11.0/Dsh.WorkingDirectory.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

PREFIX = "Dsh.WorkingDirectory.Tests.WorkingDirectoryProjectionTests."
CONTEXT_PREFIX = "Dsh.WorkingDirectory.Tests.WorkingDirectoryContextTests."

TESTS = {
    "T1": CONTEXT_PREFIX + "RendersTheCurrentDirectoryIntoTheContextSnapshotButNotTheSystemPrompt",
    "T2": CONTEXT_PREFIX + "TheContextFollowsTheCommittedDirectoryInsteadOfTheImmutableHeader",
    "T3": CONTEXT_PREFIX + "ARequiredContextSurvivesRuntimeContextSuppressionWhileOptionalOnesDoNot",
    "T4": CONTEXT_PREFIX + "VariableLookingDirectoryNamesStayLiteralInTheSnapshot",
    "T5": CONTEXT_PREFIX + "QuotesAndBackslashesInTheDirectoryUseTheJsonStringifyShape",
    "T6": CONTEXT_PREFIX + "DisposingThePluginRemovesTheContextContribution",
    "T7": PREFIX + "HeaderInitializesTheWireViewWhileGetSuppliesTheDeploymentFallback",
    "T8": PREFIX + "ReplayRestoresTheLastCommittedDirectoryWithoutRewritingTheHeader",
    "T9": PREFIX + "OnlyACommittedDirectoryChangeMovesTheWireView",
    "T10": PREFIX + "RejectsARelativeOrNonStringDeploymentDefaultAtLoad",
    "T11": PREFIX + "DisposingThePluginRemovesTheWireKeyAndTheService",
    "T12": PREFIX + "PersistedRowsMustBeAbsoluteBeforeTheyBecomeWireValues",
}
BY_FULL = {name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.WorkingDirectory\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

GET_STATE = "ContextText(Get(subject.Session))"
NAME_LINE = "                Name = ContextName,"
REQUIRED_LINE = "                Required = true,"
INTERPOLATE_LINE = "                Interpolate = false,"
JSON_QUOTE_RENDER = "SessionJsonText.Render(new SessionJsonString(directory))"
CALLER_TAIL = """                        : string.Empty),
            },
            caller);"""
NO_AGENT_LINE = "                        : string.Empty),"

# (label, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, set[str]]] = [
    (
        # M1 正文改读会话头：投影状态变更后上下文停在原值。
        "M1", GET_STATE,
        "ContextText(subject.Session.Header.Cwd ?? DefaultDirectory)",
        {"T2"},
    ),
    (
        # M2 放开插值：目录里的 {{unknown}} 会在渲染时抛「变量未注册」。
        # ⚠️ 【首轮实测】T1 显式断言 `assembly.Contexts[0].Interpolate == false`
        #   ⇒ 稳定 collateral，按 §198 逐条点名补进 expected，不冒充额外判别性。
        "M2", INTERPOLATE_LINE,
        "                Interpolate = true,",
        {"T1", "T4"},
    ),
    (
        # M3 去掉 required：关掉可选运行时上下文时这条也被压掉。
        "M3", REQUIRED_LINE,
        "                Required = false,",
        {"T3"},
    ),
    (
        # M4 名字拼错：装配结果里的具名贡献逐字不对。
        "M4", NAME_LINE,
        '                Name = "working-directory:stale",',
        {"T1"},
    ),
    (
        # M5 只把 JSON.stringify 等价物换成朴素拼引号：句子骨架不变，
        # 只有含引号/反斜杠的目录会被写坏 ⇒ 最窄证据。
        # ⚠️ 【首轮实测】原落点"丢掉句点"被六条判据逐字钉住 ⇒ 全红（宽变异），
        #   按 §198 换落点、收窄到只碰目标分支，不冒充判别性。
        "M5", JSON_QUOTE_RENDER,
        '"\\\"" + directory + "\\\""',
        {"T5"},
    ),
    (
        # M6 注册不挂插件 fiber：卸载之后上下文还留在全局层（C233/C294 同款）。
        "M6", CALLER_TAIL,
        """                        : string.Empty),
            });""",
        {"T6"},
    ),
    (
        # M7 没有装配主体时也给出后备目录：无 Agent 档不再是空快照。
        "M7", NO_AGENT_LINE,
        "                        : ContextText(DefaultDirectory)),",
        {"T1"},
    ),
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
            encoding="utf-8", errors="replace", timeout=90,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(output)}


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read()


def write(path: Path, text: str) -> None:
    with path.open("w", encoding="utf-8", newline="\n") as handle:
        handle.write(text)


def main() -> int:
    original = read(SOURCE)

    problems = 0
    for label, anchor, replacement, _ in MUTATIONS:
        count = original.count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, anchor, replacement, expected in MUTATIONS:
            write(SOURCE, original.replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut405_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}")
            finally:
                write(SOURCE, original)
    finally:
        write(SOURCE, original)

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and "Total: 12" in restore_output
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-1000:])
        print(restore_output[-1000:])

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
