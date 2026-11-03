r"""§230（B3.9i 余下的 7 次执行）的变异：7 条。

用法：python porting/scripts/mut_ptc_i_tail.py [--check] [--restore] [--only M1]

这一片有三组判据，变异就打在每组的落点上：

  M1  成功渲染丢掉"部分强制"那句                            ⇒ 模型以为写入被完整执行
  M2  输出 schema 的 `sandbox.mode` 退回**升级表**（两个值）  ⇒ 成功结论被自己的输出校验拒掉
  M3  `SandboxText` 无条件带 `enforcement: full`             ⇒ "完全放开"的沙箱上说反话
  M4  `RetainEnvironment` 不登记（拿到接缝就返回）           ⇒ 环境永远没人回收
  M5  删掉去重（每次运行都登记一遍）                          ⇒ 同一个代理被回收两次
  M6  `Assemble` 忽略瀑布结论（监听器照跑、返回值丢掉）       ⇒ 专家装配说了不算
  M7  桥里删掉登记调用（`runtime.run` 之前那两行）            ⇒ 第一次留下的环境没人管

⚠️ 跑的是 `-method`：每条变异跑目标 ＋ 对照两个方法（对照必须绿）。
⚠️ 对照一律挑**不经过被改那条路**的方法：M1／M2 的对照走失败渲染（`FailureText`），
   M3 的对照走成功渲染（`Render`），状态归属那三条的对照只判"求值说明与语言无关"。
"""

import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

FILES = {
    "defs": REPO / "src" / "Dsh.Tools" / "RunCodeDefinition.cs",
    "bridge": REPO / "src" / "Dsh.Tools" / "PtcRunBridge.cs",
    "tools": REPO / "src" / "Dsh.Tools" / "ToolRuntime.cs",
    "prompt": REPO / "src" / "Dsh.SystemPrompt" / "SystemPrompt.cs",
}
PROJECT = REPO / "test" / "Dsh.Tools.Tests" / "Dsh.Tools.Tests.csproj"
EXE = REPO / "test" / "Dsh.Tools.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe"

NAMES = {
    "success": "Dsh.Tools.Tests.RunCodeSandboxOutcomeTests.PreservesPartialEnforcementAndObservedDenialInSuccessfulOutput",
    "failed": "Dsh.Tools.Tests.RunCodeSandboxOutcomeTests.IncludesTheAvailableSandboxFactsWithAFailedProgram",
    "owner": "Dsh.Tools.Tests.PtcStateOwnershipTests.UsesOneAgentOwnerAndReleasesProviderStateOnDisposal",
    "lang": "Dsh.Tools.Tests.PtcStateOwnershipTests.KeepsProviderEvaluationInstructionsIndependentOfLanguageAndProgramFormat",
    "assemble": "Dsh.Tools.Tests.PtcAssemblyAuthorityTests.TreatsExpertAssemblyOutputAsAuthoritativeInModePtc",
}

PRISTINE_DIR = REPO / "porting" / "scripts" / ".mut_ptc_i_tail_pristine"

ONLY = {arg for arg in sys.argv[1:] if arg.startswith("M") and arg[1:].isdigit()}
TIMEOUT = 240

# ── 结论渲染 ────────────────────────────────────────────────────────────────

PARTIAL_LINE = r"""            parts.Add("File sandbox enforcement is partial on this host.");
"""

MODE_ENUM = r"""                            ["enum"] = SandboxModeWireValues,
"""

ENFORCEMENT = r"""        var enforcement = sandbox.Enforcement is { } level ? $"; enforcement: {LevelText(level)}" : string.Empty;
"""

# ── 状态归属 ────────────────────────────────────────────────────────────────

RETAINED = r"""            seam.Retain(agent, () => runtime.ReleaseAsync(agent));
"""

DEDUPE = r"""            if (retained.Contains(runtime))
            {
                return;
            }

"""

BRIDGE_CALL = r"""            if (_outer.Execution.Agent is { } agent)
            {
                _registry.RetainEnvironment(agent, _runtime);
            }

"""

# ── 顶层装配 ────────────────────────────────────────────────────────────────

WATERFALL = r"""        if (Dispatch(context).Waterfall(AssembleEvent, [assembly, context], () => assembly) is not PromptAssembly transformed)
"""

MUTATIONS = [
    (
        "M1",
        "成功渲染丢掉“部分强制”那句",
        [("defs", PARTIAL_LINE, "")],
        NAMES["success"],
        NAMES["failed"],
    ),
    (
        "M2",
        "输出 schema 的 sandbox.mode 退回升级表（两个值）",
        [("defs", MODE_ENUM, r"""                            ["enum"] = EscalationTargets,
""")],
        NAMES["success"],
        NAMES["failed"],
    ),
    (
        "M3",
        "SandboxText 无条件带 enforcement: full",
        [("bridge", ENFORCEMENT, r"""        var enforcement = "; enforcement: full";
""")],
        NAMES["failed"],
        NAMES["success"],
    ),
    (
        "M4",
        "RetainEnvironment 拿到接缝也不登记",
        [("tools", RETAINED, r"""            _ = seam;
""")],
        NAMES["owner"],
        NAMES["lang"],
    ),
    (
        "M5",
        "删掉“同一主体同一提供者只登记一次”的去重",
        [("tools", DEDUPE, "")],
        NAMES["owner"],
        NAMES["lang"],
    ),
    (
        "M6",
        "Assemble 忽略瀑布结论（监听器照跑、返回值丢掉）",
        [("prompt", WATERFALL, r"""        var transformed = assembly;
        if (Dispatch(context).Waterfall(AssembleEvent, [assembly, context], () => assembly) is not PromptAssembly)
""")],
        NAMES["assemble"],
        NAMES["success"],
    ),
    (
        "M7",
        "桥里删掉 runtime.run 之前的登记调用",
        [("bridge", BRIDGE_CALL, "")],
        NAMES["owner"],
        NAMES["lang"],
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
    out_path = Path(tempfile.gettempdir()) / f"mut230_{method.split('.')[-1][:28]}.log"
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
                head = old.strip().splitlines()[0][:48] if old.strip() else "<整块>"
                log(f"  {number}（{key}）[{head}]: 命中 {hits} 次")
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
