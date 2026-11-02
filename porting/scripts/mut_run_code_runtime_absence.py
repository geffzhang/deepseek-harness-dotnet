"""§223（缺运行时的结构化失败）的变异：4 条，每条必须让指定判据变红。

用法：python porting/scripts/mut_run_code_runtime_absence.py [--check] [--restore] [--only M3]

纪律（与前八片同）：变异必须能编译；还原后**强制重建**；起始必须**原始**。
落点是两个文件：`Dsh.Tools/ToolRuntime.cs`（缺失文案、运行时检查的位置）与
`Dsh.Tools/ToolOutcomes.cs`（`Error: ` 信封、普通异常的可路由身份）。

范围是**两个类**：`RunCodeRuntimeAbsenceTests`（本片两条目标）＋ `RunCodeWireTests`
（同一句文案的另一处判据，变形会同因红）。

⚠️ 输出进临时文件 ＋ 超时 `taskkill /F /T`；`Total == 0` 一律当**没测到**。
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
    "runtime": REPO / "src" / "Dsh.Tools" / "ToolRuntime.cs",
    "outcomes": REPO / "src" / "Dsh.Tools" / "ToolOutcomes.cs",
}

SUITE = [
    "Dsh.Tools.Tests.RunCodeRuntimeAbsenceTests",
    "Dsh.Tools.Tests.RunCodeWireTests",
]

MUTATIONS = [
    (
        "M1",
        "缺运行时的文案只剩一种修法（改回 native 那半没了）",
        [("runtime", '''                + "implementation (e.g. @deepseek-ai/dsh-ptc-runtime-node) or set tools mode to \\"native\\"");''',
          '''                + "implementation (e.g. @deepseek-ai/dsh-ptc-runtime-node)");''')],
        "FailsStructurallyInsteadOfCrashingWhenNoRuntimeIsMounted",
    ),
    (
        "M2",
        "失败内容不带 `Error: ` 信封（模型读到裸句子）",
        [("outcomes", """            [new TextBlock($"Error: {message}")]);""",
          """            [new TextBlock(message)]);""")],
        "FailsStructurallyInsteadOfCrashingWhenNoRuntimeIsMounted",
    ),
    (
        "M3",
        "运行时检查从 execute 里挪走（没有运行时就在这里 NRE，而不是那句配置错误）",
        [("runtime", """        var runtime = RequirePtcRuntime(_defaultMode);""",
          """        var runtime = PeekRuntime()!;""")],
        "FailsStructurallyInsteadOfCrashingWhenNoRuntimeIsMounted",
    ),
    (
        "M4",
        "普通异常也发一个可路由身份（配置错误被说成 harness 错误）",
        [("outcomes", """    public static ToolExecutionResult Failure(Exception error) =>
        Failure(MessageOf(error), InfoOf(error));""",
          """    public static ToolExecutionResult Failure(Exception error) =>
        Failure(MessageOf(error), InfoOf(error) ?? new ToolErrorInfo("Error", "TOOL_FAILED"));""")],
        "FailsStructurallyInsteadOfCrashingWhenNoRuntimeIsMounted",
    ),
]

ONLY = [part.strip() for part in
        (sys.argv[sys.argv.index("--only") + 1].split(",") if "--only" in sys.argv else [])]

LOG = Path(__file__).resolve().parent / ".mut_run_code_runtime_absence.log"
PRISTINE_DIR = Path(__file__).resolve().parent / ".mut_run_code_runtime_absence.pristine"


def log(text=""):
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
    out_path = LOG.parent / ".mut_run_code_runtime_absence.out"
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
        log(f"没牙齿的：{greens}（必须在 §223 的缺口表里写清为什么）")
    if hangs:
        log(f"挂住的：{hangs}（记 TIMEOUT，**不计覆盖**）")
    targets = len({row[3] for row in MUTATIONS if not ONLY or row[0] in ONLY})
    log(f"落点（去重后的判据名）：{targets} 条")
    expected_count = len([row for row in MUTATIONS if not ONLY or row[0] in ONLY])
    return 0 if reds == expected_count else 4


if __name__ == "__main__":
    sys.exit(main())
