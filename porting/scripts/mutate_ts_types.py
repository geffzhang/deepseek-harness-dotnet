"""§193 的变异测试（B3.6d：`ts-types.ts`，PTC 的 TypeScript SDK 投影）。

模板照 §192 那份（`mutate_author_schema.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。**基线绿了才拍快照**
（§185 记的：被 SIGTERM 打断时 `finally` 不跑，先拍快照会把脏源码写进 pristine）。

一片一条通道（`Dsh.Tools.Tests`），动的是 `src/Dsh.Tools/TsTypes.cs` 一个文件。

  M1  数组元素不加括号（联合做元素不括起来）
  M2  对象永远加 `& Record<string, JsonValue>`（闭合判定失效）
  M3  空对象恒给开放记录（`never` 分支消失）
  M4  `integer` 的宽类型给 `integer`
  M5  `const` 不渲染（只剩宽类型）
  M6  `?` 反向（必填标问号、可选不标）
  M7  属性 JSDoc 缩进少一级
  M8  不逃逸注释闭合符
  M9  描述不折叠空白
  M10 `oneOf` 分隔符不带空格
  M11 键名恒裸写（不判标识符）
  M12 标识符判定把 `$` 排除
  M13 排序改成 `List.Sort`（不稳定排序）
  M14 排序整段去掉（按入参序）
  M15 参数渲染不取 `.Raw`（把断言句柄喂给渲染器）
  M16 输出 map 拿参数的 schema
  M17 空工具集也插空行
  M18 `ToolCallError` 少声明 `toolName`
  M19 `ToolName` 用 `keyof ToolArgsMap`
  M20 数组无 `items` 时给 `JsonValue` 而不是 `JsonValue[]`
  M21 闭合判定退化成"只看在场"
  M22 无 `type` 的注解 schema 给 `unknown`
  M23 `Pad` 一级一格
  M24 `bash` 例子不核对参数的 const/enum/类型
  M25 `bash` 例子不核对"有没有别的必填名"
  M26 `needsDescription` 恒假
  M27 REPL 的 outputInstruction 与函数体相同
  M28 REPL 的 programDescription 与函数体相同
  M29 联合多一支（**预期 BUILD-FAILED**）

⚠️ **M29 是"预期编译失败"，不是事故。** 往 `DocumentPart` 的联合里加一支
（`FrameKind`）而 `Switch` 表达式没有对应臂 ⇒ `CS8509`。它证明的正是 §190／§193 想要的东西：
**漏一支在联合上是编译错误**（抽象记录层次上只是一次静默跳过）。同族的先例是 §187 的
`CS9385` 与 §192 的 `M28`。**这一格不计入"红"账**。

⚠️ **M13 是唯一一格"赌算法"的变异。** 它把 `OrderBy`（稳定）换成 `List.Sort`（不稳定），
而 `List.Sort` 在 **≤16 个元素**时走插入排序、**恰好**稳定。判据用 20 条同名工具把规模推过
16 这一格——但"20 条一定翻车"仍然是对内省排序实现细节的假设，不是语言保证。若这一格实测
**GREEN**，如实记绿：那说明判据的牙齿依赖算法细节（同族先例是 §188 记的"判据里的'还没'
必须由夹具提供"）。

⚠️ 故意**不写**的两条：
  · 深度 5,000 那条没有对应变异——把显式栈改成递归等于重写走法，而递归的失败形态是
    **测试宿主整个消失**（.NET 栈溢出不可捕获）。同 §192 的处理。
  · `JsonSchemaToTs` 入口那个 `catch (Exception)` 没有对应变异：把它改成只接 `JsonSchemaError`
    在正常输入下**结论不变**（畸形的树都是走守卫抛的 `JsonSchemaError`），于是它是一条
    哑变异。这一条的价值由判据 3 的"正对照"承担（"没抛"与"返回 unknown"分开判）。

⚠️ **M15 第一轮抓出这条判据的一个空洞，而且它当场就在那里绿着。**
`DeclaresEveryToolInLexicographicOrder…` 当时对参数面只有一句 `text.IndexOf("bash: {") > 0`，
可是 **bash 的输出本身就是对象** ⇒ `ToolOutputMap` 里也有 `bash: {` 这两个词，于是"参数渲染
不取 `.Raw`（每个工具的参数都退化成 `unknown`）"在这条断言下**看不见**。落到的是
`DegradesOneUnsupported…`（它单独判参数面）与 `CollapsesADescription…`（属性上的 JSDoc 没了）。
处置是**补判据**而不是改期望：`DeclaresEvery…` 加一条只可能由 `ToolArgsMap` 产出的整行断言
（`  bash: {\n    command: string;\n    description: string;\n  } & Record<string, JsonValue>;`）
＋ 一条 `DoesNotContain("  bash: unknown;")`，之后 M15 才在这条上红。
同族先例：§192 的 M15（`AllowRequired: false` 没人看着）。**"判据名字里那件事"复发的第三例。**

⚠️ **三条预期是写宽/写窄的，实测按实际命中回填**（不改实现、只改这张表）：
M2 原预期含 `RendersObjects…`（那份夹具的对象全是开放的 ⇒ 加后缀的变化看不见）；
M7 原预期含 `Collapses…`（它判的是 JSDoc 的**内容**，不是缩进）；
M4／M6／M23 原预期写窄了（`integer` 的宽类型、问号、缩进在别的夹具里也被读到）。
**`expected-hit` 与实跑 `failed=` 对不上时，先问"是不是这条判据根本读不到那一层"。**

实测见脚本末尾的 VERDICT TABLE。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {
    "tools": REPO / "src" / "Dsh.Tools",
}
TEST = REPO / "test" / "Dsh.Tools.Tests" / "Dsh.Tools.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.Tools.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-tstypes-pristine"
LOCK = PRISTINE.parent / "mut-tstypes.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-tstypes-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

SOURCE = "TsTypes.cs"

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
TABLES = "MapsEveryUnifiedSchemaConstruct"
NESTED = "RendersObjectsWithRequiredOptionalKeysNestedShapesAndPerPropertyDocs"
TOTAL = "IsTotalUnsupportedOrHostileConstructsDegradeToUnknownAndNeverThrow"
ESCAPE = "EscapesACommentCloserInsideADescriptionSoTheGeneratedJsDocCannotEndEarly"
DEEP = "RendersDeeplyNestedUnionsWithoutUsingTheCallStack"
DECLARE = "DeclaresEveryToolInLexicographicOrderWithQuotedKeysForExoticNames"
PROGRAM_FIRST = "ListsTheProgramBeforeItsDescription"
BINDINGS = "KeepsGeneratedBindingsInsideARunCodeProgram"
REPL = "KeepsReplOutputSyntaxDistinctFromFunctionBodies"
BASH = "OnlyShowsABashExampleAcceptedByTheDeclaredBinding"
RETURNED = "UsesAReturnedResultInFunctionBodyMode"
DETERMINISTIC = "IsDeterministicSameToolSetByteIdenticalTextRegardlessOfInputOrder"
EMPTY = "RendersAnEmptyDeclarationForAnEmptyToolSet"
KEYS = "RendersKeysBareOnlyWhenTheyAreRealIdentifiers"
STABLE = "KeepsEqualNamesInArgumentOrderBecauseTheSortIsStable"
COLLAPSE = "CollapsesADescriptionToOneLineBeforeEscapingTheCommentCloser"
DEGRADE = "DegradesOneUnsupportedToolInsteadOfThrowingTheWholeSection"

MUTATIONS = [
    (
        "M1 数组元素不加括号",
        [(SOURCE,
          'Finish(item.ContainsUnionOrIntersection ? Doc("(", item, ")[]") : Doc(item, "[]"));',
          'Finish(Doc(item, "[]"));')],
        [TABLES],
    ),
    (
        "M2 对象永远加开放记录后缀",
        [(SOURCE,
          "        return IsClosedObject(frame.Node) ? declared : Doc(declared, OpenRecordSuffix);",
          "        return Doc(declared, OpenRecordSuffix);")],
        [TABLES],
    ),
    (
        "M3 空对象恒给开放记录",
        [(SOURCE,
          "                        Finish(Doc(open ? OpenRecord : ClosedRecord));",
          "                        Finish(Doc(open ? OpenRecord : OpenRecord));")],
        [TABLES],
    ),
    (
        "M4 integer 的宽类型给 integer",
        [(SOURCE,
          "        var broad = typeName == JsonSchemaTypes.Integer ? \"number\" : typeName;",
          "        var broad = typeName;")],
        [TABLES, DECLARE, DEGRADE],
    ),
    (
        "M5 const 不渲染",
        [(SOURCE,
          """        if (node.TryRead("const", out var constant))
        {
            return JsonSchemaGuard.RenderJsonScalar(constant);
        }

