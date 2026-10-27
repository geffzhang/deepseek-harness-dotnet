"""§151 的变异测试（`src/Dsh.Boot.AppBoot/CompatibilityPreflight.cs` ＋ `PackageNames.cs`）。

模板照 §150 那份，四条硬要求原样保留：

  1. 先建 pristine 并**校验基线全绿**——否则"红"可能来自上一轮残留；
  2. 还原用**整文件复制**（不是反向替换）＋ `os.utime`——`copy2` 保留旧 mtime 会让 MSBuild 跳过编译；
  3. 片段出现次数 ≠ 1 记 INVALID——不许当成"变异没引起红灯"；
  4. `run_all()` 先 `rmtree(PRISTINE)` 再 `snapshot()`。

二十一条各打一条通道：

  M1      拒收不清 group 标记
  M2      已禁用的组也跳过（不再判）
  M3      拒收不置 disabled
  M4      清单判不了时放行
  M5      不看豁免标记（有豁免也照拒）
  M6      组里的子行递归了但不认结果
  M7      不筛 Include 的扩展名
  M9      环保护写成"第一次就判没意见"
  M10     非行列表也当拒收
  M11     Include 自带的 patches 不应用
  M12     Include 里被拒的行不上报
  M13     返回改过的原补丁层而不是一条插入补丁
  M14     空组合也返回一条插入补丁
  M15     不校验解析基准（改成退回空串，不是删掉检查）
  M16     非 profile 也去读 profile（PrepareProfilePatches 那一支）
  M18     scoped 包名切到第一个斜杠
  M19     不解析符号链接
  M20     node_modules 从基准的**父**目录开始找
  M21     行列表不复制（就地改入参）
  M22     有裸包名也不扫 node_modules
  M25     "不是路径形状就放行"这一句去掉

三条这一片自己的注意事项：

  - **M9 与"直接删掉环保护"不是同一件事。** 删掉 `_includes` 那句会让两个互相指向的
    Include 无限递归，症状是栈溢出——那不是"变红"，那是不给判据留理由。所以这里只打
    "保护写反了"（第一次进来就判没意见），症状是那条 Include 永远不被判，属正常红。
  - **M21 红的是"返回了一份脱离的副本"**，不是某条业务判据：`CloneRows` 换成就地取列表之后，
    组的 `config` 还是调用方那一份，`ReturnsADetachedCopyOfTheRows` 立刻红。
  - **M20 会连带红一片**，因为几乎所有准入判据的夹具都把包装在 `<root>/node_modules` 下；
    这正是它想说明的事：解析基准是**基准目录本身**，不是它的父目录。

四轮返工（如实记）：

  1. **`ReturnsADetachedCopyOfTheRows` 之前的形状是 `KeepsTheSameChildListWhenNothingIsDenied`**，
     它断言"没有拒收时组的 config 还是原来那一份"。那条断言的前提就是错的——上游先
     `structuredClone(entries)`，进入判定时那份 config 已是副本，所以"引用还相等"永远不成立，
     第一次跑就红。改成"返回的是脱离的副本"才是这一层真有的性质。
  2. **M13 第一轮是绿的**：入参只有一层插入补丁时，"返回原补丁层"与"返回那一条插入补丁"
     长得一模一样（都是 1 条、都没有 id）。给入参加一层按 id 覆盖的补丁之后才分得开。
  3. **M7 第一轮是绿的**：指向一个**不存在**的 `.mjs` 时，"筛扩展名"与"不筛"结局一样
     （都读不到文件 ⇒ 没有意见）。改成让那个 `.mjs` 真的存在、内容真的是一串被拒的行。
  4. **M25 第一轮是绿的**：`node:fs` 不管筛不筛都解析不到文件。换成一条"旁边确实有同名文件、
     确实有清单、但没有 `./` 前缀"的行才判得出来。

一条被变异证明是**死代码**的：`BaseDirectoryOf` 原先写的是
`parentUrl.EndsWith('/') ? local : Path.GetDirectoryName(local) ?? local`，
原来的 M17（把三元去掉）跑出绿色——因为 `Path.GetDirectoryName(@"E:\a\b\")` 给的就是
`E:\a\b`（目录本身），两种形状本来就都对。**分支已删掉**，判据留着（它现在守的是
"两种基准都要解对"这件事，而不是那个分支）。

一次编译不过：**M15 第一版 `CS8604`**。它把条件写成 `parentUrl is null && parentUrl is not null`，
可空流分析于是认定下一行 `walk.Check(rows, parentUrl)` 拿到 null。改成"不抛、退回空串"。
编译不过既不是红也不是绿（§150 M10 同族）。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SRC = REPO / "src" / "Dsh.Boot.AppBoot"
TEST = REPO / "test" / "Dsh.Boot.AppBoot.Tests" / "Dsh.Boot.AppBoot.Tests.csproj"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-preflight-pristine")
LOCK = PRISTINE.parent / "mut-preflight.lock"

PREFLIGHT = "CompatibilityPreflight.cs"
NAMES = "PackageNames.cs"

DENY_LINE = "            row with { Disabled = true, Group = row.IsGroup ? false : row.Group };"
INSERT_PATCH = "        return rows.Count == 0 ? [] : [new PatchOptions { Insert = rows }];"

MUTATIONS = [
    (
        "M1 拒收不清 group 标记",
        PREFLIGHT,
        DENY_LINE,
        "            row with { Disabled = true, Group = row.Group };",
        ["DeniesAGroupShapedRowAndClearsItsGroupFlag"],
    ),
    (
        "M2 已禁用的组也跳过（不再判）",
        PREFLIGHT,
        "                if (row.Disabled is true && !row.IsGroup)\n",
        "                if (row.Disabled is true)\n",
        ["SkipsAnAlreadyDisabledRowButKeepsJudgingADisabledGroup"],
    ),
    (
        "M3 拒收不置 disabled",
        PREFLIGHT,
        DENY_LINE,
        "            row with { Disabled = row.Disabled, Group = row.IsGroup ? false : row.Group };",
        ["DeniesARowWhosePeerRequirementIsUnmet"],
    ),
    (
        "M4 清单判不了时放行",
        PREFLIGHT,
        '                return $"its declared dsh requirements cannot be validated: {error.Message}";\n',
        '                return error.Message.Length < 0 ? $"{error.Message}" : null;\n',
        ["RefusesARowWhoseManifestCannotBeRead", "RefusesARowWhoseModulePathLoops"],
    ),
    (
        "M5 不看豁免标记（有豁免也照拒）",
        PREFLIGHT,
        "                return issue is null || issue.Exempted ? null : PluginCompatibility.Warning(issue);\n",
        "                return issue is null ? null : PluginCompatibility.Warning(issue);\n",
        ["GrantsOnlyTheExactVersionOnTheRunningRuntime"],
    ),
    (
        "M6 组里的子行递归了但不认结果",
        PREFLIGHT,
        "                        if (Check(list, parentUrl))\n",
        "                        if (Check(list, parentUrl) && list.Count < 0)\n",
        [
            "DeniesANestedGroupChildWithoutDisablingTheGroup",
            "LeavesTheCallersRowsUntouched",
        ],
    ),
    (
        "M7 不筛 Include 的扩展名",
        PREFLIGHT,
        "            if (!IncludeExtensions.Contains(Path.GetExtension(path), StringComparer.Ordinal))\n",
        "            if (path.Length < 0)\n",
        ["IgnoresAnExistingModuleAnIncludePointsAt"],
    ),
    (
        "M9 环保护写成“第一次就判没意见”",
        PREFLIGHT,
        "            if (!_includes.Add(filename))\n",
        "            if (_includes.Add(filename))\n",
        ["DeniesANativeIncludeThatReachesAnIncompatiblePluginAndKeepsAnUnrelatedOne"],
    ),
    (
        "M10 非行列表也当拒收",
        PREFLIGHT,
        "                if (EntryDocument.TryRows(data) is not { } included)\n"
        "                {\n"
        "                    return null;\n"
        "                }\n",
        "                if (EntryDocument.TryRows(data) is not { } included)\n"
        "                {\n"
        '                    return $"its included file {filename} is not an entry list";\n'
        "                }\n",
        ["LeavesAnIncludeWhoseFileIsNotAnEntryListUndecided"],
    ),
    (
        "M11 Include 自带的 patches 不应用",
        PREFLIGHT,
        '                    config.TryGetValue("patches", out var raw) ? PatchList(raw, filename) : null,\n',
        '                    config.TryGetValue("patches", out var raw) && raw is null ? PatchList(raw, filename) : null,\n',
        ["AppliesTheIncludesOwnPatchesBeforeJudging"],
    ),
    (
        "M12 Include 里被拒的行不上报",
        PREFLIGHT,
        "                return Check(new List<EntryOptions>(children), FileUrlOf(filename))\n",
        "                return Check(new List<EntryOptions>(children), FileUrlOf(filename)) && children.Count < 0\n",
        ["DeniesANativeIncludeThatReachesAnIncompatiblePluginAndKeepsAnUnrelatedOne"],
    ),
    (
        "M13 返回改过的原补丁层而不是一条插入补丁",
        PREFLIGHT,
        INSERT_PATCH,
        "        return rows.Count == 0 ? [] : patches;\n",
        ["ReturnsOneInsertionPatchForAComposedProfileRoot"],
    ),
    (
        "M14 空组合也返回一条插入补丁",
        PREFLIGHT,
        INSERT_PATCH,
        "        return [new PatchOptions { Insert = rows }];\n",
        ["ReturnsNoPatchesForAProfileCompositionWithNoRows"],
    ),
    (
        # 第一版写成 `parentUrl is null && parentUrl is not null`，编译不过（CS8604）：
        # 可空流分析于是认定下一行 `walk.Check(rows, parentUrl)` 拿到的是 null。
        # 改成"不抛、退回空串"——既编译得过，又让那条用例拿到的是 ArgumentException。
        "M15 不校验解析基准",
        PREFLIGHT,
        "        if (parentUrl is null)\n"
        "        {\n"
        '            throw new InvalidOperationException("Profile compatibility preflight requires a resolution base");\n'
        "        }\n",
        "        if (parentUrl is null)\n"
        "        {\n"
        "            parentUrl = string.Empty;\n"
        "        }\n",
        ["RequiresAResolutionBaseForAProfileComposition"],
    ),
    (
        "M16 非 profile 也去读 profile",
        PREFLIGHT,
        "        if (profile is null)\n"
        "        {\n"
        "            return patches;\n"
        "        }\n",
        "        if (profile is null && profile is not null)\n"
        "        {\n"
        "            return patches;\n"
        "        }\n",
        ["LeavesANonProfileCompositionUntouched"],
    ),
    (
        "M18 scoped 包名切到第一个斜杠",
        NAMES,
        "        return second < 0 ? request : request[..second];\n",
        "        return second < 0 ? request[..first] : request[..first];\n",
        ["SplitsAModuleNameIntoItsPackageName"],
    ),
    (
        "M19 不解析符号链接",
        PREFLIGHT,
        "        if (file.LinkTarget is not null)\n",
        "        if (file.LinkTarget?.Length < 0)\n",
        ["RefusesARowWhoseModulePathLoops"],
    ),
    (
        "M20 node_modules 从基准的父目录开始找",
        PREFLIGHT,
        "            foreach (var directory in Ancestors(BaseDirectoryOf(parentUrl)))\n",
        "            foreach (var directory in Ancestors(BaseDirectoryOf(parentUrl)).Skip(1))\n",
        ["DeniesARowWhosePeerRequirementIsUnmet"],
    ),
    (
        "M21 行列表不复制（就地改入参）",
        PREFLIGHT,
        "        var rows = CloneRows(entries);\n",
        "        var rows = entries.ToList();\n",
        ["ReturnsADetachedCopyOfTheRows"],
    ),
    (
        "M22 有裸包名也不扫 node_modules",
        PREFLIGHT,
        "                if (ScanNodeModules(bare, parentUrl) is { } found)\n"
        "                {\n"
        "                    return found;\n"
        "                }\n",
        "                if (ScanNodeModules(bare, parentUrl) is { } found && bare.Length < 0)\n"
        "                {\n"
        "                    return found;\n"
        "                }\n",
        ["DeniesARowWhosePeerRequirementIsUnmet"],
    ),
    (
        "M25 “不是路径形状就放行”这一句去掉",
        PREFLIGHT,
        "            if (!IsPathShaped(name))\n",
        "            if (name.Length < 0)\n",
        ["LeavesANameThatLooksLikeAFileToTheLoader"],
    ),
    (
        # 这一条打的是"包表问不到就收工"——§151 写第一版时的真偏差：上游那句
        # `if (pkg !== undefined) return ...` 之后**没有** return，相对模块名照样走路径走查。
        "M26 包表问不到就收工",
        PREFLIGHT,
        "            if (manifests is not null)\n"
        "            {\n"
        "                if (manifests(name, parentUrl) is { } manifestPath)\n"
        "                {\n"
        "                    return ReadManifest(manifestPath);\n"
        "                }\n"
        "            }\n",
        "            if (manifests is not null)\n"
        "            {\n"
        "                return manifests(name, parentUrl) is { } found ? ReadManifest(found) : null;\n"
        "            }\n",
        ["WalksThePathEvenWhenThePackageTableDoesNotKnowTheName"],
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
        for image in ("Dsh.Boot.AppBoot.Tests.exe", "testhost.exe"):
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
        if stripped.startswith("失败 ") and "AppBoot.Tests" in stripped:
            names.append(stripped.split()[1].split("(")[0])
    return sorted(set(names))


def summary(output):
    for line in output.splitlines():
        if line.startswith("已通过!") or line.startswith("失败!"):
            return line.strip()
    return "<no summary line>"


def build():
    return run(["dotnet", "build", str(TEST), "--nologo"])


def test():
    return run(["dotnet", "test", str(TEST), "--no-build", "--nologo"], timeout=300)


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

    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    code, out = build()
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = test()
    base = summary(out)
    print(f"BASELINE TEST: {base}", flush=True)
    match = re.search(r"失败:\s*(\d+)", base)
    if code != 0 or match is None or int(match.group(1)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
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

        code, out = build()
        if code != 0 or " error " in out:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = test()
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
    code, _ = build()
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = test()
    print(f"RESTORE TEST: {summary(out)}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    bad = 0
    for label, state, reds in verdicts:
        print(f"  {state:<13} {label}  ({len(reds)} red)", flush=True)
        if state != "RED":
            bad += 1
    print(f"\n{len(verdicts) - bad}/{len(verdicts)} RED", flush=True)
    return 0 if bad == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
