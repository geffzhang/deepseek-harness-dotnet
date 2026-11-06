r"""§269 的变异测试（上游 `packages/core/session/tests/scoped.spec.ts` 的
`:30`／`:52`／`:64`，`describe('session dispatch carriers')` 整族三条）。

模板照 §268 的 `mut_session_flush.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片跨两个工程**：`src/Dsh.Session/SessionStore.cs`（`Enter`／`Announce`／
`EmitDisposed`／`SessionEntry.Dispatch`／`ResolveEventCallbacks`）与
`src/Dsh.Scope/ScopedCarrier.cs`（`Admits`）。按 §261 的教训
**按子目录各存一份 pristine**，逐目录逐文件回写；只跑 `Dsh.Session.Tests.exe`
⇒ `extra` 来源被限定在 `Dsh.Session.Tests` 内。

判据名字（各对应上游一条 `it`）：
  · T1 SCOPED = AScopedSessionDispatchesItsEventsInThatScope                      (`:30`)
  · T2 BARE   = ABareSessionDispatchesSubjectLess                                (`:52`)
  · T3 PAIRED = DisposalReusesTheCapturedOwnerCarrier                            (`:64`)

⚠️ **四层自愈沿用 §261–§268**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次自愈
重跑并另存首次真实输出；`FLAKY` 已知偶发族 ＋ **`c294_names(out)` 按症状族**
识别两种固定串。`extra` 全为偶发才自愈重跑，
**重跑后仍有 extra 如实记、真红抹不掉**。

⚠️ 判别性由 **M1（只红 T1）／M2（只红 T2）／M3（只红 T3）** 三条窄变异独立证明；
M4–M8 是同一因的宽落点，如实记 `expected`、**不冒充判别性证明**。
⚠️ **M6 第一版（`EmitCtx = _ctx`）全绿得有理**：`EventService.Dispatch` 从
`_hooks` 全局表收集监听器、只按 `dispatchContext?.EventFilter` 筛，
而 `Filtered` 造出的子上下文无论挂在 root 还是 scope.Ctx 都带**同一个**
`Carrier.Admits` ⇒ 监听器集合逐位相同、这一刻没有落差。按 §252 **换变异落点**
（改成「载体键取自调用方而不是存储」，正是上游 `scopeOf(this.ctx)` 的语义），
不补夹具、不量身制造红。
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
STEM = "mut-session-dispatch-carriers"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-pristine")
LOCK = PRISTINE.parent / (STEM + ".lock")
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-run.txt")

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

SESSION_STORE = "SessionStore.cs"
SCOPED_CARRIER = "ScopedCarrier.cs"
FILES = {
    SESSION_STORE: SOURCES["Dsh.Session"] / SESSION_STORE,
    SCOPED_CARRIER: SOURCES["Dsh.Scope"] / SCOPED_CARRIER,
}

T1 = "AScopedSessionDispatchesItsEventsInThatScope"
T2 = "ABareSessionDispatchesSubjectLess"
T3 = "DisposalReusesTheCapturedOwnerCarrier"

# §268 收口后的 323 条存量（本片 +3 ⇒ 326）。
TOTAL_FLOOR = 323

UNSTABLE = {}

# ⚠️ 已知冷构建偶发落点（§261–§268 实测，跨工程沿用）；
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

# M1：Announce 的创建公告（用 CreatedEvent 一行作唯一上下文）。
ANNOUNCE_CREATED = r"""            var callbacks = entry.Dispatch(CreatedEvent, DispatchMode.Emit, resolveArgs);"""

# M2／M8：ScopedCarrier.Admits 的准入规则（两段各自带唯一上下文）。
ADMITS_GLOBAL = r"""        var tag = ScopeGraph.Of(listenerContext);
        if (tag is null)
        {
            return true;
        }

        for (var cursor = Key; cursor is not null; cursor = ScopeGraph.ParentOf(cursor))"""

ADMITS_MATCH = r"""        for (var cursor = Key; cursor is not null; cursor = ScopeGraph.ParentOf(cursor))
        {
            if (ReferenceEquals(cursor, tag))
            {
                return true;
            }"""

# M3：EmitDisposed 的成对销毁边（用 DisposedEvent 一行作唯一上下文）。
EMIT_DISPOSED = r"""            var callbacks = entry.Dispatch(DisposedEvent, DispatchMode.Emit, resolveArgs);"""

# M4：Enter 捕获 carrier 的那一行。
ENTER_CARRIER = r"""        var carrier = ScopedCarrier.Target(session, ScopeGraph.Of(_ctx));"""

# M5：SessionEntry.Dispatch —— 所有判据共用的那一格（宽变异）。
ENTRY_DISPATCH = r"""            EmitCtx.Filtered(Carrier.Admits).ResolveListeners(mode, name, resolveArgs);"""

# M7：ResolveEventCallbacks 的 session/event 解析。
RESOLVE_EVENT = r"""            var callbacks = Dispatch(EventEvent, DispatchMode.Emit, resolveArgs);"""

MUTATIONS = [
    (
        # 创建公告丢掉 carrier 过滤 ⇒ other-created 混进 heard，只 T1 红
        # （T2／T3 都不挂 session/created 监听器）。
        "M1 创建公告不再按载体过滤",
        [(SESSION_STORE, ANNOUNCE_CREATED,
          r"""            var callbacks = entry.EmitCtx.ResolveListeners(DispatchMode.Emit, CreatedEvent, resolveArgs);""")],
        [T1],
    ),
    (
        # 无键 carrier 也放行打了标的监听器 ⇒ 裸会话被 owner 听见，只 T2 红
        # （T1／T3 的 carrier 都带 owner 键，走不到新分支的后果）。
        "M2 无主体载体也放行作用域监听器",
        [(SCOPED_CARRIER, ADMITS_GLOBAL,
          r"""        var tag = ScopeGraph.Of(listenerContext);
        if (tag is null)
        {
            return true;
        }

        if (Key is null)
        {
            return true;
        }

        for (var cursor = Key; cursor is not null; cursor = ScopeGraph.ParentOf(cursor))""")],
        [T2],
    ),
    (
        # 销毁边重新现算 carrier（用 emitCtx 的 scope，即 null）而不是复用
        # Enter 捕获的那一个 ⇒ owner 收不到，只 T3 红（T1／T2 都不 detach）。
        "M3 销毁通知重新现算载体",
        [(SESSION_STORE, EMIT_DISPOSED,
          r"""            var callbacks = entry.EmitCtx
                .Filtered(ScopedCarrier.Target(entry.Session, ScopeGraph.Of(entry.EmitCtx)).Admits)
                .ResolveListeners(DispatchMode.Emit, DisposedEvent, resolveArgs);""")],
        [T3],
    ),
    (
        # 进存储时把 carrier 的键抹成 null ⇒ owner 的 created／event／disposed
        # 全收不到；T2 的 carrier 本来就无键 ⇒ 绿得有理。
        "M4 进存储时丢弃作用域键",
        [(SESSION_STORE, ENTER_CARRIER,
          r"""        var carrier = ScopedCarrier.Target(session, null);""")],
        [T1, T3],
    ),
    (
        # 宽变异：整个 SessionEntry.Dispatch 不再按 carrier 过滤 ⇒ 三条的
        # 「别的 scope 收不到」同时失效。只作为同因落点，不冒充判别性证明。
        "M5 全部分发都不再按载体过滤",
        [(SESSION_STORE, ENTRY_DISPATCH,
          r"""            EmitCtx.ResolveListeners(mode, name, resolveArgs);""")],
        [T1, T2, T3],
    ),
    (
        # 把载体键改成从调用方取（上游是 `scopeOf(this.ctx)`，不是 `scopeOf(caller)`）：
        # T1／T3 的 caller 是无作用域的 root ⇒ carrier 掉键，owner 收不到；
        # T2 的 caller 就是 _ctx ⇒ 绿得有理。与 M4 同一个因、另一条接缝。
        "M6 载体键取自调用方而不是存储",
        [(SESSION_STORE, ENTER_CARRIER,
          r"""        var carrier = ScopedCarrier.Target(session, ScopeGraph.Of(caller ?? _ctx));""")],
        [T1, T3],
    ),
    (
        # 追加事件的解析丢掉 carrier ⇒ other／owner 各自多一条 turn/start；
        # T3 不追加事件 ⇒ 绿得有理。
        "M7 追加事件的解析不再按载体过滤",
        [(SESSION_STORE, RESOLVE_EVENT,
          r"""            var callbacks = EmitCtx.ResolveListeners(DispatchMode.Emit, EventEvent, resolveArgs);""")],
        [T1, T2],
    ),
    (
        # 准入判定方向反转 ⇒ owner 被拒、other 反而收到；T2 的 Key 是 null，
        # 循环本就不执行 ⇒ 绿得有理。
        "M8 准入判定的相等条件反转",
        [(SCOPED_CARRIER, ADMITS_MATCH,
          r"""        for (var cursor = Key; cursor is not null; cursor = ScopeGraph.ParentOf(cursor))
        {
            if (!ReferenceEquals(cursor, tag))
            {
                return true;
            }""")],
        [T1, T3],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# 第一轮先留空，按 /tmp/mut269a.log 的 extra 逐条抄录；不删变异、不改宽 expected 去凑。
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
