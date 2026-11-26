r"""§659 定向变异：`/goal` 命令的判据都能红。

M1 控制字改前缀匹配；M2 描述文案；M3 不记原始输入；M4 show 偷写目标；
M5 活动目标不再拒绝替换；M6 Rounds 两数写反；M7 已完成目标走 edit；
M8 缺文案的 edit 被当成新建；M9 "无目标可清"变成失败；M10 领域拒绝不再翻译；
M11 捕获面扩到所有异常；M12 提示里的 armed/disarmed 两支互换；
M13 永远渲染 armed；M14 不输出阻断理由；M15 缺状态提示里不带动作名。
"""

from __future__ import annotations

import re
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mut_support import (  # noqa: E402
    assert_tag_table_matches, baseline_ok as check_baseline, build_source_only,
    count_test_methods, install_output, locate_output,
)

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"command": REPO / "src/Dsh.Goal.Command/GoalCommand.cs"}
SOURCE_PROJECT = REPO / "src/Dsh.Goal.Command/Dsh.Goal.Command.csproj"
EXE = REPO / "test/Dsh.Goal.Command.Tests/bin/Debug/net11.0/Dsh.Goal.Command.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Goal.Command.Tests/bin/Debug/net11.0"
TEST_FILES = [REPO / "test/Dsh.Goal.Command.Tests/GoalCommandTests.cs"]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Goal\.Command\.Tests\.GoalCommandTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]", re.M)
METHOD_PATTERN = (
    r"\[(?:Fact|Theory)[^\]]*\]\s*\n(?:\s*\[[^\]]*\]\s*\n)*\s*"
    r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\("
)
TAGS = {
    "T2242RegistersOneCommandWithItsDeclaredMetadataAndDisposesIt": "T2242",
    "T2243ShowsAnEmptyStatusWithoutTouchingTheSession": "T2243",
    "T2244CreatesATrimmedObjectiveAndRefusesSilentReplacement": "T2244",
    "T2245TreatsOnlyExactControlWordsAsControls": "T2245",
    "T2246EditsInlineRequiresAnObjectiveAndReplacesACompletedGoal": "T2246",
    "T2247ReturnsDirectMissingStateResultsForPauseResumeAndClear": "T2247",
    "T2248PausesResumesClearsAndConvertsExpectedRejections": "T2248",
    "T2249ShowsEveryDurablePhaseAndDistinguishesDisarmedActive": "T2249",
    "T2250DoesNotTurnUnexpectedImplementationFailuresIntoCommandResults": "T2250",
}

# M1：以 pause 开头就当暂停（上游是整词相等）——T2245。
PAUSE_EXACT = """        if (string.Equals(input, "pause", StringComparison.OrdinalIgnoreCase))"""
PAUSE_PREFIX = """        // 变异 M1：以 pause 开头就暂停。
        if (input.StartsWith("pause", StringComparison.OrdinalIgnoreCase))"""
# M2：描述文案漂一格——T2242。
DESCRIPTION = """    public const string Description = "Set or view the goal for a long-running task";"""
DESCRIPTION_OFF = """    // 变异 M2：描述文案漂掉。
    public const string Description = "Set or view the goal of a long-running task";"""
# M3：不记原始输入（`command/run` 里读不回文案）——T2242。
RECORD_INPUT = """            RecordInput: true));"""
RECORD_INPUT_OFF = """            // 变异 M3：不记原始输入。
            RecordInput: false));"""
# M4：show 在空状态下偷写一个目标——T2243。
SHOW = """                GoalVerb.Show => current is null
                    ? new CommandResult(true, $"No goal is currently set.\\n{GoalCommandLine.Usage}")
                    : GoalCommandRender.RenderGoal("Goal", current),"""
SHOW_OFF = """                // 变异 M4：show 顺手建一个目标。
                GoalVerb.Show => current is null
                    ? GoalCommandRender.RenderGoal(
                        "Goal created", goals.Create(agent, new CreateGoalRequest("placeholder")))
                    : GoalCommandRender.RenderGoal("Goal", current),"""
# M5：活动目标也允许被替换——T2244。
CREATE_GUARD = """        if (current is not null && current.Phase != GoalPhase.Complete)"""
CREATE_GUARD_OFF = """        // 变异 M5：不再拒绝替换未完成的目标。
        if (false && current is not null && current.Phase != GoalPhase.Complete)"""
# M6：Rounds 的两个数写反——T2244/T2249。
ROUNDS = """        lines.Add($"Rounds: {goal.RoundsStarted}/{goal.MaxGoalRounds}");"""
ROUNDS_OFF = """        // 变异 M6：两个数写反。
        lines.Add($"Rounds: {goal.MaxGoalRounds}/{goal.RoundsStarted}");"""
# M7：已完成的目标也走 edit（而不是新建一个）——T2246。
EDIT_COMPLETE = """        // 已完成的目标不能"编辑"——直接开一个新的（上游同一分支）。
        if (current.Phase == GoalPhase.Complete)
        {
            return GoalCommandRender.RenderGoal("Goal created", goals.Create(agent, new CreateGoalRequest(objective)));
        }

"""
EDIT_COMPLETE_OFF = """        // 变异 M7：已完成的目标也走 edit。
"""
# M8：缺文案的 edit 被当成新建——T2246。
INVALID_EDIT = """                GoalVerb.InvalidEdit => new CommandResult(
                    false,
                    $"Goal editing requires a replacement objective.\\n{GoalCommandLine.Usage}"),"""
INVALID_EDIT_OFF = """                // 变异 M8：缺文案的 edit 被当成新建目标。
                GoalVerb.InvalidEdit => GoalCommandRender.RenderGoal(
                    "Goal created", goals.Create(agent, new CreateGoalRequest("edit"))),"""
# M9："没有目标可清"变成失败——T2247。
CLEAR_EMPTY = """                    ? new CommandResult(true, "No goal to clear.")"""
CLEAR_EMPTY_OFF = """                    // 变异 M9：把它当成失败。
                    ? new CommandResult(false, "No goal to clear.")"""
# M10：领域拒绝原样抛，不翻成命令结果——T2248。
DOMAIN_CATCH = """        catch (GoalError)
        {
            // ⚠️ 措辞里**不提**具体原因。领域错误带 id 与阶段，对用户没意义；
            //    对排查有意义的那条已经在会话日志里（goal/change 之前的那次 appends 失败/拒绝）。
            return new CommandResult(
                false,
                "The goal command is not valid for the current state. "
                + "Run /goal to view available commands.");
        }"""
DOMAIN_CATCH_OFF = """        // 变异 M10：领域拒绝原样抛给宿主。
        catch (OperationCanceledException)
        {
            throw;
        }"""
# M11：捕获面扩到所有异常——T2250。
DOMAIN_CATCH_WIDE = """        catch (Exception)
        {
            // 变异 M11：把实现故障也翻成可预期的命令结果。
            return new CommandResult(
                false,
                "The goal command is not valid for the current state. "
                + "Run /goal to view available commands.");
        }"""
# M12：提示里的 armed/disarmed 两支互换——T2249。
HINT = """        GoalPhase.Active => goal.Activation == GoalActivation.Armed
            ? "/goal edit <objective>, /goal pause, /goal clear"
            : "/goal edit <objective>, /goal resume, /goal clear","""
HINT_OFF = """        // 变异 M12：两支互换。
        GoalPhase.Active => goal.Activation == GoalActivation.Armed
            ? "/goal edit <objective>, /goal resume, /goal clear"
            : "/goal edit <objective>, /goal pause, /goal clear","""
# M13：永远渲染 armed——T2249。
ACTIVATION = """        lines.Add($"Activation: {(goal.Activation == GoalActivation.Armed ? "armed" : "disarmed")}");"""
ACTIVATION_OFF = """        // 变异 M13：永远渲染 armed。
        lines.Add("Activation: armed");"""
# M14：不输出阻断理由——T2249。
BLOCKER = """        if (goal.Phase == GoalPhase.Blocked)
        {
            var reason = goal.BlockedReason
                ?? throw new InvalidOperationException("blocked goal is missing its reason");
            lines.Add($"Blocker: {reason.Code}: {reason.Message}");
        }
"""
BLOCKER_OFF = """        // 变异 M14：不输出阻断理由。
"""
# M15：缺状态提示里不带动作名——T2246/T2247。
MISSING = """        new(false, $"No goal is currently set; /goal {action} requires one. {GoalCommandLine.Usage}");"""
MISSING_OFF = """        // 变异 M15：提示里不带动作名。
        new(false, $"No goal is currently set; /goal requires one. {GoalCommandLine.Usage}");"""

MUTATIONS = [
    ("M1", "command", PAUSE_EXACT, PAUSE_PREFIX, {"T2245"}),
    ("M2", "command", DESCRIPTION, DESCRIPTION_OFF, {"T2242"}),
    ("M3", "command", RECORD_INPUT, RECORD_INPUT_OFF, {"T2242"}),
    ("M4", "command", SHOW, SHOW_OFF, {"T2243"}),
    ("M5", "command", CREATE_GUARD, CREATE_GUARD_OFF, {"T2244"}),
    ("M6", "command", ROUNDS, ROUNDS_OFF, {"T2244", "T2249"}),
    ("M7", "command", EDIT_COMPLETE, EDIT_COMPLETE_OFF, {"T2246"}),
    ("M8", "command", INVALID_EDIT, INVALID_EDIT_OFF, {"T2246"}),
    ("M9", "command", CLEAR_EMPTY, CLEAR_EMPTY_OFF, {"T2247"}),
    ("M10", "command", DOMAIN_CATCH, DOMAIN_CATCH_OFF, {"T2248"}),
    ("M11", "command", DOMAIN_CATCH, DOMAIN_CATCH_WIDE, {"T2250"}),
    ("M12", "command", HINT, HINT_OFF, {"T2249"}),
    ("M13", "command", ACTIVATION, ACTIVATION_OFF, {"T2249"}),
    ("M14", "command", BLOCKER, BLOCKER_OFF, {"T2249"}),
    ("M15", "command", MISSING, MISSING_OFF, {"T2246", "T2247"}),
]


def build():
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Goal.Command"), TEST_OUTPUT)
    except (FileNotFoundError, RuntimeError) as error:
        return 1, f"{output}\nINSTALL FAILED: {error}"
    return 0, output


def wait_writable(path, attempts=40):
    for _ in range(attempts):
        try:
            with path.open("ab"):
                pass
            return
        except PermissionError:
            time.sleep(0.25)
    raise TimeoutError(path)


def run_all():
    try:
        proc = subprocess.run([str(EXE)], cwd=str(REPO), capture_output=True, text=True,
                              encoding="utf-8", errors="replace", timeout=180)
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    if proc.returncode != 0 and "Total:" not in (proc.stdout + proc.stderr):
        return -2, proc.stdout + proc.stderr + f"\nCRASH rc={proc.returncode}\n"
    return 0, proc.stdout + proc.stderr


def reds(output):
    return {TAGS[m.rsplit(".", 1)[-1]] for m in FAIL_RE.findall(output)
            if m.rsplit(".", 1)[-1] in TAGS}


def read(path):
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path, text):
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    payload = raw.encode("utf-8")
    for attempt in range(12):
        try:
            path.write_bytes(payload)
            return
        except PermissionError:
            time.sleep(0.25 * (attempt + 1))
    raise RuntimeError("write failed")


