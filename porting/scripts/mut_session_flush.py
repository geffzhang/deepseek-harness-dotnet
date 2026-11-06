r"""§268 的变异测试（上游 `packages/core/session/tests/scoped.spec.ts` 的
`:83`／`:90`／`:129`）。

模板照 §267 的 `mut_loop_level_tool_order.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片变异只在 `src/Dsh.Session/SessionStore.cs` 的 `FlushAsync` 一个方法内**
（`src/Dsh.Session` 一份 pristine），只跑 `Dsh.Session.Tests.exe`
⇒ `extra` 来源被限定在 `Dsh.Session.Tests` 内。

判据名字（各对应上游一条 `it`）：
  · T1 EMPTY   = AllowsAnOrdinaryFlushWithNoListeners                              (`:83`)
  · T2 PRESENT = ReportsAParticipatingListenerAfterItSucceeds                     (`:90`)
  · T3 STARVE  = DoesNotLetASynchronousFlushFailureStarveLaterListeners           (`:129`)

⚠️ **四层自愈沿用 §261–§267**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次自愈
重跑并另存首次真实输出；`FLAKY` 已知偶发族 ＋ **`c294_names(out)` 按症状族**
识别两种固定串。`extra` 全为偶发才自愈重跑，
**重跑后仍有 extra 如实记、真红抹不掉**。

⚠️ 不打 `if (false)`（`CS0162` 不可达代码，警告即错误）；变异片段不引入新的 `using`。
**构建失败只看退出码**并另存原始输出。⚠️ **警告即错误** ⇒ 不调用监听器时
要用 `_ = callback;` 保住使用点，否则「赋值后未使用」会变成编译错误。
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
}
TEST = REPO / "test" / "Dsh.Session.Tests" / "Dsh.Session.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.Session.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Session.Tests.exe"
STEM = "mut-session-flush"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-pristine")
LOCK = PRISTINE.parent / (STEM + ".lock")
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-run.txt")

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

SESSION_STORE = "SessionStore.cs"
FILES = {
    SESSION_STORE: SOURCES["Dsh.Session"] / SESSION_STORE,
}

T1 = "AllowsAnOrdinaryFlushWithNoListeners"
T2 = "ReportsAParticipatingListenerAfterItSucceeds"
T3 = "DoesNotLetASynchronousFlushFailureStarveLaterListeners"

# §267 收口后的 320 条存量（本片 +3 ⇒ 323）。
TOTAL_FLOOR = 320

UNSTABLE = {}

# ⚠️ 已知冷构建偶发落点（§261–§267 实测，跨工程沿用）；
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

# M1／M6：零监听器的早退分支。
EMPTY_BRANCH = r"""        if (callbacks.Count == 0)
        {
            return false;
        }"""

# M2：FlushAsync 末尾的「有参与者」返回值（带 `// ── 读取` 分隔注释作唯一上下文）。
TAIL_RETURN = r"""        return true;
    }

    // ── 读取 ────────────────────────────────────────────────────────────────"""

# M3：解析与调用用的两个数组（带 FlushEvent 一行作唯一上下文，避开 Announce）。
ARGS_AND_DISPATCH = r"""        var entry = LiveEntryFor(session);
        var resolveArgs = new object?[] { session };
        var invokeArgs = new object?[] { session };
        var callbacks = entry.Dispatch(FlushEvent, DispatchMode.Parallel, resolveArgs);"""

# M4：监听器同步抛错时先收成一条已失败的任务。
FROM_EXCEPTION = r"""            catch (Exception error)
            {
                // 保留监听器抛出的**原值**：flush 是调用方自己的失败边界，
                // 而监听器抛什么它就得看见什么（上游连非 Error 的值也原样透出）。
                slots[index] = Task.FromException(error);
            }"""

# M5：全部跑完之后逐个取回失败原因。
FAULTED_CHECK = r"""            if (slot.IsFaulted)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo"""

