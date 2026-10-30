"""§179 的变异测试（B3.4d：`packages/core/agent` 里不碰注册表的三片）。

模板照 §178 那份（`mutate_promptscope.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

一片一条通道（`Dsh.AgentLoop.Tests`），只动本片新写的三个文件：
`ConsumedWork.cs`、`AgentEvents.cs`、`ModelSelection.cs`。
`inbox`（§173）与两处投影（§174）的判据不在这里重打。

  M1  删掉"只插不删的拼接不算认领"那道守卫
  M2  取消时不再看"有没有留下替换"
  M3  认领记到隔壁回合头上
  M4  `completed` 之外的结束方式一律算交代（把 completed 也算进去）
  M5  `blocked` 不算交代
  M6  回合关闭时的"走进过一步"与"认领过且交代"改成与
  M7  交代回合不再吸收更早的丢弃
  M8  分发不过滤监听器
  M9  分发载体丢掉作用域键
  M10 通知改走 cordis 的 emit（不隔离监听器失败）
  M11 不再观察已返回任务的失败
  M12 摊平返回值时漏掉 `Task<object>` 这一支
  M13 装配时先委派再读选择
  M14 装配不再写回快照
  M15 请求保留继承来的推理强度
  M16 请求用 Current 而不是 Assembled
  M17 同路由判据只看 provider
  M18 已取消的一步也补通知
  M19 空批次判据只看"第一步"
  M20 空批次判据整个不算
  M21 通知监听器不抢到瀑布最外层
  M22 路由称呼一律带 provider 名
  M23 切模型通知的来源没有写侧分支（落盘当场抛）
  M24 切模型通知的来源没有读侧分支（读回来变成不透明来源）
  M25 "有没有丢下活"的初值翻成真
  M26 串行分发不等监听器（发完就返回）

⚠️ M23 / M24 打的是 `Dsh.Session.Json` 的两支，跑的是 `Dsh.AgentLoop.Tests`
（那条回环判据住在那儿：`SessionMessageNode.Encode` / `ReadUser` 是公开的桥）。
**`Dsh.Session.Json.Tests` 不在这条通道里**——那一片的判据由它自己的变异轮负责。

⚠️ M4 / M5 打的是同一行 `AccountsForClaim` 的两个方向，M8 / M9 打的是路由的两半
（"过不过滤"与"带不带键"）——**必须分开打**：任何一半写成恒真/恒假，
另一半都会让大部分用例保持绿。

实测见脚本末尾的 VERDICT TABLE。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {
    "agent": REPO / "src" / "Dsh.AgentLoop",
    "json": REPO / "src" / "Dsh.Session.Json",
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net10.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-agentglue-pristine"
LOCK = PRISTINE.parent / "mut-agentglue.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-agentglue-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

WORK = "ConsumedWork.cs"
EVENTS = "AgentEvents.cs"
MODEL = "ModelSelection.cs"

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
NO_WORK = "ReportsNothingForALogThatConsumedNoWork"
STEPPED = "ReportsTheLatestTurnThatEnteredAModelStep"
FAILED_CLAIM = "ReportsATurnThatClaimedItsInputAndThenFailedBeforeAnyStep"
STOPPED_CLAIM = "ReportsATurnThatClaimedItsInputAndWasThenStoppedBeforeAnyStep"
NO_CLAIM = "IgnoresATurnStoppedFailedOrRejectedWithoutTakingAnyInput"
REJECTED_CLAIM = "ReportsATurnWhoseClaimedInputAPreStepRejectionDiscarded"
EMPTIED_CLAIM = "IgnoresAClaimItsOwnTurnEmptied"
MID_SUFFIX = "CreditsAClaimWithNoOpenTurnToNoTurnAtAll"
ENQUEUED = "IgnoresAnEnqueueInsideATurnEvenWhenTheTurnThenFails"
DROPPED = "ReportsWorkCancelledOutOfTheInboxAfterTheLastAccountingTurn"
REPLACED = "KeepsAReplacementPendingRatherThanCountingItAsDropped"
ABSORBED = "LetsALaterAccountingTurnAbsorbAnEarlierDrop"

CONTAINS = "ContainsEachSynchronousThrowAndReturnedTaskFailure"
SERIAL = "DispatchesSerialListenersWithTheFusedAgentSubject"
SCOPED = "DeliversEachAgentEventOnlyToListenersInsideItsOwnScope"

SNAPSHOT = "SnapshotsPromptVariablesAndRequestRoutingTogetherThenDisposesItsListeners"
ANNOUNCES = "AnnouncesSameProviderAndCrossProviderRouteChangesFromTheAssembledSelection"
NO_NOTICE = "DoesNotAnnounceInitialSameRouteEffortOnlyRejectedAbortedOrDisposedSteps"
EMPTY = "PreservesEmptyNoCallDecisionsAndAnnouncesAnEmptyToolContinuation"
ORDER_INSIDE = "SnapshotsTheSelectionBeforeDelegatingIntoTheWaterfall"
ORDER_OUTSIDE = "AddsItsNoticeAfterListenersThatRewriteTheStepBatch"
SOURCE_KIND = "MarksTheSwitchNoticeWithItsOwnSourceKindAndReadableSummary"
ROUND_TRIP = "RoundTripsTheSwitchNoticeThroughTheSessionJsonBridge"

MUTATIONS = [
    (
        "M1 删掉\"只插不删的拼接不算认领\"那道守卫",
        [(WORK,
          """                    if (spliced.RemovedCount is null)
                    {
                        break;
                    }

