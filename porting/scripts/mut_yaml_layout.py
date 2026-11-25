"""§631 定向变异：证明 YAML 排版对齐的五条判据各自能红。

同套纪律：**读时归一化成 \\n、写回时按原始行尾还原**（§627 的教训）。

⚠️ 只改一个生产文件 `src/Dsh.Config/YamlConfig.cs`。

本片钉的是三件事（`C378` 的一半 + 一条真缺陷）：
M1 `indentSequences` 关掉（回到 YamlDotNet 默认的零缩进）；
M2 必须引时退回双引号（上游是单引号）；
M3 含单引号时退双引号（我第一版就是这么写的，结果 `!!js` 那行对不上上游）；
M4 `NeedsQuoting` 漏掉控制字符（**真缺陷**：裸制表符会被写进文件）；
M5 给所有序列都加缩进（连顶层 `- id:` 也缩进）。

用法：python porting/scripts/mut_yaml_layout.py [--check|--only M1]
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"y": REPO / "src/Dsh.Config/YamlConfig.cs"}
PROJECT = REPO / "test/Dsh.Config.Tests/Dsh.Config.Tests.csproj"
EXE = REPO / "test/Dsh.Config.Tests/bin/Debug/net11.0/Dsh.Config.Tests.exe"

TESTS = {
    "T280": "YamlConfigTests.Dump_WhenASequenceIsNested_ShouldIndentItLikeUpstream",
    "T281": "YamlConfigTests.Dump_WhenAValueNeedsQuotes_ShouldUseSingleQuotesLikeUpstream",
    "T282": "YamlConfigTests.Dump_WhenAExpressionHoldsSingleQuotes_ShouldDoubleThemInsideSingleQuotes",
    "T283": "YamlConfigTests.Dump_WhenAValueHoldsAControlCharacter_ShouldQuoteItRatherThanWriteItBare",
    "T284": "YamlConfigTests.Dump_WhenASequenceIsTopLevel_ShouldKeepItUnindented",
}
BY_FULL = {"Dsh.Config.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Config\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # M1 关掉 indentSequences（回到 YamlDotNet 默认）
    ("M1", "y",
     "        indentSequences: true,\n",
     "        indentSequences: false,\n",
     {'T280'}),
    # M2 必须引时退回双引号
    ("M2", "y",
     "            NeedsQuoting(text) ? QuoteStyle(text) : ScalarStyle.Plain,\n",
     "            NeedsQuoting(text) ? ScalarStyle.DoubleQuoted : ScalarStyle.Plain,\n",
     {'T281'}),
    # M3 含单引号时退双引号（我第一版就是这么写的）
    ("M3", "y",
     "        foreach (var character in text)\n"
     "        {\n"
     "            if (character < ' ')\n"
     "            {\n"
     "                return ScalarStyle.DoubleQuoted;\n"
     "            }\n"
     "        }\n"
     "\n"
     "        return ScalarStyle.SingleQuoted;\n",
     "        foreach (var character in text)\n"
     "        {\n"
     "            if (character == '\\'' || character < ' ')\n"
     "            {\n"
     "                return ScalarStyle.DoubleQuoted;\n"
     "            }\n"
     "        }\n"
     "\n"
     "        return ScalarStyle.SingleQuoted;\n",
     {'T282'}),
    # M4 NeedsQuoting 漏掉控制字符（真缺陷：裸制表符写进文件）
    ("M4", "y",
     "        foreach (var character in text)\n"
     "        {\n"
     "            if (character < ' ' || character == '\\u007f')\n"
     "            {\n"
     "                return true;\n"
     "            }\n"
     "        }\n"
     "\n",
     "",
     {'T283'}),
    # ⚠️ **M5 已移除，如实记为「无法单独分辨」。**
    # 它想钉的是 T284（顶层序列保持零缩进）。试过两种变异体：
    #   ① 在序列开头插一个 `probe` 标量 —— 那改的是**数据**不是缩进，
    #      于是所有读输出内容的判据一起红了（M5 第一次跑的实际结果）。
    #   ② `SequenceStart(..., isImplicit: false, ...)` —— 对**根**序列没有可见影响，
    #      全 GREEN，不是有效变异。
    # **结论：T284 守的性质由 `indentSequences: true` 本身保证**（那个设置只影响
    # **嵌套**序列的缩进，根序列永远是 0）。没有独立于 M1 的变异能破坏它，
    # 所以它是 M1 那组里的**正对照**——M1 变红时它仍绿，恰好证明"缩进只加在嵌套层"。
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

    src = (REPO / "test/Dsh.Config.Tests/YamlConfigTests.cs").read_text(encoding="utf-8")
    declared = set(re.findall(r"public void ([A-Za-z0-9_]+)\(\)(?!\s*=>)", src))
    declared -= {"Dispose"}
    missing = {name.split(".")[-1] for name in TESTS.values()} - declared
    if missing:
        print("TAGS missing: " + ", ".join(sorted(missing)))
        problems += 1

    # ⚠️ 残留自检查**锚点还在不在**。**判据：报「命中 0 次」时先确认
    # 「正确代码里这个锚点本来该命中几次」。**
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
