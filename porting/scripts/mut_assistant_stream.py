r"""§231（`assistant-stream.ts`）的变异：9 条。

用法：python porting/scripts/mut_assistant_stream.py [--check] [--restore] [--only M1]

上游这 140 行的行为全部经整条循环观察（`loop.spec.ts:78／130／163／196`、
`cancel.spec.ts:608／660`），本仓先落这个类，于是变异打在**类自己的五个落点**上：

  M1  `Start()` 不发帧                                    ⇒ 首帧不是 start、revision 不密集
  M2  `Push` 的 index 恒 0（不发号）                      ⇒ chunk 帧的位置不密集
  M3  结算失败时不发"放弃"帧                              ⇒ 末帧不是 end
  M4  结算失败时吞掉异常                                  ⇒ 调用方以为已落盘
  M5  末帧复用上一个 revision                             ⇒ 收不掉最后一行
  M6  `Stream` 恒空                                       ⇒ 持久流丢了（日志里只剩一条空记录）
  M7  `Push` 不喂装配器                                   ⇒ 装配结果空
  M8  `InterruptedBlocks` 改调 `Blocks`                   ⇒ 取消时抛"拼不完整"而不是交前缀
  M9  `ToWire` 两个值对调                                 ⇒ 结算事件类型说反

⚠️ 跑的是 `-method`：每条变异跑目标 ＋ 对照两个方法（对照必须绿），
   对照一律挑**不读被改那一格**的判据。
"""

import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

FILES = {
    "attempt": REPO / "src" / "Dsh.AgentLoop" / "AssistantStreamAttempt.cs",
    "frames": REPO / "src" / "Dsh.AgentLoop" / "AssistantStreamFrames.cs",
}
PROJECT = REPO / "test" / "Dsh.AgentLoop.Tests" / "Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test" / "Dsh.AgentLoop.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.AgentLoop.Tests.exe"

PREFIX = "Dsh.AgentLoop.Tests.AssistantStreamAttemptTests."
NAMES = {
    "dense": PREFIX + "PublishesOneDenseAttemptAndSettlesItOnTheCommittedSequence",
    "rejected": PREFIX + "AbandonsTheAttemptWhenTheDurableAppendIsRejected",
    "assembly": PREFIX + "AbandonsAStartedAttemptAfterFinalBlockAssemblyFails",
    "retry": PREFIX + "SettlesEachAttemptDenselyAcrossARetry",
    "interrupted": PREFIX + "KeepsTheVisiblePrefixUsageAndTerminalReplayStateOfAnInterruptedAttempt",
}

PRISTINE_DIR = REPO / "porting" / "scripts" / ".mut_assistant_stream_pristine"

ONLY = {arg for arg in sys.argv[1:] if arg.startswith("M") and arg[1:].isdigit()}
TIMEOUT = 240

START = r"""    public void Start() =>
        _emit(new AssistantStreamFrame.Started(AttemptId, _nextRevision(), Turn, Step));
"""

PUSH = r"""        var revision = _nextRevision();
        var index = _index;
        _index += 1;
        _emit(new AssistantStreamFrame.Delta(AttemptId, revision, index, timed.Time, timed.Chunk));
"""

ABANDON_THROW = r"""            Abandon();
            throw;
"""

SETTLE_END = r"""        _terminal = true;
        _emit(new AssistantStreamFrame.Ended(
            AttemptId,
            _nextRevision(),
            _index,
            new AssistantStreamOutcome.Committed(settlement, seq)));
"""

STREAM = r"""    public IReadOnlyList<AssistantStreamRecord> Stream => _accumulator.Snapshot();
"""

ASSEMBLER_PUSH = r"""        _assembler.Push(timed.Chunk);
"""

INTERRUPTED = r"""    public IReadOnlyList<ContentBlock> InterruptedBlocks() => _assembler.InterruptedBlocks();
"""

WIRE = r"""        AssistantSettlement.Message => SessionEventTypes.AssistantMessage,
        AssistantSettlement.Attempt => SessionEventTypes.AssistantAttempt,
"""

