"""§623 定向变异：证明 override sidecar 的十七条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.Session.Json.Tests.exe` / `[FAIL]` 未映射全名计入 `extra`。

⚠️ 只改一个生产文件 `src/Dsh.Session.Json/ReplayOverride.cs`。

本片钉的是三个"看起来可以宽松一点"的地方：
M1 `at >= 长度` 判越界——把**追加**误判成越界，录完再补一条的重试场景就写不出来；
M2 去掉重复检查——同一个 at 写两次，后者静默赢；
M3 键集改成"至少包含"——拼错字段名变成静默忽略。

用法：python porting/scripts/mut_replay_override.py [--check|--only M1]
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"ov": REPO / "src/Dsh.Session.Json/ReplayOverride.cs"}
PROJECT = REPO / "test/Dsh.Session.Json.Tests/Dsh.Session.Json.Tests.csproj"
EXE = REPO / "test/Dsh.Session.Json.Tests/bin/Debug/net11.0/Dsh.Session.Json.Tests.exe"

TESTS = {
    "T190": "ReplayOverrideTests.ABareArrayIsAWholeScriptReplacement",
    "T191": "ReplayOverrideTests.APatchesObjectIsAnAugmentation",
    "T192": "ReplayOverrideTests.AtEqualLengthAppendsRatherThanFailing",
    "T193": "ReplayOverrideTests.AtBeyondLengthIsRejected",
    "T194": "ReplayOverrideTests.DuplicatePatchIndexesAreRejected",
    "T195": "ReplayOverrideTests.APatchReplacesInPlaceWithoutDisturbingNeighbours",
    "T196": "ReplayOverrideTests.ApplyDoesNotMutateTheDerivedList",
    "T197": "ReplayOverrideTests.AThrowEntryCarriesMessageAndCode",
    "T198": "ReplayOverrideTests.AcceptedIsTriStateNotBoolean",
    "T199": "ReplayOverrideTests.AHangEntryCanNameAReadyFile",
    "T200": "ReplayOverrideTests.AHangEntryWithoutAReadyFileIsLegal",
    "T201": "ReplayOverrideTests.AnExtraKeyMakesTheEntryIllegal",
    "T202": "ReplayOverrideTests.AnUnknownKindIsRejected",
    "T203": "ReplayOverrideTests.AnUnknownChunkTypeIsRejected",
    "T204": "ReplayOverrideTests.ANegativeOrFractionalAtIsRejected",
    "T205": "ReplayOverrideTests.AMalformedDocumentIsRejected",
    "T206": "ReplayOverrideTests.NullArgumentsAreRejected",
}
BY_FULL = {"Dsh.Session.Json.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Session\.Json\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # at >= 长度 判越界
    ("M1", "ov",
     "            if (patch.At > script.Count)\n",
     "            if (patch.At >= script.Count)\n",
     {'T192'}),
    # 去掉重复检查
    ("M2", "ov",
     "            if (!seen.Add(patch.At))\n"
     "            {\n"
     "                throw new InvalidOperationException(\n"
     "                    $\"llm-replay: duplicate override patch index {patch.At}: {source}\");\n"
     "            }\n",
     "            _ = seen.Add(patch.At);\n",
     {'T194'}),
    # 键集改成"至少包含"
    ("M3", "ov",
     "        if (value.Entries.Count != keys.Count)\n"
     "        {\n"
     "            return false;\n"
     "        }\n",
     "",
     {'T201'}),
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
    src = (REPO / "test/Dsh.Session.Json.Tests/ReplayOverrideTests.cs").read_text(encoding="utf-8")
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
