r"""§163/B4.23c 的变异测试（`ConfigSchemaDocument`，上游 `config-schema/document.ts`）。

沿用的硬要求（理由见 `mutate_pattern.py` 头注）：先验基线再拍快照、整文件复制 ＋ `os.utime`、
片段次数 ≠ 1 记 INVALID、`--no-incremental`、**没有汇总行不许判**（BROKEN）、SIGTERM 先还原。

⚠️ **上一轮被硬杀时源码会停在某条变异上**（`taskkill /F` 让 SIGTERM 处理器跑不到），
而 `PRISTINE` 才是"本来该有的样子"。所以 `run_all()` 在验基线**之前**先从它还原，
否则下一轮的"基线"会跑在一份变异过的源码上——本片真的踩过一次：基线红了 1 条，
而那条红是上一轮的 M14 留下的，不是判据坏了。

⚠️ **跑完这个脚本要先 `dotnet build --no-incremental`**：脚本会还原源码，但不会重建，
紧接着手动 `dotnet test --no-build` 读到的是最后一条变异的二进制。

只跑 `ConfigSchemaDocumentTests`：投影器与两个基础件的判据在 `mutate_projector.py` /
`mutate_jsonschema.py` 里，混进来会让"哪条判据红了"读不出来。

各打一条通道：

  M1   完整引用又走了一遍 `Ref()`（拼成 `#/$defs/#/$defs/…`）——**本片真发生过的 bug**
  M2   补丁规则的 config 引用同样走 `Ref()`
  M3   树身份写反（group 指向 include）
  M4   没有 native 的条目不回落到 `unknownConfig`
  M5   名字表不看"有没有名字"
  M6   `acceptsMissing` 判反（把"可缺席"当"缺席即拒"）
  M7   缺席即拒的投影不进 `requiredConfigs`
  M8   "非容器才加 `then`"那半条去掉
  M9   同名多解析的 warning 不推
  M10  `complete` 不看 error 诊断
  M11  `complete` 不看条目状态
  M12  `complete` 不看同名多解析
  M13  诊断不按位置重排
  M14  诊断的 `path` 缺席也写成 null
  M15  诊断级别恒 warning（JSON 里那一格）
  M16  投影失败不改条目状态
  M17  投影自带的 `$defs` 不并进文档
  M18  补丁规则不看"是不是 insert"
  M19  条目键序里 `tree` 排到 `configRef` 之后
  M20  `entryMetadata` 少一个键
  M21  `unknownConfig` 的文案改一个字
  M22  `patchList` 的 items 指向 `entry`

⚠️ 四条**不写**，都是"在本仓造不出差别"，不是"判据没判住"：

  · **`targets` 里跳过"没有名字"的目标**：把它删掉只会生成一条 `enum ['', null]` 的规则，
    而"未知配置"本身就接受一切，判据读不出差别。要判它得先有一条"名字缺失 + 已知 config"
    的落点，而上游也没有。

  · **`positions` 取"最后一次出现"而不是第一次**：只有两条条目共用同一个 `path` 时才分得出来，
    而上游的 `path` 由发现树保证唯一。

  · **"不改写调用方列表"**（`SortsDiagnosticsByEntryPositionWithoutMutatingCallers` 的
    `initial.Count` 与 `NotSame`）：参数的静态类型是 `IReadOnlyList<>`，**本仓根本写不进去**
    ——这条不变式由类型保证，代码里没有可变异的分支。试过一次"把集合表达式转出来的数组硬转成
    `List`"，19 条用例红了，但红的是 `InvalidCastException`（夹具 20 条全崩），
    **不是判据在判**，按纪律不作数。

  · **`ref()` 的裸名字/完整引用那种混用之外的第二处**：`configRef` 那条已由 M2 覆盖，
    `entryList`/`patchList` 的 items 由 M22 覆盖。
"""

import os
import signal
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SRC = REPO / "src" / "Dsh.Boot.AppBoot"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-document-pristine")
LOCK = PRISTINE.parent / "mut-document.lock"

TESTS = str(REPO / "test" / "Dsh.Boot.AppBoot.Tests" / "Dsh.Boot.AppBoot.Tests.csproj")
FILTER = "FullyQualifiedName~ConfigSchemaDocumentTests"

