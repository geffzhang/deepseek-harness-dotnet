r"""§229（B3.9i 首批：per-agent presentation）的变异：9 条。

用法：python porting/scripts/mut_per_agent.py [--check] [--restore] [--only M1]

上游那 9 条判的是**按作用域换呈现**这一个开关的九个后果，所以变异就打在开关的九个落点上：

  M1  非 native 不再注册 SDK／折叠两段分区（只写 layer.mode）      ⇒ 提示词里没有 SDK
  M2  撤销时只还原 mode、不拆两段分区                              ⇒ 卸载之后分区还在
  M3  折叠判定改读**部署默认**而不是本作用域的模式                   ⇒ 宣布 [run_code] 却放行直呼
  M4  `view()` 无条件追加传输                                     ⇒ native 代理的派发表里也有 run_code
  M5  第二次声明改成"覆盖"而不是"冲突"                             ⇒ 两个答案里悄悄留了后一个
  M6  删掉"必须有作用域"的前置                                     ⇒ 全局声明被接受
  M7  删掉保留名守卫                                              ⇒ 占位者可以被顶掉
  M8  SDK 段对 native 也渲染                                       ⇒ 退出者的提示词里仍有 SDK
  M9  `ModeFor` 忽略作用域链（只看部署默认）                        ⇒ 父链接承整体失效

⚠️ 跑的是 `-method`：每条变异跑目标 ＋ 对照两个方法（对照必须绿）。
"""

import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

FILES = {"tools": REPO / "src" / "Dsh.Tools" / "ToolRuntime.cs"}
PROJECT = REPO / "test" / "Dsh.Tools.Tests" / "Dsh.Tools.Tests.csproj"
EXE = REPO / "test" / "Dsh.Tools.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe"

NAMES = {
    "one": "Dsh.Tools.Tests.PerAgentPresentationTests.GivesOneAgentPtcModeWhileTheDeploymentStaysNative",
    "inherit": "Dsh.Tools.Tests.PerAgentPresentationTests.InheritsAStandingPresetScopesModeDownTheChainAndLeavesSiblingsAlone",
    "dispatch": "Dsh.Tools.Tests.PerAgentPresentationTests.KeepsRunCodeOutOfANativeAgentsDispatchTable",
    "optout": "Dsh.Tools.Tests.PerAgentPresentationTests.LetsAnAgentOptOutOfAPtcModeDeployment",
    "restore": "Dsh.Tools.Tests.PerAgentPresentationTests.RestoresTheDeploymentDefaultWhenTheAgentUnloads",
    "second": "Dsh.Tools.Tests.PerAgentPresentationTests.RefusesASecondDeclarationForTheSameAgent",
    "unscoped": "Dsh.Tools.Tests.PerAgentPresentationTests.RefusesAnUnscopedDeclaration",
    "reserved": "Dsh.Tools.Tests.PerAgentPresentationTests.ReservesRunCodeEvenWhereNoAgentPresentsIt",
    "noruntime": "Dsh.Tools.Tests.PerAgentPresentationTests.ReportsTheMissingRuntimeAgainstTheAgentsOwnMode",
}

PRISTINE_DIR = REPO / "porting" / "scripts" / ".mut_per_agent_pristine"

ONLY = {arg for arg in sys.argv[1:] if arg.startswith("M") and arg[1:].isdigit()}
TIMEOUT = 240

SECTIONS = r"""        var collapse = _prompts.Section(CollapseSection(), caller);
        var sdk = _prompts.Section(SdkSection(), caller);

        return () =>
        {
            // 与注册顺序相反地拆（上游 `ctx.effect` 的清理也是后进先出）。
            sdk.Dispose();
            collapse.Dispose();
            restoreMode();
        };"""

DISPOSE = r"""            sdk.Dispose();
            collapse.Dispose();
            restoreMode();"""

COLLAPSE = r"""    private bool Collapses(string name, object? scope, bool nested) =>
        !nested
        && ModeFor(scope) == ToolPresentationMode.Ptc"""

VIEW = r"""            ModeFor(scope) == ToolPresentationMode.Native ? null : RequirePtcTransport());"""

CONFLICT = r"""            layer =>
            {
                if (layer.Mode is { } declared)
                {
                    throw new InvalidOperationException(
                        $"tools.presentAs(\"{Render(mode)}\") conflicts with \"{Render(declared)}\" already declared "
                        + "for this scope; one composition selects one presentation");
                }

                layer.Mode = mode;
                return () => layer.Mode = null;
            },"""

