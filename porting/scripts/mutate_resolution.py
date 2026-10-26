"""§147 的变异测试：`createRuntimeResolution`（包表）与它顺带出的两条路径缺陷。

模板照 §135–§146 那几份，四条硬要求原样保留：pristine 且**校验基线全绿**、还原用整文件复制
＋ `utime`、片段次数≠1 记 `INVALID`、`timeout` ＋ 单实例锁。

这一批动一个工程的三个文件（`ProfileResolution.cs`、`RuntimeResolution.cs` 的入口、
`BundleResolver.cs` 的 `PackageDirFromAnchor`），全部跑 `Dsh.Boot.AppBoot.Tests`。
每条打一条通道（括号里是应当变红的那条用例）：

  M1  `RealModuleDirectory` 不解析链接（退化成 GetFullPath）                 DiscoversDependenciesBesideASymlinkedBundleRealPath
  M2  被跳过的 bundle 整个不进表                                             SkipsBundlesTheLoaderCouldNotLoad（后三行）
  M3  闭包只走**第一个**显式 bundle 根                                       TraversesEveryExplicitBundleRoot…
  M4  闭包的保留集不喂给 visited（安装范围会被 profile 顶掉）                   KeepsSelectedBundleClosuresProfileLocal…
  M5  profile 范围不删选中 bundle 自己                                        TraversesEveryExplicitBundleRoot…
  M6  `readOptionalProfileManifest` 永远返回 null                             ReadsInstalledProfileDependenciesFromTheProfilesOwnNodeModules
  M7  `installedProfilePackageNames` 去重                                      ReadsInstalledProfileDependenciesFromTheProfilesOwnNodeModules
  M8  链接根的"排除项"判定恒假                                                ExcludesLinksThatPointIntoTheProfilesTreeOrTheProfileItself
  M9  链接根不排序                                                            ExcludesLinks…
  M10 链接名不归一化分隔符                                                    ExcludesLinks…
  M11 表里的顺序被反掉                                                        KeepsSelectedBundleClosuresProfileLocal… / CollectsTheApp…
  M12 `InsideExcludedTree` 丢掉"相等"那一支                                    ExcludesLinks…（`at-profiles` 那条）
  M13 `PackageDirFromAnchor` 退回归零（带 scope 的包名会混分隔符）              KeepsSelectedBundleClosuresProfileLocal…

四条刻意的取舍（都是"改了不会红"，写下来比写一条假变异更有用）：

  - **不给 `RealModuleDirectory` 的"存在性闸门"写变异**：去掉它之后
    `CanonicalizeWatchPath` 对悬空链接会爬到最近的存在祖先再拼回去，而
    `linkedProfileRoots` 后面紧跟着一句 `!Directory.Exists(realPath)` 把结果又扔了
    ——**两道闸门互相兜底**（§146 M4 的同一类）。要判它得先造一条"悬空但父目录存在"
    的链接，而 junction 不支持悬空目标（`New-Item -ItemType Junction` 要求目标存在），
    本机做不到。上游对这个分支也只写了 `/* v8 ignore */`。
  - **不给 `home` 的默认值（`ResolveDshHome`）写变异**：本文件每条用例都显式传 `home`，
    删掉默认值一条都不会红；那条默认值属于 CLI 接线（下一片）。
  - **不给 `RuntimeResolution` 的只读包装写变异**：没有任何用例会去改入参列表，
    `Object.freeze` 那一层的等价判据得等到"worker 拿同一份数据"那条路（本仓不移植）。
  - **不给 `skippedBundles ? readProfileManifest : readPackageManifest` 这个三元写变异**：
    两边在 `{`、`{}` 两种形状上的**落点相同**（一个抛、一个读，都被 `when` 兜住或都成功），
    真正被 M2 判住的是"跳过 ≠ 不进表"。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
APPBOOT = REPO / "src" / "Dsh.Boot.AppBoot"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-profile-resolution-pristine")
LOCK = PRISTINE.parent / "mut-profile-resolution.lock"

RESOLUTION = (APPBOOT, "ProfileResolution.cs")
RUNTIME = (APPBOOT, "RuntimeResolution.cs")
BUNDLE = (APPBOOT, "BundleResolver.cs")

TESTS = "test/Dsh.Boot.AppBoot.Tests/Dsh.Boot.AppBoot.Tests.csproj"

MUTATIONS = [
    (
        "M1 RealModuleDirectory 不解析链接",
        RESOLUTION,
        "        return HomePath.CanonicalizeWatchPath(path);\n",
        "        return Path.GetFullPath(path);\n",
        ["DiscoversDependenciesBesideASymlinkedBundleRealPath"],
    ),
    (
        # 被跳过的 bundle **仍然可以进表**（`not a bundle` / `missing patch` / `invalid patch`
        # 三行的清单是合法的，只是补丁或那一层缺东西）。把"跳过"当成"不进表"是最顺手的写法。
        "M2 被跳过的 bundle 整个不进表",
        RESOLUTION,
        "                if (links.ContainsKey(dep)) continue;\n\n"
        "                var dir = BundleResolver.PackageDirFromAnchor(next.Anchor, dep);\n",
        "                if (links.ContainsKey(dep) || skippedBundles.Contains(dep)) continue;\n\n"
        "                var dir = BundleResolver.PackageDirFromAnchor(next.Anchor, dep);\n",
        ["SkipsBundlesTheLoaderCouldNotLoad"],
    ),
    (
        # 显式 bundle 根可能有**好几个**，而它们之间会撞名：`bundle-a` 的 node_modules 里
        # 也有一份 `bundle-b`（先解析到）。只走第一个根，`explicit-only` 就整个消失。
        "M3 闭包只走第一个显式 bundle 根",
        RESOLUTION,
        "        foreach (var anchor in anchors)\n",
        "        foreach (var anchor in anchors.Take(1))\n",
        ["TraversesEveryExplicitBundleRootEvenWhenANestedPackageHasTheSameName"],
    ),
    (
        "M4 闭包的保留集不喂给 visited",
        RESOLUTION,
        "        var visited = new HashSet<string>(reserved, StringComparer.Ordinal);\n",
        "        var visited = new HashSet<string>(StringComparer.Ordinal);\n",
        ["KeepsSelectedBundleClosuresProfileLocalWithoutOverridingInstallation"],
    ),
    (
        "M5 profile 范围不删选中 bundle 自己",
        RESOLUTION,
        "        foreach (var layer in profile.Layers) bundleLinks.Remove(layer.PackageName);\n",
        "",
        ["TraversesEveryExplicitBundleRootEvenWhenANestedPackageHasTheSameName"],
    ),
    (
        # 把"读 profile 清单"改成"读一个不存在的文件"：落点与 `return null` 相同，
        # 但**能编译**——`return null` 会让编译器认定 `manifest` 恒为 null，下游 `manifest.Dir`
        # 之类的解引用立刻变成 CS8602（构建失败既不是红也不是绿，§146 的教训）。
        "M6 readOptionalProfileManifest 读错文件（等价于永远返回 null）",
        RESOLUTION,
        "            return ReadPackageManifest(Path.Join(profile.Dir, ProfileLayout.ManifestFileName));\n",
        "            return ReadPackageManifest(Path.Join(profile.Dir, \"package.json.never\"));\n",
        ["ReadsInstalledProfileDependenciesFromTheProfilesOwnNodeModules"],
    ),
    (
        "M7 installedProfilePackageNames 去重",
        RESOLUTION,
        "        return names;\n    }\n\n    /// <summary>profile 的 <c>node_modules</c> 里指向",
        "        return [.. names.Distinct(StringComparer.Ordinal)];\n    }\n\n"
        "    /// <summary>profile 的 <c>node_modules</c> 里指向",
        ["ReadsInstalledProfileDependenciesFromTheProfilesOwnNodeModules"],
    ),
    (
        # 排除判定恒假：指进共享 `profiles` 树的投影、指回 profile 自己的自指链接都会变成"外部根"。
        # 用**语义恒假**而不是 `=> false`：两个参数都得被用到，否则风格分析会先把它变成构建失败
        # 而不是红灯（§146 的教训）。
        "M8 链接根的排除判定恒假",
        RESOLUTION,
        "    private static bool InsideExcludedTree(string realPath, string treeWithSeparator) =>\n"
        "        string.Equals(realPath + Path.DirectorySeparatorChar, treeWithSeparator, StringComparison.Ordinal)\n"
        "        || realPath.StartsWith(treeWithSeparator, StringComparison.Ordinal);\n",
        "    private static bool InsideExcludedTree(string realPath, string treeWithSeparator) =>\n"
        "        realPath.Length < 0 || treeWithSeparator.Length < 0;\n",
        ["ExcludesLinksThatPointIntoTheProfilesTreeOrTheProfileItself"],
    ),
    (
        "M9 链接根不排序",
        RESOLUTION,
        "        roots.Sort((left, right) => string.CompareOrdinal(left.Name, right.Name));\n",
        "",
        ["ExcludesLinksThatPointIntoTheProfilesTreeOrTheProfileItself"],
    ),
    (
        "M10 链接名不归一化分隔符",
        RESOLUTION,
        "        var relative = Path.GetRelativePath(modules, linkPath);\n"
        "        return relative\n"
        "            .Replace(Path.DirectorySeparatorChar, '/')\n"
        "            .Replace(Path.AltDirectorySeparatorChar, '/');\n",
        "        return Path.GetRelativePath(modules, linkPath);\n",
        ["ExcludesLinksThatPointIntoTheProfilesTreeOrTheProfileItself"],
    ),
    (
        "M11 表里的顺序被反掉",
        RESOLUTION,
        "        return new ProfileRuntimeResolution(\n",
        "        entries.Reverse();\n        return new ProfileRuntimeResolution(\n",
        [
            "KeepsSelectedBundleClosuresProfileLocalWithoutOverridingInstallation",
            "CollectsTheAppAndBundleDependenciesWithoutWritingProfilePackages",
        ],
    ),
    (
        "M12 InsideExcludedTree 丢掉相等那一支",
        RESOLUTION,
        "        string.Equals(realPath + Path.DirectorySeparatorChar, treeWithSeparator, StringComparison.Ordinal)\n"
        "        || realPath.StartsWith(treeWithSeparator, StringComparison.Ordinal);\n",
        "        realPath.StartsWith(treeWithSeparator, StringComparison.Ordinal);\n",
        ["ExcludesLinksThatPointIntoTheProfilesTreeOrTheProfileItself"],
    ),
    (
        "M13 PackageDirFromAnchor 退回归零",
        BUNDLE,
        "            var candidate = Path.GetFullPath(Path.Join(searchPath, packageName));\n",
        "            var candidate = Path.Join(searchPath, packageName);\n",
        ["KeepsSelectedBundleClosuresProfileLocalWithoutOverridingInstallation"],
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

        code, out = run(["dotnet", "test", str(REPO / TESTS), "--no-build", "--nologo"], timeout=300)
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
