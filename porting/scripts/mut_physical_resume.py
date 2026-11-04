r"""§244 的变异测试（`agent-loop/tests/resume.spec.ts` 的 `:543`／`:572`／`:1081`）。

模板照 §243 那份（`mut_resume_repair.py`），硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental` 重建、
跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

⚠️ 与前面每一片不同：这一片挂的是**真 JSONL 后端**，所以变异同时落在两个工程
（`src/Dsh.AgentLoop` 与 `src/Dsh.Session.Persistence.Jsonl`），`snapshot()`／`restore()`
按子目录各存一份。`dotnet build Dsh.AgentLoop.Tests.csproj` 会沿 ProjectReference
重建后端并把新 DLL copy 进测试输出目录，跑的 exe 因此能看到后端的变异。

实测（VERDICT TABLE）：**9 条变异 / 9 红 / 0 绿 / 0 挂住 / 0 编译失败**，九条全部
`missed=[] extra=[]`。基线是整个工程 **319 条全绿**（316 ＋ 本片 3），还原后 319 条仍全绿。

判据名字：
  · T1 TORN      = ResumeOverATornPhysicalTailContinuesFromTheCommittedPrefix
  · T2 NOMETA    = CreateAgentWorksWithoutMetaNoCwd
  · T3 NOPERSIST = ResumeRejectsWhenSessionPersistenceIsNotConfigured
三条判据条条被打红（T1←M1／M2／M3／M4／M5／M9；T2←M6；T3←M7／M8）。

⚠️ **本片纠正过一次判断，值得留在账上。** 动笔时以为上游 `:543` 的两格断言对
「写打开时根本不截断」是瞎的：读侧会把撕裂尾巴当 committed prefix 忽略，于是以为
「只在残片后面继续追加」也能让 `type@seq` 全绿，补的物理字节那一格才是唯一牙齿。
**实测 M2 的 `[FAIL]` 落在上游那格**：`Actual: ["turn/start@0"]`。不截断 ⇒ 后续追加
粘在残片后 ⇒ 读侧把整段当撕裂忽略 ⇒ **新记录全丢**，上游那格照样红。
**「上游没判物理字节」≠「上游判不到截断」，两者共享同一个因。**
改法不是删掉补的那一格，而是把它**排到逻辑格之前**：于是 M2／M3／M4／M5 直接红在
「文件里还有半个记录」，M1／M9 红在「盘上事件序列不对」，两格各有自己的牙齿。
⚠️ 教训：**「上游没直接判 X」不等于「X 没有牙齿」——先跑变异再下结论。**

⚠️ M1 与 M9 的 `extra` 是应得的：恢复接缝那两行（`OpenAsync(Write)` 与
`handle.AppendAsync(closers)`）被 §243 的三条判据共用，动它们必然连带。
收窄到本片只能在替身里另开一道缝，那已经不是同一个因了。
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
    "Dsh.Session.Persistence.Jsonl": REPO / "src" / "Dsh.Session.Persistence.Jsonl",
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-physical-resume-pristine"
LOCK = PRISTINE.parent / "mut-physical-resume.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-physical-resume-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

LOOP = "AgentLoop.cs"
SERVICE = "JsonlSessionService.cs"
HANDLE = "JsonlSessionHandle.cs"
APPEND_PATH = "JsonlAppendPath.cs"
FILES = {
    LOOP: SOURCES["Dsh.AgentLoop"] / LOOP,
    SERVICE: SOURCES["Dsh.Session.Persistence.Jsonl"] / SERVICE,
    HANDLE: SOURCES["Dsh.Session.Persistence.Jsonl"] / HANDLE,
    APPEND_PATH: SOURCES["Dsh.Session.Persistence.Jsonl"] / APPEND_PATH,
}

# ── 判据名字（只留最后一段） ─────────────────────────────────────────────
TORN = "ResumeOverATornPhysicalTailContinuesFromTheCommittedPrefix"
NOMETA = "CreateAgentWorksWithoutMetaNoCwd"
NOPERSIST = "ResumeRejectsWhenSessionPersistenceIsNotConfigured"
LIVE = "ResumeCannotCrashRepairATurnOwnedByALiveAgent"
DURABLE = "ResumeAppendsInterruptedTurnClosersDurablyThroughTheHandle"
TOOL = "ResumeClosesAnInterruptedToolCallDurably"

# ── 片段 ────────────────────────────────────────────────────────────────
OPEN_WRITE = """                    () => persistence.OpenAsync(id, SessionAccess.Write, fused.Signal.Token),"""

APPEND_CLOSERS = """                    await handle.AppendAsync(closers).ConfigureAwait(false);"""

META = """                Meta = options.Meta,"""

GUARD = """        var persistence = Persistence()
            ?? throw new InvalidOperationException(
                "cannot resume: session persistence is not configured (load a dsh-session-persistence backend)");"""

GUARD_MESSAGE = """                "cannot resume: session persistence is not configured (load a dsh-session-persistence backend)");"""

TORN_INTO_HANDLE = """                    TornTruncateTo = stored.TornTruncateTo,"""

HANDLE_TRUNCATE = """            await _storage.TruncateTornTailAsync(Header, truncateTo).ConfigureAwait(false);
            _state.TornTruncateTo = null;"""

PATH_TRUNCATE = """            await handle.TruncateAsync(offset).ConfigureAwait(false);"""

MUTATIONS = [
    (
        # 恢复接缝：修出来的 closers 不经写句柄落盘。盘上少 turn/end ⇒ T1 的 type@seq 红。
        # ⚠️ 截断是**懒的**（第一次 AppendAsync 才触发）；这里还有 end-seed 那次追加兜着，
        # 所以第三格（残片消失）仍绿 —— 这一条要的是"上游那两格"的牙齿，不是第三格的。
        "M1 恢复补出的 closers 不经句柄落盘",
        [(LOOP, APPEND_CLOSERS, """                    _ = closers;""")],
        [TORN, DURABLE, TOOL],
    ),
    (
        # ⚠️ 写打开时没把读侧算出的截断点接进句柄状态。第一版误以为"只有补的那格红"，
        # 实测 `[FAIL]` 落在上游 `type@seq`（新记录整段被读侧忽略）。调整判据顺序后，
        # 它先红在物理字节那一格；两格共因，见脚本头注。
        "M2 写打开不把 TornTruncateTo 接进句柄",
        [(SERVICE, TORN_INTO_HANDLE, """                    TornTruncateTo = null,""")],
        [TORN],
    ),
    (
        # ⚠️ 上游盲区证据 ②：句柄在第一次追加前跳过撕裂修复，但仍清掉状态。
        "M3 句柄第一次追加前不做撕裂修复",
        [(HANDLE, HANDLE_TRUNCATE, """            await Task.CompletedTask.ConfigureAwait(false);
            _ = truncateTo;
            _state.TornTruncateTo = null;""")],
        [TORN],
    ),
    (
        # ⚠️ 上游盲区证据 ③：RepairAsync 只 fsync 不 truncate。
        "M4 RepairAsync 只 Sync 不 Truncate",
        [(APPEND_PATH, PATH_TRUNCATE, """            _ = offset;
            await Task.CompletedTask.ConfigureAwait(false);""")],
        [TORN],
    ),
    (
        # 截断点偏一个字节：把 committed prefix 的最后一个换行截掉，下一条追加会粘在前一行尾。
        # 判的是"截到哪儿"而不是"有没有截"。
        "M5 截断点偏一字节（少保留一个换行）",
        [(HANDLE, HANDLE_TRUNCATE, """            await _storage.TruncateTornTailAsync(Header, truncateTo - 1).ConfigureAwait(false);
            _state.TornTruncateTo = null;""")],
        [TORN],
    ),
    (
        # :572 的落点：没给 meta 时顺手塞一个默认 cwd。头立刻不再 undefined。
        "M6 没给 meta 就塞一个默认 Cwd",
        [(LOOP, META, """                Meta = options.Meta ?? new SessionCreationMeta { Cwd = "/w" },""")],
        [NOMETA],
    ),
    (
        # :1081 的落点：把守卫拆掉 ⇒ null 被传进恢复核心，症状是空引用而不是那句可读的话。
        "M7 拆掉「没有后端」的守卫",
        [(LOOP, GUARD, """        var persistence = Persistence()!;""")],
        [NOPERSIST],
    ),
    (
        # 与 M7 对称：守卫还在、类型还是 InvalidOperationException，只把那句话换掉。
        # 只有"这句话可直接读"那一格红 ⇒ 证明断言判的是消息，不是随便一个异常。
        "M8 守卫类型不变、只换掉那句可读的话",
        [(LOOP, GUARD_MESSAGE, """                "cannot resume: backend missing");""")],
        [NOPERSIST],
    ),
    (
        # "写打开"这一句的牙齿：换成读句柄 ⇒ 追加必然被拒（§243 M1 的同族）。
        "M9 恢复打开的是读句柄而不是写句柄",
        [(LOOP, OPEN_WRITE, """                    () => persistence.OpenAsync(id, SessionAccess.Read, fused.Signal.Token),""")],
        [TORN, LIVE],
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

    code, out = run([str(RUNNER)], timeout=900, cwd=REPO)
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

        code, out = run([str(RUNNER)], timeout=900, cwd=REPO)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        # ⚠️ 只记判据名会丢掉"红在哪一格"：§244 最值钱的结论正是
        # 「上游那两格照绿、只有本仓补的第三格红」。每条变异的原始输出另存一份。
        (OUT.parent / f"mut-physical-{label.split()[0]}.txt").write_text(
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
        code, out = run([str(RUNNER)], timeout=900, cwd=REPO)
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
