r"""§166/B4.23f 的变异测试（`ConfigSchemaGenerator`，上游 `config-schema/index.ts` 的 `generateConfigSchema`）。

沿用的硬要求（理由见 `mutate_pattern.py` 头注）：先验基线再拍快照、整文件复制 ＋ `os.utime`、
片段次数 ≠ 1 记 INVALID、`--no-incremental`、**没有汇总行不许判**（BROKEN）、SIGTERM 先还原、
`run_all()` 在验基线**之前**先从 pristine 还原（上一轮被硬杀会把源码留在变异上）。

⚠️ **跑完这个脚本要先 `dotnet build --no-incremental`**：脚本会还原源码，但不会重建。

⚠️ 这一片**只动一个文件**（`ConfigSchemaGeneration.cs`）。收集器与投影器在 §165/§162 已各自变异过，
本片不重复打它们。

只跑 `ConfigSchemaGeneratorTests`。

各打一条通道：

  M1   被跳过的 bundle 那条消息不再给包名加引号
  M2   被跳过的 bundle 记成 warning（不是 error）
  M3   根本不报被跳过的 bundle
  M4   合成期告警丢掉（warn 传 null）
  M5   合成期告警记成 error（不是 warning）
  M6   生成器自己攒的诊断不交给收集器（初始诊断丢了）
  M7   算包表时把 profile 目录当安装锚点
  M8   算包表时把安装锚点当运行时版本
  M9   包表算两遍（第二遍覆盖第一遍）
  M10  插件源从**另一份**包表打开（不是刚算的那份）
  M11  交给收集器的 profile 名写成安装锚点
  M12  合成用的是 `profile.layers`（不是调用方给的层）
  M13  被跳过 bundle 的诊断带上 `path`（空串）
  M14  插件源打开两遍
  M15  被跳过 bundle 那条消息少一个句点
  M16  先打开插件源（拿 `null`）再算包表

⚠️ **一条不写**：`LeavesTheSuppliedLayersUntouched`。本仓的补丁器用 `row with { Config = merged }`
换对象，天生不改输入，**删掉任何一行都不会让那条用例变红**——只有把它改写回就地 push 才会。
所以它是护栏，不是判据（理由记在 `05-roadmap.md` §166）。

⚠️ **另一条不写**：`compose` 与"算包表"的**先后**不可观测——两者失败时都不产出文档，
而成功时先后对结果没有任何影响。上游的顺序在这一层没有观测量，别为它编一条。
"""


import os
import signal
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-generation-pristine")
LOCK = PRISTINE.parent / "mut-generation.lock"

TESTS = str(REPO / "test" / "Dsh.Boot.AppBoot.Tests" / "Dsh.Boot.AppBoot.Tests.csproj")
FILTER = "FullyQualifiedName~ConfigSchemaGeneratorTests"

GEN = "src/Dsh.Boot.AppBoot/ConfigSchemaGeneration.cs"

WATCHED = [GEN]

IN_FLIGHT = ""

