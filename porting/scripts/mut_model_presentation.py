"""§220（呈现模式：事件不派生、默认值、直呼被拒时带路由）的变异：4 条，每条必须让指定判据变红。

用法：python porting/scripts/mut_model_presentation.py [--check] [--restore] [--only M2,M3]

纪律（与前五片同）：变异必须能编译；还原后**强制重建**；起始必须**原始**。
落点是三个文件：`Dsh.Session/SessionSurfaceGuards.cs`（派生器）、
`Dsh.Session/SurfaceFold.cs`（表面准入）、`Dsh.Tools/ToolRuntime.cs`（三条）。
每条变异是一组 `(文件, 原文, 变异)` 片段——**多片段**为的是"一个因、全部落点一起删"（§219 的教训）。

⚠️ 输出进临时文件 ＋ 超时 `taskkill /F /T`；`Total == 0` 一律当**没测到**。
范围是**三个类**各跑一次：`ModelPresentationTests`（本片四条目标）＋ `RunCodeWireTests`
（投影面，M3 会同因红）＋ `ToolRuntimeRegistryTests`（cap 与折叠，M2／M3 会同因红）。

每条都先问过"两种写法在哪些输入上分岔"：
- M1 让 `tool/ptc-dispatch` 进表面**且**派生器给它编一条消息 —— 两处必须一起改，见下；
- M2 把并行上限的默认值从 10 改成 8：判据里那格 `Assert.Equal(10, …)` 是唯一能看出来的地方；
- M3 把默认呈现模式从 native 翻成 ptc：`get(run_code)` 由 null 变成有值；
- M4 把"直呼被拒"的路由那句话摘掉：错误码不变，只有 message 变——这正是上游注释说的
  "The denial carries the route instead"。

⚠️ **M1 为什么是两处**：这道规则有**两道闸门**，而且其中一道长在类型系统上（`C113`）：
`UnknownSessionEvent` 在类型上就没有 `SurfaceOp` 那一格，于是
`SurfaceFold.PlanFor` 的 `surfaceOp is not { } op ⇒ null` 根本不把它放进 `Nodes`，
`Session.DeriveMessages` 也不会把它交给派生器。只改派生器（第一版的 M1）**一定绿**——
派生器根本没被问到这条事件。要打穿类型系统只能两处一起改。
"""

import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
TEST_DIR = REPO / "test" / "Dsh.Tools.Tests"
PROJECT = TEST_DIR / "Dsh.Tools.Tests.csproj"
EXE = TEST_DIR / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe"

FILES = {
    "surface": REPO / "src" / "Dsh.Session" / "SessionSurfaceGuards.cs",
    "fold": REPO / "src" / "Dsh.Session" / "SurfaceFold.cs",
    "tools": REPO / "src" / "Dsh.Tools" / "ToolRuntime.cs",
}

SUITE = [
    "Dsh.Tools.Tests.ModelPresentationTests",
    "Dsh.Tools.Tests.RunCodeWireTests",
    "Dsh.Tools.Tests.ToolRuntimeRegistryTests",
]

# 每条：编号、说明、片段表（文件键, 原文, 变异）列表、期望打红的判据名。
MUTATIONS = [
    (
        "M1",
        "未知事件既进表面、又派生成一条用户消息（双闸门，一块打穿）",
        [
            (
                "fold",
                """        if (surfaceOp is not { } op)
        {
            return null;
        }""",
                """        if (surfaceOp is not { } op)
        {
            if (evt is UnknownSessionEvent)
            {
                return new SurfacePlan.Append(evt.Seq);
            }

            return null;
        }""",
            ),
            (
                "surface",
                """            _ => null,
        };""",
                """            _ => evt is UnknownSessionEvent ? Messages.CreateUserMessage([]) : null,
        };""",
            ),
        ],
        "DoesNotDeriveAModelMessageFromAPtcDispatchEvent",
    ),
    (
        "M2",
        "并行上限的默认值不是 10（守卫仍在，装载照样成功）",
        [
            (
                "tools",
                """    int MaxParallelSubCalls = 10);""",
                """    int MaxParallelSubCalls = 8);""",
            ),
        ],
        "ADeploymentDefaultOfPtcRegistersRunCodeUnderItsDefaultCap",
    ),
    (
        "M3",
        "默认呈现模式翻成 PTC（不给配置也把 run_code 装进去）",
        [
            (
                "tools",
                """    ToolPresentationMode Mode = ToolPresentationMode.Native,""",
                """    ToolPresentationMode Mode = ToolPresentationMode.Ptc,""",
            ),
        ],
        "ADeploymentWithoutConfigDefaultsToNativeSoRunCodeIsNotRegistered",
    ),
    (
        "M4",
        "直呼被拒时不再带路由（错误码不变，只有文案变）",
        [
            (
                "tools",
                """                    $"only `{RunCodeName}` is callable directly — call `{input.Name}` from inside a `{RunCodeName}` program instead")));""",
                """                    null)));""",
            ),
        ],
        "DeniesAModelDirectCallUnderPtcWithTheRouteInTheMessage",
    ),
]

