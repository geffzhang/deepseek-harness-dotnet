"""§182 的变异测试（B3.4f 第二片：`packages/core/agent` 的注册表本体）。

模板照 §181 那份（`mutate_initiator.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

⚠️ 与 §181 不同的两处，各自都有理由：

1. **快照不止一个文件。** 注册表本体在 `AgentRegistry.cs`，工厂契约在 `AgentFactory.cs`，
   而取消契约那条判据钉的是 `IAgent.Cancel` 的**元数据**——要把它弄红必须同时改
   `AgentContract.cs`（接口）与 `AgentStubs.cs`（唯一的实现者 `TestAgent`），
   只改一边**编译不过**（不是红，是 BUILD-FAILED，那种结局什么都说明不了）。所以快照覆盖
   `src/Dsh.AgentLoop/*.cs` 与 `test/Dsh.AgentLoop.Tests/AgentStubs.cs`。
2. **每个变异都写清"预期红哪几条"。** §176 M2 的教训是"红了七条无关的"，§181 又记了
   "单打绿的两枪"。预期清单让"红对了地方"成为一件可对照的事，而不是看到红就算过。

  M1  过期撤下按 id 删（**诊断变异，预期绿——实测就是绿**）

  ⚠️ M1 为什么预期绿：撤下闭包是**单发**的（`entered` 翻成假就再进不去），所以"第二条同 id 的条目
  后来插进来、再拿旧能力去撤"这条路线上游那份用例**走不到** `DetachEntered`——上游自己把那行
  标成 `v8 ignore next`。也就是说条目身份判定是**防御性护栏**，不是判据；记在这里是为了让
  "`stale detach cannot remove a replacement`"这句名字不至于被读成"有判据在管它"。
  M2  未公告的插入也发销毁
  M3  创建分发期间不推迟撤下（立刻删）
  M4  不写 `Announcing` 标记（撤下不再被推迟）
  M5  撤下时不发成对的销毁边
  M6  创建失败不回滚条目
  M7  重复 id 不拒（后到的覆盖先到的）
  M8  不校验"代理 id ＝ 会话 id"
  M9  `roots()` 按"有运行时 owner"取（反过来）
  M10 `isOwnedBy` 只判"有条目"，不判 owner 是谁
  M11 创建公告改成"发完就走"（不再逐个等待）
  M12 工厂槽在销毁时不清空
  M13 第二个工厂登记不拒
  M14 `announce` 不校验"是不是那一个代理"
  M15 `register` 忽略调用方上下文（`C261` 的判据）
  M16 `setFactory` 忽略调用方上下文（`C261` 的判据）
  M17 `threw` 写成 `rejected`（两种失败合并成一句）
  M18 销毁监听器的失败不再逐条隔离
  M19 取消契约多一个位置参数

实测见脚本末尾的 VERDICT TABLE。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCE = REPO / "src" / "Dsh.AgentLoop"
STUBS = REPO / "test" / "Dsh.AgentLoop.Tests" / "AgentStubs.cs"
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-registry-pristine"
LOCK = PRISTINE.parent / "mut-registry.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-registry-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

REGISTRY = "AgentRegistry.cs"
CONTRACT = "AgentContract.cs"
STUBFILE = "AgentStubs.cs"

FILES = {
    REGISTRY: SOURCE / REGISTRY,
    CONTRACT: SOURCE / CONTRACT,
    STUBFILE: STUBS,
}

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
RESOLVES = "ResolvesTheSameLiveAgentForBothLookupsAndWithdrawsThemWithTheOwner"
EXACT = "RegistersExactEntriesEmitsThePairedLifecycleAndRejectsADuplicateId"
IDENTITIES = "RejectsAnAgentWhoseRegistryAndSessionIdentitiesDiffer"
OWNERSHIP = "TracksRuntimeCreatorOwnershipSeparatelyFromRegistryOrder"
PARTIAL = "RollsBackTheEntryAndPairsAPartiallyDeliveredCreationWhenAListenerThrows"
ASYNC = "RollsBackAnAsynchronousCreationRejectionAndContainsEveryDisposalListenerFailure"
AWAITS = "AwaitsEachCreationListenerBeforeTheNextListenerAndRegistrationCompletion"
SEPARATES = "SeparatesEntryFromAnnouncementAndAStaleDetachCannotRemoveAReplacement"
DEFERS = "DefersADetachRequestedByACreationListenerUntilThatDispatchUnwinds"
REQUIRES = "RequiresAFactoryAndDelegatesThroughTheCallingContext"
PARENT = "KeepsTheRuntimeParentInOptionsSeparatelyFromTheCallerContext"
HMR = "RejectsASecondFactoryAndClearsTheSlotWithItsOwner"
EXACTFACTORY = "DelegatesToTheExactRegisteredFactoryAndLeavesNoGhostInTheSlot"
CANCEL = "ExposesTheClosedTypedCancellationCauseAtTheAgentSeam"

# ── 片段 ────────────────────────────────────────────────────────────────
STALE_GUARD = """        if (!_store.TryGetValue(entry.Id, out var current) || !ReferenceEquals(current, entry))
        {
            return;
        }"""

UNANNOUNCED = """        if (!entry.Announced)
        {
            return;
        }

        EmitDisposed(entry);"""

DEFER_DETACH = """            if (entry.Announcing)
            {
                entry.DetachRequested = true;
                return;
            }

            DetachEntered(entry);"""

ANNOUNCING_FLAG = """        entry.Announcing = true;
        entry.Announced = true;"""

EMIT_DISPOSED = "        EmitDisposed(entry);"

ROLLBACK = """        catch
        {
            detach();
            throw;
        }"""

DUPLICATE_ENTRY = """        if (_store.ContainsKey(id))
        {
            throw new InvalidOperationException($"agent \\"{id}\\" is already registered");
        }
