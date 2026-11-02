"""§221（呈现面：卡片标题与结论内容）的变异：8 条，每条必须让指定判据变红。

用法：python porting/scripts/mut_run_code_presentation.py [--check] [--restore] [--only M3,M6]

纪律（与前六片同）：变异必须能编译；还原后**强制重建**；起始必须**原始**。
落点是三个文件：`Dsh.Tools/RunCodeDefinition.cs`（卡片与渲染）、`Dsh.Tools/ToolRuntime.cs`
（描述校验）、`Dsh.Tools/PtcRunBridge.cs`（失败文本与派发日志）。

⚠️ 输出进临时文件 ＋ 超时 `taskkill /F /T`；`Total == 0` 一律当**没测到**。
范围是**三个类**各跑一次：`RunCodePresentationTests`（本片九条）＋ `PtcRunBridgeTests`
（M7／M8 同因）＋ `RunCodeWireTests`（M3 同因）。

每条都先问过"两种写法在哪些输入上分岔"：
- M1 `rawInput` 交整张参数表：只有"参数表 ≠ 只有 code"时看得出来（本片那条正好多一个 description）；
- M2 类别从 `execute` 变成 `other`：卡片外形不变、只有一个字段变；
- M3 删掉"什么都没输出"那句占位：只有空输出那一支分岔；
- M4 段间用空串拼：只有"日志 ＋ 返回值"两支都在时与 `\n` 分岔（单段时同形）；
- M5 空白描述放行：只有"只有空白"与"空串"分岔（`"".Trim().Length == 0` 与 `"".Length == 0` 同真）；
- M6 给 `run_code` 挂一个 PresentResult：六条判据的第二半（`Assert.Null(PresentResult)`）一起翻；
- M7 失败文本丢掉捕获输出段：只有"有日志的失败"分岔；
- M8 派发日志只留第一块：只有"多块内容"分岔（单块时同形）。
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
    "definition": REPO / "src" / "Dsh.Tools" / "RunCodeDefinition.cs",
    "runtime": REPO / "src" / "Dsh.Tools" / "ToolRuntime.cs",
    "bridge": REPO / "src" / "Dsh.Tools" / "PtcRunBridge.cs",
}

SUITE = [
    "Dsh.Tools.Tests.RunCodePresentationTests",
    "Dsh.Tools.Tests.PtcRunBridgeTests",
    "Dsh.Tools.Tests.RunCodeWireTests",
]

FORMAT = r"""        return [new TextBlock(parts.Count > 0 ? string.Join("\n", parts) : "(run_code completed with no output)")];"""

MUTATIONS = [
    (
        "M1",
        "卡片把整张参数表当 rawInput（description 于是也进了程序区）",
        [("definition", """                    table["code"]);""", """                    table);""")],
        "PresentsTheModelAuthoredDescriptionAsTheExecuteCardTitle",
    ),
    (
        "M2",
        "卡片类别不是 execute",
        [("definition", """                    ToolCallKind.Execute,""", """                    ToolCallKind.Other,""")],
        "PresentsTheModelAuthoredDescriptionAsTheExecuteCardTitle",
    ),
    (
        "M3",
        "空输出不再有那句占位（'什么都没做'与'渲染坏了'合并）",
        [("definition", FORMAT, r"""        return [new TextBlock(string.Join("\n", parts))];""")],
        "KeepsTheDurableContentWithoutAResultPresenter",
    ),
    (
        "M4",
        "段与段之间不再换行（日志与返回值粘成一行）",
        [("definition", FORMAT, r"""        return [new TextBlock(parts.Count > 0 ? string.Join("", parts) : "(run_code completed with no output)")];""")],
        "KeepsTheDurableContentWithoutAResultPresenter",
    ),
    (
        "M5",
        "只有空白的描述放行（与空串合并成一个判断）",
        [("runtime", """        if (description is null || description.Trim().Length == 0)""",
          """        if (description is null || description.Length == 0)""")],
        "RejectsAWhitespaceOnlyDescription",
    ),
    (
        "M6",
        "给 run_code 挂一个结果 presenter（宿主帧会把原始内容再带一遍）",
        [("definition", """                    table["code"]);
            },""", """                    table["code"]);
            },
            PresentResult = (_, result) => new ToolResultView.GenericCard(null, result.Content),""")],
        "KeepsTheDurableContentWithoutAResultPresenter",
    ),
    (
        "M7",
        "失败文本丢掉'Captured output:'那一段",
        [("bridge", r"""        var logsText = result.Logs.Count > 0
            ? $"\nCaptured output:\n{string.Join("\n", result.Logs)}"
            : string.Empty;""", """        var logsText = string.Empty;""")],
        "KeepsCanonicalFailureContentDurable",
    ),
    (
        "M8",
        "派发日志只留第一块（推理块之类的非文本块丢掉）",
        [("bridge", """            ["content"] = ContentJson(shaped),""", """            ["content"] = ContentJson([.. shaped.Take(1)]),""")],
        "LogsTheCompleteSubResultContentVerbatim",
    ),
    (
        "M9",
        "post-execute 换上的内容被丢掉（回落到派发产物）",
        [("runtime", """                var content = accept.Content ?? ToolOutcomes.ContentOf(result);""",
          """                var content = ToolOutcomes.ContentOf(result);""")],
        "KeepsAPostPolicySpillPreviewInTheDurableContent",
    ),
]

ONLY = [part.strip() for part in
        (sys.argv[sys.argv.index("--only") + 1].split(",") if "--only" in sys.argv else [])]

LOG = Path(__file__).resolve().parent / ".mut_run_code_presentation.log"
PRISTINE_DIR = Path(__file__).resolve().parent / ".mut_run_code_presentation.pristine"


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
    out_path = LOG.parent / ".mut_run_code_presentation.out"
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
        log(f"没牙齿的：{greens}（必须在 §221 的缺口表里写清为什么）")
    if hangs:
        log(f"挂住的：{hangs}（记 TIMEOUT，**不计覆盖**）")
    targets = len({row[3] for row in MUTATIONS if not ONLY or row[0] in ONLY})
    log(f"落点（去重后的判据名）：{targets} 条")
    expected_count = len([row for row in MUTATIONS if not ONLY or row[0] in ONLY])
    return 0 if reds == expected_count else 4


if __name__ == "__main__":
    sys.exit(main())
