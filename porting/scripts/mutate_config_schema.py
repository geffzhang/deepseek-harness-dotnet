"""§184 的变异测试（B3.4h：`static Config` 的 schemastery 面）。

模板照 §179 那份（`mutate_agentglue.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

一片一条通道（`Dsh.AgentLoop.Tests`），只动本片新写的两个文件：
`AgentLoopConfigSchema.cs` 与 `AgentLoopConfig.cs`（M12 打 record 层那颗缺省常量）。

  M1  maxParallelToolCalls 不再有 min(1)
  M2  maxParallelToolCalls 不再有 step(1)
  M3  maxParallelToolCalls 不再有 default(10)
  M4  maxParallelToolCalls 不再 volatile
  M5  sessionId 不再有 min(1)
  M6  id 不再 required
  M7  maxTokens 不再有 max(2^53-1)
  M8  maxTokens 不再有 step(1)
  M9  reasoningEffort 不再有 min(1)
  M10 解析入口不再解 VolatileRef 包装
  M11 int32 守卫的阈值提到永远打不到的高度（C265 守卫失效）
  M12 record 层的缺省常量改成 0

⚠️ M5 / M9 打的是两条不同的 `min(1)`，M2 / M8 打的是两条不同的 `step(1)`——
fragment 里都带了各自的键名做上下文，谁也替代不了谁。

⚠️ M10 / M11 是"换判法"之后的守卫：判据读的东西必须经过这两条守卫才到得了。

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
RUNNER = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-cfgschema-pristine"
LOCK = PRISTINE.parent / "mut-cfgschema.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-cfgschema-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

SCHEMA = "AgentLoopConfigSchema.cs"
CONFIG = "AgentLoopConfig.cs"

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
MISSING_PARALLEL = "AMissingParallelCountFallsToTheSchemaDefaultThroughTheVolatileWrap"
EXPLICIT_PARALLEL = "AnExplicitParallelCountIsAcceptedAndUnwrapped"
PARALLEL_MIN = "AParallelCountBelowOneIsRejected"
PARALLEL_STEP = "AFractionalParallelCountIsRejected"
MISSING_AGENTS = "AMissingAgentListFallsToAnEmptyOne"
SESSION_MIN = "AnEmptySessionIdIsRejectedBeforeTheConstructorSeesIt"
RESUME_EMPTY = "AnEmptyResumeIdIsAcceptedByTheSchema"
ID_REQUIRED = "AMissingAgentIdIsRejected"
SCHEMA_MAX = "TheSchemaLayerAcceptsTheLargestSafeIntegerForMaxTokens"
INT32 = "MaxTokensBeyondInt32RangeIsRejectedAtTheParseEntry"
TOKENS_MAX = "MaxTokensAboveItsCeilingIsRejected"
TOKENS_STEP = "AFractionalMaxTokensIsRejected"
MAPPING = "AFullAgentEntryIsMappedFieldByField"
EMPTY_EFFORT = "AnEmptyReasoningEffortIsRejected"
TWO_DEFAULTS = "TheSameDefaultConstantSurvivesEitherCopyBeingRemoved"

MUTATIONS = [
    (
        "M1 maxParallelToolCalls 不再有 min(1)",
        [(SCHEMA,
          "        [\"maxParallelToolCalls\"] = SchemaNode.Number()\n"
          "            .Step(1)\n"
          "            .Min(1)\n",
          "        [\"maxParallelToolCalls\"] = SchemaNode.Number()\n"
          "            .Step(1)\n")],
        [PARALLEL_MIN],
    ),
    (
        "M2 maxParallelToolCalls 不再有 step(1)",
        [(SCHEMA,
          "        [\"maxParallelToolCalls\"] = SchemaNode.Number()\n"
          "            .Step(1)\n",
          "        [\"maxParallelToolCalls\"] = SchemaNode.Number()\n")],
        [PARALLEL_STEP],
    ),
    (
        "M3 maxParallelToolCalls 不再有 default(10)",
        [(SCHEMA,
          "            .Default(AgentLoopConfig.DefaultMaxParallelToolCalls)\n",
          "")],
        [MISSING_PARALLEL],
    ),
    (
        "M4 maxParallelToolCalls 不再 volatile",
        [(SCHEMA,
          "            .Default(AgentLoopConfig.DefaultMaxParallelToolCalls)\n"
          "            .Volatile(),",
          "            .Default(AgentLoopConfig.DefaultMaxParallelToolCalls),")],
        [EXPLICIT_PARALLEL, MISSING_PARALLEL],
    ),
    (
        "M5 sessionId 不再有 min(1)",
        [(SCHEMA,
          "            [\"sessionId\"] = SchemaNode.String().Min(1),",
          "            [\"sessionId\"] = SchemaNode.String(),")],
        [SESSION_MIN],
    ),
    (
        "M6 id 不再 required",
        [(SCHEMA,
          "            [\"id\"] = SchemaNode.String().Required(),",
          "            [\"id\"] = SchemaNode.String(),")],
        [ID_REQUIRED],
    ),
    (
        "M7 maxTokens 不再有 max(2^53-1)",
        [(SCHEMA,
          "            [\"maxTokens\"] = SchemaNode.Number().Step(1).Min(1).Max(9007199254740991),",
          "            [\"maxTokens\"] = SchemaNode.Number().Step(1).Min(1),")],
        [TOKENS_MAX],
    ),
    (
        "M8 maxTokens 不再有 step(1)",
        [(SCHEMA,
          "            [\"maxTokens\"] = SchemaNode.Number().Step(1).Min(1).Max(9007199254740991),",
          "            [\"maxTokens\"] = SchemaNode.Number().Min(1).Max(9007199254740991),")],
        [TOKENS_STEP],
    ),
    (
        "M9 reasoningEffort 不再有 min(1)",
        [(SCHEMA,
          "            [\"reasoningEffort\"] = SchemaNode.String().Min(1),",
          "            [\"reasoningEffort\"] = SchemaNode.String(),")],
        # 判据在 AnEmptyReasoningEffortIsRejected：与 sessionId 的 min(1) 各有各的落点。
        [EMPTY_EFFORT],
    ),
    (
        "M10 解析入口不再解 VolatileRef 包装",
        [(SCHEMA,
          "    private static object? UnwrapVolatile(object? value) =>\n"
          "        value is VolatileRef wrapped ? wrapped.Get() : value;",
          "    private static object? UnwrapVolatile(object? value) => value;")],
        [EXPLICIT_PARALLEL, MISSING_PARALLEL],
    ),
    (
        "M11 int32 守卫的阈值提到永远打不到的高度",
        [(SCHEMA,
          "        if (number > int.MaxValue)",
          "        if (number > long.MaxValue)")],
        [INT32, SCHEMA_MAX],
    ),
    (
        # §422：cap 已改成「活引用 / init 快照」两路 getter，缺省常量落在私有字段上。
        # ⚠️ 改成 0 会让 `new AgentLoopConfig()` 的 cap 变成 0 ⇒ 调度器池子一条都不起、
        # 判据挂到 300 秒 TIMEOUT（不是红）。按 §198「TIMEOUT 换落点、收窄到只碰目标分支」
        # 改成 +1：一样破坏「两处缺省常量必须一致」，但 cap 仍是正数，仍只打 TWO_DEFAULTS。
        "M12 record 层的缺省常量改成 11",
        [(CONFIG,
          "    private readonly int _maxParallelToolCalls = DefaultMaxParallelToolCalls;",
          "    private readonly int _maxParallelToolCalls = DefaultMaxParallelToolCalls + 1;")],
        [TWO_DEFAULTS],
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
