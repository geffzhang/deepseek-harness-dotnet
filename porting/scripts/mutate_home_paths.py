"""§136 的变异测试（`src/Dsh.HomePaths`）。模板照 §135 那份，三条硬要求原样保留。

九条里有两条值得单独记，都写在 §136：

  - **M7 第一轮全绿**：断言写成 `DshHomePath("")` 时，"削尾部分隔符"没有被判过——
    `Path.Join(root, "")` 本来就等于 root，去掉 Normalize 照样绿。换成 `DshHomePath("a/")` 才红。
  - **M9 是故意留的、预期不红**：本机 `Directory.CreateSymbolicLink` 不抛异常但什么都没创建，
    链接解析那条用例 `Assert.Skip` 了，于是"不做任何规范化"也能全绿。
    它记的是**零覆盖的事实**，不是产品有保护。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SRC = REPO / "src" / "Dsh.HomePaths"
TEST = REPO / "test" / "Dsh.HomePaths.Tests" / "Dsh.HomePaths.Tests.csproj"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-home-pristine")

HOMEPATH = "HomePath.cs"

MUTATIONS = [
    (
        "M1 忽略显式环境映射、总是读进程环境",
        HOMEPATH,
        "        env is null\n"
        "            ? Environment.GetEnvironmentVariable(name)\n"
        "            : env.TryGetValue(name, out var value) ? value : null;\n",
        "        Environment.GetEnvironmentVariable(name);\n",
        ["ResolvesExplicitPathBeforeTheEnvironmentAndTheDefault"],
    ),
    (
        "M2 空环境变量不再当未设",
        HOMEPATH,
        "        var selected = configured ?? (fromEnv is not null && fromEnv.Trim().Length > 0 ? fromEnv : fallback());\n",
        "        var selected = configured ?? fromEnv ?? fallback();\n",
        ["TreatsAnEmptyOrWhitespaceOnlyHomeVariableAsUnset"],
    ),
    (
        "M3 显式空串被当作未设",
        HOMEPATH,
        "        var selected = configured ?? (fromEnv is not null && fromEnv.Trim().Length > 0 ? fromEnv : fallback());\n",
        "        var selected = configured is { Length: > 0 }\n"
        "            ? configured\n"
        "            : (fromEnv is not null && fromEnv.Trim().Length > 0 ? fromEnv : fallback());\n",
        ["AnExplicitEmptyRootResolvesToTheWorkingDirectory"],
    ),
    (
        "M4 不认 `~\\` 前缀",
        HOMEPATH,
        '        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\\\", StringComparison.Ordinal))\n',
        '        if (path.StartsWith("~/", StringComparison.Ordinal))\n',
        ["ExpandsTildePathsWithoutChangingNonTildePaths"],
    ),
    (
        "M5 显示形式永远给默认标签",
        HOMEPATH,
        "        string.Equals(resolvedRoot, ResolvePath(defaultRoot), StringComparison.Ordinal)\n"
        '            ? defaultLabel\n'
        '            : "$" + envName;\n',
        "        defaultLabel;\n",
        ["LabelsAResolvedHomeByWhetherItIsTheDefaultRoot", "NeverLeaksAnAbsolutePathThroughTheDisplayForm"],
    ),
    (
        "M6 不检查存在祖先是不是可枚举目录",
        HOMEPATH,
        "        if (missing.Count > 0)\n"
        "        {\n"
        "            RequireEnumerableDirectory(canonical);\n"
        "        }\n",
        "",
        ["RefusesAFileAsTheExistingAncestorOfAMissingSuffix"],
    ),
    (
        "M7 不削尾部分隔符",
        HOMEPATH,
        "        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);\n",
        "        var trimmed = path;\n",
        ["NormalizesSegmentsBeforeReturning"],
    ),
    (
        "M8 cache 忽略显式根",
        HOMEPATH,
        '        JoinOnto(ResolveDshHome(options?.DshHome), ["cache", .. segments]);\n',
        '        JoinOnto(ResolveDshHome(), ["cache", .. segments]);\n',
        ["ResolvesConfiguredCacheRootsBeforeTheEnvironment"],
    ),
    # 这一条是**故意**留的：预期不红。它记的是"链接解析在本机零覆盖"这个事实，
    # 而不是产品有保护——见 §136。
    (
        "M9 不做任何规范化（预期不红）",
        HOMEPATH,
        "        var canonical = CanonicalizeExisting(current);\n",
        "        var canonical = current;\n",
        [],
    ),
]


def run(cmd):
    done = subprocess.run(
        cmd, cwd=str(REPO), capture_output=True, text=True, encoding="utf-8", errors="replace"
    )
    return done.returncode, (done.stdout or "") + (done.stderr or "")


def snapshot():
    if PRISTINE.exists():
        for path in PRISTINE.glob("*.cs"):
            target = SRC / path.name
            shutil.copyfile(path, target)
            os.utime(target, None)
    else:
        PRISTINE.mkdir(parents=True)
    for path in SRC.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.glob("*.cs"):
        target = SRC / path.name
        shutil.copyfile(path, target)
        os.utime(target, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.startswith("失败 ") and "Dsh.HomePaths.Tests" in stripped:
            names.append(stripped.split()[1].split("(")[0])
    return sorted(set(names))


def summary(output):
    for line in output.splitlines():
        if line.startswith("已通过!") or line.startswith("失败!"):
            return line.strip()
    return "<no summary line>"


def main():
    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    code, out = run(["dotnet", "build", str(TEST), "--nologo"])
    if code != 0 or "error" in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run(["dotnet", "test", str(TEST), "--no-build", "--nologo"])
    base = summary(out)
    print(f"BASELINE TEST: {base}", flush=True)
    match = re.search(r"失败:\s*(\d+)", base)
    if code != 0 or match is None or int(match.group(1)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        return 4

    verdicts = []
    for label, filename, old, new, expected in MUTATIONS:
        restore()
        target = SRC / filename
        text = target.read_text(encoding="utf-8")
        count = text.count(old)
        if count != 1:
            print(f"{label}: INVALID -- fragment occurs {count} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(text.replace(old, new, 1), encoding="utf-8")

        code, out = run(["dotnet", "build", str(TEST), "--nologo"])
        if code != 0 or "error" in out:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run(["dotnet", "test", str(TEST), "--no-build", "--nologo"])
        reds = failed_tests(out)
        state = "RED" if code != 0 or reds else "GREEN"
        landed = [name for name in expected if any(name in red for red in reds)]
        print(f"{label}: {state} | failed={reds} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = run(["dotnet", "test", str(TEST), "--no-build", "--nologo"])
    print(f"RESTORE TEST: {summary(out)}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