"""

IDENTITY_GUARD = """        if (!id.Equals(sessionId))
        {
            throw new InvalidOperationException(
                $"agent id \\"{id}\\" does not match session id \\"{sessionId}\\"");
        }"""

ROOTS = "        [.. _store.Values.Where(static entry => entry.Owner is null).Select(static entry => entry.Agent)];"

OWNED_BY = """        _store.TryGetValue(id, out var entry) && ReferenceEquals(entry.Owner, owner);"""

SERIAL_ANNOUNCE = """            await _ctx
                .Filtered(entry.Carrier.Admits)
                .SerialAsync(
                    AgentEventNames.Created,
                    new AgentCreatedPayload
                    {
                        Agent = entry.Agent,
                        Source = source,
                        Signal = signal,
                    })
                .ConfigureAwait(false);"""

FACTORY_SLOT = "                    _factory = null;"

DUPLICATE_FACTORY = """                if (_factory is not null)
                {
                    throw new InvalidOperationException("an agent factory is already registered");
                }

"""

ANNOUNCE_IDENTITY = """        if (!_store.TryGetValue(agent.Id, out var entry) || !ReferenceEquals(entry.Agent, agent))"""

REGISTER_CALLER = """        return (caller ?? _ctx).Effect(
            () => new Effect.Deferred(RegisterCoreAsync(agent)),"""

FACTORY_CALLER = """        return (caller ?? _ctx).Effect(
            () =>
            {"""

WARN_THREW = '                Warn(entry, "threw", error);'

CONTAINMENT = """            try
            {
                if (callback([payload]) is Task task)
                {
                    _ = ObserveRejectionAsync(task, entry);
                }
            }
            catch (Exception error)
            {
                Warn(entry, "threw", error);
            }"""

CANCEL_SEAM = "    void Cancel(AgentCancelCause cause, CancelOptions? options = null);"

CANCEL_STUB = "    public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>"

MUTATIONS = [
    (
        "M1 过期撤下按 id 删（诊断）",
        [(REGISTRY, STALE_GUARD, """        if (!_store.ContainsKey(entry.Id))
        {
            return;
        }""")],
        [],
    ),
    (
        "M2 未公告也发销毁",
        [(REGISTRY, UNANNOUNCED, EMIT_DISPOSED)],
        [SEPARATES],
    ),
    (
        "M3 分发期间不推迟撤下",
        [(REGISTRY, DEFER_DETACH, "            DetachEntered(entry);")],
        [DEFERS],
    ),
    (
        "M4 不写 Announcing 标记",
        [(REGISTRY, ANNOUNCING_FLAG, "        entry.Announced = true;")],
        [DEFERS],
    ),
    (
        "M5 撤下不发销毁边",
        [(REGISTRY, EMIT_DISPOSED + "\n", "")],
        [EXACT, PARTIAL, ASYNC, SEPARATES],
    ),
    (
        "M6 创建失败不回滚",
        [(REGISTRY, ROLLBACK, """        catch
        {
            throw;
        }""")],
        [PARTIAL, ASYNC],
    ),
    (
        "M7 重复 id 不拒",
        [(REGISTRY, DUPLICATE_ENTRY, "")],
        [EXACT],
    ),
    (
        "M8 不校验代理/会话身份",
        [(REGISTRY, IDENTITY_GUARD, "        _ = sessionId;")],
        [IDENTITIES],
    ),
    (
        "M9 roots 反过来取",
        [(REGISTRY, ROOTS,
          "        [.. _store.Values.Where(static entry => entry.Owner is not null).Select(static entry => entry.Agent)];")],
        [OWNERSHIP],
    ),
    (
        "M10 isOwnedBy 不看 owner",
        [(REGISTRY, OWNED_BY, """        _store.ContainsKey(id);""")],
        [OWNERSHIP],
    ),
    (
        "M11 创建公告发完就走",
        [(REGISTRY, SERIAL_ANNOUNCE, """            _ctx
                .Filtered(entry.Carrier.Admits)
                .Emit(
                    AgentEventNames.Created,
                    new AgentCreatedPayload
                    {
                        Agent = entry.Agent,
                        Source = source,
                        Signal = signal,
                    });

            // 变异体为了让 `async` 方法仍有 await 而加的；不改变被测语义。
            await Task.Yield();""")],
        [AWAITS, PARTIAL, ASYNC],
    ),
    (
        "M12 工厂槽销毁时不清空",
        [(REGISTRY, FACTORY_SLOT, "                    // _factory = null;")],
        [HMR],
    ),
    (
        "M13 第二个工厂不拒",
        [(REGISTRY, DUPLICATE_FACTORY, "")],
        [HMR],
    ),
    (
        "M14 announce 不校验是不是那一个",
        [(REGISTRY, ANNOUNCE_IDENTITY, """        if (!_store.TryGetValue(agent.Id, out var entry))""")],
        [SEPARATES],
    ),
    (
        "M15 register 忽略调用方上下文",
        [(REGISTRY, REGISTER_CALLER, """        return _ctx.Effect(
            () => new Effect.Deferred(RegisterCoreAsync(agent)),""")],
        [RESOLVES],
    ),
    (
        "M16 setFactory 忽略调用方上下文",
        [(REGISTRY, FACTORY_CALLER, """        return _ctx.Effect(
            () =>
            {""")],
        [HMR],
    ),
    (
        "M17 threw 写成 rejected",
        [(REGISTRY, WARN_THREW, '                Warn(entry, "rejected", error);')],
        [ASYNC],
    ),
    (
        "M18 销毁失败不再逐条隔离",
        [(REGISTRY, CONTAINMENT, """            if (callback([payload]) is Task task)
            {
                _ = ObserveRejectionAsync(task, entry);
            }""")],
        [ASYNC],
    ),
    (
        "M19 取消契约多一个位置参数",
        [
            (CONTRACT, CANCEL_SEAM,
             "    void Cancel(AgentCancelCause cause, CancelOptions? options = null, bool force = false);"),
            (STUBFILE, CANCEL_STUB,
             "    public void Cancel(AgentCancelCause cause, CancelOptions? options = null, bool force = false) =>"),
        ],
        [CANCEL],
    ),
]


def run(cmd, timeout=600, cwd=None):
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
    for path in SOURCE.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)
    shutil.copy2(STUBS, PRISTINE / (STUBFILE + ".stub"))


def restore():
    for path in SOURCE.glob("*.cs"):
        target = PRISTINE / path.name
        shutil.copyfile(target, path)
        os.utime(path, None)
    shutil.copyfile(PRISTINE / (STUBFILE + ".stub"), STUBS)
    os.utime(STUBS, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.endswith("[FAIL]"):
            names.append(stripped.split()[0].split("(")[0].split(".")[-1])
    return sorted(set(names))


def summary(output):
    # ⚠️ 直接跑测试 exe 得到的汇总行是**英文**的（`Total: 92, Errors: 0, Failed: 0, Skipped: 0,
    # Not Run: 0`），只有 `dotnet test` 才打中文那句。两条都要认——第一版只认中文，
    # 于是绿的基线被判成红的（`BASELINE IS RED -- aborting`，而下面那行写着 `Failed: 0`）。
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
    print(f"pristine snapshot: {len(list(PRISTINE.iterdir()))} files", flush=True)

    # 先确认基线是绿的：否则后面每一格的红都不可信。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    base = summary(out)
    print(f"BASELINE TEST: {base or '<no summary line>'}", flush=True)
    if code != 0 or base is None:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4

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

        code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        reds = failed_tests(out)
        state = "RED" if code != 0 or reds else "GREEN"
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        print(
            f"{label}: {state} | failed={reds} | missed={missed} | extra={extra}",
            flush=True,
        )
        verdicts.append((label, state, reds, expected))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    print(f"RESTORE TEST: {summary(out) or '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds, expected in verdicts:
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        print(f"{state:12s} {label} | missed={missed} extra={extra}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
