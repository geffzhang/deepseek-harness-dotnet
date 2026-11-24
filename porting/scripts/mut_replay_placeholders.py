"""§622 定向变异：证明占位符解析的十五条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.Session.Json.Tests.exe` / `[FAIL]` 未映射全名计入 `extra`。

⚠️ 只改一个生产文件 `src/Dsh.Session.Json/ReplayPlaceholders.cs`。

本片钉的是三条"看起来可以随便实现"的规则：
M1 取第一次匹配而不是最后一次——多轮会话会拿到过期值；
M2 用整段匹配而不是捕获组——"从已知文本里抠值"就失效；
M3 按第一个 `}}` 定界而不是连续的 `}` 之后——花括号量词会被截断成非法模式。

用法：python porting/scripts/mut_replay_placeholders.py [--check|--only M1]
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"ph": REPO / "src/Dsh.Session.Json/ReplayPlaceholders.cs"}
PROJECT = REPO / "test/Dsh.Session.Json.Tests/Dsh.Session.Json.Tests.csproj"
EXE = REPO / "test/Dsh.Session.Json.Tests/bin/Debug/net11.0/Dsh.Session.Json.Tests.exe"

TESTS = {
    "T170": "ReplayPlaceholdersTests.APlaceholderIsReplacedByIdentityPattern",
    "T171": "ReplayPlaceholdersTests.TheLastMatchWinsNotTheFirst",
    "T172": "ReplayPlaceholdersTests.TheFirstCaptureGroupWinsOverTheWholeMatch",
    "T173": "ReplayPlaceholdersTests.ABraceQuantifierDoesNotTruncateThePattern",
    "T174": "ReplayPlaceholdersTests.SeveralPlaceholdersInOneStringAllResolve",
    "T175": "ReplayPlaceholdersTests.TailTextAfterAPlaceholderIsKept",
    "T176": "ReplayPlaceholdersTests.APatternThatMatchesNothingFailsLoud",
    "T177": "ReplayPlaceholdersTests.AnInvalidPatternNamesThePattern",
    "T178": "ReplayPlaceholdersTests.AnUnterminatedPlaceholderFailsLoud",
    "T179": "ReplayPlaceholdersTests.ToolArgumentsAreAlsoResolved",
    "T180": "ReplayPlaceholdersTests.AToolNameCanCarryAPlaceholder",
    "T181": "ReplayPlaceholdersTests.EntriesWithoutPlaceholdersPassThrough",
    "T182": "ReplayPlaceholdersTests.ContainsPlaceholderSeesEveryCarrier",
    "T183": "ReplayPlaceholdersTests.TheCorpusJoinsLeavesWithNewlines",
    "T184": "ReplayPlaceholdersTests.NullArgumentsAreRejected",
}
BY_FULL = {"Dsh.Session.Json.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Session\.Json\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # 取第一次匹配
    ("M1", "ph",
     "        foreach (Match match in regex.Matches(corpus))\n"
     "        {\n"
     "            last = match;\n"
     "        }\n",
     "        last = regex.Match(corpus);\n"
     "        if (!last.Success) last = null;\n",
     {'T171', 'T173'}),
    # 用整段而不是捕获组
    ("M2", "ph",
     "        return last.Groups.Count > 1 && last.Groups[1].Success\n"
     "            ? last.Groups[1].Value\n"
     "            : last.Value;\n",
     "        return last.Value;\n",
     {'T172', 'T174', 'T175', 'T180'}),
    # 按第一个 }} 定界
    ("M3", "ph",
     "            while (close + Close.Length < text.Length && text[close + Close.Length] == '}')\n"
     "            {\n"
     "                close += 1;\n"
     "            }\n",
     "",
     {'T173'}),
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
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(text)}


def check_anchors() -> int:
    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
        raw = SOURCES[key].read_bytes().decode("utf-8")
        if raw.count(anchor) != 1:
            print(f"ANCHOR {label}: expected 1 hit, got {raw.count(anchor)}")
            problems += 1
    src = (REPO / "test/Dsh.Session.Json.Tests/ReplayPlaceholdersTests.cs").read_text(encoding="utf-8")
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
