"""§630 定向变异：证明 `disabled` 两半互斥的三条判据各自能红。

同套纪律：**读时归一化成 \\n、写回时按原始行尾还原**（§627 的教训）。

⚠️ 只改一个生产文件 `src/Dsh.Config/EntryPatcher.cs`。

本片钉的是 `C379`：上游 `disabled` 是**一个键两种载体**（布尔或表达式对象），
写什么就把另一个整个换掉；本仓拆成 `Disabled` / `DisabledExpression` 两个字段，
覆盖时必须两半一起处理，否则会留下「两个字段同时为真」而表达式优先 ⇒
打上去的布尔被静默压掉（上游 `dsh-headless` 打 `dsh-base` 的 `hmr` 正是这个形状）。

用法：python porting/scripts/mut_patcher_disabled.py [--check|--only M1]
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"p": REPO / "src/Dsh.Config/EntryPatcher.cs"}
PROJECT = REPO / "test/Dsh.Config.Tests/Dsh.Config.Tests.csproj"
EXE = REPO / "test/Dsh.Config.Tests/bin/Debug/net11.0/Dsh.Config.Tests.exe"

TESTS = {
    "T277": "EntryPatcherTests.Apply_WhenABooleanOverridesAnExpression_ShouldClearTheExpression",
    "T278": "EntryPatcherTests.Apply_WhenAnExpressionOverridesABoolean_ShouldClearTheBoolean",
    "T279": "EntryPatcherTests.Apply_WhenThePatchDoesNotMentionDisabled_ShouldKeepBothHalves",
}
BY_FULL = {"Dsh.Config.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Config\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # M1 回到"逐字段合并"（旧 bug）：布尔覆盖时不清表达式
    ("M1", "p",
     "        if (overrides.Disabled.HasValue)\n"
     "        {\n"
     "            return (overrides.Disabled.Value, null);\n"
     "        }\n",
     "        if (overrides.Disabled.HasValue)\n"
     "        {\n"
     "            return (overrides.Disabled.Value, target.DisabledExpression);\n"
     "        }\n",
     {'T277'}),
    # M2 反方向：表达式覆盖时不清布尔
    ("M2", "p",
     "        if (overrides.DisabledExpression.HasValue)\n"
     "        {\n"
     "            return (null, overrides.DisabledExpression.Value);\n"
     "        }\n",
     "        if (overrides.DisabledExpression.HasValue)\n"
     "        {\n"
     "            return (target.Disabled, overrides.DisabledExpression.Value);\n"
     "        }\n",
     {'T278'}),
    # M3 过度清理：补丁没提到 disabled 时也把两半重置
    # ⚠️ **还打中一条既有判据**，而那是**正确**的影响面：
    # `Apply_WhenAnOverrideOmitsAField_ShouldLeaveItAlone` 守的正是「没提到的字段不动」，
    # 而这个变异破坏的就是这件事。照实写全预期表（§628/§629 的教训）。
    ("M3", "p",
     "        return (target.Disabled, target.DisabledExpression);\n",
     "        return (null, null);\n",
     {'T279', 'Dsh.Config.Tests.EntryPatcherTests.Apply_WhenAnOverrideOmitsAField_ShouldLeaveItAlone'}),
]

BUILD_TIMEOUT = 600


def read(path: Path) -> str:
    """读源文件并把行尾归一化成 ``\\n``（§627 的教训）。"""
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


def write(path: Path, text: str) -> None:
    """按**原始行尾**写回。"""
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    path.write_bytes(raw.encode("utf-8"))


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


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
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
            continue
        count = read(SOURCES[key]).count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit, got {count}")
            problems += 1

    src = (REPO / "test/Dsh.Config.Tests/EntryPatcherTests.cs").read_text(encoding="utf-8")
    declared = set(re.findall(r"public void ([A-Za-z0-9_]+)\(\)(?!\s*=>)", src))
    declared -= {"Dispose"}
    missing = {name.split(".")[-1] for name in TESTS.values()} - declared
    if missing:
        print("TAGS missing: " + ", ".join(sorted(missing)))
        problems += 1

    # ⚠️ 残留自检查**锚点还在不在**（正确代码命中 1 次，残留时变 0 次）。
    # **判据：报「命中 0 次」时先确认「正确代码里这个锚点本来该命中几次」。**
    for label, key, anchor, replacement, _ in MUTATIONS:
        if replacement == anchor:
            continue
        if read(SOURCES[key]).count(anchor) == 0:
            print(f"RESIDUE {label}: the anchor is gone -- wrong anchor, or a previous run was killed")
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
        saved = read(path)
        try:
            write(path, saved.replace(anchor, replacement, 1))
            if build() != 0:
                verdicts.append((label, expected, set(), False))
                print(f"{label}: BUILD-FAIL")
                continue
            verdicts.append((label, expected, run_tests(), True))
        finally:
            write(path, saved)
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
