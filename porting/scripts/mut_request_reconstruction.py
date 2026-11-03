r"""§236（请求构建那半边：`prepareRequest` ＋ `buildRequest`）的变异。

用法：python porting/scripts/mut_request_reconstruction.py [--check] [--restore] [--only M7]

上游 `agent.ts` 的 `step()` 有两半。这一片判的是**前半边**：一次请求是怎么从
"会话日志 ＋ 调用方选项 ＋ 适配器"里算出来的（配置解析、适配器绑定、头四种理由、
上下文去重、工具增删通知、请求派生）。后半边（消费流、工具派发、重试）留给 §237，
于是这里的判据全都不需要 chunk 的形状——假 runner 站在缝的另一边。

变异打在这几个落点上：

  M1  续跑的头记成 initial                    ⇒ 重启被当成新会话
  M2  头变了的那一支丢掉"起新序列"声明        ⇒ 表面不换代
  M3  头没变但起新序列的那一支不记头          ⇒ 序列边界消失
  M4  头的"变了没变"判反                       ⇒ 每趟都记一条变更
  M5  用**提议**而不是**已物化**的配置建请求   ⇒ 适配器的默认值到不了请求里
  M6  不容忍 NO_ADAPTER                       ⇒ 中间件服务的那条路由被整步判死
  M7  不报"没有 provider/model"               ⇒ 一条空路由被静静地发出去
  M8  上下文去重不看模型                       ⇒ 换模型不重记容量
  M9  上下文不去重                             ⇒ 每趟都记一条
  M10 提议不剥适配器物化的 maxTokens           ⇒ 切了路由还带着上一代的上限
  M11 每个请求都被当成"新序列的开始"           ⇒ 提示词缓存永远接不上（每步都换代）
  M12 移除也挂头序号                           ⇒ 移除指向"新头里没有的那一条"
  M13 开发者消息记成空内容                     ⇒ 工具增删在日志里存在但读不出来
  M14 "同一代模型才继承强度"判反               ⇒ 换模型不换参数（或反过来）

⚠️ M5 与 M10 打的是两条**不同**的判据，虽然症状像：M5 是"适配器物化的值没进请求"，
   M10 是"上一代物化的值没被摘掉"。前者在 `PrepareRequestAsync`，后者在 `RequestProposal`。

⚠️ M8 的对照必须是 `RecordsCapacityOnce…`：`ClearsAPreviousCapacity…` 那条也会红
   （同一个因：路由变了没被察觉），记成 collateral 而不是"对照被牵连"。

⚠️ M11 的第一版打的是 `ToolsChanged`（"没有已记的头时算不算工具变了"）——**打不红**，
   而且不是判据不够，是**那个函数根本不喂头**：它只喂提示词折叠的 `StartsSeries`。
   「头上那个 startsSeries」的唯一来源是 `enter.StartsRequestSeries`，所以落点在那儿。
   这条也解释了为什么 `TheToolsChangedCheckIgnoresTheFirstRequest` 那条判据是多余的：
   它断言的两件事（不记开发者消息、头没变）都由别的落点承担 ⇒ 删掉。

⚠️ 跑的是 `-method`：每条变异跑目标 ＋ 对照两个方法（对照必须绿）。
"""

import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

FILES = {
    "agent": REPO / "src" / "Dsh.AgentLoop" / "ReactLoopAgent.cs",
    "proposal": REPO / "src" / "Dsh.AgentLoop" / "RequestProposal.cs",
}
PROJECT = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"

