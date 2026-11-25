"""§628 定向变异：证明 runDumpConfig 接线的六条判据各自能红。

同套纪律（§627 收尾时补的）：**读时归一化成 \\n、写回时按原始行尾还原**
——工作树里的 .cs 是 CRLF（`core.autocrlf=true`），锚点里写 `\\n` 直接数会永远命中 0 次
（那会让「全判别」变成「一次都没跑」）。

⚠️ 只改一个生产文件 `src/Dsh.Cli/RunDumpConfig.cs`。

本片钉的是五处最容易错的：
M1 `defaultOnly` 没传给装载（只关了层收集）——恢复通道会在坏文件上炸掉；
M2 渲染锚到 cwd 而不是 profile 的根配置文件；
M3 `binName` 没传给层收集——诊断前缀退回写死的 `dsh`；
M4 输出写死标准输出，不用给的 writer；
M5 `defaultOnly` 没传给层收集（只关了装载）。

用法：python porting/scripts/mut_run_dump_config.py [--check|--only M1]
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"rdc": REPO / "src/Dsh.Cli/RunDumpConfig.cs"}
PROJECT = REPO / "test/Dsh.Cli.Tests/Dsh.Cli.Tests.csproj"
EXE = REPO / "test/Dsh.Cli.Tests/bin/Debug/net11.0/Dsh.Cli.Tests.exe"

TESTS = {
    "T261": "RunDumpConfigTests.AnchorsTheDumpOnTheProfilesRootConfigFileNotTheCurrentDirectory",
    "T262": "RunDumpConfigTests.RendersTheArgvOverlaysIntoTheOutput",
    "T263": "RunDumpConfigTests.DefaultOnlySkipsTheBrokenUserPatchInsteadOfParsingIt",
    "T264": "RunDumpConfigTests.ReadsTheUserLayerWhenDefaultOnlyIsFalse",
    "T265": "RunDumpConfigTests.WritesTheDumpIntoTheGivenWriter",
    "T266": "RunDumpConfigTests.ForwardsTheDiagnosticPrefixToTheLayerLoadingFailures",
}
BY_FULL = {"Dsh.Cli.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Cli\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # M1 defaultOnly 没传给装载：恢复通道会去解析坏掉的 cordis.patch.yml
    ("M1", "rdc",
     "            userLayer: !defaultOnly,\n",
     "            userLayer: true,\n",
     {'T263'}),
    # M2 渲染锚到 cwd 而不是 profile 的根配置文件
    # ⚠️ **打中全部 6 条**，而且这不是观察面过宽：cwd 里没有 `cordis.yml`，
    # 锚错了 ⇒ 渲染器**直接抛 InvalidOperationException** ⇒ 每条用例都在调用处炸。
    # 也就是说这个变异让**整个函数**不可用，不是"某条路径错了"——
    # 「打中全部」是**正确**的判别结果，只是预期表得照实写全（§627 的教训：
    # 影响面由**场景**决定，写预期表时要把场景想一遍）。
    # ⚠️ **不含 T266**：那条断言的是**异常消息**，而异常在**渲染之前**就抛了
    # （覆盖层读不出来 ⇒ Collect 抛），根本走不到渲染与输出这两步。
    ("M2", "rdc",
     "            Path.Join(loaded.Dir, ProfileBoot.ProfileRootFileName),\n",
     "            Path.Join(Directory.GetCurrentDirectory(), ProfileBoot.ProfileRootFileName),\n",
     {'T261', 'T262', 'T263', 'T264', 'T265'}),
    # M3 binName 没传给层收集：诊断前缀退回写死的 dsh
    ("M3", "rdc",
     "        var layers = ConfigDumpLayers.Collect(loaded, defaultOnly, patches, home: home, binName: prefix);\n",
     "        var layers = ConfigDumpLayers.Collect(loaded, defaultOnly, patches, home: home);\n",
     {'T266'}),
    # M4 输出写死标准输出
    # ⚠️ **打中全部**，理由同上：给进来的 `StringWriter` 一个字节都收不到 ⇒
    # 凡读输出的判据全红。这是「输出目标错了」的**正确**影响面，不是判据太宽。
    ("M4", "rdc",
     "        (output ?? Console.Out).Write(text);\n",
     "        Console.Out.Write(text);\n",
     {'T261', 'T262', 'T263', 'T264', 'T265'}),
    # M5 defaultOnly 没传给层收集：profile/home/argv 三层都会被加 + 被读
    ("M5", "rdc",
     "        var layers = ConfigDumpLayers.Collect(loaded, defaultOnly, patches, home: home, binName: prefix);\n",
     "        var layers = ConfigDumpLayers.Collect(loaded, false, patches, home: home, binName: prefix);\n",
     {'T263'}),
]

BUILD_TIMEOUT = 600


def read(path: Path) -> str:
    """读源文件并把行尾归一化成 ``\\n``。

    ⚠️ **锚点里写的是 ``\\n``，而工作树里的 .cs 是 CRLF**（``core.autocrlf=true``
    检出时转的）。直接拿原始字节去数锚点会**永远命中 0 次**——
    锚点检查会报「锚点缺失」，而那其实不是残留，是行尾不匹配（§627 的教训）。
    """
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


def write(path: Path, text: str) -> None:
    """按**原始行尾**写回。"""
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    path.write_bytes(raw.encode("utf-8"))


# 工作树里 .cs 是 CRLF（core.autocrlf=true 检出时转的）⇒ 写回时必须还原成 CRLF。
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
        raw = read(SOURCES[key])
        if raw.count(anchor) != 1:
            print(f"ANCHOR {label}: expected 1 hit, got {raw.count(anchor)}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1

    src = (REPO / "test/Dsh.Cli.Tests/RunDumpConfigTests.cs").read_text(encoding="utf-8")
    # 只看测试方法：`Dispose` 是夹具清理，不是判据。
    declared = set(re.findall(r"public void ([A-Za-z0-9_]+)\(\)(?!\s*=>)", src))
    declared -= {"Dispose"}
    missing = declared - {name.split(".")[-1] for name in TESTS.values()}
    if missing:
        print("TAGS missing: " + ", ".join(sorted(missing)))
        problems += 1

    # ⚠️ **残留自检**：上一次跑被强杀时 `finally` 没执行，变异文本会留在源文件里。
    # ⚠️ **不能查 replacement 的子串**——有的变异只是"删掉一层 `if` 包裹"，
    # replacement 的正文本来就存在于正确代码里（查子串会永远误报）。
    # 查的办法是**锚点还在不在**：正确代码里锚点命中 1 次；变异残留时锚点变成 0 次。
    # **判据：锚点检查报「命中 0 次」时，先确认「正确代码里这个锚点本来该命中几次」**
    # ——本该 1 次而得 0 是锚点写错（或残留），不是两者之一。
    for label, key, anchor, replacement, _ in MUTATIONS:
        raw = read(SOURCES[key])
        if replacement != anchor and raw.count(anchor) == 0:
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
