"""§167 的变异测试（`JsInspect` ＋ 报告顶层七键）。

模板照 §138 那份，四条硬要求原样保留：

  1. 先建 pristine 并**校验基线全绿**；
  2. 还原用**整文件复制**＋ `os.utime`（`copy2` 保留旧 mtime → 跳过编译 → 假绿）；
  3. 片段出现次数 ≠ 1 记 INVALID；
  4. `timeout` ＋ 单实例锁（kill 子进程 ≠ kill 脚本）。

⚠️ 两处与本片特别相关：

  - 跑的是**测试工程自己的 exe**（xunit v3 的测试工程就是可执行文件），汇总只认它自己那行
    `Total: … Failed: …`。`dotnet test` 的中文措辞在不同版本间变过，exe 的这行没变过。
  - `dotnet build --no-incremental`：这一片的变异大多只改**方法体里一个表达式**，
    增量编译偶尔会认不出（改完 mtime 又被 `os.utime(None)` 抹平）⇒ 读到上一条变异的二进制。

每条打一条通道：

  M1  环编号按"第几个被打开"而不是**成环先后**
  M2  不打 `<ref *N>` 前缀（编号就成了悬空引用）
  M3  判环用"见过没有"而不是**祖先链**（兄弟共享被说成环）
  M4  方括号键走普通引号规则（`'[startup]'`）
  M5  栈不补那一格缩进（.NET 3 空格 vs V8 4 空格）
  M6  `[cause]` 不带方括号
  M7  `[errors]` 整条不打
  M8  时刻不转 UTC（差八小时，而且看起来正常）
  M9  报告里 `platform` 与 `arch` 互换
  M10 `[startup]` 与 `[entries]` 互换
  M11 所有键都不加引号
  M12 `-0` 打成 `0`
  M13 数组截断到 100 个
  M14 字符串截断到 1000 字符
  M15 认不出的形状不带尖括号
  M16 隐藏成员不带方括号
  M17 序列写成 `[a,b]` 而不是 `[ a, b ]`
  M18 时刻格式漏掉毫秒

用法：

    python porting/scripts/mutate_inspect.py         # 全部
    python porting/scripts/mutate_inspect.py M1      # 只重跑第 1 条（某条变异写得不精确时用）
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCE = REPO / "src" / "Dsh.Boot.AppBoot"
TEST = REPO / "test" / "Dsh.Boot.AppBoot.Tests" / "Dsh.Boot.AppBoot.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.Boot.AppBoot.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Boot.AppBoot.Tests.exe"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-inspect-pristine")
LOCK = PRISTINE.parent / "mut-inspect.lock"

# 只跑指定的几条（按 M 编号），给"某条变异不够精确、改完重跑一条"用。
ONLY = {name.upper() for name in sys.argv[1:]}

INSPECT = "JsInspect.cs"
LOGS = "StartupLogs.cs"
AUDIT = "StartupAudit.cs"

MUTATIONS = [
    (
        "M1 编号按打开顺序",
        INSPECT,
        "            for (var index = 0; index < _circular.Count; index++) numbers[_circular[index]] = index + 1;\n",
        "            for (var index = 0; index < _circular.Count; index++) numbers[_circular[index]] = _circular[index] + 1;\n",
        ["NumbersCyclesByTheOrderTheyClose", "KeepsErrorPropertiesHiddenMembersCausesAggregatesCyclesAndLongValues"],
    ),
    (
        "M2 不打 <ref *N> 前缀",
        INSPECT,
        "            return State.Ref(id) + render();\n",
        "            return render();\n",
        ["NumbersCyclesByTheOrderTheyClose", "KeepsErrorPropertiesHiddenMembersCausesAggregatesCyclesAndLongValues"],
    ),
    (
        "M3 判环用见过没有而不是祖先链",
        INSPECT,
        "        public void Leave(object value) => _open.Remove(value);\n",
        "        public void Leave(object value) { }\n",
        ["ExpandsSharedReferencesInsteadOfCallingThemCircular"],
    ),
    (
        "M4 方括号键走普通引号规则",
        INSPECT,
        "    private static string KeyOf(Member member) => member.Verbatim ? member.Key : Key(member.Key);\n",
        "    private static string KeyOf(Member member) => Key(member.Key);\n",
        ["KeepsErrorPropertiesHiddenMembersCausesAggregatesCyclesAndLongValues"],
    ),
    (
        "M5 栈不补那一格缩进",
        INSPECT,
        "            var stackIndent = new string(' ', depth * IndentSize + 1);\n",
        "            var stackIndent = new string(' ', depth * IndentSize);\n",
        ["IndentsStackToTheColumnJavaScriptUses"],
    ),
    (
        "M6 [cause] 不带方括号",
        INSPECT,
        '        if (error.InnerException is not null) members.Add(new Member("[cause]", error.InnerException, Verbatim: true));\n',
        '        if (error.InnerException is not null) members.Add(new Member("cause", error.InnerException, Verbatim: true));\n',
        ["KeepsErrorPropertiesHiddenMembersCausesAggregatesCyclesAndLongValues"],
    ),
    (
        "M7 [errors] 整条不打",
        INSPECT,
        '        if (error is AggregateException aggregate) members.Add(new Member("[errors]", aggregate.InnerExceptions, Verbatim: true));\n',
        "        if (error is AggregateException) { }\n",
        ["KeepsErrorPropertiesHiddenMembersCausesAggregatesCyclesAndLongValues"],
    ),
    (
        "M8 时刻不转 UTC",
        LOGS,
        "        moment.ToUniversalTime().ToString(\"yyyy-MM-dd'T'HH:mm:ss.fff'Z'\", CultureInfo.InvariantCulture);\n",
        "        moment.ToString(\"yyyy-MM-dd'T'HH:mm:ss.fff'Z'\", CultureInfo.InvariantCulture);\n",
        ["WritesTimestampsAsUtcWithMilliseconds"],
    ),
    (
        "M9 platform 与 arch 互换",
        LOGS,
        '            yield return new("platform", Platform);\n            yield return new("arch", Arch);\n',
        '            yield return new("arch", Arch);\n            yield return new("platform", Platform);\n',
        ["WritesReportHeaderInUpstreamOrder"],
    ),
    (
        "M10 [startup] 与 [entries] 互换",
        AUDIT,
        '            if (Startup is not null) yield return new("startup", Startup);\n            yield return new("entries", Entries);\n',
        '            yield return new("entries", Entries);\n            if (Startup is not null) yield return new("startup", Startup);\n',
        ["KeepsErrorPropertiesHiddenMembersCausesAggregatesCyclesAndLongValues"],
    ),
    (
        "M11 所有键都不加引号",
        INSPECT,
        "        if (key.Length == 0) return false;\n",
        "        if (key.Length >= 0) return true;\n",
        ["QuotesKeysAndFormatsNumbersLikeJavaScript"],
    ),
    (
        "M12 -0 打成 0",
        INSPECT,
        "        _ when number == 0 && double.IsNegative(number) => \"-0\",\n",
        "        _ when number == 1 && double.IsNegative(number) => \"-0\",\n",
        ["QuotesKeysAndFormatsNumbersLikeJavaScript"],
    ),
    (
        "M13 数组截断到 100 个",
        INSPECT,
        "        foreach (var item in sequence) items.Add(Render(item, depth + 1, state));\n",
        "        foreach (var item in sequence.Cast<object?>().Take(100)) items.Add(Render(item, depth + 1, state));\n",
        ["KeepsErrorPropertiesHiddenMembersCausesAggregatesCyclesAndLongValues"],
    ),
    (
        "M14 字符串截断到 1000 字符",
        INSPECT,
        "        var quoted = new StringBuilder(text.Length + 2);\n",
        "        text = text.Length > 1000 ? text[..1000] : text;\n"
        "        var quoted = new StringBuilder(text.Length + 2);\n",
        ["KeepsErrorPropertiesHiddenMembersCausesAggregatesCyclesAndLongValues"],
    ),
    (
        "M15 认不出的形状不带尖括号",
        INSPECT,
        '        _ => $"<{value.GetType().FullName ?? value.GetType().Name}>",\n',
        "        _ => value.GetType().FullName ?? value.GetType().Name,\n",
        ["NamesUnrecognizedShapesInsteadOfReadingTheirProperties"],
    ),
    (
        "M16 隐藏成员不带方括号",
        INSPECT,
        '                members.Add(new Member("[" + pair.Key + "]", pair.Value, Verbatim: true));\n',
        "                members.Add(new Member(pair.Key, pair.Value, Verbatim: true));\n",
        ["KeepsErrorPropertiesHiddenMembersCausesAggregatesCyclesAndLongValues"],
    ),
    (
        "M17 序列写成 [a,b]",
        INSPECT,
        '        var inline = "[ " + string.Join(", ", items) + " ]";\n',
        '        var inline = "[" + string.Join(",", items) + "]";\n',
        ["KeepsErrorPropertiesHiddenMembersCausesAggregatesCyclesAndLongValues"],
    ),
    (
        "M18 时刻格式漏掉毫秒",
        LOGS,
        '"yyyy-MM-dd\'T\'HH:mm:ss.fff\'Z\'"',
        '"yyyy-MM-dd\'T\'HH:mm:ss\'Z\'"',
        ["WritesReportHeaderInUpstreamOrder", "WritesTimestampsAsUtcWithMilliseconds"],
    ),
]


def run(cmd, timeout=None, cwd=None):
    try:
        done = subprocess.run(
            cmd,
            cwd=str(cwd or REPO),
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout,
        )
    except subprocess.TimeoutExpired:
        # ⚠️ xunit v3 的测试工程本身就是 exe，只杀 testhost 拦不住它。
        for image in ("Dsh.Boot.AppBoot.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        return 124, f"<timeout after {timeout}s>"
    return done.returncode, (done.stdout or "") + (done.stderr or "")


def snapshot():
    if PRISTINE.exists():
        # ⚠️ 旧 pristine 会吃掉新代码（上一轮改了源码却还原成上一版的快照）。
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    for path in SOURCE.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.glob("*.cs"):
        target = SOURCE / path.name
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
    return None


def main():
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
    for image in ("Dsh.Boot.AppBoot.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or "error" in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER), "-parallel", "none"], cwd=RUNNER.parent)
    base = summary(out)
    print(f"BASELINE TEST: {base.group(0) if base else '<no summary line>'}", flush=True)
    if code != 0 or base is None or int(base.group(2)) != 0 or int(base.group(3)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4

    verdicts = []
    for label, filename, old, new, expected in MUTATIONS:
        if ONLY and label.split()[0] not in ONLY:
            continue
        restore()
        target = SOURCE / filename
        text = target.read_text(encoding="utf-8")

        count = text.count(old)
        if count != 1:
            print(f"{label}: INVALID -- fragment occurs {count} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(text.replace(old, new, 1), encoding="utf-8")

        code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
        if code != 0 or "error" in out:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run([str(RUNNER), "-parallel", "none"], timeout=300, cwd=RUNNER.parent)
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
    code, out = run([str(RUNNER), "-parallel", "none"], cwd=RUNNER.parent)
    tail = summary(out)
    print(f"RESTORE TEST: {tail.group(0) if tail else '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
