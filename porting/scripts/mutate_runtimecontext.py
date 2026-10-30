"""§174 的变异测试（B3.3：`runtime-context` 的两处投影）。

模板照 §173 那份（`mutate_inbox.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

⚠️ §173 那次多留了一条：`timeout` 杀不掉挂住的进程，而**工具的超时会把整个 shell 一起 SIGTERM**。
所以本脚本的 `run()` 显式给 `timeout`，超时后按镜像名 `taskkill`。

只有一个源目录（`src/Dsh.AgentLoop`）与一条通道（`Dsh.AgentLoop.Tests`）：
两处投影都住在这一个工程里，而判据全在这一个测试工程里
（⚠️ 上一片 `inbox` 需要第二条通道，是因为读侧在 `Dsh.Session.Json` 里没人判）。

每条打一条通道：

  M1  归一化时把休眠的尾也清一遍
  M2  头文本 null 被当成空串来比
  M3  归一化的尾扫描从下标 0 开始（头也被清）
  M4  "最后一个还活着的节点"退化成头
  M5  尾扫描倒序
  M6  去掉"渲染为空"这一支
  M7  路由能力判反（能读历史的走归一化）
  M8  空内容的节点读成 null 而不是空串
  M9  多块节点的文本取第一块
  M10 恢复扫描从旧到新
  M11 "标记有过"挪到可见性判断里面
  M12 订阅不判"这条消息归本投影管"
  M13 订阅不判会话身份
  M14 遮蔽时不看"引用的是不是留存节点"
  M15 遮蔽了留存节点也不清
  M16 "从没有过"与"现在不留存"压成一态
  M17 渲染为空时不写"没有运行时上下文"那句话
  M18 清空那句话也带上 `form: snapshot`
  M19 "已经写过"只看留存值的存在性、不比文本
  M20 `Dispose` 不摘监听器
  M21 恢复不看"在不在表面上"
  M22 先订阅再恢复 —— **不可观测**，见下
  M23 替换不带被遮蔽的节点（交给表面层拒）

⚠️ M22 是这一片唯一一条绿的，而且**不是**判据没牙：恢复阶段一条事件都不产生，
所以"先恢复再订阅"与"先订阅再恢复"在本仓给出同一份状态。上游把它写成先恢复，
本仓照抄；这条变异存在的意义是把"照抄"与"判得住"分开写清楚
（与 §173 的 M4 同族：跑绿要先问是哪种绿）。

⚠️ M16 第一版 BUILD FAILED（CS0414：删掉 `!_seen &&` 之后 `_seen` 赋值后再没被读过）。
本仓警告即错误，所以留下的写法让 `_seen` 被读一次而条件恒等于 `current.Length == 0`。
**变异自己也得先能编译**——§173 的 M8（CS0168）同一件事，这一片又中了一次。
实测：22 红 / 1 绿（M22）/ 0 编译失败。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {"loop": REPO / "src" / "Dsh.AgentLoop"}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net10.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-runtimecontext-pristine"
LOCK = PRISTINE.parent / "mut-runtimecontext.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-runtimecontext-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

PROMPT = "SystemPromptProjection.cs"
RUNTIME = "RuntimeContextProjection.cs"

# 两处 `if (nodes[index].Text is not "")` 一模一样，所以每条都得带上足够上下文才能唯一命中。
TAIL_LOOP_HEAD = (
    "            for (var index = 1; index < nodes.Count; index++)\n"
    "            {\n"
    "                if (nodes[index].Text is not \"\")\n"
)
LATEST_BLOCK = (
    "        var latest = head;\n"
    "        for (var index = nodes.Count - 1; index >= 0; index--)\n"
    "        {\n"
    "            if (nodes[index].Text is not \"\")\n"
    "            {\n"
    "                latest = nodes[index];\n"
    "                break;\n"
    "            }\n"
    "        }\n"
)

MUTATIONS = [
    (
        "M1 归一化时把休眠的尾也清一遍",
        [(PROMPT, TAIL_LOOP_HEAD,
          "            for (var index = 1; index < nodes.Count; index++)\n"
          "            {\n"
          "                if (nodes[index].Text is not \"\\u0000\")\n")],
        ["EmptiesAllActiveNodesWhenClearingAnInHistoryPrompt"],
    ),
    (
        "M2 头文本 null 被当成空串来比",
        [(PROMPT,
          "            if (!string.Equals(head.Text, rendered, StringComparison.Ordinal))",
          "            if (!string.Equals(head.Text ?? string.Empty, rendered, StringComparison.Ordinal))")],
        ["ClearsMultiblockAndNontextSystemNodesRatherThanTreatingThemAsDormant"],
    ),
    (
        "M3 归一化的尾扫描从下标 0 开始",
        [(PROMPT,
          TAIL_LOOP_HEAD,
          "            for (var index = 0; index < nodes.Count; index++)\n"
          "            {\n"
          "                if (nodes[index].Text is not \"\")\n")],
        ["ReBaselinesNodeZeroAndEmptiesLaterActiveNodesAtASeriesStart",
         "AppendsTheFirstRenderedPromptSkipsAnUnchangedOneAndReplacesTheRetainedNodeOnChange"],
    ),
    (
        "M4 「最后一个还活着的节点」退化成头",
        [(PROMPT, LATEST_BLOCK, "        var latest = head;\n")],
        ["AppendsAChangedPromptAfterCachedHistoryOnAnInHistoryRouteWhileTheSeriesContinues"],
    ),
    (
        "M5 尾扫描倒序",
        [(PROMPT,
          "            for (var index = 1; index < nodes.Count; index++)\n",
          "            for (var index = nodes.Count - 1; index >= 1; index--)\n")],
        ["EmptiesEveryActiveTailNotJustTheLatest"],
    ),
    (
        "M6 去掉「渲染为空」这一支",
        [(PROMPT,
          "if (!input.InHistory || input.StartsSeries || rendered.Length == 0)",
          "if (!input.InHistory || input.StartsSeries || string.Equals(rendered, \"\\u0000\", StringComparison.Ordinal))")],
        ["EmptiesAllActiveNodesWhenClearingAnInHistoryPrompt"],
    ),
    (
        "M7 路由能力判反",
        [(PROMPT,
          "if (!input.InHistory || input.StartsSeries || rendered.Length == 0)",
          "if (input.InHistory || input.StartsSeries || rendered.Length == 0)")],
        ["AppendsAChangedPromptAfterCachedHistoryOnAnInHistoryRouteWhileTheSeriesContinues"],
    ),
    (
        "M8 空内容的节点读成 null 而不是空串",
        [(PROMPT,
          "            nodes.Add(new SystemNode(seq, content.Count == 0 ? \"\" : TextOf(system.Message)));",
          "            nodes.Add(new SystemNode(seq, content.Count < 0 ? \"\" : TextOf(system.Message)));")],
        ["EmptiesAllActiveNodesWhenClearingAnInHistoryPrompt",
         "ReservesAnEmptyHeadBeforeUserHistoryAndReplacesItWhenAPromptAppears"],
    ),
    (
        "M9 多块节点的文本取第一块",
        [(PROMPT,
          "        message.Content is [TextBlock { Text: var text }] ? text : null;",
          "        message.Content.Count > 0 && message.Content[0] is TextBlock { Text: var text } ? text : null;")],
        ["DoesNotTreatTheFirstBlockOfAMultiblockNodeAsItsText"],
    ),
    (
        "M10 恢复扫描从旧到新",
        [(RUNTIME,
          "        for (var index = events.Count - 1; index >= 0; index--)",
          "        for (var index = 0; index < events.Count; index++)")],
        ["RestoresTheNewestVisibleSnapshotNotTheOldest"],
    ),
    (
        "M11 「标记有过」挪到可见性判断里面",
        [(RUNTIME,
          "            _seen = true;\n\n"
          "            if (surface.Contains(events[index].Seq))\n"
          "            {",
          "            if (surface.Contains(events[index].Seq))\n"
          "            {\n"
          "                _seen = true;")],
        ["DistinguishesNeverExistedFromNoneRetained"],
    ),
    (
        "M12 订阅不判「这条消息归本投影管」",
        [(RUNTIME,
          "        if (sessionEvent is UserMessageEvent user && IsOwned(user.Message))",
          "        if (sessionEvent is UserMessageEvent user)")],
        ["KeepsTheRetainedNodeWhenAReplacementCitesSomethingElse"],
    ),
    (
        "M13 订阅不判会话身份",
        [(RUNTIME,
          "if (args.Length < 2 || !ReferenceEquals(args[0], _session) || args[1] is not SessionEvent sessionEvent)",
          "if (args.Length < 2 || !ReferenceEquals(args[0], args[0]) || args[1] is not SessionEvent sessionEvent)")],
        ["RestoresTheLatestVisibleOwnedSnapshotAndIgnoresOtherSessions"],
    ),
    (
        "M14 遮蔽时不看「引用的是不是留存节点」",
        [(RUNTIME,
          "            && (sessionEvent as CitingSurfaceSessionEvent)?.SourceEventSeqs?.Contains(retained.Seq) == true)",
          "            && retained.Seq.Value >= 0)")],
        ["KeepsTheRetainedNodeWhenAReplacementCitesSomethingElse"],
    ),
    (
        "M15 遮蔽了留存节点也不清",
        [(RUNTIME, "            _retained = null;", "            _ = retained;")],
        ["ClearsTheRetainedNodeWhenAReplacementCitesIt"],
    ),
    (
        "M16 「从没有过」与「现在不留存」压成一态",
        # ⚠️ 第一版直接把 `!_seen &&` 删掉，结果 BUILD FAILED（CS0414：`_seen` 赋值后从未使用）。
        # 本仓警告即错误，所以变异自己编不过——留下的写法把 `_seen` 读一次、但条件恒等于
        # `current.Length == 0`。与 §173 的 M8 同族：**变异也得先能编译**。
        [(RUNTIME, "        if (!_seen && current.Length == 0)", "        if (_seen && _seen && current.Length == 0)")],
        ["DistinguishesNeverExistedFromNoneRetained",
         "WritesTheClearedMarkerWithoutContributions"],
    ),
    (
        "M17 渲染为空时不写「没有运行时上下文」那句话",
        [(RUNTIME,
          "        var snapshot = current.Length == 0 ? Cleared : current;",
          "        var snapshot = current;")],
        ["WritesTheClearedMarkerWithoutContributions"],
    ),
    (
        "M18 清空那句话也带上 form: snapshot",
        [(RUNTIME,
          "        var source = sections.Count == 0\n"
          "            ? new RuntimeContextMessageSource()\n"
          "            : new RuntimeContextMessageSource { Form = new SnapshotMessageSourceForm(sections) };",
          "        var source = new RuntimeContextMessageSource { Form = new SnapshotMessageSourceForm(sections) };")],
        ["WritesTheClearedMarkerWithoutContributions"],
    ),
    (
        "M19 「已经写过」只看留存值的存在性",
        [(RUNTIME,
          "        if (string.Equals(_retained?.Text, snapshot, StringComparison.Ordinal))",
          "        if (_retained is not null)")],
        ["RestoresTheLatestVisibleOwnedSnapshotAndIgnoresOtherSessions"],
    ),
    (
        "M20 Dispose 不摘监听器",
        [(RUNTIME, "    public void Dispose() => _subscription.Dispose();", "    public void Dispose() => _ = _subscription;")],
        ["StopsFollowingAfterDispose"],
    ),
    (
        "M21 恢复不看「在不在表面上」",
        [(RUNTIME,
          "            if (surface.Contains(events[index].Seq))",
          "            if (surface.Count >= 0)")],
        ["RestoresTheLatestVisibleOwnedSnapshotAndIgnoresOtherSessions"],
    ),
    (
        "M22 先订阅再恢复（**本片不可观测：恢复阶段不产生事件**）",
        [(RUNTIME,
          "        Restore(session);\n        _subscription = ctx.On(SessionStore.EventEvent, OnSessionEvent);",
          "        _subscription = ctx.On(SessionStore.EventEvent, OnSessionEvent);\n        Restore(session);")],
        [],
    ),
    (
        "M23 替换不带被遮蔽的节点（交给表面层拒）",
        [(PROMPT,
          "        new(Messages.CreateSystemMessage(text), SurfaceOp.Replace(seq, seq), [seq]);",
          "        new(Messages.CreateSystemMessage(text), SurfaceOp.Replace(seq, seq));")],
        ["ReservesAnEmptyHeadBeforeUserHistoryAndReplacesItWhenAPromptAppears"],
    ),
]


def run(cmd, timeout=None, cwd=None):
    # ⚠️ 输出**必须**落到文件，不能用 `capture_output=True`（那两条管道是同一件事）。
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
    return SOURCES[tag] / name if sep else SOURCES["loop"] / filename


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
    if code != 0 or "error" in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    base = summary(out)
    print(f"BASELINE TEST: {base.group(0) if base else '<no summary line>'}", flush=True)
    if code != 0 or base is None or int(base.group(2)) != 0 or int(base.group(3)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4

    verdicts = []
    for label, patches, expected in ((entry[0], entry[1], entry[2]) for entry in MUTATIONS):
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
        if code != 0 or "error" in out:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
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
