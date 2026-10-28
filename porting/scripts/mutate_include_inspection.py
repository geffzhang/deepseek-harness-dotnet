r"""§164/B4.23d 的变异测试（`IncludeInspector`，上游 `config-schema/collect.ts` 的 `walkInclude`）。

沿用的硬要求（理由见 `mutate_pattern.py` 头注）：先验基线再拍快照、整文件复制 ＋ `os.utime`、
片段次数 ≠ 1 记 INVALID、`--no-incremental`、**没有汇总行不许判**（BROKEN）、SIGTERM 先还原、
`run_all()` 在验基线**之前**先从 pristine 还原（上一轮被硬杀会把源码留在变异上）。

⚠️ **跑完这个脚本要先 `dotnet build --no-incremental`**：脚本会还原源码，但不会重建。

只跑 `IncludeInspectionTests`。

各打一条通道：

  M1   `config` 缺席时改报"不是字面量"
  M2   子行的基址用父目录（不是 include 文件自己的目录）
  M3   `finally` 里不删环集合
  M4   环的消息少了文件名
  M5   读失败的过滤条件放宽（权限错误也当"文件不存在"）
  M6   `initial: null` 与"没写 initial"混为一谈
  M7   解析器的原话进了诊断
  M8   后缀白名单少了 `.yml`
  M9   路径解析用 `Path.Join`（不认绝对路径）
  M10  补丁告警不转发
  M11  `group` 的字面量性不查
  M12  `id` 的字面量性不查
  M13  `patches` 不是列表也放行
  M14  `insert` 元素的元数据不查
  M15  缺 `initial` 当成 `null`
  M16  合成失败的消息丢了后半句
  M17  原始补丁整体不应用
  M18  后缀进消息时不加 JSON 引号
  M19  已成形配置对象被拒
  M20  源不是数组时当成空表

⚠️ 三条**不写**，都是"本仓造不出差别"，不是"判据没判住"：

  · **目录链接造成的环**：本仓没有 `realpath`（`C227`），规范化只是 `Path.GetFullPath`。
    上游那条用例建的是 junction，本仓判不出"同一个文件两种拼法"。

  · **`interception.dispose()`**：本仓没有 Node 的模块解析拦截（`C227`），没有对应物。

  · **"插到不存在的 id 上、于是畸形插入元素根本没被看过"**：本仓的 `insert` 是强类型列表，
    畸形元素在门口就被拒（同一句话换成"子声明不可用"），上游是跳过。这是 `C227` 里登记过的
    行为差，不是判据错配——判据已经钉在本仓自己的口径上。
"""

import os
import signal
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SRC = REPO / "src" / "Dsh.Boot.AppBoot"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-include-pristine")
LOCK = PRISTINE.parent / "mut-include.lock"

TESTS = str(REPO / "test" / "Dsh.Boot.AppBoot.Tests" / "Dsh.Boot.AppBoot.Tests.csproj")
FILTER = "FullyQualifiedName~IncludeInspectionTests"

MAIN = "IncludeInspection.cs"

IN_FLIGHT = ""

