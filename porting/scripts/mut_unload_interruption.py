r"""§252 的变异测试（上游 `resume.spec.ts` 的卸载中断组：`:776`／`:811`／`:866`）。

模板照 §251 的 `mut_config_start_edges.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份、脚本末尾从 pristine 还原并重建。

**只跨一个工程**：全部变异落在 `src/Dsh.AgentLoop/`
（`AgentLoop.cs`／`FactoryOwnership.cs`／`AbortRaces.cs`）；
判据全在 `test/Dsh.AgentLoop.Tests/UnloadInterruptionTests.cs`。
`dotnet build <test.csproj> --no-incremental` 会沿 ProjectReference 重建该工程
并把 DLL copy 进测试输出目录 ⇒ 跑的那个 exe 看得见变异（§244 记的跨子目录问题）。

判据名字（UnloadInterruptionTests，各对应上游一条 `it`）：
  · T1 SETUP  = OwnerUnloadAbortsResumeSetupAndCannotPublishAfterTheCallbackSettles       (`:776`)
  · T2 OWNER  = OwnerUnloadAbortsANeverSettlingOpenReleasesTheIdentityAndBlocksLatePublication (`:811`)
  · T3 LOOP   = LoopUnloadAbortsANeverSettlingOpenAndAwaitsWrapperSettlement             (`:866`)

⚠️ **三条分别落在三道不同的 owner 闸门上，两道断言文案相同但接缝不同**：
  · `SetupAndPublishAsync` 的 `AbortSetupAsync`（装配期 owner effect）⇒ T1；
  · `ResumeWithCoreAsync` 的 `ownerAbort`（装载期 owner effect，装配开始前已摘掉）⇒ T2；
  · `FactoryOwnership.DisposeAsync` 的 `_teardown` 信号 ⇒ T3。
  M1／M2 分别打前两道，互不动对方那条判据；M3 打第三道。

⚠️ **"迟到句柄只关掉、旧事务不复活"钉在两个接缝上**（§246 的「同一个因、两个接缝」）：
  M4 打 `ResumeWithCoreAsync` 调用点的 `releaseAbandoned` 回调；
  M7 打 `AbortRaces.ReleaseAsync` 里真正交付那一次 release。
  M5 反转 `CallAsync` 的回收条件是**宽变异** ⇒ `RED-BUT-COLLATERAL`，
  它不单独证明本片判别性。

⚠️ **M6 打 `FactoryOwnership.TrackWrapper` 的吞错**：去掉 `job.ContinueWith(...)` 之后，
  失败中的公开续体会被 `DisposeAsync` 的 `CollectedFailures.Throw` 算成拆解失败
  ⇒ T3 的 `await Promptly(disposal)` 当场红。这正是上游标题
  "awaits wrapper settlement" 的那一格：拆解要等它，但**不许把它的失败当自己的失败**。

⚠️ **不打 `Fuse(options.Signal, …)` 漏掉 `_ownership.Signal`**：那条会让挂住的打开
  永远不醒，拆解连着公开拒绝一起挂满 5 秒，且全仓拆解族判据一起挂 ⇒ 整份 180s 超时风险
  （§251 记过同一条纪律）。

⚠️ **`if (false)` 不是可用变异**（`CS0162` 不可达代码，警告即错误）⇒
  M5 一律写成**判断反转**，不写恒假字面量。

⚠️ **collateral 按实测写**：第一轮先用最小 `expected` 跑一遍，把每条的 `extra`
按"同一个因、多个落点"补进去并注明；宽变异标 `RED-BUT-COLLATERAL`。
第二轮 M5 有唯一一个 `missed`：一条既有判据一红一绿，查下来是**上游 `:1290`
自己的夹具竞态**（拆解启动的下一行就 resolve 迟到的打开），见 `UNSTABLE`。
那一类变异只按稳定落点判决；本片 T2／T3 把迟到结算放在拒绝结算之后，
所以自己没有这道竞态（§"迟到句柄要真的迟到"）。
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
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-unload-interruption-pristine"
LOCK = PRISTINE.parent / "mut-unload-interruption.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-unload-interruption-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

AGENT_LOOP = "AgentLoop.cs"
OWNERSHIP = "FactoryOwnership.cs"
ABORT_RACES = "AbortRaces.cs"
FILES = {
    AGENT_LOOP: SOURCES["Dsh.AgentLoop"] / AGENT_LOOP,
    OWNERSHIP: SOURCES["Dsh.AgentLoop"] / OWNERSHIP,
    ABORT_RACES: SOURCES["Dsh.AgentLoop"] / ABORT_RACES,
}

# ── 本片三条 ──────────────────────────────────────────────────────────────
SETUP = "OwnerUnloadAbortsResumeSetupAndCannotPublishAfterTheCallbackSettles"
OWNER = "OwnerUnloadAbortsANeverSettlingOpenReleasesTheIdentityAndBlocksLatePublication"
LOOP = "LoopUnloadAbortsANeverSettlingOpenAndAwaitsWrapperSettlement"

# 整个测试工程的规模下限：AgentLoop 336 条存量（§251）+ 本片 3 条。
TOTAL_FLOOR = 336

# ⚠️ **一条既有判据在"放弃回收被拆掉"这一类变异上是时序依赖的，不计入判决**。
# 两轮实测：M5 第一轮 RED、第二轮 GREEN；M7 两轮都 RED，但机理相同。
# 上游 `:1290` 自己就在 `const disposal = ctx.fiber.dispose()` 的**下一行**
# `gate.resolve(abandoned.handle)`；本仓 `Task.WhenAny` 让"打开"与"中止"真的会抢赢家。
# 抢到打开那一侧时，`ResumeWithCoreAsync` 的 `finally` 会把句柄关掉，
# 于是 `Eventually(() => CloseCalls > 0)` 绿——**与变异无关**（夹具替被测路径做了回收）。
# 本片 T2／T3 刻意把 `lateOpen.TrySetResult` 放在**拒绝结算之后**，所以没有这道竞态。
# ⇒ 这一类变异只按稳定落点判决；该条既不算 `expected` 也不算 `extra`。
UNSTABLE = {
    "M5": {"FactoryTeardownDuringAHungResumeOpenRejectsPromptlyAndClosesTheLateHandle"},
    "M7": {"FactoryTeardownDuringAHungResumeOpenRejectsPromptlyAndClosesTheLateHandle"},
}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：装配期 owner effect 的中止文案（唯一锚点是 `async Task AbortSetupAsync()` 这一行）。
SETUP_OWNER_ABORT = r"""                    async Task AbortSetupAsync()
                    {
                        abort.Abort(new InvalidOperationException(
                            $"agent \"{id}\" setup aborted: owner disposed during setup"));"""

# M2：装载期 owner effect 的中止文案（唯一锚点是 `ownerAbort.Abort`）。
LOAD_OWNER_ABORT = r"""                ownerAbort.Abort(new InvalidOperationException(
                    $"agent \"{id}\" setup aborted: owner disposed during setup"));"""

# M3：工厂拆解信号的原因。
TEARDOWN_ABORT = """        _teardown.Abort(new InvalidOperationException("agent loop is not active"));
        _inactive.TrySetResult();"""

# M4：恢复装载的调用点上，被放弃的句柄交给谁关。
RESUME_RELEASE_CALLBACK = """                handle = await AbortRaces.CallAsync(
                    () => persistence.OpenAsync(id, SessionAccess.Write, fused.Signal.Token),
                    fused.Signal,
                    id,
                    abandoned => _ = CloseQuietlyAsync(abandoned)).ConfigureAwait(false);"""

# M5：`CallAsync` 只在「因中止而落败」时回收产物。
RELEASE_CONDITION = """            if (signal.IsAborted && releaseAbandoned is not null)"""

# M6：公开续体登记进账时把失败折成"永不失败"的等待。
TRACK_WRAPPER = """        TrackStartup(job.ContinueWith(
            static settled => _ = settled,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default));"""

# M7：`ReleaseAsync` 真正交付那一次 release。
RELEASE_DELIVERY = """        release(value);"""

MUTATIONS = [
    (
        # T1 的上游字面量 `/owner disposed during setup/`。改装配期这一道，
        # 装载期（T2）与工厂拆解（T3）都不动 ⇒ 窄变异。
        "M1 装配期 owner 中止改掉文案",
        [(AGENT_LOOP, SETUP_OWNER_ABORT,
          r"""                    async Task AbortSetupAsync()
                    {
                        abort.Abort(new InvalidOperationException(
                            $"agent \"{id}\" setup aborted: owner unloaded during setup"));""")],
        # ⚠️ 一条 extra 与本片 T1 是同一个因：装配期 `AbortSetupAsync` 的这句
        # 文案是 create 路径既有判据 `OwnerUnloadAbortsAPendingSetupAndPublishesNothing`
        # 与本片 T1 共用的唯一字面量 ⇒ 同一个因、两个落点。
        [SETUP, "OwnerUnloadAbortsAPendingSetupAndPublishesNothing"],
    ),
    (
        # T2 的上游字面量。改装载期这一道 ⇒ T1（装配期）不受影响。
        "M2 装载期 owner 中止改掉文案",
        [(AGENT_LOOP, LOAD_OWNER_ABORT,
          r"""                ownerAbort.Abort(new InvalidOperationException(
                    $"agent \"{id}\" setup aborted: owner unloaded during setup"));""")],
        # ⚠️ **零 collateral**：装载期 `ownerAbort` 是本片 T2 独有的接缝
        #（装配开始前 `unfollowOwner` 已摘掉，工厂拆解走另一路）。
        # 这条窄变异**独立证明 T2 的判别性**，不靠 M5／M7 那些宽变异。
        [OWNER],
    ),
    (
        # T3 的上游字面量 `/agent loop is not active/`。拆解信号的原因经
        # 三源融合进 `AbortRaces.CallAsync` ⇒ 公开续体的拒绝文案随之改掉。
        "M3 工厂拆解信号改掉文案",
        [(OWNERSHIP, TEARDOWN_ABORT,
          """        _teardown.Abort(new InvalidOperationException("agent loop went away"));
        _inactive.TrySetResult();""")],
        # ⚠️ 三条 extra 是同一个因：`_teardown` 的原因就是全仓
        # "agent loop is not active" 这一族判据共同读的那一句话。
        [LOOP,
         "ALoopUnloadAbortsAPendingSetupAndReleasesBothIds",
         "ClosesTheResumeWriteHandleWhenTheLoopIsInactiveBeforeSetup",
         "DisposalStopsAcceptingBeforeItWaitsForAnything"],
    ),
    (
        # T2／T3 的 `close.calls.length === 1`：恢复装载的调用点不再把
        # 迟到的句柄交给 `CloseQuietlyAsync`。
        "M4 恢复装载丢掉迟到句柄的回收回调",
        [(AGENT_LOOP, RESUME_RELEASE_CALLBACK,
          """                handle = await AbortRaces.CallAsync(
                    () => persistence.OpenAsync(id, SessionAccess.Write, fused.Signal.Token),
                    fused.Signal,
                    id,
                    abandoned => { }).ConfigureAwait(false);""")],
        # ⚠️ 两条 extra 是同一个因：`ResumeWithCoreAsync` 的这一格也是
        # `ConfiguredStartupTests.AbandonsAnExactIdOpenThatLaterSettlesWhenDisposalStarts`
        # 与 `ResumeCancellationTests.FactoryTeardownDuringAHungResumeOpen…` 的落点。
        [OWNER, LOOP,
         "AbandonsAnExactIdOpenThatLaterSettlesWhenDisposalStarts",
         "FactoryTeardownDuringAHungResumeOpenRejectsPromptlyAndClosesTheLateHandle"],
    ),
    (
        # ⚠️ **宽变异 ⇒ RED-BUT-COLLATERAL**：反转之后所有「因中止而放弃」
        # 的产物都不再被回收，创建／恢复／配置／竞态单测四条路上的既有判据一起红。
        "M5 CallAsync 的回收条件整个反过来",
        [(ABORT_RACES, RELEASE_CONDITION,
          """            if (!signal.IsAborted && releaseAbandoned is not null)""")],
        # ⚠️ **宽变异 ⇒ RED-BUT-COLLATERAL**：6 个**稳定**落点、同一个因。
        # 第 7 个（`:1290` 那条）在两轮里一红一绿，见 `UNSTABLE`：不计入判决。
        # 它**不单独证明**本片判别性；T2 由 M2、T1 由 M1 独立证明。
        [OWNER, LOOP,
         "AReentrantAbortDuringPreparationSwallowsARejectingClose",
         "AValueThatArrivesAfterCancellationIsReleasedExactlyOnce",
         "AbandonsAnExactIdOpenThatLaterSettlesWhenDisposalStarts",
         "AnAbortedCreateClosesTheWriteHandleItsAbandonedBackendCreateLaterResolves"],
    ),
    (
        # ⚠️ T3 的 "awaits wrapper settlement"：把公开续体原样记进账，
        # 失败就会被 `CollectedFailures.Throw` 算成拆解失败 ⇒ 拆解自己红。
        "M6 TrackWrapper 不再吞掉续体的失败",
        [(OWNERSHIP, TRACK_WRAPPER,
          """        TrackStartup(job);""")],
        # ⚠️ **宽变异 ⇒ RED-BUT-COLLATERAL**：拆掉吞错之后每一次
        #「拆解期间正在失败的公开续体」都把拆解自己带红（8 个落点、同一个因）。
        # 其中 `WrapperFailuresDoNotFailTheDisposal` 是直接测 `FactoryOwnership` 的那条；
        # 本片 T3 的增量是把同一格放到「挂住的恢复打开」上。
        [LOOP,
         "ALoopUnloadAbortsAPendingSetupAndReleasesBothIds",
         "AbandonsAnExactIdOpenThatLaterSettlesWhenDisposalStarts",
         "ClosesTheResumeWriteHandleWhenTheLoopIsInactiveBeforeSetup",
         "FactoryTeardownDuringAHungResumeOpenRejectsPromptlyAndClosesTheLateHandle",
         "SuppressesAConfiguredResumeFailureThatLandsAfterTeardown",
         "SuppressesTheConfiguredRestoreFailureReportOnceTheLoopIsDisposed",
         "WrapperFailuresDoNotFailTheDisposal"],
    ),
    (
        # ⚠️ M4 的另一个接缝（§246）：回调还在，但竞态不再把产物交给它。
        # 所有 `CallAsync` 的放弃路径一起失效 ⇒ RED-BUT-COLLATERAL。
        "M7 ReleaseAsync 不再交付迟到的产物",
        [(ABORT_RACES, RELEASE_DELIVERY,
          """        _ = value;""")],
        # ⚠️ **宽变异 ⇒ RED-BUT-COLLATERAL**：与 M5 同一组 6 个稳定落点，
        # 但打的是另一个接缝（§246 的「同一个因、两个接缝」）：
        # M5 让 `CallAsync` 不发起回收，M7 让 `ReleaseAsync` 不交付。
        # 两条都红 ⇒ 判据钉的是「迟到句柄确实被关掉」，不是某一行代码恰好存在。
        # 第 7 个时序依赖落点同样见 `UNSTABLE`，不计入判决。
        [OWNER, LOOP,
         "AReentrantAbortDuringPreparationSwallowsARejectingClose",
         "AValueThatArrivesAfterCancellationIsReleasedExactlyOnce",
         "AbandonsAnExactIdOpenThatLaterSettlesWhenDisposalStarts",
         "AnAbortedCreateClosesTheWriteHandleItsAbandonedBackendCreateLaterResolves"],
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
        (OUT.parent / f"mut-unload-interruption-{label.split()[0]}.txt").write_text(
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