def main():
    originals = {key: read(path) for key, path in SOURCES.items()}
    problems = assert_tag_table_matches(TAGS, TEST_FILES, method_pattern=METHOD_PATTERN)
    if problems:
        for problem in problems:
            print("TAGS:", problem)
        return 2
    only = None
    if len(sys.argv) > 2 and sys.argv[1] == "--only":
        only = sys.argv[2]
    if "--check" in sys.argv:
        bad = 0
        for label, key, anchor, _r, _e in MUTATIONS:
            if only and label != only:
                continue
            count = originals[key].count(anchor)
            if count != 1:
                print(f"ANCHOR {label}: got {count}")
                bad += 1
        print("ANCHOR CHECK ok" if not bad else f"problems={bad}")
        return 0 if not bad else 2

    rc, out = build()
    if rc != 0:
        print("BASELINE BUILD-FAIL\n" + out[-2000:])
        return 3
    rc, out = run_all()
    ok, issues = check_baseline([out], EXPECTED_TEST_COUNT, label="baseline")
    for issue in issues:
        print("BASELINE", issue)
    if rc != 0 or not ok:
        print(f"BASELINE FAILED rc={rc} expected={EXPECTED_TEST_COUNT}")
        return 3
    print(f"BASELINE ok expected={EXPECTED_TEST_COUNT}")

    failures = 0
    for label, key, anchor, replacement, expected in MUTATIONS:
        if only and label != only:
            continue
        path = SOURCES[key]
        mutated = originals[key].replace(anchor, replacement)
        assert mutated != originals[key]
        print(f"-- {label} --")
        try:
            wait_writable(path)
            write(path, mutated)
            rc, out = build()
            if rc != 0:
                print(f"{label}: BUILD FAILED\n{out[-3000:]}")
                failures += 1
                continue
            rc, out = run_all()
            if rc != 0:
                print(f"{label}: RUN FAILED\n{out[-3000:]}")
                failures += 1
                continue
            observed = reds(out)
            verdict = "ok" if observed == expected else "MISMATCH"
            print(f"{label}: red={sorted(observed)} expected={sorted(expected)} {verdict}")
            if observed != expected:
                print(f"  missing={sorted(expected - observed)} extra={sorted(observed - expected)}")
                print(out[-3000:])
                failures += 1
        finally:
            wait_writable(path)
            write(path, originals[key])
    rc, out = build()
    if rc != 0:
        print("RESTORE BUILD FAILED")
        return 4
    print(f"MUTATION DONE problems={failures}")
    return 0 if failures == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
