"""§222（渲染面：pretty JSON 与深嵌套）的变异：5 条，每条必须让指定判据变红。

用法：python porting/scripts/mut_run_code_render.py [--check] [--restore] [--only M4]

纪律（与前七片同）：变异必须能编译；还原后**强制重建**；起始必须**原始**。
落点都在 `Dsh.Tools/RunCodeDefinition.cs`（渲染器）。本片改了 `Dsh.Ai`（换向与快照改成迭代），
但那一处**没有可写的一行变异**——递归版的失败形态是**栈溢出、宿主消失**，不是变红，
如实记进 §222 的缺口表，不当覆盖。

⚠️ 输出进临时文件 ＋ 超时 `taskkill /F /T`；`Total == 0` 一律当**没测到**。
范围是**两个类**：`RunCodeRenderTests`（本片两条目标）＋ `RunCodePresentationTests`
（同一族渲染的旧判据，变形会同因红）。
"""

import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
TEST_DIR = REPO / "test" / "Dsh.Tools.Tests"
PROJECT = TEST_DIR / "Dsh.Tools.Tests.csproj"
EXE = TEST_DIR / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe"

FILES = {"definition": REPO / "src" / "Dsh.Tools" / "RunCodeDefinition.cs"}

SUITE = [
    "Dsh.Tools.Tests.RunCodeRenderTests",
    "Dsh.Tools.Tests.RunCodePresentationTests",
]

MUTATIONS = [
    (
        "M1",
        "字符串根也被 JSON 加引号（模型读到 \"done\" 而不是 done）",
        [("definition", """            ? text
            : RenderJsonValue(value);""", """            ? JsText.Quote(text)
            : RenderJsonValue(value);""")],
        "RendersEveryNonStringJsonRootAsPrettyJsonWhilePreservingStringsRaw",
    ),
    (
        "M2",
        "空数组渲染成两行（先换行再判空）",
        [("definition", """                if (array.Count == 0)
                {
                    chunks.Add("]");
                    continue;
                }""", """                if (array.Count == 0)
                {
                    chunks.Add("\\n]");
                    continue;
                }""")],
        "RendersEveryNonStringJsonRootAsPrettyJsonWhilePreservingStringsRaw",
    ),
    (
        "M3",
        "缩进是四个空格（不是 ECMAScript 的两格）",
        [("definition", """    private const string JsonIndent = "  ";""",
          """    private const string JsonIndent = "    ";""")],
        "RendersEveryNonStringJsonRootAsPrettyJsonWhilePreservingStringsRaw",
    ),
    (
        "M4",
        "不再压平深子树（缩进随深度线性增长 ⇒ 总文本二次方）",
        [("definition", """    private const int MaxJsonIndentChars = 10;""",
          """    private const int MaxJsonIndentChars = 10_000;""")],
        "RendersDeeplyNestedJsonWithoutRecursionOrQuadraticIndentation",
    ),
    (
        "M5",
        "容器里的字符串不加引号（键还带引号，值裸写）",
        [("definition", """                        case JsonValueKind.String:
                            chunks.Add(JsText.Quote(scalar.GetValue<string>()));
                            continue;""", """                        case JsonValueKind.String:
                            chunks.Add(scalar.GetValue<string>());
                            continue;""")],
        "RendersEveryNonStringJsonRootAsPrettyJsonWhilePreservingStringsRaw",
    ),
]

ONLY = [part.strip() for part in
        (sys.argv[sys.argv.index("--only") + 1].split(",") if "--only" in sys.argv else [])]

LOG = Path(__file__).resolve().parent / ".mut_run_code_render.log"
PRISTINE_DIR = Path(__file__).resolve().parent / ".mut_run_code_render.pristine"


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
    out_path = LOG.parent / ".mut_run_code_render.out"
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
        log(f"没牙齿的：{greens}（必须在 §222 的缺口表里写清为什么）")
    if hangs:
        log(f"挂住的：{hangs}（记 TIMEOUT，**不计覆盖**）")
    targets = len({row[3] for row in MUTATIONS if not ONLY or row[0] in ONLY})
    log(f"落点（去重后的判据名）：{targets} 条")
    expected_count = len([row for row in MUTATIONS if not ONLY or row[0] in ONLY])
    return 0 if reds == expected_count else 4


if __name__ == "__main__":
    sys.exit(main())