# M7：逐个同步调起监听器（带 `var callback` 一行，避免未使用变量警告）。
INVOKE_CALLBACK = r"""            var callback = callbacks[index];
            try
            {
                slots[index] = ToTask(callback(invokeArgs));
            }"""

# M8：遍历所有 slot。
FOREACH_SLOTS = r"""        foreach (var slot in slots)
        {
            if (slot.IsFaulted)"""

MUTATIONS = [
    (
        # 零监听器时返回 true ⇒ T1 的 false 红（T2／T3 都不经过这一支）。
        "M1 零监听器返回 true",
        [(SESSION_STORE, EMPTY_BRANCH,
          r"""        if (callbacks.Count == 0)
        {
            return true;
        }""")],
        [T1],
    ),
    (
        # 末尾返回 false ⇒ T2 的 true 红；T3 抛错走不到这一行 ⇒ 绿得有理。
        "M2 有参与者返回 false",
        [(SESSION_STORE, TAIL_RETURN,
          r"""        return false;
    }

    // ── 读取 ────────────────────────────────────────────────────────────────""")],
        [T2],
    ),
    (
        # 监听器收到 null 而不是 session ⇒ T2／T3 的载荷同一引用红。
        "M3 flush 载荷换成 null",
        [(SESSION_STORE, ARGS_AND_DISPATCH,
          r"""        var entry = LiveEntryFor(session);
        var resolveArgs = new object?[] { session };
        var invokeArgs = new object?[] { null };
        var callbacks = entry.Dispatch(FlushEvent, DispatchMode.Parallel, resolveArgs);""")],
        [T2, T3],
    ),
    (
        # 同步抛错直接冒出 FlushAsync ⇒ 后续监听器根本没被调用，
        # T3 的「没饿死」与「失败原值回给调用方」两格一起红。
        "M4 同步抛错不再收成任务",
        [(SESSION_STORE, FROM_EXCEPTION,
          r"""            catch (Exception error)
            {
                // 保留监听器抛出的**原值**：flush 是调用方自己的失败边界，
                // 而监听器抛什么它就得看见什么（上游连非 Error 的值也原样透出）。
                // ⚠️ 不能写 `throw error;` —— CA2200 在警告即错误的仓里是编译错误；
                // 用 ExceptionDispatchInfo 原样重抛，语义仍是「同步抛错直接冒出」。
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            }""")],
        [T3],
    ),
    (
        # 全部跑完后不再把失败抛回调用方（条件恒假，但不用 `if (false)`）。
        "M5 不再回传监听器失败",
        [(SESSION_STORE, FAULTED_CHECK,
          r"""            if (slot.IsFaulted && slots.Length < 0)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo""")],
        [T3],
    ),
    (
        # 零监听器分支不再早退 ⇒ 空 slots 走完返回 true，T1 红。
        "M6 零监听器分支不再早退",
        [(SESSION_STORE, EMPTY_BRANCH,
          r"""        if (callbacks.Count < 0)
        {
            return false;
        }""")],
        [T1],
    ),
    (
        # 监听器一个都不调用（`_ = callback` 保住使用点，避开 CS0219 警告即错误）。
        "M7 不调用任何 flush 监听器",
        [(SESSION_STORE, INVOKE_CALLBACK,
          r"""            var callback = callbacks[index];
            _ = callback;
            try
            {
                slots[index] = Task.CompletedTask;
            }""")],
        [T2, T3],
    ),
    (
        # 只在零个 slot 上取回失败 ⇒ T3 不抛错给调用方；T2 无失败 ⇒ 绿得有理。
        "M8 不检查任何 slot 失败",
        [(SESSION_STORE, FOREACH_SLOTS,
          r"""        foreach (var slot in slots.Take(0))
        {
            if (slot.IsFaulted)""")],
        [T3],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# 第一轮先留空，按 /tmp/mut268a.log 的 extra 逐条抄录；不删变异、不改宽 expected 去凑。
COLLATERAL = {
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