PREFIX = "Dsh.AgentLoop.Tests.RequestReconstructionTests."
NAMES = {
    "firstheader": PREFIX + "TheFirstRequestLogsOneInitialHeader",
    "laterturn": PREFIX + "ALaterTurnAppendExtendsThePreviousTurn",
    "series": PREFIX + "StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne",
    "serieschange": PREFIX + "RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader",
    "adaptermax": PREFIX + "LogsAnAdapterOwnedMaxTokensDefaultBeforeDispatch",
    "rematerialize": PREFIX + "RematerializesTheAdapterMaxTokensAfterAProviderSwitch",
    "explicitmax": PREFIX + "PreservesAnExplicitAgentMaxTokensAcrossAProviderSwitch",
    "effort": PREFIX + "SupportsPerTurnEffortChangesAndRestoresTheEffectiveValue",
    "resume": PREFIX + "AResumedInstanceLogsAResumeReasonAndInheritsTheSameModelEffort",
    "inherit": PREFIX + "ResumedInstancesInheritTheEffortOnlyForTheSameModel",
    "noprovider": PREFIX + "AnAgentWithoutProviderOrModelFailsWithAClearError",
    "waterfall": PREFIX + "TheRequestWaterfallCanSupplyTheModelForAModellessAgent",
    "noadapter": PREFIX + "AnUnregisteredRouteIsToleratedByThePreparation",
    "capacityonce": PREFIX + "RecordsCapacityOnceAndSkipsItWhileTheRouteIsUnchanged",
    "capacityswitch": PREFIX + "RecordsASecondCapacityWhenTheRouteChanges",
    "capacityabsent": PREFIX + "RecordsAndDeduplicatesARouteWhoseAdapterAdvertisesNoCapacity",
    "identity": PREFIX + "TheRequestCarriesTheDerivedHistoryAndTheSessionIdentity",
    "toolchanges": PREFIX + "LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne",
}

PRISTINE_DIR = REPO / "porting" / "scripts" / ".mut_request_reconstruction_pristine"

ONLY = {arg for arg in sys.argv[1:] if arg.startswith("M") and arg[1:].isdigit()}
TIMEOUT = 240

# —— 锚点（每一条都要带**唯一的缩进上下文**，别让子串命中）——

# M1：续跑的头记成 initial。
RESUME_REASON = r"""                baseline is null ? RequestHeaderReason.Initial : RequestHeaderReason.Resume,
"""

# M2：头变了的那一支丢掉序列声明。
CHANGE_SERIES = r"""                RequestHeaderReason.Change,
                startsSeries)).Seq;
"""

# M3：头没变但起新序列的那一支不记头。
SERIES_ARM = r"""        else if (startsSeries)
        {
            Session.Append(new RequestHeaderEvent(
                header,
                RequestHeaderReason.Series));
        }
"""

# M4：头的"变了没变"判反。
HEADER_DIFF = r"""        else if (baseline is null || !SessionRequestHeader.HeaderEquals(baseline, header))
"""

# M5：用提议而不是已物化的配置建请求。
PREPARED_CONFIG = r"""            Config = preparedCall?.Config ?? proposed,
"""

# M6：不容忍 NO_ADAPTER。
NO_ADAPTER_CATCH = r"""        catch (LlmError error) when (error.Code == ILlmCallSource.NoAdapterCode)
"""

# M7：不报"没有 provider/model"。
NO_ROUTE_GUARD = r"""        if (string.IsNullOrEmpty(proposed.Provider) || string.IsNullOrEmpty(proposed.Model))
        {
            throw new InvalidOperationException(
                $"agent \"{Id.Value}\" has no provider/model: set AgentOptions.provider and AgentOptions.model or supply both via the agent/request waterfall");
        }

"""

# M8：上下文去重只留 provider（模型、容量、提示词更新三格都不看）。
CONTEXT_MODEL = r"""            || previousContext.Provider != requestContext.Provider
            || previousContext.Model != requestContext.Model
            || previousContext.ContextWindow != requestContext.ContextWindow
            || previousContext.SystemPromptUpdate != requestContext.SystemPromptUpdate)
"""

# M9：上下文不去重。
CONTEXT_DEDUP = r"""        if (previousContext is null
            || previousContext.Provider != requestContext.Provider
            || previousContext.Model != requestContext.Model
            || previousContext.ContextWindow != requestContext.ContextWindow
            || previousContext.SystemPromptUpdate != requestContext.SystemPromptUpdate)
        {
            Session.Append(new RequestContextEvent(requestContext));
        }
"""

# M10：提议不剥适配器物化的 maxTokens。
PROPOSAL_STRIP = r"""            MaxTokens = defaults?.MaxTokens == true ? null : config.MaxTokens,
"""

# M11：每个请求都被当成"新序列的开始"。
# ⚠️ 上游那个 `toolsChanged` **不是**落点：它只喂 `SystemPromptDecisionInput.StartsSeries`
#    （提示词怎么折叠），不进 `request/header` 的 `startsSeries`。改它在这个片上不可观测
#    （§229 的 `SystemPromptProjection` 判过那一格）。
SERIES_ALWAYS = r"""        var startsRequestSeries = enter.StartsRequestSeries == true;
"""

