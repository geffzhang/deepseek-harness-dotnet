"""§624 定向变异：证明回放条目播放的十条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.Llm.Replay.Tests.exe` / `[FAIL]` 未映射全名计入 `extra`。

⚠️ 只改一个生产文件 `src/Dsh.Llm.Replay/ReplayEntryPlayer.cs`。

本片钉的是「顺序」与「时机」：
M1 throw 先抛后吐——调用方会看到一个**空流**，而真实场景里它已经看到了部分输出；
M2 取消检查放到 yield 之后——取消晚一个 chunk；
M3 hang 不再等待——超时/取消测试失去"永不返回"的形状。

用法：python porting/scripts/mut_replay_player.py [--check|--only M1]
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"pl": REPO / "src/Dsh.Llm.Replay/ReplayEntryPlayer.cs"}
PROJECT = REPO / "test/Dsh.Llm.Replay.Tests/Dsh.Llm.Replay.Tests.csproj"
EXE = REPO / "test/Dsh.Llm.Replay.Tests/bin/Debug/net11.0/Dsh.Llm.Replay.Tests.exe"

TESTS = {
    "T210": "ReplayEntryPlayerTests.AChunksEntryYieldsEveryChunkInOrder",
    "T211": "ReplayEntryPlayerTests.AChunksEntryWithNoChunksYieldsNothing",
    "T212": "ReplayEntryPlayerTests.AThrowEntryYieldsItsChunksBeforeThrowing",
    "T213": "ReplayEntryPlayerTests.AThrowEntryWithNoChunksThrowsImmediately",
    "T214": "ReplayEntryPlayerTests.AHangEntryYieldsItsTwoChunksThenWaitsForever",
    "T215": "ReplayEntryPlayerTests.ACancelledSignalStopsBeforeTheFirstChunk",
    "T216": "ReplayEntryPlayerTests.GCancellationBetweenChunksIsObserved",
    "T217": "ReplayEntryPlayerTests.PaceIsConsultedOncePerChunk",
    "T218": "ReplayEntryPlayerTests.AThrowingPaceStopsTheStream",
    "T219": "ReplayEntryPlayerTests.NullEntryIsRejected",
}
BY_FULL = {"Dsh.Llm.Replay.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Llm\.Replay\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # throw 先抛后吐
    ("M1", "pl",
     "                foreach (var chunk in thrown.Chunks)\n"
     "                {\n"
     "                    await GateAsync(token, pace);\n"
     "                    yield return chunk;\n"
     "                }\n"
     "\n"
     "                throw new LlmError(thrown.Message, thrown.Code);\n",
     "                throw new LlmError(thrown.Message, thrown.Code);\n",
     {'T212'}),
    # 取消检查挪到 yield 之后（用 pace 先跑一次模拟"晚一拍"）
    ("M2", "pl",
     "        token.ThrowIfCancellationRequested();\n"
     "        if (pace is not null)\n"
     "        {\n"
     "            await pace(token).ConfigureAwait(false);\n"
     "        }\n"
     "\n"
     "        token.ThrowIfCancellationRequested();\n",
     "        if (pace is not null)\n"
     "        {\n"
     "            await pace(token).ConfigureAwait(false);\n"
     "        }\n",
     {'T215', 'T216'}),
    # hang 不再等待
    ("M3", "pl",
     "                await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);\n"
     "                yield break;\n",
     "                yield break;\n",
     {'T214'}),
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
    src = (REPO / "test/Dsh.Llm.Replay.Tests/ReplayEntryPlayerTests.cs").read_text(encoding="utf-8")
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
