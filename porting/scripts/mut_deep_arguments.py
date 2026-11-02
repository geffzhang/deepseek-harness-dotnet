"""§224（深度不是判据）的变异：5 条，每条必须让指定判据变红。

用法：python porting/scripts/mut_deep_arguments.py [--check] [--restore] [--only M3]

纪律（与前九片同）：变异必须能编译；还原后**强制重建**；起始必须**原始**。
落点是两个文件：`Dsh.Session/JsonSerializable.cs`（append 期快照）与
`Dsh.Session.Json/ClrJson.cs`（落盘转换）。两者都是"递归＋64 层上限"改成显式栈，
但**形状不同**：前者往可变容器里填（父先造），后者给不可变容器装配（孩子先到齐）。

范围是**三个工程**：`Dsh.Tools.Tests`（上游 1786 一比一）、`Dsh.Session.Tests`
（append 期的深树/键序/共享子树）、`Dsh.Session.Json.Tests`（落盘侧的同一族）。
一次变异可能同时打红两个工程，这是同一个因的两处落点，不是两条判据。

⚠️ 输出进临时文件 ＋ 超时 `taskkill /F /T`；`Total == 0` 一律当**没测到**。
⚠️ 本片的深树判据套了 `RunCodeHarness.Within`（10 秒有界）：没有它，M1 的形态是
   **程序永久等待**（append 抛在驱动道里，那条 `Outcome` 永远不落定）⇒ 记 TIMEOUT、不计覆盖。
"""

import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

PROJECTS = {
    "tools": REPO / "test" / "Dsh.Tools.Tests" / "Dsh.Tools.Tests.csproj",
    "session": REPO / "test" / "Dsh.Session.Tests" / "Dsh.Session.Tests.csproj",
    "json": REPO / "test" / "Dsh.Session.Json.Tests" / "Dsh.Session.Json.Tests.csproj",
}

EXES = {
    "tools": REPO / "test" / "Dsh.Tools.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe",
    "session": REPO / "test" / "Dsh.Session.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Session.Tests.exe",
    "json": REPO / "test" / "Dsh.Session.Json.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Session.Json.Tests.exe",
}

FILES = {
    "snapshot": REPO / "src" / "Dsh.Session" / "JsonSerializable.cs",
    "clrjson": REPO / "src" / "Dsh.Session.Json" / "ClrJson.cs",
}

SUITE = [
    ("session", "Dsh.Session.Tests.SessionEventSnapshotTests"),
    ("json", "Dsh.Session.Json.Tests.ClrJsonTests"),
    ("tools", "Dsh.Tools.Tests.RunCodeDeepArgumentsTests"),
]

MUTATIONS = [
    (
        "M1",
        "快照层把深度上限装回来（5,000 层的合法树又变成“不是 JSON 可序列化的值”）",
        [("snapshot", """            var current = step.Value;
            switch (current)""",
          """            var current = step.Value;
            if (pending.Count > 64)
            {
                return false;
            }

            switch (current)""")],
        "ATreeDeeperThanTheOldDepthLimitIsAppendedAndDetached",
    ),
    (
        "M2",
        "快照层不再维护祖先集合（同一棵子树出现两次被判成环）",
        [("snapshot", """            pending.Push(new Step(current, null, null, -1, Leave: true));

""",
          "")],
        "TheSameSubtreeAppearingTwiceIsNotACycle",
    ),
    (
        "M3",
        "快照层的字典孩子改成正序入栈（键序反过来，列表顺序看不出来）",
        [("snapshot", """                for (var index = entries.Count - 1; index >= 0; index--)
                {
                    pending.Push(new Step(entries[index].Value, copied, entries[index].Key, -1, Leave: false));
                }""",
          """                for (var index = 0; index < entries.Count; index++)
                {
                    pending.Push(new Step(entries[index].Value, copied, entries[index].Key, -1, Leave: false));
                }""")],
        "TheLoggedTreeKeepsTheCallersKeyOrder",
    ),
    (
        "M4",
        "落盘转换把深度上限装回来（日志写得进内存、写不出盘）",
        [("clrjson", """            visiting = false;

            if (TryScalar(pending, out var scalar))""",
          """            visiting = false;

            if (frames.Count > 64)
            {
                throw NotLossless("nesting exceeds the depth limit");
            }

            if (TryScalar(pending, out var scalar))""")],
        "DeeplyNestedTreesAreConvertedWithoutADepthLimit",
    ),
    (
        "M5",
        "落盘转换装配完不退出祖先集合（共享子树被判成环）",
        [("clrjson", """            if (_owner is not null)
            {
                _ = ancestors.Remove(_owner);
            }""",
          """            if (_owner is not null)
            {
                _ = _owner;
            }""")],
        "SharedSubtreesAreConvertedRatherThanTreatedAsCycles",
    ),
]

ONLY = [part.strip() for part in
        (sys.argv[sys.argv.index("--only") + 1].split(",") if "--only" in sys.argv else [])]

LOG = Path(__file__).resolve().parent / ".mut_deep_arguments.log"
PRISTINE_DIR = Path(__file__).resolve().parent / ".mut_deep_arguments.pristine"


def log(text=""):
    print(text, flush=True)
    with LOG.open("a", encoding="utf-8") as handle:
        handle.write(text + "\n")


def shell(command, timeout=600):
    return subprocess.run(command, cwd=str(REPO), shell=True, capture_output=True,
                          text=True, encoding="utf-8", errors="replace", timeout=timeout)


def build_all():
    for name, project in PROJECTS.items():
        result = shell(f'dotnet build "{project}" --nologo')
        if result.returncode != 0:
            tail = "\n".join(result.stdout.strip().splitlines()[-8:])
            log(f"    ‼️ 构建失败（{name}）：\n{tail}")
            return False
    return True


def run_class(project, klass, timeout=180):
    out_path = LOG.parent / ".mut_deep_arguments.out"
    with out_path.open("w", encoding="utf-8", errors="replace") as sink:
        process = subprocess.Popen(
            [str(EXES[project]), "-class", klass], cwd=str(REPO),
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
    for project, klass in SUITE:
        class_total, class_failed, class_reds, hung = run_class(project, klass, timeout)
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
    log(f"\n===== 第 {started} 轮（三个工程，超时 180 秒/类）=====")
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
            if not build_all():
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
        if not build_all():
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
        log(f"没牙齿的：{greens}（必须在 §224 的缺口表里写清为什么）")
    if hangs:
        log(f"挂住的：{hangs}（记 TIMEOUT，**不计覆盖**）")
    targets = len({row[3] for row in MUTATIONS if not ONLY or row[0] in ONLY})
    log(f"落点（去重后的判据名）：{targets} 条")
    expected_count = len([row for row in MUTATIONS if not ONLY or row[0] in ONLY])
    return 0 if reds == expected_count else 4


if __name__ == "__main__":
    sys.exit(main())
