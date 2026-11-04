r"""§243 的变异测试（`agent-loop/tests/resume.spec.ts` 的语义崩溃修复：`:458`／`:479`／`:504`）。

模板照 §242 那份（`mut_disposal_outcome.py`），硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental` 重建、
跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

这一片三条判据判的是**恢复接缝**（不是 `SessionRepair` 算法本身），所以变异全落在
`AgentLoop.ResumeWithCoreAsync` 的"打开 → 冷读 → 修复 → 追加 → 种子 → 未存后缀"这六步上。

实测（VERDICT TABLE）：**10 条变异 / 9 红 / 1 绿 / 0 挂住 / 0 编译失败**。
基线是整个工程 **316 条全绿**（313 ＋ 本片 3），还原后 316 条再跑一遍仍全绿。

  · **M1** 先拿所有权那一步改成 `Read` —— RED：`ResumeCannotCrashRepair…`（无 extra）
  · **M2** 根本不跑修复 —— RED：两条"耐久"判据
  · **M3** 修复了但不经句柄落盘 —— RED：两条（**只在"盘上"那一格红**）
  · **M4** 种子里漏掉修复后缀 —— RED：两条
  · **M5** `StoredCount` 只算物理前缀 —— RED：两条（修复后缀被重复落盘）
  · **M6** 只删恢复核心(:1147)那处未存后缀 —— **GREEN**（见下）
  · **M7** 落盘时把修复后缀倒过来 —— RED：`ResumeClosesAnInterruptedToolCallDurably`
  · **M8** 修复原因换成 `Forked` —— RED：两条
  · **M9** :1147 与 :946 **两处一起删** —— RED：两条（＋ §241 的种子追加失败两条）
  · **M10** 只删通用装配(:946)那处 —— RED，但红的**只有 §241 两条**；本片两条照绿

覆盖：**三条判据全被打红过**（T1←M1；T2←M2／M3／M4／M5／M8／M9；T3←M2／M3／M4／M5／M7／M8／M9）。

⚠️ **M6 绿是这一片最值钱的发现**：`AppendUnstoredSuffixAsync` 在恢复核心（`:1147`）与通用装配
（`:946`）**各写了一遍**，而通用装配对 resume 也会跑。于是删任一处（M6／M10，就本片两条而言）
都绿，**两处一起删（M9）才红** —— §239 M7 那条"同一个因写两处只删一处＝绿"的第二次。
M10 还顺带证明了这两处各自管着不同的路：`:946` 一删，§241 的种子追加失败两条立刻红
（create 路径只有它），而 resume 那半被 `:1147` 兜住。
**判据只能钉"盘上最终有没有 end-seed"，钉不到"是哪一道写进去的"** —— 这个绿不修判据。

⚠️ **T1 只有一条牙齿，而这是结构决定的**：上游 `:458` 后半句判"恢复被拒之后物理日志没被
补收口"，本仓 `OpenAsync(write)` 排在 `ReadAsync` **之前**，于是"拒绝"本身就让"补"不可能发生。
要打红它只能拆掉那道闸门（M1 把 `Write` 换成 `Read`）。**"没补"与"被拒"在这里是同一个因**，
写判决表时别把它记成两格独立牙齿。

⚠️ **M3 是这一片最值钱的一条**：只改"落盘"、不动内存种子，于是 T2／T3 的"活会话快照"那一格
照样绿，只有"拆掉句柄之后再读盘"那三行红 —— 上游那句 "**durably** through the handle"
就是这么被钉住的。判据若只判内存快照，M3 会绿。

⚠️ **M4／M5 是一对**：一个少算内存种子、一个少算落盘游标，两个都在"后缀该从哪儿接着写"
这件事上做手脚。M5 的症状是**修复后缀被重复落盘**（不是缺），与 M2／M3 的"缺"不同。

⚠️ **M1 的 `extra` 是应得的**：`OpenAsync(id, Write)` 是全仓恢复路径共用的那一道闸门，
§239／§240 里"同 id 并发恢复""打开后工厂不活跃"等判据都挂在它上面。
收窄到本片只能在替身里另开一道缝，那已经不是同一个因了。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCE = REPO / "src" / "Dsh.AgentLoop"
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-resume-repair-pristine"
LOCK = PRISTINE.parent / "mut-resume-repair.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-resume-repair-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

LOOP = "AgentLoop.cs"
FILES = {LOOP: SOURCE / LOOP}

# ── 判据名字（只留最后一段） ─────────────────────────────────────────────
LIVE = "ResumeCannotCrashRepairATurnOwnedByALiveAgent"
DURABLE = "ResumeAppendsInterruptedTurnClosersDurablyThroughTheHandle"
TOOL = "ResumeClosesAnInterruptedToolCallDurably"
SEEDCLOSE = "ASeedAppendFailureClosesTheFreshWriteHandleAndRethrows"
SEEDSWALLOW = "ASeedAppendFailureSwallowsARejectingClose"

# ── 片段 ────────────────────────────────────────────────────────────────
OPEN_WRITE = """                    () => persistence.OpenAsync(id, SessionAccess.Write, fused.Signal.Token),"""

REPAIR = """                var closers = SessionRepair.InterruptedTurnClosers(persisted);"""

APPEND = """                    await handle.AppendAsync(closers).ConfigureAwait(false);"""

SEED = """                seed.AddRange(closers);"""

STORED_AND_SUFFIX = """                stored = new StoredSession(handle, persisted.Count + closers.Count);
                await AppendUnstoredSuffixAsync(stored, preparation.Session).ConfigureAwait(false);"""

# ⚠️ 同一条"把未存后缀落盘"的规则在通用装配里又写了一遍（setUpAndPublish 的 initialize 回调）。
# 带 `stored, session`（而不是 `stored, preparation.Session`）的调用全仓只有这一处。
SUFFIX_IN_SETUP = """                await AppendUnstoredSuffixAsync(stored, session).ConfigureAwait(false);"""

MUTATIONS = [
    (
        # "先拿写所有权"是 T1 唯一能被拆掉的闸门；`Read` 让恢复不再被拒，于是它真的会去补尾巴。
        "M1 先拿所有权那一步改成 Read",
        [(LOOP, OPEN_WRITE, """                    () => persistence.OpenAsync(id, SessionAccess.Read, fused.Signal.Token),""")],
        [LIVE],
    ),
    (
        "M2 根本不跑修复",
        [(LOOP, REPAIR, """                IReadOnlyList<SessionEvent> closers = [];""")],
        [DURABLE, TOOL],
    ),
    (
        # 内存种子照旧带 closers，只把"经句柄追加"那一步去掉 ⇒ 只有盘上那几行红。
        "M3 修复了但不经句柄落盘",
        [(LOOP, APPEND, """                    _ = closers;""")],
        [DURABLE, TOOL],
    ),
    (
        "M4 种子里漏掉修复后缀",
        [(LOOP, SEED, """                _ = closers;""")],
        [DURABLE, TOOL],
    ),
    (
        "M5 StoredCount 只算物理前缀（修复后缀被重复落盘）",
        [(LOOP, STORED_AND_SUFFIX, """                stored = new StoredSession(handle, persisted.Count);
                await AppendUnstoredSuffixAsync(stored, preparation.Session).ConfigureAwait(false);""")],
        [DURABLE, TOOL],
    ),
    (
        # 实测 **GREEN**：`AppendUnstoredSuffixAsync` 在恢复核心(:1147)与通用装配(:946)各写一遍，
        # 拆掉前者后后者仍把 `session/end-seed` 追加进去（§239 M7 的同一条结论）。
        "M6 只删恢复核心那处未存后缀（预期绿：同一规则在 :946 又写一遍）",
        [(LOOP, STORED_AND_SUFFIX, """                stored = new StoredSession(handle, persisted.Count + closers.Count);
                await Task.CompletedTask.ConfigureAwait(false);""")],
        [],
    ),
    (
        "M7 落盘时把修复后缀倒过来",
        [(LOOP, APPEND, """                    await handle.AppendAsync([.. Enumerable.Reverse(closers)]).ConfigureAwait(false);""")],
        [TOOL],
    ),
    (
        "M8 修复原因换成 Forked",
        [(LOOP, REPAIR, """                var closers = SessionRepair.OpenTurnClosers(persisted, OpenTurnCloseCause.Forked);""")],
        [DURABLE, TOOL],
    ),
    (
        # M6 的补刀：**两处一起删**。删任一处都绿（M6／M10），两处都删才红 ⇒
        # "同一个因写两处"不是判据没牙齿，是判据钉不到"哪一道拦住的"。
        "M9 两处未存后缀一起删",
        [
            (LOOP, STORED_AND_SUFFIX, """                stored = new StoredSession(handle, persisted.Count + closers.Count);
                await Task.CompletedTask.ConfigureAwait(false);"""),
            (LOOP, SUFFIX_IN_SETUP, """                await Task.CompletedTask.ConfigureAwait(false);"""),
        ],
        [DURABLE, TOOL, SEEDCLOSE, SEEDSWALLOW],
    ),
    (
        # 与 M6 对称：只删通用装配那处，恢复核心那处为 resume 兜住（本片两条绿），
        # 但 create 路径只有 :946，于是 §241 那两条当场红。
        "M10 只删通用装配那处未存后缀（对本片两条绿）",
        [(LOOP, SUFFIX_IN_SETUP, """                await Task.CompletedTask.ConfigureAwait(false);""")],
        [SEEDCLOSE, SEEDSWALLOW],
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
    for path in SOURCE.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in SOURCE.glob("*.cs"):
        target = PRISTINE / path.name
        shutil.copyfile(target, path)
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
    print(f"pristine snapshot: {len(list(PRISTINE.iterdir()))} files", flush=True)

    # ⚠️ 基线前**无条件重建**：判据是 mtime，源码比 DLL 新就是脏。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=900, cwd=RUNNER.parent)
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

        code, out = run([str(RUNNER)], timeout=900, cwd=RUNNER.parent)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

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
        code, out = run([str(RUNNER)], timeout=900, cwd=RUNNER.parent)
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
