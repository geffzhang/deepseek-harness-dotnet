"""§168 的变异测试（`StartupReporting`：报告落盘与终端输出）。

模板照 §167 那份（`mutate_inspect.py`），四条硬要求原样保留：

  1. 先建 pristine 并**校验基线全绿**；
  2. 还原用**整文件复制**＋ `os.utime`（`copy2` 保留旧 mtime → 跳过编译 → 假绿）；
  3. 片段出现次数 ≠ 1 记 INVALID；
  4. `timeout` ＋ 单实例锁（kill 子进程 ≠ kill 脚本）。

一处与本片特别相关：

  - **一条变异可以由多个片段共同构成**。这一片要判的是"四步的顺序"，而"把 A 挪到 B 后面"
    在文本上就是"删掉一处 ＋ 在另一处加一份"——单个片段表达不了。于是每条变异是一组
    `(文件, 旧片段, 新片段)`，逐条应用、逐条校验出现次数。

每条打一条通道：

  M1  ① 不 `await`（终端没写完就返回）
  M2  ① 挪进 `try`（失败被当成"写盘失败"，回落再接一次）
  M3  ① 挪到写盘之后（目录先建、盘先写，然后才说话）
  M4  成功那句去掉前导换行
  M5  回落那句把"冒号换行"写成"冒号空格"
  M6  读两次钟（`timestamp` 一个、文件名一个）
  M7  文件名里的冒号不换成连字符
  M8  `Path.Join` 取代 `Path.GetFullPath`（路径不归一）
  M9  文件权限加一格 `GroupRead`
  M10 失败原因用 `Exception.ToString()`（带整个栈）
  M11 `X86` 报 `x86` 而不是 `ia32`
  M12 `darwin` 那一格没了
  M13 运行时版本加 `v` 前缀
  M14 回落不带整份报告
  M15 回落后不 `return`（又打一句"存到了 path"）
  M16 报告不带开头那句警告
  M17 文件名不用接缝给的编号（用新的 GUID）
  M18 默认去处从 stderr 换成 stdout
  M19 目录权限漏掉执行位

用法：

    python porting/scripts/mutate_reporting.py         # 全部（19 条）
    python porting/scripts/mutate_reporting.py M10     # 只重跑第 10 条
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCE = REPO / "src" / "Dsh.Boot.AppBoot"
TEST = REPO / "test" / "Dsh.Boot.AppBoot.Tests" / "Dsh.Boot.AppBoot.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.Boot.AppBoot.Tests" / "bin" / "Debug" / "net10.0" / "Dsh.Boot.AppBoot.Tests.exe"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-reporting-pristine")
LOCK = PRISTINE.parent / "mut-reporting.lock"

ONLY = {name.upper() for name in sys.argv[1:]}

REPORTING = "StartupReporting.cs"

# ① 那一句（三个变异都要动它，所以抽出来当常量，免得三处各写一遍再抄错）。
EARLY_WRITE = '        await sink($"{error.Message}\\n").ConfigureAwait(false);\n'
SUCCESS_WRITE = '        await sink($"\\nFull diagnostics: {logPath}\\n").ConfigureAwait(false);\n'
FALLBACK_BODY = '                $"Full diagnostics:\\n{report}").ConfigureAwait(false);\n'
NAME_LINE = (
    '            $"startup-{stamp.Replace(":", "-", StringComparison.Ordinal)}'
    '-{seams.NewReportId():D}.log");\n'
)

MUTATIONS = [
    (
        "M1 ① 不 await",
        [(REPORTING, EARLY_WRITE, '        _ = sink($"{error.Message}\\n");\n')],
        ["WaitsForTheSinkBeforeReturning"],
    ),
    (
        # 把 ① 从 try 之外挪到 try 之内：两片段（删一处、加一处）。
        "M2 ① 挪进 try",
        [
            (REPORTING, EARLY_WRITE + "\n", ""),
            (
                REPORTING,
                "            files.CreateDirectory(logDirectory, OwnerOnlyDirectory);\n",
                EARLY_WRITE + "            files.CreateDirectory(logDirectory, OwnerOnlyDirectory);\n",
            ),
        ],
        ["PropagatesSinkFailureBeforeTouchingTheDisk"],
    ),
    (
        # 把 ① 挪到写盘成功之后：目录已建、文件已写，然后才说话。
        "M3 ① 挪到写盘之后",
        [
            (REPORTING, EARLY_WRITE + "\n", ""),
            (REPORTING, SUCCESS_WRITE, EARLY_WRITE + SUCCESS_WRITE),
        ],
        ["PropagatesSinkFailureBeforeTouchingTheDisk", "PrintsTheSummaryThenTheSavedPath"],
    ),
    (
        "M4 成功那句去掉前导换行",
        [(REPORTING, SUCCESS_WRITE, '        await sink($"Full diagnostics: {logPath}\\n").ConfigureAwait(false);\n')],
        ["PrintsTheSummaryThenTheSavedPath", "CollapsesDotSegmentsBeforePrintingThePath"],
    ),
    (
        "M5 回落那句冒号后改空格",
        [(REPORTING, FALLBACK_BODY, '                $"Full diagnostics: {report}").ConfigureAwait(false);\n')],
        ["PrintsTheWholeReportWhenTheLogDirectoryCannotBeCreated"],
    ),
    (
        "M6 读两次钟",
        [
            (
                REPORTING,
                NAME_LINE,
                '            $"startup-{StartupReport.IsoTimestamp(seams.Clock.GetUtcNow())'
                '.Replace(":", "-", StringComparison.Ordinal)}-{seams.NewReportId():D}.log");\n',
            )
        ],
        ["NamesTheFileAfterTheSameInstantItReports"],
    ),
    (
        "M7 文件名不换冒号",
        [(REPORTING, NAME_LINE, '            $"startup-{stamp}-{seams.NewReportId():D}.log");\n')],
        ["NamesTheFileAfterTheSameInstantItReports", "PrintsTheSummaryThenTheSavedPath"],
    ),
    (
        "M8 Path.Join 取代 GetFullPath",
        [
            (
                REPORTING,
                '        var logDirectory = Path.GetFullPath(Path.Combine(Path.GetFullPath(context.Home), "logs"));\n',
                '        var logDirectory = Path.Join(context.Home, "logs");\n',
            )
        ],
        ["CollapsesDotSegmentsBeforePrintingThePath"],
    ),
    (
        "M9 文件权限加 GroupRead",
        [
            (
                REPORTING,
                "    private static readonly UnixFileMode OwnerOnlyFile = "
                "UnixFileMode.UserRead | UnixFileMode.UserWrite;\n",
                "    private static readonly UnixFileMode OwnerOnlyFile = "
                "UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;\n",
            )
        ],
        ["PassesOwnerOnlyModesToTheFileSystem", "RestrictsReportPermissionsToTheOwner"],
    ),
    (
        "M10 失败原因带栈",
        [
            (
                REPORTING,
                '    private static string Describe(Exception error) => $"{error.GetType().Name}: {error.Message}";\n',
                "    private static string Describe(Exception error) => error.ToString();\n",
            )
        ],
        ["PrintsTheWholeReportWhenTheLogDirectoryCannotBeCreated"],
    ),
    (
        "M11 X86 报 x86",
        [(REPORTING, '        Architecture.X86 => "ia32",\n', '        Architecture.X86 => "x86",\n')],
        ["TranslatesEveryArchitectureIntoNodeVocabulary"],
    ),
    (
        "M12 darwin 那一格没了",
        [
            (
                REPORTING,
                '        isWindows ? "win32" : isMacOs ? "darwin" : "linux";\n',
                '        isWindows ? "win32" : isMacOs ? "linux" : "linux";\n',
            )
        ],
        ["NamesTheThreePlatformsTheWayNodeDoes"],
    ),
    (
        "M13 运行时版本加 v",
        [
            (
                REPORTING,
                "    internal static string RuntimeVersion => Environment.Version.ToString();\n",
                '    internal static string RuntimeVersion => "v" + Environment.Version.ToString();\n',
            )
        ],
        ["ReadsTheRealRuntimeFacts"],
    ),
    (
        "M14 回落不带报告",
        [(REPORTING, FALLBACK_BODY, '                $"Full diagnostics:\\n").ConfigureAwait(false);\n')],
        ["PrintsTheWholeReportWhenTheLogDirectoryCannotBeCreated", "RefusesToOverwriteAnExistingReport"],
    ),
    (
        "M15 回落后不 return",
        [(REPORTING, FALLBACK_BODY + "            return;\n", FALLBACK_BODY)],
        ["PrintsTheWholeReportWhenTheLogDirectoryCannotBeCreated"],
    ),
    (
        "M16 报告不带警告",
        [
            (
                REPORTING,
                "        var report =\n            RawDiagnosticsWarning +\n            JsInspect.Inspect(new StartupReport(\n",
                "        var report =\n            JsInspect.Inspect(new StartupReport(\n",
            )
        ],
        ["PrintsTheSummaryThenTheSavedPath"],
    ),
    (
        "M17 文件名不用接缝编号",
        [
            (
                REPORTING,
                NAME_LINE,
                '            $"startup-{stamp.Replace(":", "-", StringComparison.Ordinal)}'
                '-{Guid.NewGuid():D}.log");\n',
            )
        ],
        ["RefusesToOverwriteAnExistingReport", "NamesTheFileAfterTheSameInstantItReports"],
    ),
    (
        # 默认去处从 stderr 换成 stdout。必须单独一条：`WritesSummaryAndPathToStandardErrorByDefault`
        # 只被 M7 间接打红过（写盘全坏 ⇒ 走回落 ⇒ 文本形状变了），那不是"默认值"这条判据在判。
        "M18 默认去处换成 stdout",
        [(REPORTING, "        Console.Error.Write(text);\n", "        Console.Out.Write(text);\n")],
        ["WritesSummaryAndPathToStandardErrorByDefault"],
    ),
    (
        # 目录权限只留读写（0600）。M9 只动了文件那一格，目录这一格没有它就没有变异约束。
        "M19 目录权限去掉执行位",
        [
            (
                REPORTING,
                "    private static readonly UnixFileMode OwnerOnlyDirectory =\n"
                "        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;\n",
                "    private static readonly UnixFileMode OwnerOnlyDirectory =\n"
                "        UnixFileMode.UserRead | UnixFileMode.UserWrite;\n",
            )
        ],
        ["PassesOwnerOnlyModesToTheFileSystem"],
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
        # ⚠️ xunit v3 的测试工程本身就是 exe，只杀 testhost 拦不住它。
        for image in ("Dsh.Boot.AppBoot.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        return 124, f"<timeout after {timeout}s>"
    return done.returncode, (done.stdout or "") + (done.stderr or "")


def snapshot():
    if PRISTINE.exists():
        # ⚠️ 旧 pristine 会吃掉新代码（上一轮改了源码却还原成上一版的快照）。
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    for path in SOURCE.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.glob("*.cs"):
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
    for image in ("Dsh.Boot.AppBoot.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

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

        applied = []
        bad = None
        for filename, old, new in patches:
            target = SOURCE / filename
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times in {filename}: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8")
            applied.append(target)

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