""",
          "")],
        [ENQUEUED],
    ),
    (
        "M2 取消时不再看\"有没有留下替换\"",
        [(WORK,
          "                        droppedUnrun |= spliced.Inserted.Count == 0;",
          "                        droppedUnrun = true;")],
        [REPLACED],
    ),
    (
        "M3 认领记到隔壁回合头上",
        [(WORK,
          "                        claimed.Add(turn);",
          "                        claimed.Add(turn + 1);")],
        [FAILED_CLAIM, STOPPED_CLAIM, REJECTED_CLAIM],
    ),
    (
        "M4 completed 之外的结束方式一律算交代（把 completed 也算进去）",
        [(WORK,
          "    private static bool AccountsForClaim(TurnEndReason reason) => reason is not CompletedTurnEnd;",
          "    private static bool AccountsForClaim(TurnEndReason reason) => true;")],
        [EMPTIED_CLAIM],
    ),
    (
        "M5 blocked 不算交代",
        [(WORK,
          "    private static bool AccountsForClaim(TurnEndReason reason) => reason is not CompletedTurnEnd;",
          "    private static bool AccountsForClaim(TurnEndReason reason)\n"
          "        => reason is not (CompletedTurnEnd or BlockedTurnEnd);")],
        [REJECTED_CLAIM],
    ),
    (
        "M6 回合关闭时的\"走进过一步\"与\"认领过且交代\"改成与",
        [(WORK,
          "                    if (stepped.Remove(closing.Turn)\n"
          "                        || (claimed.Remove(closing.Turn) && AccountsForClaim(closing.Reason)))",
          "                    if (stepped.Remove(closing.Turn)\n"
          "                        && (claimed.Remove(closing.Turn) && AccountsForClaim(closing.Reason)))")],
        [STEPPED],
    ),
    (
        "M7 交代回合不再吸收更早的丢弃",
        [(WORK,
          "                        droppedUnrun = false;\n",
          "")],
        [ABSORBED],
    ),
    (
        "M8 分发不过滤监听器",
        [(EVENTS,
          "        return new AgentEvents(ctx.Filtered((carrier ?? Carrier(agent)).Admits), agent);",
          "        _ = carrier;\n        return new AgentEvents(ctx, agent);")],
        [SCOPED],
    ),
    (
        "M9 分发载体丢掉作用域键",
        [(EVENTS,
          "        return ScopedCarrier.Target(agent, agent);",
          "        return ScopedCarrier.Target(agent, null);")],
        [SCOPED],
    ),
    (
        "M10 通知改走 cordis 的 emit（不隔离监听器失败）",
        [(EVENTS,
          """        var args = new object?[] { payload };
        foreach (var callback in _filtered.ResolveListeners(name, args))
        {
            try
            {
                if (callback(args) is Task pending)
                {
                    _ = pending.ContinueWith(
                        task => Warn($"agent event \\"{name}\\" listener rejected: {Describe(task.Exception)}"),
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
            }
            catch (Exception error)
            {
                Warn($"agent event \\"{name}\\" listener threw: {Describe(error)}");
            }
        }""",
          """        var args = new object?[] { payload };
        _filtered.Emit(name, args);""")],
        [CONTAINS],
    ),
    (
        "M11 不再观察已返回任务的失败",
        [(EVENTS,
          """                if (callback(args) is Task pending)
                {
                    _ = pending.ContinueWith(
                        task => Warn($"agent event \\"{name}\\" listener rejected: {Describe(task.Exception)}"),
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }""",
          "                _ = callback(args);")],
        [CONTAINS],
    ),
    (
        "M12 摊平返回值时漏掉 Task<object> 这一支",
        [(EVENTS,
          """            case Task<object> boxed:
                return (T)(await boxed.ConfigureAwait(false))!;
""",
          "")],
        # 漏掉这一支之后，异步监听器的返回值落到 `default` ⇒ 抛。模型选择三条异步路径全炸。
        [ORDER_OUTSIDE, SNAPSHOT, ANNOUNCES],
    ),
    (
        "M13 装配时先委派再读选择",
        [(MODEL,
          """        var selected = selection.Current;
        var assembled = (PromptAssembly)next()!;""",
          """        var assembled = (PromptAssembly)next()!;
        var selected = selection.Current;""")],
        [ORDER_INSIDE],
    ),
    (
        "M14 装配不再写回快照",
        [(MODEL,
          "        selection.Assembled = selected;\n",
          "")],
        [SNAPSHOT, ANNOUNCES, EMPTY],
    ),
    (
        "M15 请求保留继承来的推理强度",
        [(MODEL,
          "            ReasoningEffort = selected.ReasoningEffort,",
          "            ReasoningEffort = resolved.ReasoningEffort,")],
        [SNAPSHOT],
    ),
    (
        "M16 请求用 Current 而不是 Assembled",
        [(MODEL,
          """        var resolved = await AgentEvents.SettleAsync<LlmCallConfig>(pending).ConfigureAwait(false);
        var selected = selection.Assembled;""",
          """        var resolved = await AgentEvents.SettleAsync<LlmCallConfig>(pending).ConfigureAwait(false);
        var selected = selection.Current;""")],
        [SNAPSHOT],
    ),
    (
        "M17 同路由判据只看 provider",
        [(MODEL,
          """    private static bool SameRoute(ModelSelection left, LlmCallConfig right) =>
        string.Equals(left.Provider, right.Provider, StringComparison.Ordinal)
        && string.Equals(left.Model, right.Model, StringComparison.Ordinal);""",
          """    private static bool SameRoute(ModelSelection left, LlmCallConfig right) =>
        string.Equals(left.Provider, right.Provider, StringComparison.Ordinal);""")],
        [ANNOUNCES, NO_NOTICE],
    ),
    (
        "M18 已取消的一步也补通知",
        [(MODEL,
          "        if (decision is not EnterPreStep enter || payload.Signal.IsCancellationRequested)",
          "        if (decision is not EnterPreStep enter)")],
        [NO_NOTICE],
    ),
    (
        "M19 空批次判据只看\"第一步\"",
        [(MODEL,
          "        if (enter.Messages.Count == 0 && (payload.Step == 1 || payload.Messages.Count > 0))",
          "        if (enter.Messages.Count == 0 && payload.Step == 1)")],
        [EMPTY],
    ),
    (
        "M20 空批次判据整个删掉",
        [(MODEL,
          """        if (enter.Messages.Count == 0 && (payload.Step == 1 || payload.Messages.Count > 0))
        {
            return decision;
        }

""",
          "")],
        [ANNOUNCES, EMPTY],
    ),
    (
        "M21 通知监听器不抢到瀑布最外层",
        [(MODEL,
          "agentCtx.On(AgentEventNames.PreStep, args => Announce(args, selection), prepend: true);",
          "agentCtx.On(AgentEventNames.PreStep, args => Announce(args, selection), prepend: false);")],
        [ORDER_OUTSIDE],
    ),
    (
        "M22 路由称呼一律带 provider 名",
        [(MODEL,
          """        string.Equals(provider, otherProvider, StringComparison.Ordinal)
            ? model
            : $"{provider}/{model}";""",
          """        string.Equals(provider, otherProvider, StringComparison.Ordinal)
            ? $"{provider}/{model}"
            : $"{provider}/{model}";""")],
        [ANNOUNCES],
    ),
    (
        "M23 切模型通知的来源没有写侧分支",
        [("json:MessageJson.cs",
          """        ModelSelectionMessageSource selection => SessionJson.Object(
            [("kind", new SessionJsonString(selection.Kind)), .. FormEntries(selection.Form)]),
""",
          "")],
        [ROUND_TRIP],
    ),
    (
        "M24 切模型通知的来源没有读侧分支",
        [("json:MessageReader.cs",
          "            ModelSelectionMessageSource.KindValue => new ModelSelectionMessageSource { Form = form },\n",
          "")],
        [ROUND_TRIP],
    ),
    (
        "M25 「有没有丢下活」的初值翻成真",
        [(WORK,
          "        var droppedUnrun = false;",
          "        var droppedUnrun = true;")],
        [NO_WORK, REPLACED],
    ),
    (
        "M26 串行分发不等监听器（发完就返回）",
        [(EVENTS,
          "        object?[] args = [new AgentTurnStoppingPayload { Agent = _agent, Turn = turn, Signal = signal }];\n"
          "        return _filtered.SerialAsync(AgentEventNames.TurnStopping, args);",
          "        object?[] args = [new AgentTurnStoppingPayload { Agent = _agent, Turn = turn, Signal = signal }];\n"
          "        _ = _filtered.SerialAsync(AgentEventNames.TurnStopping, args);\n"
          "        return Task.CompletedTask;")],
        [SERIAL],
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


def target_of(filename):
    tag, sep, name = filename.partition(":")
    return SOURCES[tag] / name if sep else SOURCES["agent"] / filename


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    for tag, source in SOURCES.items():
        bucket = PRISTINE / tag
        bucket.mkdir(parents=True)
        for path in source.glob("*.cs"):
            shutil.copy2(path, bucket / path.name)


def restore():
    for tag, source in SOURCES.items():
        for path in (PRISTINE / tag).iterdir():
            target = source / path.name
            shutil.copyfile(path, target)
            os.utime(target, None)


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
            return match
        # 本地化的那一份（`dotnet test` 走的是它）：失败 / 通过 / 已跳过 / 总计
        match = re.search(r"失败:\s*(\d+)，通过:\s*(\d+)，已跳过:\s*(\d+)，总计:\s*(\d+)", line)
        if match:
            failed, passed, skipped, total = (int(match.group(i)) for i in (1, 2, 3, 4))
            return re.match(
                r"(?P<all>.*)",
                f"Total: {total}, Errors: 0, Failed: {failed}, Skipped: {skipped}",
            )
    return None


def check_fragments():
    problems = 0
    for label, patches in ((entry[0], entry[1]) for entry in MUTATIONS):
        for filename, old, _new in patches:
            target = target_of(filename)
            if not target.exists():
                print(f"{label}: MISSING FILE {target}", flush=True)
                problems += 1
                continue
            count = target.read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x in {filename}: {old.strip()[:70]!r}", flush=True)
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
    total = sum(1 for tag in SOURCES for _ in (PRISTINE / tag).iterdir())
    print(f"pristine snapshot: {total} files over {len(SOURCES)} dirs", flush=True)

    # 先确认基线是绿的：否则后面每一格的红都不可信。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    base = summary(out)
    print(f"BASELINE TEST: {base.group(0) if base else '<no summary line>'}", flush=True)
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
            target = target_of(filename)
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times in {filename}: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8", newline="")
            os.utime(target, None)

        if bad is not None:
            print(f"{label}: INVALID -- {bad}", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            errors = [line.strip() for line in out.splitlines() if " error " in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        landed = [name for name in expected if name in reds]
        state = "RED" if code != 0 or reds else "GREEN"
        print(f"{label}: {state} | failed={reds} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    tail = summary(out)
    print(f"RESTORE TEST: {tail.group(0) if tail else '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
