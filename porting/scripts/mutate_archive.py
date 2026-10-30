"""§180 的变异测试（B3.4e：`packages/core/agent` 的归档准入，38 行）。

模板照 §179 那份（`mutate_agentglue.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

一片一条通道（`Dsh.AgentLoop.Tests`），只动本片新写的两个文件：
`src/Dsh.AgentLoop/ArchiveAdmission.cs` 与 `src/Dsh.Session/SessionActivity.cs`。

  M1  状态快照挪到 `next()` 之后（"问到这一刻"变成"内层跑完之后"）
  M2  "在跑"恒真
  M3  "在跑"恒假
  M4  自己的条目接在内层条目**之后**，而不是之前
  M5  只报自己那一条，把内层的条目整批丢掉
  M6  不跑时不再透传内层（早返回一张空表）
  M7  归档取消保留排队输入（当成用户按停止键）
  M8  归档取消的原因写成父会话
  M9  只要查得到代理就取消，不看状态
  M10 问"有什么在跑"的时候顺手按停止键（两条事件合流）
  M11 族名写成 `job`

⚠️ M2 / M3 打的是同一行判断的两个方向、M4 / M5 打的是同一段合成的两半、M7 / M8 / M9 打的是
同一条停止监听器的三个字段——**必须分开打**：任何一半写成恒真/恒假，另一半都能让大部分用例
保持绿，合起来打就分不出是哪一半坏了。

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
    "session": REPO / "src" / "Dsh.Session",
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net10.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-archive-pristine"
LOCK = PRISTINE.parent / "mut-archive.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-archive-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

ADMIT = "ArchiveAdmission.cs"

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
REPORTS = "ReportsTheTurnFamilyOnlyWhileTheSessionsAgentIsRunningAheadOfLaterProviders"
CANCELS = "CancelsARunningTurnWithTheUserCauseWithoutKeepingTheInboxAndLeavesTheRestAlone"
DISPOSED = "StopsAnsweringOnceTheRegisteringFiberIsDisposed"
SNAPSHOT = "AnswersWithTheStatusSnapshotTakenBeforeTheInnerProvidersRun"
NEVER_STOPS = "AskingWhatRunsNeverStopsAnything"

SNAPSHOT_ANCHOR = """        var running = lookup(request.SessionId)?.Status == AgentStatus.Running;

        return Answer(running, next);"""

ANSWER_HEAD = """    private static async Task<object?> Answer(bool running, Func<object?> next)
    {
        var rest = await AgentEvents
            .SettleAsync<IReadOnlyList<SessionActivity>>(next())
            .ConfigureAwait(false);

        if (!running)"""

COMPOSE_ANCHOR = """        var composed = new List<SessionActivity>(rest.Count + 1)
        {
            new() { Kind = SessionActivityKinds.Turn },
        };
        composed.AddRange(rest);
        return composed;"""

STOP_GUARD = "                if (agent?.Status == AgentStatus.Running)"
STOP_CALL = "                    agent.Cancel(new UserAgentCancel());"

MUTATIONS = [
    (
        "M1 状态快照挪到 next() 之后",
        [
            (ADMIT, SNAPSHOT_ANCHOR, "        return AnswerAsyncLate(lookup, request, next);"),
            (ADMIT,
             ANSWER_HEAD,
             """    private static async Task<object?> AnswerAsyncLate(
        Func<SessionId, IAgent?> lookup,
        SessionActivityRequest request,
        Func<object?> next)
    {
        var rest = await AgentEvents
            .SettleAsync<IReadOnlyList<SessionActivity>>(next())
            .ConfigureAwait(false);
        var running = lookup(request.SessionId)?.Status == AgentStatus.Running;

        if (!running)"""),
        ],
        [SNAPSHOT],
    ),
    (
        "M2 \"在跑\"恒真",
        [(ADMIT,
          "        var running = lookup(request.SessionId)?.Status == AgentStatus.Running;",
          "        var running = true;")],
        [REPORTS, DISPOSED, SNAPSHOT],
    ),
    (
        "M3 \"在跑\"恒假",
        [(ADMIT,
          "        var running = lookup(request.SessionId)?.Status == AgentStatus.Running;",
          "        var running = false;")],
        [REPORTS, DISPOSED, SNAPSHOT],
    ),
    (
        "M4 自己的条目接在内层之后",
        [(ADMIT,
          COMPOSE_ANCHOR,
          """        var composed = new List<SessionActivity>(rest);
        composed.Add(new SessionActivity { Kind = SessionActivityKinds.Turn });
        return composed;""")],
        [REPORTS],
    ),
    (
        "M5 丢掉内层的条目",
        [(ADMIT,
          COMPOSE_ANCHOR,
          """        var composed = new List<SessionActivity>(1)
        {
            new() { Kind = SessionActivityKinds.Turn },
        };
        return composed;""")],
        [REPORTS],
    ),
    (
        "M6 不跑时不再透传内层",
        [(ADMIT, "            return rest;", "            return Array.Empty<SessionActivity>();")],
        [REPORTS],
    ),
    (
        "M7 归档取消保留排队输入",
        [(ADMIT,
          STOP_CALL,
          "                    agent.Cancel(new UserAgentCancel(), new CancelOptions { KeepInbox = true });")],
        [CANCELS],
    ),
    (
        "M8 归档取消的原因写成父会话",
        [(ADMIT, STOP_CALL, "                    agent.Cancel(new ParentAgentCancel());")],
        [CANCELS],
    ),
    (
        "M9 只要查得到代理就取消",
        [(ADMIT, STOP_GUARD, "                if (agent is not null)")],
        [CANCELS],
    ),
    (
        "M10 问的时候顺手按停止键",
        [(ADMIT,
          SNAPSHOT_ANCHOR,
          """        var running = lookup(request.SessionId)?.Status == AgentStatus.Running;
        if (running)
        {
            lookup(request.SessionId)?.Cancel(new UserAgentCancel());
        }

        return Answer(running, next);""")],
        [NEVER_STOPS],
    ),
    (
        "M11 族名写成 job",
        [(ADMIT, "            new() { Kind = SessionActivityKinds.Turn },", "            new() { Kind = \"job\" },")],
        [REPORTS, DISPOSED, SNAPSHOT],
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
