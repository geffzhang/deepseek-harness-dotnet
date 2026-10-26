"""§146 的变异测试：`loadProfileDirectory` / `loadProfile`（profile 的组装层）与两条顺手修的缺陷。

模板照 §135–§145 那几份，四条硬要求原样保留：pristine 且**校验基线全绿**、还原用整文件复制
＋ `utime`、片段次数≠1 记 `INVALID`、`timeout` ＋ 单实例锁。

这一批只动一个工程的两个文件（`ProfileLoader.cs` 与 `ProfileManifest.cs`），
全部跑 `Dsh.Boot.AppBoot.Tests`。每条打一条通道（括号里是应当变红的那条用例）：

  M1  退役 bundle 用**旧**清单（`DropRetiredBundles` 的返回被丢掉）   RemovesARetiredBundleFromAnApplicationOwnedProfile…
  M2  跳过分支只收 `InvalidOperationException`（漏 `FormatException`）  SkipsABundleWithAFailure…(invalid patch / invalid manifest)
  M3  `userLayer` 闸门失效（永远读用户层）                            StillRejectsInvalidProfileManifestsAndUserPatches
  M4  投影目录闸门失效（目录不在也往下走）                            LeavesAProfileWithoutTheProjectionDirectoryUntouched
  M5  豁免过的 bundle 也被跳过                                        SkipsABundleWhoseOwnDshPeers…
  M6  兼容性判定结果被丢掉（从不跳过）                                SkipsABundleWhoseOwnDshPeers…
  M7  `NormalizeShippedProfile` 拿空名字（永不归一化）                 NormalizesOnlyTheExactInstallationOwnedHeadlessBundleTuple
  M8  `Describe` 去掉 `Error: ` 前缀                                  AppliesABundlePatchListInOrder…
  M9  `ReportSkippedBundles` 少一层引号                                SkipsABundleWithAFailure…（五种全红）
  M10 一层的清单读成 **profile 的** 清单（每层都"不是 bundle"）        AppliesABundlePatchListInOrder… / AutoInitializes…
  M11 `BundlePatchPaths` 退回归零（不再归一化 `./`）                   AppliesABundlePatchListInOrder… / ReadsABundlePatchDeclaration…
  M12 `DropRetiredBundles` 不写回（只改内存里的清单）                  RemovesARetiredBundleFromAnApplicationOwnedProfile…

四条刻意的取舍（都是"改了不会红"，写下来比写一条假变异更有用）：

  - **不给"零 bundle 时短路读豁免"写变异**：去掉短路只是多读一次可能不存在的文件，
    读侧对缺席返回空表，没有一条用例会因此变红。
  - **不给 `LoadProfile` 里的 `userLayer` 透传写变异**：本地没有一条用例从
    `LoadProfile` 这一侧传 `userLayer: false`（那条用例直接调 `LoadProfileDirectory`），
    删掉透传仍然全绿——要判它得先补一条用例，那属于下一片。
  - **不给 `SymlinksUnder` 的 scope 那一层、`PointsInto` 的"父目录还在不在"写变异**：
    `RemovesOnlyLinksThatPointIntoTheLinkProjectionTree` 在本机是 `Assert.Skip`
    （`Directory.CreateSymbolicLink` 静默空转），改这两处一条都不会红（`C189`）。
  - **不给 `RemoveLinkProjections` 在 `LoadProfile` 里的调用点写变异**：同上，本机造不出
    需要摘的链接。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
APPBOOT = REPO / "src" / "Dsh.Boot.AppBoot"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-profile-loader-pristine")
LOCK = PRISTINE.parent / "mut-profile-loader.lock"

LOADER = (APPBOOT, "ProfileLoader.cs")
MANIFEST = (APPBOOT, "ProfileManifest.cs")

TESTS = "test/Dsh.Boot.AppBoot.Tests/Dsh.Boot.AppBoot.Tests.csproj"

MUTATIONS = [
    (
        "M1 退役 bundle 用旧清单",
        LOADER,
        "        var manifest = ProfileManifest.DropRetiredBundles(dir, ProfileManifest.Read(binName, dir));\n",
        "        var manifest = ProfileManifest.Read(binName, dir);\n"
        "        _ = ProfileManifest.DropRetiredBundles(dir, manifest);\n",
        ["RemovesARetiredBundleFromAnApplicationOwnedProfileAndKeepsTheRestOfTheManifest"],
    ),
    (
        "M2 跳过分支只收 InvalidOperationException",
        LOADER,
        "            catch (Exception error)\n",
        "            catch (InvalidOperationException error)\n",
        ["SkipsABundleWithAFailureRetainsSelectionsAndRetriesItOnReread"],
    ),
    (
        "M3 userLayer 闸门失效",
        LOADER,
        "        var patches = userLayer && File.Exists(patchPath)\n",
        "        _ = userLayer;\n        var patches = File.Exists(patchPath)\n",
        ["StillRejectsInvalidProfileManifestsAndUserPatches"],
    ),
    (
        # 两道闸门**互相兜底**：早退（第 4 行）与末尾那次 `if (Directory.Exists(owned))`
        # 各自单独去掉都不会红——另一道还在。必须一起拆，才等于"没有闸门"。
        # 这也解释了 M4 第一版为什么是 GREEN：它只拆了不被承重的那一道。
        "M4 投影目录的两道闸门一起拆掉",
        LOADER,
        [
            (
                "        if (!Directory.Exists(owned)) return;\n",
                "        if (!Directory.Exists(owned) && owned.Length < 0) return;\n",
            ),
            (
                "        if (Directory.Exists(owned)) Directory.Delete(owned, recursive: true);\n",
                "        Directory.Delete(owned, recursive: true);\n",
            ),
        ],
        None,
        ["LeavesAProfileWithoutTheProjectionDirectoryUntouched"],
    ),
    (
        "M5 豁免过的也被跳过",
        LOADER,
        "        if (issue is not null && !issue.Exempted)\n",
        "        if (issue is not null)\n",
        ["SkipsABundleWhoseOwnDshPeersAreIncompatibleUntilTheProfileExemptsThatExactPair"],
    ),
    (
        "M6 兼容性判定结果被丢掉",
        LOADER,
        "        var issue = PluginCompatibility.Evaluate(bundleManifest, exemptions, runtimeVersion);\n",
        "        PluginCompatibility.Result? issue = null;\n"
        "        _ = PluginCompatibility.Evaluate(bundleManifest, exemptions, runtimeVersion);\n",
        ["SkipsABundleWhoseOwnDshPeersAreIncompatibleUntilTheProfileExemptsThatExactPair"],
    ),
    (
        "M7 归一化拿空名字",
        LOADER,
        "        ProfileManifest.NormalizeShippedProfile(name, dir, ProfileManifest.Read(binName, dir));\n",
        "        ProfileManifest.NormalizeShippedProfile(string.Empty, dir, ProfileManifest.Read(binName, dir));\n",
        ["NormalizesOnlyTheExactInstallationOwnedHeadlessBundleTuple"],
    ),
    (
        "M8 Describe 去掉 Error: 前缀",
        LOADER,
        '    private static string Describe(Exception error) => $"Error: {error.Message}";\n',
        "    private static string Describe(Exception error) => error.Message;\n",
        ["AppliesABundlePatchListInOrderAnchoringInsertedPathsBesideEachFile"],
    ),
    (
        "M9 报告少一层引号",
        LOADER,
        '                $"{binName}: skipping profile bundle {JsJsonText.Quote(skipped.PackageName)}:'
        ' {skipped.Reason}\\n");\n',
        '                $"{binName}: skipping profile bundle {skipped.PackageName}: {skipped.Reason}\\n");\n',
        ["SkipsABundleWithAFailureRetainsSelectionsAndRetriesItOnReread"],
    ),
    (
        "M10 一层的清单读成 profile 的清单",
        LOADER,
        "        var bundleManifest = ProfileManifest.Read(binName, packageDir);\n",
        "        var bundleManifest = ProfileManifest.Read(binName, profileDir);\n",
        ["AppliesABundlePatchListInOrderAnchoringInsertedPathsBesideEachFile"],
    ),
    (
        "M11 BundlePatchPaths 退回归零（不归一化 ./）",
        MANIFEST,
        "            paths.Add(Path.GetFullPath(Path.Join(packageDir, file), packageDir));\n",
        "            paths.Add(Path.Join(packageDir, file));\n",
        [
            "AppliesABundlePatchListInOrderAnchoringInsertedPathsBesideEachFile",
            "ReadsABundlePatchDeclarationAsOneFileOrAnOrderedList",
        ],
    ),
    (
        "M12 DropRetiredBundles 不写回",
        MANIFEST,
        "        var normalized = WithBundles(manifest, kept);\n        Write(dir, normalized);\n",
        "        var normalized = WithBundles(manifest, kept);\n",
        ["RemovesARetiredBundleFromAnApplicationOwnedProfileAndKeepsTheRestOfTheManifest"],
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
    for path in APPBOOT.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.glob("*.cs"):
        destination = APPBOOT / path.name
        if destination.exists():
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


def baseline():
    code, out = run(["dotnet", "build", str(REPO / TESTS), "-v", "q", "--nologo"])
    if code != 0:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return False

    code, out = run(["dotnet", "test", str(REPO / TESTS), "--no-build", "--nologo"])
    line = summary(out)
    print(f"BASELINE {line}", flush=True)
    match = re.search(r"失败:\s*(\d+)", line)
    if code != 0 or match is None or int(match.group(1)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        return False

    return True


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

    # **先丢旧快照再拍新的**：上一次运行留下的 pristine 是**上一轮**的源码，
    # 用它还原会把这一轮刚写的代码盖掉（§145 实测踩到）。
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    if not baseline():
        return 3

    wanted = [arg.upper() for arg in sys.argv[1:]]
    chosen = [m for m in MUTATIONS if not wanted or m[0].split()[0] in wanted]
    print(f"selected {len(chosen)}/{len(MUTATIONS)} mutations", flush=True)

    verdicts = []
    for label, (directory, filename), old, new, expected in chosen:
        restore()
        target = directory / filename
        text = target.read_text(encoding="utf-8")

        # `old` / `new` 可以是**多片段**（两条互相兜底的闸门必须一起拆才等于"没有闸门"）。
        # 每一段都要求恰好命中一次，任何一段落空就记 INVALID——不猜、不跳过。
        pairs = list(old) if isinstance(old, list) else [(old, new)]
        invalid = [(fragment, text.count(fragment)) for fragment, _ in pairs if text.count(fragment) != 1]
        if invalid:
            print(f"{label}: INVALID -- fragments {invalid}", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        for fragment, replacement in pairs:
            text = text.replace(fragment, replacement, 1)

        target.write_text(text, encoding="utf-8")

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
    shutil.rmtree(PRISTINE, ignore_errors=True)
    snapshot()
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
