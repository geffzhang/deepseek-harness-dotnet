r"""§261 的变异测试（上游 `interception.spec.ts` 的 `:625`／`:673`／`:706`）。

模板照 §260 的 `mut_pre_step_payload.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片变异跨两个工程**：`src/Dsh.AgentLoop`（`ToolCallScheduler.cs` 的
`acceptContext` 收集、`ReactLoopAgent.cs` 的 inbox splice 与 `enter.Messages` 落盘）
与 `src/Dsh.Tools`（`ToolRuntime.cs` 的 `PostExecuteAsync` 合并、
`DispatchExecutionAsync` 的 deferred 合并、`PreExecuteAsync` 的 deny 分支）。
判据全在 `test/Dsh.AgentLoop.Tests/ToolInterceptionContextsTests.cs`，脚本只跑这一个工程的
exe ⇒ `extra` 来源被限定在 `Dsh.AgentLoop.Tests` 内（§256 通则）。
**按子目录各存一份 pristine**，还原时逐目录逐文件比对。

判据名字（各对应上游一条 `it`）：
  · T1 ORDER  = AppendsEachCallsContextsOnlyAfterAllToolResults              (`:625`)
  · T2 DEFER  = AppendsMultipleContextsDeferredByOneCompositeTool           (`:673`)
  · T3 DENY   = DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees    (`:706`)

⚠️ **判别性靠零 collateral 窄变异独立证明**：M1 只丢 post-execute 监听器带回来的
`AdditionalContexts`（T2 的 deferred 走 `ContextsOf(result)`，绿得有理）；M2 只丢
`run.DeferredContexts` 的合并（T1 没有 deferred，绿得有理）；M6／M7 只碰 deny 分支
（T1／T2 根本不挂 pre-execute 门）。M4／M5 是共用生产路径的宽变异，
按 §259／§260 通则如实记 collateral，**不冒充判别性证明**。

⚠️ **第一轮 `/tmp/mut261a.log`：8 红 0 绿，三处按实测修正，都是「变异对那条判据
根本没有落差」，不是偶发、不是改 expected 去凑**：
  · M3 `Take(1)` 对 T1 无落差 —— `:625` 两条调用**各有且仅有一条** context，
    所以只有 T2（一个结果里两条 deferred）红在 `Expected 2 / Actual 1`；
  · M8 立即落盘对 T2 无落差 —— 本仓请求是**从会话日志重建**的，
    绕过 inbox 直接落盘的两条仍在历史里，请求的 `nested-a`／`nested-b` 照旧在；
    红的是 T1 的**位置**断言（`firstCtx > lastResult`）；
  · M5 多出 §260 T3 —— 同一处 `Session.Append(new UserMessageEvent(message))`
    的来源，同一个因 ⇒ 补 `COLLATERAL`，不改宽 expected。
另把 T1 判据里「恰好两条」的断言提到取 `injected[0]` 之前：原来 M5 红成
`ArgumentOutOfRangeException`，形状看不出缺的是哪一条；现在红成
`Expected 2 / Actual 0`（判据强度不变，只是断言顺序更清楚）。

⚠️ **第二轮 `/tmp/mut261b.log`：8 红 0 绿，只剩 M6 一条 `C294` 偶发 `extra`**。
三重验证（无变异单跑该判据 12 次／无变异整工程连跑 5 次／单跑 M6 零 extra）之后
按 §252 写 `UNSTABLE["M6"]`，按变异标号列出共用 `new LlmRuntime(ctx)` 夹具的三条，
不删变异、不改宽 expected、不 A/B 归因。
另补第三条工程改进：**RESTORE TEST 也要一次自愈重跑并另存首次输出** ——
还原后同样是 `--no-incremental` 冷构建，第二轮实测首跑偶发
`SuppressesAConfiguredResumeFailureThatLandsAfterTeardown`（配置启动迟到失败时序，
§259 同族），无变异整工程连跑 5 次 368 全绿。

⚠️ **第三轮 `/tmp/mut261c.log`：8 红 0 绿、7 条全 `missed=[] extra=[]`，
只剩 M1 一条同族偶发**（`Assert.Empty()` ＋ `ConfigStartFailedPayload`；
无变异单跑该判据 12 次 **11 绿 1 红** ⇒ 这族本来就偶发、与变异无因果，
无变异整工程 5 次 368 全绿、单跑 M1 零 extra 且 `ALL DISCRIMINATING`）
⇒ 按 §252 写 `UNSTABLE["M1"]`。

⚠️ **第四条工程改进，也是本轮最要紧的一条**：冷构建偶发落点是**随机**的
（三轮分别落在 M6／RESTORE／M1 上），按变异标号逐个补 `UNSTABLE` 接不住下一次
⇒ 引入 `FLAKY` 已知偶发族：变异轮 `extra` **全部**命中这一族时，另存首次
真实输出并自愈重跑一次 exe（与 BASELINE／TIMEOUT／RESTORE 同一条纪律）；
重跑后仍有 extra 如实记进判决，**真红抹不掉**。`UNSTABLE` 保留为按标号的
历史判决记录，两层不互相替代。

⚠️ **M8 是「位置」这一格的牙齿**：上游 `expect(firstCtx).toBeGreaterThan(lastResult)`
在本仓结构上恒成立（contexts 由 inbox splice 缓冲到下一圈才落盘），只判条数/顺序的
判据对「改成边派发边落盘」也全绿 ⇒ M8 把 `acceptContext` 换成**立即 `Session.Append`**，
于是 `ctx-c1` 落在两条 `tool/result` 之间，T1 的位置断言红。
⚠️ **第一轮实测 T2 绿得有理**：本仓请求从会话日志重建，绕过 inbox 直接落盘的两条
仍在历史里 ⇒ 请求的 `nested-a`／`nested-b` 没有落差；M8 只红 T1（详见下面实测段）。

⚠️ **不打 `if (false)`**（`CS0162` 不可达代码，警告即错误）；变异片段不引入新的
`using`，`Take(1)` 走文件里已有的隐式 `System.Linq`，`Messages.CreateUserMessage`
与 `SurfaceOp` 都走已有 using（§260 M5／M6 同款，已验证编译得过）。

**工程纪律**：超时要能杀进程树（输出进临时文件 ＋ `taskkill /F /T`）；强杀会把变异留在盘上
⇒ 起始断言原文各命中 1 次、留 pristine；**别用 `git checkout --`**；变异跑着别碰工作区。
**构建失败只看退出码**（§257 M1 的子串误报教训），并另存原始输出。
**冷构建首跑偶发**：沿用 §258 的一次自愈重跑并另存首次输出，真挂两次仍 abort。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Tools": REPO / "src" / "Dsh.Tools",
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
STEM = "mut-tool-interception-contexts"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-pristine")
LOCK = PRISTINE.parent / (STEM + ".lock")
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-run.txt")

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

SCHEDULER = "ToolCallScheduler.cs"
REACT_LOOP = "ReactLoopAgent.cs"
RUNTIME = "ToolRuntime.cs"
FILES = {
    SCHEDULER: SOURCES["Dsh.AgentLoop"] / SCHEDULER,
    REACT_LOOP: SOURCES["Dsh.AgentLoop"] / REACT_LOOP,
    RUNTIME: SOURCES["Dsh.Tools"] / RUNTIME,
}

# ── 本片三条 ──────────────────────────────────────────────────────────────
T1 = "AppendsEachCallsContextsOnlyAfterAllToolResults"
T2 = "AppendsMultipleContextsDeferredByOneCompositeTool"
T3 = "DenyShortCircuitsDispatchIntoAnIsErrorResultTheModelSees"

# 整个测试工程的规模下限：§260 收口后的 365 条存量（本片 +3 ⇒ 368）。
TOTAL_FLOOR = 365

# 时序依赖的既有落点，按 §252「两轮不一致先找夹具竞态，别改 expected 去凑」：
# 一红一绿时写 UNSTABLE（按变异标号列出不计入判决的落点）＋注明根因，
# **不删变异、不改宽 expected**。
UNSTABLE = {
    # 第二轮 `/tmp/mut261b.log` 的 M6 多出
    # `FailedTurnSettlementTests.WhenIdleResolvesForAWaiterWhoseAwaitedRunFails`：
    # 原始输出是 `service "llm" has no isolation label`
    # （`LlmRuntime..ctor` → `ReflectService.Register`，`C294` 同形的冷构建服务注册竞态），
    # 堆栈里根本没有 `ToolRuntime` ⇒ 与「deny 理由换成固定串」无因果。
    # 三重验证：① 无变异单跑该判据 12 次全绿；② 无变异整工程连跑 5 次 368 全绿；
    # ③ 单跑 M6（`/tmp/mut261_m6_only.log`）零 extra、`ALL DISCRIMINATING`。
    # ⇒ 按 §252 按**变异标号**把共用 `new LlmRuntime(ctx)` 夹具的整族列出；
    # 不删变异、不改宽 expected、不 A/B 归因。
    "M6": {
        "RendersACodedErrorThrownFromAPlugin",
        "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
        "WhenIdleResolvesForAWaiterWhoseAwaitedRunFails",
    },
    # 第三轮 `/tmp/mut261c.log` 的 M1 多出
    # `ConfiguredStartFailureEdgesTests.SuppressesAConfiguredResumeFailureThatLandsAfterTeardown`：
    # 原始输出红在 `Assert.Empty()` ＋ `ConfigStartFailedPayload`（`AbortRaces` →
    # `AgentLoop.ResumeWithCoreAsync` 的配置启动迟到失败时序），与
    # 「post-execute 丢掉监听器的 contexts」无因果；同轮 M1 的真红是
    # `Expected 2 / Actual 0`（T1 的两条注入全没了），形状清楚。
    # 三重验证：① 无变异单跑该判据 12 次 **11 绿 1 红**（这族本来就偶发，
    # 反而独立证明与变异无因果）；② 无变异整工程连跑 5 次 368 全绿；
    # ③ 单跑 M1（`/tmp/mut261_m1_only.log`）零 extra、`ALL DISCRIMINATING`。
    # ⇒ 按 §252 按变异标号列出，不删变异、不改宽 expected、不 A/B 归因。
    "M1": {"SuppressesAConfiguredResumeFailureThatLandsAfterTeardown"},
}

# ⚠️ 已知冷构建偶发族：**落点随机，与变异标号无关** —— §261 三轮实测分别落在
# M6（第二轮）、RESTORE TEST（第二轮）、M1（第三轮）上。按变异标号逐个补
# `UNSTABLE` 接不住下一次。这一组只用于「extra **全部**命中已知偶发族 ⇒
# 另存首次真实输出并自愈重跑一次 exe」（与 BASELINE／TIMEOUT／RESTORE 同一条纪律）；
# **不是把红过滤掉**：重跑后仍有 extra 如实记进 VERDICT TABLE，真红抹不掉。
FLAKY = {
    "SuppressesAConfiguredResumeFailureThatLandsAfterTeardown",
    "RendersACodedErrorThrownFromAPlugin",
    "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
    "WhenIdleResolvesForAWaiterWhoseAwaitedRunFails",
}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：post-execute 的 AcceptContent 分支把监听器带回的 contexts 并进结果。
# ⚠️ 同样的 `MergeContexts(...)` 在 AcceptValue 分支也有一行，但缩进与上下文不同；
# 锚点带 `WithContent(result, content)` 这一行，只命中 AcceptContent。
POST_EXECUTE_MERGE = r"""                    ToolOutcomes.WithContexts(
                        ToolOutcomes.WithContent(result, content),
                        MergeContexts(ToolOutcomes.ContextsOf(result), accept.AdditionalContexts)));"""

# M2：DispatchExecutionAsync 把工具体 deferred 的 contexts 并进本次结果。
DEFERRED_MERGE = r"""            var withContexts = run.DeferredContexts.Count == 0
                ? normalized
                : MarkCanonical(run, ToolOutcomes.WithContexts(normalized, MergeContexts(run.DeferredContexts, ToolOutcomes.ContextsOf(normalized))));"""

# M3：调度器在每条 AppendToolResult 之后把 contexts 交给调用方。
ACCEPT_CONTEXTS = r"""                foreach (var context in ToolOutcomes.ContextsOf(result) ?? [])"""

# M4／M8：驱动器把每条 context 缓冲进 next-step inbox（同一锚点，两种替换）。
INBOX_SPLICE = r"""            context => Inbox.Splice(InboxTarget.NextStep, Inbox.NextStep.Count, 0, [context]))"""

# M5：下一圈 enter.Messages 的 else 分支逐条落盘（§260 M6 同一处）。
APPEND_ENTER_MESSAGE = r"""                    Session.Append(new UserMessageEvent(message)"""

# M6／M7：pre-execute 的 deny 分支（同一锚点，两种替换）。
DENY_BRANCH = r"""                case PreToolDecision.Deny deny:
                    return new ScheduledStep(
                        StepKind.PostResult,
                        run,
                        ToolOutcomes.Materialize(ToolOutcomes.Failure(deny.Reason, deny.Info)));"""

MUTATIONS = [
    (
        # 监听器带回来的 additionalContexts 被丢掉 ⇒ T1 的两条注入全不落盘；
        # T2 的 deferred 在 ContextsOf(result) 里，不受这一处影响 ⇒ 绿得有理。
        "M1 post-execute 丢掉监听器的 contexts",
        [(RUNTIME, POST_EXECUTE_MERGE,
          r"""                    ToolOutcomes.WithContexts(
                        ToolOutcomes.WithContent(result, content),
                        ToolOutcomes.ContextsOf(result)));""")],
        [T1],
    ),
    (
        # 工具体 deferContext 的两条不再并进结果 ⇒ T2 的两条注入全不落盘；
        # T1 的 DeferredContexts 本来就是 0（原代码走 `? normalized`）⇒ 绿得有理。
        "M2 deferred contexts 不再合并",
        [(RUNTIME, DEFERRED_MERGE,
          r"""            var withContexts = normalized;""")],
        [T2],
    ),
    (
        # ⚠️ 第一轮实测 T1 **绿得有理**：`:625` 的两条调用各有且仅有一条 context，
        # `Take(1)` 对它没有任何落差；只有 T2（一个结果里两条 deferred）红在
        # `Expected 2 / Actual 1`。按实测收 expected；T1 的「两条都在」由 M1 证明。
        "M3 调度器每个结果只交第一条 context",
        [(SCHEDULER, ACCEPT_CONTEXTS,
          r"""                foreach (var context in (ToolOutcomes.ContextsOf(result) ?? []).Take(1))""")],
        [T2],
    ),
    (
        # inbox 改成头插 ⇒ 两条 context 的顺序反过来，T1 的 ['ctx-c1','ctx-c2']
        # 与 T2 的 ['nested-a','nested-b'] 都红。
        "M4 inbox splice 改成头插",
        [(REACT_LOOP, INBOX_SPLICE,
          r"""            context => Inbox.Splice(InboxTarget.NextStep, 0, 0, [context]))""")],
        [T1, T2],
    ),
    (
        # 落盘时丢掉来源 ⇒ injected（source != "user"）为空，T1／T2 都红；
        # §260 T3 判同一处来源，是同一个因的既有落点 ⇒ collateral 按实测补。
        "M5 落盘时丢掉消息来源",
        [(REACT_LOOP, APPEND_ENTER_MESSAGE,
          r"""                    Session.Append(new UserMessageEvent(Messages.CreateUserMessage(message.Content))""")],
        [T1, T2],
    ),
    (
        # deny 的理由换成固定串 ⇒ T3 的 `Error: blocked dangerous tool` 逐字断言
        # 与 `includes` 断言都红；T1／T2 不挂 pre-execute 门 ⇒ 绿得有理。
        "M6 deny 理由换成固定串",
        [(RUNTIME, DENY_BRANCH,
          r"""                case PreToolDecision.Deny deny:
                    return new ScheduledStep(
                        StepKind.PostResult,
                        run,
                        ToolOutcomes.Materialize(ToolOutcomes.Failure("denied", deny.Info)));""")],
        [T3],
    ),
    (
        # deny 不再短路 ⇒ 工具体真跑、结果成功 ⇒ T3 的 ran / isError / 文本三格全红；
        # T1／T2 不挂门 ⇒ 绿得有理。
        "M7 deny 不再短路派发",
        [(RUNTIME, DENY_BRANCH,
          r"""                case PreToolDecision.Deny _:
                    break;""")],
        [T3],
    ),
    (
        # ⚠️ 「位置」这一格的牙齿：contexts 改成边派发边落盘 ⇒ ctx-c1 落在两条
        # tool/result 之间，T1 的 `firstCtx > lastResult` 红（`Assert.True() Failure`）。
        # **第一轮实测 T2 绿得有理**：本仓请求从会话日志重建，直接落盘的两条仍在历史里
        # ⇒ 请求里的 nested-a／nested-b 没有落差。按实测收 expected；
        # 「请求读日志不读 inbox」写进本片留下的判据。不挂、不改夹具。
        "M8 contexts 绕过 inbox 立即落盘",
        [(REACT_LOOP, INBOX_SPLICE,
          r"""            context => Session.Append(new UserMessageEvent(context) { SurfaceOp = SurfaceOp.Append }))""")],
        [T1],
    ),
]


# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# §254／…／§260 口径：按实测补进 expected 并逐条注明；
# 不删变异、不改宽 expected 去凑、不把变异收窄成只为判据定做的形状。
COLLATERAL = {
    # 第一轮 `/tmp/mut261a.log`：M5 把 `enter.Messages` 落盘时的来源换成默认 user，
    # §260 T3 判的正是同一处 `Session.Append(new UserMessageEvent(message))` ⇒
    # `Assert.Single(logged, entry => ... != "user")` 变成「一条都不匹配」而红，
    # 与本片 T1／T2 的「注入来源消失」是同一个因。
    "M5": ["AnEnterWithAdditionalMessagesRecordsSeparateSources"],
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))


def run(cmd, timeout=900, cwd=None):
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
            for image in ("Dsh.AgentLoop.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            # ⚠️ TIMEOUT 也要另存**真实输出**（§255 的教训）：只存占位串就查不出
            # 卡在哪一条判据。OUT 是重定向文件，进程被杀前写进去的部分仍然可读。
            partial = OUT.read_text(encoding="utf-8", errors="replace")
            return 124, f"<timeout after {timeout}s>\n{partial}"

    return done.returncode, OUT.read_text(encoding="utf-8", errors="replace")


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    for name, folder in SOURCES.items():
        destination = PRISTINE / name
        destination.mkdir(parents=True)
        for path in folder.glob("*.cs"):
            shutil.copy2(path, destination / path.name)


def restore():
    for name, folder in SOURCES.items():
        for path in folder.glob("*.cs"):
            shutil.copyfile(PRISTINE / name / path.name, path)
            os.utime(path, None)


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
            total, errors, failed, skipped = (int(match.group(i)) for i in (1, 2, 3, 4))
            return f"Total: {total}, Errors: {errors}, Failed: {failed}, Skipped: {skipped}"
        match = re.search(r"失败:\s*(\d+)，通过:\s*(\d+)，已跳过:\s*(\d+)，总计:\s*(\d+)", line)
        if match:
            failed, passed, skipped, total = (int(match.group(i)) for i in (1, 2, 3, 4))
            return f"Total: {total}, Errors: 0, Failed: {failed}, Skipped: {skipped}"
    return None


def check_fragments():
    problems = 0
    for label, patches, _expected in MUTATIONS:
        for filename, old, _new in patches:
            path = FILES.get(filename)
            if path is None:
                print(f"{label}: UNKNOWN FILE {filename}", flush=True)
                problems += 1
                continue
            count = path.read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x: {old.strip()[:70]!r}", flush=True)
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
    for image in ("Dsh.AgentLoop.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    print(f"pristine snapshot: {sum(len(list((PRISTINE / n).iterdir())) for n in SOURCES)} files", flush=True)

    # ⚠️ 基线前**无条件重建**：判据是 mtime，源码比 DLL 新就是脏。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
    base = summary(out)

    # ⚠️ `--no-incremental` 冷构建后的**首跑**偶发（C294 同形），给基线一次自愈重跑。
    def failed_count(text):
        match = re.search(r"Failed:\s*(\d+)", text or "")
        return int(match.group(1)) if match else None

    if code != 0 or base is None or failed_count(base) != 0:
        (OUT.parent / (STEM + "-baseline-first.txt")).write_text(
            out, encoding="utf-8", errors="replace")
        print("BASELINE RETRY -- 冷构建首跑偶发，重跑一次 exe（首次输出已另存）", flush=True)
        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        base = summary(out)

    print(f"BASELINE TEST: {base or '<no summary line>'}", flush=True)
    if code != 0 or base is None or failed_count(base) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4
    total = int(re.search(r"Total:\s*(\d+)", base).group(1))
    if total < TOTAL_FLOOR:
        print(f"BASELINE TOO SMALL: Total={total} < floor {TOTAL_FLOOR} -- 报数口径可疑，先查 exe", flush=True)
        return 7

    verdicts = []
    for label, patches, expected in MUTATIONS:
        if ONLY and label.split()[0] not in ONLY:
            continue
        restore()

        bad = None
        for filename, old, new in patches:
            target = FILES[filename]
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8", newline="")
            os.utime(target, None)

        if bad is not None:
            print(f"{label}: INVALID -- {bad}", flush=True)
            verdicts.append((label, "INVALID", [], expected))
            continue

        # ⚠️ 构建失败只看退出码（§257 M1：`" error " in out` 会子串误报）。
        code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
        if code != 0:
            errors = [line.strip() for line in out.splitlines() if "error" in line.lower()]
            (OUT.parent / (STEM + "-" + label.split()[0] + "-build.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", [], expected))
            continue

        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        if code == 124:
            # ⚠️ `--no-incremental` 冷构建后第一次 exe 跑偶发挂住（C294 同形，
            # §258 基线自愈重跑的同一形态）：另存首次真实输出，重跑一次；
            # 真挂两次仍记 TIMEOUT，不把偶发当绿灯、也不 A/B 归因。
            tag = label.split()[0]
            (OUT.parent / (STEM + "-" + tag + "-timeout-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT RETRY -- 冷构建首跑偶发，重跑一次 exe（首次输出已另存）", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)

        if code == 124:
            (OUT.parent / (STEM + "-" + label.split()[0] + "-timeout.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT -- 重跑仍挂住（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        # ⚠️ 只记判据名会丢掉"红在哪一格"：每条变异的原始输出另存一份。
        (OUT.parent / (STEM + "-" + label.split()[0] + ".txt")).write_text(
            out, encoding="utf-8", errors="replace")

        tag = label.split()[0]

        def observed():
            return [
                name for name in failed_tests(out)
                if name not in UNSTABLE.get(tag, set())
            ]

        reds = observed()
        extra = [name for name in reds if name not in expected]
        # ⚠️ 冷构建偶发落点随机，按变异标号逐个补 UNSTABLE 接不住（见 FLAKY 注释）。
        # extra **全部**落在已知偶发族时自愈重跑一次；重跑后仍有 extra 如实记。
        if extra and all(name in FLAKY for name in extra):
            (OUT.parent / (STEM + "-" + tag + "-flaky-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: FLAKY RETRY -- extra 全在已知偶发族 {extra}，重跑一次 exe（首次输出已另存）", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
            (OUT.parent / (STEM + "-" + tag + ".txt")).write_text(
                out, encoding="utf-8", errors="replace")
            reds = observed()
            extra = [name for name in reds if name not in expected]

        state = "RED" if code != 0 or reds else "GREEN"
        missed = [name for name in expected if name not in reds]
        print(f"{label}: {state} | failed={reds} | missed={missed} | extra={extra}", flush=True)
        verdicts.append((label, state, reds, expected))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    if code != 0:
        print(out[-3000:], flush=True)
        print("RESTORE TEST: skipped（源码已还原，但产物是空的）", flush=True)
    else:
        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        restored = summary(out)
        # ⚠️ 还原后也是 `--no-incremental` 冷构建，首跑同样会偶发（§261 第二轮实测
        # `ConfiguredStartFailureEdgesTests.SuppressesAConfiguredResumeFailureThatLandsAfterTeardown`
        # 的配置启动迟到失败时序；无变异整工程连跑 5 次 368 全绿）⇒ 与 BASELINE
        # 一样给一次自愈重跑并另存首次真实输出，不 A/B 不归因。
        if code != 0 or restored is None or failed_count(restored) != 0:
            (OUT.parent / (STEM + "-restore-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print("RESTORE RETRY -- 冷构建首跑偶发，重跑一次 exe（首次输出已另存）", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
            restored = summary(out)
        print(f"RESTORE TEST: {restored or '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    problems = 0
    for label, state, reds, expected in verdicts:
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        if state != "RED" or missed or extra:
            problems += 1
        print(f"{label}: {state}", flush=True)
        print(f"    expected={expected}", flush=True)
        print(f"    missed={missed} extra={extra}", flush=True)

    reds = sum(1 for _label, state, _r, _e in verdicts if state == "RED")
    greens = sum(1 for _label, state, _r, _e in verdicts if state == "GREEN")
    print(f"\nRED={reds} GREEN={greens} OTHER={len(verdicts) - reds - greens}", flush=True)
    print(f"MUTATION SUITE: {'ALL DISCRIMINATING' if problems == 0 else f'{problems} PROBLEM(S)'}", flush=True)
    return 0 if problems == 0 else 8


if __name__ == "__main__":
    sys.exit(main())
