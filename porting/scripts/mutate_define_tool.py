"""§196 的变异测试（`defineTool` ＋ 它需要的"工具定义"类型面）。

模板照 §195 那份（`mutate_ptc_calls.py`），五条硬要求原样保留：先 `rmtree` 再 `snapshot()`、
变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、
脚本末尾从 pristine 还原并重建。**基线绿了才拍快照**（§185：被 SIGTERM 打断时 `finally`
不跑，先拍快照会把脏源码写进 pristine）。

与上一片不同的两点：

1. **只有一个源目录、一个判据工程**（`src/Dsh.Tools` → `test/Dsh.Tools.Tests`）。本片落的
   三个文件（`DefineTool.cs` / `ToolDefinition.cs` / `Presentation.cs`）都在同一个工程里，
   没有跨工程的接缝要各跑一遍。
2. **有一条变异要改两个片段**（M10 把 `Other = 0` 从枚举首位挪到末尾）。挪一位不是"改一个
   字"，`expected-hit` 落在 `DefaultsTheCallKindToOther` 的第一句上——那一句判的正是
   "缺省值是不是 other"，而不是"枚举里有几个值"。

  M1  timeoutMs 守卫从 `<= 0` 改成 `< 0`（0 放行）
  M2  删掉 timeoutMs 守卫（不看）
  M3  timeoutMs 的文案改一个字（`positive finite` → `positive`）
  M4  Execute 不校验就进工具体
  M5  Execute 校验失败抛错类型（`ToolArgsError` → `InvalidOperationException`）
  M6  presentCall 不做软校验
  M7  presentResult 不做软校验
  M8  isConcurrencySafe 不做软校验
  M9  isConcurrencySafe 的软校验反向（合法参数反而变成互斥）
  M10 枚举把 Other 挪出 0 位（缺省变成 read）
  M11 SearchPathsCard 的 Card 写成 `paths`（同一族不再共用一个判别值）
  M12 Success.IsError 反成 true（判别值不再由事例决定）
  M13 参数 schema 不编译（原样当 schema 用）
  M14 输出 schema 不编译（原样当 schema 用）
  M15 DeferLoading 恒真
  M16 DeferContext 不记录
  M17 ConcludeTurn 不置位（`= true` → `= false`：保留赋值，否则 CS0649 变编译失败）
  M18 Execute 把 `null` 而不是入参交给工具体

⚠️ **故意不写的两条**：
① "两棵 schema 只编译一次"（把编译提到闭包外）——重编译出来的 schema 与第一次相等，
   行为逐字相同，任何判据都读不出来。它不是语义而是"同一份契约只有一个来源"，
   理由写在 `DefineToolTests` 的类型注释里，不在这里造假（同 §195 对 `AbortSignal.Any`
   里"已中止一侧立刻传过去"的处置）。
② "参数容器的强转"（`ParametersOf` 里那次 `as`）——编译出来的根**一定**是对象根，
   去掉强转只会变成编译错误；留着 `?? throw` 那一支并没有可构造的输入能让它抛。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

FILES = {
    "DefineTool.cs": REPO / "src" / "Dsh.Tools",
    "ToolDefinition.cs": REPO / "src" / "Dsh.Tools",
    "Presentation.cs": REPO / "src" / "Dsh.Tools",
}

SOURCES = sorted({path for path in FILES.values()})

SUITES = {
    "tools": (
        REPO / "test" / "Dsh.Tools.Tests" / "Dsh.Tools.Tests.csproj",
        REPO / "test" / "Dsh.Tools.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe",
    ),
}

PRISTINE = REPO / "porting" / "scripts" / "mut-definetool-pristine"
LOCK = PRISTINE.parent / "mut-definetool.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-definetool-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
TIMEOUT_POSITIVE = "AttachesAPositiveTimeoutToTheDefinition"
TIMEOUT_OMITTED = "OmitsTheTimeoutWhenItIsNotDeclared"
TIMEOUT_REJECT = "RejectsAZeroOrNegativeTimeout"
PRESENTERS = "ThreadsTheTwoPresentersOntoTheDefinition"
PRESENTERS_ABSENT = "LeavesThePresentersAbsentWhenTheyAreNotDeclared"
SOFT = "ValidatesPresenterArgumentsSoftlySoReplayNeverThrows"
REJECT_ARGS = "RejectsMalformedArgumentsBeforeTheBodyRuns"
BODY_ARGS = "RunsTheBodyWithTheArgumentsItValidated"
PARAM_ROOT = "CompilesTheParameterRootIntoAnImplicitOpenObject"
OUTPUT_ROOT = "CompilesTheOutputRootSoTheAuthorOnlyJsonNodeLosesItsType"
SCHEMA_FIELDS = "CarriesNameDescriptionAndDeferLoadingOntoTheSchema"
CONCURRENCY = "TreatsAnInvalidConcurrencyProbeAsExclusiveWithoutThrowing"
DEFERRED = "CollectsDeferredContextsInCallOrder"
CONCLUDE = "ConcludesTheTurnOnlyWhenAsked"
KIND_DEFAULT = "DefaultsTheCallKindToOther"
CARD_SHARED = "SharesOneCardValueAcrossTheTwoVariantsOfOneFamily"
ERROR_FLAG = "ReportsTheErrorFlagFromTheResultVariantNotFromAField"

# 每一条：(标题, [(文件名, 原文, 变异体)], 预期命中, suite)
MUTATIONS = [
    (
        "M1 timeoutMs 守卫放行 0",
        [("DefineTool.cs",
          "if (options.TimeoutMs is { } timeoutMs && timeoutMs <= 0)",
          "if (options.TimeoutMs is { } timeoutMs && timeoutMs < 0)")],
        [TIMEOUT_REJECT],
        "tools",
    ),
    (
        "M2 timeoutMs 完全不看",
        [("DefineTool.cs",
          "        if (options.TimeoutMs is { } timeoutMs && timeoutMs <= 0)\n"
          "        {\n"
          "            throw new InvalidOperationException(\n"
          "                $\"defineTool({options.Name}): timeoutMs must be a positive finite number\");\n"
          "        }\n",
          "")],
        [TIMEOUT_REJECT],
        "tools",
    ),
    (
        "M3 timeoutMs 文案少一个词",
        [("DefineTool.cs",
          "timeoutMs must be a positive finite number",
          "timeoutMs must be a positive number")],
        [TIMEOUT_REJECT],
        "tools",
    ),
    (
        "M4 Execute 不校验就进工具体",
        [("DefineTool.cs",
          "                var violations = Validate(args);\n"
          "                if (violations.Count > 0) throw new ToolArgsError(violations);\n"
          "                return await options.Execute(args, exec).ConfigureAwait(false);",
          "                return await options.Execute(args, exec).ConfigureAwait(false);")],
        [REJECT_ARGS],
        "tools",
    ),
    (
        "M5 校验失败抛错的类型",
        [("DefineTool.cs",
          "if (violations.Count > 0) throw new ToolArgsError(violations);",
          "if (violations.Count > 0) throw new InvalidOperationException(string.Join(\"; \", violations));")],
        [REJECT_ARGS],
        "tools",
    ),
    (
        "M6 presentCall 不做软校验",
        [("DefineTool.cs",
          "            PresentCall: options.PresentCall is { } presentCall\n"
          "                ? args => Validate(args).Count == 0 ? presentCall(args) : null\n"
          "                : null,",
          "            PresentCall: options.PresentCall is { } presentCall\n"
          "                ? args => presentCall(args)\n"
          "                : null,")],
        [SOFT],
        "tools",
    ),
    (
        "M7 presentResult 不做软校验",
        [("DefineTool.cs",
          "            PresentResult: options.PresentResult is { } presentResult\n"
          "                ? (args, result) => Validate(args).Count == 0 ? presentResult(args, result) : null\n"
          "                : null);",
          "            PresentResult: options.PresentResult is { } presentResult\n"
          "                ? (args, result) => presentResult(args, result)\n"
          "                : null);")],
        [SOFT],
        "tools",
    ),
    (
        "M8 isConcurrencySafe 不做软校验",
        [("DefineTool.cs",
          "                ? args => Validate(args).Count == 0 && concurrencySafe(args)",
          "                ? args => concurrencySafe(args)")],
        [CONCURRENCY],
        "tools",
    ),
    (
        "M9 isConcurrencySafe 软校验反向",
        [("DefineTool.cs",
          "                ? args => Validate(args).Count == 0 && concurrencySafe(args)",
          "                ? args => Validate(args).Count != 0 && concurrencySafe(args)")],
        [CONCURRENCY],
        "tools",
    ),
    (
        "M10 枚举把 Other 挪出 0 位",
        [("Presentation.cs",
          "    /// <summary>没有更合适的类别时的兜底（上游缺省值）。</summary>\n"
          "    Other = 0,\n\n"
          "    /// <summary>读文件 / 读资源。</summary>\n"
          "    Read,\n",
          "    /// <summary>读文件 / 读资源。</summary>\n"
          "    Read,\n"),
         ("Presentation.cs",
          "    /// <summary>取远端内容。</summary>\n    Fetch,\n}",
          "    /// <summary>取远端内容。</summary>\n    Fetch,\n\n"
          "    /// <summary>没有更合适的类别时的兜底（上游缺省值）。</summary>\n    Other,\n}")],
        [KIND_DEFAULT],
        "tools",
    ),
    (
        "M11 路径检索的 Card 不再与内容检索共用",
        [("Presentation.cs",
          "        /// <summary>卡片判别值（与 <c>SearchMatchesCard</c> 共用 <c>search</c>）。</summary>\n"
          "        public string Card => \"search\";",
          "        /// <summary>卡片判别值（与 <c>SearchMatchesCard</c> 共用 <c>search</c>）。</summary>\n"
          "        public string Card => \"paths\";")],
        [CARD_SHARED],
        "tools",
    ),
    (
        "M12 成功事例的 IsError 反成 true",
        [("ToolDefinition.cs",
          "        /// <summary>恒为 <see langword=\"false\"/>。</summary>\n"
          "        public bool IsError => false;",
          "        /// <summary>恒为 <see langword=\"false\"/>。</summary>\n"
          "        public bool IsError => true;")],
        [ERROR_FLAG],
        "tools",
    ),
    (
        "M13 参数 schema 不编译",
        [("DefineTool.cs",
          "        var parameters = AuthorSchema.CompileParameterSpec(options.Parameters);",
          "        var parameters = JsonSchemaNode.FromRaw(options.Parameters);")],
        [PARAM_ROOT],
        "tools",
    ),
    (
        "M14 输出 schema 不编译",
        [("DefineTool.cs",
          "        var outputSchema = AuthorSchema.CompileValueSpec(options.Output.Schema);",
          "        var outputSchema = JsonSchemaNode.FromRaw(options.Output.Schema);")],
        [OUTPUT_ROOT],
        "tools",
    ),
    (
        "M15 DeferLoading 恒真",
        [("DefineTool.cs",
          "                options.DeferLoading),",
          "                true),")],
        [SCHEMA_FIELDS],
        "tools",
    ),
    (
        "M16 DeferContext 不记录",
        [("ToolDefinition.cs",
          "        _deferredContexts.Add(context);",
          "        _ = context;")],
        [DEFERRED],
        "tools",
    ),
    (
        "M17 ConcludeTurn 不置位",
        [("ToolDefinition.cs",
          "    public void ConcludeTurn() => _concludesTurn = true;",
          "    public void ConcludeTurn() => _concludesTurn = false;")],
        [CONCLUDE],
        "tools",
    ),
    (
        "M18 工具体拿到的是 null 而不是入参",
        [("DefineTool.cs",
          "                return await options.Execute(args, exec).ConfigureAwait(false);",
          "                return await options.Execute(null, exec).ConfigureAwait(false);")],
        [BODY_ARGS],
        "tools",
    ),
]


def run(cmd, timeout=600, cwd=None):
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
            for image in ("Dsh.Tools.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            return 124, f"<timeout after {timeout}s>"

    return done.returncode, OUT.read_text(encoding="utf-8", errors="replace")


def target_of(filename):
    return FILES[filename]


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
        match = re.search(r"失败:\s*(\d+)，通过:\s*(\d+)，已跳过:\s*(\d+)，总计:\s*(\d+)", line)
        if match:
            failed, passed, skipped, total = (int(match.group(i)) for i in (1, 2, 3, 4))
            return re.match(r"(?P<all>.*)", f"Total: {total}, Errors: 0, Failed: {failed}, Skipped: {skipped}")
    return None


def check_fragments():
    problems = 0
    for label, patches, _expected, suite in MUTATIONS:
        if suite.partition("#")[0] not in SUITES:
            print(f"{label}: UNKNOWN SUITE {suite}", flush=True)
            problems += 1
        for filename, old, _new in patches:
            target = target_of(filename)
            if not target.exists():
                print(f"{label}: MISSING FILE {target}", flush=True)
                problems += 1
                continue
            count = (target / filename).read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x in {filename}: {old.strip()[:70]!r}", flush=True)
                problems += 1
    print(f"fragment check: {len(MUTATIONS)} mutations, {problems} problems", flush=True)
    return 0 if problems == 0 else 6


def baseline(suites):
    """选中的判据工程都要绿：任何一格红着，后面每一格的红都不可信。

    ⚠️ **判据 exe 一律从仓库根目录跑**（`cwd=REPO`）。§195 实测：同一份二进制从
    `bin/Debug/net11.0` 里跑会停在 `Starting:`、从仓库根跑 0.65 秒拿回全部条数。
    ⚠️ **基线要跑两遍**：这一族的常规动作（`11-test-baseline.md` 第 52 次起），
    第二遍还拿不到照样中止。
    """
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


if __name__ == "__main__":
    sys.exit(main())
