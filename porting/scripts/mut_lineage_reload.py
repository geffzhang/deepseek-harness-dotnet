r"""§250 的变异测试（上游 `resume.spec.ts` 的 `:908`／`:1044`）。

模板照 §249 的 `mut_early_factory.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份、脚本末尾从 pristine 还原并重建。

**跨三个工程**：变异落在 `src/Dsh.AgentLoop/`（`AgentLoop.cs`／`ReactLoopAgent.cs`）、
`src/Dsh.Session/`（`Session.cs`／`SessionStore.cs`）与格式目录那边（不改）；
判据全在 `test/Dsh.AgentLoop.Tests/ResumeLineageAndReloadTests.cs`。
`dotnet build <test.csproj> --no-incremental` 会沿 ProjectReference 重建后端
并把 DLL copy 进测试输出目录 ⇒ 跑的那个 exe 看得见变异（§244 记的跨子目录问题）。

判据名字（ResumeLineageAndReloadTests，各对应上游一条 `it`）：
  · T1 LINEAGE = ResumeOfAForkedSessionPreservesLineageSeedBoundaryAndDelegationDepth  (`:908`)
  · T2 RELOAD  = ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering     (`:1044`)

⚠️ **判别性设计（两条各红各的格子，没有一条靠别人兜底）**：
  · T1 判"第一次装载写进物理头的 fork 血缘，第二次装载原样认不认得"——
    四格头字段 ＋ 一格 `inheritedEventCount`。五格分布在两个接缝：
    `SessionStore.BuildHeader`（create 时把 meta 写进头）与 `AgentLoop` 恢复核心的
    `RestoredSessionOptions.InheritedEventCount`（从持久化头读回边界）。
  · T2 判"恢复出来的历史与回合编号能不能接着走"——历史长度、恢复边界标记、
    `FirstLiveSeq`、派生消息、第二个回合之后的序号连续与 `[1, 2]`。
    落点分布在 `Session` 构造（恢复边界与 FirstLiveSeq）与
    `ReactLoopAgent.LastTurnOf`（恢复后上一个回合号）。

⚠️ **上游注释点名的那道缝是 M1**：`:908` 明写 "seedLength must come from the
PERSISTED header, not from the resume seed length (which is the whole stored log,
not the original boundary)"。本仓那一行正是
`InheritedEventCount = handle.InheritedEventCount`；把它在 **seeded 那一支**改成
`new SessionLogOffset(seed.Count)` ⇒ T1 的第四格当场红。

⚠️ **第一轮实测的三条教训**：
  · **M1 无条件替换是宽变异**（15 条既有恢复判据全红）：`RestoredSessionOptions`
    是**所有**恢复会话共用的那一行，普通恢复会话 `IsSeeded = false`、边界本该是 0，
    取成整份日志长度当场违反 `unseeded session inherited event count must be 0`。
    ⇒ 收窄成"只在 `handle.Header.IsSeeded` 时取错"，只碰 fork 恢复这条路。
  · **M5／M7 的 extra 都是同一个因**（恢复边界不补／回合号从 1 起重来）⇒
    写进 `expected` 并注明，不改判据。
  · **M7 是宽变异 ⇒ `RED-BUT-COLLATERAL`**：`LastTurnOf` 是所有代理开新回合时
    读"上一个回合号"的唯一入口，不是恢复专用 ⇒ 12 个落点一起红。
    **它不证明 T2 的判别性**；T2 的判别性由 M6（窄、只红 T2）独立证明。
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
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-lineage-reload-pristine"
LOCK = PRISTINE.parent / "mut-lineage-reload.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-lineage-reload-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

AGENT_LOOP = "AgentLoop.cs"
REACT_AGENT = "ReactLoopAgent.cs"
SESSION = "Session.cs"
SESSION_STORE = "SessionStore.cs"
FILES = {
    AGENT_LOOP: SOURCES["Dsh.AgentLoop"] / AGENT_LOOP,
    REACT_AGENT: SOURCES["Dsh.AgentLoop"] / REACT_AGENT,
    SESSION: SOURCES["Dsh.Session"] / SESSION,
    SESSION_STORE: SOURCES["Dsh.Session"] / SESSION_STORE,
}

# ── 本片两条 ──────────────────────────────────────────────────────────────
LINEAGE = "ResumeOfAForkedSessionPreservesLineageSeedBoundaryAndDelegationDepth"
RELOAD = "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering"

# 整个测试工程的规模下限：AgentLoop 331 条存量 + 本片 2 条。
TOTAL_FLOOR = 331

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：恢复时把继承边界取成"整份存量日志的长度"——上游注释点名的那个错。
RESTORED_BOUNDARY = """                        InheritedEventCount = handle.InheritedEventCount,"""

# M2：BuildHeader 丢掉 fork 血缘。
HEADER_PARENT = """        return header with
        {
            Cwd = meta.Cwd,
            ParentSession = meta.ParentSession,"""

# M3：BuildHeader 丢掉委派深度（递归预算）。
HEADER_DEPTH = """            IsSubagentOrigin = meta.IsSubagentOrigin,
            DelegationDepth = meta.DelegationDepth,"""

# M4：恢复时不补那条恢复边界标记（Session 构造的 else-if 分支）。
RESTORE_BOUNDARY_MARKER = """        else if (seed is not null
            && !(!restore && Header.IsSeeded)
            && (_log.Count == 0 || _log[^1] is not SessionEndSeedEvent))
        {
            Append(new SessionEndSeedEvent());
        }"""

# M5：FirstLiveSeq 取成 0（构造期种子长度不算数）。
FIRST_LIVE_SEQ = """        FirstLiveSeq = new SessionLogOffset(_log.Count);"""

# M6：恢复后"上一个回合号"读不到 ⇒ 第二个回合从 1 重来。
LAST_TURN_OF = """            return 0;
        }

        return lastTurn;
    }
}"""

# M7：恢复时不读持久化头，改成现造一个（丢掉 cwd／血缘／深度／isSeeded）。
RESTORED_META = """                        Seed = seed,
                        Meta = handle.Header,"""

MUTATIONS = [
    (
        # ⚠️ 上游 :908 注释点名的那道缝：边界必须来自**持久化头**，不能取恢复种子的长度。
        # 第一次装载写进头的边界是 2（两条种子），而恢复时读回来的整份日志是
        # 3 条（两条种子 ＋ 一条 inherited end-seed）⇒ T1 第四格当场红。
        # ⚠️ **第一轮实测：无条件替换是宽变异**（15 条既有恢复判据全红），
        # 因为 `RestoredSessionOptions` 是**所有**恢复会话共用的那一行——
        # 普通恢复会话的 `IsSeeded = false`，边界本该是 0，取成整份日志长度
        # 会当场违反 `unseeded session inherited event count must be 0`。
        # 收窄成"只在 seeded 那一支取错" ⇒ 只碰 fork 恢复这条路。
        # 这正是 §245 那条「判别性要求变异窄到只碰一条路」的又一次实例。
        "M1 继承边界取成整份恢复日志的长度",
        [(AGENT_LOOP, RESTORED_BOUNDARY,
          """                        InheritedEventCount = handle.Header.IsSeeded
                            ? new SessionLogOffset(seed.Count)
                            : handle.InheritedEventCount,""")],
        [LINEAGE],
    ),
    (
        # fork 血缘不写进头：T1 第一格红。窄变异——只有本片 T1 判 ParentSession。
        "M2 建头时丢掉 parentSession",
        [(SESSION_STORE, HEADER_PARENT, """        return header with
        {
            Cwd = meta.Cwd,
            ParentSession = null,""")],
        [LINEAGE],
    ),
    (
        # 委派深度不写进头：T1 第五格红。上游注释："a dropped depth would let
        # a resumed child delegate as if it were top-level"。
        "M3 建头时丢掉 delegationDepth",
        [(SESSION_STORE, HEADER_DEPTH, """            IsSubagentOrigin = meta.IsSubagentOrigin,
            DelegationDepth = null,""")],
        [LINEAGE],
    ),
    (
        # 恢复时丢掉持久化头，改成现造一个：T1 的四格头字段全红。
        # ⚠️ 这个变异比 M2／M3 宽（一个因、四个落点），但它钉的是"头从盘上来"
        # 这件事本身——M2／M3 只钉"某一格有没有写进去"。
        "M4 恢复时不读持久化头",
        [(AGENT_LOOP, RESTORED_META, """                        Seed = seed,
                        Meta = new SessionHeader
                        {
                            Id = id,
                            CreatedAt = handle.Header.CreatedAt,
                            IsSeeded = handle.Header.IsSeeded,
                        },""")],
        [LINEAGE],
    ),
    (
        # 恢复时不补那条恢复边界标记：T2 的第三格（events1.Count + 1）与
        # 第五格（末位是 session/end-seed）当场红。
        "M5 恢复时不补 end-seed 边界",
        [(SESSION, RESTORE_BOUNDARY_MARKER, """        else if (seed is not null
            && !restore
            && !(!restore && Header.IsSeeded)
            && (_log.Count == 0 || _log[^1] is not SessionEndSeedEvent))
        {
            Append(new SessionEndSeedEvent());
        }""")],
        # ⚠️ **同一个因、六个落点**：这一条改的是"恢复会话末尾不补 end-seed 边界"，
        # 凡是判"恢复后日志末位是恢复边界／修复后缀耐久"的判据都吃这一口 ⇒
        #   · T2（本片）—— `events1.Count + 1` 与末位 type。
        #   · `AResumedSessionStoresItsRepairSuffixDurablyBeforePublication`
        #   · `ResumeAppendsInterruptedTurnClosersDurablyThroughTheHandle`
        #   · `ResumeAwaitsSetupWhileUnpublishedThenPublishesInOrder`
        #   · `ResumeClosesAnInterruptedToolCallDurably`
        #   · `ResumeOverATornPhysicalTailContinuesFromTheCommittedPrefix`
        # 五条既有的都是**同一个因**（恢复边界不补）⇒ 写进 `expected` 并注明，不改判据。
        [RELOAD,
         "AResumedSessionStoresItsRepairSuffixDurablyBeforePublication",
         "ResumeAppendsInterruptedTurnClosersDurablyThroughTheHandle",
         "ResumeAwaitsSetupWhileUnpublishedThenPublishesInOrder",
         "ResumeClosesAnInterruptedToolCallDurably",
         "ResumeOverATornPhysicalTailContinuesFromTheCommittedPrefix"],
    ),
    (
        # FirstLiveSeq 取成 0：T2 第四格红。
        # ⚠️ 宽变异（所有会话都经过这一行），预计带出既有判据的 collateral。
        "M6 FirstLiveSeq 取成 0",
        [(SESSION, FIRST_LIVE_SEQ, """        FirstLiveSeq = SessionLogOffset.Zero;""")],
        [RELOAD],
    ),
    (
        # 恢复后"上一个回合号"读不到 ⇒ 第二个回合从 1 重来 ⇒ T2 的 [1, 2] 红。
        # 落点在 `LastTurnOf` 的兜底分支；只把兜底值从 0 改成 1 太弱
        # （既有判据可能也在用它），这里直接让读投影永远失败 ⇒ 恒走兜底。
        "M7 恢复后读不到上一个回合号",
        [(REACT_AGENT, LAST_TURN_OF, """            return 0;
        }

        return 1;
    }
}""")],
        # ⚠️ **宽变异 ⇒ RED-BUT-COLLATERAL，如实记**：`LastTurnOf` 是**所有**代理
        # 开新回合时读"上一个回合号"的唯一入口，不是恢复专用的那一格。
        # 把它钳成 1 ⇒ 凡是"跑过两个以上回合"的判据，回合号全从 1 重来 ⇒
        # 12 个落点一起红（本片 T2 ＋ 11 条既有）。**同一个因**，写进 `expected` 并注明：
        #   · T2（本片）—— 第二个回合的 `[1, 2]`。
        #   · `AgentCreatedFiresStartupForCreateAndResumeForResume`
        #   · `ClearsAPreviousCapacityWhenTheNextRouteAdvertisesNone`
        #   · `LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses`
        #   · `LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne`
        #   · `PreservesAnExplicitAgentMaxTokensAcrossAProviderSwitch`
        #   · `RecordsASecondCapacityWhenTheRouteChanges`
        #   · `RematerializesTheAdapterMaxTokensAfterAProviderSwitch`
        #   · `ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader`
        #   · `RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader`
        #   · `StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne`
        #   · `SupportsPerTurnEffortChangesAndRestoresTheEffectiveValue`
        # ⚠️ 这一条**不证明 T2 的判别性**（挂在"所有判据都经过"的那一格上，
        # §245 那条纪律）；T2 的判别性由 M6（窄、只红 T2）独立证明。
        [RELOAD,
         "AgentCreatedFiresStartupForCreateAndResumeForResume",
         "ClearsAPreviousCapacityWhenTheNextRouteAdvertisesNone",
         "LetsEachFailedRequestReturnARetryActionBeforeItsTurnCloses",
         "LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne",
         "PreservesAnExplicitAgentMaxTokensAcrossAProviderSwitch",
         "RecordsASecondCapacityWhenTheRouteChanges",
         "RematerializesTheAdapterMaxTokensAfterAProviderSwitch",
         "ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader",
         "RetainsTheSeriesDeclarationWhenTheRequestAlsoChangesItsHeader",
         "StartsANewSeriesOnlyWhenTheAdmittedStepAsksForOne",
         "SupportsPerTurnEffortChangesAndRestoresTheEffectiveValue"],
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
        (OUT.parent / f"mut-lineage-reload-{label.split()[0]}.txt").write_text(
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
