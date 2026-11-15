"""§429 定向变异：证明 C363 效果树枚举的三条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.AgentLoop.Tests.exe`（547 条）/ `[FAIL]` 未映射全名计入 `extra` /
每轮双跑 exe 取红单交集（§252）+ 一次 TIMEOUT 自愈重跑（§261）。

⚠️ 只改四个生产文件：`EffectHandle.cs`（Child 归集）、`Fiber.cs`（GetEffects）、
`Effect.cs`（EffectMeta）、`AgentLoop.cs`（延后恢复接线），全部 LF。
M1/M2/M5 是 `case Effect.Child` 三行里各自去掉一件事；
M3/M7 分别让枚举返回死条目、让 meta 不再是活节点；
M4 把真入口接线退回旧的 Effect.Disposer；M6 是宽变异。

用法：python porting/scripts/mut_effect_tree.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "handle": REPO / "src/Dsh.Cordis/EffectHandle.cs",
    "fiber": REPO / "src/Dsh.Cordis/Fiber.cs",
    "effect": REPO / "src/Dsh.Cordis/Effect.cs",
    "loop": REPO / "src/Dsh.AgentLoop/AgentLoop.cs",
}
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T125": "EffectTreeEnumerationTests.ADeferredResumeNestsItsChildFiberUnderTheLabeledOwnerEffect",
    "T126": "EffectTreeEnumerationTests.GetEffectsEnumeratesOnlyLiveEffectsAndRetiresDisposedOwners",
    "T127": "EffectTreeEnumerationTests.NestedChildrenFormARecursiveTreeWithoutDuplicatingTopLevelEntries",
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

CHILD_BODY = (
    "                fiber.DetachEffect(child.Handle);\n"
    "                Meta.Children.Add(child.Handle.Meta);\n"
    "                _disposers.Add(() => child.Handle.DisposeAsync());\n"
    "                return;"
)
CHILD_NO_DETACH = (
    "                Meta.Children.Add(child.Handle.Meta);\n"
    "                _disposers.Add(() => child.Handle.DisposeAsync());\n"
    "                return;"
)
CHILD_NO_META = (
    "                fiber.DetachEffect(child.Handle);\n"
    "                _disposers.Add(() => child.Handle.DisposeAsync());\n"
    "                return;"
)
CHILD_WRONG_LABEL = (
    "                fiber.DetachEffect(child.Handle);\n"
    "                Meta.Children.Add(new EffectMeta(child.Handle.Label + \"!\"));\n"
    "                _disposers.Add(() => child.Handle.DisposeAsync());\n"
    "                return;"
)

LIVE_FILTER = "            if (slot is IEffectHandle handle && !handle.IsDisposed)"
LIVE_FILTER_BAD = "            if (slot is IEffectHandle handle)"

# ⚠️ M7 第一版改 EffectHandle 的 `Meta => new(label)` 会触发 CS9124
# （primary constructor 参数被捕获进封闭类型状态）。换到 EffectMeta 本身：
# 让 Children 每次返回一个新的空列表，同样使 children 永远为空。
LIVE_NODE = "    public List<EffectMeta> Children { get; } = [];"
LIVE_NODE_BAD = "    public List<EffectMeta> Children => [];"

ENUMERATE = (
    "        var result = new List<EffectMeta>();\n"
    "        foreach (var slot in _disposables)"
)
ENUMERATE_BAD = (
    "        var result = new List<EffectMeta>();\n"
    "        foreach (var slot in Array.Empty<IDisposalSlot>())"
)

LOOP_CHILD = (
    "                    return new Effect.Child(\n"
    "                        fiber.OwnerEffect\n"
    "                        ?? throw new InvalidOperationException(\"deferred resume fiber has no owner effect\"));"
)
LOOP_CHILD_BAD = "                    return new Effect.Disposer(() => new ValueTask(fiber.DisposeAsync()));"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "handle", CHILD_BODY, CHILD_NO_DETACH, {'T125', 'T126', 'T127'}),
    ("M2", "handle", CHILD_BODY, CHILD_NO_META, {'T125', 'T126', 'T127'}),
    ("M3", "fiber", LIVE_FILTER, LIVE_FILTER_BAD, {'T126', 'T127'}),
    ("M4", "loop", LOOP_CHILD, LOOP_CHILD_BAD, {'T125'}),
    ("M5", "handle", CHILD_BODY, CHILD_WRONG_LABEL, {'T125', 'T126', 'T127'}),
    ("M6", "fiber", ENUMERATE, ENUMERATE_BAD, {'T125', 'T126', 'T127'}),
    ("M7", "effect", LIVE_NODE, LIVE_NODE_BAD, {'T125', 'T126', 'T127'}),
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
                (RAWS / f"mut429_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut429_{label}_timeout1.log").write_text(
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
        and "Total: 547" in restore_output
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
