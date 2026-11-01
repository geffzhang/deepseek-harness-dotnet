"""§195 的变异测试（`ptc-calls.ts` 的 `PtcCalls` ＋ 取消原语上移带来的两格 ＋ `sandbox/mode` 编解码）。

模板照 §194 那份（`mutate_py_types.py`），五条硬要求原样保留：先 `rmtree` 再 `snapshot()`、
变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、
脚本末尾从 pristine 还原并重建。**基线绿了才拍快照**（§185：被 SIGTERM 打断时 `finally`
不跑，先拍快照会把脏源码写进 pristine）。

与上一片不同的三点：

1. **三个源目录、三个判据工程**。`PtcCalls` 在 `Dsh.Tools`（判据在 `Dsh.Tools.Tests`）、
   取消原语在 `Dsh.Infra`（判据在 `Dsh.AgentLoop.Tests`，它本来就是那一族判据的家）、
   `sandbox/mode` 的编解码在 `Dsh.Session.Json`（判据在 `Dsh.Session.Json.Tests`）。
   于是每条变异自带 `suite`，基线与还原也要三个工程都绿。
2. **两处"只删一行等于改了语义"的地方要用 `_ = x;` 顶住**：`private` 字段一旦既不赋值也
   不被读，编译器会给 CS0414/CS0649，而本仓"警告即错误"——于是"删掉 `_disposed = true;`"
   这种变异会**编译失败**而不是红。写成 `_ = _disposed;` 是保留一次读、去掉副作用。
   这是本脚本里最容易犯的一类手误（§194 的 M22 就栽在引号层数上）。
3. **一条预期恒绿**（M13，见下），如实记 GREEN 并写清理由，不当覆盖算。

  M1  等前驱改成"只等一次、且只等最先完成的那个"（整段循环一起换：留 `WhenAny` 在循环里是**同一个行为**）
  M2  准入不看调用方取消（删 `signal.ThrowIfAborted()`）
  M3  拿到合成信号之前就读模式（顺序反过来；抓它的判据是 `ReadsTheModeAtAdmission…`）
  M4  交给调用的信号只跟随策略变更（丢掉调用方那一路）
  M5  失败不结算（删 `finally` 里的 `done.SetResult()`）
  M6  取消判据反过来（`!=` → `==`）
  M7  拆解之后仍然放行（`if (_disposed)` 那段去掉抛）
  M8  拆解不置位（`_disposed = true;` → `false`：保留赋值，否则 CS0649 变编译失败）
  M9  拆解不中止在飞调用（只等不取消）
  M10 订阅只在本作用域（`global: true` → `false`，**预期恒绿**）
  M11 `throwIfAborted` 未中止时也抛
  M12 `throwIfAborted` 抛一个新异常（不复用原因）
  M13 合成信号的 `Dispose` 什么都不做
  M14 合成信号只注册一侧
  M15 解码器把认不出的模式落回只读（不抛）
  M16 编码器永不写委派标记

⚠️ **M10 预期恒绿，理由是实测过的**：`global: false` 只会把监听器的可见范围收窄到本作用域的
载体，而判据里两个会话共用同一个 `Context`（上游夹具也是），于是"另一个会话改模式不取消"
那一条在两种写法下同结果。它**不算覆盖**，与 §194 的 M11 同族（本仓不可观测 ⇒ 改打方向）。
真正判住"按会话分桶"的是 M6 与 M7 之外的 `CommitsPolicy…` 的第二段断言——它靠的是
`_calls` 的键，不是订阅范围。

⚠️ **故意不写的一条**：`AbortSignal.Any` 里"已经中止的一侧立刻传过去"那个分支删不掉
（`Register` 在已取消令牌上同步回调 ⇒ 结果相同）。删了恒绿，而那说明它是性能细节而非语义，
所以理由写在实现里，不在这里造假。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

FILES = {
    "PtcCalls.cs": REPO / "src" / "Dsh.Tools",
    "AbortSignal.cs": REPO / "src" / "Dsh.Infra",
    "SessionEventJson.cs": REPO / "src" / "Dsh.Session.Json",
    "SessionEventReader.cs": REPO / "src" / "Dsh.Session.Json",
}

SOURCES = sorted({path for path in FILES.values()})

# suite 可以写成 `base#ClassName`：变异只跑那一个判据类。
# 为什么要这个：M12 改的是 `ThrowIfAborted` 的**异常类型**，而它在别处也会被调到 ⇒
# 整个 `Dsh.AgentLoop.Tests` 的失败形态是**挂住**（不是变红）。缩小到那一类才给得出结论；
# 而"挂住"本身如实记 TIMEOUT、不当覆盖算（先记一次，才有了这个开关）。
SUITES = {
    "tools": (
        REPO / "test" / "Dsh.Tools.Tests" / "Dsh.Tools.Tests.csproj",
        REPO / "test" / "Dsh.Tools.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe",
    ),
    "loop": (
        REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj",
        REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe",
    ),
    "json": (
        REPO / "test" / "Dsh.Session.Json.Tests" / "Dsh.Session.Json.Tests.csproj",
        REPO / "test" / "Dsh.Session.Json.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Session.Json.Tests.exe",
    ),
}

PRISTINE = REPO / "porting" / "scripts" / "mut-ptccalls-pristine"
LOCK = PRISTINE.parent / "mut-ptccalls.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-ptccalls-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
COMMITS = "CommitsPolicyImmediatelyCancelsExistingCallsAndWaitsForCleanupBeforeReadingTheMode"
FAILED = "ReleasesFailedCallsAndAllowsSamePolicyCallsToOverlap"
HONORS = "HonorsCancellationWhileWaitingForACanceledPredecessor"
UNLOADS = "UnloadsTheRegistryOnlyAfterCallsStopAndRefusesLateAdmission"
EVERY = "WaitsForEveryCanceledPredecessorNotJustTheFirst"
CANCELED_FAIL = "ReleasesACanceledCallThatFailsSoSuccessorsAreNotBlockedForever"
FORWARDS = "ForwardsCallerCancellationIntoTheSignalHandedToTheCall"
READS_MODE = "ReadsTheModeAtAdmissionSoLaterChangesToThatValueDoNotCancel"

THROW = "ThrowIfAbortedDoesNothingUntilAbortedAndThenThrowsTheReasonItself"
WRAP = "ThrowIfAbortedWrapsAReasonThatIsNotAnException"
ANY = "AnyForwardsAnAbortedSideAndStopsFollowingAfterDisposal"

ENCODE = "Encode_SandboxModeWritesTheWireSpellingAndOnlyTheDelegationMarker"
REFUSED = "UnknownSandboxModeAndSourceAreRefused"

# 每一条：(标题, [(文件名, 原文, 变异体)], 预期命中, suite)
MUTATIONS = [
    (
        "M1 只等一次、且只等最先完成的那一个",
        [("PtcCalls.cs",
          "        while (true)\n"
          "        {\n"
          "            var pending = CanceledPredecessors(sessionId);\n"
          "            if (pending.Count == 0)\n"
          "            {\n"
          "                break;\n"
          "            }\n"
          "\n"
          "            await Task.WhenAll(pending).ConfigureAwait(false);\n"
          "        }",
          "        var pendingOnce = CanceledPredecessors(sessionId);\n"
          "        if (pendingOnce.Count > 0)\n"
          "        {\n"
          "            await Task.WhenAny(pendingOnce).ConfigureAwait(false);\n"
          "        }")],
        [EVERY],
        "tools",
    ),
    (
        "M2 准入不看调用方取消",
        [("PtcCalls.cs", "        signal.ThrowIfAborted();\n", "")],
        [HONORS],
        "tools",
    ),
    (
        "M3 拿到合成信号之前就读模式",
        [("PtcCalls.cs",
          "        while (true)\n        {\n            var pending = CanceledPredecessors(sessionId);",
          "        var standing = mode();\n        while (true)\n        {\n            var pending = CanceledPredecessors(sessionId);"),
         ("PtcCalls.cs",
          "        var call = new Call(mode(), controller, done.Task);",
          "        var call = new Call(standing, controller, done.Task);")],
        [READS_MODE],
        "tools",
    ),
    (
        "M4 交给调用的信号只跟随策略变更",
        [("PtcCalls.cs",
          "        using var linked = AbortSignal.Any(signal, controller.Signal);",
          "        using var linked = AbortSignal.Any(controller.Signal, controller.Signal);")],
        [FORWARDS],
        "tools",
    ),
    (
        "M5 失败不结算",
        [("PtcCalls.cs", "            done.SetResult();\n", "")],
        [CANCELED_FAIL],
        "tools",
    ),
    (
        "M6 取消判据反过来",
        [("PtcCalls.cs",
          "            if (call.Mode != change.Mode)",
          "            if (call.Mode == change.Mode)")],
        [COMMITS],
        "tools",
    ),
    (
        "M7 拆解之后仍然放行",
        [("PtcCalls.cs",
          "        if (_disposed)\n        {\n            throw new InvalidOperationException(DisposedMessage);\n        }",
          "        _ = _disposed;")],
        [UNLOADS],
        "tools",
    ),
    (
        "M8 拆解不置位",
        [("PtcCalls.cs", "        _disposed = true;", "        _disposed = false;")],
        [UNLOADS],
        "tools",
    ),
    (
        "M9 拆解只等不取消",
        [("PtcCalls.cs",
          "        foreach (var call in inFlight)\n        {\n            call.Controller.Abort(new InvalidOperationException(DisposedMessage));\n        }",
          "        foreach (var call in inFlight)\n        {\n            _ = call.Mode;\n        }")],
        [UNLOADS],
        "tools",
    ),
    (
        "M10 订阅只在本作用域（预期恒绿）",
        [("PtcCalls.cs",
          "        ctx.On(SessionStore.EventEvent, OnSessionEvent, global: true);",
          "        ctx.On(SessionStore.EventEvent, OnSessionEvent, global: false);")],
        [],
        "tools",
    ),
    (
        "M11 throwIfAborted 未中止时也抛",
        [("AbortSignal.cs",
          "        if (!IsAborted)\n        {\n            return;\n        }\n\n        var reason = Reason;",
          "        var reason = Reason;")],
        [THROW],
        "loop",
    ),
    (
        "M12 throwIfAborted 抛一个新异常",
        [("AbortSignal.cs",
          '        throw reason as Exception\n'
          '            ?? new InvalidOperationException(\n'
          '                $"the abort reason is not an exception, so it cannot be rethrown as-is: {reason ?? "<none>"}");',
          '        throw new InvalidOperationException(reason?.ToString() ?? "aborted");')],
        # 注意 HONORS **不在**预期里：它只比 message，包一层照样读到 "caller canceled"。
        # 抓这条变异的是 THROW 那句 `Assert.Same`——正是"实例比较"存在的理由。
        [THROW],
        "loop#AbortRacesTests",
    ),
    (
        "M13 合成的 Dispose 什么都不做",
        [("AbortSignal.cs",
          "        _first.Dispose();\n        _second.Dispose();",
          "        _ = _first;\n        _ = _second;")],
        [ANY],
        "loop",
    ),
    (
        "M14 合成只注册一侧",
        [("AbortSignal.cs",
          "            first.Token.Register(() => composite.Abort(first.Reason ?? new OperationCanceledException())),",
          "            default,")],
        [ANY],
        "loop",
    ),
    (
        "M15 认不出的模式落回只读",
        [("SessionEventReader.cs",
          "                if (!SandboxModes.TryParse(declaredMode, out var mode))\n                {\n                    throw new SessionFormatException(\n                        $\"{subject} sandbox mode \\\"{declaredMode}\\\" is not a known mode\");\n                }",
          "                if (!SandboxModes.TryParse(declaredMode, out var mode))\n                {\n                    mode = SandboxMode.ReadOnly;\n                }")],
        [REFUSED],
        "json",
    ),
    (
        "M16 编码器永不写委派标记",
        [("SessionEventJson.cs",
          "        SandboxModeEvent sandbox => sandbox.IsDelegation",
          "        SandboxModeEvent sandbox => !sandbox.IsDelegation")],
        [ENCODE],
        "json",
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
            for image in ("Dsh.Tools.Tests.exe", "Dsh.AgentLoop.Tests.exe",
                          "Dsh.Session.Json.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            return 124, f"<timeout after {timeout}s>"

    return done.returncode, OUT.read_text(encoding="utf-8", errors="replace")


def target_of(filename):
    return FILES[filename]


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
            target = target_of(filename)
            if not target.exists():
                print(f"{label}: MISSING FILE {target}", flush=True)
                problems += 1
                continue
            count = (target / filename).read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x in {filename}: {old.strip()[:70]!r}", flush=True)
                problems += 1
    print(f"fragment check: {len(MUTATIONS)} mutations, {problems} problems", flush=True)
    return 0 if problems == 0 else 6


def baseline(suites):
    """选中的判据工程都要绿：任何一格红着，后面每一格的红都不可信。

    ⚠️ **判据 exe 一律从仓库根目录跑**（`cwd=REPO`）。本片实测：同一个 `Dsh.AgentLoop.Tests.exe`、
