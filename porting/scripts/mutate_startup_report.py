"""§185 的变异测试（B3.4i：配置启动失败的上报 ＋ `agent-loop/config-start-failed` 事件名）。

模板照 §184 那份（`mutate_config_schema.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

一片一条通道（`Dsh.AgentLoop.Tests`），只动本片新写的一个文件：`AgentLoopStartup.cs`。

  M1  事件名拼错一个字母
  M2  去掉所有权闸门（拆解期间也报）
  M3  restore 那个动作名写成 resume
  M4  失败警告丢掉配置标签
  M5  同步监听器的 catch 整段删掉
  M6  返回任务的失败不再观察
  M7  rejected 与 threw 两条文案互换
  M8  不再把 null 原因渲染成 undefined
  M9  载荷里的原因写成 null
  M10 先派发、后写那条失败警告
  M11 监听器警告丢掉配置标签
  M12 任务的 AggregateException 不再拆包

⚠️ M3 与 M4 打的是同一条消息的两段，M7 打的是两条文案的**区别**——三者必须分开打：
任何一处写成"两边一样"，其余判据都会让大半用例保持绿。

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
}
TEST = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net10.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-startup-pristine"
LOCK = PRISTINE.parent / "mut-startup.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-startup-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

STARTUP = "AgentLoopStartup.cs"

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
EVENT_NAME = "UsesTheUpstreamEventName"
WORDING = "ReportsTheFailureWithTheUpstreamWording"
RESUME_WORDING = "ReportsAResumeActionWithItsOwnName"
INACTIVE = "AnInactiveOwnershipSuppressesBothTheLogAndTheEvent"
PAYLOAD = "TheEventCarriesTheExactIdentityAndTheOriginalError"
NULL_ERROR = "ANullErrorIsReportedAsUndefinedLikeTheUpstreamString"
THROWING = "AThrowingListenerIsContainedAndDoesNotStarveLaterListeners"
REJECTED = "ARejectedListenerTaskIsLoggedAsRejectedNotThrown"
ORDER = "TheFailureWarningComesBeforeTheListenerWarnings"
LATE = "AListenerRegisteredDuringDispatchDoesNotHearThisReport"
HOSTILE = "AHostileErrorRendersWithoutEscapingTheReport"
LABEL = "ListenerFailuresKeepTheConfigLabelSoTheEntryCanBeFound"

MUTATIONS = [
    (
        "M1 事件名拼错一个字母",
        [(STARTUP,
          '    public const string ConfigStartFailed = "agent-loop/config-start-failed";',
          '    public const string ConfigStartFailed = "agent-loop/config-start-failure";')],
        [EVENT_NAME],
    ),
    (
        "M2 去掉所有权闸门（拆解期间也报）",
        [(STARTUP,
          """        if (!_ownership.IsActive())
        {
            return;
        }

""",
          "")],
        [INACTIVE],
    ),
    (
        "M3 restore 那个动作名写成 resume",
        [(STARTUP,
          '        ConfiguredStartupAction.Restore => "restore",',
          '        ConfiguredStartupAction.Restore => "resume",')],
        [WORDING, ORDER],
    ),
    (
        "M4 失败警告丢掉配置标签",
        [(STARTUP,
          '        Warn($"agent \\"{configId}\\": config-driven {ActionName(action)} of \\"{sessionId}\\" failed: {Describe(error)}");',
          '        Warn($"config-driven {ActionName(action)} of \\"{sessionId}\\" failed: {Describe(error)}");')],
        [WORDING, RESUME_WORDING, ORDER],
    ),
    (
        # 只删 catch 会留下没有 catch/finally 的 try（CS1524）——变异自己也得能编译，
        # 所以整块换成不带 try 的调用：意图不变（同步抛出直冲调用方）。
        "M5 同步监听器不再被隔离",
        [(STARTUP,
          """            try
            {
                if (callback(args) is Task pending)
                {
                    _ = pending.ContinueWith(
                        task => Warn($"agent \\"{configId}\\": config-start-failed listener rejected: {Describe(Unwrap(task.Exception))}"),
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
            }
            catch (Exception listenerError)
            {
                Warn($"agent \\"{configId}\\": config-start-failed listener threw: {Describe(listenerError)}");
            }""",
          """            if (callback(args) is Task pending)
            {
                _ = pending.ContinueWith(
                    task => Warn($"agent \\"{configId}\\": config-start-failed listener rejected: {Describe(Unwrap(task.Exception))}"),
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }""")],
        [THROWING, ORDER],
    ),
    (
        "M6 返回任务的失败不再观察",
        [(STARTUP,
          """                if (callback(args) is Task pending)
                {
                    _ = pending.ContinueWith(
                        task => Warn($"agent \\"{configId}\\": config-start-failed listener rejected: {Describe(Unwrap(task.Exception))}"),
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }""",
          "                _ = callback(args);")],
        [REJECTED],
    ),
    (
        "M7 rejected 与 threw 两条文案互换",
        [(STARTUP,
          'config-start-failed listener rejected:',
          'config-start-failed listener threw:')],
        [REJECTED],
    ),
    (
        "M8 不再把 null 原因渲染成 undefined",
        [(STARTUP,
          '        error is null ? "undefined" : HarnessErrors.RenderChain(error);',
          '        HarnessErrors.RenderChain(error);')],
        [NULL_ERROR],
    ),
    (
        "M9 载荷里的原因写成 null",
        [(STARTUP,
          "        var payload = new ConfigStartFailedPayload { SessionId = sessionId, Error = error };",
          "        var payload = new ConfigStartFailedPayload { SessionId = sessionId, Error = null };")],
        [PAYLOAD],
    ),
    (
        "M10 先派发、后写那条失败警告",
        [(STARTUP,
          '        Warn($"agent \\"{configId}\\": config-driven {ActionName(action)} of \\"{sessionId}\\" failed: {Describe(error)}");\n\n',
          "")],
        [ORDER, WORDING],
    ),
    (
        "M11 监听器警告丢掉配置标签",
        [(STARTUP,
          'Warn($"agent \\"{configId}\\": config-start-failed listener threw: {Describe(listenerError)}");',
          'Warn($"config-start-failed listener threw: {Describe(listenerError)}");')],
        [LABEL],
    ),
    (
        "M12 任务的 AggregateException 不再拆包",
        [(STARTUP,
          "task => Warn($\"agent \\\"{configId}\\\": config-start-failed listener rejected: {Describe(Unwrap(task.Exception))}\"),",
          "task => Warn($\"agent \\\"{configId}\\\": config-start-failed listener rejected: {Describe(task.Exception)}\"),")],
        [REJECTED],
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
    return SOURCES["agent"] / filename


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

    # 先确认基线是绿的：否则后面每一格的红都不可信。
    # ⚠️ 顺序是**基线在前、快照在后**：上一轮被 SIGTERM 打断时 `finally` 不跑、源码留在
    # 变异态，若这时先 `snapshot()`，脏源码就被写进 pristine——"还原"会把变异当原样。
    # 基线红就 abort，pristine 保持上一份（那份是某一轮干净源码，不会被这一轮的脏源码覆盖）。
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

    snapshot()
    total = sum(1 for tag in SOURCES for _ in (PRISTINE / tag).iterdir())
    print(f"pristine snapshot: {total} files over {len(SOURCES)} dirs", flush=True)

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