""",
          "")],
        [TABLES],
    ),
    (
        "M6 问号反向",
        [(SOURCE,
          '{(required.Contains(name) ? string.Empty : "?")}: ");',
          '{(required.Contains(name) ? "?" : string.Empty)}: ");')],
        [TABLES, NESTED, DECLARE, DEGRADE],
    ),
    (
        "M7 属性 JSDoc 缩进少一级",
        [(SOURCE,
          "            foreach (var line in DocLines(description, frame.Indent + 1))",
          "            foreach (var line in DocLines(description, frame.Indent))")],
        [NESTED],
    ),
    (
        "M8 不逃逸注释闭合符",
        [(SOURCE,
          'return [$"{Pad(indent)}/** {CollapseWhitespace(text).Replace("*/", "*\\\\/", StringComparison.Ordinal)} */"];',
          'return [$"{Pad(indent)}/** {CollapseWhitespace(text)} */"];')],
        [ESCAPE, COLLAPSE],
    ),
    (
        "M9 描述不折叠空白",
        [(SOURCE,
          'return [$"{Pad(indent)}/** {CollapseWhitespace(text).Replace(',
          'return [$"{Pad(indent)}/** {text.Replace(')],
        [COLLAPSE],
    ),
    (
        "M10 oneOf 分隔符不带空格",
        [(SOURCE, '                            parts.Add(" | ");',
          '                            parts.Add("|");')],
        [TABLES, DEEP],
    ),
    (
        "M11 键名恒裸写",
        [(SOURCE,
          "    private static string RenderKey(string name) => IsBareIdentifier(name) ? name : JsText.Quote(name);",
          "    private static string RenderKey(string name) => name;")],
        [KEYS, DECLARE],
    ),
    (
        "M12 标识符判定把 $ 排除",
        [(SOURCE,
          "        c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_' or '$';",
          "        c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_';")],
        [KEYS],
    ),
    (
        "M13 排序改成 List.Sort（不稳定）",
        [(SOURCE,
          "        var sorted = schemas.OrderBy(static schema => schema.Name, StringComparer.Ordinal).ToArray();",
          """        var sorted = schemas.ToList();
        sorted.Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));""")],
        [STABLE, DECLARE, DETERMINISTIC],
    ),
    (
        "M14 排序整段去掉",
        [(SOURCE,
          "        var sorted = schemas.OrderBy(static schema => schema.Name, StringComparer.Ordinal).ToArray();",
          "        var sorted = schemas.ToArray();")],
        [DECLARE, DETERMINISTIC],
    ),
    (
        "M15 参数渲染不取 Raw",
        [(SOURCE,
          '{RenderKey(schema.Name)}: {JsonSchemaToTs(schema.Parameters.Raw, 1)};',
          '{RenderKey(schema.Name)}: {JsonSchemaToTs(schema.Parameters, 1)};')],
        [DECLARE, DEGRADE, COLLAPSE],
    ),
    (
        "M16 输出 map 拿参数的 schema",
        [(SOURCE,
          '{RenderKey(schema.Name)}: {JsonSchemaToTs(schema.Output.Raw, 1)};',
          '{RenderKey(schema.Name)}: {JsonSchemaToTs(schema.Parameters.Raw, 1)};')],
        [DECLARE],
    ),
    (
        "M17 空工具集也插空行",
        [(SOURCE,
          'var argsMap = $"interface ToolArgsMap {{{(argsMembers.Count > 0 ? "\\n" + string.Join("\\n", argsMembers) + "\\n" : string.Empty)}}}";',
          'var argsMap = $"interface ToolArgsMap {{{"\\n" + string.Join("\\n", argsMembers) + "\\n"}}}";')],
        [EMPTY],
    ),
    (
        "M18 ToolCallError 少声明 toolName",
        [(SOURCE, '                "  readonly toolName: ToolName;",\n', "")],
        [DECLARE],
    ),
    (
        "M19 ToolName 用 keyof ToolArgsMap",
        [(SOURCE, '            "type ToolName = keyof ToolOutputMap",',
          '            "type ToolName = keyof ToolArgsMap",')],
        [DECLARE],
    ),
    (
        "M20 无 items 的数组给 JsonValue",
        [(SOURCE, "                        Finish(Doc(LooseArray));",
          "                        Finish(Doc(JsonValue));")],
        [TABLES],
    ),
    (
        "M21 闭合判定退化成只看在场",
        [(SOURCE,
          '        node.TryRead("additionalProperties", out var value) && value is false;',
          '        node.TryRead("additionalProperties", out _);')],
        [TABLES, NESTED],
    ),
    (
        "M22 注解 schema 给 unknown",
        [(SOURCE, "                Finish(Doc(JsonValue));", "                Finish(Doc(Unknown));")],
        [TABLES],
    ),
    (
        "M23 Pad 一级一格",
        [(SOURCE, "    private static string Pad(int indent) => new(' ', indent * 2);",
          "    private static string Pad(int indent) => new(' ', indent);")],
        [TABLES, NESTED, DECLARE, KEYS, STABLE, COLLAPSE, DEGRADE],
    ),
    (
        "M24 bash 例子不核对参数约束",
        [(SOURCE,
          """        if (!AcceptsExampleString(parameters, "command", "pwd"))
        {
            return string.Empty;
        }

