"""§621 定向变异：证明回放脚本推导的九条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.Session.Json.Tests.exe` / `[FAIL]` 未映射全名计入 `extra`。

⚠️ 只改一个生产文件 `src/Dsh.Session.Json/ReplayScriptDerivation.cs`。

本片钉的是两条容易被"优化"掉的规则：
M1 去掉 finish 校验——**没有 finish 的流会被静默接受**，重放时调用方会挂住；
M2 按 turn/step 去重——**重试场景少一条**，而那正是重试测试要的那一条；
M3 让空流也进脚本——后续每条都会喂给错误的调用（整体错位一格）。

用法：python porting/scripts/mut_replay_derivation.py [--check|--only M1]
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "deriv": REPO / "src/Dsh.Session.Json/ReplayScriptDerivation.cs",
}
PROJECT = REPO / "test/Dsh.Session.Json.Tests/Dsh.Session.Json.Tests.csproj"
EXE = REPO / "test/Dsh.Session.Json.Tests/bin/Debug/net11.0/Dsh.Session.Json.Tests.exe"

TESTS = {
    "T160": "ReplayScriptDerivationTests.OneMessageBecomesOneScriptEntry",
    "T161": "ReplayScriptDerivationTests.BothEventKindsContribute",
    "T162": "ReplayScriptDerivationTests.RetriedAttemptsOnTheSameTurnAndStepEachGetAnEntry",
    "T163": "ReplayScriptDerivationTests.EntriesKeepSourceOrder",
    "T164": "ReplayScriptDerivationTests.AStreamWithoutFinishIsRejected",
    "T165": "ReplayScriptDerivationTests.TheRejectionNamesTheOffendingSeq",
    "T166": "ReplayScriptDerivationTests.EventsThatCarryNoStreamAreIgnored",
    "T167": "ReplayScriptDerivationTests.AnEmptySessionYieldsAnEmptyScript",
    "T168": "ReplayScriptDerivationTests.NullEventsAreRejected",
}
BY_FULL = {"Dsh.Session.Json.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Session\.Json\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # 去掉 finish 校验
    ("M1", "deriv",
     "            RequireTerminator(chunks, @event);\n",
     "",
     {'T164', 'T165'}),
    # 按 turn/step 去重（真正模拟那条被禁止的「优化」）
    ("M2", "deriv",
     r"""        var script = new List<IReadOnlyList<TimedChunk>>();

        foreach (var @event in events)
        {
            IReadOnlyList<AssistantStreamRecord>? stream = @event switch
            {
                AssistantMessageEvent message => message.Stream,
                AssistantAttemptEvent attempt => attempt.Stream,
                _ => null,
            };

            if (stream is null || stream.Count == 0)
            {
                // ⚠️ 空流**不是**"一次内容为空的调用"——那是"这条事件不带流"。
                //    把它塞进脚本会让调用顺序整体错位一格，后续每条都喂给了错误的调用。
                continue;
            }

            var chunks = AssistantStreamExpansion.Expand(stream);
            RequireTerminator(chunks, @event);
            script.Add(chunks);""",
     r"""        var script = new List<IReadOnlyList<TimedChunk>>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var @event in events)
        {
            IReadOnlyList<AssistantStreamRecord>? stream = @event switch
            {
                AssistantMessageEvent message => message.Stream,
                AssistantAttemptEvent attempt => attempt.Stream,
                _ => null,
            };

            if (stream is null || stream.Count == 0)
            {
                // ⚠️ 空流**不是**"一次内容为空的调用"——那是"这条事件不带流"。
                //    把它塞进脚本会让调用顺序整体错位一格，后续每条都喂给了错误的调用。
                continue;
            }

            var chunks = AssistantStreamExpansion.Expand(stream);
            RequireTerminator(chunks, @event);
            var key = @event switch
            {
                AssistantMessageEvent message => $"{message.Turn}/{message.Step}",
                AssistantAttemptEvent attempt => $"{attempt.Turn}/{attempt.Step}",
                _ => string.Empty,
            };
            if (seen.Add(key)) script.Add(chunks);""",
     {'T161', 'T162'}),
    # 空流也进脚本
    ("M3", "deriv",
     "            if (stream is null || stream.Count == 0)\n",
     "            if (stream is null)\n",
     {'T166'}),
]

BUILD_TIMEOUT = 600


def run(cmd: list[str], cwd: Path, timeout: int) -> subprocess.CompletedProcess[str]:
    return subprocess.run(cmd, cwd=str(cwd), capture_output=True, text=True, timeout=timeout)


def build(quiet: bool = True) -> int:
    result = run(["dotnet", "build", str(PROJECT), "--no-restore", "-v", "q"], REPO, BUILD_TIMEOUT)
    if not quiet and result.returncode != 0:
        print(result.stdout[-3000:], result.stderr[-2000:])
    return result.returncode


def run_tests() -> set[str]:
    result = run([str(EXE)], REPO, 300)
    text = result.stdout + result.stderr
    reds: set[str] = set()
    for full in FAIL_RE.findall(text):
        reds.add(BY_FULL.get(full, full))
    return reds


def check_anchors() -> int:
    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
        raw = SOURCES[key].read_bytes().decode("utf-8")
        hits = raw.count(anchor)
        if hits != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {hits}")
            problems += 1

    src = (REPO / "test/Dsh.Session.Json.Tests/ReplayScriptDerivationTests.cs").read_text(encoding="utf-8")
    declared = set(re.findall(r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\(", src))
    tagged = {name.split(".")[-1] for name in TESTS.values()}
    missing = declared - tagged
    if missing:
        print("TAGS these test methods have no tag: " + ", ".join(sorted(missing)))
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
        missed = expected - actual
        extra = actual - expected
        ok = built and not missed and not extra
        bad += 0 if ok else 1
        print(f"{label}: {'RED' if actual else 'GREEN'} expected={sorted(expected)} "
              f"actual={sorted(actual)} missed={sorted(missed)} extra={sorted(extra)} "
              f"{'OK' if ok else 'NOT-DISCRIMINATING'}")
    print(f"problems={bad}")
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