# `--only M2,M3` 只跑指定的几条（改完一条变异之后补跑用）。
ONLY = [part.strip() for part in
        (sys.argv[sys.argv.index("--only") + 1].split(",") if "--only" in sys.argv else [])]


LOG = Path(__file__).resolve().parent / ".mut_model_presentation.log"
PRISTINE_DIR = Path(__file__).resolve().parent / ".mut_model_presentation.pristine"


def log(text=""):
    """进度同时进 stdout 与日志文件（⚠️ 别用 `| tail`：挂住那轮之后的进度全丢）。"""
    print(text, flush=True)
    with LOG.open("a", encoding="utf-8") as handle:
        handle.write(text + "\n")


def shell(command, timeout=400):
    return subprocess.run(command, cwd=str(REPO), shell=True, capture_output=True,
                          text=True, encoding="utf-8", errors="replace", timeout=timeout)


def build():
    result = shell(f'dotnet build "{PROJECT}" --nologo')
    if result.returncode != 0:
        tail = "\n".join(result.stdout.strip().splitlines()[-6:])
        log(f"    ‼️ 构建失败：\n{tail}")
        return False
    return True


def run_class(klass, timeout=180):
    """跑一个类，超时按**进程树**杀干净。返回 (total, failed, red_lines, hung)。"""
    out_path = LOG.parent / ".mut_model_presentation.out"
    with out_path.open("w", encoding="utf-8", errors="replace") as sink:
        process = subprocess.Popen(
            [str(EXE), "-class", klass], cwd=str(REPO),
            stdout=sink, stderr=subprocess.STDOUT, text=True)
        try:
            process.wait(timeout=timeout)
        except subprocess.TimeoutExpired:
            subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)],
                           capture_output=True, check=False)
            try:
                process.wait(timeout=20)
            except subprocess.TimeoutExpired:
                pass
            return 0, 0, [f"<TIMEOUT {klass}>"], True

    out = out_path.read_text(encoding="utf-8", errors="replace")
    total = failed = 0
    for line in out.splitlines():
        if "Total: " in line and "Failed: " in line:
            parts = line.split(",")
            total = int(parts[0].split("Total:")[1].strip())
            failed = int(parts[2].split("Failed:")[1].strip())
    return total, failed, [line.strip() for line in out.splitlines() if "[FAIL]" in line], False


def run_suite(timeout=180):
    """跑 `SUITE` 里那三个类，逐类都要 `Total > 0`。"""
    total = failed = 0
    reds: list[str] = []
    for klass in SUITE:
        class_total, class_failed, class_reds, hung = run_class(klass, timeout)
        if hung:
            return 0, 0, class_reds, True
        if class_total == 0:
            return 0, 0, [f"<NO-TESTS {klass}>"], False
        total += class_total
        failed += class_failed
        reds.extend(class_reds)
    return total, failed, reds, False


