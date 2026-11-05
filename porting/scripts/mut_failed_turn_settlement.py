r"""§257 的变异测试（上游 `coverage-edges.spec.ts` 的 `:173`／`:431`／`:329`）。

模板照 §256 的 `mut_tool_result_payload.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT` 也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **跨两个工程**：`src/Dsh.AgentLoop`（`ReactLoopAgent.cs` 的失败收口／恢复决策／
`ThrowError`／`KickAsync`，`AgentEvents.cs` 的 `RequestErrorAsync` 瀑布）、
`src/Dsh.Session`（`SurfaceManager.ValidateNext` 的 projection 调用）。判据全在
`test/Dsh.AgentLoop.Tests/FailedTurnSettlementTests.cs`，脚本只跑这一个工程的 exe ⇒
`extra` 只可能来自这个工程内的既有判据。

判据名字（各对应上游一条 `it`）：
  · T1 CODED   = RendersACodedErrorThrownFromAPlugin                                  (`:173`)
  · T2 NOACT   = ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal      (`:431`)
  · T3 WHENIDLE= WhenIdleResolvesForAWaiterWhoseAwaitedRunFails                    (`:329`)

⚠️ **T1 与 §255 T2 是同一个三元表达式的两半**：`error is LlmError llm ? llm.Failure
: new LlmFailure(ErrorChain(error), Unknown)`。§255 打的是右半（普通异常归一化），
本片 T1 打的是左半（本来就是 `LlmError` 时保留事实）⇒ M1 把三元压成一律归一化，
两条判据一起红；M5 只换耐久那一格，让 live 与耐久不一致，钉住补格。

⚠️ **T2 的"不给动作"是第三种形状**（不是"给 retry"、也不是"监听器抛错"）：
M2 打 `:676` 的 `LlmError` 重抛（只有适配器失败路径经过），M4 把恢复瀑布整个绕过
（监听器不再被调用）。两条分别钉"结论"与"接缝"。

⚠️ **T3 的 veto 是 pre-commit**：`Session.Commit` 先 `ValidateNext` 再 `_log.Add`，
projection 在 `PlanEvent` 里按 `evt.Type` 匹配并被调用。M7 把 projection 列表换成空，
veto 不发生 ⇒ `turn/start` 进日志、模型请求真的发出。M7 是 T3 的判别性来源。

⚠️ **M6 收窄了两轮才可用**（§253：宽变异打穿夹具的第二种形态是「挂」不是「绿」；
**修法是收窄变异，不是给夹具补第二趟**）：
  · 第一版删掉 `KickAsync` 的 `SetPhase(Idle)` ⇒ 相位卡 Running、`WhenIdleAsync()`
    永不返回 ⇒ 整份 `TIMEOUT`；
  · 第二版改成 `Status` 恒报 Running ⇒ 仍 `TIMEOUT`，因为它同时改了
    `ArchiveAdmission` 里所有「代理还在不在跑」的判定（那个面会一直等下去）；
  · 第三版不再碰任何状态机，只给 `ErrorTurnEnd` 的 `LlmFailure` 塞一个 `Status = 500`
    ⇒ 只红 T1/T2 的「`toEqual` 对象只有两键」补格，不挂、不碰相位。
  `Status` 是只读投影，但**被归档准入当成状态机输入**，所以「只改 getter」并不窄。

⚠️ **build 失败只看退出码**：第一版用 `" error " in out` 判失败，M1 那轮被子串误报成
`BUILD FAILED`（单独复现同一个变异的 `dotnet build` 是 `exit 0`，输出里根本没有
` error ` 行）。改成 `code != 0` 并另存原始输出，别让报数口径制造假失败。

⚠️ **不打 `if (false)`**（`CS0162` 不可达代码，警告即错误）；改条件一律写"判断反转"
或"换掉那一格的值"。变异片段不引入新的 `using`，全用文件里已有的类型与全限定名。
⚠️ **被替换掉的局部变量要 `_ = x;` 消耗**：`failure`／`turn`／`args` 若在新片段里
不再被读，会触发 CS0219（警告即错误），凭空多一个未使用变量不是"变异失效"而是编译噪音。

**工程纪律**：超时要能杀进程树（输出进临时文件 ＋ `taskkill /F /T`）；强杀会把变异留在盘上
⇒ 起始断言原文各命中 1 次、留 pristine；**别用 `git checkout --`**；变异跑着别碰工作区。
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
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-failed-turn-settlement-pristine"
LOCK = PRISTINE.parent / "mut-failed-turn-settlement.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-failed-turn-settlement-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

REACT_LOOP = "ReactLoopAgent.cs"
AGENT_EVENTS = "AgentEvents.cs"
SURFACE_MANAGER = "SurfaceManager.cs"
FILES = {
    REACT_LOOP: SOURCES["Dsh.AgentLoop"] / REACT_LOOP,
    AGENT_EVENTS: SOURCES["Dsh.AgentLoop"] / AGENT_EVENTS,
    SURFACE_MANAGER: SOURCES["Dsh.Session"] / SURFACE_MANAGER,
}

# ── 本片三条 ──────────────────────────────────────────────────────────────
T1 = "RendersACodedErrorThrownFromAPlugin"
T2 = "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal"
T3 = "WhenIdleResolvesForAWaiterWhoseAwaitedRunFails"

# 整个测试工程的规模下限：§256 收口后的 353 条存量（本片 +3 ⇒ 356）。
TOTAL_FLOOR = 353

# 时序依赖的既有落点：第一轮先留空，若两轮不一致先查夹具竞态再按 §252 口径写。
UNSTABLE = {}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1/M5：失败收口的三元表达式（§255 T2 打的是右半，本片打左半）。
ERROR_TURN_END = r"""            turnEnds = new ErrorTurnEnd(
                error is LlmError llm
                    ? llm.Failure
                    : new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown));"""

# M2：恢复不给动作时重抛的那条 LlmError（只有适配器失败路径经过）。
RECOVERY_THROW = r"""                        throw new LlmError(failure.Message, failure.Code, failure);"""

# M3：agent/error 的 live 广播。
EMIT_ERROR = r"""        _dispatch.EmitError(turn, step, error);"""

# M4：agent/request-error 的恢复瀑布。
REQUEST_ERROR_WATERFALL = r"""        return SettleAsync<RequestErrorAction>(
            _filtered.Waterfall(AgentEventNames.RequestError, args, () => next()));"""

# M7：ValidateNext 把已注册的 projection 交给 PlanEvent。
PLAN_EVENT = r"""            SurfaceFolding.PlanEvent(_state, evt, expectedSeq, _log, _baseSeq, _projections));"""

# M8：回合 catch 里 ThrowError 收到的是原始异常。
THROW_ERROR_CALL = r"""            ThrowError(turn, step: phase.Step, error);"""

MUTATIONS = [
    (
        # `LlmError` 不再保留自己的事实，一律压成 errorChain 文本 ⇒ 两条的 code 都变 UNKNOWN。
        "M1 失败收口不再保留 LlmError 的结构化事实",
        [(REACT_LOOP, ERROR_TURN_END,
          r"""            turnEnds = new ErrorTurnEnd(new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown));""")],
        [T1, T2],
    ),
    (
        # 只有适配器失败路径经过 :676 ⇒ T1 不受影响，零 collateral 独立证明 T2 判别性。
        "M2 恢复终局重抛一份兜底 LlmError",
        [(REACT_LOOP, RECOVERY_THROW,
          r"""                        _ = failure;
                        throw new LlmError("normalized", LlmErrorCodes.Unknown);""")],
        [T2],
    ),
    (
        # 不发 agent/error ⇒ 两条的 `Assert.Single(errors)` 红。
        "M3 回合失败不再广播 agent/error",
        [(REACT_LOOP, EMIT_ERROR,
          r"""        _ = error;""")],
        [T1, T2],
    ),
    (
        # 恢复瀑布整个绕过 ⇒ 监听器不再被调用，recoveries 变 0。
        "M4 失败不再交给 agent/request-error 瀑布",
        [(AGENT_EVENTS, REQUEST_ERROR_WATERFALL,
          r"""        _ = args;
        return SettleAsync<RequestErrorAction>(next());""")],
        [T2],
    ),
    (
        # 只把耐久 turn/end 的那一格换成兜底 ⇒ live 载荷仍原值，补格「同一个失败」红。
        "M5 耐久 turn/end 的事实与 live 载荷脱钩",
        [(REACT_LOOP, ERROR_TURN_END,
          r"""            turnEnds = new ErrorTurnEnd(
                error is LlmError
                    ? new LlmFailure("normalized", LlmErrorCodes.Unknown)
                    : new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown));""")],
        [T1, T2],
    ),
    (
        # 给耐久 LlmFailure 塞一个可选格 ⇒ 两条的「toEqual 只有两键」补格红；
        # 不碰任何状态机，不会挂（M6 前两版见 docstring）。
        "M6 耐久失败事实多出一个 Status 格",
        [(REACT_LOOP, ERROR_TURN_END,
          r"""            turnEnds = new ErrorTurnEnd(
                error is LlmError llm
                    ? llm.Failure with { Status = 500 }
                    : new LlmFailure(ErrorChain(error), LlmErrorCodes.Unknown, Status: 500));""")],
        [T1, T2],
    ),
    (
        # projection 列表为空 ⇒ pre-commit veto 不发生，turn/start 与模型请求都出现。
        "M7 ValidateNext 不再把 projection 交给 PlanEvent",
        [(SURFACE_MANAGER, PLAN_EVENT,
          r"""            SurfaceFolding.PlanEvent(_state, evt, expectedSeq, _log, _baseSeq, []));""")],
        [T3],
    ),
    (
        # ThrowError 收到包装过的异常 ⇒ `Assert.IsType<LlmError>` 红，turn/end 仍对。
        "M8 agent/error 载荷被换成包装异常",
        [(REACT_LOOP, THROW_ERROR_CALL,
          r"""            ThrowError(turn, step: phase.Step, new InvalidOperationException("wrapped", error));""")],
        [T1, T2],
    ),
]


# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# §254／§255／§256 口径：按实测补进 expected 并逐条注明；不删变异、
# 不改宽 expected 去凑、不把变异收窄成只为判据定做的形状。
# 第一轮 `/tmp/mut257a.log`：基线／还原都是 `Total: 356`，6 条 RED 但都带 extra。
# 逐条核原始输出确认**没有一处是夹具后果**，全是同一个因的既有落点：
#   · M2 改的是 `:676` 的 LlmError 重抛，§255 T2（脚本耗尽 → 终态失败 chunk）也走这里；
#   · M3／M8 改的是 `agent/error` 的 live 广播／载荷，§255 T2 与
#     `StepStreamingTests.PreservesTheStreamFailureWhenItsDurableSettlementIsRejected`
#     都订阅同一个事件并断言原始异常；
#   · M4 把 `agent/request-error` 瀑布整个绕过 ⇒ 五条既有 recovery 判据都拿不到监听器动作；
#   · M5 只换耐久 turn/end 的那一格，§255 T2 的补格「三处同一个失败」也红；
#   · M7 把 projection 列表换空 ⇒ `PreservesTheStreamFailure...` 的
#     `RejectingSettlementProjection` 同样不再被调用。
# 按 §254／§255／§256 口径补进 expected 并逐条注明；不删变异、不改宽 expected 去凑、
# 不把变异收窄成只为判据定做的形状。
# M1 第一轮被 build 子串误报挡住，修好判断后第二轮 `missed=[] extra=[]`（零 collateral）。
# M6 第三版单跑 `/tmp/mut257_m6.log` 稳定 RED、不挂，唯一 extra 是 §255 T2
# （它也把 `failure.Status` 钉成 null）—— 同一个因的既有落点。
COLLATERAL = {
    "M2": ["RecordsNormalizedModelErrorsOnTheTurnBoundary"],
    "M6": ["RecordsNormalizedModelErrorsOnTheTurnBoundary"],
    "M3": [
        "PreservesTheStreamFailureWhenItsDurableSettlementIsRejected",
        "RecordsNormalizedModelErrorsOnTheTurnBoundary",
    ],
    "M4": [
        "DoesNotFinalizeTheFailedStreamWhenCancelledDuringRecovery",
        "DoesNotRetryWhenTheRecoveryListenerFails",
        "LetsCancellationWinOverARetryAction",
        "LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses",
        "SettlesTheFailedAttemptBeforeRetryingWithANewDenseAttempt",
    ],
    "M5": ["RecordsNormalizedModelErrorsOnTheTurnBoundary"],
    "M7": ["PreservesTheStreamFailureWhenItsDurableSettlementIsRejected"],
    "M8": [
        "PreservesTheStreamFailureWhenItsDurableSettlementIsRejected",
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
    print(f"BASELINE TEST: {base or '<no summary line>'}", flush=True)
    if code != 0 or base is None:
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

        code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
        if code != 0:
            errors = [line.strip() for line in out.splitlines() if "error" in line.lower()]
            (OUT.parent / f"mut-failed-turn-settlement-{label.split()[0]}-build.txt").write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", [], expected))
            continue

        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        if code == 124:
            (OUT.parent / f"mut-failed-turn-settlement-{label.split()[0]}-timeout.txt").write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        # ⚠️ 只记判据名会丢掉"红在哪一格"：每条变异的原始输出另存一份。
        (OUT.parent / f"mut-failed-turn-settlement-{label.split()[0]}.txt").write_text(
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
