"""§202 的变异测试（`interaction/user-approval`：审批接缝）。

模板照 §199 那份（`mutate_sandbox_policy.py`），五条硬要求原样保留：先 `rmtree` 再 `snapshot()`、
变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、
脚本末尾从 pristine 还原并重建。**基线绿了才拍快照**。

这一片的四个特点：

1. **两个源目录**（`src/Dsh.Approval` 与 `src/Dsh.Session.Json`）。后者只为三条线格式变异而进来：
   `callId`/`reason` 的"缺席"只存在于**写出去的字节**里，判据因此住在 `Dsh.Session.Json.Tests`。
2. **没有一条靠真实时间或网络**：两条用例里等 50 ms 是"让输家落定"，不是超时假设 ⇒ 不应出现 TIMEOUT。
3. **`SetApprovalPolicy` 的拒绝抛在 append 之前**，所以"删掉守卫"类变异的红是断言层面的，
   不是"编译不过"。
4. **`Session` 是封闭类型**，所以"append 失败"那一格（M8 之外）由重入守卫造，
   对应的判据不在变异表里——它判的是 `RequestAsync` 不吞异常，改了 `Session` 才会动它。
5. ⚠️ **跑之前不要手搓 pristine**：`snapshot()` 每次都从**当前源码**重拍（`rmtree` 之后），
   所以跑完那一轮 `restore()` 把带 `C296`–`C301` 注释的版本放回去。留一份旧的 pristine 在盘上
   会把注释一起抹掉（本片收尾时已删掉那份只用于一次运行的快照）。

  M1  RequestAsync 删掉"必须在打开的回合里"检查
  M2  HasOpenTurn 忘掉 turn/end 分支（关掉的回合看起来还是开的）
  M3  asked 事件不带 callId/reason
  M4  decided 事件用新 id（配对断掉）
  M5  never 闸门挪到派发之后
  M6  已中止信号的提前返回删掉
  M7  信号赢了之后结算成 rejected（取消被记成拒绝）
  M8  SettleAsync 的"同步结局"分支删掉
  M9  Task<object?> 一律当"没有决定"
  M10 Normalize 恒等（词表外的值原样放行）
  M11 派发处的同步抛不接
  M12 作用域载体的键用 agent.Id 而不是 agent 本身
  M13 派发不过作用域过滤器
  M14 SetPolicy 去掉"值没变就返回"
  M15 OverrideOf 改成第一条赢
  M16 上下文恒渲染 ask 正文
  M17 无装配主体时渲染 ask 正文（而不是空串）
  W1  编 asked 时无条件写两个可选键
  W2  编 asked 时先写 reason 再写 callId
  W3  读 decided 时越界结局落回 unavailable

⚠️ **故意不写的两条**：
① 取消竞速里 `TrySetResult` 改成 `SetResult`——`settled.Task` 在 abort 时已经完成，
   `SetResult` 抛出在 `ContinueWith` 的续体里，被丢弃，**一条判据都不会红**。
   "晚到的答案被丢弃"在这个承载物（`TaskCompletionSource`）上是由构造保证的，
   于是可观察的那一半改成 M7（结算成什么）与 M6（要不要先看信号）。
② `MessageJson` 删掉 `user-approval` 那一支——它会落到 `_` 默认臂并**抛**，
   而那条判据（`Encode_UserApprovalSourceWritesOnlyItsKind`）必然红；
   这不是"判据有牙齿"的证据，是"根本没编出来"。写进表只会记一条噪音。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

SOURCES = [
    REPO / "src" / "Dsh.Approval",
    REPO / "src" / "Dsh.Session.Json",
]

SUITES = {
    "approval": (
        REPO / "test" / "Dsh.Approval.Tests" / "Dsh.Approval.Tests.csproj",
        REPO / "test" / "Dsh.Approval.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Approval.Tests.exe",
    ),
    "wire": (
        REPO / "test" / "Dsh.Session.Json.Tests" / "Dsh.Session.Json.Tests.csproj",
        REPO / "test" / "Dsh.Session.Json.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Session.Json.Tests.exe",
    ),
}

PRISTINE = REPO / "porting" / "scripts" / "mut-approval-pristine"
LOCK = PRISTINE.parent / "mut-approval.lock"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

# ── 判据名字（只留方法名，报告里好读） ────────────────────────────────────
# ApprovalRequestTests
R_THROW_IDLE = "Request_ThrowsBeforeAppendingAnythingWhenNoTurnHasEverOpened"
R_THROW_CLOSED = "Request_ThrowsBetweenTurnsBecauseAClosedTurnDoesNotEncloseThePair"
R_FAIL_CLOSED = "Request_FailsClosedToUnavailableWhenNobodyListensAndAuditsThePair"
R_ABSENT = "Request_LeavesTheAbsentOptionalFieldsAbsent"
R_BORROW = "Request_BorrowsTheExactReadonlyRequestForScopedDispatchAndAudit"
R_ASKED_THROW = "Request_ContainsAnAskedObserverThrowAfterAppendAndStillCompletesThePair"
R_DECIDED_THROW = "Request_ContainsADecidedObserverThrowAfterAppendAndStillResolves"
R_SINGLE_SLOT = "Request_ReturnsTheFirstAnsweringListenerOutcome"
R_DELEGATE = "Request_LetsANonOwningListenerDelegateDownToTheFailClosedDefault"
R_SCOPES = "Request_DispatchesToGlobalAndMatchingScopedListenersOnly"
R_KEYED = "Request_KeysTheScopedDispatchToTheExactRequestAgent"
R_THROWING = "Request_ContainsAThrowingAnswererAsUnavailable"
R_ROGUE = "Request_NormalizesARogueNonVocabularyAnswerToUnavailable"
R_ABORTED = "Request_SettlesCancelledImmediatelyOnAnAlreadyAbortedSignalWithoutAskingAnyone"
R_MID_ABORT = "Request_ResolvesCancelledWhenTheSignalAbortsMidQuestionAndDiscardsTheLateAnswer"
R_LATE_REJECT = "Request_DiscardsALateRejectionAfterAbort"
R_FRESH_ID = "Request_IssuesAFreshIdPerRequest"
R_SYNC_OUTCOME = "Request_AcceptsASynchronousOutcomeFromAnAnswerer"
R_BOXED_OUTCOME = "Request_AcceptsAnOutcomeBoxedInsideATaskOfObject"
R_CAST_ENUM = "Request_NormalizesACastEnumerationOutsideTheVocabulary"

# ApprovalPolicyTests
P_FOLD = "OverrideOf_FoldsToTheLastEventOrNullWithoutOne"
P_VOCABULARY = "SetApprovalPolicy_RejectsAPolicyOutsideTheClosedVocabularyBeforeAppending"
P_DEFAULT = "Config_DefaultsASchemalessConstructionToAsk"
P_SYNC_THROW = "Request_ContainsAnAnswererThatThrowsSynchronouslyAsUnavailable"
P_NEVER = "Request_UnderNeverRejectsDeterministicallyWithoutConsultingAnyAnswerer"
P_BEFORE = "Request_UnderNeverDecidesFirstEvenAgainstAnAnswererRegisteredBeforeTheService"
P_PREPEND = "Request_UnderNeverIsUnbypassableEvenByAPrependedAnswerer"
P_OVERRIDE = "Request_ASessionOverrideOutranksTheConfiguredDefaultInBothDirections"
P_NOTICE = "SetPolicy_QueuesALivePolicySwitchForTheNextModelStep"
P_COMPLETE = "Context_ContributesTheCompleteCurrentPolicyForBothPolicies"
P_LATEST = "Context_ReflectsTheLatestDurableSwitchAndStaysByteStableWhileUnchanged"
P_IDEMPOTENT = "SetPolicy_WritesNoPolicyEventWhenTheValueIsUnchanged"
P_ABORTED_NEVER = "Request_AnAlreadyAbortedSignalOutranksTheNeverPolicy"

# ApprovalEventJsonTests
W_ABSENT = "Encode_AskedWritesIdAndToolNameAndOmitsTheAbsentOptionals"
W_ORDER = "Encode_AskedWritesTheOptionalsInTheUpstreamOrder"
W_DECODE_OUTCOME = "Decode_RejectsAnOutcomeOutsideTheVocabulary"

# 每一条：(标题, [(文件名, 原文, 变异体)], 预期命中, suite)
MUTATIONS = [
    (
        "M1 RequestAsync 不检查回合",
        [("ApprovalService.cs",
          "        if (!HasOpenTurn(session))\n"
          "        {\n"
          "            throw new InvalidOperationException(OutsideTurnMessage);\n"
          "        }\n\n",
          "")],
        [R_THROW_IDLE, R_THROW_CLOSED],
        "approval",
    ),
    (
        "M2 HasOpenTurn 忘掉 turn/end",
        [("ApprovalService.cs",
          "            if (string.Equals(type, SessionEventTypes.TurnEnd, StringComparison.Ordinal))\n"
          "            {\n"
          "                return false;\n"
          "            }\n",
          "")],
        [R_THROW_CLOSED],
        "approval",
    ),
    (
        "M3 asked 不带 callId/reason",
        [("ApprovalService.cs",
          "        session.Append(new ApprovalAskedEvent(id, request.ToolName, request.CallId, request.Reason));",
          "        session.Append(new ApprovalAskedEvent(id, request.ToolName));")],
        [R_FAIL_CLOSED, R_BORROW],
        "approval",
    ),
    (
        "M4 decided 用新 id",
        [("ApprovalService.cs",
          "        session.Append(new ApprovalDecidedEvent(id, outcome));",
          "        session.Append(new ApprovalDecidedEvent(new ApprovalRequestId(Guid.NewGuid().ToString(\"D\")), outcome));")],
        [R_FAIL_CLOSED, R_BORROW, R_ASKED_THROW, R_DECIDED_THROW],
        "approval",
    ),
    (
        "M5 never 闸门挪到派发之后",
        [("ApprovalService.cs",
          "        if (EffectivePolicy(session) == ApprovalPolicy.Never)\n"
          "        {\n"
          "            return ApprovalOutcome.Rejected;\n"
          "        }\n\n"
          "        var answer = DecideAgainstAnswerersAsync(request);\n"
          "        if (signal is null)\n"
          "        {\n"
          "            return await answer.ConfigureAwait(false);\n"
          "        }",
          "        var answer = DecideAgainstAnswerersAsync(request);\n"
          "        if (signal is null)\n"
          "        {\n"
          "            var dispatched = await answer.ConfigureAwait(false);\n"
          "            return EffectivePolicy(session) == ApprovalPolicy.Never\n"
          "                ? ApprovalOutcome.Rejected\n"
          "                : dispatched;\n"
          "        }")],
        [P_NEVER, P_PREPEND],
        "approval",
    ),
    (
        "M6 已中止信号的提前返回删掉",
        [("ApprovalService.cs",
          "        if (signal is { IsAborted: true })\n"
          "        {\n"
          "            return ApprovalOutcome.Cancelled;\n"
          "        }\n\n",
          "")],
        [R_ABORTED, P_ABORTED_NEVER],
        "approval",
    ),
    (
        "M7 信号赢了之后结算成 rejected",
        [("ApprovalService.cs",
          "        using var registration = signal.Token.Register(() => settled.TrySetResult(ApprovalOutcome.Cancelled));",
          "        using var registration = signal.Token.Register(() => settled.TrySetResult(ApprovalOutcome.Rejected));")],
        # ⚠️ 只命中竞速那两条。`Request_SettlesCancelledImmediatelyOnAnAlreadyAbortedSignal…` 与
        # `Request_AnAlreadyAbortedSignalOutranksTheNeverPolicy` **打不到**：已中止的信号在
        # `DecideAsync` 开头就返回了，根本走不到这一行。第一遍把它们写进 expected 是猜测，
        # 实测显示不命中——事实按实测记，别为了"命中数好看"把它删掉就算完：这两条靠 M6 打。
        [R_MID_ABORT, R_LATE_REJECT],
        "approval",
    ),
    (
        "M8 同步结局分支删掉",
        [("ApprovalService.cs",
          "            case ApprovalOutcome direct:\n"
          "                return Normalize(direct);\n\n",
          "")],
        [R_SYNC_OUTCOME],
        "approval",
    ),
    (
        "M9 Task<object?> 一律当没有决定",
        [("ApprovalService.cs",
          "                return (await boxed.ConfigureAwait(false)) is ApprovalOutcome boxedOutcome\n"
          "                    ? Normalize(boxedOutcome)\n"
          "                    : ApprovalOutcome.Unavailable;",
          "                return ApprovalOutcome.Unavailable;")],
        [R_BOXED_OUTCOME],
        "approval",
    ),
    (
        "M10 Normalize 恒等",
        [("ApprovalService.cs",
          "        ApprovalOutcomes.All.Contains(outcome) ? outcome : ApprovalOutcome.Unavailable;",
          "        outcome;")],
        [R_CAST_ENUM],
        "approval",
    ),
    (
        "M11 派发处的同步抛不接",
        [("ApprovalService.cs",
          "        catch (Exception)\n"
          "        {\n"
          "            return ApprovalOutcome.Unavailable;\n"
          "        }\n\n"
          "        try",
          "        catch (Exception)\n"
          "        {\n"
          "            throw;\n"
          "        }\n\n"
          "        try")],
        [P_SYNC_THROW],
        "approval",
    ),
    (
        "M12 载体键用 agent.Id",
        [("ApprovalService.cs",
          "            var carrier = ScopedCarrier.Target(request.Agent, request.Agent);",
          "            var carrier = ScopedCarrier.Target(request.Agent, request.Agent.Id);")],
        [R_BORROW, R_SCOPES, R_KEYED],
        "approval",
    ),
    (
        "M13 派发不过滤",
        [("ApprovalService.cs",
          "            var carrier = ScopedCarrier.Target(request.Agent, request.Agent);\n"
          "            raw = _ctx.Filtered(carrier.Admits).Waterfall(",
          "            raw = _ctx.Filtered(static _ => true).Waterfall(")],
        [R_SCOPES, R_KEYED],
        "approval",
    ),
    (
        "M14 SetPolicy 不先比",
        [("ApprovalService.cs",
          "        var previous = EffectivePolicy(agent.Session);\n"
          "        if (previous == policy)\n"
          "        {\n"
          "            return;\n"
          "        }\n\n",
          "        var previous = EffectivePolicy(agent.Session);\n")],
        [P_NOTICE, P_IDEMPOTENT],
        "approval",
    ),
    (
        "M15 OverrideOf 第一条赢",
        [("ApprovalService.cs",
          "        for (var seq = session.Seq.Value - 1; seq >= 0; seq -= 1)\n"
          "        {\n"
          "            if (session.EventAt(new SessionSeq(seq)) is ApprovalPolicyEvent policy)",
          "        for (var seq = 0; seq < session.Seq.Value; seq += 1)\n"
          "        {\n"
          "            if (session.EventAt(new SessionSeq(seq)) is ApprovalPolicyEvent policy)")],
        [P_FOLD, P_OVERRIDE],
        "approval",
    ),
    (
        "M16 上下文恒渲染 ask",
        [("ApprovalService.cs",
          "                    ? (EffectivePolicy(subject.Session) == ApprovalPolicy.Never ? NeverSentence : AskSentence)",
          "                    ? AskSentence")],
        [P_COMPLETE, P_LATEST],
        "approval",
    ),
    (
        "M17 无主体时渲染 ask 正文",
        [("ApprovalService.cs",
          "                    : string.Empty),",
          "                    : AskSentence),")],
        [P_COMPLETE],
        "approval",
    ),
    (
        "W1 编 asked 时无条件写两个可选键",
        [("SessionEventJson.cs",
          "        if (asked.CallId is { } callId)\n"
          "        {\n"
          "            entries.Add(new(\"callId\", new SessionJsonString(callId.Value)));\n"
          "        }\n\n"
          "        if (asked.Reason is { } reason)\n"
          "        {\n"
          "            entries.Add(new(\"reason\", new SessionJsonString(reason)));\n"
          "        }",
          "        entries.Add(new(\"callId\", new SessionJsonString(asked.CallId?.Value ?? \"none\")));\n"
          "        entries.Add(new(\"reason\", new SessionJsonString(asked.Reason ?? \"none\")));")],
        [W_ABSENT],
        "wire",
    ),
    (
        "W2 编 asked 时先写 reason",
        [("SessionEventJson.cs",
          "        if (asked.CallId is { } callId)\n"
          "        {\n"
          "            entries.Add(new(\"callId\", new SessionJsonString(callId.Value)));\n"
          "        }\n\n"
          "        if (asked.Reason is { } reason)\n"
          "        {\n"
          "            entries.Add(new(\"reason\", new SessionJsonString(reason)));\n"
          "        }",
          "        if (asked.Reason is { } reason)\n"
          "        {\n"
          "            entries.Add(new(\"reason\", new SessionJsonString(reason)));\n"
          "        }\n\n"
          "        if (asked.CallId is { } callId)\n"
          "        {\n"
          "            entries.Add(new(\"callId\", new SessionJsonString(callId.Value)));\n"
          "        }")],
        [W_ORDER],
        "wire",
    ),
    (
        "W3 读 decided 时越界落回 unavailable",
        [("SessionEventReader.cs",
          "                if (!ApprovalOutcomes.TryParse(declaredOutcome, out var outcome))\n"
          "                {\n"
          "                    throw new SessionFormatException(\n"
          "                        $\"{subject} approval outcome \\\"{declaredOutcome}\\\" is not a known outcome\");\n"
          "                }",
          "                var outcome = ApprovalOutcomes.TryParse(declaredOutcome, out var parsed)\n"
          "                    ? parsed\n"
          "                    : ApprovalOutcome.Unavailable;")],
        [W_DECODE_OUTCOME],
        "wire",
    ),
]


def target_of(filename):
    for source in SOURCES:
        if (source / filename).exists():
            return source
    raise SystemExit(f"missing file: {filename}")


def run(command, timeout=None, cwd=None):
    """跑一条命令，输出**重定向到文件**再读（接管道会挂住，§196）。"""
    log = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-approval-run.txt"
    with log.open("wb") as handle:
        try:
            code = subprocess.run(
                command,
                stdout=handle,
                stderr=subprocess.STDOUT,
                timeout=timeout,
                cwd=cwd,
                check=False,
            ).returncode
        except subprocess.TimeoutExpired:
            return 124, log.read_text(encoding="utf-8", errors="replace")
    return code, log.read_text(encoding="utf-8", errors="replace")


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    for index, source in enumerate(SOURCES):
        bucket = PRISTINE / f"{index:02d}-{source.name}"
        bucket.mkdir(parents=True)
        for path in source.glob("*.cs"):
            shutil.copy2(path, bucket / path.name)


def restore():
    for index, source in enumerate(SOURCES):
        for path in (PRISTINE / f"{index:02d}-{source.name}").iterdir():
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
        match = re.search(r"失败:\s*(\d+)，通过:\s*(\d+)，已跳过:\s*(\d+)，总计:\s*(\d+)", line)
        if match:
            failed, passed, skipped, total = (int(match.group(i)) for i in (1, 2, 3, 4))
            return re.match(r"(?P<all>.*)", f"Total: {total}, Errors: 0, Failed: {failed}, Skipped: {skipped}")
    return None


def check_fragments():
    problems = 0
    for label, patches, _expected, suite in MUTATIONS:
        if suite.partition("#")[0] not in SUITES:
            print(f"{label}: UNKNOWN SUITE {suite}", flush=True)
            problems += 1
        for filename, old, _new in patches:
            try:
                target = target_of(filename) / filename
            except SystemExit as error:
                print(f"{label}: {error}", flush=True)
                problems += 1
                continue
            count = target.read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x in {filename}: {old.strip()[:70]!r}", flush=True)
                problems += 1
    print(f"fragment check: {len(MUTATIONS)} mutations, {problems} problems", flush=True)
    return 0 if problems == 0 else 6


def baseline(suites):
    """选中的判据工程都要绿：任何一格红着，后面每一格的红都不可信。"""
    verdicts = {}
    for suite in sorted(suites):
        project, runner = SUITES[suite.partition("#")[0]]
        code, out = run(["dotnet", "build", str(project), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            print(f"BASELINE BUILD FAILED ({suite}) -- aborting", flush=True)
            print(out[-3000:], flush=True)
            return None

        found = None
        for attempt in (1, 2):
            code, out = run([str(runner)], timeout=180, cwd=REPO)
            found = summary(out)
            print(f"BASELINE {suite} (attempt {attempt}): "
                  f"{found.group(0) if found else '<no summary line>'}", flush=True)
            if code == 0 and found is not None:
                break
            found = None

        if found is None:
            print(f"BASELINE IS RED ({suite}) -- aborting", flush=True)
            print(out[-3000:], flush=True)
            return None
        verdicts[suite] = found
    return verdicts


def run_all():
    for image in ("Dsh.Approval.Tests.exe", "Dsh.Session.Json.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    chosen = [entry for entry in MUTATIONS if not ONLY or entry[0].split()[0] in ONLY]
    suites = {entry[3] for entry in chosen}

    if baseline(suites) is None:
        return 4

    snapshot()
    total = sum(1 for bucket in PRISTINE.iterdir() for _ in bucket.iterdir())
    print(f"pristine snapshot: {total} files over {len(SOURCES)} dirs", flush=True)

    verdicts = []
    for label, patches, expected, suite in chosen:
        restore()

        bad = None
        for filename, old, new in patches:
            target = target_of(filename) / filename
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

        base, _, klass = suite.partition("#")
        project, runner = SUITES[base]
        code, out = run(["dotnet", "build", str(project), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            errors = [line.strip() for line in out.splitlines() if " error " in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        command = [str(runner)]
        if klass:
            command += ["-class", f"Dsh.Approval.Tests.{klass}"]
        code, out = run(command, timeout=180, cwd=REPO)
        if code == 124:
            # `subprocess.run(timeout=)` 只结束 python 这一侧看到的那个句柄；上一片留下的
            # testhost 有时还在，于是**下一条变异**的 exe 也被它占着、同样拿不到汇总行。
            # 一句 taskkill 按镜像名收尸，比"看见两条相邻的 TIMEOUT 再猜"便宜得多。
            for image in ("Dsh.Approval.Tests.exe", "Dsh.Session.Json.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        landed = [name for name in expected if name in reds]
        state = "RED" if code != 0 or reds else "GREEN"
        print(f"{label}: {state} | failed={reds} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    after = baseline(suites)
    print(f"RESTORE: {'ok' if after else 'FAILED'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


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


if __name__ == "__main__":
    sys.exit(main())
