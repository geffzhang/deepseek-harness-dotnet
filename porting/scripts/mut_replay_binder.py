"""§625 定向变异：证明绑定状态机的十五条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.Llm.Replay.Tests.exe` / `[FAIL]` 未映射全名计入 `extra`。

⚠️ 只改一个生产文件 `src/Dsh.Llm.Replay/ReplaySessionBinder.cs`。

本片钉的是三处：
M1 匿名调用各绑一条脚本——单会话场景会在第二次调用时撞上「脚本耗尽」，而那本来正常；
M2 游标改成「取完再自增」——错误信息里的 #N 会差一；
M3 AssertConsumed 只报第一条就返回——一次修好一个问题的循环很贵。

用法：python porting/scripts/mut_replay_binder.py [--check|--only M1]
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"bd": REPO / "src/Dsh.Llm.Replay/ReplaySessionBinder.cs"}
PROJECT = REPO / "test/Dsh.Llm.Replay.Tests/Dsh.Llm.Replay.Tests.csproj"
EXE = REPO / "test/Dsh.Llm.Replay.Tests/bin/Debug/net11.0/Dsh.Llm.Replay.Tests.exe"

TESTS = {
    "T220": "ReplaySessionBinderTests.CallsWithoutASessionIdShareOneScript",
    "T221": "ReplaySessionBinderTests.DistinctSessionsClaimScriptsInFirstCallOrder",
    "T222": "ReplaySessionBinderTests.ASessionKeepsItsOwnCursor",
    "T223": "ReplaySessionBinderTests.AnUnrecordedSessionIsReportedNotThrown",
    "T224": "ReplaySessionBinderTests.TheUnrecordedMessageCountsSessionsInHumanOrdinal",
    "T225": "ReplaySessionBinderTests.AnExhaustedScriptIsReportedWithTheCallOrdinal",
    "T226": "ReplaySessionBinderTests.AssertConsumedAcceptsAFullyDrivenFixture",
    "T227": "ReplaySessionBinderTests.AssertConsumedReportsScriptsNeverBound",
    "T228": "ReplaySessionBinderTests.AssertConsumedReportsSessionsThatDidNotDrainTheirScript",
    "T229": "ReplaySessionBinderTests.AssertConsumedNamesTheAnonymousSessionAsSuch",
    "T230": "ReplaySessionBinderTests.AssertConsumedReportsBothProblemsAtOnce",
    "T231": "ReplaySessionBinderTests.LiveSessionIdsGrowAsSessionsBind",
    "T232": "ReplaySessionBinderTests.TheAnonymousKeyNeverPollutesLiveSessionIds",
    "T233": "ReplaySessionBinderTests.AnEmptyScriptListAcceptsNoCalls",
    "T234": "ReplaySessionBinderTests.NullScriptsAreRejected",
}
BY_FULL = {"Dsh.Llm.Replay.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Llm\.Replay\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # 匿名调用各绑一条
    ("M1", "bd",
     "        var key = sessionId ?? AnonymousKey;\n",
     "        var key = sessionId ?? $\"anon-{_nextScript}\";\n",
     {'T220', 'T229', 'T232'}),
    # 游标取完再自增（越界判定仍用旧值，所以只体现为"少一次可播"）
    ("M2", "bd",
     "        var index = state.Cursor;\n"
     "        state.Cursor += 1;\n",
     "        var index = state.Cursor + 1;\n"
     "        state.Cursor += 1;\n",
     {'T220', 'T221', 'T222', 'T223', 'T225', 'T231', 'T232'}),
    # AssertConsumed 只报第一条（报告前先短路）
    ("M3", "bd",
     "        foreach (var pair in _bound)\n"
     "        {\n"
     "            var state = pair.Value;\n",
     "        foreach (var pair in problems.Count > 0 ? [] : _bound)\n"
     "        {\n"
     "            var state = pair.Value;\n",
     {'T230'}),
]

BUILD_TIMEOUT = 600


def run(cmd: list[str], cwd: Path, timeout: int) -> subprocess.CompletedProcess[str]:
    return subprocess.run(cmd, cwd=str(cwd), capture_output=True, text=True, timeout=timeout)


def build() -> int:
    return run(["dotnet", "build", str(PROJECT), "--no-restore", "-v", "q"], REPO, BUILD_TIMEOUT).returncode


def run_tests() -> set[str]:
    result = run([str(EXE)], REPO, 300)
    text = result.stdout + result.stderr
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(text)}


def check_anchors() -> int:
    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
        raw = SOURCES[key].read_bytes().decode("utf-8")
        if raw.count(anchor) != 1:
            print(f"ANCHOR {label}: expected 1 hit, got {raw.count(anchor)}")
            problems += 1
    src = (REPO / "test/Dsh.Llm.Replay.Tests/ReplaySessionBinderTests.cs").read_text(encoding="utf-8")
    declared = set(re.findall(r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\(", src))
    missing = declared - {name.split(".")[-1] for name in TESTS.values()}
    if missing:
        print("TAGS missing: " + ", ".join(sorted(missing)))
        problems += 1
    print("ANCHOR CHECK OK" if problems == 0 else f"ANCHOR CHECK problems={problems}")
    return problems


def main() -> int:
    args = sys.argv[1:]
    if "--check" in args:
        return 1 if check_anchors() else 0
    only = args[args.index("--only") + 1] if "--only" in args else None
    if check_anchors():
        return 1
    if build() != 0:
        print("base build failed")
        return 1
    if run_tests():
        print("baseline not clean; aborting")
        return 1
    print(f"BASELINE green; expected={len(TESTS)}")

    verdicts: list[tuple[str, set[str], set[str], bool]] = []
    for label, key, anchor, replacement, expected in MUTATIONS:
        if only and label != only:
            continue
        path = SOURCES[key]
        saved = path.read_bytes()
        try:
            path.write_bytes(saved.decode("utf-8").replace(anchor, replacement, 1).encode("utf-8"))
            if build() != 0:
                verdicts.append((label, expected, set(), False))
                print(f"{label}: BUILD-FAIL")
                continue
            verdicts.append((label, expected, run_tests(), True))
        finally:
            path.write_bytes(saved)
            build()

    print("")
    print("=== VERDICT TABLE ===")
    bad = 0
    for label, expected, actual, built in verdicts:
        missed, extra = expected - actual, actual - expected
        ok = built and not missed and not extra
        bad += 0 if ok else 1
        print(f"{label}: {'RED' if actual else 'GREEN'} expected={sorted(expected)} "
              f"actual={sorted(actual)} missed={sorted(missed)} extra={sorted(extra)} "
              f"{'OK' if ok else 'NOT-DISCRIMINATING'}")
    print(f"problems={bad}")
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
