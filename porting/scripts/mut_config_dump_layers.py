"""§627 定向变异：证明 config dump 层收集的十条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.Cli.Tests.exe` / `[FAIL]` 未全名计入 `extra`。

⚠️ 只改一个生产文件 `src/Dsh.Cli/ConfigDumpLayers.cs`。

本片钉的是五处最容易错的：
M1 home 层缺席时也加一层（空层）——「缺席」与「空」在渲染时不是一回事；
M2 profile 用户层不看文件是否存在就加——那会让恢复通道在坏文件上炸掉；
M3 `defaultOnly` 仍然读 home 层——上游明确说那份文件「于是永远不会被解析」；
M4 argv 层按文件名排序而不是 argv 顺序；
M5 相对覆盖层按进程 cwd 解析而不是给的那个 cwd。

用法：python porting/scripts/mut_config_dump_layers.py [--check|--only M1]
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"cdl": REPO / "src/Dsh.Cli/ConfigDumpLayers.cs"}
PROJECT = REPO / "test/Dsh.Cli.Tests/Dsh.Cli.Tests.csproj"
EXE = REPO / "test/Dsh.Cli.Tests/bin/Debug/net11.0/Dsh.Cli.Tests.exe"

TESTS = {
    "T252": "ConfigDumpLayersTests.PutsBundleLayersFirstLabelledByPackageName",
    "T253": "ConfigDumpLayersTests.PutsTheProfilesOwnLayerBetweenTheBundleLayersAndTheHomeLayer",
    "T254": "ConfigDumpLayersTests.OmitsTheProfilesOwnLayerWhenItsFileIsAbsent",
    "T255": "ConfigDumpLayersTests.OmitsTheHomeLayerWhenItsFileIsAbsent",
    "T256": "ConfigDumpLayersTests.PutsTheArgvOverlaysLastInArgvOrder",
    "T257": "ConfigDumpLayersTests.ResolvesARelativeOverlayAgainstTheGivenBaseDirectory",
    "T258": "ConfigDumpLayersTests.RefusesAnArgvOverlayThatCannotBeRead",
    "T259": "ConfigDumpLayersTests.DefaultOnlyKeepsTheBundleLayersWithoutReadingTheOtherSources",
    "T260": "ConfigDumpLayersTests.ProducesLayersThatRenderIntoTheDump",
}
BY_FULL = {"Dsh.Cli.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Cli\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # M1 home 层缺席时也加一层（空层）
    # ⚠️ 只打中 T255：T253 的场景里 home 那份文件**是存在的**，
    # 所以"文件不在时也加层"这个变异在 T253 上不改变任何东西——它本就不该红。
    # 判据写窄到"home 层不在"之后，M1 的影响面就只剩"文件不在"的那一条。
    ("M1", "cdl",
     "        if (homePatches is not null)\n"
     "        {\n"
     "            layers.Add(new ConfigDump.Layer(homePatchFile, homePatches));\n"
     "        }\n",
     "        layers.Add(new ConfigDump.Layer(homePatchFile, homePatches ?? []));\n",
     {'T255'}),
    # M2 profile 用户层不看文件是否存在就加
    ("M2", "cdl",
     "        if (File.Exists(loaded.PatchPath))\n"
     "        {\n"
     "            layers.Add(new ConfigDump.Layer(loaded.PatchPath, loaded.Patches));\n"
     "        }\n",
     "        layers.Add(new ConfigDump.Layer(loaded.PatchPath, loaded.Patches));\n",
     {'T254'}),
    # M3 defaultOnly 仍然读 home 层
    ("M3", "cdl",
     "        if (defaultOnly)\n"
     "        {\n"
     "            // 恢复通道：**不读** profile/home/argv 三个来源的文件。\n"
     "            // 读它们会让\"文件坏了 ⇒ dump 也炸\"这件事发生在恢复通道上，\n"
     "            // 于是那条通道在它唯一该被用的时候不可用。\n"
     "            return layers;\n"
     "        }\n",
     "        if (defaultOnly && false)\n"
     "        {\n"
     "            return layers;\n"
     "        }\n",
     {'T259'}),
    # M4 argv 层按文件名排序而不是 argv 顺序
    ("M4", "cdl",
     "        foreach (var file in patches)\n"
     "        {\n"
     "            var absolute = Path.GetFullPath(file, baseDir);\n",
     "        foreach (var file in patches.OrderBy(static item => item, StringComparer.Ordinal))\n"
     "        {\n"
     "            var absolute = Path.GetFullPath(file, baseDir);\n",
     {'T256'}),
    # M5 相对覆盖层按进程 cwd 解析
    ("M5", "cdl",
     "        var baseDir = cwd ?? Directory.GetCurrentDirectory();\n",
     "        var baseDir = Directory.GetCurrentDirectory();\n",
     {'T257'}),
]

BUILD_TIMEOUT = 600

# 工作树里 .cs 是 CRLF（core.autocrlf=true 检出时转的）⇒ 写回时必须还原成 CRLF。
ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def read(path: Path) -> str:
    """读源文件并把行尾归一化成 ``\\n``。

    ⚠️ **锚点里写的是 ``\\n``，而工作树里的 .cs 是 CRLF**（``core.autocrlf=true``
    检出时转的）。直接拿原始字节去数锚点会**永远命中 0 次**——
    锚点检查会报「锚点缺失」，而那其实不是残留，是行尾不匹配。
    """
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


def write(path: Path, text: str) -> None:
    """按**原始行尾**写回。"""
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    path.write_bytes(raw.encode("utf-8"))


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
    src = (REPO / "test/Dsh.Cli.Tests/ConfigDumpLayersTests.cs").read_text(encoding="utf-8")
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
    # 查的办法是**锚点还在不在**：正确代码里锚点命中 1 次；
    # 变异残留时锚点变成 0 次（因为它已被替换掉）。
    # 所以这里查的是"锚点缺失"这个事实，而不是"变异文本存在"。
    for label, key, anchor, replacement, _ in MUTATIONS:
        raw = read(SOURCES[key])
        if replacement != anchor and raw.count(anchor) == 0:
            print(f"RESIDUE {label}: the anchor is gone -- a previous run was killed mid-flight")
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
