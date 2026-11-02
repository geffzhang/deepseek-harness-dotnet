#!/usr/bin/env python3
"""B3.9g（`run_code` 的定义面 ＋ 装配面）的变异表。

每条变异是一个 (文件, 原文, 改后, 预期打红的判据名) 四元组。纪律同前几片：
`--check` 先验原文唯一；每条变异自己必须能编译；红不了就补判据、重写变异，
或者如实记 TIMEOUT/BUILD-FAILED 而不计覆盖。

用法：
    python porting/scripts/mut_runwire.py --check     # 只验原文唯一性
    python porting/scripts/mut_runwire.py             # 全跑
    python porting/scripts/mut_runwire.py M3 M7       # 只跑指定几条
"""

import argparse
import pathlib
import re
import shutil
import subprocess
import sys
import tempfile

ROOT = pathlib.Path("E:/GitHub/deepseek-harness-dotnet")
RUNTIME = "src/Dsh.Tools/ToolRuntime.cs"
DEFINITION = "src/Dsh.Tools/RunCodeDefinition.cs"
TESTS = "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
CLASS = "Dsh.Tools.Tests.RunCodeWireTests"

MUTATIONS = [
    # ── 装配面：wireSchemas 的三支 ─────────────────────────────────────────
    (
        "M1",
        RUNTIME,
        "                every.Add(SchemaOf(definition, detach: false));",
        "                _ = SchemaOf(definition, detach: false);",
        "NativeModeContributesEverySchemaAndNoSdkSectionNeedingNoRuntime",
        "native 支只投影不装表 ⇒ 装配里一个工具都没有",
    ),
    (
        "M2",
        RUNTIME,
        """            if (string.Equals(schema.Name, RunCodeName, StringComparison.Ordinal))
            {
                ptc.Add(schema);
            }""",
        "            ptc.Add(schema);",
        "PtcModeContributesExactlyRunCodePlusTheSdkSection",
        "ptc 支不筛保留名 ⇒ 模型在 ptc 下看得见全部工具",
    ),
    (
        "M3",
        RUNTIME,
        "        return new ToolProviderResult(ptc, [RunCodeName]);",
        "        return new ToolProviderResult(ptc, [.. view.KnownNames]);",
        "RejectsTheAssemblyWhenToolOrderNamesANativeToolPtcNoLongerContributes",
        "knownNames 交过滤前的全集 ⇒ `toolOrder` 里写 echo 的部署照样装得上",
    ),
    (
        "M4",
        RUNTIME,
        "            ModeFor(scope) == ToolPresentationMode.Native ? null : RequirePtcTransport());",
        "            null);",
        "PtcModeContributesExactlyRunCodePlusTheSdkSection",
        "view 不追加保留名 ⇒ 装配里没有 run_code",
    ),
    (
        "M5",
        RUNTIME,
        "        if (Named(filter, RunCodeName))",
        "        if (Named(filter, RunCodeName) && filter.Allow is null && filter.Deny is null)",
        "ReservesTheNameAgainstScopedShadowsAndExplicitRestrictions",
        "限制面放行保留名 ⇒ `allow: ['run_code']` 不再响亮失败",
    ),
    (
        "M6",
        RUNTIME,
        """            if (string.Equals(definition.Name, RunCodeName, StringComparison.Ordinal))
            {
                continue;
            }""",
        """            if (definition.Name.Length == 0)
            {
                continue;
            }""",
        "PtcModeContributesExactlyRunCodePlusTheSdkSection",
        "SDK 声明里不排除 run_code ⇒ 程序看见一条它调不通的声明",
    ),
    (
        "M7",
        RUNTIME,
        "        if (!SdkRenderers.ContainsKey(runtime.Language))",
        "        if (runtime.Language.Length == 0)",
        "RejectsEveryAssemblyWhenTheLanguageHasNoRegisteredRenderer",
        "不查渲染器表 ⇒ 报 ruby 的运行时一路走到 flavor 守卫（错误文案换了主人）",
    ),
    (
        "M8",
        RUNTIME,
        "        Interpolate = false,",
        "        Interpolate = null,",
        "PreservesLiteralBracesInTheSdkText",
        "SDK 段参与插值 ⇒ `{{model}}` 被替换掉",
    ),
    (
        "M9",
        RUNTIME,
        "        Text = PromptText.Dynamic(\n            context => ModeFor(context.Scope) == ToolPresentationMode.Ptc ? PtcOnlyInstruction : string.Empty),",
        "        Text = PromptText.Dynamic(_ => string.Empty),",
        "PtcModeStatesTheRunCodeOnlyRuleBeforeThePerToolGuidance",
        "折叠段永不发正文 ⇒ ptc 下模型读不到「只能直呼 run_code」这条规则",
    ),
    (
        "M10",
        RUNTIME,
        "        var schema = definition.EmitSchema?.Invoke() ?? definition.Schema;",
        "        var schema = definition.Schema;",
        "EmitsATypescriptFlavoredSchemaUnderATypescriptRuntime",
        "投影不重算 ⇒ flavor 冻结在注册那一刻（python 运行时也拿到 TS 那一份）",
    ),
    # ── 定义面：描述的四段拼接 ───────────────────────────────────────────────
    (
        "M11",
        DEFINITION,
        '            + (string.IsNullOrEmpty(instructions) ? string.Empty : $" {instructions}")',
        "            + string.Empty",
        "AdvertisesConfiguredTimeoutValuesAndOneExecutionScopeOnlyWhenSupported",
        "描述不拼运行时自己的程序说明 ⇒ 模型不知道执行环境的限制",
    ),
    (
        "M12",
        DEFINITION,
        ': " Each program starts in the Session\'s current directory. Running programs keep their initial directory.")',
        ": string.Empty)",
        "AdvertisesConfiguredTimeoutValuesAndOneExecutionScopeOnlyWhenSupported",
        "描述不拼 cwd 那句 ⇒ 「有运行时」与「没运行时」在文本上不可分（2320 的两条 Assert.Contains 同时红；这一轮整份无汇总行，按纪律不计覆盖）",
    ),
    # ── 定义面：控制参数按能力裁剪 ────────────────────────────────────────────
    (
        "M13",
        DEFINITION,
        "capped at {JsNumbers.Format(timeout.MaxMs)}",
        "capped at {JsNumbers.Format(timeout.DefaultMs)}",
        "AdvertisesConfiguredTimeoutValuesAndOneExecutionScopeOnlyWhenSupported",
        "上限写成默认值 ⇒ 模型照着写一个超出上限的预算",
    ),
    (
        "M14",
        DEFINITION,
        "        if (runtime.Timeout is { } timeout)",
        "        if (runtime.Timeout is { } timeout && timeout.MaxMs < 0)",
        "AdvertisesConfiguredTimeoutValuesAndOneExecutionScopeOnlyWhenSupported",
        "能力判断成了不可达 ⇒ 有预算的运行时也看不到 timeoutMs",
    ),
    # ── 定义面：flavor 解析的三支 ────────────────────────────────────────────
    (
        "M15",
        DEFINITION,
        "        if (!ContainsFlavor(runtime.Language))",
        '        if (!ContainsFlavor("typescript"))',
        "ResolvesTheFlavorLazilyAndFailsLoudOnAnUnknownLanguage",
        "守卫恒真 ⇒ ruby 走到索引器，抛的是 KeyNotFound 而不是那句指名道姓的失败",
    ),
    (
        "M16",
        DEFINITION,
        """        if (runtime is null)
        {
            return TypeScriptFlavor;
        }""",
        """        if (runtime is null)
        {
            return PythonFlavor;
        }""",
        "DegradesTheFlavorToTypescriptWhenNoRuntimeIsMounted",
        "降级目标换成 Python ⇒ 没挂运行时的时候 schema 与渲染器对不上",
    ),
    (
        "M17",
        DEFINITION,
        "            && string.Equals(runtime.ProgramFormat, PtcRuntime.FunctionBodyProgramFormat, StringComparison.Ordinal)",
        "            && !string.Equals(runtime.ProgramFormat, PtcRuntime.FunctionBodyProgramFormat, StringComparison.Ordinal)",
        "EmitsATypescriptFlavoredSchemaUnderATypescriptRuntime",
        "函数体与 REPL 判反 ⇒ 两种形态各拿对方那一份 flavor",
    ),
]


