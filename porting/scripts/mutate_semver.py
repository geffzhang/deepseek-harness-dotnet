"""§142 的变异测试：`Dsh.Semver`（`valid` / `parse` / `satisfies`）。

模板照 §135–§141 那几份，四条硬要求原样保留：pristine 且**校验基线全绿**、还原用整文件复制
＋ `utime`、片段次数≠1 记 `INVALID`、`timeout` ＋ 单实例锁。

这一批只动一个工程（`src/Dsh.Semver`）与一个测试工程，所以不带「每条跑哪个工程」那一列。

十五条，每条打一条通道（对应用例表里确实存在的那一行）：

  M1  `^` 的三段下界复用 `-0`（`0.2.0-0` 会满足 `^0.2.0`）
  M2  `~` 的部分版本上下界丢 `-0`（`1.2.0-alpha` 不再满足 `~1.2`）
  M3  `>*` / `<*` 退化成 ANY（「什么都不允许」变成「什么都允许」）
  M4  `<=` 的次版本进位写成 +2（`<=1.2` 的上界偏了一档）
  M5  连字符区间下界丢 `-0`（`1.2.3-alpha` 不再落在 `1.2.3 - 1.2.3`）
  M6  不含预发布模式的 tuple 规则整条去掉
  M7  `MAX_SAFE_INTEGER` 检查去掉（`9007199254740992.0.0` 变合法）
  M8  长度上限去掉（257 个字符的版本变合法）
  M9  解析前不 trim（`" 1.2.3 "` 不再被认出）
  M10 比较子 `<` 放宽成 `<=`
  M11 预发布里「数字 < 字母数字」的大小关系翻转
  M12 正式版与预发布的大小关系改成相等
  M13 X 次序检查失效（`1.x.3` 被当成 `1.x`）
  M14 空备选从 ANY 改成 `<0.0.0-0`（空范围不再等于 `*`）
  M15 `Satisfies` 不再吞掉非法范围（`broken` 应当返回 false，不是抛）

一条刻意的取舍：

  - **不给「连字符上界 `<=` 与 `<+1 -0`」写变异**：两者在现有版本集合上结论完全相同
    （`<=2.3.4` 与 `<2.3.5-0` 对 `2.3.4` / `2.3.5-alpha` 都给同一边）。改掉它跑不出红，
    只说明那个变异不改变可观测行为——留着不写，好过写一条假的。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SEMVER = REPO / "src" / "Dsh.Semver"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-semver-pristine")
LOCK = PRISTINE.parent / "mut-semver.lock"

TESTS = "test/Dsh.Semver.Tests/Dsh.Semver.Tests.csproj"

CORE = (SEMVER, "SemVer.cs")
RANGE = (SEMVER, "SemVerRange.cs")

MUTATIONS = [
    (
        "M1 caret 三段下界复用 -0",
        RANGE,
        '            ? $">={major}.{minor}.{patch}"\n',
        '            ? $">={major}.{minor}.{patch}{zero}"\n',
        ["SatisfiesExactlyLikeUpstream"],
    ),
    (
        "M2 tilde 部分版本下界丢 -0",
        RANGE,
        '            ? $">={major}.{minor}.0{zero}"\n',
        '            ? $">={major}.{minor}.0"\n',
        ["SatisfiesExactlyLikeUpstream"],
    ),
    (
        "M3 星号比较子退化成 ANY",
        RANGE,
        '            return op is ">" or "<" ? ["<0.0.0-0"] : [string.Empty];\n',
        "            return [string.Empty];\n",
        ["SatisfiesExactlyLikeUpstream"],
    ),
    (
        "M4 <= 的次版本进位偏一档",
        RANGE,
        '                case "<=":\n'
        "                    op = \"<\";\n"
        "                    if (minorIsX)\n"
        "                    {\n"
        "                        major += 1;\n"
        "                    }\n"
        "                    else\n"
        "                    {\n"
        "                        minor += 1;\n"
        "                    }\n",
        '                case "<=":\n'
        "                    op = \"<\";\n"
        "                    if (minorIsX)\n"
        "                    {\n"
        "                        major += 1;\n"
        "                    }\n"
        "                    else\n"
        "                    {\n"
        "                        minor += 2;\n"
        "                    }\n",
        ["SatisfiesExactlyLikeUpstream"],
    ),
    (
        "M5 连字符下界丢 -0",
        RANGE,
        '                        : $">={from.Major}.{from.Minor}.{from.Patch}{zero}";\n',
        '                        : $">={from.Major}.{from.Minor}.{from.Patch}";\n',
        ["SatisfiesExactlyLikeUpstream"],
    ),
    (
        "M6 去掉不含预发布模式的 tuple 规则",
        RANGE,
        "        if (_includePrereleases || !version.IsPrerelease)\n",
        "        if (_alternatives.Length >= 0 || !version.IsPrerelease)\n",
        ["SatisfiesExactlyLikeUpstream"],
    ),
    (
        "M7 去掉 MAX_SAFE_INTEGER 检查",
        CORE,
        "            || major > MaxSafeInteger\n"
        "            || minor > MaxSafeInteger\n"
        "            || patch > MaxSafeInteger)\n",
        # 换成恒假但**不是编译期常量**的比较：既保留三个变量的使用（否则 CS0219 会变成 BUILD-FAILED），
        # 又让上限检查事实上不存在。`long` 不可能大于 `long.MaxValue`。
        "            || major > long.MaxValue\n"
        "            || minor > long.MaxValue\n"
        "            || patch > long.MaxValue)\n",
        ["ParsesExactlyLikeUpstream"],
    ),
    (
        "M8 去掉长度上限",
        CORE,
        "        if (text is null || text.Length > MaxLength)\n",
        "        if (text is null)\n",
        ["RejectsAVersionLongerThanTheUpstreamLimit"],
    ),
    (
        "M9 解析前不 trim",
        CORE,
        "        var match = VersionPattern().Match(text.Trim());\n",
        "        var match = VersionPattern().Match(text);\n",
        ["ParsesExactlyLikeUpstream"],
    ),
    (
        "M10 比较子 < 放宽成 <=",
        RANGE,
        '                "<" => order < 0,\n',
        '                "<" => order <= 0,\n',
        ["SatisfiesExactlyLikeUpstream"],
    ),
    (
        "M11 预发布里数字与字母数字的大小关系翻转",
        CORE,
        "        if (leftNumeric)\n"
        "        {\n"
        "            return -1;\n"
        "        }\n",
        "        if (leftNumeric)\n"
        "        {\n"
        "            return 1;\n"
        "        }\n",
        ["OrdersExactlyLikeUpstream"],
    ),
    (
        "M12 正式版与预发布的大小关系改成相等",
        CORE,
        "            return other._prerelease.Length == 0 ? 0 : 1;\n",
        "            return 0;\n",
        ["OrdersExactlyLikeUpstream"],
    ),
    (
        "M13 X 次序检查失效",
        RANGE,
        "        if ((partial.Major is null && partial.Minor is not null)\n"
        "            || (partial.Minor is null && partial.Patch is not null))\n",
        "        if ((partial.Major is null && partial.Minor is not null && partial.Raw.Length == 0)\n"
        "            || (partial.Minor is null && partial.Patch is not null && partial.Raw.Length == 0))\n",
        ["SatisfiesExactlyLikeUpstream"],
    ),
    (
        "M14 空备选不再是 ANY",
        RANGE,
        "        return comparators.Count == 0 ? [Comparator.Any] : [.. comparators];\n",
        '        return comparators.Count == 0 ? [ParseComparator("<0.0.0-0")] : [.. comparators];\n',
        ["SatisfiesExactlyLikeUpstream"],
    ),
    (
        "M15 Satisfies 不再吞非法范围",
        CORE,
        "        catch (FormatException)\n"
        "        {\n"
        "            return false;\n"
        "        }\n",
        "        catch (FormatException) when (range.Length >= 0)\n"
        "        {\n"
        "            throw;\n"
        "        }\n",
        ["SatisfiesExactlyLikeUpstream"],
    ),
]


def run(args, timeout=None):
    done = subprocess.run(
        args,
        cwd=str(REPO),
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=timeout,
    )
    return done.returncode, (done.stdout or "") + (done.stderr or "")


def snapshot():
    if not PRISTINE.exists():
        PRISTINE.mkdir(parents=True)
    for path in SEMVER.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.glob("*.cs"):
        destination = SEMVER / path.name
        shutil.copyfile(path, destination)
        os.utime(destination, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.startswith("失败 ") and ".Tests" in stripped:
            names.append(stripped.split()[1].split("(")[0])
    return sorted(set(names))


def summary(output):
    for line in output.splitlines():
        if line.startswith("已通过!") or line.startswith("失败!"):
            return line.strip()
    return "<no summary line>"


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
    for image in ("Dsh.Semver.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    code, out = run(["dotnet", "build", str(REPO / TESTS), "-v", "q", "--nologo"])
    if code != 0:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run(["dotnet", "test", str(REPO / TESTS), "--no-build", "--nologo"])
    base = summary(out)
    print(f"BASELINE TEST: {base}", flush=True)
    match = re.search(r"失败:\s*(\d+)", base)
    if code != 0 or match is None or int(match.group(1)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        return 4

    verdicts = []
    for label, (directory, filename), old, new, expected in MUTATIONS:
        restore()
        target = directory / filename
        text = target.read_text(encoding="utf-8")

        if text.count(old) != 1:
            print(f"{label}: INVALID -- fragment occurs {text.count(old)} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(text.replace(old, new, 1), encoding="utf-8")

        code, out = run(["dotnet", "build", str(REPO / TESTS), "-v", "q", "--nologo"])
        if code != 0:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run(["dotnet", "test", str(REPO / TESTS), "--no-build", "--nologo"], timeout=240)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        state = "RED" if code != 0 or reds else "GREEN"
        landed = [name for name in expected if any(name in red for red in reds)]
        print(f"{label}: {state} | failed={reds[:4]} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    code, _ = run(["dotnet", "build", str(REPO / TESTS), "-v", "q", "--nologo"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = run(["dotnet", "test", str(REPO / TESTS), "--no-build", "--nologo"])
    print(f"RESTORE TEST: {summary(out)}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
