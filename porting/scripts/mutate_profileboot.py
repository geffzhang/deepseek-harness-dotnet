"""§148 的变异测试（`src/Dsh.Cli/ProfileBoot.cs`）。模板照 §137 那份，硬要求原样保留：

  1. 先建 pristine 并**校验基线全绿**——否则"红"可能来自上一轮残留；
  2. 还原用**整文件复制**（不是反向替换）＋ `os.utime`——`copy2` 会保留旧 mtime，
     `.cs` 比 `bin/` 旧 → MSBuild 跳过编译 → "还原后仍红"其实跑的是上次变异的二进制；
  3. 片段出现次数 ≠ 1 记 INVALID——不许当成"变异没引起红灯"；
  4. **`run_all()` 先 `rmtree(PRISTINE)` 再 `snapshot()`**（§145 的返工：旧快照会吃掉这一轮的新代码）。

十三条各打一条通道：
  M1      "不认识这个模板"里列出的候选名**排过序**
  M2      出厂名字段大小写比较（`Web` 必须被认成 `web`）
  M3      未知模板真的要拒绝（不是"退回去用默认 bundles"）
  M4      两次改名之间目标被重建 ⇒ 认并发（而不是当成"搬不回去"）
  M5      认了并发之后要**作废旧目标**，否则暂存留下
  M6      替换成功后暂存必须删掉
  M7      旧目标搬不回去时要**留在暂存**（那一份用户还能捞）
  M8      "源不存在"这个窄口子不许放宽
  M9      根配置**每次**重写（不是"缺失才创建"）
  M10     `userLayer: false` 真的不解析用户层
  M11     跳过报告写进**传进来的**去处
  M12     home 级补丁路径**每次调用**重算（不是静态缓存一次）
  M13     `HomePatchPath` 的显式 `home` 压过环境变量

两条这一片自己踩到的坑：

  - **M6 的第一版把 `RemoveDirectory(staging)` 整行删掉**，结果编译通过但那段代码变成
    `try { } catch`——**空 try 块是合法的**，于是它看起来"变异成功"了。为了不让下一个读脚本的人
    以为"删一行就够"，这里改成替换成 `_ = staging;`，让"这段还在、只是不删"这件事在 diff 里看得见。
  - **M13 第一版直接把方法体改成 `Path.Join(HomePath.ResolveDshHome(), ...)`**，参数 `home` 于是
    成了未使用参数。`EnforceCodeStyleInBuild` 下 IDE0060 若被配成警告，那会是 BUILD-FAILED 而不是
    红灯（§147 M6 的同一类返工）。改成 `home is null ? A : B`——**参数仍被使用**，语义却是"忽略它"。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SRC = REPO / "src" / "Dsh.Cli"
TEST = REPO / "test" / "Dsh.Cli.Tests" / "Dsh.Cli.Tests.csproj"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-profile-boot-pristine")
LOCK = PRISTINE.parent / "mut-profile-boot.lock"

BOOT = "ProfileBoot.cs"

MUTATIONS = [
    (
        "M1 候选名不排序（改成倒序）",
        BOOT,
        "                    .OrderBy(static key => key, StringComparer.Ordinal)\n",
        "                    .OrderByDescending(static key => key, StringComparer.Ordinal)\n",
        ["ListsTheSupportedTemplatesInSortedOrder"],
    ),
    (
        "M2 出厂名按序数比较（大小写变体漏过）",
        BOOT,
        "            shippedName => string.Equals(shippedName, name, StringComparison.OrdinalIgnoreCase));\n",
        "            shippedName => string.Equals(shippedName, name, StringComparison.Ordinal));\n",
        ["RejectsACaseVariantOfAShippedProfile"],
    ),
    (
        "M3 未知模板退回去用默认 bundles",
        BOOT,
        "        if (!ProfileLayout.Templates.TryGetValue(fromDefaultProfile, out var bundles))\n"
        "        {\n"
        "            // 上游把**排过序**的候选名逐个 JSON.stringify 再逗号拼起来。\n"
        "            // 排序是契约的一部分：这条消息会原样打到用户终端上。\n"
        "            var expected = string.Join(\n"
        "                \", \",\n"
        "                ProfileLayout.Templates.Keys\n"
        "                    .OrderBy(static key => key, StringComparer.Ordinal)\n"
        "                    .Select(static key => JsJsonText.Quote(key)));\n"
        "            throw new InvalidOperationException(\n"
        "                $\"{BinName}: unknown default profile {JsJsonText.Quote(fromDefaultProfile)}; \"\n"
        "                + $\"expected one of {expected}\");\n"
        "        }\n",
        "        if (!ProfileLayout.Templates.TryGetValue(fromDefaultProfile, out var bundles))\n"
        "        {\n"
        "            bundles = ProfileLayout.DefaultBundles;\n"
        "        }\n",
        ["RejectsAnUnknownTemplate"],
    ),
    (
        "M4 目标被并发重建时当成'搬不回去'",
        BOOT,
        "                if (Directory.Exists(dir))\n",
        "                if (Directory.Exists(dir) && dir.Length < 0)\n",
        ["ReportsATargetRecreated"],
    ),
    (
        "M5 认了并发却不作废旧目标",
        BOOT,
        "                    // 别人的替换已经落地，旧 profile 归它作废。\n"
        "                    RemoveDirectory(previous);\n"
        "                    throw new InvalidOperationException(\n",
        "                    // 别人的替换已经落地，旧 profile 归它作废。\n"
        "                    throw new InvalidOperationException(\n",
        ["ReportsATargetRecreated"],
    ),
    (
        "M6 替换成功后不删暂存",
        BOOT,
        "        try\n"
        "        {\n"
        "            RemoveDirectory(staging);\n"
        "        }\n"
        "        catch (Exception error)\n",
        "        try\n"
        "        {\n"
        "            _ = staging;\n"
        "        }\n"
        "        catch (Exception error)\n",
        ["ReplacesAnExistingTarget", "ReportsATargetRecreated", "LeavesOneCompleteTemplateCopy"],
    ),
    (
        "M7 旧目标搬不回去时也把暂存删掉",
        BOOT,
        "            if (!Directory.Exists(previous)) RemoveDirectory(staging);\n",
        "            RemoveDirectory(staging);\n",
        ["KeepsThePreviousTargetInStaging"],
    ),
    (
        "M8 '源不存在'放宽成'什么都算不存在'",
        BOOT,
        "        error is DirectoryNotFoundException or FileNotFoundException;\n",
        "        error is not null;\n",
        ["RethrowsAFailedMoveOfThePreviousTarget"],
    ),
    (
        "M9 根配置只在缺失时创建",
        BOOT,
        "        File.WriteAllText(Path.Join(profile.Dir, ProfileRootFileName), ProfileRootConfig);\n",
        "        var rootPath = Path.Join(profile.Dir, ProfileRootFileName);\n"
        "        if (!File.Exists(rootPath)) File.WriteAllText(rootPath, ProfileRootConfig);\n",
        ["RewritesTheEmptyRootConfigOnEveryLoad"],
    ),
    (
        "M10 忽略 userLayer（永远解析用户层）",
        BOOT,
        "        var profile = ProfileLoader.LoadProfile(prefix, name, installAnchor, runtimeVersion, home, userLayer);\n",
        "        var profile = ProfileLoader.LoadProfile(prefix, name, installAnchor, runtimeVersion, home, true);\n",
        ["SkipsTheUserLayerWhenAskedTo"],
    ),
    (
        "M11 跳过报告不写进传进来的去处",
        BOOT,
        "        ProfileLoader.ReportSkippedBundles(prefix, profile, reportSink ?? Console.Error);\n",
        "        ProfileLoader.ReportSkippedBundles(prefix, profile, TextWriter.Null);\n",
        ["ReportsSkippedBundlesToTheGivenSink"],
    ),
    (
        "M12 home 级补丁路径缓存一次（不再每次重算）",
        BOOT,
        "    public static string HomePatchPath(string? home = null) =>\n"
        "        Path.Join(home ?? HomePath.ResolveDshHome(), ProfileLayout.PatchFileName);\n",
        "    private static string? cachedHome;\n"
        "\n"
        "    public static string HomePatchPath(string? home = null) =>\n"
        "        Path.Join(home ?? (cachedHome ??= HomePath.ResolveDshHome()), ProfileLayout.PatchFileName);\n",
        ["ResolvesTheHomePatchPathPerCall"],
    ),
    (
        "M13 忽略显式给的 home",
        BOOT,
        "        Path.Join(home ?? HomePath.ResolveDshHome(), ProfileLayout.PatchFileName);\n",
        "        Path.Join(home is null ? HomePath.ResolveDshHome() : HomePath.ResolveDshHome(), "
        "ProfileLayout.PatchFileName);\n",
        ["ResolvesTheHomePatchPathPerCall"],
    ),
]


def run(cmd, timeout=None):
    try:
        done = subprocess.run(
            cmd,
            cwd=str(REPO),
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout,
        )
    except subprocess.TimeoutExpired:
        # ⚠️ xunit v3 的测试工程本身就是 exe（`Dsh.Cli.Tests.exe`）。只杀 testhost 会留下
        # 锁着 `Dsh.Cli.dll` 的进程，下一轮构建报 MSB3027，看起来像环境问题。
        for image in ("Dsh.Cli.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        return 124, f"<timeout after {timeout}s>"
    return done.returncode, (done.stdout or "") + (done.stderr or "")


def snapshot():
    for path in SRC.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.glob("*.cs"):
        target = SRC / path.name
        shutil.copyfile(path, target)
        os.utime(target, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.startswith("失败 ") and "Dsh.Cli.Tests" in stripped:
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
    for image in ("Dsh.Cli.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    # ⚠️ 先删旧快照再拍新的：否则上一轮的 pristine 会"还原"掉这一轮刚写的代码，
    # 症状是"基线全绿、每条变异都打在一个已经不存在的实现上"。
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    code, out = run(["dotnet", "build", str(TEST), "--nologo"])
    if code != 0 or "error" in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run(["dotnet", "test", str(TEST), "--no-build", "--nologo"])
    base = summary(out)
    print(f"BASELINE TEST: {base}", flush=True)
    match = re.search(r"失败:\s*(\d+)", base)
    if code != 0 or match is None or int(match.group(1)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        return 4

    verdicts = []
    for label, filename, old, new, expected in MUTATIONS:
        restore()
        target = SRC / filename
        text = target.read_text(encoding="utf-8")

        if text.count(old) != 1:
            print(f"{label}: INVALID -- fragment occurs {text.count(old)} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(text.replace(old, new, 1), encoding="utf-8")

        code, out = run(["dotnet", "build", str(TEST), "--nologo"])
        if code != 0 or "error" in out:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run(["dotnet", "test", str(TEST), "--no-build", "--nologo"], timeout=300)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        state = "RED" if code != 0 or reds else "GREEN"
        landed = [name for name in expected if any(name in red for red in reds)]
        print(f"{label}: {state} | failed={reds} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = run(["dotnet", "test", str(TEST), "--no-build", "--nologo"])
    print(f"RESTORE TEST: {summary(out)}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
