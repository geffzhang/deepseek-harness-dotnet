r"""§165/B4.23e 的变异测试（`ConfigSchemaCollector`，上游 `config-schema/collect.ts` 的 `walk` ＋ `indexTargets`）。

沿用的硬要求（理由见 `mutate_pattern.py` 头注）：先验基线再拍快照、整文件复制 ＋ `os.utime`、
片段次数 ≠ 1 记 INVALID、`--no-incremental`、**没有汇总行不许判**（BROKEN）、SIGTERM 先还原、
`run_all()` 在验基线**之前**先从 pristine 还原（上一轮被硬杀会把源码留在变异上）。

⚠️ **跑完这个脚本要先 `dotnet build --no-incremental`**：脚本会还原源码，但不会重建。

⚠️ 这一片**跨三个文件**：载体标记写在 `Group.Define()` 与 `EntryFileTree.Define(…)` 上，
收集层的两处判定都靠它。于是每条变异自带目标文件，快照/还原也覆盖那三个。

只跑 `ConfigSchemaCollectionTests`。

各打一条通道：

  M1   组行认出来了却不往下走
  M2   组的子行基址重置成 profile 根（而不是写它的那个文件的目录）
  M3   组的子行段名写成 /children
  M4   include 的子行段名写成 /config
  M5   `Dormant` 把"有 config"当成"无需子行"（条件写反）
  M6   `Dormant` 不看 `group: true` 的强制
  M7   `Dormant` 不认 `disabled` 是表达式
  M8   `Dormant` 不认 `disabled: true`
  M9   没声明 Config 记成 error
  M10  非原生 schema 记成 schema
  M11  "不是原生 schema" 那句话改了
  M12  载体失败顺手把 status 改成 error
  M13  认不出的载体不再抛
  M14  空名字写进文档
  M15  缺 id 写成空串
  M16  行→条目那张表不收
  M17  索引不删"读不到"的 id
  M18  行→条目按值认（不是按引用）
  M19  索引不进组
  M20  索引先到先得（后到不覆盖）
  M21  诊断列表别名调用方那个
  M22  子行的失败被吞掉
  M23  `Group.Define()` 丢载体标记（跨文件：src/Dsh.Loader/Group.cs）
  M24  `EntryFileTree.Define(…)` 丢载体标记（跨文件：src/Dsh.Config/EntryFileTree.cs）

⚠️ 五条**不写**，都是"本仓造不出差别"或"红的方式不对"，不是"判据没判住"：

  · **跨副本载体**（上游 `nativeCarriers` 按 baseUrl 缓存两次 import 的结果）：本仓一个程序集里
    只有一个 `Group`/`EntryFileTree` 类，没有"同一个包的第二份实例"（`C227`）。

  · **畸形行**（`validateEntry` 的四个失败分支、`indexTargets` 里 `if (!record(row)) continue`）：
    `EntryOptions` 是名义类型，"name 是数字""行是 null"这类输入在类型上不存在（`C227` ③）。
    上游第 405/421/485 条用例因此整条不写，它们的本仓对应物是 `EntryDocument` 那一层的判据。

  · **"include 内部的 id 不进这份索引"**：没有可改的代码——它靠的是"include 的子行 config
    不是一份行列表"这个**类型事实**，删掉任何一行的结果都不变。所以
    `Assert.False(…config: true…)` 那一条**任何变异都弄不红**，它是给将来改动留的护栏，
    不是给现在这段代码的判据。

  · **`interception.dispose()`**：本仓没有 Node 的模块解析拦截（`C227` ①），没有对应物。

  · **`_ancestors` 共享同一份集合**：改成"每次新建一个"会让两文件互指变成无限递归，
    红的方式是**栈溢出（进程崩）**而不是断言失败——写进来会拿到一个看起来像 PASS 的 RED。
"""

import os
import signal
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-collect-pristine")
LOCK = PRISTINE.parent / "mut-collect.lock"

TESTS = str(REPO / "test" / "Dsh.Boot.AppBoot.Tests" / "Dsh.Boot.AppBoot.Tests.csproj")
FILTER = "FullyQualifiedName~ConfigSchemaCollectionTests"