MAIN = "ConfigSchemaDocument.cs"

IN_FLIGHT = ""

MUTATIONS = [
    (
        "M1 完整引用又走一遍 Ref",
        [("choices.Select(reference => (object?)Map((\"$ref\", reference))).ToList()",
          "choices.Select(reference => (object?)Ref(reference)).ToList()")],
        ["AcceptsTheUnionWhenOnePluginNameHasTwoCollectedSchemas", "ValidatesKnownConfigAndWholeConfigPatchesOnly"],
    ),
    (
        "M2 补丁 config 引用走 Ref",
        [("Map((\"config\", Map((\"$ref\", configRef))))",
          "Map((\"config\", Ref(configRef)))")],
        ["ValidatesKnownConfigAndWholeConfigPatchesOnly"],
    ),
    (
        "M3 树身份写反",
        [("configRef = tree == ConfigSchemaTree.Group ? EntryListRef : IncludeConfigRef;",
          "configRef = tree == ConfigSchemaTree.Group ? IncludeConfigRef : EntryListRef;")],
        ["RendersEntryKeysInLoaderOrderWithoutTheNativeNode", "AllowsDormantEntriesToOmitConfigWithoutDisablingGroupOrSuppliedConfig"],
    ),
    (
        "M4 无 native 回落成 entry",
        [("configRef ??= UnknownConfigRef;", "configRef ??= \"#/$defs/entry\";")],
        ["RendersEntryKeysInLoaderOrderWithoutTheNativeNode", "SkipsPatchRulesForTargetsWithoutALiteralName"],
    ),
    (
        "M5 名字表不看有没有名字",
        [("            if (entry.Name is not null)\n            {\n                names.Add(entry.Name, configRef);\n            }",
          "            names.Add(entry.Name ?? string.Empty, configRef);")],
        ["SkipsPatchRulesForTargetsWithoutALiteralName"],
    ),
    (
        "M6 acceptsMissing 判反",
        [("                            result.AcceptsMissing == MissingAcceptance.Rejects,",
          "                            result.AcceptsMissing == MissingAcceptance.Accepts,")],
        ["OmitsTheDormantBranchWhenTheProjectionAcceptsOmission", "AllowsDormantEntriesToOmitConfigWithoutDisablingGroupOrSuppliedConfig"],
    ),
    (
        "M7 缺席即拒不进 requiredConfigs",
        [("                    if (slot.Required)",
          "                    if (slot.Required && slot.Reference.Length < 0)")],
        ["AllowsDormantEntriesToOmitConfigWithoutDisablingGroupOrSuppliedConfig"],
    ),
    (
        "M8 非容器才加 then 那半条去掉",
        [("                if (!choices.All(trees.Contains))\n                {\n                    branch.Set(\"then\", validated);\n                }",
          "                branch.Set(\"then\", validated);")],
        ["AllowsDormantEntriesToOmitConfigWithoutDisablingGroupOrSuppliedConfig"],
    ),
    (
        "M9 多解析的 warning 不推",
        [("            if (choices.Count > 1)",
          "            if (choices.Count > 1 && choices.Count < 2)")],
        ["AcceptsTheUnionWhenOnePluginNameHasTwoCollectedSchemas"],
    ),
    (
        "M10 complete 不看 error 诊断",
        [("!ordered.Exists(item => item.Level == ConfigSchemaDiagnosticLevel.Error)",
          "!ordered.Exists(item => item.Level == ConfigSchemaDiagnosticLevel.Error && item.Message.Length < 0)")],
        ["ComputesCompleteFromErrorsPartialEntriesAndAmbiguousNames"],
    ),
    (
        "M11 complete 不看条目状态",
        [("            && !entries.Exists(entry => entry.Status is ConfigSchemaEntryStatus.Partial\n"
          "                or ConfigSchemaEntryStatus.Unsupported\n"
          "                or ConfigSchemaEntryStatus.Error)",
          "            && !entries.Exists(entry => entry.Status is ConfigSchemaEntryStatus.Partial)")],
        ["ComputesCompleteFromErrorsPartialEntriesAndAmbiguousNames"],
    ),
    (
        "M12 complete 不看同名多解析",
        [("            && !names.Entries.Any(pair => pair.Choices.Count > 1);",
          "            && !names.Entries.Any(pair => pair.Choices.Count > 2);")],
        ["ComputesCompleteFromErrorsPartialEntriesAndAmbiguousNames"],
    ),
    (
        "M13 诊断不按位置重排",
        [("        var ordered = diagnostics\n"
          "            .OrderBy(item => item.Path is not null && positions.TryGetValue(item.Path, out var position) ? position : -1)\n"
          "            .ToList();",
          "        var ordered = diagnostics.ToList();")],
        ["SortsDiagnosticsByEntryPositionWithoutMutatingCallers"],
    ),
    (
        "M14 诊断 path 缺席也写 null",
        [("        if (diagnostic.Path is not null)\n        {\n            map.Set(\"path\", diagnostic.Path);\n        }",
          "        map.Set(\"path\", diagnostic.Path);")],
        ["SortsDiagnosticsByEntryPositionWithoutMutatingCallers"],
    ),
    (
        "M15 诊断级别恒 warning",
        [("        map.Set(\"level\", diagnostic.Level == ConfigSchemaDiagnosticLevel.Error ? \"error\" : \"warning\");",
          "        map.Set(\"level\", \"warning\");")],
        ["ReportsProjectionFailureAsOneErrorDiagnostic"],
    ),
    (
        "M16 投影失败不改条目状态",
        [("                        status = ConfigSchemaEntryStatus.Error;",
          "                        status = ConfigSchemaEntryStatus.Absent;")],
        ["ReportsProjectionFailureAsOneErrorDiagnostic"],
    ),
    (
        "M17 投影自带的 $defs 不并",
        [("                        foreach (var (key, value) in result.Definitions)\n"
          "                        {\n"
          "                            definitions.Set(key, value);\n"
          "                        }",
          "                        _ = result.Definitions;")],
        ["MergesProjectionDefinitionsSoRecursiveReferencesResolve"],
    ),
    (
        "M18 补丁规则不看 insert",
        [("                        Map((\"not\", Map((\"required\", List(\"insert\"))))),",
          "                        Map((\"not\", Map((\"required\", List(\"no-such-key\"))))),")],
        ["ValidatesKnownConfigAndWholeConfigPatchesOnly"],
    ),
    (
        "M19 tree 排到 configRef 之后",
        [("        if (entry.Tree is { } tree)\n"
          "        {\n"
          "            map.Set(\"tree\", tree == ConfigSchemaTree.Group ? \"group\" : \"include\");\n"
          "        }\n"
          "\n"
          "        if (entry.ConfigRef is not null)\n"
          "        {\n"
          "            map.Set(\"configRef\", entry.ConfigRef);\n"
          "        }",
          "        if (entry.ConfigRef is not null)\n"
          "        {\n"
          "            map.Set(\"configRef\", entry.ConfigRef);\n"
          "        }\n"
          "\n"
          "        if (entry.Tree is { } tree)\n"
          "        {\n"
          "            map.Set(\"tree\", tree == ConfigSchemaTree.Group ? \"group\" : \"include\");\n"
          "        }")],
        ["RendersEntryKeysInLoaderOrderWithoutTheNativeNode"],
    ),
    (
        "M20 entryMetadata 少一个键",
        [("        (\"config\", new JsonMap()),\n", "")],
        ["PinsUserVisibleSentences"],
    ),
    (
        "M21 unknownConfig 文案改一个字",
        [("this is unknown configuration, not a prohibition on fields.",
          "this is unknown configuration, not a prohibition of fields.")],
        ["PinsUserVisibleSentences"],
    ),
    (
        "M22 patchList 的 items 指向 entry",
        [("definitions.Set(\"patchList\", Map((\"type\", \"array\"), (\"items\", Ref(\"patch\"))));",
          "definitions.Set(\"patchList\", Map((\"type\", \"array\"), (\"items\", Ref(\"entry\"))));")],
        ["AcceptsEmptyAndIdlessPatchesInBothPatchLists"],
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