MUTATIONS = [
    (
        "M1 config 缺席改报不是字面量",
        [("        null => throw new FormatException(\"include config is missing\"),",
          "        null => throw new FormatException(\"include config must be literal; config expressions are not evaluated\"),")],
        ["RejectsNonLiteralOrUnsupportedConfigurations"],
    ),
    (
        "M2 子行基址用父目录",
        [("            await walk(children, Path.GetDirectoryName(filename) ?? baseDirectory).ConfigureAwait(false);",
          "            await walk(children, baseDirectory).ConfigureAwait(false);")],
        ["ResolvesNestedIncludesFromTheirOwnDirectory"],
    ),
    (
        "M3 finally 里不删环集合",
        [("            _ = ancestors.Remove(canonical);\n", "")],
        ["RejectsCyclesButReleasesTheAncestorsEntryAfterwards"],
    ),
    (
        "M4 环的消息少了文件名",
        [("            throw new FormatException($\"include cycle at {filename}\");",
          "            throw new FormatException($\"include cycle\");")],
        ["RejectsCyclesButReleasesTheAncestorsEntryAfterwards"],
    ),
    (
        "M5 读失败的过滤条件放宽",
        [("        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)",
          "        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)")],
        ["PreservesReadFailuresOtherThanMissing"],
    ),
    (
        "M6 initial null 当成没写",
        [("            if (ReferenceEquals(options.Initial, Absent))",
          "            if (options.Initial is null || ReferenceEquals(options.Initial, Absent))")],
        ["RejectsNonLiteralOrUnsupportedConfigurations"],
    ),
    (
        "M7 解析器原话进诊断",
        [("            throw new FormatException($\"invalid {format} include {filename}\", error);",
          "            throw new FormatException($\"invalid {format} include {filename}: {error.Message}\", error);")],
        ["KeepsConfigurationTextOutOfInvalidFileMessages"],
    ),
    (
        "M8 后缀白名单少了 yml",
        [("    private static readonly string[] SupportedExtensions = [\".json\", \".yaml\", \".yml\"];",
          "    private static readonly string[] SupportedExtensions = [\".json\", \".yaml\"];")],
        ["ReadsIncludesRelativeToTheirOwnDirectoryAndForwardsPatchWarnings"],
    ),
    (
        "M9 路径解析用 Path.Join",
        [("        Path.GetFullPath(path, Path.GetFullPath(baseDirectory));",
          "        Path.Join(Path.GetFullPath(baseDirectory), path);")],
        ["ResolvesAbsoluteIncludePaths"],
    ),
    (
        "M10 补丁告警不转发",
        [("warn is null ? null : warning => warn(warning.ToString())",
          "(Action<PatchWarning>?)null")],
        ["ReadsIncludesRelativeToTheirOwnDirectoryAndForwardsPatchWarnings"],
    ),
    (
        "M11 group 的字面量性不查",
        [("        if (row.TryGetValue(\"group\", out var group) && group is not null && group is not bool)",
          "        if (row.TryGetValue(\"group\", out var group) && group is string)")],
        ["RejectsDynamicPatchStructureWithoutPrintingTheExpression"],
    ),
    (
        "M12 id 的字面量性不查",
        [("        foreach (var key in MetadataKeys)",
          "        foreach (var key in MetadataKeys.Skip(1))")],
        ["RejectsDynamicPatchStructureWithoutPrintingTheExpression"],
    ),
    (
        "M13 patches 不是列表也放行",
        [("                throw new FormatException(\n                    \"include patches must be a literal patch list; config expressions are not evaluated\");",
          "                return;")],
        ["RejectsNonLiteralOrUnsupportedConfigurations"],
    ),
    (
        "M14 insert 元素元数据不查",
        [("                ValidateMetadata(item);", "                _ = item;")],
        ["RejectsDynamicPatchStructureWithoutPrintingTheExpression"],
    ),
    (
        "M15 缺 initial 当成 null",
        [("            map.TryGetValue(\"initial\", out var initial) ? initial : Absent,",
          "            map.TryGetValue(\"initial\", out var initial) ? initial : null,")],
        ["ReportsMissingFilesAndMalformedDocumentsDistinctly"],
    ),
    (
        "M16 合成失败少了后半句",
        [("                $\"include patches could not be composed for {filename}; child declarations are unavailable\",",
          "                $\"include patches could not be composed for {filename}\",")],
        ["ReportsUnavailableChildrenWhenCompositionFails"],
    ),
    (
        "M17 原始补丁整体不应用",
        [("                IReadOnlyList<object?> raw => PatchDocument.FromData(raw, filename),",
          "                IReadOnlyList<object?> => [],")],
        ["ReadsIncludesRelativeToTheirOwnDirectoryAndForwardsPatchWarnings"],
    ),
    (
        "M18 后缀进消息不加引号",
        [("throw new FormatException(\"include extension \" + JsJsonText.Quote(extension) + \" is not supported\");",
          "throw new FormatException(\"include extension \" + extension + \" is not supported\");")],
        ["RejectsNonLiteralOrUnsupportedConfigurations"],
    ),
    (
        "M19 已成形配置对象被拒",
        [("        EntryFileTreeOptions options => new IncludeConfig(options.Path, options.Initial ?? Absent, options.Patches),",
          "        EntryFileTreeOptions => throw new FormatException(\"include config must be literal; config expressions are not evaluated\"),")],
        ["AcceptsAnAlreadyTypedConfiguration"],
    ),
    (
        "M20 源不是数组当成空表",
        [("            throw new FormatException(\"expected a literal entry list; config expressions are not evaluated\");\n        }\n\n        try",
          "            return [];\n        }\n\n        try")],
        ["ReportsMissingFilesAndMalformedDocumentsDistinctly"],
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
    for path in SRC.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in SRC.glob("*.cs"):
        saved = PRISTINE / path.name
        if saved.exists():
            shutil.copyfile(saved, path)
            os.utime(path, None)


def still_mutated():
    dirty = []
    for path in SRC.glob("*.cs"):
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
    for label, fragments, expected in selected():
        IN_FLIGHT = label
        restore()
        target = SRC / MAIN
        if not target.exists():
            print(f"{label}: INVALID -- {MAIN} not found", flush=True)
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
