r"""§656 定向变异：GoalService 创建与回放的判据都能红。

M1 create 的"已完成才可替换"前置失效；M2 活身份检查失效；M3 失败状态不再拒绝访问；
M4 资格边沿不做"只在真正变化时发"的抑制；M5 提交后不按 seq 匹配推进激活。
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
SOURCES = {"service": REPO / "src/Dsh.Goal.Service/GoalService.cs"}
SOURCE_PROJECT = REPO / "src/Dsh.Goal.Service/Dsh.Goal.Service.csproj"
EXE = REPO / "test/Dsh.Goal.Service.Tests/bin/Debug/net11.0/Dsh.Goal.Service.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Goal.Service.Tests/bin/Debug/net11.0"
TEST_FILES = [REPO / "test/Dsh.Goal.Service.Tests/GoalServiceCreationTests.cs"]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Goal\.Service\.Tests\.GoalServiceCreationTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]", re.M)
METHOD_PATTERN = (
    r"\[(?:Fact|Theory)[^\]]*\]\s*\n(?:\s*\[[^\]]*\]\s*\n)*\s*"
    r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\("
)
TAGS = {
    "DoesNotActivateWithoutTheProjectionRegistry": "T2216",
    "AppliesTheConfiguredDefaultAndWritesOneDurableGoalChange": "T2217",
    "Uses256RoundsByDefaultAndValidatesCreateInputInsideCreate": "T2218",
    "RejectsInvalidDirectConfiguration": "T2219",
    "ReadsTheWholeCurrentGoalAndDisarmsWithoutARevision": "T2220",
    "DisarmsLiveActivationOnTheSessionStartEdge": "T2221",
    "RequiresTheExactLiveRegistryInstance": "T2222",
    "EmitsOneActivationEdgeWhenTheGoalIsCreated": "T2223",
    "SuppressesAnActivationEdgeThatDoesNotChangeTheValue": "T2224",
}

# M1：没装投影注册表时不报错（用 strict:false 拿 null 也继续）——T2216。
PROJ_GATE = """        _projections = ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)
            ?? throw new InvalidOperationException(
                "goal requires the sessionProjections service; load SessionProjectionRegistry first");"""
PROJ_GATE_OFF = """        // 变异 M1：缺投影注册表就现造一个（服务会真的起来）。
        _projections = ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName, strict: false)
            ?? new SessionProjectionRegistry(ctx);"""
# M2：忽略配置默认值，恒用 256 —— T2217。
DEFAULT = """        _defaultMaxGoalRounds = GoalValidation.ResolveDefaultMaxGoalRounds(config.DefaultMaxGoalRounds);"""
DEFAULT_OFF = """        // 变异 M2：忽略配置默认值。
        _defaultMaxGoalRounds = 256;"""
# M3：create 不校验输入 —— T2218。
VALIDATE = """        var spec = GoalValidation.ResolveCreateGoal(request.Objective, request.MaxGoalRounds, _defaultMaxGoalRounds);"""
VALIDATE_OFF = """        // 变异 M3：create 不校验输入（原样收下）。
        var spec = new ResolvedCreateGoal(request.Objective, request.MaxGoalRounds is { } cap ? (int)cap : _defaultMaxGoalRounds);"""
# M4：disarm 也写一条持久修订 —— T2220。
DISARM = """        AssertLive(agent);
        SetActivation(agent.Session, GoalActivation.Disarmed);
        return View(State(agent.Session), RuntimeState(agent.Session));"""
DISARM_OFF = """        AssertLive(agent);
        // 变异 M4：disarm 也写一条 revise（把当前目标原样再提交一遍）。
        var currentState = State(agent.Session);
        if (currentState is not null)
        {
            return CommitCurrent(agent, currentState, RuntimeState(agent.Session), "resume", WithPhase(currentState.Goal, currentState.Goal.Phase), GoalActivation.Disarmed);
        }

        SetActivation(agent.Session, GoalActivation.Disarmed);
        return View(State(agent.Session), RuntimeState(agent.Session));"""
# M5：agent/created 不再撤资格 —— T2221。
CREATED = """            if (args is [AgentCreatedPayload created])
            {
                SetActivation(created.Agent.Session, GoalActivation.Disarmed);
            }"""
CREATED_OFF = """            // 变异 M5：session-start 边沿不撤资格。
            _ = args;"""
# M6：活身份只比 id —— T2222。
LIVE = """        if (!ReferenceEquals(_agents.Get(agent.Id), agent))"""
LIVE_OFF = """        // 变异 M6：只比 id，不比实例。
        if (_agents.Get(agent.Id) is null)"""
# M7：资格边沿不抑制重复 —— T2223。
EDGE = """        if (runtime.Activation == activation)
        {
            return;
        }

        runtime.Activation = activation;"""
EDGE_OFF = """        // 变异 M7：不抑制重复边沿。
        runtime.Activation = activation;"""

MUTATIONS = [
    ("M2", "service", DEFAULT, DEFAULT_OFF, {"T2217", "T2219"}),
    ("M3", "service", VALIDATE, VALIDATE_OFF, {"T2217", "T2218"}),
    ("M4", "service", DISARM, DISARM_OFF, {"T2220"}),
    ("M5", "service", CREATED, CREATED_OFF, {"T2221"}),
    ("M6", "service", LIVE, LIVE_OFF, {"T2222"}),
    ("M7", "service", EDGE, EDGE_OFF, {"T2224"}),
]


def build():
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Goal.Service"), TEST_OUTPUT)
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
                              encoding="utf-8", errors="replace", timeout=120)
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
