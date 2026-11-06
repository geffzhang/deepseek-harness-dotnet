r"""§271 的变异测试（上游 `packages/core/session/tests/scoped.spec.ts` 的
`:122`／`:140`／`:192`，`scoped.spec.ts` 全文件收口的三条）。

模板照 §270 的 `mut_session_flush_carrier_lifecycle.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片跨两个工程、三个源文件**：`src/Dsh.Session/SessionStore.cs`
（`ToTask`／`FlushAsync` 的 `WhenAll`／`foreach`／`invokeArgs`）与
`src/Dsh.Scope/Scope.cs`（`Mint` 的 `new Scope(...)`）、
`src/Dsh.Scope/ScopeGraph.cs`（`Of` 沿父链取 tag）。
按 §261 的教训**按子目录各存一份 pristine**，逐目录逐文件回写；
只跑 `Dsh.Session.Tests.exe` ⇒ `extra` 来源被限定在该工程内。

判据名字（各对应上游一条 `it`）：
  · T1 REJECT = PropagatesARejectingFlushListener                                     (`:122`)
  · T2 SLOW   = WaitsForSlowerFlushListenersBeforeReportingAnotherListenerFailure    (`:140`)
  · T3 KEYS   = DistinctScopesCarryDistinctKeys                                      (`:192`)

⚠️ 既有同因落点很多（§268 的 flush 三条、§269 的 carrier 三条、§270 的
carrier／生命周期三条）⇒ 第一轮按实测把 `extra` 逐条抄进 `COLLATERAL`，
不删变异、不改宽 `expected` 去凑。
**判别性由 M2（只红 T2）／M3（只红 T3）／M7（只红 T3）这类窄变异证明。**

⚠️ **四层自愈沿用 §261–§270**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次自愈
重跑并另存首次真实输出；`FLAKY` 已知偶发族 ＋ **`c294_names(out)` 按症状族**
识别两种固定串。`extra` 全为偶发才自愈重跑，
**重跑后仍有 extra 如实记、真红抹不掉**。

⚠️ 不打 `if (false)`（`CS0162` 不可达代码，警告即错误）；变异片段不引入新的 `using`。
**构建失败只看退出码**并另存原始输出。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {
    "Dsh.Session": REPO / "src" / "Dsh.Session",
    "Dsh.Scope": REPO / "src" / "Dsh.Scope",
}
TEST = REPO / "test" / "Dsh.Session.Tests" / "Dsh.Session.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.Session.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Session.Tests.exe"
STEM = "mut-scoped-spec-closing"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-pristine")
LOCK = PRISTINE.parent / (STEM + ".lock")
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-run.txt")

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

SESSION_STORE = "SessionStore.cs"
SCOPE = "Scope.cs"
SCOPE_GRAPH = "ScopeGraph.cs"
FILES = {
    SESSION_STORE: SOURCES["Dsh.Session"] / SESSION_STORE,
    SCOPE: SOURCES["Dsh.Scope"] / SCOPE,
    SCOPE_GRAPH: SOURCES["Dsh.Scope"] / SCOPE_GRAPH,
}

T1 = "PropagatesARejectingFlushListener"
T2 = "WaitsForSlowerFlushListenersBeforeReportingAnotherListenerFailure"
T3 = "DistinctScopesCarryDistinctKeys"

# §270 收口后的 329 条存量（本片 +3 ⇒ 332）。
TOTAL_FLOOR = 329

UNSTABLE = {}

# ⚠️ 已知冷构建偶发落点（§261–§270 实测，跨工程沿用）；
# 真正的兜底是骨架里的 `c294_names(out)` **按症状族**识别。
FLAKY = {
    "SuppressesAConfiguredResumeFailureThatLandsAfterTeardown",
    "RendersACodedErrorThrownFromAPlugin",
    "ACompletedRecoveryWithoutAnActionLeavesTheFailedTurnTerminal",
    "WhenIdleResolvesForAWaiterWhoseAwaitedRunFails",
    "AFullFinishErrorReachesEveryObserverWithItsFiveFields",
    "AnAbortedFinishStillEndsTheTurnAsAnErrorCodedAborted",
    "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
    "RejectsADirectTurnInvocationWithoutADriverReservation",
    "ClosesAnEnteredTurnAsBlockedWhenItsNextStepIsRejected",
}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1／M4：ToTask 的 Task 分支（唯一）。
TO_TASK = r"""        Task task => task,"""

# M2／M6：FlushAsync 的并行等待（唯一）。
WHEN_ALL = r"""            await Task.WhenAll(slots).ConfigureAwait(false);"""

# M3：Mint 返回 Scope 时把键交给它（唯一）。
NEW_SCOPE = r"""        return new Scope(scoped, fiber, key);"""

# M5：逐个取回 slot 失败（唯一）。
FOREACH_SLOTS = r"""        foreach (var slot in slots)
        {
            if (slot.IsFaulted)"""

# M7：ScopeGraph.Of 沿父链查标签（唯一）。
TAG_LOOKUP = r"""        for (var cursor = ctx; cursor is not null; cursor = cursor.Parent)
        {
            if (Tags.TryGetValue(cursor, out var tag))"""

# M8：解析与调用用的两个数组（带 FlushEvent 一行作唯一上下文，避开 Announce）。
ARGS_AND_DISPATCH = r"""        var entry = LiveEntryFor(session);
        var resolveArgs = new object?[] { session };
        var invokeArgs = new object?[] { session };
        var callbacks = entry.Dispatch(FlushEvent, DispatchMode.Parallel, resolveArgs);"""

MUTATIONS = [
    (
        # 丢掉监听器返回的全部异步 Task ⇒ 异步拒绝与慢监听器都失踪。
        "M1 丢弃监听器返回的异步任务",
        [(SESSION_STORE, TO_TASK,
          r"""        Task task => Task.CompletedTask,""")],
        [T1, T2],
    ),
    (
        # 只等第一个 slot（它已经失败）⇒ 不取回失败、也等不到慢的那个；
        # T1 只有一个 slot、§270 的闸门是第一个 slot ⇒ 绿得有理。
        "M2 只等第一个监听器",
        [(SESSION_STORE, WHEN_ALL,
          r"""            await Task.WhenAll(slots.Take(1)).ConfigureAwait(false);""")],
        [T2],
    ),
    (
        # 两个 scope 共用同一个 Key（tag 没变，故 §269／§270 的 carrier 不受影响）
        # ⇒ 只 T3 的 NotSame／Same 两格红。
        "M3 两个作用域共用同一个键对象",
        [(SCOPE, NEW_SCOPE,
          r"""        return new Scope(scoped, fiber, nameof(Mint));""")],
        [T3],
    ),
    (
        # 已失败的异步 Task 被当成成功 ⇒ T1 的失败回传失效；
        # T2 的第一个 slot 失败被丢 ⇒ 不抛错。
        "M4 丢弃已失败的异步任务",
        [(SESSION_STORE, TO_TASK,
          r"""        Task task => task.IsFaulted ? Task.CompletedTask : task,""")],
        [T1, T2],
    ),
    (
        # 跳过第一个 slot 检查失败 ⇒ 本片两条与 §268 的同步抛错判据一起红。
        "M5 跳过第一个 slot 的失败检查",
        [(SESSION_STORE, FOREACH_SLOTS,
          r"""        foreach (var slot in slots.Skip(1))
        {
            if (slot.IsFaulted)""")],
        [T1, T2],
    ),
    (
        # 一个 slot 都不等 ⇒ T2 的「闸门没放行不许结算」与 §270 的闸门判据红；
        # T1 的失败由后面 foreach 取回 ⇒ 绿得有理。
        "M6 不等任何监听器结算",
        [(SESSION_STORE, WHEN_ALL,
          r"""            await Task.WhenAll(slots.Take(0)).ConfigureAwait(false);""")],
        [T2],
    ),
    (
        # Of 不再沿父链走（只查调用方自己那一个 ctx）⇒
        # `scope.Ctx.Extend()` 拿不到键，只 T3 的继承格红。
        "M7 作用域键不再沿父链继承",
        [(SCOPE_GRAPH, TAG_LOOKUP,
          r"""        for (var cursor = ctx; cursor is not null; cursor = cursor.Parent)
        {
            if (Tags.TryGetValue(ctx, out var tag))""")],
        [T3],
    ),
    (
        # 交给监听器的载荷换成 null ⇒ 本片两条与 §268／§270 里所有读
        # `args[0]` 的判据一起红；T3 不挂监听器 ⇒ 绿得有理。
        "M8 flush 载荷换成 null",
        [(SESSION_STORE, ARGS_AND_DISPATCH,
          r"""        var entry = LiveEntryFor(session);
        var resolveArgs = new object?[] { session };
        var invokeArgs = new object?[] { null };
        var callbacks = entry.Dispatch(FlushEvent, DispatchMode.Parallel, resolveArgs);""")],
        [T1, T2],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# /tmp/mut271a.log：8 红 0 绿、零 missed，5 条 extra 全是同因既有判据，逐条点名：
# · M1／M4 的 `Announce_ObservesAnAsyncCreatedRejectionWithoutRollingBack`／
#   `Append_ContainsObserverFailuresAfterTheCommitPoint`／
#   `Detach_ContainsSyncAndAsyncDisposedListenerFailures`：
#   `SessionStore.Observe`／`ObserveRejection` 也用 `ToTask` 收异步返回值，
#   丢弃后 created／event／disposed 三处异步拒绝不再被观察 ⇒ 同一处 `ToTask`。
#   M1 另带 `FlushDispatchesWithTheOwningCarrierAndAwaitsAllListeners`：
#   §270 的闸门监听器返回 gate.Task，被当完成 ⇒ 闸门未放行就结算。
# · M5 的 `DoesNotLetASynchronousFlushFailureStarveLaterListeners`（§268）：
#   跳过第一个 slot 后同步抛错也不再回传 ⇒ 同一处失败检查。
# · M6 的 `FlushDispatchesWithTheOwningCarrierAndAwaitsAllListeners`（§270）：
#   一个 slot 都不等 ⇒ 闸门判据同样红 ⇒ 同一处 `WhenAll`。
# · M8 的 §268 两条、§270 两条：所有读 `args[0]` 的 flush 监听器
#   （载荷同一引用／SessionName）一起红 ⇒ 同一处 `invokeArgs`。
# ⚠️ M2／M3／M7 零 extra，三条窄变异独立证明判别性。
COLLATERAL = {
    "M1": [
        "Announce_ObservesAnAsyncCreatedRejectionWithoutRollingBack",
        "Append_ContainsObserverFailuresAfterTheCommitPoint",
        "Detach_ContainsSyncAndAsyncDisposedListenerFailures",
        "FlushDispatchesWithTheOwningCarrierAndAwaitsAllListeners",
    ],
    "M4": [
        "Announce_ObservesAnAsyncCreatedRejectionWithoutRollingBack",
        "Append_ContainsObserverFailuresAfterTheCommitPoint",
        "Detach_ContainsSyncAndAsyncDisposedListenerFailures",
    ],
    "M5": ["DoesNotLetASynchronousFlushFailureStarveLaterListeners"],
    "M6": ["FlushDispatchesWithTheOwningCarrierAndAwaitsAllListeners"],
    "M8": [
        "ADetachedCarrierRejectsStaleFlushes",
        "DoesNotLetASynchronousFlushFailureStarveLaterListeners",
        "FlushDispatchesWithTheOwningCarrierAndAwaitsAllListeners",
        "ReportsAParticipatingListenerAfterItSucceeds",
    ],
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))


def run(cmd, timeout=900, cwd=None):
    with open(OUT, "wb") as sink:
        try:
            done = subprocess.run(
                cmd, cwd=str(cwd or REPO), stdout=sink,
                stderr=subprocess.STDOUT, timeout=timeout)
        except subprocess.TimeoutExpired:
            for image in ("Dsh.AgentLoop.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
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


def c294_names(output):
    """本次输出里以 `service "llm" has no isolation label` 开头的 `[FAIL]` 判据名。

    ⚠️ `C294` 冷构建服务注册竞态的落点是随机的，按名字维护 `FLAKY` 永远补不全
    （§261 三轮、§263 三轮分别落在不同判据上）。改成**按症状**识别：只要这条
    `[FAIL]` 的失败信息是这个固定串，就当偶发处理，自愈重跑一次。
    """
    names = set()
    pending = None
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.endswith("[FAIL]"):
            pending = stripped.split()[0].split("(")[0].split(".")[-1]
        elif pending is not None and (
                'service "llm" has no isolation label' in stripped
                or 'non-concurrent collections must have exclusive access' in stripped):
            names.add(pending)
            pending = None
        elif pending is not None and (
            stripped.startswith("Stack Trace:") or stripped.startswith("Finished:")):
            pending = None
    return names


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

    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
    base = summary(out)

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
        print(f"BASELINE TOO SMALL: Total={total} < floor {TOTAL_FLOOR}", flush=True)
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
            (OUT.parent / (STEM + "-" + label.split()[0] + "-build.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", [], expected))
            continue

        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        if code == 124:
            tag = label.split()[0]
            (OUT.parent / (STEM + "-" + tag + "-timeout-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT RETRY -- 重跑一次 exe（首次输出已另存）", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)

        if code == 124:
            (OUT.parent / (STEM + "-" + label.split()[0] + "-timeout.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT -- 重跑仍挂住", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        tag = label.split()[0]

        def observed():
            return [name for name in failed_tests(out)
                    if name not in UNSTABLE.get(tag, set())]

        reds = observed()
        extra = [name for name in reds if name not in expected]
        # ⚠️ 按症状识别 `C294`：名字集合补不全随机落点（§261／§263 教训）。
        symptoms = c294_names(out)
        flaky = {name for name in extra if name in FLAKY or name in symptoms}
        if extra and len(flaky) == len(extra):
            (OUT.parent / (STEM + "-" + tag + "-flaky-first.txt")).write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: FLAKY RETRY -- extra 全为偶发 {sorted(flaky)}"
                  f"（症状命中 {len(symptoms)} 条），重跑一次 exe", flush=True)
            code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
            reds = observed()
            extra = [name for name in reds if name not in expected]

        (OUT.parent / (STEM + "-" + tag + ".txt")).write_text(
            out, encoding="utf-8", errors="replace")

        state = "RED" if code != 0 or reds else "GREEN"
        missed = [name for name in expected if name not in reds]
        print(f"{label}: {state} | failed={reds} | missed={missed} | extra={extra}", flush=True)
        verdicts.append((label, state, reds, expected))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    if code != 0:
        print(out[-3000:], flush=True)
        print("RESTORE TEST: skipped", flush=True)
    else:
        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        restored = summary(out)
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