SCOPED = r"""        var scope = ScopeGraph.Of(caller);
        if (scope is null)
        {
            throw new InvalidOperationException(
                "tools.presentAs() requires a scoped context (agent.ctx): "
                + "a context-global presentation is the `mode` config field on the tools row");
        }"""

RESERVED = r"""        if (string.Equals(name, RunCodeName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"tool name \"{RunCodeName}\" is reserved for the PTC mode presentation transport and cannot be registered or shadowed");
        }"""

SDK_NATIVE = r"""            var mode = ModeFor(context.Scope);
            if (mode == ToolPresentationMode.Native)
            {
                return string.Empty;
            }

            var runtime = RequirePtcRuntime(mode);"""

MODEFOR = r"""    public ToolPresentationMode ModeFor(object? scope = null)
    {
        var chain = _layers.ChainLayers(scope);
        for (var index = chain.Count - 1; index >= 0; index -= 1)
        {
            if (chain[index].Mode is { } mode)
            {
                return mode;
            }
        }

        return _defaultMode;
    }"""

MUTATIONS = [
    (
        "M1",
        "非 native 不再注册两段分区（只写 layer.mode）",
        [("tools", SECTIONS, "        return restoreMode;")],
        NAMES["one"],
        NAMES["dispatch"],
    ),
    (
        "M2",
        "撤销时只还原 mode、不拆两段分区",
        [("tools", DISPOSE, "            restoreMode();")],
        NAMES["restore"],
        NAMES["optout"],
    ),
    (
        "M3",
        "折叠判定改读部署默认而不是本作用域的模式",
        [("tools", COLLAPSE, COLLAPSE.replace("ModeFor(scope)", "_defaultMode"))],
        NAMES["one"],
        NAMES["optout"],
    ),
    (
        "M4",
        "view() 无条件追加传输（不看作用域模式）",
        [("tools", VIEW, "            RequirePtcTransport());")],
        NAMES["dispatch"],
        NAMES["unscoped"],
    ),
    (
        "M5",
        "第二次声明改成覆盖而不是冲突",
        [("tools", CONFLICT, r"""            layer =>
            {
                var had = layer.Mode;
                layer.Mode = mode;
                return () => layer.Mode = had;
            },""")],
        NAMES["second"],
        NAMES["restore"],
    ),
    (
        "M6",
        "删掉“必须有作用域”的前置",
        [("tools", SCOPED, "        _ = ScopeGraph.Of(caller);")],
        NAMES["unscoped"],
        NAMES["one"],
    ),
    (
        "M7",
        "删掉保留名守卫",
        [("tools", RESERVED, "")],
        NAMES["reserved"],
        NAMES["one"],
    ),
    (
        "M8",
        "SDK 段对 native 也渲染",
        [("tools", SDK_NATIVE, r"""            var mode = ModeFor(context.Scope);
            var runtime = RequirePtcRuntime(mode);""")],
        NAMES["optout"],
        NAMES["one"],
    ),
    (
        "M9",
        "ModeFor 忽略作用域链（只看部署默认）",
        [("tools", MODEFOR, r"""    public ToolPresentationMode ModeFor(object? scope = null)
    {
        _ = scope;
        return _defaultMode;
    }""")],
        NAMES["inherit"],
        NAMES["second"],
    ),
]


def log(message):
    print(message, flush=True)


def build():
    started = time.time()
    result = subprocess.run(
        ["dotnet", "build", str(PROJECT), "-v", "q", "--nologo"],
        cwd=str(REPO), capture_output=True, text=True)
    ok = result.returncode == 0
    log(f"    构建{'通过' if ok else '失败'}（{time.time() - started:.1f} 秒）")
    if not ok:
        log(result.stdout[-3000:])
    return ok


def run_method(method):
    out_path = Path(tempfile.gettempdir()) / f"mut229_{method.split('.')[-1][:28]}.log"
    with out_path.open("wb") as sink:
        process = subprocess.Popen(
            [str(EXE), "-method", method, "-noColor"],
            cwd=str(REPO), stdout=sink, stderr=subprocess.STDOUT)
        try:
            process.wait(timeout=TIMEOUT)
        except subprocess.TimeoutExpired:
            subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)],
                           capture_output=True, check=False)
            try:
                process.wait(timeout=20)
            except subprocess.TimeoutExpired:
                pass
            return 0, 0, [f"<TIMEOUT {method.split('.')[-1][:24]}>"], True

    out = out_path.read_text(encoding="utf-8", errors="replace")
    total = failed = 0
    for line in out.splitlines():
        if "Total: " in line and "Failed: " in line:
            parts = line.split(",")
            total = int(parts[0].split("Total:")[1].strip())
            failed = int(parts[2].split("Failed:")[1].strip())
    return total, failed, [line.strip() for line in out.splitlines() if "[FAIL]" in line], False


