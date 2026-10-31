"""§192 的变异测试（B3.6c：`schema.ts` 的编译层）。

模板照 §191 那份（`mutate_json_schema_values.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。**基线绿了才拍快照**
（§185 记的：被 SIGTERM 打断时 `finally` 不跑，先拍快照会把脏源码写进 pristine）。

一片一条通道（`Dsh.Tools.Tests`），动的是 `src/Dsh.Tools/AuthorSchema.cs` 一个文件。

  M1  词表检查整段不检查
  M2  属性上的 required 不判 true-or-absent
  M3  required 名字不收集
  M4  尾任务恒写 required（`> 0` → `>= 0`）
  M5  尾任务不把 required 装到对象节点
  M6  leave 不摘 seen（"当前路径集合"变成"全局已见"）
  M7  属性表的循环检测恒通过
  M8  值节点的循环检测恒通过
  M9  注解只拷 description
  M10 注解用"值非 null 才拷"（`default: null` 被丢掉）
  M11 object 的 additionalProperties 判定反向
  M12 object 不把 additionalProperties 写进节点
  M13 array 不编译 items
  M14 oneOf 不把分支表挂到节点上
  M15 oneOf 分支允许 required
  M16 去掉 type 与 oneOf 的互斥
  M17 scalar 不写 enum
  M18 scalar 不写 const
  M19 json 节点把 type 也写进输出
  M20 oneOf 分支表不预铺 null（C# 的 List 按下标赋值不增长）
  M21 属性收集序反向（声明序 → 字典反转序）
  M22 参数根不装 required
  M23 ValidateArgs 传 "value" 而不是空串
  M24 ToolArgsError 用 ", " 拼接
  M25 ToolArgsError 用错失败码
  M26 属性路径不带键名
  M27 property 只挡 null、不判"是不是对象"
  M28 union 多一支（**预期 BUILD-FAILED**，见下）

⚠️ **M28 是"预期编译失败"，不是事故。** 往 `PropertyMapDestination` 的联合里加一支
（`PropertyNodeDestination`）而 `switch` 表达式没有对应臂 ⇒ `CS8509`。它证明的正是
§190／§192 想要的东西：**漏一支在联合上是编译错误**（抽象记录层次上只是一次静默跳过）。
同族的先例是 §187 的 `CS9385`（手写假联合编不出来）。**这一格不计入"红"账**。

⚠️ **M8 的判定是 TIMEOUT，不是红。** 把值节点的环形检测拿掉之后，编译层**不再终止**：
`{ type: 'array', items: self }` 会一轮一轮往栈上压任务（每次都 `seen.Add` 成功、但没人读那个
返回值），于是 `RejectsCyclicAuthorSchemas` 永远等不到结果。这一格如实记 TIMEOUT——判据的价值
不只在"能红"，也在"红不了就挂住"，而挂住与绿在这份账里是两件事（§189 的同一条纪律）。
代价是这一格要花满一次 300 秒超时。

⚠️ **M11 第一版是"形状不对"的变异**：只把 `!input.TryGetValue(...)` 的那个 `!` 去掉，
`||` 于是变成"有键就抛"，红在 6 条**合法**对象用例上、期望的那一条一条都没中
（`expected-hit=[]`）。改成 `&&`（"缺键才放行"）之后才红在伪造那条。**`expected-hit` 是判据**：
红了一堆无关判据不等于打中了目标（§184 的"删多了红一堆无关"）。

⚠️ 故意**不写**的两条：
  · 深度 5,000 那条（`CompilesDeeplyNestedAuthorUnions…`）没有对应变异——把显式栈改成递归
    等于重写走法，而递归的失败形态是**测试宿主整个消失**（.NET 栈溢出不可捕获）。
  · `switch (rawType)` 少一支不是联合、没有 `CS8509`，它的落点是 `default:` 那条兜底
    （伪造形式 "空节点" 那句），已在 M1 那族之外单独由判据 3 覆盖。

⚠️ 一条**先写判据才发现**的空档：本来 M15（oneOf 分支允许 required）是绿的——上游的伪造清单
里没有"oneOf 分支带 required"这一条，于是 `AllowRequired: false` 那个参数没有任何判据看着它。
补在 `RejectsEveryKeyOutsideTheDeclaredVocabulary` 里之后才红。这就是"判据名字里那件事
可能没人管"的第 N 次复现。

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
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-authorschema-pristine"
LOCK = PRISTINE.parent / "mut-authorschema.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-authorschema-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

SCHEMA = "AuthorSchema.cs"

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
ROOTS = "CompilesEveryValueRootAndTheAuthorOnlyJsonNode"
PARAM_ROOT = "KeepsTheImplicitParameterRootOpenWhilePreservingExplicitObjectOpenness"
FORGED = "RejectsRuntimeForgedAuthorFormsRatherThanCompilingThemLossily"
CYCLIC = "RejectsCyclicAuthorSchemas"
DEEP = "CompilesDeeplyNestedAuthorUnionsWithoutUsingTheCallStack"
PROTO = "KeepsAPropertyLiterallyNamedProtoAsSchemaData"
ANNOTATIONS = "CopiesTheFourAnnotationKeysVerbatim"
VOCABULARY = "RejectsEveryKeyOutsideTheDeclaredVocabulary"
REQUIRED_ORDER = "CollectsRequiredNamesInDeclarationOrderAndOmitsTheKeywordWhenEmpty"
SHARED = "SharesARepeatedSubSchemaWithoutReportingItAsCircular"
VALIDATE_ARGS = "ValidateArgsLabelsTheImplicitRootAsAnAnonymousRoot"
ARGS_ERROR = "BuildsToolArgsErrorWithTheJoinedViolations"

MUTATIONS = [
    (
        "M1 词表检查整段不检查",
        [(SCHEMA,
          """            if (!allowed.Contains(key, StringComparer.Ordinal))
            {
                throw AuthorError($"{path}.{key} is not supported by the value schema DSL");
            }""",
          "            _ = key;")],
        [FORGED, VOCABULARY],
    ),
    (
        "M2 属性上的 required 不判 true-or-absent",
        [(SCHEMA,
          """            if (declared is not true)
            {
                throw AuthorError($"{task.Path}.required must be true when present");
            }

