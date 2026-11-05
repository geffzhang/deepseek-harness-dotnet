r"""§259 的变异测试（上游 `contract-regressions.spec.ts` 的 `:768`／`:807`／`:825`）。

模板照 §258 的 `mut_turn_boundary_decisions.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片变异全在 `src/Dsh.AgentLoop` 一个工程**（`ReactLoopAgent.cs` 的
`FinishFailureOf`／`SettleAttempt` 调用点／`LlmError` 重抛／`ThrowError`／
`StepAsync` 的 catch 与 finally，外加 `AgentEvents.cs` 的 `EmitError`）。判据全在
`test/Dsh.AgentLoop.Tests/FinishErrorTurnEndTests.cs`，脚本只跑这一个工程的 exe。

判据名字（各对应上游一条 `it`）：
  · T1 FIVE   = AFullFinishErrorReachesEveryObserverWithItsFiveFields        (`:768`)
  · T2 ABORT  = AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted        (`:807`)
  · T3 UNKNOWN= AFinishErrorWithoutACodeEndsTheTurnAsUnknown                (`:825`)

⚠️ **判别性靠三条零 collateral 窄变异独立证明**：
M1 只把 `ErrorFinish` 的三格可选事实丢掉（T2 走 `AbortedFinish`、T3 本来就只有两键
⇒ 两条都绿）；M2 只换 `AbortedFinish` 的码（T1／T3 走 `ErrorFinish` ⇒ 绿）；
M3 只把 `LlmError` 重抛的第三参丢掉（两键那两条绿）。三条各钉住「五格原样穿过」
这条路径上不同的一格，不互相冒充。

⚠️ **M5 是带上下文锚点的窄变异**：`SettleAttempt(live, turn, step)` 在本文件里出现
三次（流异常 catch／finish 失败／`SettleInterrupted` 退化），只对 `if (failure is not null)`
那一处改步号，别一换换三处。

⚠️ **M6／M7／M8 会打到既有 `agent/error`／耐久 `turn/end` 判据**（§255 T2、
§257 T1/T2 都订阅 `agent/error` 并判 `LlmError`／码／消息），按第一轮实测把
同一个因的既有落点补进 `expected`；不删变异、不改宽 expected 去凑。

⚠️ **两轮收口经过三次完整／单跑复现**：第一轮 8 红 0 绿、3 条 `extra`，
按实测补 `COLLATERAL`；第二轮 8 红 0 绿、7 条全干净，但 M7 偶发多出一条
`ConfiguredStartFailureEdgesTests.SuppressesAConfiguredResumeFailureThatLandsAfterTeardown`
（配置启动「迟到后端失败」的时序竞态，与 `llm.Failure.Code` 无因果关系：
无变异单跑 12 次／整工程 5 次全绿，单独复跑 M7 也零 extra）⇒ 按 §252 写
`UNSTABLE` 按标号剔除，不删变异、不改宽 expected；第三轮完整复跑收口。

⚠️ **不打 `if (false)`**（`CS0162` 不可达代码，警告即错误）；变异片段不引入新的 `using`，
`LlmFailure`／`LlmErrorCodes` 都已在 `Dsh.Ai` using 里。
⚠️ **被替换掉的局部变量要留着被用**，否则 CS0219（警告即错误）。

**工程纪律**：超时要能杀进程树（输出进临时文件 ＋ `taskkill /F /T`）；强杀会把变异留在盘上
⇒ 起始断言原文各命中 1 次、留 pristine；**别用 `git checkout --`**；变异跑着别碰工作区。
**构建失败只看退出码**（§257 M1 的子串误报教训），并另存原始输出。
**冷构建首跑偶发**：沿用 §258 的一次自愈重跑并另存首次输出，真红两次都红仍 abort。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {"Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop"}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-finish-error-turn-end-pristine"
LOCK = PRISTINE.parent / "mut-finish-error-turn-end.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-finish-error-turn-end-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

REACT_LOOP = "ReactLoopAgent.cs"
AGENT_EVENTS = "AgentEvents.cs"
FILES = {
    REACT_LOOP: SOURCES["Dsh.AgentLoop"] / REACT_LOOP,
    AGENT_EVENTS: SOURCES["Dsh.AgentLoop"] / AGENT_EVENTS,
}

# ── 本片三条 ──────────────────────────────────────────────────────────────
T1 = "AFullFinishErrorReachesEveryObserverWithItsFiveFields"
T2 = "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted"
T3 = "AFinishErrorWithoutACodeEndsTheTurnAsUnknown"

# 整个测试工程的规模下限：§258 收口后的 359 条存量（本片 +3 ⇒ 362）。
TOTAL_FLOOR = 359

# 时序依赖的既有落点，按 §252「两轮不一致先找夹具竞态，别改 expected 去凑」：
# 一红一绿时写 UNSTABLE（按变异标号列出不计入判决的落点）＋注明根因，
# **不删变异、不改宽 expected**。
# 第二轮 `/tmp/mut259b.log` 的 M7 多出
# `ConfiguredStartFailureEdgesTests.SuppressesAConfiguredResumeFailureThatLandsAfterTeardown`
# （`Assert.Empty(failures)` 红在一条 `ConfigStartFailedPayload`），
# 而第一轮同变异没有它。逐格核过：① 它走的是 `AbortRaces`／`ResumeWithCoreAsync`
# 的**配置启动迟到后端失败**路径，压根不进 `ReactLoopAgent.StepAsync` 的 catch，
# 与 M7 改的 `llm.Failure.Code` **没有因果关系**；② 无变异单跑该判据 12 次全绿、
# 无变异整工程连跑 5 次（362 全绿、零 lateReds）全绿；③ 单独复跑 M7
# （`/tmp/mut259_m7_only.log`：基线 362 全绿 → RED 4 条 `missed=[] extra=[]`
# → 还原 362 全绿，`ALL DISCRIMINATING`）也零 extra。
# ⇒ 是 §252 记过的「gate 打开／拆解抢 WhenAny」同族时序偶发，按标号剔除。
UNSTABLE = {
    "M7": {"SuppressesAConfiguredResumeFailureThatLandsAfterTeardown"},
}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1/M8：`FinishFailureOf` 的 ErrorFinish 臂。
ERROR_FINISH = r"""        ErrorFinish error => error.Failure,"""

# M2：`FinishFailureOf` 的 AbortedFinish 臂。
ABORTED_FINISH = r"""        AbortedFinish aborted => aborted.Failure,"""

# M3：finish 失败走瀑布之后，默认不重试就原样抛出去。
RETHROW = r"""                        throw new LlmError(failure.Message, failure.Code, failure);"""

# M4：`StepAsync` 的 catch 把异常报给 live 观察者。
THROW_ERROR = r"""            ThrowError(turn, step: phase.Step, error);"""

# M5：finish 失败分支的 `SettleAttempt`（带唯一上下文，避开另外两处同名调用）。
SETTLE_ON_FINISH = r"""                if (failure is not null)
                {
                    SettleAttempt(live, turn, step);"""

# M7：`StepAsync` catch 里 LlmError 保住它自己的事实。
DURABLE_FAILURE = r"""                error is LlmError llm
                    ? llm.Failure"""

# M6：live `agent/error` 载荷里带的那个异常。
EMIT_ERROR = r"""            Error = error,"""

MUTATIONS = [
    (
        # 丢掉 status / providerRetryAfterMs / requestId ⇒ T1 五格全等红，
        # T2（AbortedFinish）与 T3（本来就两键）绿。
        "M1 ErrorFinish 丢掉三格可选事实",
        [(REACT_LOOP, ERROR_FINISH,
          r"""        ErrorFinish error => new LlmFailure(error.Failure.Message, error.Failure.Code),""")],
        [T1],
    ),
    (
        # `finish.kind === 'aborted'` 仍要归 error，但码必须是 ABORTED ⇒ 只 T2 红。
        "M2 AbortedFinish 的码换成 UNKNOWN",
        [(REACT_LOOP, ABORTED_FINISH,
          r"""        AbortedFinish aborted => aborted.Failure with { Code = LlmErrorCodes.Unknown },""")],
        [T2],
    ),
    (
        # 第三参 `failure` 丢掉 ⇒ LlmError 构造只留 message/code ⇒ 只 T1 红。
        "M3 重抛 LlmError 时丢掉结构化事实",
        [(REACT_LOOP, RETHROW,
          r"""                        throw new LlmError(failure.Message, failure.Code);""")],
        [T1],
    ),
    (
        # live `agent/error` 的 step 坐标错 ⇒ 三条的坐标补格全红。
        "M4 agent/error 载荷的步号改成 0",
        [(REACT_LOOP, THROW_ERROR,
          r"""            ThrowError(turn, step: 0, error);""")],
        [T1, T2, T3],
    ),
    (
        # 失败步的 `assistant/attempt` 步号错 ⇒ 三条的结算补格全红。
        "M5 finish 失败结算的步号改成 0",
        [(REACT_LOOP, SETTLE_ON_FINISH,
          r"""                if (failure is not null)
                {
                    SettleAttempt(live, turn, 0);""")],
        [T1, T2, T3],
    ),
    (
        # live 异常不再是 LlmError ⇒ 三条 `Assert.IsType<LlmError>` 红。
        # ⚠️ 既有 §255 T2／§257 T1/T2 也订阅 `agent/error` 并判类型 ⇒ collateral 按实测补。
        "M6 agent/error 里换成一个普通异常",
        [(AGENT_EVENTS, EMIT_ERROR,
          r"""            Error = new InvalidOperationException("wrapped"),""")],
        [T1, T2, T3],
    ),
    (
        # 耐久 `turn/end` 的码被改写 ⇒ T1/T2 的 code 红，T3 本来就是 UNKNOWN（绿得有理）。
        # ⚠️ step 里的 `error is LlmError` 是所有失败回合的公共落点 ⇒ collateral 按实测补。
        "M7 耐久终局不再沿用 LlmError 的码",
        [(REACT_LOOP, DURABLE_FAILURE,
          r"""                error is LlmError llm
                    ? llm.Failure with { Code = LlmErrorCodes.Unknown }""")],
        [T1, T2],
    ),
    (
        # finish 失败的消息被换掉 ⇒ T1/T3 的 message 红，T2 走 AbortedFinish（绿）。
        # ⚠️ AdapterFailureChunk 造的 ErrorFinish 也走这一臂 ⇒ collateral 按实测补。
        "M8 ErrorFinish 的消息换成编造值",
        [(REACT_LOOP, ERROR_FINISH,
          r"""        ErrorFinish error => error.Failure with { Message = "invented" },""")],
        [T1, T3],
    ),
]


# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# §254／§255／§256／§257／§258 口径：按实测补进 expected 并逐条注明；不删变异、
# 不改宽 expected 去凑、不把变异收窄成只为判据定做的形状。
# 第一轮 `/tmp/mut259a.log`：RED=8 GREEN=0 OTHER=0，基线／还原都 `Total: 362`，
# 三条带 extra、八条 `missed=[]`。逐格核原始输出确认**没有一处是夹具后果**：
#   · M6 把 `AgentEvents.EmitError` 载荷里的异常整个换成普通异常 ⇒
#     §255 T2／§257 T1／§257 T2 都订阅 `agent/error` 并判 `Assert.IsType<LlmError>`，
#     三条一起红在同一种 `Expected: LlmError / Actual: InvalidOperationException`；
#     `PreservesTheStreamFailureWhenItsDurableSettlementIsRejected` 收的是
#     `errors.OfType<AggregateException>()`，载荷被换掉后过滤结果为空 ⇒
#     `Assert.Single() Failure: The collection was empty`，也是同一个因。
#   · M7 把 `StepAsync` catch 里 `llm.Failure` 的 Code 恒改成 UNKNOWN ⇒
#     §257 T1 逐字判 `RATE_LIMIT`、§257 T2 逐字判 `SERVICE_UNAVAILABLE`，
#     两条一起红在 `Expected: … / Actual: UNKNOWN`。
#   · M8 把 `ErrorFinish` 臂的 Message 恒改成 "invented" ⇒
#     §257 T2 逐字判 "down"、§255 T2 逐字判 "MockAdapter: script exhausted"
#     （后者由 `AdapterFailureChunk` 造出的 `ErrorFinish` 也走这一臂），
#     两条一起红在 `Expected: … / Actual: invented`。
# M1／M2／M3 三条零 collateral 窄变异分别独立证明 T1／T2 判别性；
# M4／M5 两条零 collateral 变异各红三条补格，证明「坐标／结算」补得有牙齿。
COLLATERAL = {
    "M6": [
        "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
        "PreservesTheStreamFailureWhenItsDurableSettlementIsRejected",
        "RecordsNormalizedModelErrorsOnTheTurnBoundary",
        "RendersACodedErrorThrownFromAPlugin",
    ],
    "M7": [
        "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
        "RendersACodedErrorThrownFromAPlugin",
    ],
    "M8": [
        "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
        "RecordsNormalizedModelErrorsOnTheTurnBoundary",
    ],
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
            return 124, f"<timeout after {timeout}s>"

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

    # ⚠️ `--no-incremental` 冷构建后的**首跑**偶发 `service "llm" has no isolation label`
    # （C294 同形），按「偶发红不 A/B 不归因」给基线一次自愈重跑；真红两次都红，仍会 abort。
    def failed_count(text):
        match = re.search(r"Failed:\s*(\d+)", text or "")
        return int(match.group(1)) if match else None

    if code != 0 or base is None or failed_count(base) != 0:
        (OUT.parent / "mut-finish-error-turn-end-baseline-first.txt").write_text(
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
            (OUT.parent / f"mut-finish-error-turn-end-{label.split()[0]}-build.txt").write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", [], expected))
            continue

        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        if code == 124:
            (OUT.parent / f"mut-finish-error-turn-end-{label.split()[0]}-timeout.txt").write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        # ⚠️ 只记判据名会丢掉"红在哪一格"：每条变异的原始输出另存一份。
        (OUT.parent / f"mut-finish-error-turn-end-{label.split()[0]}.txt").write_text(
            out, encoding="utf-8", errors="replace")

        reds = [
            name for name in failed_tests(out)
            if name not in UNSTABLE.get(label.split()[0], set())
        ]
        state = "RED" if code != 0 or reds else "GREEN"
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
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
        print(f"RESTORE TEST: {summary(out) or '<no summary line>'}", flush=True)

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
