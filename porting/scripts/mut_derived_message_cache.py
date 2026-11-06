r"""§272 的变异测试（上游 `packages/core/session/tests/derived-cache.spec.ts` 的
`:31`／`:66`／`:84`，`describe('derived-message cache')` 整族三条）。

模板照 §271 的 `mut_scoped_spec_closing.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片只在 `src/Dsh.Session` 一份 pristine（27 个 `.cs`）里**，改到两个源文件：
`Session.cs`（`DeriveMessages()` 的增量缓存）与 `SurfaceFold.cs`
（`ContentGeneration` 在位置替换时 ++）。
只跑 `Dsh.Session.Tests.exe` ⇒ `extra` 来源被限定在该工程内。

判据名字（各对应上游一条 `it`）：
  · T1 GROW    = DerivedMessagesStayEqualToAScratchReplayAsTheLogGrows              (`:31`)
  · T2 REPLACE = DerivedMessagesRebuildOnASurfaceReplaceAndStillMatchScratch        (`:66`)
  · T3 FRESH   = DeriveMessagesReturnsAFreshArrayPerCall                            (`:84`)

⚠️ 既有同因落点不少（凡是用 `DeriveMessages()` 的既有判据）⇒ 第一轮按实测
把 `extra` 逐条抄进 `COLLATERAL`，不删变异、不改宽 `expected` 去凑。
**判别性由 M1（只红 T3）／M2（只红 T2）／M3（只红 T2）／M6（只红 T2）这类窄变异证明。**

⚠️ **四层自愈沿用 §261–§271**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次自愈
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
}
TEST = REPO / "test" / "Dsh.Session.Tests" / "Dsh.Session.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.Session.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Session.Tests.exe"
STEM = "mut-derived-message-cache"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-pristine")
LOCK = PRISTINE.parent / (STEM + ".lock")
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-run.txt")

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

SESSION = "Session.cs"
FOLD = "SurfaceFold.cs"
FILES = {
    SESSION: SOURCES["Dsh.Session"] / SESSION,
    FOLD: SOURCES["Dsh.Session"] / FOLD,
}

T1 = "DerivedMessagesStayEqualToAScratchReplayAsTheLogGrows"
T2 = "DerivedMessagesRebuildOnASurfaceReplaceAndStillMatchScratch"
T3 = "DeriveMessagesReturnsAFreshArrayPerCall"

# §271 收口后的 332 条存量（本片 +3 ⇒ 335）。
TOTAL_FLOOR = 332

UNSTABLE = {}

# ⚠️ 已知冷构建偶发落点（§261–§271 实测，跨工程沿用）；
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

# M1：每次返回一份新数组（唯一）。
RETURN_COPY = r"""        return [.. _derived];"""

# M2：SurfaceFold 位置替换分支里递增内容代（带 ReplaceGeneration 一行作唯一上下文，
# 避开 :338 的 Project 分支那一条同样的 `state.ContentGeneration++;`）。
REPLACE_GENERATION = r"""                state.ReplaceGeneration++;
                state.ContentGeneration++;
                return new SurfaceFoldReplacement(replace.Seq, replace.Start, replace.End, replace.Shadowed);"""

# M3：generation 变化时把游标归零（唯一）。
RESET_CURSOR = r"""            _derived = [];
            _derivedNodes = 0;
            _derivedGeneration = generation;"""

# M4：把非空的单事件投影追加进缓存（唯一）。
ADD_MESSAGE = r"""            if (message is not null)
            {
                _derived.Add(message);
            }"""

# M5：增量折到末尾（唯一）。
FOR_LOOP = r"""        for (var index = _derivedNodes; index < nodes.Count; index++)"""

# M6：读当前内容代（唯一）。
READ_GENERATION = r"""        var generation = _surfaceManager.ContentGeneration;"""

# M7：只读不写地判空（与 M4 同因、另一处条件；本条单独打在 `if` 上）。
NULL_CHECK = r"""            if (message is not null)"""

# M8：读表面节点（唯一）。
READ_NODES = r"""        var nodes = _surfaceManager.Nodes;"""

MUTATIONS = [
    (
        # 返回内部 List 而不是副本 ⇒ 后来 append 长进已持有的快照，只 T3 红
        # （T1／T2 每次调用后立即比较，replace 时 `_derived = []` 换新 List）。
        "M1 返回内部缓存而不是新数组",
        [(SESSION, RETURN_COPY,
          r"""        return _derived;""")],
        [T3],
    ),
    (
        # 位置替换不再递增内容代 ⇒ 缓存不重建，只 T2 红（T1／T3 没有 replace）。
        "M2 位置替换不递增内容代",
        [(FOLD, REPLACE_GENERATION,
          r"""                state.ReplaceGeneration++;
                return new SurfaceFoldReplacement(replace.Seq, replace.Start, replace.End, replace.Shadowed);""")],
        [T2],
    ),
    (
        # generation 变化时把游标推到末尾而不是归零 ⇒ replace 后一条都不折，
        # 只 T2 红（T1／T3 没有 generation 变化）。
        "M3 重建时游标不归零",
        [(SESSION, RESET_CURSOR,
          r"""            _derived = [];
            _derivedNodes = nodes.Count;
            _derivedGeneration = generation;""")],
        [T2],
    ),
    (
        # 宽变异：一条投影都不追加 ⇒ 三条与所有用 DeriveMessages 的既有判据一起红。
        "M4 不追加任何派生消息",
        [(SESSION, ADD_MESSAGE,
          r"""            if (message is not null)
            {
                _ = message;
            }""")],
        [T1, T2, T3],
    ),
    (
        # 宽变异：漏掉最后一个表面节点 ⇒ 三条都少一条。
        "M5 漏折最后一个节点",
        [(SESSION, FOR_LOOP,
          r"""        for (var index = _derivedNodes; index < nodes.Count - 1; index++)""")],
        [T1, T2, T3],
    ),
    (
        # 内容代恒为 0 ⇒ replace 后再也不重建，只 T2 红
        # （T1／T3 从头到尾没有 generation 变化，增量结果仍正确）。
        "M6 内容代恒为初始值",
        [(SESSION, READ_GENERATION,
          r"""        var generation = 0;""")],
        [T2],
    ),
    (
        # 宽变异：条件恒假 ⇒ 与 M4 同一因、另一处条件，一起红。
        "M7 非空投影条件恒假",
        [(SESSION, NULL_CHECK,
          r"""            if (message is not null && _derived.Count < 0)""")],
        [T1, T2, T3],
    ),
    (
        # 宽变异：表面节点读成空 ⇒ 派生永远为空。
        # ⚠️ 第一轮用 `Array.Empty<SessionSeq>()` ⇒ `nodes.Count` 变成方法组
        # （CS0019／CS0428）编译失败；改用 `new List<SessionSeq>()` 保住 Count 属性，
        # 语义仍是「表面节点读成空」。构建失败只看退出码、原始输出已另存。
        "M8 表面节点读成空",
        [(SESSION, READ_NODES,
          r"""        var nodes = new List<SessionSeq>();""")],
        [T1, T2, T3],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# /tmp/mut272a.log：7 红 0 绿 1 BUILD-FAILED（M8 编译失败，已修写法）。
# 7 条 RED 的 extra 全是同因既有判据，逐条点名：
# · `DeriveMessages_ReturnsAFreshArrayEachCall`：既有「每次返回新数组」判据 ⇒ M1 同因。
# · `DeriveMessages_RebuildsAfterAReplacement`：既有「replace 后重建」判据
#   ⇒ M2／M3／M4／M5／M6／M7 同因。
# · `CountsReplacementsAndContentChangesSeparately`：判 ContentGeneration 计数
#   ⇒ M2 直接删掉那次 ++。
# · `Build_DerivesTheCompactedSurface_WhenTheCutLandsAfterTheReplacement`／
#   `Build_DerivesTheOriginalMessage_WhenTheCutLandsBeforeTheReplacement`／
#   `DeriveMessages_WalksTheSurface_NotTheRawLog`／
#   `Fork_FromAnEarlierTurnBoundary_EvenWhenTheSourceHasAnOpenTail`：
#   都靠 `DeriveMessages()` 拿到非空派生 ⇒ M3／M4／M5／M7 一起红。
# ⚠️ M8 第一轮是 BUILD-FAILED、没有实测红单，按实测不预判；第二轮照日志收。
# ⚠️ M1／M2／M3／M6 是本片四条窄变异（各自只碰一条被测路），
#   宽变异 M4／M5／M7 如实记同因落点、不冒充判别性证明。
COLLATERAL = {
    "M1": ["DeriveMessages_ReturnsAFreshArrayEachCall"],
    "M2": [
        "CountsReplacementsAndContentChangesSeparately",
        "DeriveMessages_RebuildsAfterAReplacement",
    ],
    "M3": [
        "Build_DerivesTheCompactedSurface_WhenTheCutLandsAfterTheReplacement",
        "DeriveMessages_RebuildsAfterAReplacement",
    ],
    "M4": [
        "Build_DerivesTheCompactedSurface_WhenTheCutLandsAfterTheReplacement",
        "Build_DerivesTheOriginalMessage_WhenTheCutLandsBeforeTheReplacement",
        "DeriveMessages_RebuildsAfterAReplacement",
        "DeriveMessages_ReturnsAFreshArrayEachCall",
        "DeriveMessages_WalksTheSurface_NotTheRawLog",
        "Fork_FromAnEarlierTurnBoundary_EvenWhenTheSourceHasAnOpenTail",
    ],
    "M5": [
        "Build_DerivesTheCompactedSurface_WhenTheCutLandsAfterTheReplacement",
        "Build_DerivesTheOriginalMessage_WhenTheCutLandsBeforeTheReplacement",
        "DeriveMessages_RebuildsAfterAReplacement",
        "DeriveMessages_ReturnsAFreshArrayEachCall",
        "DeriveMessages_WalksTheSurface_NotTheRawLog",
        "Fork_FromAnEarlierTurnBoundary_EvenWhenTheSourceHasAnOpenTail",
    ],
    "M6": ["DeriveMessages_RebuildsAfterAReplacement"],
    "M7": [
        "Build_DerivesTheCompactedSurface_WhenTheCutLandsAfterTheReplacement",
        "Build_DerivesTheOriginalMessage_WhenTheCutLandsBeforeTheReplacement",
        "DeriveMessages_RebuildsAfterAReplacement",
        "DeriveMessages_ReturnsAFreshArrayEachCall",
        "DeriveMessages_WalksTheSurface_NotTheRawLog",
        "Fork_FromAnEarlierTurnBoundary_EvenWhenTheSourceHasAnOpenTail",
    ],
    # 第二轮实测：M8 修好写法后 6 条 extra 与 M4／M5／M7 **逐位相同**
    # （同一个因：派生消息为空），按实测补，不预判、不改宽 expected 去凑。
    "M8": [
        "Build_DerivesTheCompactedSurface_WhenTheCutLandsAfterTheReplacement",
        "Build_DerivesTheOriginalMessage_WhenTheCutLandsBeforeTheReplacement",
        "DeriveMessages_RebuildsAfterAReplacement",
        "DeriveMessages_ReturnsAFreshArrayEachCall",
        "DeriveMessages_WalksTheSurface_NotTheRawLog",
        "Fork_FromAnEarlierTurnBoundary_EvenWhenTheSourceHasAnOpenTail",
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
