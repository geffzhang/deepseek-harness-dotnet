"""§152 的变异测试（`src/Dsh.Boot.AppBoot/StartupAudit.cs` ＋ `src/Dsh.Loader/ActivationAudit.cs`）。

模板照 §151 那份，四条硬要求原样保留：

  1. 先建 pristine 并**校验基线全绿**——否则"红"可能来自上一轮残留；
  2. 还原用**整文件复制**（不是反向替换）＋ `os.utime`——`copy2` 保留旧 mtime 会让 MSBuild 跳过编译；
  3. 片段出现次数 ≠ 1 记 INVALID——不许当成"变异没引起红灯"；
  4. `run_all()` 先 `rmtree(PRISTINE)` 再 `snapshot()`。

这一片多一处：**两个工程都改**（审计在 `Dsh.Boot.AppBoot`，转发在 `Dsh.Loader`），
所以 pristine 与 restore 覆盖两个目录，跑批也只跑两个测试工程。

各打一条通道：

  M1      禁用的行也照判
  M2      禁用表达式失败时不写阶段
  M3      Active 的行也当未激活
  M4      失败态不 await（于是那条失败根本不进诊断）
  M5      缺的服务算反了
  M6      销毁的 fiber 与"没有 fiber"不分
  M7      importNow 用反
  M8      必需 id 拿模块名去比
  M9      bootstrap Include 不算必需
  M10     告警的单复数不分
  M11     缺服务的单复数不分
  M12     等服务那张表列宽少一格
  M13     等服务的顺序不排（必需的不提前）
  M14     必需标记不打印
  M15     失败的阶段前缀不打印
  M16     同一个异常重复出现
  M17     聚合成员不展开
  M18     cause 链不走
  M19     有栈也不打印栈
  M20     布尔按 .NET 写（`True` 而不是 `true`）
  M21     聚合消息不钉住（BCL 会把内层消息追加进来）
  （M22 已删：同义改写，见文末）
  M23     失败值不进 cause
  M24     少一条必需 id
  M25     诊断里不写模块名
  （M26 已删：不可观测，见文末）
  M27     转发层把 Module 报成 Id

三条这一片自己的注意事项：

  - **M4 红的不是"少一行字"，是"失败完全没有进诊断"**：`await` 换成 `Task.CompletedTask`
    之后 `catch` 一次都不进，`failures` 里就少了这一条——症状是告警条数从 3 变 2。
  - **M13 需要输入顺序配合**：`GroupsOriginalFailureStacksAndPendingServicesInOneStartupDiagnostic`
    的输入里可选的那一条**故意排在最前面**，否则"必需的一律提前"与"原样不动"结局一样（§151 M13 同族）。
  - **M21 打的是 BCL 的一个真实行为**：`new AggregateException(message, inner…)` 会把每个内层
    消息括号追加进 `Message`，于是"同一个失败只出现一次"那条判据会数出三份。

三条**在这一片被证伪、已经删掉**的变异（都跑出绿，各自的原因不同）：

  - **M22「等服务也进 cause」原本是把 `!entry.Outcome.IsPending &&` 去掉**。绿，因为
    `StartupOutcome` 的两个工厂互斥：pending 的 `Error` 恒为 `null`，于是那个前置判断
    是**同义**的。守卫留着（它写的是意图），变异删掉——改它不改变任何行为。
  - **M26「转发层把没有 fiber 报成 Pending」原本是把 `?? Disposed` 换成 `?? Pending`**。
    绿，而且**不可观测**：审计只在 `HasFiber` 为真时才读 `FiberState`（另一处是
    `HasFiber && state == Disposed`），所以"没有 fiber 时那一位是什么"根本没人读。
  - **M7 第一轮绿是假绿**，见 `probe()` 的注释：增量编译吃掉了变异。手工复现是红的
    （`Assert.Null() Failure: Actual "failed to import"`）。

一条**刻意不写**的：把必需的集合换成"值相等"比较。`EntryAudit` 是普通类、没有值相等，
两种比较器在这条路径上结论相同 ⇒ 改它跑不出红，写一条假的还不如不写。
（真风险仍在：换成值相等会把"组内子行与顶层行撞 id"当成同一行。判据由
`CombinesRequiredAndOptionalFailuresWithoutASeparateWarning` 的 `Required` 两位承担。）
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SRC = REPO / "src" / "Dsh.Boot.AppBoot"
LOADER = REPO / "src" / "Dsh.Loader"
TESTS = [
    REPO / "test" / "Dsh.Boot.AppBoot.Tests" / "Dsh.Boot.AppBoot.Tests.csproj",
    REPO / "test" / "Dsh.Loader.Tests" / "Dsh.Loader.Tests.csproj",
]
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-audit-pristine")
LOCK = PRISTINE.parent / "mut-audit.lock"

AUDIT = "StartupAudit.cs"
PROJECTION = "ActivationAudit.cs"

MUTATIONS = [
    (
        "M1 禁用的行也照判",
        SRC,
        AUDIT,
        "                if (entry.Disabled)\n",
        "                if (entry.Disabled && entry.Id.Length < 0)\n",
        ["IgnoresActiveDisabledAndAbsentRequiredEntries"],
    ),
    (
        "M2 禁用表达式失败时不写阶段",
        SRC,
        AUDIT,
        '"disabled expression failed"',
        '"disabled"',
        ["ReportsAThrowingDisabledExpression"],
    ),
    (
        "M3 Active 的行也当未激活",
        SRC,
        AUDIT,
        "            if (state == Active)\n"
        "            {\n"
        "                continue;\n"
        "            }\n",
        "",
        ["IgnoresActiveDisabledAndAbsentRequiredEntries"],
    ),
    (
        "M4 失败态不 await（于是那条失败根本不进诊断）",
        SRC,
        AUDIT,
        "                    await entry.AwaitAsync().ConfigureAwait(false);\n",
        "                    await Task.CompletedTask.ConfigureAwait(false);\n",
        ["WarnsOnceForImportApplyAndDependencyFailures"],
    ),
    (
        "M5 缺的服务算反了",
        SRC,
        AUDIT,
        "entry.Inject.Keys.Where(name => entry.GetService(name) is null)",
        "entry.Inject.Keys.Where(name => entry.GetService(name) is not null)",
        ["WarnsOnceForImportApplyAndDependencyFailures"],
    ),
    (
        "M6 销毁的 fiber 与“没有 fiber”不分",
        SRC,
        AUDIT,
        "if (!entry.HasFiber || entry.FiberState == Disposed)",
        "if (!entry.HasFiber)",
        ["TreatsADisposedFiberAsInactive"],
    ),
    (
        "M7 importNow 用反",
        SRC,
        AUDIT,
        "                if (importNow)\n",
        "                if (!importNow)\n",
        ["SkipsTheImportProbeWhenTheCallerAsksItTo"],
    ),
    (
        "M8 必需 id 拿模块名去比",
        SRC,
        AUDIT,
        "RequiredStartupEntryIds.Contains(entry.Id)",
        "RequiredStartupEntryIds.Contains(entry.Module)",
        ["CombinesRequiredAndOptionalFailuresWithoutASeparateWarning"],
    ),
    (
        "M9 bootstrap Include 不算必需",
        SRC,
        AUDIT,
        "ReferenceEquals(entry, bootstrapInclude) || ",
        "",
        ["RejectsTheBootstrapIncludeEvenWhenItsIdIsNotInTheGlobalList"],
    ),
    (
        "M10 告警的单复数不分",
        SRC,
        AUDIT,
        'failures.Count == 1 ? "entry" : "entries"',
        '"entries"',
        ["ReportsAThrowingDisabledExpression"],
    ),
    (
        "M11 缺服务的单复数不分",
        SRC,
        AUDIT,
        'outcome.Missing.Count == 1 ? "service" : "services"',
        '"services"',
        ["WarnsOnceForImportApplyAndDependencyFailures"],
    ),
    (
        "M12 等服务那张表列宽少一格",
        SRC,
        AUDIT,
        "pending.Max(failure => label(failure.Entry).Length)) + 2;",
        "pending.Max(failure => label(failure.Entry).Length)) + 1;",
        ["GroupsOriginalFailureStacksAndPendingServicesInOneStartupDiagnostic"],
    ),
    (
        "M13 等服务的顺序不排（必需的不提前）",
        SRC,
        AUDIT,
        "        pending = [.. pending.OrderBy(failure => required.Contains(failure.Entry) ? 0 : 1)];\n",
        "        pending = [.. pending];\n",
        ["GroupsOriginalFailureStacksAndPendingServicesInOneStartupDiagnostic"],
    ),
    (
        "M14 必需标记不打印",
        SRC,
        AUDIT,
        '            $"{entry.Id}{(required.Contains(entry) ? " (required)" : "")}";',
        "            entry.Id;",
        ["GroupsOriginalFailureStacksAndPendingServicesInOneStartupDiagnostic"],
    ),
    (
        "M15 失败的阶段前缀不打印",
        SRC,
        AUDIT,
        '{(outcome.Phase is null ? "" : $"{outcome.Phase}: ")}',
        "",
        ["ReportsAThrowingDisabledExpression"],
    ),
    (
        "M16 同一个异常重复出现",
        SRC,
        AUDIT,
        "        if (!seen.Add(error))\n",
        "        if (!seen.Add(error) && error.Message.Length < 0)\n",
        ["RetainsNestedAndSharedErrorsInAFatalDiagnosticWithoutDuplicatingThem"],
    ),
    (
        "M17 聚合成员不展开",
        SRC,
        AUDIT,
        "        if (error is AggregateException aggregate)\n",
        "        if (error is AggregateException aggregate && aggregate.InnerExceptions.Count < 0)\n",
        ["PreservesNestedActivationCauses"],
    ),
    (
        "M18 cause 链不走",
        SRC,
        AUDIT,
        "        if (error.InnerException is { } cause)\n",
        "        if (error.InnerException is { } cause && cause.Message.Length < 0)\n",
        ["PreservesNestedActivationCauses"],
    ),
    (
        "M19 有栈也不打印栈",
        SRC,
        AUDIT,
        "        error.StackTrace is { } stack",
        "        error.StackTrace is { } stack && stack.Length < 0",
        ["DescribePrefixedWithTheTypeNameOnceAnErrorCarriesAStack"],
    ),
    (
        "M20 布尔按 .NET 写（True 而不是 true）",
        SRC,
        AUDIT,
        '        bool flag => flag ? "true" : "false",',
        '        bool flag => flag ? "True" : "False",',
        ["DescribeRendersANonExceptionValueWithoutQuotes"],
    ),
    (
        "M21 聚合消息不钉住（BCL 会把内层消息追加进来）",
        SRC,
        AUDIT,
        "    public override string Message => _message;",
        "    public override string Message => base.Message;",
        ["AggregatesItsOwnMessageInsteadOfAppendingTheMembers"],
    ),
    (
        "M23 失败值不进 cause",
        SRC,
        AUDIT,
        "                exceptions.Add(failure);\n",
        "                _ = failure;\n",
        ["CombinesRequiredAndOptionalFailuresWithoutASeparateWarning"],
    ),
    (
        "M24 少一条必需 id",
        SRC,
        AUDIT,
        '        "web-runtime",\n',
        "",
        ["CombinesRequiredAndOptionalFailuresWithoutASeparateWarning"],
    ),
    (
        "M25 诊断里不写模块名",
        SRC,
        AUDIT,
        '        return $"{entry.Id} ({entry.Module}): {detail}";',
        '        return $"{entry.Id}: {detail}";',
        ["WarnsOnceForImportApplyAndDependencyFailures"],
    ),
    (
        "M27 转发层把 Module 报成 Id",
        LOADER,
        PROJECTION,
        "    public string Module => entry.Options.Name;",
        "    public string Module => entry.Id;",
        ["ProjectsAnActiveEntryOntoTheAuditShape"],
    ),
]


def run(cmd, timeout=None):
    try:
        done = subprocess.run(
            cmd,
            cwd=str(REPO),
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout,
        )
    except subprocess.TimeoutExpired:
        for image in ("Dsh.Boot.AppBoot.Tests.exe", "Dsh.Loader.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        return 124, f"<timeout after {timeout}s>"
    return done.returncode, (done.stdout or "") + (done.stderr or "")


def snapshot():
    for directory in (SRC, LOADER):
        for path in directory.glob("*.cs"):
            shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.glob("*.cs"):
        for directory in (SRC, LOADER):
            target = directory / path.name
            if target.exists():
                shutil.copyfile(path, target)
                os.utime(target, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.startswith("失败 ") and ".Tests" in stripped:
            names.append(stripped.split()[1].split("(")[0])
    return sorted(set(names))


def summaries(output):
    found = []
    for line in output.splitlines():
        if line.startswith("已通过!") or line.startswith("失败!"):
            found.append(line.strip())
    return found


def project_for(directory):
    """要跑哪个测试工程：只看变异落在哪个工程。

    ⚠️ 这一条是**性能也是正确性**：`Dsh.Loader.Tests` 属于"批量跑出残缺汇总"那一族
    （单独跑 72 条，批量里报过 70 并挂住 681 秒）。早先的版本每轮都跑两个工程，
    27 轮下来在它身上耗掉了二十六分钟还没跑完。转发层的三条变异才需要它。
    """
    return TESTS[0] if directory == SRC else TESTS[1]


def probe(directory):
    """编译 ＋ 跑测试一趟。

    ⚠️ **编译必须 `--no-incremental`**：第一版把这两步合成一句 `dotnet test`（让它自己决定
    要不要编译），结果 M7 报 GREEN——手工把同一条变异贴上去再跑同一条用例是红的。
    增量编译在"上一轮刚 restore 过、mtimes 挤在同一秒"时会把变异吃掉，那是**假绿**（§150 同族）。
    """
    project = project_for(directory)
    code, out = run(["dotnet", "build", str(project), "--nologo", "--no-incremental"])
    if code != 0 or " error " in out:
        return code, out
    return run(["dotnet", "test", str(project), "--no-build", "--nologo"], timeout=300)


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
    for image in ("Dsh.Boot.AppBoot.Tests.exe", "Dsh.Loader.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    for project in TESTS:
        code, out = run(["dotnet", "build", str(project), "--nologo"])
        if code != 0 or " error " in out:
            print("BASELINE BUILD FAILED -- aborting", flush=True)
            print(out[-3000:], flush=True)
            return 3

    combined = []
    for project in TESTS:
        _, out = run(["dotnet", "test", str(project), "--no-build", "--nologo"], timeout=300)
        combined.append(out)
    out = "\n".join(combined)
    base = summaries(out)
    print("BASELINE TEST:", base, flush=True)
    if code != 0 or not base or any("失败:     0" not in line for line in base if line.startswith("失败!")):
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4
    if sum(1 for line in base if line.startswith("已通过!")) != len(TESTS):
        print("BASELINE MISSING A SUMMARY -- aborting", flush=True)
        print(base, flush=True)
        return 4

    verdicts = []
    for label, directory, filename, old, new, expected in MUTATIONS:
        restore()
        target = directory / filename
        text = target.read_text(encoding="utf-8")

        if text.count(old) != 1:
            print(f"{label}: INVALID -- fragment occurs {text.count(old)} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(text.replace(old, new, 1), encoding="utf-8")

        code, out = probe(directory)
        if " error " in out:
            errors = [line.strip() for line in out.splitlines() if " error " in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        names = failed_tests(out)
        if names:
            hit = [name for name in expected if any(name in failed for failed in names)]
            mark = "RED" if hit else "RED-ELSEWHERE"
            print(f"{label}: {mark} -- {names[:4]}", flush=True)
            verdicts.append((label, mark, names))
        else:
            print(f"{label}: GREEN -- {summaries(out)}", flush=True)
            verdicts.append((label, "GREEN", []))

    restore()
    for project in TESTS:
        run(["dotnet", "build", str(project), "--nologo"])

    print("\n==== 汇总 ====", flush=True)
    red = sum(1 for _, verdict, _ in verdicts if verdict.startswith("RED"))
    for label, verdict, names in verdicts:
        print(f"  {verdict:<13} {label}", flush=True)
    print(f"\n红 {red} / 总 {len(verdicts)}", flush=True)
    return 0 if red == len(verdicts) else 1


if __name__ == "__main__":
    sys.exit(main())