MUTATIONS = [
    (
        "M1 被跳过 bundle 的包名不加引号",
        GEN,
        [('$"Selected profile bundle {JsJsonText.Quote(skipped.PackageName)} could not be loaded; "',
          '$"Selected profile bundle {skipped.PackageName} could not be loaded; "')],
        ["ComposesLayersInOrderAndReportsSkippedBundlesBeforePatchWarnings"],
    ),
    (
        "M2 被跳过 bundle 记成 warning",
        GEN,
        [("                ConfigSchemaDiagnosticLevel.Error,\n", "                ConfigSchemaDiagnosticLevel.Warning,\n")],
        ["ComposesLayersInOrderAndReportsSkippedBundlesBeforePatchWarnings"],
    ),
    (
        "M3 不报被跳过的 bundle",
        GEN,
        [("foreach (var skipped in profile.SkippedBundles)",
          "foreach (var skipped in Array.Empty<SkippedBundle>())")],
        ["ComposesLayersInOrderAndReportsSkippedBundlesBeforePatchWarnings"],
    ),
    (
        "M4 合成告警丢掉",
        GEN,
        [("            message => diagnostics.Add(new ConfigSchemaDiagnostic(ConfigSchemaDiagnosticLevel.Warning, message)));",
          "            null);")],
        ["ComposesLayersInOrderAndReportsSkippedBundlesBeforePatchWarnings"],
    ),
    (
        "M5 合成告警记成 error",
        GEN,
        [("            message => diagnostics.Add(new ConfigSchemaDiagnostic(ConfigSchemaDiagnosticLevel.Warning, message)));",
          "            message => diagnostics.Add(new ConfigSchemaDiagnostic(ConfigSchemaDiagnosticLevel.Error, message)));")],
        ["ComposesLayersInOrderAndReportsSkippedBundlesBeforePatchWarnings"],
    ),
    (
        "M6 初始诊断不交给收集器",
        GEN,
        [(".CollectAsync(profile.Name, profile.Dir, entries, diagnostics, cancellationToken)",
          ".CollectAsync(profile.Name, profile.Dir, entries, [], cancellationToken)")],
        ["ComposesLayersInOrderAndReportsSkippedBundlesBeforePatchWarnings"],
    ),
    (
        "M7 包表的锚点用 profile 目录",
        GEN,
        [("var resolution = _seams.CreateRuntimeResolution(installAnchor, runtimeVersion, profile, home);",
          "var resolution = _seams.CreateRuntimeResolution(profile.Dir, runtimeVersion, profile, home);")],
        ["ResolvesTheRuntimeTableOnceBeforeOpeningAnyPluginSource"],
    ),
    (
        "M8 运行时版本写成安装锚点",
        GEN,
        [("var resolution = _seams.CreateRuntimeResolution(installAnchor, runtimeVersion, profile, home);",
          "var resolution = _seams.CreateRuntimeResolution(installAnchor, installAnchor, profile, home);")],
        ["ResolvesTheRuntimeTableOnceBeforeOpeningAnyPluginSource"],
    ),
    (
        "M9 包表算两遍",
        GEN,
        [("        var resolution = _seams.CreateRuntimeResolution(installAnchor, runtimeVersion, profile, home);\n",
          "        _ = _seams.CreateRuntimeResolution(installAnchor, runtimeVersion, profile, home);\n"
          "        var resolution = _seams.CreateRuntimeResolution(installAnchor, runtimeVersion, profile, home);\n")],
        ["ResolvesTheRuntimeTableOnceBeforeOpeningAnyPluginSource"],
    ),
    (
        "M10 插件源从另一份包表打开",
        GEN,
        [("var plugins = _seams.OpenPlugins(resolution);",
          "var plugins = _seams.OpenPlugins(_seams.CreateRuntimeResolution(installAnchor, runtimeVersion, profile, home));")],
        ["ResolvesTheRuntimeTableOnceBeforeOpeningAnyPluginSource"],
    ),
    (
        "M11 profile 名写成安装锚点",
        GEN,
        [(".CollectAsync(profile.Name, profile.Dir, entries, diagnostics, cancellationToken)",
          ".CollectAsync(installAnchor, profile.Dir, entries, diagnostics, cancellationToken)")],
        ["ComposesLayersInOrderAndReportsSkippedBundlesBeforePatchWarnings"],
    ),
    (
        "M12 合成用 profile.layers",
        GEN,
        [("        var entries = EntryComposition.Compose(\n            layers,",
          "        var entries = EntryComposition.Compose(\n            [.. profile.Layers.Select(layer => layer.Patches)],")],
        ["KeepsThePreparedProfilesOwnLayersOutOfTheGeneration"],
    ),
    (
        "M13 被跳过 bundle 的诊断带上 path",
        GEN,
        [('                + "repair or remove its bundle selection."));',
          '                + "repair or remove its bundle selection.") { Path = string.Empty });')],
        ["ComposesLayersInOrderAndReportsSkippedBundlesBeforePatchWarnings"],
    ),
    (
        "M14 插件源打开两遍",
        GEN,
        [("        var plugins = _seams.OpenPlugins(resolution);\n",
          "        _ = _seams.OpenPlugins(resolution);\n        var plugins = _seams.OpenPlugins(resolution);\n")],
        ["ResolvesTheRuntimeTableOnceBeforeOpeningAnyPluginSource"],
    ),
    (
        "M15 被跳过 bundle 的消息少一个句点",
        GEN,
        [('                + "repair or remove its bundle selection."));',
          '                + "repair or remove its bundle selection"));')],
        ["ComposesLayersInOrderAndReportsSkippedBundlesBeforePatchWarnings"],
    ),
    (
        "M16 先开插件源再算包表",
        GEN,
        [("        var resolution = _seams.CreateRuntimeResolution(installAnchor, runtimeVersion, profile, home);\n"
          "        var plugins = _seams.OpenPlugins(resolution);\n",
          "        var plugins = _seams.OpenPlugins(null!);\n"
          "        var resolution = _seams.CreateRuntimeResolution(installAnchor, runtimeVersion, profile, home);\n")],
        ["PropagatesResolutionFailureWithoutOpeningAPluginSource"],
    ),
]