# M12：移除也挂头序号。
REMOVAL_HEADER = r"""            additions.Count > 0 ? headerSeq : null)
"""

# M13：开发者消息记成空内容。
DEV_CONTENT = r"""            Messages.CreateDeveloperMessage(blocks, new ToolRegistryMessageSource()),
"""

# M14："同一代模型才继承强度"判反。
EFFORT_SAME_MODEL = r"""            && persisted.Model == route.Model
"""

MUTATIONS = [
    (
        "M1",
        "续跑的头记成 initial",
        [("agent", RESUME_REASON,
          r"""                baseline is null ? RequestHeaderReason.Initial : RequestHeaderReason.Initial,
""")],
        NAMES["resume"],
        NAMES["firstheader"],
    ),
    (
        "M2",
        "头变了的那一支丢掉「起新序列」声明",
        [("agent", CHANGE_SERIES,
          r"""                RequestHeaderReason.Change,
                false)).Seq;
""")],
        NAMES["serieschange"],
        NAMES["firstheader"],
    ),
    (
        "M3",
        "头没变但起新序列的那一支不记头",
        [("agent", SERIES_ARM, "")],
        NAMES["series"],
        NAMES["laterturn"],
    ),
    (
        "M4",
        "头的「变了没变」判反",
        [("agent", HEADER_DIFF,
          r"""        else if (baseline is null || SessionRequestHeader.HeaderEquals(baseline, header))
""")],
        NAMES["laterturn"],
        NAMES["firstheader"],
    ),
    (
        "M5",
        "用提议而不是已物化的配置建请求",
        [("agent", PREPARED_CONFIG, r"""            Config = proposed,
""")],
        NAMES["adaptermax"],
        NAMES["explicitmax"],
    ),
    (
        "M6",
        "不容忍 NO_ADAPTER",
        [("agent", NO_ADAPTER_CATCH,
          r"""        catch (LlmError error) when (error.Code == "never")
""")],
        NAMES["noadapter"],
        NAMES["capacityonce"],
    ),
    (
        "M7",
        "不报「没有 provider/model」",
        [("agent", NO_ROUTE_GUARD, "")],
        NAMES["noprovider"],
        NAMES["firstheader"],
    ),
    (
        "M8",
        "上下文去重只看 provider（换模型/换容量都不重记）",
        [("agent", CONTEXT_MODEL, r"""            || previousContext.Provider != requestContext.Provider)
""")],
        NAMES["capacityswitch"],
        NAMES["capacityonce"],
    ),
    (
        "M9",
        "上下文不去重",
        [("agent", CONTEXT_DEDUP, r"""        Session.Append(new RequestContextEvent(requestContext));
""")],
        NAMES["capacityonce"],
        NAMES["firstheader"],
    ),
    (
        "M10",
        "提议不剥适配器物化的 maxTokens",
        [("proposal", PROPOSAL_STRIP, r"""            MaxTokens = config.MaxTokens,
""")],
        NAMES["rematerialize"],
        NAMES["explicitmax"],
    ),
    (
        "M11",
        "每个请求都被当成「新序列的开始」",
        [("agent", SERIES_ALWAYS, r"""        var startsRequestSeries = true;
""")],
        NAMES["firstheader"],
        NAMES["capacityonce"],
    ),
    (
        "M12",
        "移除也挂头序号",
        [("agent", REMOVAL_HEADER, r"""            headerSeq)
""")],
        NAMES["toolchanges"],
        NAMES["capacityonce"],
    ),
    (
        "M13",
        "开发者消息记成空内容",
        [("agent", DEV_CONTENT,
          r"""            Messages.CreateDeveloperMessage([], new ToolRegistryMessageSource()),
""")],
        NAMES["toolchanges"],
        NAMES["capacityonce"],
    ),
    (
        "M14",
        "「同一代模型才继承强度」判反",
        [("proposal", EFFORT_SAME_MODEL,
          r"""            && persisted.Model != route.Model
""")],
        NAMES["inherit"],
        NAMES["resume"],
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
    out_path = Path(tempfile.gettempdir()) / f"mut236_{method.split('.')[-1][:28]}.log"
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

    # ⚠️ 基线必须先重建：上一轮被中断时 `finally` 只还原**源码**，DLL 还留着变异（§231 踩过）。
    log("\n===== 起始重建 =====")
    if not build():
        log("‼️ 起始重建失败")
        return 5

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
