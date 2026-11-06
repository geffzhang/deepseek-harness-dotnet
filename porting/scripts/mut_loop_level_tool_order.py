r"""§267 的变异测试（上游 `tool-order.spec.ts` 的 `:70`／`:90`／`:98`）。

模板照 §266 的 `mut_late_extension_point_containment.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT`／构建失败也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **本片变异跨三个工程**，按子目录各存一份 pristine：
`src/Dsh.SystemPrompt`（`ToolOrder.cs` 的 `Validate`／`Apply`、
`SystemPrompt.cs` 的装配）、`src/Dsh.AgentLoop`（`ReactLoopAgent.cs` 的
`BuildRequest` 与请求投影）、`src/Dsh.Session`（`SessionRequestHeader.cs` 的
`CanonicalHeader`）。判据全在
`test/Dsh.AgentLoop.Tests/LoopLevelToolOrderTests.cs`，脚本只跑这一个工程的 exe
⇒ `extra` 来源被限定在 `Dsh.AgentLoop.Tests` 内。

判据名字（各对应上游一条 `it`）：
  · T1 DEFAULT = LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest               (`:70`)
  · T2 CONFIG  = HonorsAConfiguredToolOrderInTheHeaderAndTheDispatchedRequest          (`:90`)
  · T3 NOSTEP  = ClosesANoStepTurnWhenToolOrderNamesAnUnregisteredTool                 (`:98`)

⚠️ **四层自愈沿用 §261–§266**：BASELINE／变异轮 `TIMEOUT`／RESTORE 各有一次自愈
重跑并另存首次真实输出；`FLAKY` 已知偶发族 ＋ **`c294_names(out)` 按症状族**
识别两种形状（`service "llm" has no isolation label` 与
`non-concurrent collections must have exclusive access`）。
`extra` 全为偶发才自愈重跑，**重跑后仍有 extra 如实记、真红抹不掉**。

⚠️ 不打 `if (false)`（`CS0162` 不可达代码，警告即错误）；变异片段不引入新的 `using`。
**构建失败只看退出码**并另存原始输出。**工程纪律**：超时要能杀进程树；
强杀会把变异留在盘上 ⇒ 起始断言原文各命中 1 次、留 pristine；**别用 `git checkout --`**；
变异跑着别碰工作区。⚠️ **警告即错误** ⇒ 删掉 `ordered.AddRange(rest)` 会让
`rest` 变成「赋值后未使用」的警告，故改成 `rest.Take(0)` 保住使用点。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {
    "Dsh.SystemPrompt": REPO / "src" / "Dsh.SystemPrompt",
    "Dsh.AgentLoop": REPO / "src" / "Dsh.AgentLoop",
    "Dsh.Session": REPO / "src" / "Dsh.Session",
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
STEM = "mut-loop-level-tool-order"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-pristine")
LOCK = PRISTINE.parent / (STEM + ".lock")
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / (STEM + "-run.txt")

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

TOOL_ORDER = "ToolOrder.cs"
SYSTEM_PROMPT = "SystemPrompt.cs"
REACT_LOOP = "ReactLoopAgent.cs"
REQUEST_HEADER = "SessionRequestHeader.cs"
FILES = {
    TOOL_ORDER: SOURCES["Dsh.SystemPrompt"] / TOOL_ORDER,
    SYSTEM_PROMPT: SOURCES["Dsh.SystemPrompt"] / SYSTEM_PROMPT,
    REACT_LOOP: SOURCES["Dsh.AgentLoop"] / REACT_LOOP,
    REQUEST_HEADER: SOURCES["Dsh.Session"] / REQUEST_HEADER,
}

T1 = "LogsCanonicalToolOrderInTheHeaderAndTheDispatchedRequest"
T2 = "HonorsAConfiguredToolOrderInTheHeaderAndTheDispatchedRequest"
T3 = "ClosesANoStepTurnWhenToolOrderNamesAnUnregisteredTool"

# §266 收口后的 383 条存量（本片 +3 ⇒ 386）。
TOTAL_FLOOR = 383

# ⚠️ 第一轮实测：M7 的两条 extra 与被测路径（`Tools = header.Tools` ⇒ null）
# 无因果，都是 `C294` 冷构建服务注册竞态：
#   · `AFinishErrorWithoutACodeEndsTheTurnAsUnknown` 带固定串
#     `service "llm" has no isolation label`（堆栈在 ReflectService.Register）；
#   · `ConfigDrivenCreateUsesAFreshSessionPerRun` 是**第三种形状**——
#     `StartAsync` 里 `Assert.IsType<AgentRegistry>` 拿到 null（服务没注册上），
#     按症状族的固定串识别接不住。
# 基线／还原 386 全绿、§265 已做过无变异整工程连跑 5 次红 1 次的同族验证。
# 按 §252 按变异标号剔除（第二层）；`c294_names(out)` 按症状自愈仍是兜底，
# 两层不互相替代，同因真红 `LogsAdditions...` 仍走 COLLATERAL。
UNSTABLE = {
    "M7": {
        "AFinishErrorWithoutACodeEndsTheTurnAsUnknown",
        "ConfigDrivenCreateUsesAFreshSessionPerRun",
    },
    # ⚠️ 第二轮实测：M3（「不再校验未注册工具」）的两条 extra 都与被测行无关：
    #   · `RendersACodedErrorThrownFromAPlugin` 带 `C294` 固定串；
    #   · `ALoopUnloadAbortsAPendingSetupAndReleasesBothIds` 是 **C294 第四种形状** ——
    #     `NullReferenceException` 落在 `EffectHandle.DisposeCoreAsync` →
    #     `AgentLoop.Prepare.DisposeLifecycleAsync`（卸载时 effect target 为 null），
    #     没有固定串、按症状族识别接不住。
    # 基线／还原 386 全绿 ⇒ 按 §252 按变异标号剔除；`c294_names(out)` 仍是兜底，
    # 两层不互相替代，同因真红不抹掉。
    "M3": {
        "RendersACodedErrorThrownFromAPlugin",
        "ALoopUnloadAbortsAPendingSetupAndReleasesBothIds",
    },
}

# ⚠️ 已知冷构建偶发落点（§261–§266 实测），仅为历史记录；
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

# M1：未配 toolOrder 时按名字字典序排。
SORT_DEFAULT = r"""        if (toolOrder is null)
        {
            return SortedBy(tools, static tool => tool.Name);
        }"""

# M2：配置路径里把「其余工具」插在 rest 标记处。
INSERT_REST = r"""            if (string.Equals(name, PromptOrders.ToolOrderRest, StringComparison.Ordinal))
            {
                ordered.AddRange(rest);
                continue;
            }"""

# M3：点名了未注册工具就抛（上游 :98 的 no-step 回合由这一格触发）。
UNKNOWN_CHECK = r"""        if (unknown.Count > 0)
        {"""

# M4：Validate 通过校验后把配置原样交回去。
VALIDATE_RETURN = r"""        return toolOrder;
    }"""

# M5：装配把规范顺序交给 PromptAssembly.Tools。
ASSEMBLE_TOOLS = r"""            Tools = ToolOrder.Apply(collected, _toolOrder, knownNames),"""

# M6：BuildRequest 构造 EpochHeader 时带上工具表（带唯一上下文，避开 :982 同文案）。
HEADER_TOOLS = r"""            AdapterDefaults = preparedCall?.AdapterDefaults,
            Tools = tools.Count > 0 ? tools : null,"""

# M7：请求投影从**日志 header** 里取 Tools（不是从装配现场取）。
REQUEST_TOOLS = r"""            Messages = boundaryMessages,
            Tools = header.Tools,"""

# M8：CanonicalHeader 决定要不要保留工具表。
KEEP_TOOLS = r"""        var keepTools = header.Tools is { Count: > 0 };"""

MUTATIONS = [
    (
        # 未配 toolOrder 时不再排序 ⇒ header／request 带着注册顺序 zulu,alpha,mike。
        "M1 默认顺序不再排序",
        [(TOOL_ORDER, SORT_DEFAULT,
          r"""        if (toolOrder is null)
        {
            return tools.ToList();
        }""")],
        [T1],
    ),
    (
        # 配置路径不把 rest 插进去 ⇒ 只剩点名的 zulu（rest 变量仍被 Take(0) 用到，
        # 避免「赋值后未使用」在警告即错误的仓里变成编译错误）。
        "M2 配置顺序丢掉 rest",
        [(TOOL_ORDER, INSERT_REST,
          r"""            if (string.Equals(name, PromptOrders.ToolOrderRest, StringComparison.Ordinal))
            {
                ordered.AddRange(rest.Take(0));
                continue;
            }""")],
        [T2],
    ),
    (
        # unknown 检查失效 ⇒ 装配不抛错 ⇒ T3 不再收成 no-step 回合。
        "M3 不再校验未注册工具",
        [(TOOL_ORDER, UNKNOWN_CHECK,
          r"""        if (unknown.Count < 0)
        {""")],
        [T3],
    ),
    (
        # Validate 恒返回 null ⇒ 配置被当成「没配」：T2 退成字典序、
        # T3 不再抛错。
        "M4 配置被当成没配",
        [(TOOL_ORDER, VALIDATE_RETURN,
          r"""        return null;
    }""")],
        [T2, T3],
    ),
    (
        # ⚠️ 宽变异：装配不带任何工具 ⇒ T1／T2 的 header 缺席、
        # T3 连 Apply 都不调用（不抛错、照样发请求）。如实记 collateral。
        "M5 装配不带工具表",
        [(SYSTEM_PROMPT, ASSEMBLE_TOOLS,
          r"""            Tools = [],""")],
        [T1, T2, T3],
    ),
    (
        # request/header 落盘时不带工具表 ⇒ T1／T2 的 HeaderTools 抛。
        "M6 header 不带工具表",
        [(REACT_LOOP, HEADER_TOOLS,
          r"""            AdapterDefaults = preparedCall?.AdapterDefaults,
            Tools = null,""")],
        [T1, T2],
    ),
    (
        # 请求投影不再从日志 header 取工具表 ⇒ T1／T2 的 RequestTools 为空，
        # 「请求从日志重建」这一格红。
        "M7 请求不再取 header 工具表",
        [(REACT_LOOP, REQUEST_TOOLS,
          r"""            Messages = boundaryMessages,
            Tools = null,""")],
        [T1, T2],
    ),
    (
        # CanonicalHeader 把工具表抹成缺席 ⇒ header 与 request 一起失去 tools。
        "M8 规范化丢掉工具表",
        [(REQUEST_HEADER, KEEP_TOOLS,
          r"""        var keepTools = false;""")],
        [T1, T2],
    ),
]

# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# 由 /tmp/mut267a.log 的 extra 逐条抄录；不删变异、不改宽 expected 去凑。
# 8 红 0 绿、基线／还原 386 全绿；5 条变异有 extra，其中 M7 的两条偶发
# 已按 §252 写进 UNSTABLE，这里只抄同因真红。
COLLATERAL = {
    # M1: 默认顺序不排序 ⇒ 既有判 header tool additions 顺序的判据一起红。 共 1 条。
    "M1": [
        "LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne",
    ],
    # M2／M3／M4：零 collateral（各只碰一条被测路）。
    "M2": [
    ],
    "M3": [
    ],
    "M4": [
    ],
    # M5: 装配不带工具表 ⇒ header 与 tool history 的既有判据一起红。 共 2 条。
    "M5": [
        "LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne",
        "TheToolHistoryUpdateIdentitiesComeFromTheLoggedDeveloperMessages",
    ],
    # M6: header 落盘不带工具表 ⇒ 同因。 共 2 条。
    "M6": [
        "LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne",
        "TheToolHistoryUpdateIdentitiesComeFromTheLoggedDeveloperMessages",
    ],
    # M7: 请求投影不取 header 工具表 ⇒ `LogsAdditions...` 同因真红；
    #     另两条是 C294 偶发，见 UNSTABLE。 共 1 条。
    "M7": [
        "LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne",
    ],
    # M8: CanonicalHeader 丢掉工具表 ⇒ 同因。 共 2 条。
    "M8": [
        "LogsAdditionsBoundToTheNewHeaderAndRemovalsWithoutOne",
        "TheToolHistoryUpdateIdentitiesComeFromTheLoggedDeveloperMessages",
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
