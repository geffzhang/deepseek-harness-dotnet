"""§177 的变异测试（B3.4b：`system-prompt` 的服务本体）。

模板照 §176 那份（`mutate_promptrender.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

三个源文件、一条通道（`Dsh.SystemPrompt.Tests`）：`SystemPrompt.cs`（服务本体）、
`ToolOrder.cs`（顺序与快照）、`PromptRender.cs` 只在跨片引用时用不到，所以不列。

每条的判据名字是"期望被打红的那条用例"。目标不是"红了就行"：
一条变异若红了一整片无关项，说明它删多了（§176 的 M2 就这么错过一次）。

  M1  构造器不再按配置注册身份分区
  M2  构造器不再按配置抑制运行时上下文
  M3  分区的位置不再校验有限性
  M4  上下文的位置不再校验有限性
  M5  变量名不合法也放进来
  M6  抑制器注册后不留下撤销动作
  M7  工具提供者注册后不留下撤销动作
  M8  工具提供者清单不再先取快照
  M9  多条 complete 分区不再报错
  M10 complete 分区不留装配前的副本（存引用）
  M11 装配之后不还原 complete 分区
  M12 收集上下文时不按抑制过滤（先求值后丢）
  M13 末尾不再按 required 过滤瀑布加的上下文
  M14 瀑布的 next 给一份空装配
  M15 分区同序时不再按名字（改用文化相关比较）
  M16 注册与撤销不再发变化通知
  M17 「complete 也要过滤上下文」那一支恒假
  M18 toolOrder 的重名不再拒
  M19 toolOrder 缺 rest 标记不再拒
  M20 提供者返回保留名不再拒
  M21 配置点名不在册的工具不再拒
  M22 rest 标记处不插入未列出的工具
  M23 没有配置时不再排序
  M24 排序不再稳定（丢掉收集下标这条第二键）
  M25 参数表只拷一层
  M26 丢掉 deferLoading
  M27 knownNames 退回成 schemas 的名字
  M28 诊断文案里的引号不再转义

⚠️ M9 / M11 / M17 三条打的是同一段末尾逻辑的三个不同判断：
"多于一条就抛"、"装配后还原"、"抑制时只留 required"。任何一条写成恒假，
另外两条仍然会让大部分用例绿——这正是它们必须分开打的原因。

实测见脚本末尾的 VERDICT TABLE。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {"prompt": REPO / "src" / "Dsh.SystemPrompt"}
TEST = REPO / "test" / "Dsh.SystemPrompt.Tests" / "Dsh.SystemPrompt.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.SystemPrompt.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.SystemPrompt.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-promptservice-pristine"
LOCK = PRISTINE.parent / "mut-promptservice.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-promptservice-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

SERVICE = "SystemPrompt.cs"
ORDER = "ToolOrder.cs"

PROVIDERS_SNAPSHOT = (
    "        var providers = _layers.Global.ToolProviders.Values()\n"
    "            .Concat(scopeLayers.SelectMany(layer => layer.ToolProviders.Values()))\n"
    "            .ToList();\n"
)
COMPLETE_SNAPSHOT = (
    "                completeSection = new AssembledSection\n"
    "                {\n"
    "                    Name = assembled.Name,\n"
    "                    Text = assembled.Text,\n"
    "                    Interpolate = assembled.Interpolate,\n"
    "                };\n"
)

MUTATIONS = [
    (
        "M1 构造器不再按配置注册身份分区",
        [(SERVICE, "        if (config.IncludeHarnessIdentity)", "        if (!config.IncludeHarnessIdentity)")],
        ["RegistersTheHarnessIdentityAndTheConfiguredDeploymentPersona",
         "RendersNoPersonaSectionForAPersonaLessDeployment"],
    ),
    (
        "M2 构造器不再按配置抑制运行时上下文",
        [(SERVICE, "        if (!config.IncludeRuntimeContext)", "        if (config.IncludeRuntimeContext)")],
        ["RetainsRequiredUserContextWhenOptionalContextIsSuppressed",
         "CanSuppressRuntimeContextWithoutEvaluatingProvidersOrAcceptingWaterfallAdditions"],
    ),
    (
        "M3 分区的位置不再校验有限性",
        [(SERVICE, "        if (!double.IsFinite(section.Order))", "        if (section.Name.Length < 0)")],
        ["RejectsANonFiniteSectionOrder"],
    ),
    (
        "M4 上下文的位置不再校验有限性",
        [(SERVICE, "        if (!double.IsFinite(context.Order))", "        if (context.Name.Length < 0)")],
        ["RejectsDuplicateAndNonFiniteContextRegistrationsWithoutLeaking"],
    ),
    (
        "M5 变量名不合法也放进来",
        [(SERVICE, "        if (!PromptRender.IsVariableName(name))", "        if (name.Length < 0)")],
        ["RejectsADuplicateVariableNameAndAnUnreferenceableName"],
    ),
    (
        "M6 抑制器注册后不留下撤销动作",
        [(SERVICE,
          "            layer => layer.RuntimeContextSuppressors.Append(true),",
          "            layer => { layer.RuntimeContextSuppressors.Append(true); return () => { }; },")],
        ["LiftsSuppressionWhenTheSuppressorIsDisposed"],
    ),
    (
        "M7 工具提供者注册后不留下撤销动作",
        [(SERVICE,
          "            layer => layer.ToolProviders.Append(provider),",
          "            layer => { layer.ToolProviders.Append(provider); return () => { }; },")],
        ["RemovesToolProviderWhenReturnedDisposerIsCalledDirectly",
         "RemovesContributionsWhenTheContributingFiberIsDisposed"],
    ),
    (
        "M8 工具提供者清单不再先取快照",
        [(SERVICE, PROVIDERS_SNAPSHOT,
          "        var providers = _layers.Global.ToolProviders.Values()\n"
          "            .Concat(scopeLayers.SelectMany(layer => layer.ToolProviders.Values()));\n")],
        ["SnapshotsToolProviderMembershipBeforeEvaluatingAnAssembly"],
    ),
    (
        "M9 多条 complete 分区不再报错",
        [(SERVICE,
          "        if (completeSections.Count > 1)",
          "        if (completeSections.Count < 0)")],
        ["RejectsMultipleEffectiveCompleteSections"],
    ),
    (
        "M10 complete 分区不留装配前的副本（存引用）",
        [(SERVICE, COMPLETE_SNAPSHOT, "                completeSection = assembled;\n")],
        ["RestoresOneCompleteSectionAfterTheAssemblyWaterfall"],
    ),
    (
        "M11 装配之后不还原 complete 分区",
        [(SERVICE,
          "            Sections = completeSection is null ? transformed.Sections : [completeSection],",
          "            Sections = transformed.Sections,")],
        ["RestoresOneCompleteSectionAfterTheAssemblyWaterfall"],
    ),
    (
        "M12 收集上下文时不按抑制过滤（先求值后丢）",
        [(SERVICE,
          "                .Where(entry => !suppressed || entry.Required == true)",
          "                .Where(_ => true)")],
        ["CanSuppressRuntimeContextWithoutEvaluatingProvidersOrAcceptingWaterfallAdditions"],
    ),
    (
        "M13 末尾不再按 required 过滤瀑布加的上下文",
        [(SERVICE,
          "                ? transformed.Contexts.Where(entry => requiredContexts.Contains(entry.Name)).ToList()",
          "                ? transformed.Contexts")],
        ["LiftsSuppressionWhenTheSuppressorIsDisposed"],
    ),
    (
        "M14 瀑布的 next 给一份空装配",
        [(SERVICE,
          "        if (_ctx.Waterfall(AssembleEvent, [assembly, context], () => assembly) is not PromptAssembly transformed)",
          "        if (_ctx.Waterfall(AssembleEvent, [assembly, context], PromptAssembly.Empty) is not PromptAssembly transformed)")],
        ["ComposesMultipleAssembleWaterfallListenersInOrderWithTheContext"],
    ),
    (
        "M15 分区同序时按名字**降序**",
        # ⚠️ 第一版试的是"把 CompareOrdinal 换成 CurrentCulture"，实测 **GREEN**：
        # 本仓 `InvariantGlobalization=true`，文化排序退化成序数排序，两者逐位相同。
        # 这是"这一支在本仓不可观测"的一个真实来源（不是判据没牙齿）——
        # 判据钉的是顺序，而"用哪个比较器"在这台机器上没有差别。于是改成**方向**反了。
        [(SERVICE,
          "        return byOrder != 0 ? byOrder : string.CompareOrdinal(left.Name, right.Name);",
          "        return byOrder != 0 ? byOrder : string.CompareOrdinal(right.Name, left.Name);")],
        ["BreaksEqualSectionOrdersByCodeUnitNameRegardlessOfRegistrationOrder"],
    ),
    (
        "M16 注册与撤销不再发变化通知",
        [(SERVICE,
          "            () => _ctx.Emit(ChangeEvent));",
          "            () => { });")],
        ["EmitsChangeWhenAToolProviderIsRegisteredAndDisposed",
         "EmitsChangeWhenAContextIsRegisteredAndDisposed",
         "ResolvesEachVariableAgainstTheAssembleContextAndEmitsChangeOnRegisterUnregister"],
    ),
    (
        "M17 「complete 也要过滤上下文」那一支恒假",
        [(SERVICE,
          "        if (completeSection is null && !suppressed)",
          "        if (completeSection is null && suppressed && !suppressed)")],
        ["LiftsSuppressionWhenTheSuppressorIsDisposed"],
    ),
    (
        "M18 toolOrder 的重名不再拒",
        [(ORDER, "            if (!seen.Add(name))", "            if (seen.Add(name) && name.Length < 0)")],
        ["RejectsADuplicateNameOrRestEntryAtLoad"],
    ),
    (
        "M19 toolOrder 缺 rest 标记不再拒",
        [(ORDER,
          "        if (!seen.Contains(PromptOrders.ToolOrderRest))",
          "        if (seen.Contains(PromptOrders.ToolOrderRest) && seen.Count < 0)")],
        ["RejectsAToolOrderWithoutTheRestEntry",
         "RejectsAnInvalidToolOrderFromDirectConstruction"],
    ),
    (
        "M20 提供者返回保留名不再拒",
        [(ORDER,
          "        if (tools.Any(tool => string.Equals(tool.Name, PromptOrders.ToolOrderRest, StringComparison.Ordinal)))",
          "        if (tools.Any(tool => string.Equals(tool.Name, PromptOrders.ToolOrderRest, StringComparison.Ordinal)) && tools.Count < 0)")],
        ["RejectsAProviderToolNamedLikeTheReservedRestEntry"],
    ),
    (
        "M21 配置点名不在册的工具不再拒",
        [(ORDER, "        if (unknown.Count > 0)", "        if (unknown.Count < 0)")],
        ["RejectsAnAssemblyNamingToolsThatAreNotRegistered",
         "NamesTheSingleUnregisteredToolWhenNothingIsRegistered"],
    ),
    (
        "M22 rest 标记处不插入未列出的工具",
        [(ORDER, "                ordered.AddRange(rest);", "                ordered.AddRange([]);")],
        ["AppliesConfiguredOrderWithRestInsertedLexicographically"],
    ),
    (
        "M23 没有配置时不再排序",
        [(ORDER, "            return SortedBy(tools, static tool => tool.Name);", "            return tools.ToList();")],
        ["OrdersByLexicographicNameWhenNoToolOrderIsConfigured",
         "OrdersIdenticallyRegardlessOfProviderRegistrationOrder"],
    ),
    (
        "M24 排序不再稳定（丢掉收集下标这条第二键）",
        [(ORDER,
          "            return byName != 0 ? byName : left.Index.CompareTo(right.Index);",
          "            return byName;")],
        ["KeepsCollectionOrderBetweenToolsThatShareAName",
         "KeepsCollectionOrderForManyToolsThatShareAName"],
    ),
    (
        "M25 参数表只拷一层",
        [(ORDER, "            copy[key] = SnapshotValue(value);", "            copy[key] = value;")],
        ["CopiesParametersSoAListenerMutationDoesNotReachTheProvider"],
    ),
    (
        "M26 丢掉 deferLoading",
        [(SERVICE, "                    schema.DeferLoading))", "                    false))")],
        ["AssemblesSnapshotsSoOneStepMutationsDoNotLeakIntoFutureAssemblies"],
    ),
    (
        "M27 knownNames 退回成 schemas 的名字",
        [(SERVICE,
          "            foreach (var name in result.KnownNames ?? schemas.Select(schema => schema.Name).ToList())",
          "            foreach (var name in schemas.Select(schema => schema.Name).ToList())")],
        ["LetsAKnownButRestrictedNameBeAbsentFromTheAssembly"],
    ),
    (
        "M28 诊断文案里的引号不再转义",
        [(ORDER, "                case '\"': builder.Append(\"\\\\\\\"\"); break;", "                case '\"': builder.Append('\"'); break;")],
        ["QuotesActiveCompleteSectionNamesAsJsonLiterals"],
    ),
]


def run(cmd, timeout=None, cwd=None):
    # ⚠️ 输出**必须**落到文件，不能用 `capture_output=True`（那两条管道是同一件事）。
    with open(OUT, "wb") as sink:
        try:
            done = subprocess.run(
                cmd,
                cwd=str(cwd or REPO),
                stdout=sink,
                stderr=subprocess.STDOUT,
                timeout=timeout,
            )
        except subprocess.TimeoutExpired:
            for image in ("Dsh.SystemPrompt.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            return 124, f"<timeout after {timeout}s>"

    return done.returncode, OUT.read_text(encoding="utf-8", errors="replace")


def target_of(filename):
    tag, sep, name = filename.partition(":")
    return SOURCES[tag] / name if sep else SOURCES["prompt"] / filename


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    for tag, source in SOURCES.items():
        bucket = PRISTINE / tag
        bucket.mkdir(parents=True)
        for path in source.glob("*.cs"):
            shutil.copy2(path, bucket / path.name)


def restore():
    for tag, source in SOURCES.items():
        for path in (PRISTINE / tag).iterdir():
            target = source / path.name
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


def check_fragments():
    problems = 0
    for label, patches in ((entry[0], entry[1]) for entry in MUTATIONS):
        for filename, old, _new in patches:
            target = target_of(filename)
            if not target.exists():
                print(f"{label}: MISSING FILE {target}", flush=True)
                problems += 1
                continue
            count = target.read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x in {filename}: {old.strip()[:70]!r}", flush=True)
                problems += 1
    print(f"fragment check: {len(MUTATIONS)} mutations, {problems} problems", flush=True)
    return 0 if problems == 0 else 6


def main():
    if CHECK_ONLY:
        return check_fragments()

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
    for image in ("Dsh.SystemPrompt.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    total = sum(1 for tag in SOURCES for _ in (PRISTINE / tag).iterdir())
    print(f"pristine snapshot: {total} files over {len(SOURCES)} dirs", flush=True)

    # 先确认基线是绿的：否则后面每一格的红都不可信。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or "error" in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    base = summary(out)
    print(f"BASELINE TEST: {base.group(0) if base else '<no summary line>'}", flush=True)
    if code != 0 or base is None or int(base.group(2)) != 0 or int(base.group(3)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4

    verdicts = []
    for label, patches, expected in ((entry[0], entry[1], entry[2]) for entry in MUTATIONS):
        if ONLY and label.split()[0] not in ONLY:
            continue
        restore()

        bad = None
        for filename, old, new in patches:
            target = target_of(filename)
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times in {filename}: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8", newline="")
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

        code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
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
    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    tail = summary(out)
    print(f"RESTORE TEST: {tail.group(0) if tail else '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
