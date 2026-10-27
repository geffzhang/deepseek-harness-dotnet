"""§149 的变异测试（`src/Dsh.Boot.AppBoot/ProfileContext.cs`）。模板照 §148 那份，
硬要求原样保留：

  1. 先建 pristine 并**校验基线全绿**——否则"红"可能来自上一轮残留；
  2. 还原用**整文件复制**（不是反向替换）＋ `os.utime`——`copy2` 会保留旧 mtime，
     `.cs` 比 `bin/` 旧 → MSBuild 跳过编译 → "还原后仍红"其实跑的是上次变异的二进制；
  3. 片段出现次数 ≠ 1 记 INVALID——不许当成"变异没引起红灯"；
  4. **`run_all()` 先 `rmtree(PRISTINE)` 再 `snapshot()`**（§145 的返工：旧快照会吃掉这一轮的新代码）。

十三条各打一条通道：

  M1      bundle 层真的跳过用户层（`userLayer: false`）
  M2      home 层在 profile 层**之后**（后到的赢）
  M3      覆盖层在 home 层之后
  M4      遥测补丁**最后**追加（不是最先）
  M5      遥测开关按**真值**判断（`'0'`/`'false'` 不算禁用）
  M6      组合里没有那一行时也生成补丁
  M7      返回的补丁就是入参（完全不脱钩）
  M8      插入行的配置树不拷
  M9      给了已装载的 profile 仍去读盘
  M10     home 层走"必需层"入口（缺席即抛）
  M11     "有没有遥测那一行"改成扫补丁里的 id
  M12     home 层路径错用 profile 自己的补丁路径
  M13     覆盖字段的配置树不拷（M8 的另一侧）

两条这一片自己的注意事项：

  - **M2/M3/M10/M12 的片段落在同一段 12 行里**，彼此重叠。各自独立打一次是没问题的
    （每次都在还原后的干净文件上改），但**不要**把其中两条合并成一条——合并之后
    "谁红了"就说不清是哪一处造成的。
  - **M6 把 `hasRow` 变成不用的参数**。这个仓 `EnforceCodeStyleInBuild` 下那是 BUILD-FAILED
    而不是红灯（§148 M13 的同一类返工），所以保留 `_ = hasRow;`：**参数仍被使用**，
    语义却是"忽略它"。

一次返工，值得记下来——**M1 第一轮是绿的**：

  它打的是 `userLayer: false → true`，判据是"盘上放一份**合法**用户补丁，补丁条数还是 2"。
  而 `true` 同样能过：用户层被解析进 `Profile.Patches`，`readBundlePatches` 只拍平
  `Profile.Layers`，**两份东西根本不碰面**——那条断言对这个参数零约束。

  改成"盘上放一份**坏**用户补丁，这个函数不许抛"之后才红，因为真正的后果是
  "同一份文件被解析两次"（坏文件报两遍）。这是"跑绿 ≠ 被判过"的又一例：
  判据看起来在判那个参数，其实读的是另一个槽。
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
FILTER = "FullyQualifiedName~ProfileContextTests"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-profile-context-pristine")
LOCK = PRISTINE.parent / "mut-profile-context.lock"

CTX = "ProfileContext.cs"

EMPTY_TELEMETRY_CHECK = "        if (string.IsNullOrEmpty(disabledEnv) || !hasRow) return null;"

ORDER_BLOCK = (
    "        var patches = new List<PatchOptions>(ReadBundlePatches(binName, context, initialProfile));\n"
    "\n"
    "        if (initialProfile is not null)\n"
    "        {\n"
    "            patches.AddRange(initialProfile.Patches);\n"
    "        }\n"
    "        else\n"
    "        {\n"
    "            patches.AddRange(PatchDocument.LoadOptional(binName, context.PatchPath) ?? []);\n"
    "        }\n"
    "\n"
    "        patches.AddRange(\n"
    "            PatchDocument.LoadOptional(binName, Path.Join(context.Home, ProfileLayout.PatchFileName)) ?? []);\n"
    "        patches.AddRange(context.Overlays);\n"
)

HOME_LAYER = (
    "        patches.AddRange(\n"
    "            PatchDocument.LoadOptional(binName, Path.Join(context.Home, ProfileLayout.PatchFileName)) ?? []);\n"
)

MUTATIONS = [
    (
        "M1 bundle 层也读用户层",
        CTX,
        "            binName, context.Dir, context.InstallAnchor, context.RuntimeVersion, userLayer: false);\n",
        "            binName, context.Dir, context.InstallAnchor, context.RuntimeVersion, userLayer: true);\n",
        ["ReadsBundlePatchesWithoutParsingTheUserLayer"],
    ),
    (
        "M2 home 层排在 profile 层之前",
        CTX,
        ORDER_BLOCK,
        "        var patches = new List<PatchOptions>(ReadBundlePatches(binName, context, initialProfile));\n"
        "        patches.AddRange(\n"
        "            PatchDocument.LoadOptional(binName, Path.Join(context.Home, ProfileLayout.PatchFileName)) ?? []);\n"
        "\n"
        "        if (initialProfile is not null)\n"
        "        {\n"
        "            patches.AddRange(initialProfile.Patches);\n"
        "        }\n"
        "        else\n"
        "        {\n"
        "            patches.AddRange(PatchDocument.LoadOptional(binName, context.PatchPath) ?? []);\n"
        "        }\n"
        "\n"
        "        patches.AddRange(context.Overlays);\n",
        ["LetsTheHomeLayerOutrankTheProfileLayer"],
    ),
    (
        "M3 覆盖层压在 home 层之下",
        CTX,
        ORDER_BLOCK,
        "        var patches = new List<PatchOptions>(ReadBundlePatches(binName, context, initialProfile));\n"
        "\n"
        "        if (initialProfile is not null)\n"
        "        {\n"
        "            patches.AddRange(initialProfile.Patches);\n"
        "        }\n"
        "        else\n"
        "        {\n"
        "            patches.AddRange(PatchDocument.LoadOptional(binName, context.PatchPath) ?? []);\n"
        "        }\n"
        "\n"
        "        patches.AddRange(context.Overlays);\n"
        "        patches.AddRange(\n"
        "            PatchDocument.LoadOptional(binName, Path.Join(context.Home, ProfileLayout.PatchFileName)) ?? []);\n",
        ["AppliesProfileThenHomeThenOverlayThenTelemetryInOrder"],
    ),
    (
        "M4 遥测补丁不是最后追加",
        CTX,
        "        if (telemetry is not null) patches.Add(telemetry);\n",
        "        if (telemetry is not null) patches.Insert(0, telemetry);\n",
        ["AppliesProfileThenHomeThenOverlayThenTelemetryInOrder"],
    ),
    (
        "M5 遥测开关按真值判断",
        CTX,
        EMPTY_TELEMETRY_CHECK,
        "        if (string.IsNullOrEmpty(disabledEnv) || disabledEnv is \"0\" or \"false\" || !hasRow) return null;\n",
        ["TreatsAnyNonEmptyTelemetrySwitchAsDisabled"],
    ),
    (
        "M6 组合里没有那一行也生成补丁",
        CTX,
        EMPTY_TELEMETRY_CHECK,
        "        _ = hasRow;\n"
        "        if (string.IsNullOrEmpty(disabledEnv)) return null;\n",
        ["SkipsTheTelemetryPatchWhenTheCompositionHasNoRow", "TreatsATelemetryRowThatNeverLandedAsAbsent"],
    ),
    (
        "M7 完全不脱钩",
        CTX,
        "        var result = new List<PatchOptions>(patches.Count);\n",
        "        if (patches.Count >= 0) return patches;\n"
        "\n"
        "        var result = new List<PatchOptions>(patches.Count);\n",
        ["ReturnsDetachedPatchesThatDoNotShareTheirConfigTree"],
    ),
    (
        "M8 插入行的配置树不拷",
        CTX,
        "    private static EntryOptions DetachEntry(EntryOptions entry) => entry with\n"
        "    {\n"
        "        Config = CloneValue(entry.Config),\n",
        "    private static EntryOptions DetachEntry(EntryOptions entry) => entry with\n"
        "    {\n"
        "        Config = entry.Config,\n",
        ["ReturnsDetachedPatchesThatDoNotShareTheirConfigTree"],
    ),
    (
        "M9 给了已装载的 profile 仍去读盘",
        CTX,
        "            patches.AddRange(initialProfile.Patches);\n",
        "            patches.AddRange(PatchDocument.LoadOptional(binName, context.PatchPath) ?? []);\n",
        ["UsesTheLoadedProfileLayerInsteadOfRereadingTheFile"],
    ),
    (
        "M10 home 层走必需层入口",
        CTX,
        HOME_LAYER,
        "        patches.AddRange(PatchDocument.LoadOverlay(binName, "
        "Path.Join(context.Home, ProfileLayout.PatchFileName)));\n",
        ["TreatsAMissingHomeLayerAsAbsentAndABrokenOneAsFatal"],
    ),
    (
        "M11 扫补丁里的 id 而不是真合成一次",
        CTX,
        "    private static bool HasTelemetryRow(IReadOnlyList<PatchOptions> patches) =>\n"
        "        EntryComposition.Compose([patches]).Any(static row => row.Id == TelemetryRowId);\n",
        "    private static bool HasTelemetryRow(IReadOnlyList<PatchOptions> patches) =>\n"
        "        patches.Any(static patch => patch.Id == TelemetryRowId\n"
        "            || (patch.Insert?.Any(static entry => entry.Id == TelemetryRowId) ?? false));\n",
        ["TreatsATelemetryRowThatNeverLandedAsAbsent"],
    ),
    (
        "M12 home 层路径错用 profile 自己的补丁路径",
        CTX,
        HOME_LAYER,
        "        patches.AddRange(PatchDocument.LoadOptional(binName, context.PatchPath) ?? []);\n",
        ["LetsTheHomeLayerOutrankTheProfileLayer", "TreatsAMissingHomeLayerAsAbsentAndABrokenOneAsFatal"],
    ),
    (
        "M13 覆盖字段的配置树不拷",
        CTX,
        "                    Config = CloneOptionalValue(patch.Overrides.Config),\n",
        "                    Config = patch.Overrides.Config,\n",
        ["ReturnsDetachedPatchesThatDoNotShareTheirConfigTree"],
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
        # ⚠️ xunit v3 的测试工程本身就是 exe（`Dsh.Boot.AppBoot.Tests.exe`）。只杀 testhost 会留下
        # 锁着 `Dsh.Boot.AppBoot.dll` 的进程，下一轮构建报 MSB3027，看起来像环境问题。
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
    return run(["dotnet", "test", str(TEST), "--no-build", "--nologo", "--filter", FILTER], timeout=300)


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

    # ⚠️ 先删旧快照再拍新的：否则上一轮的 pristine 会"还原"掉这一轮刚写的代码，
    # 症状是"基线全绿、每条变异都打在一个已经不存在的实现上"。
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    code, out = build()
    if code != 0 or "error" in out:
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
        if code != 0 or "error" in out:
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
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)

    missed = [label for label, state, _ in verdicts if state != "RED"]
    print(f"\nNOT-RED: {missed if missed else 'none'}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
