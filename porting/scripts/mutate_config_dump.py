"""§138 的变异测试（`ConfigDump` ＋ `PatchWarning` ＋ `EntryDocument` 的组子行递归）。

模板照 §135–§137 那三份，四条硬要求原样保留：

  1. 先建 pristine 并**校验基线全绿**；
  2. 还原用**整文件复制**＋ `os.utime`（`copy2` 保留旧 mtime → 跳过编译 → 假绿）；
  3. 片段出现次数 ≠ 1 记 INVALID；
  4. `timeout` ＋ 单实例锁（kill 子进程 ≠ kill 脚本）。

十五条各打一条通道：

  M1  "前 k 层**拍平后一次**应用" → 逐层叠加（第二层就能打到真启动永远不会挂载的子行）
  M2  规范形式必须**深到 config 里面**（否则"只改了 config"的行被判成没改）
  M3  规范形式必须是**值**而不是**身份**（否则"值没变"的行被判成改过，注释上多假来源）
  M4  基础段的标签是**文件名**，不是全路径
  M5  追加行的来源是**插入它的那一层**，不是基础文件
  M6  每层只报**新增尾巴**里的告警（不是从头再报一遍）
  M7  段与段之间只有一个换行（上游 `yaml.dump(...).trimEnd()`）
  M8  空配置也以换行结尾
  M9  同源同补丁的**连续行合并**成一段
  M10 读失败的前缀是 `failed to read config`
  M11 顶层非数组的尾巴是 `must be a top-level YAML array of entries`
  M12 告警参数**带引号**（`%C` 的渲染是 `JSON.stringify`）
  M13 控制字符的 `\\u` 转义是**小写**十六进制
  M14 写回时组的子行**递归成行**（否则写进文件的是 `EntryOptions { ... }` 垃圾）
  M15 读入时组的子行**递归成行**（否则按 id 打子行静默不命中）

两条刻意的取舍：

  - **M13 的片段里有反斜杠**，全部用 raw string 写，一处也懒得拼——上一轮把 `\\n` 写成
    `\n` 时，片段永远匹配不上（幸而记 INVALID，没变成假绿）。
  - **M3 不改成"用 record 相等"**：那要顺带改三个地方（`previous` 的类型、两处赋值），
    还会让 `Canonical`/`CanonicalRows` 变成没人调用的私有方法。这里改成往规范形式里
    掺一个**身份**进去，打的是同一条通道（"值没变"必须判成没变），一处替换就够。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
CONFIG = REPO / "src" / "Dsh.Config"
TEST = REPO / "test" / "Dsh.Config.Tests" / "Dsh.Config.Tests.csproj"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-config-dump-pristine")
LOCK = PRISTINE.parent / "mut-config-dump.lock"

DUMP = "ConfigDump.cs"
PATCH = "PatchOptions.cs"
DOC = "EntryDocument.cs"

CANONICAL_OLD = (
    "    private static string Canonical(EntryOptions row) =>\n"
    "        YamlConfig.Dump(EntryDocument.Format([row]));\n"
)

MUTATIONS = [
    (
        "M1 逐层叠加而不是拍平后一次应用",
        DUMP,
        "            composed = EntryPatcher.Apply(baseRows, Flatten(layers, count), warnings.Add);\n",
        "            composed = EntryPatcher.Apply(composed, layer.Patches, warnings.Add);\n",
        ["ComposesAllLayersAsOneFlattenedPatchListExactlyLikeBoot"],
    ),
    (
        "M2 规范形式漏掉 config 内容",
        DUMP,
        CANONICAL_OLD,
        "    private static string Canonical(EntryOptions row) =>\n"
        "        YamlConfig.Dump(EntryDocument.Format([row with { Config = null }]));\n",
        [
            "ComposesOverlayLayersInOrderPrintsExpressionsVerbatimAndLabelsEachSection",
            "ComposesAllLayersAsOneFlattenedPatchListExactlyLikeBoot",
        ],
    ),
    (
        "M3 规范形式里掺进身份（值没变被判成改过）",
        DUMP,
        CANONICAL_OLD,
        "    private static string Canonical(EntryOptions row) =>\n"
        "        YamlConfig.Dump(EntryDocument.Format([row]))\n"
        "            + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(row)\n"
        "                .ToString(System.Globalization.CultureInfo.InvariantCulture);\n",
        [
            "ALayerThatChangesNothingLeavesTheOriginCommentUnchanged",
            "ComposesOverlayLayersInOrderPrintsExpressionsVerbatimAndLabelsEachSection",
        ],
    ),
    (
        "M4 基础段标签用全路径",
        DUMP,
        "        var baseLabel = Path.GetFileName(absoluteConfigPath);\n",
        "        var baseLabel = absoluteConfigPath;\n",
        ["ComposesOverlayLayersInOrderPrintsExpressionsVerbatimAndLabelsEachSection"],
    ),
    (
        "M5 追加行的来源记成基础文件",
        DUMP,
        "                    origins.Add(new Origin(layer.Label));\n",
        "                    origins.Add(new Origin(baseLabel));\n",
        ["ComposesOverlayLayersInOrderPrintsExpressionsVerbatimAndLabelsEachSection"],
    ),
    (
        "M6 告警不从新增尾巴处切",
        DUMP,
        "            for (var index = previousWarningCount; index < warnings.Count; index++)\n",
        "            for (var index = 0; index < warnings.Count; index++)\n",
        ["AttributesEachSkippedPatchToTheLayerThatAddedItAndReportsItOnce"],
    ),
    (
        "M7 每段尾部不 trim",
        DUMP,
        "            lines.Add(YamlConfig.Dump(EntryDocument.Format(group)).TrimEnd());\n",
        "            lines.Add(YamlConfig.Dump(EntryDocument.Format(group)));\n",
        ["ComposesOverlayLayersInOrderPrintsExpressionsVerbatimAndLabelsEachSection"],
    ),
    (
        "M8 结尾不留换行",
        DUMP,
        '        return string.Join("\\n", lines) + "\\n";\n',
        '        return string.Join("\\n", lines);\n',
        ["EmitsOneTrailingNewlineEvenWhenThereAreNoRows"],
    ),
    (
        "M9 每行各自成段（不合并同源连续行）",
        DUMP,
        "            if (!string.Equals(label, currentLabel, StringComparison.Ordinal))\n",
        "            if (label.Length >= 0)\n",
        [
            "GroupsContiguousRowsWithTheSameOriginAndPatchesUnderOneSeparator",
            "ComposesOverlayLayersInOrderPrintsExpressionsVerbatimAndLabelsEachSection",
        ],
    ),
    (
        "M10 读失败的措辞变了",
        DUMP,
        '                $"{binName}: failed to read config {absoluteConfigPath}: {error.Message}", error);\n',
        '                $"{binName}: failed to load config {absoluteConfigPath}: {error.Message}", error);\n',
        ["FailsLoudOnAMissingUnparsableOrNonArrayBaseConfig"],
    ),
    (
        "M11 顶层非数组的尾巴少了几个词",
        DUMP,
        '                $"{binName}: config {absoluteConfigPath} must be a top-level YAML array of entries");\n',
        '                $"{binName}: config {absoluteConfigPath} must be a YAML array of entries");\n',
        ["FailsLoudOnAMissingUnparsableOrNonArrayBaseConfig"],
    ),
    (
        "M12 告警参数不带引号（§138 的病根本身）",
        PATCH,
        '        PatchWarningKind.OverrideTargetMissing => $"patch: entry {Quote(Id)} not found",\n',
        '        PatchWarningKind.OverrideTargetMissing => $"patch: entry {Id} not found",\n',
        [
            "PatchWarning_ShouldRenderLikeUpstream",
            "ReportsAPatchWhoseTargetRowIsAbsentThroughWarnWithItsLayerLabel",
        ],
    ),
    (
        "M13 控制字符的十六进制改成大写",
        PATCH,
        '                        builder.Append("\\\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));\n',
        '                        builder.Append("\\\\u").Append(((int)character).ToString("X4", CultureInfo.InvariantCulture));\n',
        ["PatchWarning_ShouldRenderLikeUpstream"],
    ),
    (
        "M14 写回时不递归组子行",
        DOC,
        "            IReadOnlyList<EntryOptions> children => Format(children),\n",
        "            IReadOnlyList<EntryOptions> children => children,\n",
        ["ComposesAllLayersAsOneFlattenedPatchListExactlyLikeBoot"],
    ),
    (
        "M15 读入时不递归组子行",
        DOC,
        "            config = group == true && rawConfig is IReadOnlyList<object?> children\n"
        "                ? ParseRows(children, path)\n"
        "                : rawConfig;\n",
        "            config = rawConfig;\n",
        [
            "ComposesAllLayersAsOneFlattenedPatchListExactlyLikeBoot",
            "Format_ThenParse_ShouldRoundTrip",
        ],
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
        # 挂住既不是红也不是绿。⚠️ xunit v3 的测试工程本身就是可执行文件
        # （`Dsh.Config.Tests.exe`），只杀 testhost 会留下锁着 `Dsh.Config.dll` 的进程。
        for image in ("Dsh.Config.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        return 124, f"<timeout after {timeout}s>"
    return done.returncode, (done.stdout or "") + (done.stderr or "")


def pairs_of(old, new):
    olds = old if isinstance(old, tuple) else (old,)
    news = new if isinstance(new, tuple) else (new,)
    if len(olds) != len(news):
        raise SystemExit("mutation has mismatched edit counts")
    return list(zip(olds, news))


def snapshot():
    if PRISTINE.exists():
        for path in PRISTINE.glob("*.cs"):
            target = CONFIG / path.name
            if target.exists():
                shutil.copyfile(path, target)
                os.utime(target, None)
    else:
        PRISTINE.mkdir(parents=True)
    for path in CONFIG.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.glob("*.cs"):
        target = CONFIG / path.name
        shutil.copyfile(path, target)
        os.utime(target, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.startswith("失败 ") and "Dsh.Config.Tests" in stripped:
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
    for image in ("Dsh.Config.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    code, out = run(["dotnet", "build", str(TEST), "--nologo"])
    if code != 0 or "error" in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run(["dotnet", "test", str(TEST), "--no-build", "--nologo"])
    base = summary(out)
    print(f"BASELINE TEST: {base}", flush=True)
    match = re.search(r"失败:\s*(\d+)", base)
    if code != 0 or match is None or int(match.group(1)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        return 4

    verdicts = []
    for label, filename, old, new, expected in MUTATIONS:
        restore()
        target = CONFIG / filename
        text = target.read_text(encoding="utf-8")

        edits = pairs_of(old, new)
        counts = [text.count(o) for o, _ in edits]
        if any(c != 1 for c in counts):
            print(f"{label}: INVALID -- fragment occurs {counts} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        mutated = text
        for one_old, one_new in edits:
            mutated = mutated.replace(one_old, one_new, 1)
        target.write_text(mutated, encoding="utf-8")

        code, out = run(["dotnet", "build", str(TEST), "--nologo"])
        if code != 0 or "error" in out:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run(["dotnet", "test", str(TEST), "--no-build", "--nologo"], timeout=240)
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
    code, out = run(["dotnet", "build", str(TEST), "--nologo"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = run(["dotnet", "test", str(TEST), "--no-build", "--nologo"])
    print(f"RESTORE TEST: {summary(out)}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
