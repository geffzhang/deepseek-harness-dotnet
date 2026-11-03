r"""`request-header.spec.ts` 里 `Session.requestContext` 活动折叠那半边的变异：3 条。

用法：python porting/scripts/mut_request_context.py [--check] [--restore] [--only M1]

上游六条里本仓已有一（`KeepsTheLatestRouteMetadata`）＋ 新补三（种子首读、增量推进、
两读之间批量）。变异就打在 `Session.RequestContext()` 折叠的三个落点上：

  M1  水位条件反了（读后追加永远看不见）      ⇒ 两读之间追加的那批永远折不进来
  M2  取第一条而不是最后一条                  ⇒ 种子里两条 context 只认头一条
  M3  无关事件截断折叠（遇非 context 就停）    ⇒ 夹在中间的 user/message 挡住后面的 context

⚠️ 三条的对照都是 `RequestHeader_FoldsIncrementally`：同一个类里另一条折叠（头折叠），
   判据同形状但不经过被改的那条路——对照绿证明 DLL 是新的、红只来自被改的折叠。
⚠️ 上游还有一条 "exposes a frozen record"：JS 要 Object.isFrozen 挡可变对象，
   本仓 RequestContext 是不可变 record，没有靶子（形状缺口，不登号）。
"""

import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

FILES = {
    "session": REPO / "src" / "Dsh.Session" / "Session.cs",
}
PROJECT = REPO / "test" / "Dsh.Session.Tests" / "Dsh.Session.Tests.csproj"
EXE = REPO / "test" / "Dsh.Session.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Session.Tests.exe"

PREFIX = "Dsh.Session.Tests.SessionTests."
NAMES = {
    "seeded": PREFIX + "RequestContext_FoldsTheWholeSeedOnFirstRead_TakingTheLastRecord",
    "incremental": PREFIX + "RequestContext_AdvancesAcrossAppends_AndSkipsUnrelatedEvents",
    "batch": PREFIX + "RequestContext_FoldsABatchAppendedBetweenTwoReads",
    "header": PREFIX + "RequestHeader_FoldsIncrementally",
}

PRISTINE_DIR = REPO / "porting" / "scripts" / ".mut_request_context_pristine"

ONLY = {arg for arg in sys.argv[1:] if arg.startswith("M") and arg[1:].isdigit()}
TIMEOUT = 240

WATERMARK = r"""        if (_contextFoldSeq < _log.Count)"""

FIRST = r"""                    _contextFold = context.Context;"""

BREAK_ON_UNRELATED = r"""                if (_log[index] is RequestContextEvent context)
                {
                    _contextFold = context.Context;
                }"""

MUTATIONS = [
    (
        "M1",
        "水位条件反了（读后追加永远看不见）",
        [("session", WATERMARK, r"""        if (_contextFoldSeq >= _log.Count)""")],
        NAMES["batch"],
        NAMES["header"],
    ),
    (
        "M2",
        "取第一条而不是最后一条",
        [("session", FIRST, r"""                    _contextFold ??= context.Context;""")],
        NAMES["seeded"],
        NAMES["header"],
    ),
    (
        "M3",
        "无关事件截断折叠（遇非 context 就停）",
        [("session", BREAK_ON_UNRELATED, r"""                if (_log[index] is not RequestContextEvent)
                {
                    break;
                }

                _contextFold = ((RequestContextEvent)_log[index]).Context;""")],
        NAMES["batch"],
        NAMES["header"],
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
    out_path = Path(tempfile.gettempdir()) / f"mut_ctx_{method.split('.')[-1][:28]}.log"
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

    # ⚠️ 基线必须先重建：上一轮被中断时 `finally` 只还原**源码**，DLL 还留着变异（§231 踩过）。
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