MUTATIONS = [
    (
        "M1",
        "Start() 不发帧",
        [("attempt", START, r"""    public void Start() =>
        _ = new AssistantStreamFrame.Started(AttemptId, _nextRevision(), Turn, Step);
""")],
        NAMES["dense"],
        NAMES["interrupted"],
    ),
    (
        "M2",
        "Push 的 index 恒 0",
        [("attempt", PUSH, r"""        var revision = _nextRevision();
        var index = 0;
        _index += 1;
        _emit(new AssistantStreamFrame.Delta(AttemptId, revision, index, timed.Time, timed.Chunk));
""")],
        NAMES["dense"],
        NAMES["interrupted"],
    ),
    (
        "M3",
        "结算失败时不发放弃帧",
        [("attempt", ABANDON_THROW, r"""            throw;
""")],
        NAMES["rejected"],
        NAMES["dense"],
    ),
    (
        "M4",
        "结算失败时吞掉异常",
        [("attempt", ABANDON_THROW, r"""            Abandon();
            seq = default;
""")],
        NAMES["rejected"],
        NAMES["dense"],
    ),
    (
        "M5",
        "末帧复用上一个 revision",
        [("attempt", SETTLE_END, r"""        _terminal = true;
        _emit(new AssistantStreamFrame.Ended(
            AttemptId,
            _nextRevision() - 1,
            _index,
            new AssistantStreamOutcome.Committed(settlement, seq)));
""")],
        NAMES["dense"],
        NAMES["rejected"],
    ),
    (
        "M6",
        "Stream 恒空",
        [("attempt", STREAM, r"""    public IReadOnlyList<AssistantStreamRecord> Stream => [];
""")],
        NAMES["dense"],
        NAMES["assembly"],
    ),
    (
        "M7",
        "Push 不喂装配器",
        [("attempt", ASSEMBLER_PUSH, r"""        _ = timed.Chunk;
""")],
        NAMES["dense"],
        NAMES["retry"],
    ),
    (
        "M8",
        "InterruptedBlocks 改调 Blocks",
        [("attempt", INTERRUPTED, r"""    public IReadOnlyList<ContentBlock> InterruptedBlocks() => _assembler.Blocks();
""")],
        NAMES["interrupted"],
        NAMES["dense"],
    ),
    (
        "M9",
        "ToWire 两个值对调",
        [("frames", WIRE, r"""        AssistantSettlement.Message => SessionEventTypes.AssistantAttempt,
        AssistantSettlement.Attempt => SessionEventTypes.AssistantMessage,
""")],
        NAMES["retry"],
        NAMES["assembly"],
    ),
]


def log(message):
    print(message, flush=True)


def build():
    started = time.time()
    result = subprocess.run(
        ["dotnet", "build", str(PROJECT), "-v", "q", "--nologo"],
        cwd=str(REPO), capture_output=True, text=True)
    ok = result.returncode == 0
    log(f"    构建{'通过' if ok else '失败'}（{time.time() - started:.1f} 秒）")
    if not ok:
        log(result.stdout[-3000:])
    return ok


def run_method(method):
    out_path = Path(tempfile.gettempdir()) / f"mut231_{method.split('.')[-1][:28]}.log"
    with out_path.open("wb") as sink:
        process = subprocess.Popen(
            [str(EXE), "-method", method, "-noColor"],
            cwd=str(REPO), stdout=sink, stderr=subprocess.STDOUT)
        try:
            process.wait(timeout=TIMEOUT)
        except subprocess.TimeoutExpired:
            subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)],
                           capture_output=True, check=False)
            try:
                process.wait(timeout=20)
            except subprocess.TimeoutExpired:
                pass
            return 0, 0, [f"<TIMEOUT {method.split('.')[-1][:24]}>"], True

    out = out_path.read_text(encoding="utf-8", errors="replace")
    total = failed = 0
    for line in out.splitlines():
        if "Total: " in line and "Failed: " in line:
            parts = line.split(",")
            total = int(parts[0].split("Total:")[1].strip())
            failed = int(parts[2].split("Failed:")[1].strip())
    return total, failed, [line.strip() for line in out.splitlines() if "[FAIL]" in line], False


def shape(method):
    total, failed, reds, hung = run_method(method)
    if hung:
        return "TIMEOUT", reds
    if total == 0:
        return "NO-TESTS", reds
    return ("RED" if failed else "GREEN"), reds