def main():
    originals = {key: path.read_text(encoding="utf-8") for key, path in FILES.items()}
    if "--check" in sys.argv:
        bad = 0
        for number, _, sites, _ in MUTATIONS:
            for key, old, _ in sites:
                hits = originals[key].count(old)
                label = old.strip().splitlines()[0][:48]
                print(f"  {number}（{key}）[{label}]: 命中 {hits} 次")
                bad += 0 if hits == 1 else 1
        return 0 if bad == 0 else 3

    # 起始必须**原始**：前面几片被强杀把变异留在盘上的事真的发生过。
    offenders = [number for number, _, sites, _ in MUTATIONS
                 for key, old, _ in sites if originals[key].count(old) != 1]
    if "--restore" in sys.argv:
        if not PRISTINE_DIR.exists():
            log("没有 pristine 副本，无法还原")
            return 7
        for key, path in FILES.items():
            path.write_text((PRISTINE_DIR / f"{key}.cs").read_text(encoding="utf-8"), encoding="utf-8")
            log(f"已从 pristine 副本还原 {path.relative_to(REPO)}")
        return 0
    if offenders:
        log(f"源码不是原始状态（{offenders}）：先跑 `--restore`，别在这一份上算变异")
        return 6
    PRISTINE_DIR.mkdir(exist_ok=True)
    for key, path in FILES.items():
        (PRISTINE_DIR / f"{key}.cs").write_text(originals[key], encoding="utf-8")

    verdicts = []
    hits_by_number: dict[str, list[str]] = {}
    started = time.strftime("%H:%M:%S")
    log(f"\n===== 第 {started} 轮（{' + '.join(SUITE)}，超时 180 秒/类）=====")
    try:
        for number, what, sites, expected in MUTATIONS:
            if ONLY and number not in ONLY:
                continue
            broken = [(key, old) for key, old, _ in sites if originals[key].count(old) != 1]
            if broken:
                log(f"{number}: 片段命中数不为 1（{[key for key, _ in broken]}）⇒ 作废")
                verdicts.append((number, "BAD-PATTERN", expected))
                continue
            mutated = dict(originals)
            for key, old, new in sites:
                mutated[key] = mutated[key].replace(old, new)
            for key in {key for key, _, _ in sites}:
                FILES[key].write_text(mutated[key], encoding="utf-8")
            if not build():
                verdicts.append((number, "BUILD-FAIL", expected))
                for key in {key for key, _, _ in sites}:
                    FILES[key].write_text(originals[key], encoding="utf-8")
                continue
            total, failed, red, hung = run_suite()
            hit = any(expected in line for line in red)
            if hung:
                verdict = "TIMEOUT"
            elif total == 0:
                verdict = "ABORTED(total=0)"
            elif failed == 0:
                verdict = "GREEN"
            elif hit:
                verdict = f"RED({failed})"
            else:
                verdict = f"WRONG-TARGET({failed}: {red[:3]})"
            log(f"{number}: {what}\n    ⇒ {verdict}")
            if hit_names := [line.split("  ")[0].strip() for line in red]:
                log("       · " + " / ".join(hit_names))
            hits_by_number[number] = hit_names
            verdicts.append((number, verdict, expected))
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
        hits = hits_by_number.get(number) or []
        detail = f"  ← {'; '.join(hits)}" if hits else ""
        log(f"{number}: {verdict}{detail}")
    reds = sum(1 for _, v, _ in verdicts if v.startswith("RED"))
    greens = [number for number, v, _ in verdicts if v == "GREEN"]
    hangs = [number for number, v, _ in verdicts if v == "TIMEOUT"]
    log(f"\n红 {reds} / 绿 {len(greens)} / 挂住 {len(hangs)} / 共 {len(verdicts)}")
    if greens:
        log(f"没牙齿的：{greens}（必须在 §220 的缺口表里写清为什么）")
    if hangs:
        log(f"挂住的：{hangs}（记 TIMEOUT，**不计覆盖**）")
    targets = len({row[3] for row in MUTATIONS if not ONLY or row[0] in ONLY})
    log(f"落点（去重后的判据名）：{targets} 条")
    expected_count = len([row for row in MUTATIONS if not ONLY or row[0] in ONLY])
    return 0 if reds == expected_count else 4


if __name__ == "__main__":
    sys.exit(main())
