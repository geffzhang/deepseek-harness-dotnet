"""§629 定向变异：证明 inject 双形态的十条判据各自能红。

同套纪律（§627 收尾时补的）：**读时归一化成 \\n、写回时按原始行尾还原**
——工作树里的 .cs 是 CRLF（`core.autocrlf=true`），锚点里写 `\\n` 直接数会永远命中 0 次
（那会让「全判别」变成「一次都没跑」）。

⚠️ 两个生产文件：
  `src/Dsh.Loader/InjectDecl.cs`（类型本身的行为）
  `src/Dsh.Config/EntryDocument.cs`（解析与写回的接线）

用法：python porting/scripts/mut_inject_decl.py [--check|--only M1]
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "decl": REPO / "src/Dsh.Loader/InjectDecl.cs",
    "doc": REPO / "src/Dsh.Config/EntryDocument.cs",
}
PROJECT = REPO / "test/Dsh.Loader.Tests/Dsh.Loader.Tests.csproj"
CONFIG_PROJECT = REPO / "test/Dsh.Config.Tests/Dsh.Config.Tests.csproj"
EXE = REPO / "test/Dsh.Loader.Tests/bin/Debug/net11.0/Dsh.Loader.Tests.exe"
CONFIG_EXE = REPO / "test/Dsh.Config.Tests/bin/Debug/net11.0/Dsh.Config.Tests.exe"

# (id, 类名前缀)
LOADER_TESTS = {
    "T267": "InjectDeclTests.NamesFormResolvesEveryNameToNull",
    "T268": "InjectDeclTests.MapFormResolvesToItself",
    "T269": "InjectDeclTests.AbsentResolvesToAnEmptyMapRatherThanNull",
    "T270": "InjectDeclTests.WriteBackKeepsTheShapeTheAuthorUsed",
    "T271": "InjectDeclTests.SameAsComparesResolvedContentNotReferences",
    "T272": "InjectDeclTests.DetachCopiesTheInnerContainers",
}
CONFIG_TESTS = {
    "T273": "EntryDocumentTests.Parse_WhenInjectIsAnArray_ShouldAcceptItAndWriteItBackAsAnArray",
    "T274": "EntryDocumentTests.Parse_WhenInjectIsAMapping_ShouldStillAcceptIt",
    "T275": "EntryDocumentTests.Parse_WhenInjectIsNeitherAnArrayNorAMapping_ShouldNameBothAllowedShapes",
    "T276": "EntryDocumentTests.Parse_WhenAnInjectArrayHoldsANonString_ShouldRefuseIt",
}

FAIL_RE = re.compile(r"^\s+([A-Za-z0-9_.]+) \[FAIL\]", re.M)

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # M1 数组分支不给每个名字写 null（写 true）—— 会让 intercept 那侧的解释跑偏
    ("M1", "decl",
     "            foreach (var name in _names!)\n"
     "            {\n"
     "                result[name] = null;\n"
     "            }\n",
     "            foreach (var name in _names!)\n"
     "            {\n"
     "                result[name] = true;\n"
     "            }\n",
     {'T267', 'T271', 'T273'}),
    # M2 映射分支漏掉循环（返回空映射）
    ("M2", "decl",
     "        foreach (var (name, value) in _map!)\n"
     "        {\n"
     "            result[name] = value;\n"
     "        }\n",
     "",
     {'T268', 'T271', 'T274',
      'Dsh.Config.Tests.EntryDocumentTests.Parse_WhenTheRowIsWellFormed_ShouldFillEveryField',
      'Dsh.Loader.Tests.LoaderTests.InternalPlugin_WhenTheRowDeclaresInject_ShouldMergeItIntoTheFiber'}),
    # M3 Absent 也造一个非空映射（这里造不出合理变异，改为返回 null 之外的方式不成立，
    #    所以改「Absent 时返回 null」——但 Resolve 的返回类型非空，改成抛也不算。
    #    实际可变异点：Absent 分支消失，落到映射分支去读 _map!（null）会抛 NRE）
    ("M3", "decl",
     "        if (_form == Form.Absent)\n"
     "        {\n"
     "            return EmptyMap;\n"
     "        }\n",
     "",
     {'T269', 'T271'}),
    # M4 写回一律给归一化后的映射（丢掉原形）—— dump 输出会与上游字节不同
    ("M4", "decl",
     "    public object? WriteBack() => _form switch\n"
     "    {\n"
     "        Form.Names => _names,\n"
     "        Form.Map => _map,\n"
     "        _ => null,\n"
     "    };\n",
     "    public object? WriteBack() => _form == Form.Absent ? null : Resolve();\n",
     {'T270', 'T273'}),
    # M5 Detach 返回 this（只复制了 struct 的引用）
    # M5 Detach 不拷内层容器（直接用手上的引用造副本）—— 只复制了 struct 的引用
    ("M5", "decl",
     "        if (_form == Form.Map)\n"
     "        {\n"
     "            var copy = new Dictionary<string, object?>(_map!.Count, StringComparer.Ordinal);\n"
     "            foreach (var (name, value) in _map)\n"
     "            {\n"
     "                copy[name] = value;\n"
     "            }\n"
     "\n"
     "            return OfMap(copy);\n"
     "        }\n",
     "        if (_form == Form.Map)\n"
     "        {\n"
     "            return OfMap(_map!);\n"
     "        }\n",
     {'T272'}),
    # M6 解析只认映射（回到旧行为）—— 数组形态在解析期就抛
    ("M6", "doc",
     "        if (value is IReadOnlyList<object?> items)\n"
     "        {\n"
     "            var names = new List<string>(items.Count);\n",
     "        if (false && value is IReadOnlyList<object?> items)\n"
     "        {\n"
     "            var names = new List<string>(items.Count);\n",
     {'T273'}),
    # M7 错误文案回到旧的「must be a mapping」（不提数组）
    ("M7", "doc",
     "        throw new FormatException(\n"
     "            $\"config entry key '{InjectKey}' must be a mapping or an array of service names\");\n",
     "        throw new FormatException($\"config entry key '{InjectKey}' must be a mapping\");\n",
     {'T275'}),
    # M8 数组元素不验类型（非字符串静默变成 "")
    ("M8", "doc",
     "                if (item is not string name)\n"
     "                {\n"
     "                    throw new FormatException(\n"
     "                        $\"config entry key '{InjectKey}' must contain only service names\");\n"
     "                }\n"
     "\n"
     "                names.Add(name);\n",
     "                names.Add(item as string ?? string.Empty);\n",
     {'T276'}),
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
BY_FULL = {"Dsh.Loader.Tests." + name: tid for tid, name in LOADER_TESTS.items()}
BY_FULL.update({"Dsh.Config.Tests." + name: tid for tid, name in CONFIG_TESTS.items()})


def run(cmd: list[str], cwd: Path, timeout: int) -> subprocess.CompletedProcess[str]:
    return subprocess.run(cmd, cwd=str(cwd), capture_output=True, text=True, timeout=timeout)


def build() -> int:
    for project in (PROJECT, CONFIG_PROJECT):
        code = run(["dotnet", "build", str(project), "--no-restore", "-v", "q"], REPO, BUILD_TIMEOUT).returncode
        if code != 0:
            return code
    return 0


def run_tests() -> set[str]:
    text = ""
    for exe in (EXE, CONFIG_EXE):
        result = run([str(exe)], REPO, 300)
        text += result.stdout + result.stderr
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(text)}


def check_anchors() -> int:
    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
            continue
        raw = read(SOURCES[key])
        count = raw.count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
            problems += 1

    # TAGS：只看测试方法，`Dispose` 之类夹具排除。
    declared = set()
    for csproj_dir, tests in (("test/Dsh.Loader.Tests", LOADER_TESTS),
                              ("test/Dsh.Config.Tests", CONFIG_TESTS)):
        for path in (REPO / csproj_dir).glob("*.cs"):
            src = path.read_text(encoding="utf-8")
            declared |= set(re.findall(r"public void ([A-Za-z0-9_]+)\(\)(?!\s*=>)", src))
    declared -= {"Dispose"}
    expected = {name.split(".")[-1] for name in list(LOADER_TESTS.values()) + list(CONFIG_TESTS.values())}
    missing = expected - declared
    if missing:
        print("TAGS missing: " + ", ".join(sorted(missing)))
        problems += 1

    # ⚠️ **残留自检**：查**锚点还在不在**（正确代码命中 1 次，残留时变 0 次），
    # **不是**查 replacement 的子串。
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
    print(f"BASELINE green; expected={len(LOADER_TESTS) + len(CONFIG_TESTS)}")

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
