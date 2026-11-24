"""§620 定向变异：证明紧凑流记录展开的十条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.Ai.Tests.exe` / `[FAIL]` 未映射全名计入 `extra`。

⚠️ 只改一个生产文件 `src/Dsh.Ai/AssistantStreamExpansion.cs`。

本片钉的是「时间戳累加」与「name 缺席不是空串」这两件最容易错的事。
M1 是最要紧的一条：**不累加 dt 不会抛任何异常**，只会让整段时间轴塌成一个点。
M2 打「每条记录自己算时钟」——做成跨记录累加会让第二段整体偏移。
M3 打 name 缺席被伪造成空串。

用法：python porting/scripts/mut_assistant_stream_expansion.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "exp": REPO / "src/Dsh.Ai/AssistantStreamExpansion.cs",
}
PROJECT = REPO / "test/Dsh.Ai.Tests/Dsh.Ai.Tests.csproj"
EXE = REPO / "test/Dsh.Ai.Tests/bin/Debug/net11.0/Dsh.Ai.Tests.exe"

TESTS = {
    "T150": "AssistantStreamExpansionTests.RawChunksKeepTheirOwnTime",
    "T151": "AssistantStreamExpansionTests.TextRunAccumulatesIntervals",
    "T152": "AssistantStreamExpansionTests.ReasoningRunBecomesReasoningDeltas",
    "T153": "AssistantStreamExpansionTests.ToolCallRunCarriesIdAndArguments",
    "T154": "AssistantStreamExpansionTests.AnAbsentToolNameStaysNull",
    "T155": "AssistantStreamExpansionTests.MixedRecordsKeepSourceOrder",
    "T156": "AssistantStreamExpansionTests.EachRunRestartsItsOwnClock",
    "T157": "AssistantStreamExpansionTests.AnEmptyStreamYieldsNothing",
    "T158": "AssistantStreamExpansionTests.AMismatchedIntervalCountIsRejected",
    "T159": "AssistantStreamExpansionTests.NullStreamIsRejected",
}
BY_FULL = {"Dsh.Ai.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Ai\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

# 本片是纯映射，无已知偶发族。
UNSTABLE: set[str] = set()

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # 不累加间隔：所有成员落在 Time0 上，**不抛异常**。
    ("M1", "exp",
     "                    time += run.Dt[index - 1];\n",
     "                    time += 0;\n",
     {'T151', 'T153', 'T156'}),
    # 跨记录累加：第二条记录的 Time0 被忽略。
    ("M2", "exp",
     "            var time = run.Time0;\n",
     "            var time = chunks.Count == 0 ? run.Time0 : chunks[^1].Time + 1;\n",
     {'T156'}),
    # name 缺席被伪造成空串。
    ("M3", "exp",
     "            tool.Index, tool.Id, tool.Name, tool.Args[index]),\n",
     "            tool.Index, tool.Id, tool.Name ?? string.Empty, tool.Args[index]),\n",
     {'T154'}),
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
        path = SOURCES[key]
        raw = path.read_bytes().decode("utf-8")
        hits = raw.count(anchor)
        if hits != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {hits}")
            problems += 1
        if anchor == replacement:
            print(f"ANCHOR {label}: replacement equals anchor")
            problems += 1

    src = (REPO / "test/Dsh.Ai.Tests/AssistantStreamExpansionTests.cs").read_text(encoding="utf-8")
    declared = set(re.findall(r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\(", src))
    tagged = {name.split(".")[-1] for name in TESTS.values()}
    missing = declared - tagged
    if missing:
        print("TAGS these test methods have no tag: " + ", ".join(sorted(missing)))
        problems += 1
    if problems == 0:
        print("ANCHOR CHECK OK")
    else:
        print(f"ANCHOR CHECK problems={problems}")
    return problems


def main() -> int:
    args = sys.argv[1:]
    if "--check" in args:
        return 1 if check_anchors() else 0

    only = None
    if "--only" in args:
        only = args[args.index("--only") + 1]

    if check_anchors():
        return 1

    if build() != 0:
        print("base build failed; nothing to do")
        return 1

    baseline = run_tests()
    if baseline:
        print(f"baseline not clean ({sorted(baseline)}); aborting")
        return 1
    print(f"BASELINE green; expected={len(TESTS)}")

    verdicts: list[tuple[str, set[str], set[str], bool]] = []
    for label, key, anchor, replacement, expected in MUTATIONS:
        if only and label != only:
            continue
        path = SOURCES[key]
        saved = path.read_bytes()
        try:
            raw = saved.decode("utf-8")
            path.write_bytes(raw.replace(anchor, replacement, 1).encode("utf-8"))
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
        if not ok:
            bad += 1
        print(f"{label}: {'RED' if actual else 'GREEN'} expected={sorted(expected)} "
              f"actual={sorted(actual)} missed={sorted(missed)} extra={sorted(extra)} "
              f"{'OK' if ok else 'NOT-DISCRIMINATING'}")
    print(f"problems={bad}")
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
