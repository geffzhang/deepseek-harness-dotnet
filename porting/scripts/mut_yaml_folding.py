"""§632 定向变异：证明折叠块样式与断行的五条判据各自能红。

同套纪律：**读时归一化成 \\n、写回时按原始行尾还原**（§627 的教训）。

⚠️ 只改一个生产文件 `src/Dsh.Config/YamlConfig.cs`。

本片钉的是 `C378` ③：
M1 超宽时不折叠（回到 plain/引号）；
M2 含换行且超宽时仍用字面块（不判超宽）；
M3 含换行但每行都不超 → 错用折叠块（会改变语义）；
M4 折叠块**不重折**（YamlDotNet 自己的断行位置，~100 列）；
M5 折行上限改成 78 而非 80（差两列）；
M6 多段落只重折第一段（我踩过的那个坑：连续空行被误判成块尾）。

用法：python porting/scripts/mut_yaml_folding.py [--check|--only M1]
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
    "T285": "YamlConfigTests.Dump_WhenAnOverlongValueIsFolded_ShouldBreakLinesLikeUpstream",
    "T286": "YamlConfigTests.Dump_WhenAMultilineValueFits_ShouldUseLiteralBlockNotFolded",
    "T287": "YamlConfigTests.Dump_WhenAMultilineValueHasAnOverlongLine_ShouldUseFoldedBlock",
    "T288": "YamlConfigTests.Dump_FoldWidthIsEightyNotSeventyEight",
    "T289": "YamlConfigTests.Dump_RefoldsEveryParagraphOfAMultilineFoldedBlock",
}
BY_FULL = {"Dsh.Config.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Config\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # M1 超宽时不折叠
    ("M1", "y",
     "        if (HasOverlongLine(text))\n"
     "        {\n"
     "            return ScalarStyle.Folded;\n"
     "        }\n",
     "        if (false && HasOverlongLine(text))\n"
     "        {\n"
     "            return ScalarStyle.Folded;\n"
     "        }\n",
     {'T285', 'T287', 'T288', 'T289'}),
    # M2 含换行就一律字面块（不看超宽）—— 也就是"顺序判反了"
    ("M2", "y",
     "        if (HasOverlongLine(text))\n"
     "        {\n"
     "            return ScalarStyle.Folded;\n"
     "        }\n"
     "\n"
     "        if (text.Contains('\\n', StringComparison.Ordinal))\n"
     "        {\n"
     "            return ScalarStyle.Literal;\n"
     "        }\n",
     "        if (text.Contains('\\n', StringComparison.Ordinal))\n"
     "        {\n"
     "            return ScalarStyle.Literal;\n"
     "        }\n",
     {'T285', 'T287', 'T288', 'T289'}),
    # M3 含换行但每行都不超 → 也折叠（改变语义）
    ("M3", "y",
     "        if (HasOverlongLine(text))\n"
     "        {\n"
     "            return ScalarStyle.Folded;\n"
     "        }\n"
     "\n"
     "        if (text.Contains('\\n', StringComparison.Ordinal))\n"
     "        {\n"
     "            return ScalarStyle.Literal;\n"
     "        }\n",
     "        if (text.Contains('\\n', StringComparison.Ordinal))\n"
     "        {\n"
     "            return ScalarStyle.Folded;\n"
     "        }\n",
     {'T285', 'T286', 'T288'}),
    # M4 不重折（发射完直接返回）
    ("M4", "y",
     "        return RefoldFoldedBlocks(text);\n",
     "        return text;\n",
     {'T285', 'T288', 'T289'}),
    # M5 折行上限 78 而不是 80
    # ⚠️ **只打中 T288，不含 T285。** T285 用的真实 `!!js` 文案在 78 与 80 下
    # 折出来的结果**完全相同**（恰好断在同一处），所以它分辨不出阈值——
    # 那正是我补 T288（`a×66 b×10 c×10`，算出来的能分辨夹具）的原因。
    ("M5", "y",
     "    private const int FoldLineWidth = 80;\n",
     "    private const int FoldLineWidth = 78;\n",
     {'T288'}),
    # M6 多段落只重折第一段（连续空行误判成块尾）
    ("M6", "y",
     "                    var next = index;\n"
     "                    while (next < lines.Length && lines[next].Length == 0)\n"
     "                    {\n"
     "                        next++;\n"
     "                    }\n",
     "                    var next = index + 1;\n",
     {'T289'}),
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
