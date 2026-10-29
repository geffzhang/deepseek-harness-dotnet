"""§173 的变异测试（B3.2：`inbox` —— 投影折叠与 `ReactLoopInbox` 门面）。

模板照 §171 那份（`mutate_projection_read_ladder.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是 `--no-build` 出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

四条源目录（这是本脚本比前几份多的一处）：
`src/Dsh.AgentLoop`（折叠与门面）、`src/Dsh.Session`（事件类型与 append 期脱钩）、
`src/Dsh.Session.Json`（载荷编码的键序）、`src/Dsh.Cordis`（通知的逐条隔离）。

每条打一条通道：

  M1  折叠不看"删数越过末端"
  M2  折叠不看"起点为负"
  M3  折叠不看"删数为负"
  M4  折叠不看"起点越过末端" —— **本片不可观测**，见下
  M5  折叠只扫被改动的那条列表（跨列表重复放行）
  M6  折叠撞到重复不报
  M7  折叠把外层文案里的序号写死成 0
  M8  折叠丢掉内层原因（cause 变 null）
  M9  写侧负起点不从尾部数
  M10 写侧起点不夹紧上界
  M11 写侧删数不夹紧下界
  M12 `removedCount` 恒写（空改动也带这个键）
  M13 `outcome` 只看 `discardRemoved`（纯插入也标成取消）
  M14 `outcome` 恒 false
  M15 `clear` 两条列表的顺序反了
  M16 `clear` 只清 next-step
  M17 `splice` 走 `discardRemoved: false`（替换不发丢弃）
  M18 `claim` 走 `discardRemoved: true`（领走也算丢弃）
  M19 `claim` 先给那条排队的 turn
  M20 `claim` 的通知不带回合号
  M21 同一次改动里"插入"通知排在"丢弃"之前
  M22 `append` 插到头部
  M23 注册没了不抛、给一份空状态
  M24 注册没了的那句话不点会话 id
  M25 编码器不写 `removedCount`
  M26 编码器把 `removedCount` 排到 `inserted` 之后
  M27 append 期不复制 `inserted`（调用方的列表与日志共享）
  M28 wire schema 不剥未知键
  M29 wire schema 不校验"是个数组"
  M30 wire schema 校验元素（上游的 `z.custom` 不校验）
  M31 通知路径不隔离监听器的异常

⚠️ M27 是这一片最值得记的一条：我第一版**根本没给 `agent/inbox/spliced` 写脱钩规则**，
于是 `Session.append` 当场抛（"has no snapshot rule"），而那时 12 条判据**全绿**——
因为每一条的第一次 append 就已经失败了，绿的是"抛得整齐"。判据补上之后
M27 才有牙齿（见 §173）。

⚠️ M4 是另一条，绿的原因不同：它改的那一支**与第四个合取项逻辑重复**，永远改不了结果。
"跑绿"在这一格不等于"判据弱"，等于"这个分支不配变异"（§161 的同一条纪律）。
两个绿（M4 / M27 当时）长得一样、原因完全不同——这就是每次都得查一遍的理由。

用法：

    python porting/scripts/mutate_inbox.py         # 全部
    python porting/scripts/mutate_inbox.py M7      # 只重跑第 7 条
    python porting/scripts/mutate_inbox.py --check # 只核对每条片段能否唯一命中，不跑测试
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {
    "loop": REPO / "src" / "Dsh.AgentLoop",
    "json": REPO / "src" / "Dsh.Session.Json",
    "session": REPO / "src" / "Dsh.Session",
    "cordis": REPO / "src" / "Dsh.Cordis",
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net10.0" / "Dsh.AgentLoop.Tests.exe"

# 两条通道：`inbox`（折叠与门面）与 `json`（编解码）。**读侧只被后一个工程判**——
# `inbox` 那些用例走的全是强类型事件，`SessionEventReader` 一次都不会被调到。
RUNNERS = {
    "inbox": (TEST, RUNNER),
    "json": (
        REPO / "test" / "Dsh.Session.Json.Tests" / "Dsh.Session.Json.Tests.csproj",
        REPO / "test" / "Dsh.Session.Json.Tests" / "bin" / "Debug" / "net10.0" / "Dsh.Session.Json.Tests.exe",
    ),
}
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-inbox-pristine"
LOCK = PRISTINE.parent / "mut-inbox.lock"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

PROJ = "loop:InboxProjectionUnit.cs"
INBOX = "loop:ReactLoopInbox.cs"
SCHEMA_HEAD = "loop:InboxProjectionUnit.cs"
ENCODE = "json:SessionEventJson.cs"
READER = "json:SessionEventReader.cs"
SNAPSHOT = "session:SessionEventSnapshot.cs"
INBOX_EVENTS = "session:InboxEvents.cs"
EVENTS = "cordis:EventService.cs"

MUTATIONS = [
    (
        "M1 折叠不看删数越过末端",
        [(PROJ, "            || splice.Start + removedCount > inbox.Count)",
          "            || splice.Start + removedCount > inbox.Count + 1)")],
        ["RejectsInvalidDurableCoordinatesAndDuplicateIdentitiesDuringReconstruction"],
    ),
    (
        "M2 折叠不看起点为负",
        [(PROJ, "        if (splice.Start < 0\n", "        if (splice.Start < -100\n")],
        ["RejectsEveryUnnormalizedCoordinateBranch"],
    ),
    (
        "M3 折叠不看删数为负",
        [(PROJ, "            || removedCount < 0\n", "            || removedCount < -100\n")],
        ["RejectsEveryUnnormalizedCoordinateBranch"],
    ),
    (
        "M4 折叠不看起点越过末端（**本片不可观测：这一支与第四个合取项重复**）",
        # 实测：把 `splice.Start > inbox.Count` 放宽 5 格，18 条判据**全绿**。
        # 查因不是"判据没判住"，而是这一支**永远改不了结果**：
        # removedCount ≥ 0 时 `start > count` ⇒ `start + removedCount > count`，
        # 于是第四个合取项（M1 打的那一支）已经把同一种输入拒掉了；而 removedCount < 0
        # 的情形被第三个合取项先拒。上游那句 `start > len || start + removedCount > len`
        # 有同样的冗余（它的 `removedCount < 0` 也在前面），本仓照抄，不删——
        # 删掉会让"与上游同形"这一条对不上，而它一个结果也不改。
        # 结论：这一支**不配变异**（参 §161 的同一条纪律）。
        [(PROJ, "            || splice.Start > inbox.Count\n", "            || splice.Start > inbox.Count + 5\n")],
        [],
    ),
    (
        "M5 折叠只扫被改动的那条列表",
        [(PROJ,
          "        foreach (var node in isNextTurn ? untouched : next)\n"
          "        {\n"
          "            Unique(ids, node);\n"
          "        }\n\n",
          "")],
        ["RejectsInvalidDurableCoordinatesAndDuplicateIdentitiesDuringReconstruction"],
    ),
    (
        "M6 折叠撞到重复不报",
        [(PROJ, "        if (!ids.Add(id))\n", "        if (!ids.Add(id) && id.Length < 0)\n")],
        ["RejectsInvalidDurableCoordinatesAndDuplicateIdentitiesDuringReconstruction"],
    ),
    (
        "M7 外层文案的序号写死成 0",
        [(PROJ, "at session seq {splice.Seq.Value}\", error);", "at session seq 0\", error);")],
        ["RejectsInvalidDurableCoordinatesAndDuplicateIdentitiesDuringReconstruction"],
    ),
    (
        "M8 折叠丢掉内层原因",
        # 第一版只把 `, error);` 删掉，结果 CS0168（`error` 声明未用）⇒ 变异自己编不过。
        # 本仓警告即错误，所以补一句 `_ = error;` 让它仍然是被测代码，而不是编译错误。
        [(PROJ,
          "            throw new InvalidOperationException(\n"
          "                $\"invalid persisted inbox splice at session seq {splice.Seq.Value}\", error);",
          "            _ = error;\n"
          "            throw new InvalidOperationException(\n"
          "                $\"invalid persisted inbox splice at session seq {splice.Seq.Value}\");")],
        ["RejectsInvalidDurableCoordinatesAndDuplicateIdentitiesDuringReconstruction",
         "RejectsEveryUnnormalizedCoordinateBranch"],
    ),
    (
        "M9 写侧负起点不从尾部数",
        [(INBOX, "        var actualStart = start < 0 ? Math.Max(inbox.Count + start, 0) : Math.Min(start, inbox.Count);",
          "        var actualStart = start < 0 ? Math.Max(start, 0) : Math.Min(start, inbox.Count);")],
        ["NormalizesSpliceCoordinatesRejectsDuplicateIdentitiesAndReportsMissingRemovals"],
    ),
    (
        "M10 写侧起点不夹紧上界",
        [(INBOX, "        var actualStart = start < 0 ? Math.Max(inbox.Count + start, 0) : Math.Min(start, inbox.Count);",
          "        var actualStart = start < 0 ? Math.Max(inbox.Count + start, 0) : start;")],
        ["ClampsCoordinatesAndTreatsAnEmptyChangeAsNoEvent"],
    ),
    (
        "M11 写侧删数不夹紧下界",
        [(INBOX, "        var actualDeleteCount = Math.Min(Math.Max(deleteCount, 0), inbox.Count - actualStart);",
          "        var actualDeleteCount = Math.Min(deleteCount, inbox.Count - actualStart);")],
        ["ClampsCoordinatesAndTreatsAnEmptyChangeAsNoEvent"],
    ),
    (
        "M12 removedCount 恒写",
        [(INBOX, "            RemovedCount = actualDeleteCount == 0 ? null : actualDeleteCount,",
          "            RemovedCount = actualDeleteCount,")],
        ["NormalizesSpliceCoordinatesRejectsDuplicateIdentitiesAndReportsMissingRemovals"],
    ),
    (
        "M13 outcome 只看 discardRemoved",
        [(INBOX, "            Canceled = discardRemoved && actualDeleteCount > 0,",
          "            Canceled = discardRemoved,")],
        ["NormalizesSpliceCoordinatesRejectsDuplicateIdentitiesAndReportsMissingRemovals"],
    ),
    (
        "M14 outcome 恒 false",
        [(INBOX, "            Canceled = discardRemoved && actualDeleteCount > 0,",
          "            Canceled = false,")],
        ["ClearsBothPendingListsAsDurableCancellations"],
    ),
    (
        "M15 clear 顺序反了",
        [(INBOX,
          "        _ = Splice(InboxTarget.NextStep, 0, NextStep.Count, []);\n"
          "        _ = Splice(InboxTarget.NextTurn, 0, NextTurn.Count, []);",
          "        _ = Splice(InboxTarget.NextTurn, 0, NextTurn.Count, []);\n"
          "        _ = Splice(InboxTarget.NextStep, 0, NextStep.Count, []);")],
        ["ClearsBothPendingListsAsDurableCancellations"],
    ),
    (
        "M16 clear 只清 next-step",
        [(INBOX, "        _ = Splice(InboxTarget.NextTurn, 0, NextTurn.Count, []);\n    }", "    }")],
        ["ClearsBothPendingListsAsDurableCancellations"],
    ),
    (
        "M17 splice 走 discardRemoved: false",
        [(INBOX, "        Mutate(target, start, deleteCount, inserted, discardRemoved: true);",
          "        Mutate(target, start, deleteCount, inserted, discardRemoved: false);")],
        ["ReplacesAPendingMessageByIdentityAcrossBothLists"],
    ),
    (
        "M18 claim 走 discardRemoved: true",
        [(INBOX, "        var claimed = new List<UserMessage>(Mutate(InboxTarget.NextStep, 0, NextStep.Count, [], discardRemoved: false));",
          "        var claimed = new List<UserMessage>(Mutate(InboxTarget.NextStep, 0, NextStep.Count, [], discardRemoved: true));")],
        ["ConsumesNextStepInputBeforeTheQueuedTurnAndNeverDiscards"],
    ),
    (
        "M19 claim 先给那条排队的 turn",
        [(INBOX, "            claimed.AddRange(Mutate(InboxTarget.NextTurn, 0, 1, [], discardRemoved: false));",
          "            claimed.InsertRange(0, Mutate(InboxTarget.NextTurn, 0, 1, [], discardRemoved: false));")],
        ["ConsumesNextStepInputBeforeTheQueuedTurnAndNeverDiscards"],
    ),
    (
        "M20 claim 的通知不带回合号",
        [(INBOX, "            _dispatch.Emit(AgentInboxEvents.Claimed, message, turn);",
          "            _dispatch.Emit(AgentInboxEvents.Claimed, message);")],
        ["ConsumesNextStepInputBeforeTheQueuedTurnAndNeverDiscards"],
    ),
    (
        "M21 插入通知排在丢弃通知之前",
        [(INBOX,
          "        if (discardRemoved)\n"
          "        {\n"
          "            foreach (var message in removed)\n"
          "            {\n"
          "                _dispatch.Emit(AgentInboxEvents.Discarded, message);\n"
          "            }\n"
          "        }\n\n"
          "        foreach (var message in committed.Inserted)\n"
          "        {\n"
          "            _dispatch.Emit(AgentInboxEvents.Inserted, message);\n"
          "        }",
          "        foreach (var message in committed.Inserted)\n"
          "        {\n"
          "            _dispatch.Emit(AgentInboxEvents.Inserted, message);\n"
          "        }\n\n"
          "        if (discardRemoved)\n"
          "        {\n"
          "            foreach (var message in removed)\n"
          "            {\n"
          "                _dispatch.Emit(AgentInboxEvents.Discarded, message);\n"
          "            }\n"
          "        }")],
        ["ReplacesAPendingMessageByIdentityAcrossBothLists"],
    ),
    (
        "M22 append 插到头部",
        [(INBOX, "        _ = Splice(target, Current().ListFor(target).Count, 0, [message]);",
          "        _ = Splice(target, 0, 0, [message]);")],
        ["ConsumesNextStepInputBeforeTheQueuedTurnAndNeverDiscards"],
    ),
    (
        "M23 注册没了不抛",
        [(INBOX,
          "            throw new InvalidOperationException(\n"
          "                $\"agent \\\"{_session.Id.Value}\\\" cannot read inbox state: \"\n"
          "                + \"its projection registration is not active\");",
          "            return InboxState.Empty;")],
        ["ReadsTheSharedProjectionWithoutOwningItsRegistration"],
    ),
    (
        "M24 那句话不点会话 id",
        [(INBOX, "                $\"agent \\\"{_session.Id.Value}\\\" cannot read inbox state: \"",
          "                \"agent cannot read inbox state: \"")],
        ["ReadsTheSharedProjectionWithoutOwningItsRegistration"],
    ),
    (
        "M25 编码器不写 removedCount",
        [(ENCODE, "        if (splice.RemovedCount is { } removedCount)",
          "        if (splice.RemovedCount is { } removedCount && removedCount > 100)")],
        ["EncodesTheSplicePayloadWithOnlyTheKeysTheProducerWrote"],
    ),
    (
        "M26 removedCount 排到 inserted 之后",
        [(ENCODE,
          "        if (splice.RemovedCount is { } removedCount)\n"
          "        {\n"
          "            entries.Add((\"removedCount\", SessionJsonNumber.Of(removedCount)));\n"
          "        }\n\n"
          "        entries.Add((\"inserted\", new SessionJsonArray(splice.Inserted.Select(MessageJson.Encode))));",
          "        entries.Add((\"inserted\", new SessionJsonArray(splice.Inserted.Select(MessageJson.Encode))));\n\n"
          "        if (splice.RemovedCount is { } removedCount)\n"
          "        {\n"
          "            entries.Add((\"removedCount\", SessionJsonNumber.Of(removedCount)));\n"
          "        }")],
        ["EncodesTheSplicePayloadWithOnlyTheKeysTheProducerWrote"],
    ),
    (
        "M27 append 期不复制 inserted",
        [(SNAPSHOT,
          "                Inserted = [.. splice.Inserted.Select(static message => (UserMessage)message.Detach())],",
          "                Inserted = splice.Inserted,")],
        ["DetachesTheInsertedListFromTheCaller"],
    ),
    (
        "M28 schema 不剥未知键",
        [(SCHEMA_HEAD, "        return ConfigValidationResult.Ok(normalized);",
          "        return ConfigValidationResult.Ok(item.DeepClone());")],
        ["StateSchemaKeepsOnlyTheTwoListsAndDoesNotInspectElements"],
    ),
    (
        "M29 schema 不校验是个数组",
        [(SCHEMA_HEAD,
          "            if (item[key] is not JsonArray array)\n"
          "            {\n"
          "                return ConfigValidationResult.Invalid(new ConfigIssue($\"{key} must be an array of messages\"));\n"
          "            }\n\n"
          "            normalized[key] = array.DeepClone();",
          "            normalized[key] = item[key]?.DeepClone();")],
        ["StateSchemaKeepsOnlyTheTwoListsAndDoesNotInspectElements"],
    ),
    (
        "M30 schema 校验元素",
        [(SCHEMA_HEAD,
          "            normalized[key] = array.DeepClone();",
          "            if (array.Any(static node => node is not JsonObject))\n"
          "            {\n"
          "                return ConfigValidationResult.Invalid(new ConfigIssue($\"{key} must hold messages\"));\n"
          "            }\n\n"
          "            normalized[key] = array.DeepClone();")],
        ["StateSchemaKeepsOnlyTheTwoListsAndDoesNotInspectElements"],
    ),
    (
        "M31 通知路径不隔离监听器",
        [(EVENTS,
          "            catch (Exception error)\n"
          "            {\n"
          "                onError(error);\n"
          "            }",
          "            catch (Exception error)\n"
          "            {\n"
          "                onError(error);\n"
          "                throw;\n"
          "            }")],
        ["KeepsOtherListenersRunningWhenOneThrows"],
    ),
    (
        "M32 读侧认不出 outcome 就降级成「不是取消」",
        [(READER, "        if (!string.Equals(declared, InboxSpliceOutcomes.Canceled, StringComparison.Ordinal))",
          "        if (!string.Equals(declared, InboxSpliceOutcomes.Canceled, StringComparison.Ordinal) && declared.Length < 0)")],
        ["Decode_RejectsAnUnknownOutcome"],
        "json",
    ),
    (
        "M33 读侧认不出 target 就猜 next-turn",
        [(INBOX_EVENTS, "            default:\n                target = default;\n                return false;",
          "            default:\n                target = NextTurn;\n                return true;")],
        ["Decode_RejectsAnUnknownTarget"],
        "json",
    ),
]


def run(cmd, timeout=None, cwd=None):
    # ⚠️ 输出**必须**落到文件，不能用 `capture_output=True`（那两条管道是同一件事）。
    # 实测（§170）：同一个二进制，stdout/stderr 接管道时 30 次里有 2 次整个进程不退出。
    out_path = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-inbox-run.txt"
    with open(out_path, "wb") as sink:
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

    return done.returncode, out_path.read_text(encoding="utf-8", errors="replace")


def target_of(filename):
    """`"loop:X.cs"` → `src/Dsh.AgentLoop/…`；裸文件名算 `loop`。"""
    tag, sep, name = filename.partition(":")
    return SOURCES[tag] / name if sep else SOURCES["loop"] / tag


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
    return None


def check_fragments():
    problems = 0
    for entry in MUTATIONS:
        label, patches = entry[0], entry[1]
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
    for image in ("Dsh.AgentLoop.Tests.exe", "Dsh.Session.Json.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    total = sum(1 for tag in SOURCES for _ in (PRISTINE / tag).iterdir())
    print(f"pristine snapshot: {total} files over {len(SOURCES)} dirs", flush=True)

    # 两条通道各自先确认基线是绿的：否则后面每一格的红都不可信。
    for channel in ("inbox", "json"):
        project, runner = RUNNERS[channel]
        code, out = run(["dotnet", "build", str(project), "--nologo", "--no-incremental"])
        if code != 0 or "error" in out:
            print(f"BASELINE BUILD FAILED ({channel}) -- aborting", flush=True)
            print(out[-3000:], flush=True)
            return 3

        code, out = run([str(runner), "-parallel", "none"], timeout=600, cwd=runner.parent)
        base = summary(out)
        print(f"BASELINE TEST ({channel}): {base.group(0) if base else '<no summary line>'}", flush=True)
        if code != 0 or base is None or int(base.group(2)) != 0 or int(base.group(3)) != 0:
            print(f"BASELINE IS RED ({channel}) -- aborting", flush=True)
            print(out[-3000:], flush=True)
            return 4

    verdicts = []
    for entry in MUTATIONS:
        label, patches, expected = entry[0], entry[1], entry[2]
        channel = entry[3] if len(entry) > 3 else "inbox"
        project, runner = RUNNERS[channel]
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

        code, out = run(["dotnet", "build", str(project), "--nologo", "--no-incremental"])
        if code != 0 or "error" in out:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run([str(runner), "-parallel", "none"], timeout=600, cwd=runner.parent)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        landed = [name for name in expected if name in reds]
        state = "RED" if code != 0 or reds else "GREEN"
        print(f"{label}: {state} | channel={channel} | failed={reds} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    for channel in ("inbox", "json"):
        project, runner = RUNNERS[channel]
        code, out = run(["dotnet", "build", str(project), "--nologo", "--no-incremental"])
        print(f"RESTORE BUILD ({channel}): {'ok' if code == 0 else 'FAILED'}", flush=True)
        code, out = run([str(runner), "-parallel", "none"], timeout=600, cwd=runner.parent)
        tail = summary(out)
        print(f"RESTORE TEST ({channel}): {tail.group(0) if tail else '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