def shape(method):
    total, failed, reds, hung = run_method(method)
    if hung:
        return "TIMEOUT", reds
    if total == 0:
        return "NO-TESTS", reds
    return ("RED" if failed else "GREEN"), reds


def main():
    originals = {key: path.read_text(encoding="utf-8") for key, path in FILES.items()}

    if "--check" in sys.argv:
        bad = 0
        for number, _, sites, _, _ in MUTATIONS:
            for key, old, _ in sites:
                hits = originals[key].count(old)
                log(f"  {number}（{key}）[{old.strip().splitlines()[0][:48]}]: 命中 {hits} 次")
                bad += 0 if hits == 1 else 1
        return 0 if bad == 0 else 3

    if "--restore" in sys.argv:
        if not PRISTINE_DIR.exists():
            log("没有 pristine 副本，无法还原")
            return 7
        for key, path in FILES.items():
            path.write_text((PRISTINE_DIR / f"{key}.cs").read_text(encoding="utf-8"),
                            encoding="utf-8")
            log(f"已从 pristine 副本还原 {path.relative_to(REPO)}")
        return 0

    offenders = [number for number, _, sites, _, _ in MUTATIONS
                 for key, old, _ in sites if originals[key].count(old) != 1]
    if offenders:
        log(f"源码不是原始状态（{offenders}）：先跑 `--restore`，别在这一份上算变异")
        return 6

    PRISTINE_DIR.mkdir(exist_ok=True)
    for key, path in FILES.items():
        (PRISTINE_DIR / f"{key}.cs").write_text(originals[key], encoding="utf-8")

    log("\n===== 起始基线（目标与对照都该是 GREEN）=====")
    for method in sorted(set(NAMES.values())):
        verdict, _ = shape(method)
        log(f"    {method.split('.')[-1][:60]}: {verdict}")
        if verdict != "GREEN":
            log("‼️ 基线不是全绿，先修判据再谈变异")
            return 8

    verdicts = []
    log(f"\n===== 第 {time.strftime('%H:%M:%S')} 轮 =====")
    try:
        for number, what, sites, target, control in MUTATIONS:
            if ONLY and number not in ONLY:
                continue
            if any(originals[key].count(old) != 1 for key, old, _ in sites):
                verdicts.append((number, "BAD-PATTERN", target))
                continue

            mutated = dict(originals)
            for key, old, new in sites:
                mutated[key] = mutated[key].replace(old, new)
            for key in {key for key, _, _ in sites}:
                FILES[key].write_text(mutated[key], encoding="utf-8")

            log(f"{number}: {what}")
            if not build():
                verdicts.append((number, "BUILD-FAIL", target))
                for key in {key for key, _, _ in sites}:
                    FILES[key].write_text(originals[key], encoding="utf-8")
                continue

            target_verdict, reds = shape(target)
            control_verdict, _ = shape(control)

            if target_verdict != "RED":
                verdict = f"NOT-RED({target_verdict})"
            elif control_verdict != "GREEN":
                verdict = f"RED-BUT-COLLATERAL({control.split('.')[-1][:24]}={control_verdict})"
            else:
                verdict = f"RED（对照 {control_verdict}）"

            log(f"    目标 {target.split('.')[-1][:52]} ⇒ {target_verdict}；"
                f"对照 {control.split('.')[-1][:52]} ⇒ {control_verdict}")
            if reds:
                log("      · " + " / ".join(line.split("  ")[0].strip() for line in reds))
            verdicts.append((number, verdict, target))
            for key in {key for key, _, _ in sites}:
                FILES[key].write_text(originals[key], encoding="utf-8")
    finally:
        for key, path in FILES.items():
            path.write_text(originals[key], encoding="utf-8")
        if not build():
            log("‼️ 还原后的重建失败")
            return 5

    log("\n===== 变异表 =====")
    for number, verdict, _ in verdicts:
        log(f"{number}: {verdict}")
    good = sum(1 for _, verdict, _ in verdicts if verdict.startswith("RED"))
    log(f"\n红 {good} / 共 {len(verdicts)}")
    return 0 if good == len(verdicts) else 4


if __name__ == "__main__":
    sys.exit(main())
