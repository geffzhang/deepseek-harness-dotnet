r"""§251 的变异测试（上游 `resume.spec.ts` 的 `configured-start failure edges`：`:1312`／`:1338`／`:1372`）。

模板照 §250 的 `mut_lineage_reload.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份、脚本末尾从 pristine 还原并重建。

**只跨一个工程**：全部变异落在 `src/Dsh.AgentLoop/`（`AbortRaces.cs`／`AgentLoop.cs`／
`AgentLoopStartup.cs`）；判据全在 `test/Dsh.AgentLoop.Tests/ConfiguredStartFailureEdgesTests.cs`。
`dotnet build <test.csproj> --no-incremental` 会沿 ProjectReference 重建该工程
并把 DLL copy 进测试输出目录 ⇒ 跑的那个 exe 看得见变异（§244 记的跨子目录问题）。

判据名字（ConfiguredStartFailureEdgesTests，各对应上游一条 `it`）：
  · T1 ABORT   = ANonErrorMidOpenAbortReasonIsWrappedAndLeavesNoRegistryResidue  (`:1312`)
  · T2 CORRUPT = AFailingExactIdRestoreOverAnExistingArtifactStaysLoud          (`:1338`)
  · T3 LATE    = SuppressesAConfiguredResumeFailureThatLandsAfterTeardown       (`:1372`)

⚠️ **三条各钉一句生产代码，没有一条靠别人兜底**：
  · T1 钉 `AbortRaces.ToAbortError` 对**非异常**原因的包装（`AgentCreationAbortedException`
    的类型、文案、以及 `Cause` 里那个字符串原值）。M1／M2／M3 分别打这三格。
  · T2 钉 `RestoreOrCreateConfiguredAsync` 的「只有 `SessionPersistenceNotFoundException`
    才回落创建」——上游 `:1338` 注释点名的正是这道缝（坏工件不许被同 id 的空会话遮住）。
    判据把它变成 `Creates == 0` 这个可观察量，M4 反转那道判断 ⇒ 当场红。
  · T3 钉 `ConfiguredStartupFailureReporter.Report` 开头那道所有权闸门。M7 是**窄**变异
    （不活跃时仍写日志、但仍不发事件）⇒ 只红 T3 补的那一格 `config-driven resume`；
    M8 是**宽**变异（闸门整个反过来）⇒ `RED-BUT-COLLATERAL`。

⚠️ **为什么不打 `Fuse(options.Signal, …)`**：那条会让"打开挂住"的取消永不落地，
T1 得等满 5 秒有界超时才红，且全仓所有取消判据一起挂 5 秒 ⇒ 整份 180s 超时风险。
`ToAbortError` 的三条窄变异已经能把 T1 的三格分别钉红，不必付这个代价。

⚠️ **`if (false)` 不是可用变异**（`CS0162` 不可达代码，警告即错误）⇒
M4／M8 一律写成**判断反转**，不写恒假字面量。

⚠️ **collateral 按实测写**：第一轮先用最小 `expected` 跑一遍，把每条的 `extra`
按"同一个因、多个落点"补进去并注明；宽变异标 `RED-BUT-COLLATERAL`。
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
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-config-start-edges-pristine"
LOCK = PRISTINE.parent / "mut-config-start-edges.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-config-start-edges-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

AGENT_LOOP = "AgentLoop.cs"
ABORT_RACES = "AbortRaces.cs"
STARTUP = "AgentLoopStartup.cs"
FILES = {
    AGENT_LOOP: SOURCES["Dsh.AgentLoop"] / AGENT_LOOP,
    ABORT_RACES: SOURCES["Dsh.AgentLoop"] / ABORT_RACES,
    STARTUP: SOURCES["Dsh.AgentLoop"] / STARTUP,
}

# ── 本片三条 ──────────────────────────────────────────────────────────────
ABORT = "ANonErrorMidOpenAbortReasonIsWrappedAndLeavesNoRegistryResidue"
CORRUPT = "AFailingExactIdRestoreOverAnExistingArtifactStaysLoud"
LATE = "SuppressesAConfiguredResumeFailureThatLandsAfterTeardown"

# 整个测试工程的规模下限：AgentLoop 333 条存量（§250）+ 本片 3 条。
TOTAL_FLOOR = 333

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：非异常原因不包成 AgentCreationAbortedException。
TO_ABORT_ERROR = """    internal static Exception ToAbortError(AbortSignal signal, SessionId id) =>
        signal.Reason is Exception reason ? reason : new AgentCreationAbortedException(id, signal.Reason);"""

# M2／M3：包装异常的构造行（Cause 与文案是同一行的两格）。
ABORT_WRAPPER = r"""        : base($"agent \"{id}\" creation aborted") => Cause = cause;"""

# M4：只有 NotFound 才回落创建。
FALLBACK_GUARD = """            if (error is not SessionPersistenceNotFoundException)
            {
                throw;
            }"""

# M5：警告里的 `config-driven` 字面量。
WARN_LINE = r"""        Warn($"agent \"{configId}\": config-driven {ActionName(action)} of \"{sessionId}\" failed: {Describe(error)}");"""

# M6：事件载荷带的是原始 error。
PAYLOAD_LINE = """        var payload = new ConfigStartFailedPayload { SessionId = sessionId, Error = error };"""

# M7／M8：Report 开头的所有权闸门。
OWNERSHIP_GUARD = """        if (!_ownership.IsActive())
        {
            return;
        }"""

MUTATIONS = [
    (
        # T1 的 `Assert.IsType<AgentCreationAbortedException>` 由这一条钉红。
        # 上游 `/creation aborted/` 也会一起红（新异常的消息是 "operator string reason"）。
        # ⚠️ 所有判 "creation aborted" 的既有取消判据会一起红 ⇒ 同一个因。
        "M1 非异常取消原因不包成 creation-aborted 异常",
        [(ABORT_RACES, TO_ABORT_ERROR,
          """    internal static Exception ToAbortError(AbortSignal signal, SessionId id) =>
        signal.Reason is Exception reason ? reason : new InvalidOperationException(signal.Reason?.ToString() ?? "aborted");""")],
        # ⚠️ 四条 extra 是同一个因：非异常原因不再被包成
        # `AgentCreationAbortedException`，全仓所有判 `creation aborted`
        # 的取消判据一起红。
        [ABORT,
         "ANonErrorReasonIsWrappedWithItsRawValueAsTheCause",
         "AnAbortLandingBetweenCrashRepairAndPublicationRefusesResume",
         "RejectsCreateWithAPreAbortedSignalIncludingANonErrorReason",
         "ResumeWithAPreAbortedCallerSignalRejectsOutOfTheLoadRace"],
    ),
    (
        # T1 补的第二格：`Cause` 必须带着 abort 的原值（`operator string reason`）。
        # 只改赋值、不动文案 ⇒ 这一条只判 Cause 有没有丢。
        "M2 包装异常丢掉 Cause 原值",
        [(ABORT_RACES, ABORT_WRAPPER,
          r"""        : base($"agent \"{id}\" creation aborted") => Cause = null;""")],
        # ⚠️ 一条 extra 与本片 T1 补的 `Assert.Equal("operator string reason", Cause)`
        # 判的是同一格 ⇒ 同一个因、两个落点。这一条证明补的 Cause 断言不是死断言。
        [ABORT, "ANonErrorReasonIsWrappedWithItsRawValueAsTheCause"],
    ),
    (
        # T1 的上游字面量 `/creation aborted/`：文案改一个词就红。
        # 与 M1 的因不同（M1 不包那一层，M3 包了但写错话）。
        "M3 包装异常改掉 creation aborted 文案",
        [(ABORT_RACES, ABORT_WRAPPER,
          r"""        : base($"agent \"{id}\" creation cancelled") => Cause = cause;""")],
        # ⚠️ 五条 extra 是同一个因：`creation aborted` 这个字面量是所有
        # 非异常取消判据的共同期望，改掉它整族一起红。
        [ABORT,
         "ANonErrorReasonIsWrappedWithItsRawValueAsTheCause",
         "AnAbortLandingBetweenCrashRepairAndPublicationRefusesResume",
         "RejectsCreateWithAPreAbortedSignalIncludingANonErrorReason",
         "ResumeWithAPreAbortedCallerSignalRejectsOutOfTheLoadRace",
         "WrapsANonErrorAbortReasonThatArrivesDuringSetup"],
    ),
    (
        # ⚠️ 上游 :1338 注释点名的那道缝："corruption, not first creation"。
        # 反转之后非 NotFound 也回落 CreateAsync ⇒ 真工件上会撞"已存在"，
        # 而 T2 的 `Creates == 0` 与 "artifact corrupt" 两格都当场红。
        "M4 坏工件上的失败也回落成首次创建",
        [(AGENT_LOOP, FALLBACK_GUARD,
          """            if (error is SessionPersistenceNotFoundException)
            {
                throw;
            }""")],
        # ⚠️ 五条 extra 是同一个因：把「任何 open 失败」读成「不存在」，
        # 于是 `ConfiguredStartupTests` 里精确 id 恢复／重载那一族一起红。
        # 本片 T2 的增量是 `Creates == 0` 与真工件在场，既有判据只判注册表。
        [CORRUPT,
         "CancelsAnExactIdReloadWhileThePriorLifecycleIsStillDraining",
         "ContainsAnExactIdPersistenceOpenFailure",
         "ContainsStartupAndObserverFailuresWhoseStringCoercionThrows",
         "RestoresAMaterializedExactIdAcrossAnAgentLoopOnlyReload",
         "WaitsForADrainingExactIdLifecycleDuringAnOverlappingReload"],
    ),
    (
        # T2 的上游字面量 `config-driven restore`。宽变异：所有配置启动失败的
        # 警告判据都吃这一口 ⇒ RED-BUT-COLLATERAL。
        "M5 警告里丢掉 config-driven 字面量",
        [(STARTUP, WARN_LINE,
          r"""        Warn($"agent \"{configId}\": startup {ActionName(action)} of \"{sessionId}\" failed: {Describe(error)}");""")],
        # ⚠️ 宽变异 ⇒ `RED-BUT-COLLATERAL`：八条 extra 都是 `config-driven`
        # 这个警告字面量的既有读者，同一个因、九个落点。它不单独证明 T2 的判别性。
        [CORRUPT,
         "ANullErrorIsReportedAsUndefinedLikeTheUpstreamString",
         "ConfigDrivenResumeOfAMissingSessionIsContained",
         "ContainsAConfiguredFreshCreateFailureWithoutPersistence",
         "ContainsAnExactIdPersistenceOpenFailure",
         "ContainsStartupAndObserverFailuresWhoseStringCoercionThrows",
         "ReportsAResumeActionWithItsOwnName",
         "ReportsTheFailureWithTheUpstreamWording",
         "TheFailureWarningComesBeforeTheListenerWarnings"],
    ),
    (
        # T2 的 `toBeInstanceOf(Error)` ＋ `message === 'artifact corrupt'`。
        # 载荷换成 null ⇒ 所有读 ConfigStartFailedPayload.Error 的判据一起红。
        "M6 失败事件载荷丢掉原始 error",
        [(STARTUP, PAYLOAD_LINE,
          """        var payload = new ConfigStartFailedPayload { SessionId = sessionId, Error = null };""")],
        # ⚠️ 四条 extra 是同一个因：载荷里的原始 error 丢了，
        # 所有读 `ConfigStartFailedPayload.Error` 的判据一起红。
        [CORRUPT,
         "ContainsAConfiguredFreshCreateFailureWithoutPersistence",
         "ContainsAnExactIdPersistenceOpenFailure",
         "ContainsStartupAndObserverFailuresWhoseStringCoercionThrows",
         "TheEventCarriesTheExactIdentityAndTheOriginalError"],
    ),
    (
        # ⚠️ T3 的**窄**变异，专钉补的那一格。上游只判 `failures === []`；
        # 本片补判"警告里也没有 config-driven resume"。这里让不活跃时
        # **仍然写日志、但仍不发事件** ⇒ `Assert.Empty(failures)` 保持绿，
        # 只有补的 `DoesNotContain` 红 ⇒ 证明那一格不是死断言。
        "M7 拆解后仍写 config-driven 警告但不发事件",
        [(STARTUP, OWNERSHIP_GUARD,
          r"""        if (!_ownership.IsActive())
        {
            Warn($"agent \"{configId}\": config-driven {ActionName(action)} of \"{sessionId}\" failed: {Describe(error)}");
            return;
        }""")],
        # ⚠️ 唯一一条 extra 与本片 T3 是同一个因（不活跃时仍写日志）：
        # `AnInactiveOwnershipSuppressesBothTheLogAndTheEvent` 直接测 Reporter。
        # 这条**窄**变异证明 T3 补的 `DoesNotContain` 不是死断言。
        [LATE, "AnInactiveOwnershipSuppressesBothTheLogAndTheEvent"],
    ),
    (
        # ⚠️ **宽变异 ⇒ RED-BUT-COLLATERAL**：闸门整个反过来之后，
        # 活跃时不报（T2 与所有"响亮失败"判据一起红）、不活跃时照报（T3 红）。
        # 它不单独证明 T3 的判别性，那一格由 M7 独立证明。
        "M8 所有权闸门整个反过来",
        [(STARTUP, OWNERSHIP_GUARD,
          """        if (_ownership.IsActive())
        {
            return;
        }""")],
        # ⚠️ 宽变异 ⇒ `RED-BUT-COLLATERAL`：闸门整个反过来之后
        # 活跃时不报、不活跃时照报，15 条既有判据一起红（同一个因）。
        # T3 的判别性由 M7 独立证明，不靠这一条。
        [LATE, CORRUPT,
         "AHostileErrorRendersWithoutEscapingTheReport",
         "AListenerRegisteredDuringDispatchDoesNotHearThisReport",
         "ANullErrorIsReportedAsUndefinedLikeTheUpstreamString",
         "ARejectedListenerTaskIsLoggedAsRejectedNotThrown",
         "AThrowingListenerIsContainedAndDoesNotStarveLaterListeners",
         "AnInactiveOwnershipSuppressesBothTheLogAndTheEvent",
         "ConfigDrivenResumeOfAMissingSessionIsContained",
         "ContainsAConfiguredFreshCreateFailureWithoutPersistence",
         "ContainsAnExactIdPersistenceOpenFailure",
         "ContainsStartupAndObserverFailuresWhoseStringCoercionThrows",
         "ReportsAResumeActionWithItsOwnName",
         "ReportsCanBeSentSynchronouslyFromAnyThread",
         "ReportsTheFailureWithTheUpstreamWording",
         "TheEventCarriesTheExactIdentityAndTheOriginalError",
         "TheFailureWarningComesBeforeTheListenerWarnings"],
    ),
]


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
    if code != 0 or " error " in out:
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
        if code != 0 or " error " in out:
            errors = [line.strip() for line in out.splitlines() if " error " in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", [], expected))
            continue

        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        # ⚠️ 只记判据名会丢掉"红在哪一格"：每条变异的原始输出另存一份。
        (OUT.parent / f"mut-config-start-edges-{label.split()[0]}.txt").write_text(
            out, encoding="utf-8", errors="replace")

        reds = failed_tests(out)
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
