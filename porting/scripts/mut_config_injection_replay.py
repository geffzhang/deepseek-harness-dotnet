r"""§254 的变异测试（上游 `loop.spec.ts` 的 `:1908`／`:1941`／`:1957`）。

模板照 §253 的 `mut_max_tokens_anchor.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份、脚本末尾从 pristine 还原并重建。

⚠️ **跨两个工程**：配置注入在 `src/Dsh.AgentLoop`，seed 构造在 `src/Dsh.Session`。
`SOURCES` 按子目录各存一份，`--no-incremental` 会沿 ProjectReference 重建
`Dsh.Session` 并把新 DLL copy 进测试输出目录（§244 记过的跨子目录问题）。判据全在
`test/Dsh.AgentLoop.Tests/ConfigInjectionAndReplayTests.cs`，脚本只跑这一个工程的 exe。

判据名字（各对应上游一条 `it`）：
  · T1 CONFIG_EFFORT = CreatesConfiguredAgentsWithTheirEffortOnBothRequestAndHeader   (`:1908`)
  · T2 CONFIG_CWD    = AttachesConfiguredCwdToTheFreshSessionHeader                  (`:1941`)
  · T3 SEED_REPLAY   = ReplaysASessionLogIntoAnIdenticalDerivedHistory                (`:1957`)

⚠️ **T1 的两个观察面要由不同接缝分别打**（§253「装配器判过 ≠ 接缝判过」）：
  · M1 打配置装载的源头（`CreateConfiguredQuietlyAsync` 传进去的 `agent.Options`）；
  · M2 打"请求交付"（`GenerateOptions.ReasoningEffort`），头仍记对 ⇒ 只红请求那一格；
  · M3 打"请求头提议"（`RequestProposal.Resolve` 的入参），让适配器的 `defaultEffort`
    接管 ⇒ 请求那一格**凑巧仍是 high**，红的是头的 `Config.ReasoningEffort` 与补格
    `AdapterDefaults?.ReasoningEffort != true`。三条都红才说明判据钉的是「配置注入」，
    不是某一行恰好存在。M1 是零 collateral 的窄变异，独立证明判别性。

⚠️ **T2 的补格要单独打**：上游只有 `toBe('/work/project')` 一格，T2 另配了
"第二条不给 cwd 的配置 ⇒ 头里没有 cwd"作正对照。M4 把整条 `meta` 抹成 null ⇒ 只红第一格；
M5 改成"没给 cwd 就用 configId 兜底" ⇒ 两格一起红，独立证明那格补得有牙齿。

⚠️ **T3 的 seed 落点是共用的 `Session` 构造**，宽变异必然连带既有 seed／恢复判据。
按 §250／§253 的收窄口径，把判别性交给**条件化窄变异**：
  · M6 只在"seed 里含 `tool/call`"时丢掉最后一条 —— 上游 `:1957` 的夹具就是
    一个带工具调用的完整回合，而本仓其余 seed 判据都是 turn/start／turn/end 简单事件，
    于是这条只红 T3 的"继承前缀逐事件类型相等"与补格，零 collateral；
  · M8 同理，只在含 `tool/call` 的历史上多补一条 end-seed ⇒ 只有补格红，零 collateral；
  · M7 是**宽变异**：把 end-seed 的判断整个反转，按实测记 collateral，不冒充判别性。

⚠️ **不打 `if (false)`**（`CS0162` 不可达代码，警告即错误）；改条件一律写"判断反转"。
⚠️ 变异片段里用 `System.Linq.Enumerable` 全限定，免得赌 `using System.Linq` 在不在；
`SessionEventTypes.ToolCall` 与 `SessionStore.cs` 同命名空间，可直接引用。

⚠️ **collateral 按实测写**：出现 `extra` 先判是不是"同一个因、既有落点"，
是则补进 `expected` 并注明；**不删变异、不改宽 expected 去凑**（§252 的 UNSTABLE 口径）。

**第一轮 `/tmp/mut254a.log`：`RED=8 GREEN=0 OTHER=0`，基线／还原都 `Total: 346`**，
但 6 条带 `extra`。两处不是 collateral、要先修变异：
  · **M5 第一版拿 `agent.ConfigId` 兜底是相对路径**，`SessionHeaderRules` 直接拒掉，
    配置启动整个失败、代理没发布 ⇒ `T1` 等五条红的是"夹具没起来"，不是判据被这个
    值打红（§253「红要红在对的地方」）。改成 `/fallback/<configId>` 绝对路径后，
    单跑 M5 **零 collateral 只红 T2**。
  · **M8 的条件收窄没消掉 collateral**：加 `tool/result` 仍命中
    `ResumeClosesAnInterruptedToolCallDurably`，因为**恢复路径自己会补齐 tool/result**。
    不再为凑零 collateral 无限量身收窄 —— T3 的判别性由 M6 独立证明，M8 这一条
    按"多补一条 end-seed 的同一个因"补进 `expected`。
其余五条（M2／M3／M4／M7 与 M8）的 `extra` 全是同一个因的既有落点，逐个注明后补进
`expected`：M2 三份 effort 判据、M3 跨模型继承、M4 相对 cwd 失败被咽下、
M7 七份恢复／修复／物理尾部的 end-seed 或类型序列判据、M8 中断工具调用修复。

**第二轮目标**：八条全 `missed=[] extra=[]`、`ALL DISCRIMINATING`；
M1／M5／M6 三条零 collateral 的窄变异分别独立证明 T1／T2／T3 的判别性。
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
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-config-injection-replay-pristine"
LOCK = PRISTINE.parent / "mut-config-injection-replay.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-config-injection-replay-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

AGENT_LOOP = "AgentLoop.cs"
REACT_LOOP = "ReactLoopAgent.cs"
SESSION_STORE = "SessionStore.cs"
SESSION = "Session.cs"
FILES = {
    AGENT_LOOP: SOURCES["Dsh.AgentLoop"] / AGENT_LOOP,
    REACT_LOOP: SOURCES["Dsh.AgentLoop"] / REACT_LOOP,
    SESSION_STORE: SOURCES["Dsh.Session"] / SESSION_STORE,
    SESSION: SOURCES["Dsh.Session"] / SESSION,
}

# ── 本片三条 ──────────────────────────────────────────────────────────────
T1 = "CreatesConfiguredAgentsWithTheirEffortOnBothRequestAndHeader"
T2 = "AttachesConfiguredCwdToTheFreshSessionHeader"
T3 = "ReplaysASessionLogIntoAnIdenticalDerivedHistory"

# 整个测试工程的规模下限：§253 收口后的 343 条存量（本片 +3 ⇒ 346）。
TOTAL_FLOOR = 343

# 时序依赖的既有落点：本片第一轮先留空，若两轮不一致先查夹具竞态再按 §252 口径写。
UNSTABLE = {}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：配置装载把 Options 交给同步创建的那一行。
CONFIG_OPTIONS = r"""            _ = await CreateAsync(id, agent.Options, meta).ConfigureAwait(false);"""

# M2：请求交付（GenerateOptions 的那一格）。
REQUEST_EFFORT = r"""            ReasoningEffort = config.ReasoningEffort,"""

# M3：请求头提议的入参（Options.ReasoningEffort 传给 Resolve）。
PROPOSAL_EFFORT = r"""            Options.ReasoningEffort,"""

# M4／M5：配置 cwd → 新会话创建元数据。
CONFIG_META = r"""            var meta = agent.Cwd is null ? null : new SessionCreationMeta { Cwd = agent.Cwd };"""

# M6：SessionStore.Prepare 把 seed 交给 Session.Create。
SEED_ARGUMENT = r"""        return Session.Create(
            sessionId,
            create?.Seed,"""

# M7：重放构造末尾补 end-seed 的判断。
END_SEED_CONDITION = r"""            && (_log.Count == 0 || _log[^1] is not SessionEndSeedEvent))"""

# M8：重放构造末尾那一次补写。
END_SEED_APPEND = r"""            Append(new SessionEndSeedEvent());"""

MUTATIONS = [
    (
        # 窄变异、零 collateral：从源头把配置给的那一档抹掉。其他配置启动判据都不设 effort。
        "M1 配置装载丢掉 reasoningEffort",
        [(AGENT_LOOP, CONFIG_OPTIONS,
          r"""            _ = await CreateAsync(id, agent.Options with { ReasoningEffort = null }, meta).ConfigureAwait(false);""")],
        [T1],
    ),
    (
        # 窄变异：只让"请求"那一格丢 effort，头事件仍记着 high ⇒ 独立证明请求格有牙齿。
        # ⚠️ 三条 extra 是同一个因的既有落点：三份既有判据都逐字判了
        # `Requests[..].ReasoningEffort`（恢复继承 effort、跨模型继承、按回合改档）。
        "M2 交给适配器的请求不带 reasoningEffort",
        [(REACT_LOOP, REQUEST_EFFORT,
          r"""            ReasoningEffort = null,""")],
        [T1,
         "AResumedInstanceLogsAResumeReasonAndInheritsTheSameModelEffort",
         "ResumedInstancesInheritTheEffortOnlyForTheSameModel",
         "SupportsPerTurnEffortChangesAndRestoresTheEffectiveValue"],
    ),
    (
        # 窄变异：提案不带 effort ⇒ 适配器的 defaultEffort 接管。请求那一格凑巧仍是 high，
        # 红的是头的 Config.ReasoningEffort 与补格 AdapterDefaults ⇒ 证明头那格不是死断言。
        # ⚠️ 一条 extra 是同一个因的既有落点：`ResumedInstancesInheritTheEffortOnlyForTheSameModel`
        # 判的是"同模型才继承上一档"，提案里没档时同样落空。
        "M3 请求头提议不带 reasoningEffort（适配器默认接管）",
        [(REACT_LOOP, PROPOSAL_EFFORT,
          r"""            null,""")],
        [T1, "ResumedInstancesInheritTheEffortOnlyForTheSameModel"],
    ),
    (
        # 窄变异：整条 meta 抹掉 ⇒ 只红 "/work/project" 那一格，正对照仍绿。
        # ⚠️ 一条 extra 是同一个因的既有落点：`ContainsAConfiguredFreshCreateFailureWithoutPersistence`
        # 故意给一个相对 cwd 期望"创建失败被咽下"；meta 被抹掉后根本不再失败，那条自然红。
        "M4 配置启动不再把 cwd 交给新会话",
        [(AGENT_LOOP, CONFIG_META,
          r"""            var meta = (SessionCreationMeta?)null;""")],
        [T2, "ContainsAConfiguredFreshCreateFailureWithoutPersistence"],
    ),
    (
        # 窄变异：没给 cwd 时塞一个**绝对路径**的兜底 ⇒ 两格一起红，独立证明补格有牙齿。
        # ⚠️ 第一版用 `agent.ConfigId`（相对路径）会被 SessionHeaderRules 拒掉，配置启动
        # 整个失败、代理根本不发布，`T1` 那些红是"夹具没起来"的连带后果而不是判据被
        # 这个值打红（§253「红要红在对的地方」）。兜底值必须以 `/` 开头。
        "M5 没给 cwd 时塞一个绝对路径兜底",
        [(AGENT_LOOP, CONFIG_META,
          r"""            var meta = new SessionCreationMeta { Cwd = agent.Cwd ?? "/fallback/" + agent.ConfigId };""")],
        [T2],
    ),
    (
        # ⚠️ 条件化窄变异：只在"seed 含 tool/call"时丢最后一条 ⇒ 上游 :1957 的夹具
        # 是唯一一份带工具调用的完整回合，本仓其余 seed 判据都是简单事件 ⇒ 零 collateral。
        "M6 带工具调用的重放种子丢掉最后一条事件",
        [(SESSION_STORE, SEED_ARGUMENT,
          r"""        return Session.Create(
            sessionId,
            create?.Seed is { } sourceSeed
                && System.Linq.Enumerable.Any(sourceSeed, e => e.Type == SessionEventTypes.ToolCall)
                    ? System.Linq.Enumerable.ToArray(
                        System.Linq.Enumerable.Take(sourceSeed, sourceSeed.Count - 1))
                    : create?.Seed,""")],
        [T3],
    ),
    (
        # ⚠️ 宽变异：把 end-seed 判断整个反转，所有 seed／恢复路径都受影响。
        # 按实测记 collateral，不冒充判别性证明。
        # ⚠️ 七条 extra 全是同一个因的既有落点：这些恢复／修复／物理尾部判据都逐字判了
        # 活会话快照末尾的 `session/end-seed` 或整段类型序列（§243／§244／§245／§246）。
        "M7 重放构造的 end-seed 判断反转",
        [(SESSION, END_SEED_CONDITION,
          r"""            && (_log.Count == 0 || _log[^1] is SessionEndSeedEvent))""")],
        [T3,
         "ACreatedAgentStoresItsSeedAndLiveTurnDurablyThroughItsHandle",
         "AResumedSessionStoresItsRepairSuffixDurablyBeforePublication",
         "ResumeAppendsInterruptedTurnClosersDurablyThroughTheHandle",
         "ResumeAwaitsSetupWhileUnpublishedThenPublishesInOrder",
         "ResumeClosesAnInterruptedToolCallDurably",
         "ResumeOverATornPhysicalTailContinuesFromTheCommittedPrefix",
         "ResumeReloadsAPersistedSessionAndContinuesHistoryAndTurnNumbering"],
    ),
    (
        # ⚠️ 条件化窄变异：只在"完整工具回合"历史上多补一条 end-seed ⇒
        # 上游三格仍绿（末尾还是 end-seed、派生不受影响），只有 T3 的补格红。
        # ⚠️ 收窄没消掉 collateral：第一版只判 `tool/call`，`ResumeClosesAnInterruptedToolCallDurably`
        # 的中断种子里也有 tool/call；加上 `tool/result` 仍命中——**恢复路径自己会把
        # tool/result 补齐**，于是条件成立。按实测承认它是同一个因的既有落点，
        # 不再为凑零 collateral 无限量身收窄；T3 的判别性由 M6 独立证明。
        "M8 完整工具回合的重放多补一条 end-seed",
        [(SESSION, END_SEED_APPEND,
          r"""            if (System.Linq.Enumerable.Any(_log, e => e.Type == SessionEventTypes.ToolCall)
                && System.Linq.Enumerable.Any(_log, e => e.Type == SessionEventTypes.ToolResult))
            {
                Append(new SessionEndSeedEvent());
            }

            Append(new SessionEndSeedEvent());""")],
        [T3, "ResumeClosesAnInterruptedToolCallDurably"],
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
        (OUT.parent / f"mut-config-injection-replay-{label.split()[0]}.txt").write_text(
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
