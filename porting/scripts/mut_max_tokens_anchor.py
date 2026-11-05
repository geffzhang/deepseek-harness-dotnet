r"""§253 的变异测试（上游 `loop.spec.ts` 的 `:1530`／`:1583`／`:1630`／`:1665`）。

模板照 §252 的 `mut_unload_interruption.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份、脚本末尾从 pristine 还原并重建。

⚠️ **跨两个工程**：`BlockAssembler` 在 `src/Dsh.Ai`，结算接缝在 `src/Dsh.AgentLoop`。
`SOURCES` 按子目录各存一份，`--no-incremental` 会沿 ProjectReference 重建 `Dsh.Ai`
并把新 DLL copy 进测试输出目录（§244 记过的跨子目录问题）。判据全在
`test/Dsh.AgentLoop.Tests/MaxTokensAnchorTests.cs`，脚本只跑这一个工程的 exe。

判据名字（各对应上游一条 `it`）：
  · T1 DOES_NOT_DISPATCH = DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep              (`:1530`)
  · T2 ANCHOR_MAX_TOKENS = AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage      (`:1583`)
  · T3 ANCHOR_NORMAL_STOP = AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage         (`:1630`)
  · T4 SAFE_CONTENT       = KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls         (`:1665`)

⚠️ **"锚存在"与"锚的内容"是两件事，分开打**：
  · M6 让空内容改走 `SettleAttempt` ⇒ 日志里根本没有 `assistant/message`（T1／T2／T3）；
  · M8 让锚不带精确流 ⇒ 锚在、但重放消费者无从确认那次成功调用（T2／T3）；
  · M2 让锚不用量 ⇒ 只红 T1 的 `usage` 字面量；
  · M1 让截断的 tool 块不丢 ⇒ 派生历史里凭空多一条助手回合（T1／T2／T4）。
  M1 是**宽变异**，不冒充独立证明；窄证明由 M2／M3／M4／M5／M6／M8 分别给出。

⚠️ **T4 的「整条循环」要由两个接缝分别证明**（§246 的「同一个因、两个接缝」）：
  M3 打 `ReactLoopAgent` 把 `live.ReplayState` 原样交给消息的那一句（值算对了但没送达）；
  M4 打 `BlockAssembler` 的 `pruned` 剪枝（送达了但值没算对）。两条都红才说明
  判据钉的是「下一次请求真的带着剪过的元数据」，不是某一行代码恰好存在。
  M5 只改 max-tokens 那一支的消息内容，独立证明「安全的文本留下」那一格。

⚠️ **T1 的 `executions == 0` 要两个片段一起改才会红**：单独保留 tool 块（M1）时
`MaxTokensFinish` 仍提前 return，工具照样不派发；单独去掉提前 return 时内容里
已经没有 tool 块，也照样不派发。M7 两个片段一起改，是唯一能让那格真红的变异，
因此它是宽变异、按实测写 collateral，不冒充判别性证明。

⚠️ **第一轮 M7 `TIMEOUT` 的根因是变异打穿夹具，不是判据**：第一版直接去掉
`return new MaxTokensTurnEnd()`，让 max-tokens 那一步落到派发之后；`DispatchToolCallsAsync`
返回 `null`（"再走一步"），而 T1／T2 的脚本**只有一趟**，`ScriptedAdapter` 的
`Math.Min(index, script.Count - 1)` 会把同一趟重复消费 ⇒ 派发 echo → 再走一步 →
又派发 echo，整份挂住（§237 M7／M18 的同族死循环）。修法不是给夹具补第二趟，
而是把变异**收窄**：max-tokens 仍旧 `return new MaxTokensTurnEnd()`，只在 return
之前把保留下来的 tool 块派发一次。终局没变 ⇒ 驱动器不会多走一步，`executions == 0`
却真的变成 1。⚠️ **别用 `false`／`continue` 改驱动器**（§237 老坑）。

⚠️ **不打 `if (false)`**（`CS0162` 不可达代码，警告即错误）；`[]` 集合表达式
的目标类型由 `AssistantMessageEvent.Stream` 给定，不需要额外 using。

⚠️ **collateral 按实测写**：第一轮 `RED=7 GREEN=0 OTHER=1`，三处要改：
M2 的 `KeepsTheBoundaryNestingForASimpleTurn`（`loop.spec.ts:452` 也逐字判了用量）、
M8 的 `PublishesOneDenseAttemptAndCommitsOneMessageWithTheExactStream`（`:76` 也逐字判了
精确流）都是**同一个因、既有落点**，补进 `expected` 并注明；M7 按上面的收窄写法重来。
第二轮起八条都按 `missed=[] extra=[]` 判决。

**第二轮 `/tmp/mut253b.log`：`MUTATION SUITE: ALL DISCRIMINATING`**，
`RED=8 GREEN=0 OTHER=0`，八条全 `missed=[] extra=[]`，
`BASELINE TEST`／`RESTORE TEST` 都是 `Total: 343`。四条判据条条被打红，
且各有零 collateral 的窄变异独立证明：T1←M2（用量）、T2／T3←M6（锚存在）／M8（精确流）、
T4←M3（送达）／M4（剪枝）／M5（安全文本）。M1／M7 是宽变异，只按实测记落点，
不冒充判别性证明。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {
    "Dsh.Ai": REPO / "src" / "Dsh.Ai",
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-max-tokens-anchor-pristine"
LOCK = PRISTINE.parent / "mut-max-tokens-anchor.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-max-tokens-anchor-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

BLOCK_ASSEMBLER = "BlockAssembler.cs"
REACT_LOOP = "ReactLoopAgent.cs"
FILES = {
    BLOCK_ASSEMBLER: SOURCES["Dsh.Ai"] / BLOCK_ASSEMBLER,
    REACT_LOOP: SOURCES["Dsh.AgentLoop"] / REACT_LOOP,
}

# ── 本片四条 ──────────────────────────────────────────────────────────────
T1 = "DoesNotDispatchToolCallsFromAMaxTokensTruncatedStep"
T2 = "AppendsAnEmptyCompletionAnchorForAMaxTokensStepWithoutUsage"
T3 = "AppendsAnEmptyCompletionAnchorForANormalStopWithoutUsage"
T4 = "KeepsSafeMaxTokensContentWhileDroppingTruncatedToolCalls"

# 整个测试工程的规模下限：§252 收口后的 339 条存量（本片 +4 ⇒ 343）。
TOTAL_FLOOR = 339

# 时序依赖的既有落点：本片第一轮先留空，若两轮不一致先查夹具竞态再按 §252 口径写。
UNSTABLE = {}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：max-tokens 时哪张块算「安全」。
KEEP_TOOL_CALLS = r"""                kept[position] = all[position].Type != ContentBlockTypes.ToolCall;"""

# M4：元数据逐块剪枝（与 `blocks` 的过滤共用同一张 kept 表）。
PRUNE_CONDITION = r"""            if (kept[position])
            {
                pruned.Add(envelope.Blocks[position]);
            }"""

# M2／M8：结算里那三格载荷（内容／精确流／用量）。缩进 24 空格，
# 与 `SettleInterrupted` 那处 16 空格的同名参数区分开。
PAYLOAD = r"""                        message,
                        live.Stream,
                        live.Usage)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    }).Seq);"""

# M3：把装配器算出的重放元数据交给消息来源。
REPLAY_TRANSPORT = r"""                var message = Messages.CreateAssistantMessage(
                    live.Blocks(),
                    request.Options.Provider,
                    request.Options.Model,
                    live.ReplayState);"""

# M5：只换消息那一格（`PAYLOAD` 的前两行，避免与整段 SETTLE 锚点互相覆盖计数）。
MESSAGE_SLOT = r"""                        message,
                        live.Stream,"""

# M7：撞上限是这一步自己的终局，不往下走派发。
MAX_TOKENS_RETURN = r"""                if (live.Finish is MaxTokensFinish)
                {
                    return new MaxTokensTurnEnd();
                }"""

# M6：整段结算（空内容时仍要落成 `assistant/message`）。
SETTLE_ANCHOR = r"""                live.Settle(
                    AssistantSettlement.Message,
                    () => Session.Append(new AssistantMessageEvent(
                        turn,
                        step,
                        message,
                        live.Stream,
                        live.Usage)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    }).Seq);"""

MUTATIONS = [
    (
        # ⚠️ 宽变异：碰「派生历史」「助手消息内容」「元数据剪枝」三条路。
        "M1 max-tokens 不再丢掉截断的工具调用",
        [(BLOCK_ASSEMBLER, KEEP_TOOL_CALLS,
          r"""                kept[position] = true;""")],
        [T1, T2, T4],
    ),
    (
        # 窄变异：只把用量从锚上拿掉 ⇒ 独立证明 T1 的 `usage` 字面量有牙齿。
        # ⚠️ 一条 extra 是同一个因：既有 `loop.spec.ts:452` 的
        # `KeepsTheBoundaryNestingForASimpleTurn` 也逐字判了 `new TokenUsage(10, ...)`。
        "M2 空锚不再携带用量",
        [(REACT_LOOP, PAYLOAD,
          r"""                        message,
                        live.Stream,
                        null)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    }).Seq);""")],
        [T1, "KeepsTheBoundaryNestingForASimpleTurn"],
    ),
    (
        # 窄变异：装配器算对了，但结算不把 ReplayState 交给消息 ⇒ 只红 T4。
        "M3 结算不再把重放元数据交给消息来源",
        [(REACT_LOOP, REPLAY_TRANSPORT,
          r"""                var message = Messages.CreateAssistantMessage(
                    live.Blocks(),
                    request.Options.Provider,
                    request.Options.Model,
                    null);""")],
        [T4],
    ),
    (
        # 窄变异：`blocks` 照丢、元数据不剪 ⇒ 只红 T4 的 `['text-meta']`。
        "M4 重放元数据不随丢掉的块剪枝",
        [(BLOCK_ASSEMBLER, PRUNE_CONDITION,
          r"""            pruned.Add(envelope.Blocks[position]);""")],
        [T4],
    ),
    (
        # 窄变异：只换 max-tokens 那一支的消息内容；T1／T2／T3 本来就空、不受影响。
        "M5 max-tokens 那一支丢掉安全的文本",
        [(REACT_LOOP, MESSAGE_SLOT,
          r"""                        live.Finish is MaxTokensFinish
                            ? Messages.CreateAssistantMessage([], request.Options.Provider, request.Options.Model)
                            : message,
                        live.Stream,""")],
        [T4],
    ),
    (
        # 窄变异：内容为空时改走 `assistant/attempt` ⇒ 锚根本不存在。
        "M6 空内容时改结算成一次没有消息的尝试",
        [(REACT_LOOP, SETTLE_ANCHOR,
          r"""                if (message.Content.Count == 0)
                {
                    SettleAttempt(live, turn, step);
                }
                else
                {
                    live.Settle(
                        AssistantSettlement.Message,
                        () => Session.Append(new AssistantMessageEvent(
                            turn,
                            step,
                            message,
                            live.Stream,
                            live.Usage)
                        {
                            SurfaceOp = SurfaceOp.Append,
                        }).Seq);
                }""")],
        [T1, T2, T3],
    ),
    (
        # ⚠️ 两个片段一起改：只有「保留 tool 块」＋「max-tokens 也派发一次」
        # 同时成立，T1 的 `executions == 0` 才真的会变成 1。
        # **终局仍是 MaxTokensTurnEnd**：直接去掉 return 会让驱动器再走一步，
        # 而单趟脚本会重复消费同一趟 ⇒ 整份挂死（第一轮的 TIMEOUT）。
        "M7 max-tokens 也把工具调用派发出去（终局不变）",
        [(BLOCK_ASSEMBLER, KEEP_TOOL_CALLS,
          r"""                kept[position] = true;"""),
         (REACT_LOOP, MAX_TOKENS_RETURN,
          r"""                if (live.Finish is MaxTokensFinish)
                {
                    if (message.Content.OfType<ToolCallBlock>().ToArray() is { Length: > 0 } calls)
                    {
                        _ = await DispatchToolCallsAsync(turn, step, calls, signal).ConfigureAwait(false);
                    }

                    return new MaxTokensTurnEnd();
                }""")],
        [T1, T2, T4],
    ),
    (
        # 窄变异：锚还在、内容还在，但精确流被换空 ⇒ 只红 T2／T3 的 stream 格。
        # ⚠️ 一条 extra 是同一个因：既有 `loop.spec.ts:76` 的
        # `PublishesOneDenseAttemptAndCommitsOneMessageWithTheExactStream` 逐字判了
        # 落盘的流展开回来等于原始 chunk。
        "M8 空锚不再携带精确流",
        [(REACT_LOOP, PAYLOAD,
          r"""                        message,
                        [],
                        live.Usage)
                    {
                        SurfaceOp = SurfaceOp.Append,
                    }).Seq);""")],
        [T2, T3, "PublishesOneDenseAttemptAndCommitsOneMessageWithTheExactStream"],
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
        (OUT.parent / f"mut-max-tokens-anchor-{label.split()[0]}.txt").write_text(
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