def run(cmd, timeout=None):
    proc = subprocess.Popen(
        cmd,
        cwd=str(REPO),
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        encoding="utf-8",
        errors="replace",
    )

    try:
        out, _ = proc.communicate(timeout=timeout)
        return proc.returncode, out or ""
    except subprocess.TimeoutExpired:
        subprocess.run(["taskkill", "/F", "/T", "/PID", str(proc.pid)], capture_output=True)
        for image in ("Dsh.Boot.AppBoot.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        try:
            out, _ = proc.communicate(timeout=30)
        except subprocess.TimeoutExpired:
            return 124, f"<timeout after {timeout}s; 管道仍未关闭>"
        return 124, (out or "") + f"\n<timeout after {timeout}s>"


def snapshot():
    for name in WATCHED:
        path = REPO / name
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for name in WATCHED:
        path = REPO / name
        saved = PRISTINE / path.name
        if saved.exists():
            shutil.copyfile(saved, path)
            os.utime(path, None)


def still_mutated():
    dirty = []
    for name in WATCHED:
        path = REPO / name
        saved = PRISTINE / path.name
        if saved.exists() and saved.read_bytes() != path.read_bytes():
            dirty.append(path.name)
    return dirty


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.startswith("失败 ") and ".Tests" in stripped:
            names.append(stripped.split()[1].split("(")[0].split(".")[-1])
    return sorted(set(names))


def summaries(output):
    return [
        line.strip()
        for line in output.splitlines()
        if line.startswith("已通过!") or line.startswith("失败!")
    ]


def probe():
    code, out = run(["dotnet", "build", TESTS, "--nologo", "--no-incremental"], timeout=420)
    if code == 124:
        return code, out
    if code != 0 or " error " in out:
        return code, out
    return run(
        ["dotnet", "test", TESTS, "--no-build", "--nologo", "--filter", FILTER],
        timeout=300)


def baseline():
    for attempt in (1, 2):
        code, out = run(
            ["dotnet", "test", TESTS, "--nologo", "--filter", FILTER],
            timeout=300)
        lines = summaries(out)
        if any(line.startswith("已通过!") for line in lines):
            print(f"BASELINE: {lines}", flush=True)
            return lines
        print(f"BASELINE（{attempt}）没有汇总行", flush=True)
        print("\n".join(out.splitlines()[-12:]), flush=True)

    print("BASELINE MISSING A SUMMARY -- aborting", flush=True)
    return None


def selected():
    for index, arg in enumerate(sys.argv):
        if arg == "--only" and index + 1 < len(sys.argv):
            wanted = {item.strip() for item in sys.argv[index + 1].split(",") if item.strip()}
            return [row for row in MUTATIONS if row[0].split()[0] in wanted]
    return MUTATIONS


def main():
    try:
        handle = os.open(str(LOCK), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
    except FileExistsError:
        print(f"ANOTHER RUN IN PROGRESS (lock: {LOCK}) -- 删掉锁文件再跑", flush=True)
        return 5

    os.write(handle, str(os.getpid()).encode("ascii"))
    os.close(handle)

    def bail(signum, _frame):
        if PRISTINE.exists():
            restore()
        LOCK.unlink(missing_ok=True)
        print(f"\nSIGNAL {signum}: 已还原工作树（在跑 {IN_FLIGHT or '（未开始）'}）", flush=True)
        sys.exit(128 + signum)

    signal.signal(signal.SIGTERM, bail)
    signal.signal(signal.SIGINT, bail)

    try:
        return run_all()
    finally:
        LOCK.unlink(missing_ok=True)


def run_all():
    for image in ("Dsh.Boot.AppBoot.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    if PRISTINE.exists():
        restore()
        print("restored from a previous pristine snapshot", flush=True)

    if baseline() is None:
        return 4

    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    verdicts = []
    global IN_FLIGHT
    for label, target_name, fragments, expected in selected():
        IN_FLIGHT = label
        restore()
        target = REPO / target_name
        if not target.exists():
            print(f"{label}: INVALID -- {target_name} not found", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        text = target.read_text(encoding="utf-8")
        mutated = text
        broken = None
        for old, new in fragments:
            if mutated.count(old) != 1:
                broken = f"fragment occurs {mutated.count(old)} times: {old.splitlines()[0][:60]}"
                break
            mutated = mutated.replace(old, new, 1)

        if broken is not None:
            print(f"{label}: INVALID -- {broken}", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(mutated, encoding="utf-8")

        code, out = probe()
        if code == 124:
            print(f"{label}: TIMEOUT -- 到了 build/test 的上限", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        sums = summaries(out)
        if not any(line.startswith("已通过!") or line.startswith("失败!") for line in sums):
            print(f"{label}: BROKEN -- 没有汇总行（编译失败，或测试进程没跑起来）", flush=True)
            for line in out.splitlines():
                if " error " in line or "error CS" in line:
                    print("    " + line.strip(), flush=True)
            verdicts.append((label, "BROKEN", []))
            continue

        failures = failed_tests(out)
        if failures:
            print(f"{label}: RED -- {failures}", flush=True)
            verdicts.append((label, "RED", failures))
        else:
            print(f"{label}: GREEN -- 判据没判住（期望它红的是 {expected}）", flush=True)
            verdicts.append((label, "GREEN", []))

    restore()
    dirty = still_mutated()
    if dirty:
        print(f"\nSTILL MUTATED: {dirty}", flush=True)

    print("\n=== 汇总 ===", flush=True)
    for label, verdict, failures in verdicts:
        print(f"{verdict:8} {label}", flush=True)

    counts = {}
    for _, verdict, _ in verdicts:
        counts[verdict] = counts.get(verdict, 0) + 1
    print(f"\n{counts}", flush=True)
    return 0 if counts.get("RED", 0) == len(verdicts) and not dirty else 1


if __name__ == "__main__":
    sys.exit(main())