def main():
    originals = {key: path.read_text(encoding="utf-8") for key, path in FILES.items()}

    if "--check" in sys.argv:
        bad = 0
        for number, _, sites, _, _ in MUTATIONS:
            for key, old, _ in sites:
                hits = originals[key].count(old)
                head = old.strip().splitlines()[0][:48] if old.strip() else "<整块>"
                log(f"  {number}（{key}）[{head}]: 命中 {hits} 次")
                bad += 0 if hits == 1 else 1
        return 0 if bad == 0 else 3

    if "--restore" in sys.argv:
        if not PRISTINE_DIR.exists():
            log("没有 pristine 副本，无法还原")
            return 7
        for key, path in FILES.items():
            path.write_text((PRISTINE_DIR / f"{key}.cs").read_text(encoding="utf-8"),
                            encoding="utf-8")
            log(f"已从 pristine 副本还原 {path.relative_to(REPO)}")
        return 0

    offenders = [number for number, _, sites, _, _ in MUTATIONS
                 for key, old, _ in sites if originals[key].count(old) != 1]
    if offenders:
        log(f"源码不是原始状态（{offenders}）：先跑 `--restore`，别在这一份上算变异")
        return 6

    PRISTINE_DIR.mkdir(exist_ok=True)
    for key, path in FILES.items():
        (PRISTINE_DIR / f"{key}.cs").write_text(originals[key], encoding="utf-8")

    # ⚠️ 基线必须先重建：上一轮被中断时 `finally` 只还原**源码**，DLL 还留着变异。
    # 那时基线红的形式与被测缺陷一模一样（§231 踩过：丢掉的是两个 `Started` 帧，
    # 而序号 1／4 已经发出去了 ⇒ 看起来像"开始帧没进日志"的产品缺陷）。
    log("\n===== 起始重建 =====")
    if not build():
        log("‼️ 起始重建失败")
        return 5

    log("\n===== 起始基线（目标与对照都该是 GREEN）=====")
    for method in sorted(set(NAMES.values())):
        verdict, _ = shape(method)
        log(f"    {method.split('.')[-1][:60]}: {verdict}")
        if verdict != "GREEN":
            log("‼️ 基线不是全绿，先修判据再谈变异")
            return 8

    verdicts = []
    log(f"\n===== 第 {time.strftime('%H:%M:%S')} 轮 =====")
    try:
        for number, what, sites, target, control in MUTATIONS:
            if ONLY and number not in ONLY:
                continue
            if any(originals[key].count(old) != 1 for key, old, _ in sites):
                verdicts.append((number, "BAD-PATTERN", target))
                continue

            mutated = dict(originals)
            for key, old, new in sites:
                mutated[key] = mutated[key].replace(old, new)
            for key in {key for key, _, _ in sites}:
                FILES[key].write_text(mutated[key], encoding="utf-8")

            log(f"{number}: {what}")
            if not build():
                verdicts.append((number, "BUILD-FAIL", target))
                for key in {key for key, _, _ in sites}:
                    FILES[key].write_text(originals[key], encoding="utf-8")
                continue

            target_verdict, reds = shape(target)
            control_verdict, _ = shape(control)

            if target_verdict != "RED":
                verdict = f"NOT-RED({target_verdict})"
            elif control_verdict != "GREEN":
                verdict = f"RED-BUT-COLLATERAL({control.split('.')[-1][:24]}={control_verdict})"
            else:
                verdict = f"RED（对照 {control_verdict}）"

            log(f"    目标 {target.split('.')[-1][:52]} ⇒ {target_verdict}；"
                f"对照 {control.split('.')[-1][:52]} ⇒ {control_verdict}")
            if reds:
                log("      · " + " / ".join(line.split("  ")[0].strip() for line in reds))
            verdicts.append((number, verdict, target))
            for key in {key for key, _, _ in sites}:
                FILES[key].write_text(originals[key], encoding="utf-8")
    finally:
        for key, path in FILES.items():
            path.write_text(originals[key], encoding="utf-8")
        if not build():
            log("‼️ 还原后的重建失败")
            return 5

    log("\n===== 变异表 =====")
    for number, verdict, _ in verdicts:
        log(f"{number}: {verdict}")
    good = sum(1 for _, verdict, _ in verdicts if verdict.startswith("RED"))
    log(f"\n红 {good} / 共 {len(verdicts)}")
    return 0 if good == len(verdicts) else 4


if __name__ == "__main__":
    sys.exit(main())
