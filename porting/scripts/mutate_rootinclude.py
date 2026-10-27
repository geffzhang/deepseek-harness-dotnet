"""§153 的变异测试（根 include 那一行）。

覆盖三个工程：`Dsh.Boot.AppBoot/RootInclude.cs`、`Dsh.Loader/HostResolvedPlugins.cs`、
`Dsh.Config/EntryFileTree.cs`。三者都被 `Dsh.Boot.AppBoot.Tests` 传递编译，所以**只跑一个测试工程**
就够——这也躲开了 `Dsh.Loader.Tests` 那个"批量跑出残缺汇总、偶尔挂住"的家族（§152 的教训）。

模板照 §152 那份，四条硬要求原样保留：

  1. 先建 pristine 并**校验基线全绿**——否则"红"可能来自上一轮残留；
  2. 还原用**整文件复制**（不是反向替换）＋ `os.utime`——`copy2` 保留旧 mtime 会让 MSBuild 跳过编译；
  3. 片段出现次数 ≠ 1 记 INVALID——不许当成"变异没引起红灯"；
  4. `run_all()` 先 `rmtree(PRISTINE)` 再 `snapshot()`；
  5. **编译必须 `--no-incremental`**（§152 M7 的假绿就是增量编译吃掉的变异）。

各打一条通道（编号沿用写脚本时的顺序，M4 见文末"已删"）：

  M1      根行的 id 不钉死（让 CreateAsync 生成随机 id）
  M2      插件名换成 `include`
  M3      空补丁也带 `patches` 键（空表而不是缺席）
  M5      config.path 不归一
  M6      config.path 写成 file URL（C203 的形态）
  M7      baseUrl 用配置文件本身而不是它的目录
  M8      baseUrl 去掉尾分隔符
  M9      以 `.` 开头的相对名也走宿主
  M10     `cordis:` 内置名也走宿主
  M11     绝对路径走树自己的表
  M12     `cordis:` 前缀大小写不敏感
  M13     不注册 cordis:group
  M14     把 include 的注册顶到 group 这个名字上（于是 include 没注册）
  M15     建树时忽略传入的解析源（先问上下文要 loader）
  M16     没有宿主源也装装饰器
  M17     算好的补丁层不进根 include
  M18     插件表不可写也放行（造一张临时表顶上）
  M19     MountAsync 恒返回 null
  M20     装饰器的 ambient 与 host 颠倒

两条**跑出绿、已删除**的变异，原因不同：

  - **M4「patches 复制一份」**（`prepared` → `[.. prepared]`）。绿：复制的是**列表**、元素引用不变，
    而 `EntryFileTree` 只读它 ⇒ 两种写法行为完全一样，**不可观测**。顺带说明第一版判据
    `Assert.Same(layer, Assert.Single(options.Patches!))` 是错的——它判的是"元素同一个"，
    对"列表被复制"零约束，而旁边的注释写着"不是复制一份"。判据改成"层数与原样"，
    那条"Same"断言删掉。
  - **「`parentUrl` 传路径而不是 baseUrl」**（`BaseUrl(...)` → `Path.GetDirectoryName(...)`）：
    没有判据读得到它。`Profile` 为空时 `PrepareProfilePatches` 原样返回补丁、根本不看
    `parentUrl`；`Profile` 非空时又要补丁里有相对模块名才可能产生可观测输出。真风险仍在
    （准入判的目录与实际加载的目录分叉），改由 `ComputesTheSameBaseUrlTheTreeUsesForItself`
    从另一侧面承担：它钉住"`RootInclude.BaseUrl` 与树自己算的是同一个值"，
    而 `MountAsync` 只从这一个函数取 `parentUrl`。
"""

import os
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SRC = REPO / "src" / "Dsh.Boot.AppBoot"
LOADER = REPO / "src" / "Dsh.Loader"
CONFIG = REPO / "src" / "Dsh.Config"
PROJECT = REPO / "test" / "Dsh.Boot.AppBoot.Tests" / "Dsh.Boot.AppBoot.Tests.csproj"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-rootinclude-pristine")
LOCK = PRISTINE.parent / "mut-rootinclude.lock"

ROOT = "RootInclude.cs"
HOST = "HostResolvedPlugins.cs"
TREE = "EntryFileTree.cs"

