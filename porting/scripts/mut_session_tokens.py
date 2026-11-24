"""§626 定向变异：证明 session 令牌替换的十七条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.Llm.Replay.Tests.exe` / `[FAIL]` 未全名计入 `extra`。

⚠️ 只改一个生产文件 `src/Dsh.Llm.Replay/ReplaySessionTokens.cs`。

本片钉的是三处最容易错的：
M1 序号改成 0 基——第一个会话永远取不到；
M2 正则放宽到 `\\d+`——`{{session:0}}` 与前导零会被"替换"，而它们本该原样留着；
M3 未绑定时不抛而是原样留——字面量令牌会进到模型内容里，错误推迟很久才显形。

用法：python porting/scripts/mut_session_tokens.py [--check|--only M1]
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"tk": REPO / "src/Dsh.Llm.Replay/ReplaySessionTokens.cs"}
PROJECT = REPO / "test/Dsh.Llm.Replay.Tests/Dsh.Llm.Replay.Tests.csproj"
EXE = REPO / "test/Dsh.Llm.Replay.Tests/bin/Debug/net11.0/Dsh.Llm.Replay.Tests.exe"

TESTS = {
    "T235": "ReplaySessionTokensTests.OrdinalOneMapsToTheFirstBoundSession",
    "T236": "ReplaySessionTokensTests.OrdinalTwoMapsToTheSecondBoundSession",
    "T237": "ReplaySessionTokensTests.OrdinalZeroIsNotAToken",
    "T238": "ReplaySessionTokensTests.ALeadingZeroIsNotAToken",
    "T239": "ReplaySessionTokensTests.AnUnboundOrdinalThrowsInsteadOfLeaking",
    "T240": "ReplaySessionTokensTests.AnIndexBeyondTheListAlsoThrows",
    "T241": "ReplaySessionTokensTests.SeveralTokensInOneStringAllResolve",
    "T242": "ReplaySessionTokensTests.TailTextAroundATokenIsKept",
    "T243": "ReplaySessionTokensTests.ToolArgumentsAndNameAreBothReplaced",
    "T244": "ReplaySessionTokensTests.ReasoningTextIsReplaced",
    "T245": "ReplaySessionTokensTests.ABlockInsideBlockEndIsReplaced",
    "T246": "ReplaySessionTokensTests.AThrowEntrysChunksAreAlsoReplaced",
    "T247": "ReplaySessionTokensTests.AHangEntryPassesThroughUntouched",
    "T248": "ReplaySessionTokensTests.EntriesWithoutTokensPassThrough",
    "T249": "ReplaySessionTokensTests.ContainsTokenSeesEveryCarrier",
    "T250": "ReplaySessionTokensTests.AUsageChunkNeedsNoReplacement",
    "T251": "ReplaySessionTokensTests.NullArgumentsAreRejected",
}
BY_FULL = {"Dsh.Llm.Replay.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Llm\.Replay\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # 序号改成 0 基
    ("M1", "tk",
     "            var live = ordinal - 1 < liveSessionIds.Count ? liveSessionIds[ordinal - 1] : null;\n",
     "            var live = ordinal < liveSessionIds.Count ? liveSessionIds[ordinal] : null;\n",
     {'T235', 'T236', 'T241', 'T242', 'T243', 'T244', 'T245', 'T246'}),
    # 正则放宽到 \d+
    ("M2", "tk",
     '    [GeneratedRegex(@"\\{\\{session:([1-9]\\d*)\\}\\}", RegexOptions.CultureInvariant)]\n',
     '    [GeneratedRegex(@"\\{\\{session:(\\d+)\\}\\}", RegexOptions.CultureInvariant)]\n',
     {'T237', 'T238'}),
    # 未绑定不抛
    ("M3", "tk",
     "            if (live is null)\n"
     "            {\n"
     "                throw new InvalidOperationException(\n"
     "                    $\"llm-replay: session token {{{{session:{ordinal}}}}} was used before that recorded session bound\");\n"
     "            }\n"
     "\n"
     "            return live;\n",
     "            return live ?? match.Value;\n",
     {'T239', 'T240'}),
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
    src = (REPO / "test/Dsh.Llm.Replay.Tests/ReplaySessionTokensTests.cs").read_text(encoding="utf-8")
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