""",
          "")],
        [BASH],
    ),
    (
        "M25 bash 例子不核对额外必填名",
        [(SOURCE,
          """        foreach (var name in required)
        {
            if (name is not string text
                || (!string.Equals(text, "command", StringComparison.Ordinal)
                    && !string.Equals(text, "description", StringComparison.Ordinal)))
            {
                return string.Empty;
            }
        }

""",
          "")],
        [BASH],
    ),
    (
        "M26 needsDescription 恒假",
        [(SOURCE,
          """        var needsDescription = required.Any(static name =>
            name is string text && string.Equals(text, "description", StringComparison.Ordinal));""",
          "        var needsDescription = false;")],
        [BASH, BINDINGS],
    ),
    (
        "M27 REPL 的输出说明与函数体相同",
        [(SOURCE,
          '            : "Only values emitted as program output enter the conversation.";',
          '            : "Emit results with `return` and/or `console.log(...)`. Only what you print or return is program output.";')],
        [REPL],
    ),
    (
        "M28 REPL 的程序说明与函数体相同",
        [(SOURCE,
          '            : "the program to execute";',
          '            : "the body of an async TypeScript function (erasable syntax only — no `enum` or namespaces; type annotations are advisory, the code runs type-stripped)";')],
        [REPL],
    ),
    (
        "M29 union 多一支（**预期 BUILD-FAILED**）",
        [(SOURCE,
          "    private union DocumentPart(string, TypeDocument);",
          "    private union DocumentPart(string, TypeDocument, FrameKind);")],
        [],
    ),
]


def run(cmd, timeout=600, cwd=None):
    with open(OUT, "wb") as sink:
        try:
            done = subprocess.run(
                cmd,
                cwd=str(cwd or REPO),
                stdout=sink,
                stderr=subprocess.STDOUT,
                timeout=timeout,
            )
        except subprocess.TimeoutExpired:
            for image in ("Dsh.Tools.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            return 124, f"<timeout after {timeout}s>"

    return done.returncode, OUT.read_text(encoding="utf-8", errors="replace")


def target_of(filename):
    return SOURCES["tools"] / filename


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    for tag, source in SOURCES.items():
        bucket = PRISTINE / tag
        bucket.mkdir(parents=True)
        for path in source.glob("*.cs"):
            shutil.copy2(path, bucket / path.name)


def restore():
    for tag, source in SOURCES.items():
        for path in (PRISTINE / tag).iterdir():
            target = source / path.name
            shutil.copyfile(path, target)
            os.utime(target, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.endswith("[FAIL]"):
            names.append(stripped.split()[0].split("(")[0].split(".")[-1])
    return sorted(set(names))


def summary(output):
    for line in output.splitlines():
        match = re.search(r"Total:\s*(\d+), Errors:\s*(\d+), Failed:\s*(\d+), Skipped:\s*(\d+)", line)
        if match:
            return match
        match = re.search(r"失败:\s*(\d+)，通过:\s*(\d+)，已跳过:\s*(\d+)，总计:\s*(\d+)", line)
        if match:
            failed, passed, skipped, total = (int(match.group(i)) for i in (1, 2, 3, 4))
            return re.match(
                r"(?P<all>.*)",
                f"Total: {total}, Errors: 0, Failed: {failed}, Skipped: {skipped}",
            )
    return None


def check_fragments():
    problems = 0
    for label, patches in ((entry[0], entry[1]) for entry in MUTATIONS):
        for filename, old, _new in patches:
            target = target_of(filename)
            if not target.exists():
                print(f"{label}: MISSING FILE {target}", flush=True)
                problems += 1
                continue
            count = target.read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x in {filename}: {old.strip()[:70]!r}", flush=True)
                problems += 1
    print(f"fragment check: {len(MUTATIONS)} mutations, {problems} problems", flush=True)
    return 0 if problems == 0 else 6


def main():
    if CHECK_ONLY:
        return check_fragments()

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
    for image in ("Dsh.Tools.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    # 先确认基线是绿的：否则后面每一格的红都不可信。顺序是**基线在前、快照在后**（§185）。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    base = summary(out)
    print(f"BASELINE TEST: {base.group(0) if base else '<no summary line>'}", flush=True)
    if code != 0 or base is None:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4

    snapshot()
    total = sum(1 for tag in SOURCES for _ in (PRISTINE / tag).iterdir())
    print(f"pristine snapshot: {total} files over {len(SOURCES)} dirs", flush=True)

    verdicts = []
    for label, patches, expected in MUTATIONS:
        if ONLY and label.split()[0] not in ONLY:
            continue
        restore()

        bad = None
        for filename, old, new in patches:
            target = target_of(filename)
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times in {filename}: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8", newline="")
            os.utime(target, None)

        if bad is not None:
            print(f"{label}: INVALID -- {bad}", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            errors = [line.strip() for line in out.splitlines() if " error " in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        landed = [name for name in expected if name in reds]
        state = "RED" if code != 0 or reds else "GREEN"
        print(f"{label}: {state} | failed={reds} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    tail = summary(out)
    print(f"RESTORE TEST: {tail.group(0) if tail else '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