def apply(source: str, old: str, new: str) -> str:
    count = source.count(old)
    if count != 1:
        raise SystemExit(f"原文出现 {count} 次（要求恰好 1 次）：{old[:70]!r}")
    return source.replace(old, new, 1)


def check() -> int:
    problems = 0
    for mid, path, old, _new, _expected, _why in MUTATIONS:
        text = (ROOT / path).read_text(encoding="utf-8")
        count = text.count(old)
        if count != 1:
            problems += 1
            print(f"[!] {mid} {path}: 原文出现 {count} 次")
    print(f"--check: {len(MUTATIONS)} 条，problems={problems}")
    return 1 if problems else 0


def build() -> bool:
    proc = subprocess.run(
        ["dotnet", "build", TESTS, "-v", "q", "--nologo"],
        cwd=ROOT,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    return proc.returncode == 0


def run_class() -> tuple[int, int, list[str]]:
    proc = subprocess.run(
        [EXE, "-class", CLASS],
        cwd=ROOT,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=300,
    )
    out = proc.stdout + proc.stderr
    total = failed = 0
    names: list[str] = []
    for line in out.splitlines():
        line = line.strip()
        if "[FAIL]" in line:
            names.append(line.split("[FAIL]")[0].strip())

    # ⚠️ 汇总行用正则整行取，**不能**按逗号切字段再找 `startswith("Total:")`：第一段是
    # `Dsh.Tools.Tests  Total: 271`，它以工程名开头 ⇒ `total` 永远是 0、`failed` 反而正常。
    # §211 第七节记的那次「整份无汇总行」就是这个解析器 bug（§212 查明），不是测试进程的异常。
    summary = re.search(
        r"Total:\s*(?P<total>\d+),\s*Errors:\s*(?P<errors>\d+),\s*Failed:\s*(?P<failed>\d+),",
        out)
    if summary:
        total = int(summary.group("total"))
        failed = int(summary.group("failed"))
    if total == 0:
        names.append("<NO SUMMARY>")
    return total, failed, names


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--check", action="store_true")
    parser.add_argument("only", nargs="*")
    args = parser.parse_args()
    if args.check:
        return check()

    selected = [m for m in MUTATIONS if not args.only or m[0] in args.only]
    red = green = broken = hung = 0
    apply_leftover: list[str] = []
    for mid, path, old, new, expected, why in selected:
        target = ROOT / path
        pristine = target.read_text(encoding="utf-8")
        backup = pathlib.Path(tempfile.mkstemp(suffix=".cs")[1])
        shutil.copyfile(target, backup)
        try:
            target.write_text(apply(pristine, old, new), encoding="utf-8", newline="\n")
            if not build():
                broken += 1
                print(f"{mid}: BUILD-FAILED  ({why})")
                continue
            try:
                total, failed, names = run_class()
            except subprocess.TimeoutExpired:
                hung += 1
                print(f"{mid}: TIMEOUT  ({why})")
                continue
            hit = any(expected in name for name in names)
            if failed > 0 and hit:
                red += 1
                print(f"{mid}: RED {failed}/{total}  打中 {expected}")
            elif failed == 0:
                green += 1
                print(f"{mid}: GREEN 一条都没红  ({why})")
            else:
                green += 1
                print(f"{mid}: RED 但不是预期那条 {names}  预期 {expected}")
        finally:
            shutil.copyfile(backup, target)
            try:
                backup.unlink()
            except PermissionError:
                apply_leftover.append(str(backup))

    print()
    print(f"变异 {len(selected)} 条：红 {red} / 绿（未覆盖）{green} / 编译失败 {broken} / 挂住 {hung}")
    return 0 if green == 0 and broken == 0 and hung == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