""",
          "")],
        [FORGED],
    ),
    (
        "M3 required 名字不收集",
        [(SCHEMA, "            task.Required.Add(task.Key);", "            _ = declared;")],
        [PARAM_ROOT, PROTO, REQUIRED_ORDER],
    ),
    (
        "M4 尾任务恒写 required",
        [(SCHEMA, "        if (task.Required.Count > 0)", "        if (task.Required.Count >= 0)")],
        [ROOTS, PARAM_ROOT, REQUIRED_ORDER],
    ),
    (
        "M5 尾任务不把 required 装到对象节点",
        [(SCHEMA,
          """            task.Compiled.Required = task.Required;
            SetRequiredOnObjectDestination(task.Destination, task.Required);""",
          "            task.Compiled.Required = task.Required;")],
        [PARAM_ROOT],
    ),
    (
        "M6 leave 不摘 seen（全局已见）",
        [(SCHEMA,
          """        seen.Remove(leave.Input);
        return true;""",
          "        return true;")],
        [SHARED],
    ),
    (
        "M7 属性表的循环检测恒通过",
        [(SCHEMA,
          """        if (!seen.Add(input))
        {
            throw AuthorError($"{task.Path} is circular");
        }""",
          "        seen.Add(input);")],
        [CYCLIC],
    ),
    (
        "M8 值节点的循环检测恒通过",
        [(SCHEMA,
          """        if (!seen.Add(input))
        {
            throw AuthorError($"{path} is circular");
        }""",
          "        seen.Add(input);")],
        [CYCLIC],
    ),
    (
        "M9 注解只拷 description",
        [(SCHEMA, "        foreach (var key in AnnotationKeys)",
          '        foreach (var key in new[] { "description" })')],
        [ROOTS, ANNOTATIONS],
    ),
    (
        "M10 注解用'值非 null 才拷'",
        [(SCHEMA, "            if (source.TryGetValue(key, out var value))",
          "            if (source.TryGetValue(key, out var value) && value is not null)")],
        [ROOTS, ANNOTATIONS],
    ),
    (
        "M11 object 的 additionalProperties 判定反向",
        [(SCHEMA,
          """                if (!input.TryGetValue("additionalProperties", out var additionalProperties)
                    || additionalProperties is not bool)""",
          """                if (input.TryGetValue("additionalProperties", out var additionalProperties)
                    && additionalProperties is not bool)""")],
        [FORGED],
    ),
    (
        "M12 object 不把 additionalProperties 写进节点",
        [(SCHEMA, '                node["additionalProperties"] = additionalProperties;',
          "                _ = additionalProperties;")],
        [ROOTS, PARAM_ROOT, VOCABULARY],
    ),
    (
        "M13 array 不编译 items",
        [(SCHEMA,
          """                if (input.ContainsKey("items"))
                {
                    tasks.Push(new ValueCompileTask(
                        input["items"],
                        $"{path}.items",
                        AllowRequired: false,
                        new ItemNodeDestination(node)));
                }""",
          "                // 变异：items 不编译。")],
        [ROOTS, FORGED],
    ),
    (
        "M14 oneOf 不把分支表挂到节点上",
        [(SCHEMA, '            node["oneOf"] = branches;', "            _ = branches;")],
        [ROOTS, DEEP],
    ),
    (
        "M15 oneOf 分支允许 required",
        [(SCHEMA,
          """                    AllowRequired: false,
                    new OneOfNodeDestination(branches, index)));""",
          """                    AllowRequired: true,
                    new OneOfNodeDestination(branches, index)));""")],
        [VOCABULARY],
    ),
    (
        "M16 去掉 type 与 oneOf 的互斥",
        [(SCHEMA,
          """            if (input.ContainsKey("type"))
            {
                throw AuthorError($"{path} cannot declare both type and oneOf");
            }

