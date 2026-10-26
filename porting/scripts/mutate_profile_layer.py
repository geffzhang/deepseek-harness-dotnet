"""§141 的变异测试（`Dsh.Boot.AppBoot` 的 profile 文件层 ＋ `JsonConfig` 的换行修复）。

模板照 §135–§140 那六份，四条硬要求原样保留：pristine 且**校验基线全绿**、还原用整文件复制
＋ `utime`、片段次数≠1 记 `INVALID`、`timeout` ＋ 单实例锁。

这一批跨两个源码工程（`src/Dsh.Config`、`src/Dsh.Boot.AppBoot`）与两个测试工程，
所以每个变异自己带"该跑哪个测试工程"——跑全部两个会让 11 条变异变成 22 次往返，
而每条变异只可能在一个工程里红。

十一条，每条打一条通道：

  M1  名字校验丢掉 `node_modules`（Node 保留名不再被拒）
  M2  名字校验丢掉 `..`（穿透名照过）
  M3  `initProfile` 无条件重写清单（用户改过的 bundles 被冲掉）
  M4  `JsonConfig` 的 `NewLine` 拿掉（Windows 上写 `\\r\\n`）
  M5  `BaseName` 不削尾部分隔符（清单名变空）
  M6  bundle 解析的两个锚点顺序反过来（profile 里的同名副本顶掉安装自带的那份）
  M7  往上找 `node_modules` 时不跳过 `node_modules` 段
  M8  "精确等于安装方元组"放宽成"前缀相同"
  M9  `dropRetiredBundles` 没事也写回（清单被无谓重写）
  M10 `dsh.bundle.patch` 的字符串形态不被接受
  M11 层序反了（后一层先应用）

一条刻意的取舍：

  - **不给"默认告警汇静默"写变异**：把默认值从 `null` 换成 `warning => { }` 是**同义改写**，
    两种写法都吞掉告警——红不了不说明判据没牙齿，只说明这个变异根本不改变行为。
    要判"静默"只能拿真 boot 的重复告警去比，那是装载面的事。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
CONFIG = REPO / "src" / "Dsh.Config"
APPBOOT = REPO / "src" / "Dsh.Boot.AppBoot"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-profile-layer-pristine")
LOCK = PRISTINE.parent / "mut-profile-layer.lock"

CONFIG_TESTS = "test/Dsh.Config.Tests/Dsh.Config.Tests.csproj"
APPBOOT_TESTS = "test/Dsh.Boot.AppBoot.Tests/Dsh.Boot.AppBoot.Tests.csproj"

LAYOUT = (APPBOOT, "ProfileLayout.cs")
MANIFEST = (APPBOOT, "ProfileManifest.cs")
NAMES = (APPBOOT, "ProfileNames.cs")
RESOLVER = (APPBOOT, "BundleResolver.cs")
COMPOSE = (APPBOOT, "EntryComposition.cs")
JSON = (CONFIG, "JsonConfig.cs")

MUTATIONS = [
    (
        "M1 名字校验丢掉 node_modules",
        LAYOUT, APPBOOT_TESTS,
        '            || name == ".."\n'
        '            || name == "node_modules")\n',
        '            || name == "..")\n',
        ["RejectsNodeModulesBecauseNodeReservesThatName"],
    ),
    (
        "M2 名字校验丢掉 ..",
        LAYOUT, APPBOOT_TESTS,
        '            || name == "."\n'
        '            || name == ".."\n',
        '            || name == "."\n',
        ["JoinsTheHomeAndRejectsTraversalShapedNames"],
    ),
    (
        "M3 initProfile 无条件重写清单",
        LAYOUT, APPBOOT_TESTS,
        "        if (!File.Exists(manifestPath))\n",
        "        if (manifestPath.Length > 0)\n",
        ["CreatesManifestUserPatchLayerAndPnpmWorkspaceOnceNeverOverwriting"],
    ),
    (
        "M4 JsonConfig 写回用平台换行",
        JSON, APPBOOT_TESTS,
        '        NewLine = "\\n",\n',
        "",
        ["WritesTheManifestByteForByteLikeStringifyWithTwoSpaces"],
    ),
    (
        "M5 BaseName 不削尾部分隔符",
        NAMES, APPBOOT_TESTS,
        "        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);\n",
        "        var trimmed = path;\n",
        ["NamesTheManifestAfterTheLastSegmentEvenWithATrailingSeparator"],
    ),
    (
        "M6 两个锚点顺序反过来",
        RESOLVER, APPBOOT_TESTS,
        "        foreach (var anchor in new[] { installAnchor, Path.Join(profileDir, ProfileLayout.ManifestFileName) })\n",
        "        foreach (var anchor in new[] { Path.Join(profileDir, ProfileLayout.ManifestFileName), installAnchor })\n",
        ["LetsTheInstallationWinWhenBothAnchorsHoldTheSameName"],
    ),
    (
        "M7 不跳过 node_modules 段",
        RESOLVER, APPBOOT_TESTS,
        '            if (!string.Equals(ProfileNames.BaseName(current), "node_modules", StringComparison.Ordinal))\n'
        "            {\n"
        '                yield return Path.Join(current, "node_modules");\n'
        "            }\n",
        '            yield return Path.Join(current, "node_modules");\n',
        ["SkipsTheNodeModulesSegmentItselfWhenWalkingUp"],
    ),
    (
        "M8 精确元组放宽成前缀",
        MANIFEST, APPBOOT_TESTS,
        "        if (left.Count != right.Count) return false;\n",
        "        if (left.Count < right.Count) return false;\n",
        ["NormalizesOnlyTheExactInstallationOwnedHeadlessTuple"],
    ),
    (
        "M9 没事也写回清单",
        MANIFEST, APPBOOT_TESTS,
        "        if (kept.Count == bundles.Count) return manifest;\n",
        "        if (kept.Count > bundles.Count) return manifest;\n",
        ["DoesNotRewriteTheManifestWhenNoRetiredBundleIsListed"],
    ),
    (
        "M10 字符串形态的 patch 不被接受",
        MANIFEST, APPBOOT_TESTS,
        "        if (patch is string single) return [single];\n",
        "        if (patch is string) return [];\n",
        ["ReadsABundlePatchDeclarationAsOneFileOrAnOrderedList"],
    ),
    (
        "M11 层序反了",
        COMPOSE, APPBOOT_TESTS,
        "            flattened.AddRange(layer);\n",
        "            flattened.InsertRange(0, layer);\n",
        ["AppliesLayersOverAnEmptyRootAndReportsSkippedPatches"],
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
        for image in ("Dsh.Boot.AppBoot.Tests.exe", "Dsh.Config.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        return 124, f"<timeout after {timeout}s>"
    return done.returncode, (done.stdout or "") + (done.stderr or "")


def snapshot():
    for source, bucket in ((CONFIG, "config"), (APPBOOT, "appboot")):
        target = PRISTINE / bucket
        if target.exists():
            for path in target.glob("*.cs"):
                destination = source / path.name
                if destination.exists():
                    shutil.copyfile(path, destination)
                    os.utime(destination, None)
        else:
            target.mkdir(parents=True)
        for path in source.glob("*.cs"):
            shutil.copy2(path, target / path.name)


def restore():
    for source, bucket in ((CONFIG, "config"), (APPBOOT, "appboot")):
        for path in (PRISTINE / bucket).glob("*.cs"):
            destination = source / path.name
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
    for image in ("Dsh.Boot.AppBoot.Tests.exe", "Dsh.Config.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    counted = sum(len(list((PRISTINE / bucket).glob("*.cs"))) for bucket in ("config", "appboot"))
    print(f"pristine snapshot: {counted} files", flush=True)

    for project in (CONFIG_TESTS, APPBOOT_TESTS):
        code, out = run(["dotnet", "build", str(REPO / project), "--nologo"])
        if code != 0 or "error" in out:
            print(f"BASELINE BUILD FAILED ({project}) -- aborting", flush=True)
            print(out[-3000:], flush=True)
            return 3

        code, out = run(["dotnet", "test", str(REPO / project), "--no-build", "--nologo"])
        base = summary(out)
        print(f"BASELINE TEST {Path(project).stem}: {base}", flush=True)
        match = re.search(r"失败:\s*(\d+)", base)
        if code != 0 or match is None or int(match.group(1)) != 0:
            print("BASELINE IS RED -- aborting", flush=True)
            return 4

    verdicts = []
    for label, (directory, filename), project, old, new, expected in MUTATIONS:
        restore()
        target = directory / filename
        text = target.read_text(encoding="utf-8")

        if text.count(old) != 1:
            print(f"{label}: INVALID -- fragment occurs {text.count(old)} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(text.replace(old, new, 1), encoding="utf-8")

        code, out = run(["dotnet", "build", str(REPO / project), "--nologo"])
        if code != 0 or "error" in out:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run(["dotnet", "test", str(REPO / project), "--no-build", "--nologo"], timeout=240)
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
    for project in (CONFIG_TESTS, APPBOOT_TESTS):
        code, _ = run(["dotnet", "build", str(REPO / project), "--nologo"])
        print(f"RESTORE BUILD {Path(project).stem}: {'ok' if code == 0 else 'FAILED'}", flush=True)
        code, out = run(["dotnet", "test", str(REPO / project), "--no-build", "--nologo"])
        print(f"RESTORE TEST {Path(project).stem}: {summary(out)}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
