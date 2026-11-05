r"""§256 的变异测试（上游 `coverage-edges.spec.ts` 的 `:54`／`:87`／`:224`／`:373`）。

模板照 §255 的 `mut_turn_boundary_failsafe.py`，硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental`
重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出
另存一份（`TIMEOUT` 也另存）、脚本末尾从 pristine 还原并重建。

⚠️ **跨两个工程**：`src/Dsh.AgentLoop`（`ToolCallScheduler.cs` 的 `ParseArguments`／
`AppendToolCall`／`ErrorOf`／`MetaOf`）、`src/Dsh.Tools`（`ToolRuntime.cs` 的
`Output.PresentationMeta` 投影出口、`ToolOutcomes.cs` 的 `InfoOf`）。`SOURCES` 按子目录各存
一份，`--no-incremental` 会沿 ProjectReference 重建并把新 DLL copy 进测试输出目录。判据全在
`test/Dsh.AgentLoop.Tests/ToolResultPayloadTests.cs`，脚本只跑这一个工程的 exe ⇒
`extra` 只可能来自这个工程内的既有判据。

判据名字（各对应上游一条 `it`）：
  · T1 RAW     = PassesThroughNonJsonArgumentsWithoutCrashing                (`:54`)
  · T2 EMPTY   = UsesAnEmptyObjectWhenToolCallArgumentsAreEmpty             (`:87`)
  · T3 ERROR   = ForwardsAToolHarnessErrorOntoTheToolResultEvent            (`:224`)
  · T4 META    = RecordsAPresentationMetaPayloadOnTheToolResultEvent        (`:373`)

⚠️ **T1/T2 的两条缝要分开打**（`tool/call` 记的是 block 原文，不经过解析）：
  · M1 只改 `ParseArguments` 的 `catch (JsonException)` ⇒ 主断言 `tool/call.Arguments`
    仍绿，只有补格「交给工具运行时的 `Arguments` 是原文」红；
  · M2 只改 `ParseArguments` 的空串分支 ⇒ 只有 T2 的「空字典」补格红；
  · M3 改 `AppendToolCall` 交给 `ToolCallEvent` 的那一格 ⇒ 主断言红。
  三条都红才说明「参数原文」与「解析结果」两个观察面各自有牙齿，而不是同一格凑巧对。

⚠️ **T3/T4 的「同一个因、两个接缝」**（§252）：
  · M4／M5 打 `ToolCallScheduler.ErrorOf`（结果 → 事件载荷的投影），
    M8 打 `ToolOutcomes.InfoOf`（异常 → 结构化身份的源头）⇒ 两条都红才叫覆盖整条链；
  · M6 打 `ToolCallScheduler.MetaOf`，M7 打 `ToolRuntime` 产出 `meta` 的那一格，
    同理分别钉「读」与「写」两端。

⚠️ **不打 `if (false)`**（`CS0162` 不可达代码，警告即错误）；改条件一律写"判断反转"
或"换掉那一格的值"。变异片段不引入新的 `using`，全用文件里已有的类型与全限定名。
⚠️ **M7 把 `meta = snapshot` 改成 `null` 时要 `_ = snapshot;`**：`out var snapshot`
之后不再使用会触发警告即错误，凭空多一个未使用变量不是"变异失效"而是编译噪音。

**工程纪律**：超时要能杀进程树（Windows `shell=True`＋`capture_output` 只杀 `cmd`
⇒ 输出进临时文件 ＋ `taskkill /F /T`）；强杀会把变异留在盘上 ⇒ 起始断言原文各命中 1 次、
留 pristine；**别用 `git checkout -- <file>`**；变异跑着的时候别碰工作区。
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
    "Dsh.Tools": REPO / "src" / "Dsh.Tools",
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-tool-result-payload-pristine"
LOCK = PRISTINE.parent / "mut-tool-result-payload.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-tool-result-payload-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

SCHEDULER = "ToolCallScheduler.cs"
RUNTIME = "ToolRuntime.cs"
OUTCOMES = "ToolOutcomes.cs"
FILES = {
    SCHEDULER: SOURCES["Dsh.AgentLoop"] / SCHEDULER,
    RUNTIME: SOURCES["Dsh.Tools"] / RUNTIME,
    OUTCOMES: SOURCES["Dsh.Tools"] / OUTCOMES,
}

# ── 本片四条 ──────────────────────────────────────────────────────────────
T1 = "PassesThroughNonJsonArgumentsWithoutCrashing"
T2 = "UsesAnEmptyObjectWhenToolCallArgumentsAreEmpty"
T3 = "ForwardsAToolHarnessErrorOntoTheToolResultEvent"
T4 = "RecordsAPresentationMetaPayloadOnTheToolResultEvent"

# 整个测试工程的规模下限：§255 收口后的 349 条存量（本片 +4 ⇒ 353）。
TOTAL_FLOOR = 349

# 时序依赖的既有落点：第一轮先留空，若两轮不一致先查夹具竞态再按 §252 口径写。
UNSTABLE = {}

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────

# M1：坏 JSON 原文交给工具（而不是被换成空对象）。
PARSE_CATCH = r"""        catch (JsonException)
        {
            return raw;
        }"""

# M2：空参数串解析成空对象。
PARSE_EMPTY = r"""        if (string.IsNullOrEmpty(raw))
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal);
        }"""

# M3：tool/call 事件记的是 block 的原文。
APPEND_TOOL_CALL = r"""        _session.Append(new ToolCallEvent(turn, step, block.Id, block.Name, block.Arguments)).Seq;"""

# M4：结果 → 事件载荷的错误身份投影。
ERROR_OF = r"""    private static ToolResultError? ErrorOf(ToolExecutionResult result) => result switch
    {
        ToolExecutionResult.Failure { Error.Info: { } info } => new ToolResultError(info.Name, info.Code, info.Reason),
        _ => null,
    };"""

# M5：错误身份里的 Name 取类型名，不是 Code。
ERROR_NAME = r"""        ToolExecutionResult.Failure { Error.Info: { } info } => new ToolResultError(info.Name, info.Code, info.Reason),"""

# M6：结果 → 事件载荷的呈现元数据投影。
META_OF = r"""    private static object? MetaOf(ToolExecutionResult result) => result switch
    {
        ToolExecutionResult.Success success => success.Meta,
        ToolExecutionResult.Failure failure => failure.Meta,
        _ => null,
    };"""

# M7：ToolRuntime 把投影出来的快照交给成功结论。
META_SNAPSHOT = r"""            meta = snapshot;"""

# M8：异常 → 结构化身份的源头（只有 HarnessError 进这一格）。
INFO_OF = r"""    public static ToolErrorInfo? InfoOf(Exception error) =>
        HarnessErrors.IsHarnessError(error) && error is HarnessError harness
            ? new ToolErrorInfo(harness.Name, harness.Code)
            : null;"""

MUTATIONS = [
    (
        # 窄变异：坏 JSON 被替换成空对象 ⇒ tool/call 仍记原文、tool/result 仍有，
        # 只有补格 `Arguments == "not json"` 红。独立证明"上游没判的那一半"有牙齿。
        "M1 坏 JSON 参数被偷偷换成空对象",
        [(SCHEDULER, PARSE_CATCH,
          r"""        catch (JsonException)
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal);
        }""")],
        [T1],
    ),
    (
        # 窄变异：空串不再解析成空对象 ⇒ 工具被引擎拒，执行次数与 IsError 一起红。
        "M2 空参数串不再解析成空对象",
        [(SCHEDULER, PARSE_EMPTY,
          r"""        if (string.IsNullOrEmpty(raw))
        {
            return raw;
        }""")],
        [T2],
    ),
    (
        # 窄变异：只把 tool/call 事件的那一格原文换掉 ⇒ T1 主断言红。
        "M3 tool/call 事件不再记模型给的参数原文",
        [(SCHEDULER, APPEND_TOOL_CALL,
          r"""        _session.Append(new ToolCallEvent(turn, step, block.Id, block.Name, string.Empty)).Seq;""")],
        [T1],
    ),
    (
        # 窄变异：错误身份不再投影进 tool/result ⇒ Assert.IsType<ToolResultError> 红。
        "M4 tool/result 不再带结构化错误身份",
        [(SCHEDULER, ERROR_OF,
          r"""    private static ToolResultError? ErrorOf(ToolExecutionResult result) => result switch
    {
        _ => null,
    };""")],
        [T3],
    ),
    (
        # 窄变异：Name 取成 Code ⇒ 逐字判 `HarnessError` 的那一格红，Code 仍对。
        "M5 错误身份的 Name 取成 Code",
        [(SCHEDULER, ERROR_NAME,
          r"""        ToolExecutionResult.Failure { Error.Info: { } info } => new ToolResultError(info.Code, info.Code, info.Reason),""")],
        [T3],
    ),
    (
        # 窄变异：读 meta 的那一端恒返回 null ⇒ T4 主断言红。
        "M6 tool/result 不再读结论里的呈现载荷",
        [(SCHEDULER, META_OF,
          r"""    private static object? MetaOf(ToolExecutionResult result) => result switch
    {
        _ => null,
    };""")],
        [T4],
    ),
    (
        # 窄变异：写 meta 的那一端丢掉快照（投影器仍被调用两次）⇒ T4 主断言红。
        # 与 M6 构成「同一个因、两个接缝」，两条都红才叫覆盖整条链。
        "M7 ToolRuntime 丢掉 presentationMeta 的快照",
        [(RUNTIME, META_SNAPSHOT,
          r"""            _ = snapshot;
            meta = null;""")],
        [T4],
    ),
    (
        # 收窄：判断反转 ⇒ 普通 HarnessError 不再有 Info，T3 的 Error 为空。
        # 与 M4 构成「同一个因、两个接缝」。
        "M8 HarnessError 不再产生可路由身份",
        [(OUTCOMES, INFO_OF,
          r"""    public static ToolErrorInfo? InfoOf(Exception error) =>
        !HarnessErrors.IsHarnessError(error) && error is HarnessError harness
            ? new ToolErrorInfo(harness.Name, harness.Code)
            : null;""")],
        [T3],
    ),
]


# ── 第一轮实测的 collateral：同一个因、既有落点 ─────────────────────────────
# §254／§255 口径：按实测补进 expected 并逐条注明；不删变异、不改宽 expected 去凑、
# 不把变异收窄成只为判据定做的形状。零 collateral 的窄变异独立证明判别性。
#
# 第一轮 `/tmp/mut256a.log`：RED=8 GREEN=0 OTHER=0，基线／还原都是 `Total: 353`，
# 2 条带 extra（M4／M5）。逐格核原始输出确认**没有一处是夹具后果**：
#   · `ToolCallSchedulerTests.Details()` 读的正是 `ToolResultEvent.Error?.Name`／`?.Code`
#     （不是 `ToolExecutionResult`），而取消族四条判据逐字判合成结果的错误身份；
#   · M4（`ErrorOf` 恒 null）⇒ 四条都拿到 `null`，红在
#     `Expected: "ABORTED_BEFORE_DISPATCH" / Actual: null` 与 `"AbortError" / null`；
#   · M5（Name 取成 Code）⇒ 只有 `StartsNoCalls...` 逐字判 `Name == "AbortError"`
#     那条红（`Expected: "AbortError" / Actual: "ABORTED_BEFORE_DISPATCH"`），
#     其余三条只判 `Code`，而 Code 本身没被改 ⇒ 仍绿。形状完全对得上。
# 判别性由 M1／M2／M3／M6／M7／M8 六条零 collateral 窄变异独立证明，
# M4／M5 的 `missed=[]` 补上「同一个因、两个接缝」那一半。
COLLATERAL = {
    # M4：四条取消族判据都从 ToolResultEvent.Error 读 Code／Name，恒 null ⇒ 全红。
    "M4": [
        "DoesNotRunAnExclusiveBarrierAfterAParallelGroupAborts",
        "StartsNoCallsWhenTheSignalIsAlreadyAbortedBeforeAParallelGroup",
        "StopsReplenishingAfterAbortAndCommitsStartedResultsWithTheirContexts",
        "StopsStartingSiblingsWhenAbortFiresDuringOrderedPrepare",
    ],
    # M5：只有这一条逐字判 `Name == "AbortError"`；其余三条只判 Code（没被改）。
    "M5": ["StartsNoCallsWhenTheSignalIsAlreadyAbortedBeforeAParallelGroup"],
}

for _index, (_label, _patches, _expected) in enumerate(MUTATIONS):
    MUTATIONS[_index] = (_label, _patches, _expected + COLLATERAL.get(_label.split()[0], []))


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
            (OUT.parent / f"mut-tool-result-payload-{label.split()[0]}-timeout.txt").write_text(
                out, encoding="utf-8", errors="replace")
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        # ⚠️ 只记判据名会丢掉"红在哪一格"：每条变异的原始输出另存一份。
        (OUT.parent / f"mut-tool-result-payload-{label.split()[0]}.txt").write_text(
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