MUTATIONS = [
    (
        "M1 根行的 id 不钉死",
        SRC,
        ROOT,
        "            Id = Id,\n",
        "",
        ["PinsTheRootIncludeIdAndPluginName"],
    ),
    (
        "M2 插件名换成 include",
        SRC,
        ROOT,
        "            Name = PluginName,\n",
        '            Name = "include",\n',
        ["PinsTheRootIncludeIdAndPluginName"],
    ),
    (
        "M3 空补丁也带 patches 键",
        SRC,
        ROOT,
        "                Patches = prepared is { Count: > 0 } ? prepared : null,",
        "                Patches = prepared,",
        ["LeavesThePatchesKeyAbsentWhenThereIsNothingToPatch"],
    ),
    (
        "M5 config.path 不归一",
        SRC,
        ROOT,
        "                Path = Path.GetFullPath(absoluteConfigPath),",
        "                Path = absoluteConfigPath,",
        ["NormalizesTheConfigPath"],
    ),
    (
        "M6 config.path 写成 file URL",
        SRC,
        ROOT,
        "                Path = Path.GetFullPath(absoluteConfigPath),",
        "                Path = new Uri(Path.GetFullPath(absoluteConfigPath)).AbsoluteUri,",
        ["NormalizesTheConfigPath"],
    ),
    (
        "M7 baseUrl 用配置文件本身",
        SRC,
        ROOT,
        "        return EntryFileTree.ToBaseUrl(Path.GetDirectoryName(full));",
        "        return EntryFileTree.ToBaseUrl(full);",
        ["ComputesTheSameBaseUrlTheTreeUsesForItself"],
    ),
    (
        "M8 baseUrl 去掉尾分隔符",
        CONFIG,
        TREE,
        "        var separator = System.IO.Path.DirectorySeparatorChar;\n"
        "        return new Uri(full.EndsWith(separator) ? full : full + separator).AbsoluteUri;",
        "        return new Uri(full).AbsoluteUri;",
        ["EndsTheBaseUrlAtTheConfigDirectory"],
    ),
    (
        "M9 相对名也走宿主",
        LOADER,
        HOST,
        '        name.StartsWith(\'.\') || name.StartsWith("cordis:", StringComparison.Ordinal);',
        '        name.StartsWith("cordis:", StringComparison.Ordinal);',
        ["SendsRelativeAndBuiltinNamesToTheTreesOwnTable"],
    ),
    (
        "M10 cordis 内置名也走宿主",
        LOADER,
        HOST,
        '        name.StartsWith(\'.\') || name.StartsWith("cordis:", StringComparison.Ordinal);',
        "        name.StartsWith('.');",
        ["SendsRelativeAndBuiltinNamesToTheTreesOwnTable"],
    ),
    (
        "M11 绝对路径走树自己的表",
        LOADER,
        HOST,
        '        name.StartsWith(\'.\') || name.StartsWith("cordis:", StringComparison.Ordinal);',
        '        name.StartsWith(\'.\') || name.StartsWith("cordis:", StringComparison.Ordinal)'
        " || name.Contains('/');",
        ["SendsBareAndAbsoluteNamesToTheHostSource"],
    ),
    (
        "M12 cordis 前缀大小写不敏感",
        LOADER,
        HOST,
        'name.StartsWith("cordis:", StringComparison.Ordinal)',
        'name.StartsWith("cordis:", StringComparison.OrdinalIgnoreCase)',
        ["SendsBareAndAbsoluteNamesToTheHostSource"],
    ),
    (
        "M13 不注册 cordis:group",
        SRC,
        ROOT,
        "        builtins.Register(Group.PluginName, Group.Define());\n",
        "        _ = Group.Define();\n",
        ["RegistersBothBuiltinsBeforeCreatingTheRow"],
    ),
    (
        "M14 include 的注册顶到 group 这个名字上",
        SRC,
        ROOT,
        "        builtins.Register(EntryFileTree.PluginName, EntryFileTree.Define(files, clock, includeSource));",
        "        builtins.Register(Group.PluginName, EntryFileTree.Define(files, clock, includeSource));",
        ["RegistersBothBuiltinsBeforeCreatingTheRow"],
    ),
    (
        "M15 建树时先问上下文要 loader",
        CONFIG,
        TREE,
        "        var source = plugins ?? ctx.Get<Loader>(Loader.ServiceName, strict: false)?.Plugins",
        "        var source = ctx.Get<Loader>(Loader.ServiceName, strict: false)?.Plugins ?? plugins",
        ["HandsTheHostSourceToEveryIncludeRow"],
    ),
    (
        "M16 没有宿主源也装装饰器",
        SRC,
        ROOT,
        "        var includeSource = options.HostPlugins is null\n"
        "            ? null\n"
        "            : new HostResolvedPlugins(builtins, options.HostPlugins);",
        "        var includeSource = new HostResolvedPlugins(builtins, options.HostPlugins ?? builtins);",
        ["LeavesTheRootIncludeOnItsOwnTableWithoutAHostSource"],
    ),
    (
        "M17 算好的补丁层不进根 include",
        SRC,
        ROOT,
        "        var includeId = await loader.CreateAsync(Build(options.ConfigPath, prepared)).ConfigureAwait(false);",
        "        var includeId = await loader.CreateAsync(Build(options.ConfigPath, null)).ConfigureAwait(false);",
        ["AppliesThePreparedPatchLayersToTheRootInclude"],
    ),
    (
        "M18 插件表不可写也放行",
        SRC,
        ROOT,
        "        if (loader.Plugins is not PluginTable builtins)\n"
        "        {\n"
        "            throw new InvalidOperationException(\n"
        '                "root include requires a writable plugin table (PluginTable)");\n'
        "        }",
        "        var builtins = loader.Plugins as PluginTable ?? new PluginTable();",
        ["RejectsAPluginSourceItCannotRegisterInto"],
    ),
    (
        "M19 MountAsync 恒返回 null",
        SRC,
        ROOT,
        "        return loader.Context.Get<Loader>(Loader.ServiceName, strict: false) is null\n"
        "            ? null\n"
        "            : loader.Resolve(includeId);",
        "        _ = loader.Resolve(includeId);\n        return null;",
        ["RegistersBothBuiltinsBeforeCreatingTheRow"],
    ),
    (
        "M20 装饰器的 ambient 与 host 颠倒",
        SRC,
        ROOT,
        "            : new HostResolvedPlugins(builtins, options.HostPlugins);",
        "            : new HostResolvedPlugins(options.HostPlugins, builtins);",
        ["HandsTheHostSourceToEveryIncludeRow"],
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
    for directory in (SRC, LOADER, CONFIG):
        for path in directory.glob("*.cs"):
            shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.glob("*.cs"):
        for directory in (SRC, LOADER, CONFIG):
            target = directory / path.name
            if target.exists():
                shutil.copyfile(path, target)
                os.utime(target, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.startswith("失败 ") and ".Tests" in stripped:
            names.append(stripped.split()[1].split("(")[0])
    return sorted(set(names))


def summaries(output):
    found = []
    for line in output.splitlines():
        if line.startswith("已通过!") or line.startswith("失败!"):
            found.append(line.strip())
    return found


def probe():
    """编译 ＋ 跑测试一趟（`--no-incremental`，见文件头第 5 条）。"""
    code, out = run(["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"])
    if code != 0 or " error " in out:
        return code, out
    return run(["dotnet", "test", str(PROJECT), "--no-build", "--nologo"], timeout=300)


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

    code, out = run(["dotnet", "build", str(PROJECT), "--nologo"])
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    _, out = run(["dotnet", "test", str(PROJECT), "--no-build", "--nologo"], timeout=300)
    base = summaries(out)
    print("BASELINE TEST:", base, flush=True)
    if not base or any("失败:     0" not in line for line in base if line.startswith("失败!")):
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4
    if not any(line.startswith("已通过!") for line in base):
        print("BASELINE MISSING A SUMMARY -- aborting", flush=True)
        print(base, flush=True)
        return 4

    verdicts = []
    for label, directory, filename, old, new, expected in MUTATIONS:
        restore()
        target = directory / filename
        text = target.read_text(encoding="utf-8")

        if text.count(old) != 1:
            print(f"{label}: INVALID -- fragment occurs {text.count(old)} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(text.replace(old, new, 1), encoding="utf-8")

        code, out = probe()
        if " error " in out:
            errors = [line.strip() for line in out.splitlines() if " error " in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        names = failed_tests(out)
        if names:
            hit = [name for name in expected if any(name in failed for failed in names)]
            mark = "RED" if hit else "RED-ELSEWHERE"
            print(f"{label}: {mark} -- {names[:4]}", flush=True)
            verdicts.append((label, mark, names))
        else:
            print(f"{label}: GREEN -- {summaries(out)}", flush=True)
            verdicts.append((label, "GREEN", []))

    restore()
    run(["dotnet", "build", str(PROJECT), "--nologo"])

    print("\n==== 汇总 ====", flush=True)
    red = sum(1 for _, verdict, _ in verdicts if verdict.startswith("RED"))
    for label, verdict, names in verdicts:
        print(f"  {verdict:<13} {label}", flush=True)
    print(f"\n红 {red} / 总 {len(verdicts)}", flush=True)
    return 0 if red == len(verdicts) else 1


if __name__ == "__main__":
    sys.exit(main())