COLLECT = "src/Dsh.Boot.AppBoot/ConfigSchemaCollection.cs"
GROUP = "src/Dsh.Loader/Group.cs"
TREE = "src/Dsh.Config/EntryFileTree.cs"

WATCHED = [COLLECT, GROUP, TREE]

IN_FLIGHT = ""

MUTATIONS = [
    (
        "M1 组行认出来却不往下走",
        COLLECT,
        [("""                            case TreeCarrier.Group:
                                tree = ConfigSchemaTree.Group;
                                descend = !Dormant(row);""",
          """                            case TreeCarrier.Group:
                                tree = ConfigSchemaTree.Group;
                                descend = false;""")],
        ["WalksNativeGroupsButNotOrdinaryConfigArrays"],
    ),
    (
        "M2 组的子行基址重置成根",
        COLLECT,
        [('await WalkAsync(EntryList(row.Config), baseDirectory, path + "/config", cancellationToken)',
          'await WalkAsync(EntryList(row.Config), _rootDirectory, path + "/config", cancellationToken)')],
        ["KeepsGroupChildrenOnTheIncludingFilesBaseDirectory"],
    ),
    (
        "M3 组的段名写成 /children",
        COLLECT,
        [('EntryList(row.Config), baseDirectory, path + "/config", cancellationToken)',
          'EntryList(row.Config), baseDirectory, path + "/children", cancellationToken)')],
        ["NamesIncludeChildrenUnderIncludeAndGroupChildrenUnderConfig"],
    ),
    (
        "M4 include 的段名写成 /config",
        COLLECT,
        [('children, childDirectory, path + "/include", cancellationToken),',
          'children, childDirectory, path + "/config", cancellationToken),')],
        ["NamesIncludeChildrenUnderIncludeAndGroupChildrenUnderConfig"],
    ),
    (
        "M5 Dormant 把条件写反",
        COLLECT,
        [("            row.Config is null\n", "            row.Config is not null\n")],
        ["RecordsDormantCarriersAsChildlessTreesAndNamesTheMissingConfigOtherwise"],
    ),
    (
        "M6 Dormant 不看 group 强制",
        COLLECT,
        [("""            row.Config is null
            && row.Group is not true
            && (row.Disabled is true || row.DisabledExpression is not null);""",
          """            row.Config is null
            && (row.Disabled is true || row.DisabledExpression is not null);""")],
        ["RecordsDormantCarriersAsChildlessTreesAndNamesTheMissingConfigOtherwise"],
    ),
    (
        "M7 Dormant 不认 disabled 表达式",
        COLLECT,
        [("&& (row.Disabled is true || row.DisabledExpression is not null);",
          "&& row.Disabled is true;")],
        ["RecordsDormantCarriersAsChildlessTreesAndNamesTheMissingConfigOtherwise"],
    ),
    (
        "M8 Dormant 不认 disabled true",
        COLLECT,
        [("&& (row.Disabled is true || row.DisabledExpression is not null);",
          "&& row.DisabledExpression is not null;")],
        ["RecordsDormantCarriersAsChildlessTreesAndNamesTheMissingConfigOtherwise"],
    ),
    (
        "M9 没声明 Config 记成 error",
        COLLECT,
        [("""                    if (plugin.Config is null)
                    {
                        status = ConfigSchemaEntryStatus.Absent;""",
          """                    if (plugin.Config is null)
                    {
                        status = ConfigSchemaEntryStatus.Error;""")],
        ["DistinguishesAbsentUnsupportedAndFailedDeclarations"],
    ),
    (
        "M10 非原生 schema 记成 schema",
        COLLECT,
        [("""                        status = ConfigSchemaEntryStatus.Unsupported;""",
          """                        status = ConfigSchemaEntryStatus.Schema;""")],
        ["DistinguishesAbsentUnsupportedAndFailedDeclarations"],
    ),
    (
        "M11 非原生的那句话改了",
        COLLECT,
        [('private const string NotNativeMessage = "Config is not a native Schemastery schema";',
          'private const string NotNativeMessage = "Config is not a native schema";')],
        ["DistinguishesAbsentUnsupportedAndFailedDeclarations"],
    ),
    (
        "M12 载体失败顺手改 status",
        COLLECT,
        [("""                    catch (Exception error)
                    {
                        Report(ConfigSchemaDiagnosticLevel.Error, path, error.Message);
                    }
                }

                var entry = new ConfigSchemaEntry""",
          """                    catch (Exception error)
                    {
                        status = ConfigSchemaEntryStatus.Error;
                        Report(ConfigSchemaDiagnosticLevel.Error, path, error.Message);
                    }
                }

                var entry = new ConfigSchemaEntry""")],
        ["ReportsUnrecognizedCarriersInsteadOfOmittingTheirChildren"],
    ),
    (
        "M13 认不出的载体不再抛",
        COLLECT,
        [("""                            case TreeCarrier.Unrecognized:
                                throw new FormatException(UnrecognizedCarrierMessage);""",
          """                            case TreeCarrier.Unrecognized:
                                break;""")],
        ["ReportsUnrecognizedCarriersInsteadOfOmittingTheirChildren"],
    ),
    (
        "M14 空名字写进文档",
        COLLECT,
        [("Name = row.Name.Length > 0 ? row.Name : null,", "Name = row.Name,")],
        ["DistinguishesAbsentUnsupportedAndFailedDeclarations"],
    ),
    (
        "M15 缺 id 写成空串",
        COLLECT,
        [("                    Id = row.Id,", "                    Id = row.Id ?? string.Empty,")],
        ["KeepsAnonymousRepeatedDisabledAndConditionalRows"],
    ),
    (
        "M16 行→条目那张表不收",
        COLLECT,
        [("                _byOptions[row] = entry;\n", "")],
        ["UsesTheLastRootTreeIdAndKeepsIncludeLocalIdsOutOfTheIndex"],
    ),
    (
        "M17 索引不删读不到的 id",
        COLLECT,
        [("                        _ = _targets.Remove(id);",
          "                        _ = _targets.ContainsKey(id);")],
        ["DropsTheIndexForAnIdOwnedByARowThatWasNeverWalked"],
    ),
    (
        "M18 行→条目按值认",
        COLLECT,
        [("            new(ReferenceEqualityComparer.Instance);", "            new();")],
        ["DropsTheIndexForAnIdOwnedByARowThatWasNeverWalked"],
    ),
    (
        "M19 索引不进组",
        COLLECT,
        [("                    IndexTargets(children);", "                    _ = children;")],
        ["DropsTheIndexForAnIdOwnedByARowThatWasNeverWalked"],
    ),
    (
        "M20 索引先到先得",
        COLLECT,
        [("                        _targets[id] = entry;", "                        _targets.TryAdd(id, entry);")],
        ["UsesTheLastRootTreeIdAndKeepsIncludeLocalIdsOutOfTheIndex"],
    ),
    (
        "M21 诊断列表别名调用方那个",
        COLLECT,
        [("            _diagnostics = [.. initialDiagnostics];",
          "            _diagnostics = initialDiagnostics as List<ConfigSchemaDiagnostic> ?? [.. initialDiagnostics];")],
        ["CopiesCallerDiagnosticsInsteadOfAppendingToTheirList"],
    ),
    (
        "M22 子行的失败被吞掉",
        COLLECT,
        [("""                catch (Exception error)
                {
                    Report(ConfigSchemaDiagnosticLevel.Error, path, error.Message);
                }
            }
        }""",
          """                catch (Exception)
                {
                }
            }
        }""")],
        ["KeepsSiblingRowsWhenAnIncludeFails"],
    ),
    (
        "M23 Group.Define 丢载体标记",
        GROUP,
        [("public static Plugin Define() => new(Create, PluginName) { Carrier = TreeCarrier.Group };",
          "public static Plugin Define() => new(Create, PluginName);")],
        ["WalksNativeGroupsButNotOrdinaryConfigArrays"],
    ),
    (
        "M24 EntryFileTree.Define 丢载体标记",
        TREE,
        [("            Carrier = TreeCarrier.Include,\n", "")],
        ["NamesIncludeChildrenUnderIncludeAndGroupChildrenUnderConfig"],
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
