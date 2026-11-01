"""§203 的变异测试（B3.9a：`tools` 的注册表半边）。

模板照 §202 那份（`mutate_approval.py`），五条硬要求原样保留：先 `rmtree` 再 `snapshot()`、
变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、
脚本末尾从 pristine 还原并重建。**基线绿了才拍快照**。

这一片的三个特点：

1. **两个源目录**（`src/Dsh.Tools` 与 `src/Dsh.Ai`）。后者只为 `JsonValues.Snapshot` 进来：
   深拷贝退化成浅拷贝时，只有"投影时脱钩"那条判据能红，而它判的正是 `schemas()` 交出去的
   那份参数表与注册表里那份是不是同一棵树。
2. **本片没有一条依赖真实时间、并发或线程**：全部改动都是层的归属、集合的交集与判别式，
   于是不应出现 TIMEOUT。真出现就说明变异改到了全局语义（`--check` 过不了的必改）。
3. **`ToolRuntime` 的四个写入口不收默认的 `caller`**（`C303`）。M1 就是"落回全局层"那一条：
   它是这一片最容易犯、也最难发现的错（症状是作用域注册被全局视图看见）。

  M1   Layered 用 _ctx 而不是 caller（作用域注册静默落进全局层）
  M2   作用域**自己的**注册也过一遍过滤
  M4   一层的多条过滤只看第一条（交集退化成"第一条赢"）
  M5   保留名 run_code 不拒
  M6   timeoutMs 非正数不拒
  M7   重名文案的全局 / 作用域两级对调
  M8   折叠判别式写成 nested（父子派发反过来）
  M10  executionMode 不接分类器的抛
  M11  executionMode 不给分类器参数
  M12  未知工具的错误码换掉
  M13  失败内容不带 `Error: ` 信封
  M14  schemas() 不脱钩（detach: true 翻成 false）
  M15  深拷贝退化成浅拷贝（JsonValues 的字典那一臂原样返回）
  M16  投影时把 deferLoading 丢掉
  M17  maxParallelSubCalls 的守卫删掉
  M18  注册返回的句柄不撤销（`() => {}`）
  M19  可命名的全局名字集合换成"全部已知名字"

⚠️ **故意不写的几条**：

① **`presentAs` 与 `guard` 一条判据都打不到**。上游它们各自的判据在
   `describe('scoped execution dispatch')` 里（守卫**在管线里**才被裁决）与 PTC 传输那半边
   （`presentAs` 要挂 SDK / 折叠两段提示词）。本片不落管线（`C304`）⇒ 删掉
   `presentAs` 的冲突检查、删掉 `Guard` 的 `notify: false`、删掉 `ToolLayer.IsEmpty` 里的
   `Mode is null`，**一条都不会红**。这是"本仓此刻不可观测"，不是"判据有牙齿"，记 GREEN。
② **`ToolNotFoundError` 的 `reachableFrom` 那句文案**同理：只有 PTC 折叠才会产出它。
③ **truthy 但非布尔的分类器**（上游 `it('treats a truthy non-boolean raw result as exclusive')`）
   在 C# 里不可表达：`IsConcurrencySafe` 是 `Func<object?, bool>`，没有"真值但不是 true"这个状态。
   ⇒ 那条判据弄不红，别算覆盖（同 `CS9385` 那条先例）。
④ **`isConcurrencySafe never reaches the model-facing schemas()`** 由组合保证：
   `ToolDefinition` 持有 `ToolSchema` 一份（`C286`），回调根本不在那个类型上。
   ⇒ 该判据结构上不可红；它的**可观测那一半**换成 M14/M15（参数表脱钩）。
⑤ **`compiles the readonly filter values at registration`（R_COMPILE）与
   `applies snapshotted filters to the live global registry…`（R_LIVE）没有变异**。
   两条都要把 `CompiledToolRestriction` 的语义改成"快照"才能红，而那不是一行替换能表达的
   （要改类型）。判据留着（它们防的是真回归），但**本表不假装覆盖它们**。
⑥ `classifies invalid … arguments as exclusive without throwing` **没有单独的判据**：它的等价物在
   `DefineTool.Create` 的包装里（`Validate(args).Count == 0 && concurrencySafe(args)`），
   而那一层由 `Dsh.Tools.Tests` 里 `DefineTool` 那 17 条覆盖。本片不重复。旁证是 M11 的**副作用**：
   `classify(null)` 会让 `Validate(null)` 抛 ⇒ `ReturnsParallelOnlyForAnExplicitTrueClassifier` 也红。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

SOURCES = [
    REPO / "src" / "Dsh.Tools",
    REPO / "src" / "Dsh.Ai",
]

SUITES = {
    "tools": (
        REPO / "test" / "Dsh.Tools.Tests" / "Dsh.Tools.Tests.csproj",
        REPO / "test" / "Dsh.Tools.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe",
    ),
}

PRISTINE = REPO / "porting" / "scripts" / "mut-tools-pristine"
LOCK = PRISTINE.parent / "mut-tools.lock"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

# ── 判据名字（只留方法名，报告里好读） ────────────────────────────────────
S_FILED = "AScopedToolIsFiledInItsOwnLayerAndInvisibleEverywhereElse"
S_SHADOW = "ScopedShadowsGlobalOnANameConflictInEitherRegistrationOrder"
S_DUP = "DuplicateNameWithinOneLayerIsRejectedAndTheGlobalMessageNamesAgentCtx"
S_DISPOSE = "DisposingTheScopeUnwindsItsRegistrationsAndLeavesNoResidue"
R_MASKS = "RestrictMasksGlobalToolsAndKeepsScopeLocalOnes"
R_LIVE = "RestrictAppliesToTheLiveGlobalRegistryBeforeMergingLaterScopeTools"
R_INTERSECT = "RestrictionsIntersectAndLiftIndependently"
R_COMPILE = "RestrictCompilesFilterValuesAtRegistration"
R_LOUD = "RestrictFailsLoudOnAnUnscopedCallAnEmptyFilterAndNamesItDoesNotInherit"
R_CHILD = "RestrictFiltersToolsTheChildInheritsFromAnAncestorScope"
R_OWN = "KeepsTheChildsOwnRegistrationsOutsideItsOwnFilter"
R_ANCESTOR = "AnAncestorsRestrictionReachesEveryScopeNestedInsideIt"
G_GET = "GetReturnsTheRegisteredDefinition"
G_NULL = "GetReturnsNullForUnknownToolNames"
E_TRUE = "ReturnsParallelOnlyForAnExplicitTrueClassifier"
E_DEFAULT = "DefaultsToExclusiveForAToolWithNoClassifier"
E_UNKNOWN = "ReturnsExclusiveForAnUnknownTool"
E_FALSE = "ReturnsExclusiveWhenTheClassifierSaysFalseForTheseArguments"
E_THROW = "TreatsAThrowingClassifierAsExclusive"
E_ARGS = "TheClassifierReadsTheParsedArgumentsNotTheRawCall"
V_RESERVED = "RegisterRejectsTheReservedTransportName"
V_TIMEOUT = "RegisterRejectsANonPositiveTimeout"
P_ASSEMBLY = "SchemasFeedTheSystemPromptAssembly"
P_DEFER = "DeferredLoadingSurvivesTheProjection"
P_SCOPED = "AScopedProjectionOnlySeesThatScopesSurface"
P_DETACH = "SchemasDetachTheParametersTheyHandOut"
X_NOTFOUND = "AnUnknownToolIsARoutableFailureNotAnException"
X_THROW = "AThrowingBodyBecomesAFailedResultAndAVisibleToolRuns"
C_SUB = "ADeploymentConfigWithANonPositiveSubCallCapIsRejectedAtConstruction"
C_PTC = "ADeploymentDefaultOfPtcCollapsesModelDirectCallsButNotNestedOnes"

# 每一条：(标题, [(文件名, 原文, 变异体)], 预期命中, suite)
MUTATIONS = [
    (
        "M1 Layered 落回 _ctx",
        [("ToolRuntime.cs",
          "        var handle = _layers.Effect(caller, action, label, notify);",
          "        var handle = _layers.Effect(_ctx, action, label, notify);")],
        [S_FILED, S_SHADOW, S_DUP, S_DISPOSE, R_MASKS, R_LIVE, R_INTERSECT, R_COMPILE,
         R_LOUD, R_CHILD, R_OWN, R_ANCESTOR, P_SCOPED],
        "tools",
    ),
    (
        "M2 自己的注册也过过滤",
        [("ToolRegistry.cs",
          "                knownNames.Add(entry.Key);\n"
          "                visible[entry.Key] = entry.Value;",
          "                knownNames.Add(entry.Key);\n"
          "                if (chain.All(layer => layer.Admits(entry.Key)))\n"
          "                {\n"
          "                    visible[entry.Key] = entry.Value;\n"
          "                }")],
        [R_MASKS, R_OWN],
        "tools",
    ),
    (
        "M4 一层多条过滤只看第一条",
        [("ToolRegistry.cs",
          "        foreach (var filter in Restrictions.Values())\n"
          "        {\n"
          "            if ((filter.Allow is { } allow && !allow.Contains(name))\n"
          "                || (filter.Deny is { } deny && deny.Contains(name)))\n"
          "            {\n"
          "                return false;\n"
          "            }\n"
          "        }",
          "        foreach (var filter in Restrictions.Values())\n"
          "        {\n"
          "            return !((filter.Allow is { } allow && !allow.Contains(name))\n"
          "                || (filter.Deny is { } deny && deny.Contains(name)));\n"
          "        }")],
        [R_INTERSECT],
        "tools",
    ),
    (
        "M5 保留名不拒",
        [("ToolRuntime.cs",
          "        if (string.Equals(name, RunCodeName, StringComparison.Ordinal))\n"
          "        {\n"
          "            throw new InvalidOperationException(\n"
          "                $\"tool name \\\"{RunCodeName}\\\" is reserved for the PTC mode presentation transport"
          " and cannot be registered or shadowed\");\n"
          "        }\n\n",
          "")],
        [V_RESERVED],
        "tools",
    ),
    (
        "M6 timeoutMs 非正数不拒",
        [("ToolRuntime.cs",
          "        if (definition.TimeoutMs is { } timeoutMs && timeoutMs <= 0)\n"
          "        {\n"
          "            throw new InvalidOperationException(\n"
          "                $\"tool \\\"{name}\\\" timeoutMs must be a positive finite number\");\n"
          "        }\n\n",
          "")],
        [V_TIMEOUT],
        "tools",
    ),
    (
        "M7 重名文案两级对调",
        [("ToolRegistry.cs",
          "            scope is null\n"
          "                ? $\"tool \\\"{name}\\\" is already registered (for a per-agent variant, register"
          " through that agent's `agent.ctx` instead)\"\n"
          "                : $\"tool \\\"{name}\\\" is already registered in this scope\"",
          "            scope is null\n"
          "                ? $\"tool \\\"{name}\\\" is already registered in this scope\"\n"
          "                : $\"tool \\\"{name}\\\" is already registered (for a per-agent variant, register"
          " through that agent's `agent.ctx` instead)\"")],
        [S_DUP],
        "tools",
    ),
    (
        "M8 折叠判别式写成 nested",
        [("ToolRuntime.cs",
          "        !nested\n        && ModeFor(scope) == ToolPresentationMode.Ptc",
          "        nested\n        && ModeFor(scope) == ToolPresentationMode.Ptc")],
        [C_PTC],
        "tools",
    ),
    (
        "M10 executionMode 不接分类器的抛",
        [("ToolRuntime.cs",
          "        try\n"
          "        {\n"
          "            return classify(exec.Arguments) ? ToolExecutionMode.Parallel : ToolExecutionMode.Exclusive;\n"
          "        }\n"
          "        catch (Exception)\n"
          "        {\n"
          "            return ToolExecutionMode.Exclusive;\n"
          "        }",
          "        return classify(exec.Arguments) ? ToolExecutionMode.Parallel : ToolExecutionMode.Exclusive;")],
        [E_THROW],
        "tools",
    ),
    (
        "M11 executionMode 不给分类器参数",
        [("ToolRuntime.cs",
          "            return classify(exec.Arguments) ? ToolExecutionMode.Parallel : ToolExecutionMode.Exclusive;",
          "            return classify(null) ? ToolExecutionMode.Parallel : ToolExecutionMode.Exclusive;")],
        [E_ARGS, E_FALSE],
        "tools",
    ),
    (
        "M12 未知工具的错误码换掉",
        [("ToolRegistry.cs",
          "    public const string ErrorCode = \"UNKNOWN_TOOL\";",
          "    public const string ErrorCode = \"TOOL_NOT_FOUND\";")],
        [X_NOTFOUND],
        "tools",
    ),
    (
        "M13 失败内容不带 Error: 信封",
        [("ToolRuntime.cs",
          "            [new TextBlock($\"Error: {message}\")]);",
          "            [new TextBlock(message)]);")],
        [X_NOTFOUND, X_THROW],
        "tools",
    ),
    (
        "M14 schemas() 不脱钩",
        [("ToolRuntime.cs",
          "            schemas.Add(SchemaOf(definition, detach: true));",
          "            schemas.Add(SchemaOf(definition, detach: false));")],
        [P_DETACH],
        "tools",
    ),
    (
        "M15 深拷贝退化成浅拷贝",
        [("JsonValues.cs",
          "        IReadOnlyDictionary<string, object?> map => Snapshot(map),",
          "        IReadOnlyDictionary<string, object?> map => map,")],
        [P_DETACH],
        "tools",
    ),
    (
        "M16 投影时丢掉 deferLoading",
        [("ToolRuntime.cs",
          "    private static ToolSchema SchemaOf(ToolDefinition definition, bool detach) =>\n"
          "        detach\n"
          "            ? definition.Schema with { Parameters = JsonValues.Snapshot(definition.Schema.Parameters) }\n"
          "            : definition.Schema;",
          "    private static ToolSchema SchemaOf(ToolDefinition definition, bool detach) =>\n"
          "        detach\n"
          "            ? definition.Schema with\n"
          "            {\n"
          "                Parameters = JsonValues.Snapshot(definition.Schema.Parameters),\n"
          "                DeferLoading = false,\n"
          "            }\n"
          "            : definition.Schema with { DeferLoading = false };")],
        [P_DEFER],
        "tools",
    ),
    (
        "M17 maxParallelSubCalls 守卫删掉",
        [("ToolRuntime.cs",
          "        if (config.MaxParallelSubCalls < 1)\n"
          "        {\n"
          "            throw new InvalidOperationException(\"maxParallelSubCalls must be a positive integer\");\n"
          "        }\n\n",
          "")],
        [C_SUB],
        "tools",
    ),
    (
        "M18 注册句柄不撤销",
        [("ToolRuntime.cs",
          "        return handle.Dispose;",
          "        return static () => { };")],
        [R_INTERSECT],
        "tools",
    ),
    (
        "M19 可命名集合换成全部已知名字",
        [("ToolRegistry.cs",
          "        return new ToolView(visible, knownNames, restrictableNames);",
          "        return new ToolView(visible, knownNames, knownNames);")],
        [R_LOUD],
        "tools",
    ),
]


def target_of(filename):
    for source in SOURCES:
        if (source / filename).exists():
            return source
    raise SystemExit(f"missing file: {filename}")


def run(command, timeout=None, cwd=None):
    """跑一条命令，输出**重定向到文件**再读（接管道会挂住，§196）。"""
    log = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-tools-run.txt"
    with log.open("wb") as handle:
        try:
            code = subprocess.run(
                command,
                stdout=handle,
                stderr=subprocess.STDOUT,
                timeout=timeout,
                cwd=cwd,
                check=False,
            ).returncode
        except subprocess.TimeoutExpired:
            return 124, log.read_text(encoding="utf-8", errors="replace")
    return code, log.read_text(encoding="utf-8", errors="replace")


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    for index, source in enumerate(SOURCES):
        bucket = PRISTINE / f"{index:02d}-{source.name}"
        bucket.mkdir(parents=True)
        for path in source.glob("*.cs"):
            shutil.copy2(path, bucket / path.name)


def restore():
    for index, source in enumerate(SOURCES):
        for path in (PRISTINE / f"{index:02d}-{source.name}").iterdir():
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
    for label, patches, _expected, suite in MUTATIONS:
        if suite.partition("#")[0] not in SUITES:
            print(f"{label}: UNKNOWN SUITE {suite}", flush=True)
            problems += 1
        for filename, old, _new in patches:
            try:
                target = target_of(filename) / filename
            except SystemExit as error:
                print(f"{label}: {error}", flush=True)
                problems += 1
                continue
            count = target.read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x in {filename}: {old.strip()[:70]!r}", flush=True)
                problems += 1
    print(f"fragment check: {len(MUTATIONS)} mutations, {problems} problems", flush=True)
    return 0 if problems == 0 else 6


def baseline(suites):
    """选中的判据工程都要绿：任何一格红着，后面每一格的红都不可信。"""
    verdicts = {}
    for suite in sorted(suites):
        project, runner = SUITES[suite.partition("#")[0]]
        code, out = run(["dotnet", "build", str(project), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            print(f"BASELINE BUILD FAILED ({suite}) -- aborting", flush=True)
            print(out[-3000:], flush=True)
            return None

        found = None
        for attempt in (1, 2):
            code, out = run([str(runner)], timeout=180, cwd=REPO)
            found = summary(out)
            print(f"BASELINE {suite} (attempt {attempt}): "
                  f"{found.group(0) if found else '<no summary line>'}", flush=True)
            if code == 0 and found is not None:
                break
            found = None

        if found is None:
            print(f"BASELINE IS RED ({suite}) -- aborting", flush=True)
            print(out[-3000:], flush=True)
            return None
        verdicts[suite] = found
    return verdicts


def run_all():
    for image in ("Dsh.Tools.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    chosen = [entry for entry in MUTATIONS if not ONLY or entry[0].split()[0] in ONLY]
    suites = {entry[3] for entry in chosen}

    if baseline(suites) is None:
        return 4

    snapshot()
    total = sum(1 for bucket in PRISTINE.iterdir() for _ in bucket.iterdir())
    print(f"pristine snapshot: {total} files over {len(SOURCES)} dirs", flush=True)

    verdicts = []
    for label, patches, expected, suite in chosen:
        restore()

        bad = None
        for filename, old, new in patches:
            target = target_of(filename) / filename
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

        base, _, klass = suite.partition("#")
        project, runner = SUITES[base]
        code, out = run(["dotnet", "build", str(project), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            errors = [line.strip() for line in out.splitlines() if " error " in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        command = [str(runner)]
        if klass:
            command += ["-class", f"Dsh.Tools.Tests.{klass}"]
        code, out = run(command, timeout=180, cwd=REPO)
        if code == 124:
            for image in ("Dsh.Tools.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        landed = [name for name in expected if name in reds]
        state = "RED" if code != 0 or reds else "GREEN"
        print(f"{label}: {state} | failed={reds} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    after = baseline(suites)
    print(f"RESTORE: {'ok' if after else 'FAILED'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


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


if __name__ == "__main__":
    sys.exit(main())
