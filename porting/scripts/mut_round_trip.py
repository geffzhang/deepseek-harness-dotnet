r"""§246 的变异测试（`agent-loop/tests/resume.spec.ts` 的恢复往返：`:581`／`:599`／`:683`）。

模板照 §245 那份（`mut_resume_setup.py`），硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental` 重建、
跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出另存一份、
脚本末尾从 pristine 还原并重建。

⚠️ 变异跨两个工程（`src/Dsh.AgentLoop` 与 `src/Dsh.Session`）：M6 动 `Session.cs`
里 end-seed 的守卫，M7 动 `SessionStore.cs` 里头部 cwd 的构造。
`dotnet build Dsh.AgentLoop.Tests.csproj` 会沿 ProjectReference 重建 `Dsh.Session`
并把新 DLL copy 进测试输出目录，跑的 exe 才看得见变异。

判据名字：
  · T1 NOCWD  = ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader
  · T2 SOURCE = AgentCreatedFiresStartupForCreateAndResumeForResume
  · T3 SUFFIX = AResumedSessionStoresItsRepairSuffixDurablyBeforePublication

⚠️ **T3 是这一片最值钱的一条**：§243／§245 两次 M6 绿都因为「本片三条一条都不读盘」，
只删 `AppendUnstoredSuffixAsync` 的一处写、通用装配那处会兜住。T3 按上游三次读回
物理日志，M4（后缀不写句柄）／M5（游标不推进 ⇒ 重复补一遍）／M6（守卫恒真 ⇒ 第二次
恢复再补一条）都应当在这里红。

⚠️ **M8 预期 GREEN 是有理由的控制**：它改的是 `AgentLoop.CreateAsync`（简易入口
`prepared.Publish(...)`），而本片两条 create 走的是注册表 → `CreateAgentCoreAsync` 的
`SessionStartSource.Startup,`。两条路不在同一处。写清是「此入口没有起点判据」，
不是「起点不重要」。

⚠️ **M7 的「预期红」被实测推翻，绿得有理**：`SessionStore.BuildHeader` 里的
`Cwd = meta.Cwd` 只在 **create** 路径上跑，而且不带 meta 时 `if (meta is null) return header;`
提前返回；恢复走的是 `Session.FromRestore`，直接用 `restored.Meta`，
**根本不经过 `BuildHeader`**。⇒「改了 cwd 的构造却没红」不是判据没牙齿，是那一格不在
恢复路上。补 M9 从 `Session` 的恢复头校验那一层注入同一个错，才把第二个接缝钉住。
**先证伪"变异落在被判路径上"，再判"判据没牙齿"。**

⚠️ **M6 实测比预想窄**：把 end-seed 守卫改成恒真，只有 T3 红。§243／§244 的播种日志
在构造时本来就不以 end-seed 收尾，补与不补都是一条；只有 T3 的**第二次恢复**
（读回来的日志已经以 end-seed 收尾）才看得出重复。⇒ "上游没判过的那一半"恰好是
「第二次」。别把预期里的宽变异硬记成 collateral。

⚠️ **M4 的 extra 是夹具后果，不是别的缺陷**：`RollbackCloseTests` 那两条把故障
注入挂在 `AppendAsync` 上，不调用 append 就没有异常可抛（`Assert.Throws: No exception
was thrown`）。⚠️ **§248 起随夹具变了形**：T1／T2（`:581`／`:599`）换回**真回合**后
（`C368` 已由 §247 修复），M4 的这两条 collateral **消失**——真回合用自己的正常追加
物化日志，不再经过 `AppendUnstoredSuffixAsync`；而 M5 反而**多出**这两条——第二段
恢复真的走修复后缀，游标不推进 ⇒ 重复后缀贴旧游标 ⇒ `append seq mismatch` ⇒
恢复失败 ⇒ 公告缺失。同一个因、落点从 M4 挪到 M5，**按实测重写 expected**，
别拿 §246 的名单硬套。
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
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-round-trip-pristine"
LOCK = PRISTINE.parent / "mut-round-trip.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-round-trip-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

LOOP = "AgentLoop.cs"
SESSION = "Session.cs"
STORE = "SessionStore.cs"
FILES = {
    LOOP: SOURCES["Dsh.AgentLoop"] / LOOP,
    SESSION: SOURCES["Dsh.Session"] / SESSION,
    STORE: SOURCES["Dsh.Session"] / STORE,
}

# ── 本片三条 ──────────────────────────────────────────────────────────────
NOCWD = "ResumeOfANoCwdSessionKeepsAnUndefinedCwdHeader"
SOURCE = "AgentCreatedFiresStartupForCreateAndResumeForResume"
SUFFIX = "AResumedSessionStoresItsRepairSuffixDurablyBeforePublication"

# §245 的 `:621`（它补了 Source == Resume 那一格）
ORDER_245 = "ResumeAwaitsSetupWhileUnpublishedThenPublishesInOrder"
# §244 的 `:572`（create 侧的 cwd 未定义）与 `:543`（盘上 type@seq）
CREATE_NOCWD_244 = "CreateAgentWorksWithoutMetaNoCwd"
TORN_244 = "ResumeOverATornPhysicalTailContinuesFromTheCommittedPrefix"
# §243 的两条耐久判据
DURABLE_243 = "ResumeAppendsInterruptedTurnClosersDurablyThroughTheHandle"
TOOL_243 = "ResumeClosesAnInterruptedToolCallDurably"

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────
RESUME_META = """                        Meta = handle.Header,"""
CREATE_SOURCE = """            SessionStartSource.Startup,"""
RESUME_SOURCE = """                SessionStartSource.Resume,"""
SIMPLE_CREATE = """                return await prepared.Publish(SessionStartSource.Startup).ConfigureAwait(false);"""
SUFFIX_APPEND = """            await stored.Handle.AppendAsync(suffix).ConfigureAwait(false);"""
STORED_COUNT = """        stored.StoredCount += suffix.Count;"""
END_SEED_GUARD = """            && (_log.Count == 0 || _log[^1] is not SessionEndSeedEvent))"""
STORE_CWD = """            Cwd = meta.Cwd,"""
RESTORE_HEADER = """            ? SessionHeaderRules.Validate(id, header!)"""

MUTATIONS = [
    (
        # 恢复读到的头没带 cwd 就顺手补一个：T1 的 toBeUndefined() 当场红。
        # 窄变异 —— create 路径完全不动，§244 的 :572 仍绿。
        "M1 恢复时给没 cwd 的头塞默认 cwd",
        [(LOOP, RESUME_META,
          """                        Meta = handle.Header with { Cwd = handle.Header.Cwd ?? "/w" },""")],
        [NOCWD],
    ),
    (
        # 注册表 create 的那一路公告成 Resume：T2 第一段 toEqual(['startup']) 红。
        "M2 注册表 create 公告成 Resume",
        [(LOOP, CREATE_SOURCE, """            SessionStartSource.Resume,""")],
        [SOURCE],
    ),
    (
        # 恢复公告成 Startup：T2 第二段 toEqual(['resume']) 红；
        # §245 的 :621 补的那格 Source == Resume 也一起红。
        "M3 恢复公告成 Startup",
        [(LOOP, RESUME_SOURCE, """                SessionStartSource.Startup,""")],
        [SOURCE, ORDER_245],
    ),
    (
        # 后缀只留在内存、不写回句柄：T3 第一次读盘就只剩两条。
        # ⚠️ 宽变异：AppendUnstoredSuffixAsync 是三处共用的提交点，
        # §243／§244 的盘上判据会一起红，全部写进 expected。
        # ⚠️ §248 实测收窄：T1／T2 换回真回合后不再红——真回合用自己的
        # 正常追加物化日志，不再经过后缀写（Seed 时代它们靠这条物化）。
        "M4 后缀不写回句柄（宽：只留内存）",
        [(LOOP, SUFFIX_APPEND, """            await Task.CompletedTask.ConfigureAwait(false);""")],
        [
            SUFFIX, DURABLE_243, TOOL_243, TORN_244,
            # ⚠️ 同一个因的两个夹具落点（见文件头注）：两条把故障注入挂在
            # AppendAsync 上（§248 收窄：Seed 时代另有 T1／T2 两个落点，已不再红）。
            "ASeedAppendFailureClosesTheFreshWriteHandleAndRethrows",
            "ASeedAppendFailureSwallowsARejectingClose",
        ],
    ),
    (
        # 游标不推进 ⇒ SetupAndPublishAsync 里第二次调用把同一批后缀再写一遍。
        # T3 的三次读回都多一条 end-seed。
        # ⚠️ §248 实测加宽：T1／T2 的第二段是**恢复**，真回合日志（11+ 条）
        # 恢复时真的走修复后缀；游标不推进 ⇒ 重复的后缀贴在旧游标上
        # ⇒ `append seq mismatch` ⇒ 恢复失败 ⇒ 公告缺失／头读不到。
        # Seed 时代这两条不在被判路径上（日志只有两条、不触发这条 mismatch）。
        "M5 后缀游标不推进（重复补一遍）",
        [(LOOP, STORED_COUNT, """        stored.StoredCount += 0;""")],
        [SUFFIX, DURABLE_243, TOOL_243, TORN_244, NOCWD, SOURCE],
    ),
    (
        # end-seed 守卫恒真 ⇒ 第二次恢复在已经以 end-seed 收尾的日志后再补一条。
        # ⚠️ 实测**窄**：§243／§244 的播种日志构造时本来就不以 end-seed 收尾，
        # 补与不补都是一条；只有 T3 的第二次恢复看得出重复。第一版把它们写进
        # expected ⇒ missed 三条，已按实测收窄。
        "M6 恢复时无条件再补一条 end-seed（实测窄：只有第二次恢复会露）",
        [(SESSION, END_SEED_GUARD, """            && true)""")],
        [SUFFIX],
    ),
    (
        # ⚠️ 第一版预期红，实测 GREEN（见文件头注）：BuildHeader 只在 create 路径上跑，
        # 且不带 meta 时提前返回；恢复的头是 Session.FromRestore 直接吃 restored.Meta。
        # ⇒ 这条赋值不在被判路径上。保留这条绿作为「接缝在哪一层」的证据。
        "M7 给 BuildHeader 的 cwd 塞默认值（实测绿：不在恢复路上）",
        [(STORE, STORE_CWD, """            Cwd = meta.Cwd ?? "/w",""")],
        [],
    ),
    (
        # 简易 create 入口（AgentLoop.CreateAsync）不在本片两条 create 走的路线上。
        # 预期 GREEN：全仓没有判据钉这一路的起点，本片也不假装钉过。
        "M8 简易 create 入口公告成 Resume（预期绿：不是本片那条路）",
        [(LOOP, SIMPLE_CREATE,
          """                return await prepared.Publish(SessionStartSource.Resume).ConfigureAwait(false);""")],
        [],
    ),
    (
        # M7 证明 BuildHeader 不在恢复路上；这一条改的是**恢复头校验之前**那一层，
        # 与 M1（AgentLoop 里给 RestoredSessionOptions.Meta 塞默认值）是同一个错的
        # 两个接缝。两处都该被 T1 打红 ⇒ cwd 不是只在一处守着。
        "M9 恢复头校验前先塞默认 cwd（第二个接缝）",
        [(SESSION, RESTORE_HEADER,
          """            ? SessionHeaderRules.Validate(id, (header! with { Cwd = header!.Cwd ?? "/w" }))""")],
        [NOCWD],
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
        (OUT.parent / f"mut-round-trip-{label.split()[0]}.txt").write_text(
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
    for label, state, reds, expected in verdicts:
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        print(f"{label}: {state}", flush=True)
        print(f"    expected={expected}", flush=True)
        print(f"    missed={missed} extra={extra}", flush=True)

    reds = sum(1 for _label, state, _r, _e in verdicts if state == "RED")
    greens = sum(1 for _label, state, _r, _e in verdicts if state == "GREEN")
    print(f"\nRED={reds} GREEN={greens} OTHER={len(verdicts) - reds - greens}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
