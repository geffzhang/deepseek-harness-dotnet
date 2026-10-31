"""§169 的变异测试（架构护栏：`T007` 独立性扫描 ＋ `T008` 反射收敛）。

模板照 §168 那份（`mutate_reporting.py`），四条硬要求原样保留。

**本片的特别之处：变异改的是"判据自己"，不是被测实现。**
规则代码就住在测试工程里（`test/Dsh.Architecture.Tests`），所以这一轮变异的是规则本身——
删掉一条禁令、把前缀匹配换成子串匹配、去掉一处排除……看判据能不能把它们抓住。
这正是"全仓今天恰好干净"证不了的那件事：**规则写松了，真扫一遍照样绿。**

每条打一条通道：

  M1  `BannedPrefixes` 少一条（`Cordis.`）
  M2  路径型引用不取文件名（整串比前缀 ⇒ 永远不中）
  M3  前缀匹配退化成子串匹配
  M4  `ProjectReference` 不在引用面里
  M5  `Using` 不在引用面里
  M6  slnx 的 `Project/@Path` 不在引用面里
  M7  去掉 `*Attribute` 排除
  M8  去掉 `MemberInfo` 排除
  M9  `System.Type` 的发现家族清单空掉
  M10 允许列表里删掉 `Dsh.Ai`
  M11 钉住的"今天谁在用反射"名单改错一格
  M12 `Inspect` 不回卷流位置
  M13 工程文件里少引一个 `src` 工程
  M14 反射命名空间只认 `System.Reflection.Emit`（正对照 ① 的唯一约束）
  M15 禁令表多一条 `Microsoft.`（防误报那半边唯一的约束）

M14 / M15 是跑完第一轮 13 条之后补的：逐条问"它被哪条用例约束"时发现两个空档
（正对照 ① 与 `LegalPackagesAreNotReported` 都没有约束）。**"13/13 全红"不等于
"每条判据都被约束"** —— 覆盖账要按用例逐条问，不能按变异条数看。

用法：

    python porting/scripts/mutate_architecture.py         # 全部
    python porting/scripts/mutate_architecture.py M3      # 只重跑第 3 条
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCE = REPO / "test" / "Dsh.Architecture.Tests"
TEST = SOURCE / "Dsh.Architecture.Tests.csproj"
RUNNER = SOURCE / "bin" / "Debug" / "net11.0" / "Dsh.Architecture.Tests.exe"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-architecture-pristine")
LOCK = PRISTINE.parent / "mut-architecture.lock"

ONLY = {name.upper() for name in sys.argv[1:]}

SCANNER = "IndependenceScanner.cs"
REFLECTION = "ReflectionScanner.cs"
TESTS_R = "ReferenceIndependenceTests.cs"
TESTS_F = "ReflectionConfinementTests.cs"

MUTATIONS = [
    (
        "M1 少一条禁令前缀",
        [(SCANNER, '["OpenClaw.", "SharpClaw.", "Thalos.", "AgentHappey.", "Cordis.NET.", "Cordis."]',
          '["OpenClaw.", "SharpClaw.", "Thalos.", "AgentHappey.", "Cordis."]')],
        ["EveryBanHasATeethOnPackageReferences"],
    ),
    (
        "M2 路径型引用不取文件名",
        # 条件换成"语义恒真但非常量"：写成 `return trimmed;` 会让后面三行变成不可达代码（CS0162），
        # 而本仓警告即错误 ⇒ 变异死在编译上，不是判据把它抓住的。
        [(SCANNER, "        if (trimmed.IndexOf('\\\\') < 0 && trimmed.IndexOf('/') < 0)",
          "        if (trimmed.Length >= 0)")],
        ["PathShapedProjectReferencesAreResolvedToTheirFileName"],
    ),
    (
        "M3 前缀匹配退化成子串",
        [(SCANNER, "            if (identity.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))",
          "            if (identity.Contains(prefix, StringComparison.OrdinalIgnoreCase))")],
        ["OursOwnProjectNamesAreNotReported"],
    ),
    (
        "M4 ProjectReference 不在引用面里",
        [(SCANNER, '            ["ProjectReference"] = "Include",\n', "")],
        ["PathShapedProjectReferencesAreResolvedToTheirFileName"],
    ),
    (
        "M5 Using 不在引用面里",
        [(SCANNER, '            ["Using"] = "Include",\n', "")],
        ["UsingDirectivesArePartOfTheReferenceSurface"],
    ),
    (
        "M6 slnx 的 Project/@Path 不在引用面里",
        [(SCANNER, '            // Dsh.slnx 的形状：<Project Path="test/X/X.csproj" />\n            ["Project"] = "Path",\n', "")],
        ["SolutionEntriesArePartOfTheReferenceSurface"],
    ),
    (
        "M7 去掉 *Attribute 排除",
        [(REFLECTION, '            !name.EndsWith("Attribute", StringComparison.Ordinal) &&\n', "")],
        ["OnlyTheAllowedSourceAssembliesUseReflection", "AttributeTypesAloneDoNotCount"],
    ),
    (
        "M8 去掉 MemberInfo 排除",
        [(REFLECTION,
          '            !string.Equals(name, "System.Reflection.MemberInfo", StringComparison.Ordinal))]',
          "            true)]")],
        ["OnlyTheAllowedSourceAssembliesUseReflection"],
    ),
    (
        "M9 发现家族清单空掉",
        # 条件里留着 `member`，否则局部变量只赋不用（IDE0059），变异可能死在编译上。
        [(REFLECTION, "            if (DiscoveryMembers.Contains(member))",
          "            if (DiscoveryMembers.Contains(member) && member.Length < 0)")],
        ["TheScannerSeesDiscoveryMembersOnSystemType"],
    ),
    (
        "M10 允许列表少 Dsh.Ai",
        [(REFLECTION, '["Dsh.Boot", "Dsh.Tools", "Dsh.Ai"]', '["Dsh.Boot", "Dsh.Tools"]')],
        ["OnlyTheAllowedSourceAssembliesUseReflection"],
    ),
    (
        "M11 钉住的名单多一格",
        [(TESTS_F, 'private static readonly string[] ReflectiveAssembliesToday = ["Dsh.Ai"];',
          'private static readonly string[] ReflectiveAssembliesToday = ["Dsh.Ai", "Dsh.Config"];')],
        ["OnlyTheAllowedSourceAssembliesUseReflection"],
    ),
    (
        "M12 Inspect 不回卷流位置",
        [(REFLECTION, "            pe.Position = 0;", "            pe.Position = pe.Position;")],
        ["OnlyTheAllowedSourceAssembliesUseReflection", "AttributeTypesAloneDoNotCount"],
    ),
    (
        "M13 少引一个 src 工程",
        # 必须挑一个**没有别的工程引用**的（Dsh.Cli）：换 Dsh.Scope 试试，它被 Dsh.Session 引用，
        # 删掉这行之后 dll 照样从传递依赖进输出目录，判据还是绿 —— 那种"变异没红"是变异挑错了，
        # 不是判据漏了。
        [("Dsh.Architecture.Tests.csproj",
          '    <ProjectReference Include="..\\..\\src\\Dsh.Cli\\Dsh.Cli.csproj" />\n', "")],
        ["TheGuardSeesExactlyTheSourceProjects"],
    ),
    (
        "M14 反射命名空间判错（只认 Emit）",
        # 第一轮 13 条跑完逐条问"它被谁约束"时发现的空档：正对照 ① 没有被任何一条打到。
        # 把命名空间判成子命名空间，`System.Reflection.CustomAttributeExtensions` 就看不见了 ——
        # 这正是"扫描器恒返回空"的第一种写法。
        [(REFLECTION,
          '        space == ReflectionNamespace ||\n        space.StartsWith(ReflectionNamespace + ".", StringComparison.Ordinal);',
          '        space == ReflectionNamespace + ".Emit" ||\n        space.StartsWith(ReflectionNamespace + ".Emit.", StringComparison.Ordinal);')],
        ["TheScannerSeesTypeLevelReflectionWhereItDefinitelyExists", "AttributeTypesAloneDoNotCount"],
    ),
    (
        "M15 禁令表抄宽了一格（多一条 Microsoft.）",
        # 第二个空档：`LegalPackagesAreNotReported`（防误报那半边）没有被任何一条打到。
        # 只删不增的变异碰不到它 —— 要让它红，禁令表必须**多**一条本仓真的在用的前缀。
        [(SCANNER, '["OpenClaw.", "SharpClaw.", "Thalos.", "AgentHappey.", "Cordis.NET.", "Cordis."]',
          '["Microsoft.", "OpenClaw.", "SharpClaw.", "Thalos.", "AgentHappey.", "Cordis.NET.", "Cordis."]')],
        ["LegalPackagesAreNotReported"],
    ),
]


def run(cmd, timeout=None, cwd=None):
    try:
        done = subprocess.run(
            cmd,
            cwd=str(cwd or REPO),
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout,
        )
    except subprocess.TimeoutExpired:
        for image in ("Dsh.Architecture.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        return 124, f"<timeout after {timeout}s>"
    return done.returncode, (done.stdout or "") + (done.stderr or "")


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    for path in list(SOURCE.glob("*.cs")) + [TEST]:
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.iterdir():
        target = SOURCE / path.name
        shutil.copyfile(path, target)
        os.utime(target, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.endswith("[FAIL]"):
            names.append(stripped.split()[0].split("(")[0].split(".")[-1])
    return sorted(set(names))


def summary(output):
    for line in output.splitlines():
        match = re.search(r"Total:\s*(\d+), Errors:\s*(\d+), Failed:\s*(\d+), Skipped:\s*(\d+)", line)
        if match:
            return match
    return None


def main():
    try:
        handle = os.open(str(LOCK), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
    except FileExistsError:
        print(f"ANOTHER RUN IN PROGRESS (lock: {LOCK}) -- 删掉锁文件再跑", flush=True)
        return 5

    os.write(handle, str(os.getpid()).encode("ascii"))
    os.close(handle)
    try:
        return run_all()
    finally:
        LOCK.unlink(missing_ok=True)


def run_all():
    for image in ("Dsh.Architecture.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.iterdir()))} files", flush=True)

    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or "error" in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER), "-parallel", "none"], timeout=600, cwd=RUNNER.parent)
    base = summary(out)
    print(f"BASELINE TEST: {base.group(0) if base else '<no summary line>'}", flush=True)
    if code != 0 or base is None or int(base.group(2)) != 0 or int(base.group(3)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4

    verdicts = []
    for label, patches, expected in MUTATIONS:
        if ONLY and label.split()[0] not in ONLY:
            continue
        restore()

        bad = None
        for filename, old, new in patches:
            target = SOURCE / filename
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times in {filename}: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8")
            os.utime(target, None)

        if bad is not None:
            print(f"{label}: INVALID -- {bad}", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
        if code != 0 or "error" in out:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run([str(RUNNER), "-parallel", "none"], timeout=600, cwd=RUNNER.parent)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        landed = [name for name in expected if name in reds]
        state = "RED" if code != 0 or reds else "GREEN"
        print(f"{label}: {state} | failed={reds} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = run([str(RUNNER), "-parallel", "none"], timeout=600, cwd=RUNNER.parent)
    tail = summary(out)
    print(f"RESTORE TEST: {tail.group(0) if tail else '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