同一份二进制，**从 `bin/Debug/net11.0` 里跑会停在 `Starting:`**（180 秒无输出；`-parallel none`
与默认 `collections` 都挂，`-parallel assemblies` 不挂），从仓库根跑是 **179 / 0.65 秒**。
逐类跑（15 个 `-class`，合计 179）在 bin 目录下也全过 ⇒ 是**跨类**的相互作用、且与 cwd 有关；
根因未查明（同 §189 的处置：先记实测）。这条给"挂住家族"补了一个维度：**跑在哪个目录也是变量**。

⚠️ **基线要跑两遍**，理由是本仓那条"挂住的家族"（`11-test-baseline.md` 第 52 次起）：
    同一份二进制、同一个 exe，一次 0.35 秒 179 条、下一次可能跑满上限**一行汇总都不给**。
    本片实测过一回（`loop` 基线 300 秒超时，紧接着手工连跑两遍都是 179 / 0.35 秒）。
    "连跑两次"是这一族的常规动作，不是对判据放宽——第二遍拿不到照样中止。
    """
    verdicts = {}
    for suite in sorted(suites):
        project, runner = SUITES[suite.partition("#")[0]]
        code, out = run(["dotnet", "build", str(project), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            print(f"BASELINE BUILD FAILED ({suite}) -- aborting", flush=True)
            print(out[-3000:], flush=True)
            return None

        command = [str(runner)]
        klass = suite.partition("#")[2]
        if klass:
            command += ["-class", f"Dsh.AgentLoop.Tests.{klass}"]

        found = None
        for attempt in (1, 2):
            code, out = run(command, timeout=180, cwd=REPO)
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
    for image in ("Dsh.Tools.Tests.exe", "Dsh.AgentLoop.Tests.exe",
                  "Dsh.Session.Json.Tests.exe", "testhost.exe"):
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
            command += ["-class", f"Dsh.AgentLoop.Tests.{klass}"]
        code, out = run(command, timeout=180, cwd=REPO)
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
    after = baseline(suites)
    print(f"RESTORE: {'ok' if after else 'FAILED'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
