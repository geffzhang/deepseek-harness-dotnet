"""§139 的变异测试（`src/Dsh.Config`：`PatchDocument` ＋ `YamlConfig` 的空 `!!js` 规则）。

模板照 §135–§138 那四份，四条硬要求原样保留：pristine 且**校验基线全绿**、还原用整文件复制
＋ `utime`、片段次数≠1 记 `INVALID`、`timeout` ＋ 单实例锁。

十七条各打一条通道：

  M1  可选层把"文件不存在"读成错误（"没有这一层"这一侧断了）
  M2  可选层把**任何**读失败都读成"没有这一层"（同名的目录被静默跳过）
  M3  覆盖层把"文件不存在"读成"没有这一层"（调用方点了名却不算错）
  M4  YAML 解析失败不再带 `<bin>: failed to parse <label> <file>:` 前缀
  M5  顶层非数组的尾巴少了 `loader patch` 两个词
  M6  条目错位的序号差一（错一位就指错条目）
  M7  锚定基准用当前工作目录而不是补丁文件目录
  M8  `../` 不再被当成要锚定的写法
  M9  反斜杠相对写法也被锚定（上游判的是字符串前缀 `./`）
  M10 用 `Path.IsPathRooted` 代替 Node 的 `isAbsolute`（`C:foo` 被误判成绝对）
  M11 不再递归锚定组的子行
  M12 补丁自己的 `name` 也被锚定（断言名被改坏）
  M13 空 `!!js` 的规则丢掉 Style 判断（`!!js ""` 也被判成"没正文"）
  M14 空 `!!js` 的规则整个删掉
  M15 `disabled` 的两副面孔又合并（表达式型同时宣称"清空布尔"）
  M16 `insert` 不是列表时静默当成没有
  M17 认不出的键改成报错（丢掉 `C061` 的取舍）

三处刻意的取舍：

  - **M9/M13 的片段里有反斜杠与引号**，一律用 raw string 写，免得 `\\` 数错。
  - **不给"`Resolve` 是否规范化"写变异**：`new Uri(...)` 自己就会压掉 `.`/`..` 段，
    所以把 `Path.GetFullPath` 删掉之后 URL 一模一样——那会是**一个红不了的变异**，
    而红不了并不说明代码没问题，只说明这条判据读的东西不在那一层。
  - **M2 用的是"`missingIsEmpty` 时吞掉一切"**，不是"把 IOException 塞进 ENOENT 那个 catch"：
    后者在 Windows 上不会命中（同名目录抛的是 `UnauthorizedAccessException`），
    于是变异会绿，而我会误以为"这条判据没牙齿"。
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
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-patch-document-pristine")
LOCK = PRISTINE.parent / "mut-patch-document.lock"

DOC = "PatchDocument.cs"
YAML = "YamlConfig.cs"

MUTATIONS = [
    (
        "M1 可选层把缺席读成错误",
        DOC,
        "        var content = Read(binName, file, PatchesLabel, missingIsEmpty: true);\n",
        "        var content = Read(binName, file, PatchesLabel, missingIsEmpty: false);\n",
        ["ReturnsNullWhenNoUserPatchFileExists"],
    ),
    (
        "M2 可选层吞掉一切读失败",
        DOC,
        "        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)\n",
        "        catch (Exception error) when (missingIsEmpty)\n",
        ["FailsLoudOnAnUnreadableFileBecauseAPresentLayerIsNeverSkipped"],
    ),
    (
        "M3 覆盖层把缺席读成没有这一层",
        DOC,
        "        var content = Read(binName, file, OverlayLabel, missingIsEmpty: false);\n",
        "        var content = Read(binName, file, OverlayLabel, missingIsEmpty: true);\n",
        ["LoadOverlayNamesItselfInDiagnosticsAndRejectsAMissingFile"],
    ),
    (
        "M4 解析失败丢掉前缀",
        DOC,
        '            throw new FormatException($"{binName}: failed to parse {label} {file}: {error.Message}", error);\n',
        "            throw new FormatException(error.Message, error);\n",
        ["FailsLoudOnUnparsableYamlAndOnAJsTagWithNoExpressionBody"],
    ),
    (
        "M5 非数组的尾巴少了两个字",
        DOC,
        '                $"{binName}: {label} {file} must be a top-level YAML array of loader patch entries");\n',
        '                $"{binName}: {label} {file} must be a top-level YAML array of entries");\n',
        [
            "FailsLoudWhenTheFileIsNotATopLevelArrayOrAnEntryIsNotAnObject",
            "LoadOverlayNamesItselfInDiagnosticsAndRejectsAMissingFile",
        ],
    ),
    (
        "M6 条目序号差一",
        DOC,
        '                $"{binName}: {label} entry {index + 1} in {file} must be a mapping (a loader patch entry)");\n',
        '                $"{binName}: {label} entry {index} in {file} must be a mapping (a loader patch entry)");\n',
        ["FailsLoudWhenTheFileIsNotATopLevelArrayOrAnEntryIsNotAnObject"],
    ),
    (
        "M7 锚定基准用当前目录",
        DOC,
        "        var baseDir = Path.GetDirectoryName(Path.GetFullPath(file)) ?? Directory.GetCurrentDirectory();\n"
        "        var patches = new List<PatchOptions>(rows.Count);\n",
        "        var baseDir = Directory.GetCurrentDirectory();\n"
        "        var patches = new List<PatchOptions>(rows.Count);\n",
        [
            "AnchorsInsertedRelativePluginsToThePatchFileAndKeepsAssertionNamesLiteral",
            "LoadsAbsolutePluginPathsFromPatchFilesAsFileUrls",
        ],
    ),
    (
        "M8 `../` 不再锚定",
        DOC,
        '        || name.StartsWith("./", StringComparison.Ordinal)\n'
        '        || name.StartsWith("../", StringComparison.Ordinal);\n',
        '        || name.StartsWith("./", StringComparison.Ordinal);\n',
        ["AnchorsInsertedRelativePluginsToThePatchFileAndKeepsAssertionNamesLiteral"],
    ),
    (
        "M9 反斜杠相对写法也锚定",
        DOC,
        '        || name.StartsWith("../", StringComparison.Ordinal);\n',
        '        || name.StartsWith("../", StringComparison.Ordinal)\n'
        r'        || name.StartsWith(".\\", StringComparison.Ordinal);' + "\n",
        ["LeavesABackslashRelativeNameLiteralBecauseThePrefixIsForwardSlashOnly"],
    ),
    (
        "M10 用 Path.IsPathRooted 代替 Node 的 isAbsolute",
        DOC,
        "        if (name.Length == 0) return false;\n"
        "\n"
        "        if (OperatingSystem.IsWindows())\n"
        "        {\n"
        "            return name[0] is '/' or '\\\\'\n"
        "                || (name.Length >= 3\n"
        "                    && char.IsAsciiLetter(name[0])\n"
        "                    && name[1] == ':'\n"
        "                    && name[2] is '/' or '\\\\');\n"
        "        }\n"
        "\n"
        "        return name[0] == '/';\n",
        "        return Path.IsPathRooted(name);\n",
        ["TreatsADriveRelativeNameAsLiteralBecauseNodeDoes"],
    ),
    (
        "M11 不递归锚定组子行",
        DOC,
        "        if (entry.IsGroup && entry.Config is IReadOnlyList<EntryOptions> children)\n",
        "        if (entry.Group is null && entry.IsGroup && entry.Config is IReadOnlyList<EntryOptions> children)\n",
        ["LoadsAbsolutePluginPathsFromPatchFilesAsFileUrls"],
    ),
    (
        "M12 补丁自己的 name 也被锚定",
        DOC,
        "        var name = EntryDocument.OptionalString(map, NameKey);\n",
        "        var name = EntryDocument.OptionalString(map, NameKey) is { Length: > 0 } rawName"
        " && NeedsAnchoring(rawName)\n"
        "            ? ToFileUrl(Resolve(baseDir, rawName))\n"
        "            : EntryDocument.OptionalString(map, NameKey);\n",
        ["LoadsAbsolutePluginPathsFromPatchFilesAsFileUrls"],
    ),
    (
        "M13 空 !!js 规则丢掉 Style 判断",
        YAML,
        "            if (scalar.Value.Length == 0 && scalar.Style == ScalarStyle.Plain)\n",
        "            if (scalar.Value.Length == 0)\n",
        ["FailsLoudOnUnparsableYamlAndOnAJsTagWithNoExpressionBody"],
    ),
    (
        "M14 空 !!js 规则整个删掉",
        YAML,
        "            if (scalar.Value.Length == 0 && scalar.Style == ScalarStyle.Plain)\n"
        "            {\n"
        '                throw new FormatException("!!js requires an expression body");\n'
        "            }\n"
        "\n",
        "",
        ["FailsLoudOnUnparsableYamlAndOnAJsTagWithNoExpressionBody"],
    ),
    (
        "M15 disabled 的两副面孔合并",
        DOC,
        "            overrides = expression is null\n"
        "                ? overrides with { Disabled = Optional<bool?>.Of(disabled) }\n"
        "                : overrides with { DisabledExpression = Optional<string?>.Of(expression) };\n",
        "            overrides = overrides with\n"
        "            {\n"
        "                Disabled = Optional<bool?>.Of(disabled),\n"
        "                DisabledExpression = Optional<string?>.Of(expression),\n"
        "            };\n",
        ["ReadsDisabledAsEitherABooleanOrAnExpression"],
    ),
    (
        "M16 insert 不是列表时静默跳过",
        DOC,
        "                throw new FormatException(\n"
        '                    $"{binName}: {label} entry {index + 1} in {file} has an insert that is not a list of loader entries");\n',
        "                return new PatchOptions { Id = id, Name = name, Overrides = new EntryOptionsPatch() };\n",
        ["RejectsAnInsertThatIsNotAList"],
    ),
    (
        "M17 认不出的键改成报错",
        DOC,
        "        return new PatchOptions\n"
        "        {\n"
        "            Id = id,\n",
        "        foreach (var key in map.Keys)\n"
        "        {\n"
        "            if (key is not (IdKey or NameKey or InsertKey or ConfigKey or GroupKey or DisabledKey\n"
        "                or InjectKey or IsolateKey or InterceptKey))\n"
        "            {\n"
        "                throw new FormatException($\"{binName}: {label} entry {index + 1} in {file} has an unknown key '{key}'\");\n"
        "            }\n"
        "        }\n"
        "\n"
        "        return new PatchOptions\n"
        "        {\n"
        "            Id = id,\n",
        ["DropsKeysThisLayerDoesNotKnowInsteadOfRejectingTheFile"],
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
