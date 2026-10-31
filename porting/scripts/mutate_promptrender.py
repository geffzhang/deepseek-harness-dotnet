"""§176 的变异测试（B3.4a：`system-prompt` 的渲染层与常量表）。

模板照 §174 那份（`mutate_runtimecontext.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

只有一个源目录（`src/Dsh.SystemPrompt`）与一条通道（`Dsh.SystemPrompt.Tests`）：
这一片的两个文件（`PromptRender.cs` / `PromptOrders.cs`）都在这一个工程里，
判据也全在这一个测试工程里。

每条打一条通道：

  M1  变量名正则的 `\\z` 改回 `$`（.NET 的 `$` 还匹配末尾换行）
  M2  渲染分区时不再丢掉空正文
  M3  分区之间用一个换行连接
  M4  快照开场白改一个词
  M5  `JoinContextSections` 不再判「没有正文」
  M6  替换成功之后指针只前进两位（不是整组长度）
  M7  「后面没有 `}}`」那一支指针前进一位
  M8  「后面还有 `}}`」的检查恒真
  M9  空变量表的提示词从 `(none)` 变成空串
  M10 「注册过但没有值」不再抛（静默省掉那个引用）
  M11 丢掉引用之前那段原文
  M12 归因名字只印 `section`
  M13 分区的 `interpolate: false` 失效
  M14 上下文的 `interpolate: false` 失效
  M15 人格后缀挪到 9900（与 STRUCTURED_OUTPUT 撞号）
  M16 沙箱策略挪到 115（与审批策略撞号）
  M17 TOOL_PWSH 挪到 1005（与 TOOL_BASH 只差 5）
  M18 未知位置名给 0 而不是抛
  M19 错误文案里的人读语法改名
  M20 丢掉最后一段尾巴
  M21 `SafeSlice` 不再截断（越界就抛）
  M22 变量名不再剥掉两个右括号

⚠️ M13 / M14 是**两处**判断，不能合成一条：`RenderPrompt` 与
`RenderContextSections` 各有一处 `Interpolate == false`，判了其中一处不等于判了另一处
（§174 那条"一个源文件也不只有一个 spec"的同族：一个文件里同一个写法出现两次时，
变异只打中一处会让另一处看起来"已经被判过"）。

实测：22 红 / 0 绿 / 0 编译失败。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {"prompt": REPO / "src" / "Dsh.SystemPrompt"}
TEST = REPO / "test" / "Dsh.SystemPrompt.Tests" / "Dsh.SystemPrompt.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.SystemPrompt.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.SystemPrompt.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-promptrender-pristine"
LOCK = PRISTINE.parent / "mut-promptrender.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-promptrender-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

RENDER = "PromptRender.cs"
ORDERS = "PromptOrders.cs"

# 两处 `if (text.Length > 0)` 一模一样，靠下一行区分。
SECTION_EMPTY_FILTER = (
    "            if (text.Length > 0)\n"
    "            {\n"
    "                rendered.Add(text);\n"
    "            }\n"
)
CONTEXT_EMPTY_FILTER = (
    "            if (text.Length > 0)\n"
    "            {\n"
    "                rendered.Add(new ContextSnapshotSection(context.Name, text));\n"
    "            }\n"
)
# 两处 `Interpolate == false` 靠 `section.` / `context.` 前缀区分。
SECTION_LITERAL = "            var text = section.Interpolate == false"
CONTEXT_LITERAL = "            var text = context.Interpolate == false"

MUTATIONS = [
    (
        "M1 变量名正则的 \\z 改回 $",
        [(RENDER,
          '[a-z0-9_]*\\z", RegexOptions.CultureInvariant)]',
          '[a-z0-9_]*$", RegexOptions.CultureInvariant)]')],
        ["RejectsANameThatEndsWithANewline"],
    ),
    (
        "M2 渲染分区时不再丢掉空正文",
        # ⚠️ 第一版把整块 `if` 连同 `rendered.Add(text);` 一起删掉，于是这条变异其实在测
        # "一个分区都不加"——红是红了，但**红的不是它名字里的那件事**。
        # 改成只去掉条件、保留 Add：这样每个分区都进来，空正文也进。
        [(RENDER, SECTION_EMPTY_FILTER, "            rendered.Add(text);\n")],
        ["FiltersOutEmptySectionTextFromRenderPrompt",
         "DropsEmptySectionsWithoutLeavingExtraSeparators"],
    ),
    (
        "M3 分区之间用一个换行连接",
        [(RENDER,
          'return string.Join("\\n\\n", rendered);',
          'return string.Join("\\n", rendered);')],
        ["DropsEmptySectionsWithoutLeavingExtraSeparators"],
    ),
    (
        "M4 快照开场白改一个词",
        [(RENDER,
          '"Current runtime context. This snapshot supersedes earlier runtime-context snapshots.";',
          '"Current runtime context. This snapshot replaces earlier runtime-context snapshots.";')],
        ["RendersContextSectionsWithLiteralAndInterpolatedContributions"],
    ),
    (
        "M5 JoinContextSections 不再判「没有正文」",
        [(RENDER, "        if (body.Length == 0)", "        if (body.Length < 0)")],
        ["JoinsNoContextIntoAnEmptyString"],
    ),
    (
        "M6 替换成功之后指针只前进两位",
        [(RENDER,
          "            last = open + group.Value.Length;",
          "            last = open + 2;")],
        ["SubstitutesAdjacentReferences",
         "KeepsScanningTheLiteralAfterASubstitution"],
    ),
    (
        "M7 「后面没有 }}」那一支指针前进一位",
        [(RENDER, "                last = open + 2;", "                last = open + 1;")],
        ["LeavesALoneOpenBraceVerbatimWhenNoClosingBraceFollows"],
    ),
    (
        "M8 「后面还有 }}」的检查恒真",
        [(RENDER,
          'if (text.IndexOf("}}", open + 2, StringComparison.Ordinal) >= 0)',
          'if (text.IndexOf("}}", open + 2, StringComparison.Ordinal) >= -1)')],
        ["LeavesALoneOpenBraceVerbatimWhenNoClosingBraceFollows"],
    ),
    (
        "M9 空变量表的提示词从 (none) 变成空串",
        [(RENDER,
          'registered variables: {(known.Count > 0 ? string.Join(", ", known) : "(none)")}")',
          'registered variables: {(known.Count > 0 ? string.Join(", ", known) : string.Empty)}")')],
        ["NamesNoneWhenNoVariablesAreRegisteredAtAll",
         "AttributesContextInterpolationFailuresToTheContributingContext"],
    ),
    (
        "M10 「注册过但没有值」不再抛",
        [(RENDER,
          "            if (value is null)",
          "            if (variables.Count < 0 && value is null)")],
        ["ThrowsWhenAReferencedVariableHasNoValueForThisAssembly"],
    ),
    (
        "M11 丢掉引用之前那段原文",
        [(RENDER, "            builder.Append(text, last, open - last);\n", "")],
        ["KeepsScanningTheLiteralAfterASubstitution"],
    ),
    (
        "M12 归因名字只印 section",
        [(RENDER,
          'var kindName = kind == PromptKind.Section ? "section" : "context";',
          'var kindName = kind == PromptKind.Context ? "section" : "context";')],
        ["AttributesContextInterpolationFailuresToTheContributingContext"],
    ),
    (
        "M13 分区的 interpolate: false 失效",
        [(RENDER,
          SECTION_LITERAL,
          "            var text = section.Interpolate == false && section.Text.Length < 0")],
        ["KeepsALiteralSectionUninterpolated"],
    ),
    (
        "M14 上下文的 interpolate: false 失效",
        [(RENDER,
          CONTEXT_LITERAL,
          "            var text = context.Interpolate == false && context.Text.Length < 0")],
        ["RendersContextSectionsWithLiteralAndInterpolatedContributions"],
    ),
    (
        "M15 人格后缀挪到 9900（与 STRUCTURED_OUTPUT 撞号）",
        [(ORDERS, '("DEPLOYMENT_PERSONA_SUFFIX", 10200),', '("DEPLOYMENT_PERSONA_SUFFIX", 9900),')],
        ["KeepsSectionPlacementsUniqueIntegralAndTenApart",
         "KeepsThePersonaAroundTheBody"],
    ),
    (
        "M16 沙箱策略挪到 115（与审批策略撞号）",
        [(ORDERS, '("SANDBOX_POLICY", 110),', '("SANDBOX_POLICY", 115),')],
        ["KeepsContextPlacementsUniqueAndIntegral"],
    ),
    (
        "M17 TOOL_PWSH 挪到 1005（与 TOOL_BASH 只差 5）",
        [(ORDERS, '("TOOL_PWSH", 1010),', '("TOOL_PWSH", 1005),')],
        ["KeepsSectionPlacementsUniqueIntegralAndTenApart"],
    ),
    (
        "M18 未知位置名给 0 而不是抛",
        [(ORDERS,
          ': throw new ArgumentOutOfRangeException(nameof(name), name, "unknown prompt section placement");',
          ": 0;")],
        ["RejectsAnUnknownPlacementName"],
    ),
    (
        "M19 错误文案里的人读语法改名",
        [(RENDER,
          'private const string VariableNameSyntax = "/^[a-z][a-z0-9_]*$/";',
          'private const string VariableNameSyntax = "/^[A-Za-z][a-z0-9_]*$/";')],
        ["PinsTheVariableNameSyntaxInTheMalformedMessage"],
    ),
    (
        "M20 丢掉最后一段尾巴",
        [(RENDER, "        builder.Append(text, last, text.Length - last);\n", "")],
        ["NeverReScansSubstitutedValues"],
    ),
    (
        "M21 SafeSlice 不再截断（越界就抛）",
        [(RENDER,
          "        var end = Math.Min(text.Length, start + length);",
          "        var end = start + length;")],
        ["ThrowsOnAMangledReferenceWithAClosingBraceStillFollowing"],
    ),
    (
        "M22 变量名不再剥掉两个右括号",
        [(RENDER,
          "            var variable = group.Value[2..^2];",
          "            var variable = group.Value[2..];")],
        ["NeverReScansSubstitutedValues"],
    ),
]


def run(cmd, timeout=None, cwd=None):
    # ⚠️ 输出**必须**落到文件，不能用 `capture_output=True`（那两条管道是同一件事）。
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
            for image in ("Dsh.SystemPrompt.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            return 124, f"<timeout after {timeout}s>"

    return done.returncode, OUT.read_text(encoding="utf-8", errors="replace")


def target_of(filename):
    tag, sep, name = filename.partition(":")
    return SOURCES[tag] / name if sep else SOURCES["prompt"] / filename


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
    for image in ("Dsh.SystemPrompt.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    total = sum(1 for tag in SOURCES for _ in (PRISTINE / tag).iterdir())
    print(f"pristine snapshot: {total} files over {len(SOURCES)} dirs", flush=True)

    # 先确认基线是绿的：否则后面每一格的红都不可信。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or "error" in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    base = summary(out)
    print(f"BASELINE TEST: {base.group(0) if base else '<no summary line>'}", flush=True)
    if code != 0 or base is None or int(base.group(2)) != 0 or int(base.group(3)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4

    verdicts = []
    for label, patches, expected in ((entry[0], entry[1], entry[2]) for entry in MUTATIONS):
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
        if code != 0 or "error" in out:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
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
