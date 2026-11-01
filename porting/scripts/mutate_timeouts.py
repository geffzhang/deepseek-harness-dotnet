"""§197 的变异测试（`util/timeout` 的共享超时算术）。

模板照 §196 那份（`mutate_define_tool.py`），五条硬要求原样保留：先 `rmtree` 再 `snapshot()`、
变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、
脚本末尾从 pristine 还原并重建。**基线绿了才拍快照**（§185：被 SIGTERM 打断时 `finally`
不跑，先拍快照会把脏源码写进 pristine）。

这一片的两个特点：

1. **三个源文件同一个目录**（`src/Dsh.Infra` 的 `Timeouts.cs` / `TimeoutReason.cs` /
   `IdleWatchdog.cs`），所以快照只需要一个桶。
2. **判据全部靠夹具拨表**（`ManualTime`），没有一条靠真实时间 ⇒ 每条变异都跑不满 1 秒，
   没有 TIMEOUT 这一族。

  M1  TimeoutReason 的文案少 ` after `（整句判据抓得住）
  M2  TimeoutReason 的 code 被改写（`code + "!"`）
  M3  clampTimeout 丢掉"缺省用 fallback"（`requested ?? max`）
  M4  clampTimeout 完全不看非正数
  M5  clampTimeout 放行 0（`<= 0` → `< 0`）
  M6  clampTimeout 不上夹（去掉 Min）
  M7  clampTimeout 的文案把 `name` 写死成 `timeoutMs`
  M8  deadline 去掉 `timeoutMs <= 0` 那条早返回（0 与负数都去武装计时器）
  M9  deadline 在 `<= 0` 时不交回上游信号本身（包一层新的）
  M10 deadline 去掉上界守卫
  M11 deadline 不造计时器（`handle` 恒为 null）
  M12 deadline 不与上游融合（只用自己的计时器信号）
  M13 timeoutOf 忽略 `code`（不按能力自己的码收窄）
  M14 timeoutOf 把任意异常都当超时
  M15 Deadline.Dispose 不清计时器

⚠️ **故意不写的一条**：`Deadline.Dispose` 里的 `_link.Dispose()`。摘掉注册之后"上游信号上少了
一个回调"在本仓**不可观测**（合成信号已经没人持有），删掉它一条判据都不会红 ⇒ 如实记
"本仓不可观测"，不造假变异（同 §195 对 `AbortSignal.Any` 里"已中止一侧立刻传过去"的处置）。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

FILES = {
    "Timeouts.cs": REPO / "src" / "Dsh.Infra",
    "TimeoutReason.cs": REPO / "src" / "Dsh.Infra",
    "IdleWatchdog.cs": REPO / "src" / "Dsh.Infra",
}

SOURCES = sorted({path for path in FILES.values()})

SUITES = {
    "infra": (
        REPO / "test" / "Dsh.Infra.Tests" / "Dsh.Infra.Tests.csproj",
        REPO / "test" / "Dsh.Infra.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Infra.Tests.exe",
    ),
}

PRISTINE = REPO / "porting" / "scripts" / "mut-timeouts-pristine"
LOCK = PRISTINE.parent / "mut-timeouts.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-timeouts-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
TIMEOUT_REASON = "CarriesTheCodeTheElapsedMsAndTheUpstreamMessage"
FILLS_DEFAULT = "FillsTheDefaultWhenTheHintIsAbsent"
CAPS_HINT = "CapsTheHintAtMax"
KEEPS_VALID = "KeepsAValidHintUnderTheCap"
CAPS_DEFAULT = "CapsTheDefaultItselfWhenTheDefaultExceedsMax"
REJECT_NON_POSITIVE = "RejectsANonPositiveHintWithTheCallerProvidedName"
ABORTS_ON_TIMEOUT = "AbortsOnTimeoutWithATimeoutReasonAfterTheElapsedMs"
DISPOSE_CLEARS = "DisposeClearsTheTimerSoNoAbortFiresAfterwards"
REJECTS_DELAYS = "RejectsDelaysThatNodeWouldClampToOneMillisecond"
UPSTREAM_CANCEL = "AbortsOnUpstreamCancellationClassifiedAsNotATimeout"
CANCEL_WINS = "CancelWinsWhenItFiresBeforeTheTimeout"
TIMEOUT_WINS = "TimeoutWinsWhenItFiresBeforeUpstreamCancellation"
PRE_ABORTED = "ForwardsAPreAbortedUpstreamSignalImmediately"
ARMS_NO_TIMER = "ArmsNoTimerAndForwardsOnlyTheUpstreamSignal"
FORWARDS_UPSTREAM = "ForwardsTheUpstreamSignalItselfOnTheNoTimeoutPath"
DISPOSE_NOT_CANCEL = "DisposeDoesNotCancelTheUpstreamSignalOnTheNoTimeoutPath"
NEVER_ABORTING = "ReturnsANeverAbortingSignalWithANoOpDisposerWhenThereIsNoUpstream"
NEGATIVE_AS_ZERO = "TreatsANegativeTimeoutTheSameAsZero"
BARE_CARRIER = "ClassifiesABareReasonCarrierThatHoldsATimeoutReason"
RETURNS_NULL = "ReturnsNullForANonTimeoutReason"
MATCHES_ONLY_CODE = "MatchesOnlyTheRequestedCodeWhenOneIsGiven"
NESTED = "DoesNotMisclassifyAnOuterDeadlineTimeoutAsTheInnerCode"
SHARED = "SharesOneReasonTypeWithTheIdleWatchdog"

# 每一条：(标题, [(文件名, 原文, 变异体)], 预期命中, suite)
MUTATIONS = [
    (
        "M1 TimeoutReason 文案少 after",
        [("TimeoutReason.cs", ': base($"{code} after {timeoutMs}ms")', ': base($"{code} {timeoutMs}ms")')],
        [TIMEOUT_REASON],
        "infra",
    ),
    (
        "M2 TimeoutReason 的 code 被改写",
        [("TimeoutReason.cs", "        Code = code;", '        Code = code + "!";')],
        [TIMEOUT_REASON, MATCHES_ONLY_CODE, NESTED],
        "infra",
    ),
    (
        "M3 clampTimeout 丢掉 fallback",
        [("Timeouts.cs", "return Math.Min(requested ?? fallback, max);",
          "return Math.Min(requested ?? max, max);")],
        [FILLS_DEFAULT],
        "infra",
    ),
    (
        "M4 clampTimeout 不看非正数",
        [("Timeouts.cs",
          "        if (requested is { } hint && hint <= 0)\n"
          "        {\n"
          f'            throw new ArgumentOutOfRangeException(name, hint, $"{{name}} must be a positive finite number");\n'
          "        }\n\n",
          "")],
        [REJECT_NON_POSITIVE],
        "infra",
    ),
    (
        "M5 clampTimeout 放行 0",
        [("Timeouts.cs", "if (requested is { } hint && hint <= 0)", "if (requested is { } hint && hint < 0)")],
        [REJECT_NON_POSITIVE],
        "infra",
    ),
    (
        "M6 clampTimeout 不上夹",
        [("Timeouts.cs", "return Math.Min(requested ?? fallback, max);",
          "return requested ?? fallback;")],
        [CAPS_HINT, CAPS_DEFAULT],
        "infra",
    ),
    (
        "M7 clampTimeout 文案写死 timeoutMs",
        [("Timeouts.cs",
          f'            throw new ArgumentOutOfRangeException(name, hint, $"{{name}} must be a positive finite number");',
          '            throw new ArgumentOutOfRangeException(name, hint, "timeoutMs must be a positive finite number");')],
        [REJECT_NON_POSITIVE],
        "infra",
    ),
    (
        "M8 deadline 去掉 <=0 早返回",
        [("Timeouts.cs",
          "        if (timeoutMs <= 0)\n"
          "        {\n"
          "            // 后台工作：只有上游，没有本方计时器。上游原样交回（同一个实例）。\n"
          "            return new Deadline(upstream ?? new AbortController().Signal);\n"
          "        }\n\n",
          "")],
        [ARMS_NO_TIMER, NEVER_ABORTING, NEGATIVE_AS_ZERO, FORWARDS_UPSTREAM],
        "infra",
    ),
    (
        "M9 deadline 不交回上游信号本身",
        [("Timeouts.cs",
          "            return new Deadline(upstream ?? new AbortController().Signal);",
          "            return new Deadline(new AbortController().Signal);")],
        [FORWARDS_UPSTREAM, ARMS_NO_TIMER],
        "infra",
    ),
    (
        "M10 deadline 去掉上界守卫",
        [("Timeouts.cs", "if (timeoutMs > MaxTimerDelayMs)", "if (timeoutMs > long.MaxValue)")],
        [REJECTS_DELAYS],
        "infra",
    ),
    (
        "M11 deadline 不造计时器",
        [("Timeouts.cs",
          "        var handle = (time ?? TimeProvider.System).CreateTimer(\n"
          "            static state =>\n"
          "            {\n"
          "                var (controller, stamp) = ((AbortController, TimeoutReason))state!;\n"
          "                _ = controller.Abort(stamp);\n"
          "            },\n"
          "            (timer, reason),\n"
          "            TimeSpan.FromMilliseconds(timeoutMs),\n"
          "            Timeout.InfiniteTimeSpan);",
          "        ITimer? handle = null;\n        _ = reason;")],
        [ABORTS_ON_TIMEOUT, TIMEOUT_WINS],
        "infra",
    ),
    (
        "M12 deadline 不与上游融合",
        [("Timeouts.cs",
          "        var link = AbortSignal.Any(upstream, timer.Signal);\n"
          "        return new Deadline(link.Signal, handle, link);",
          "        return new Deadline(timer.Signal, handle);")],
        [UPSTREAM_CANCEL, CANCEL_WINS, PRE_ABORTED, NESTED],
        "infra",
    ),
    (
        "M13 timeoutOf 忽略 code",
        [("Timeouts.cs", "TimeoutOfReason(signal?.Reason, code);", "TimeoutOfReason(signal?.Reason);")],
        [MATCHES_ONLY_CODE, NESTED],
        "infra",
    ),
    (
        "M14 timeoutOf 把任意异常都当超时",
        [("Timeouts.cs",
          "        reason is TimeoutReason timeout && (code is null || string.Equals(timeout.Code, code, StringComparison.Ordinal))\n"
          "            ? timeout\n"
          "            : null;",
          "        reason is Exception failure && (code is null || string.Equals(failure.Message, code, StringComparison.Ordinal))\n"
          '            ? new TimeoutReason(code ?? "UNKNOWN", 0)\n'
          "            : null;")],
        [RETURNS_NULL, BARE_CARRIER, MATCHES_ONLY_CODE],
        "infra",
    ),
    (
        "M15 Deadline.Dispose 不清计时器",
        [("Timeouts.cs", "        _timer?.Dispose();\n        _link.Dispose();", "        _link.Dispose();")],
        [DISPOSE_CLEARS],
        "infra",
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
            for image in ("Dsh.Infra.Tests.exe", "testhost.exe"):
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

    ⚠️ 判据 exe 一律从**仓库根目录**跑（`cwd=REPO`），并且跑两遍。
    """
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
    for image in ("Dsh.Infra.Tests.exe", "testhost.exe"):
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
            command += ["-class", f"Dsh.Infra.Tests.{klass}"]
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