""",
          "")],
        [FORGED],
    ),
    (
        "M17 scalar 不写 enum",
        [(SCHEMA, '                    node["enum"] = new List<object?>(entries);',
          "                    _ = entries;")],
        [ROOTS, FORGED],
    ),
    (
        "M18 scalar 不写 const",
        [(SCHEMA, '                    node["const"] = input["const"];',
          '                    _ = input["const"];')],
        [ROOTS, FORGED],
    ),
    (
        "M19 json 节点把 type 也写进输出",
        [(SCHEMA,
          """                AssertAuthorKeys(input, path, [.. authorKeys, "type"]);
                CopyAnnotations(input, node);
                break;""",
          """                AssertAuthorKeys(input, path, [.. authorKeys, "type"]);
                node["type"] = "json";
                CopyAnnotations(input, node);
                break;""")],
        [ROOTS],
    ),
    (
        "M20 oneOf 分支表不预铺 null",
        [(SCHEMA, "            var branches = new List<object?>(new object?[declared.Count]);",
          "            var branches = new List<object?>(declared.Count);")],
        [ROOTS, FORGED, DEEP],
    ),
    (
        "M21 属性收集序反向",
        [(SCHEMA,
          """        var keys = new List<string>(input.Keys);
        for (var index = keys.Count - 1; index >= 0; index--)""",
          """        var keys = new List<string>(input.Keys);
        keys.Reverse();
        for (var index = keys.Count - 1; index >= 0; index--)""")],
        [REQUIRED_ORDER],
    ),
    (
        "M22 参数根不装 required",
        [(SCHEMA,
          """        if (compiled.Required is not null)
        {
            schema["required"] = compiled.Required;
        }

""",
          "")],
        [PARAM_ROOT, PROTO, REQUIRED_ORDER, VALIDATE_ARGS],
    ),
    (
        "M23 ValidateArgs 传 value 而不是空串",
        [(SCHEMA, 'JsonSchemaValueValidation.Validate(CompileParameterSpec(spec), args, path: string.Empty)',
          'JsonSchemaValueValidation.Validate(CompileParameterSpec(spec), args, path: "value")')],
        [VALIDATE_ARGS],
    ),
    (
        "M24 ToolArgsError 用逗号拼接",
        [(SCHEMA,
          'return $"invalid arguments: {string.Join("; ", violations)}";',
          'return $"invalid arguments: {string.Join(", ", violations)}";')],
        [ARGS_ERROR],
    ),
    (
        "M25 ToolArgsError 用错失败码",
        [(SCHEMA, ": base(BuildMessage(violations), ToolArgsErrorCodes.InvalidArgs)",
          ': base(BuildMessage(violations), "INVALID_ARGUMENT")')],
        [ARGS_ERROR],
    ),
    (
        "M26 属性路径不带键名",
        [(SCHEMA, '                $"{task.Path}.{key}",', "                task.Path,")],
        [FORGED],
    ),
    (
        "M27 property 只挡 null、不判'是不是对象'",
        [(SCHEMA,
          """        if (!JsonSchemaGuard.IsJsonSchemaRecord(task.Property))
        {
            throw AuthorError($"{task.Path} must be a value schema object");
        }""",
          """        if (task.Property is null)
        {
            throw AuthorError($"{task.Path} must be a value schema object");
        }""")],
        [FORGED],
    ),
    (
        "M28 union 多一支（**预期 BUILD-FAILED**）",
        [(SCHEMA,
          "    private union PropertyMapDestination(RootMapDestination, ObjectMapDestination);",
          "    private union PropertyMapDestination(RootMapDestination, ObjectMapDestination, PropertyNodeDestination);")],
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
