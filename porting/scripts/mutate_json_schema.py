"""§186 的变异测试（B3.6a：`json-schema.ts` 的受支持子集半边）。

模板照 §185 那份（`mutate_startup_report.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。另外**基线绿了才拍快照**
（§185 记的：被 SIGTERM 打断时 `finally` 不跑，先拍快照会把脏源码写进 pristine）。

一片一条通道（`Dsh.Tools.Tests`），动的是本片新写的四个文件（`src/Dsh.Tools/*.cs`）。

  M1  oneOf 只要一支就算合法（下限 2 → 1）
  M2  类型数组也走"必须是类型名之一"那条文案
  M3  对象根守卫整段去掉（任意根都放行）
  M4  不认识的键"接受了却不执行"（只 continue，不记违规）
  M5  关键字放错位置不再拒绝（allowedFor 整段跳过）
  M6  同级关键字的拒绝顺序颠倒
  M7  properties 不是记录时改报另一句话
  M8  required 里混了非字符串也放行
  M9  required 的名字不再要求出现在 properties 里
  M10 additionalProperties 不是布尔也放行
  M11 空 enum 算合法
  M12 负零当成合法 JSON 数字
  M13 数值相等退回 Equals（int / long / double 三种盒子互不相等）
  M14 const 不在 enum 里也放行
  M15 description 的类型不再校验
  M16 注解的 try/catch 去掉（异常直冲调用方）
  M17 环检测去掉（兄弟复用与环同归）
  M18 尾任务提前（required 的违规排到 properties 之前）
  M19 分支路径不再点下标
  M20 数组只认 IReadOnlyList（值类型数组被当成"不是数组"）
  M21 记录只认具体 Dictionary（ReadOnlyDictionary 被当成"不是对象"）
  M22 多条违规用 ", " 连接
  M23 注解关键字少一个（default 变成不认识的键）

⚠️ M2 与 M1 都打在 `{path}.oneOf…`/`type` 这两条文案上，但红的是不同用例：M1 改的是
**判定**（一支也合法），M2 改的是**选哪条消息**（类型数组与未知类型名共用一句）。
同理 M13 与 M12 都落在标量相等/数字合法性上，但一个管盒子身份、一个管 JSON 值的合法性。

⚠️ 故意**不写**的两条：
  · 深度 5,000 那条（`AssertsDeeplyNestedRawUnions…`）没有对应的变异——把它改成递归要重写整个
    走法，改出来的东西已经不是这份实现了。那条判据守的是"不许改成递归"，而改成递归会让
    测试宿主直接消失（栈溢出不可捕获），所以它只能靠代码结构守住，靠变异守不住。
  · `SchemaWalkTask` 少一个分支——那是**编译错误**（CS8509），不是能红的变异；§186 记着
    探针实测的那一次。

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
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-jsonschema-pristine"
LOCK = PRISTINE.parent / "mut-jsonschema.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-jsonschema-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

GUARD = "JsonSchemaGuard.cs"
LOSS = "LosslessJsonValue.cs"
ERROR = "JsonSchemaError.cs"

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
ROOT_GUARD = "RetainsAnObjectRootGuardOnlyAtConsumersThatNeedIt"
NON_SCHEMA = "RejectsNonSchemaNodesUnknownTypesAndTypeArrays"
ONEOF = "EnforcesOneOfVocabularyAndItsMinimumBranchCount"
BRANCH_PATH = "RejectsANullUnionBranchWithItsBranchPath"
KEYWORDS = "RejectsUnknownAndMisplacedKeywordsInsteadOfAcceptingThem"
OBJECT_SHAPE = "ValidatesObjectPropertiesRequiredNamesAndOpenness"
SCALARS = "RequiresTypeCorrectScalarEnumAndConstValues"
ANNOTATIONS = "ValidatesAnnotationTypesAndLosslessJsonPayloads"
CONTAINERS = "AcceptsAnnotationContainersOfAnyConcreteDictionaryType"
CYCLES = "RejectsCyclicStructureButPermitsSiblingReuse"
OWN_KEYS = "UsesOwnKeySemanticsForRequiredDeclarations"
THROWING = "ReportsAThrowingAnnotationContainerAsALossyPayload"
WORDING = "FormatsTheRejectionWithTheUpstreamWordingAndCode"
SHAPES = "RecognisesTheJsonAlphabetThroughTheThreeShapeGuards"

MUTATIONS = [
    (
        "M1 oneOf 只要一支就算合法",
        [(GUARD, "|| branches.Count < 2", "|| branches.Count < 1")],
        [ONEOF],
    ),
    (
        "M2 类型数组也走'必须是类型名之一'那条文案",
        [(GUARD,
          """            violations.Add(declaredType is IList
                ? $"{path}.type must be a single type string (type arrays are not supported)"
                : $"{path}.type must be one of {string.Join('/', JsonSchemaTypes.All)}");""",
          """            violations.Add($"{path}.type must be one of {string.Join('/', JsonSchemaTypes.All)}");""")],
        [NON_SCHEMA],
    ),
    (
        "M3 对象根守卫整段去掉",
        [(GUARD,
          """        if (violations.Count == 0
            && (!IsJsonSchemaRecord(schema)""",
          """        if (false
            && (!IsJsonSchemaRecord(schema)""")],
        [ROOT_GUARD],
    ),
    (
        "M4 不认识的键只 continue，不记违规",
        [(GUARD,
          """            violations.Add(
                $"{path}.{keyword} is not a supported keyword (subset: type/oneOf/properties/required/additionalProperties/items/enum/const + annotations)");""",
          """            // 变异：接受了却不执行（上游点名禁止的那一种）。""")],
        [KEYWORDS],
    ),
    (
        "M5 关键字放错位置不再拒绝",
        [(GUARD,
          """            if (record.ContainsKey(keyword) && !allowedTypes.Contains(typeName))
            {
                violations.Add($"{path}.{keyword} is not supported on type \\"{typeName}\\"");
            }""",
          """            _ = keyword;
            _ = allowedTypes;""")],
        [KEYWORDS],
    ),
    (
        "M6 同级关键字的拒绝顺序颠倒",
        [(GUARD,
          '        ["properties", "required", "additionalProperties", "items", "enum", "const"];',
          '        ["const", "enum", "items", "additionalProperties", "required", "properties"];')],
        [KEYWORDS],
    ),
    (
        "M7 properties 不是记录时改报另一句话",
        [(GUARD,
          'violations.Add($"{path}.properties must be an object of schemas");',
          'violations.Add($"{path}.properties must be an object");')],
        [OBJECT_SHAPE],
    ),
    (
        "M8 required 里混了非字符串也放行",
        [(GUARD,
          "                || required.Any(static entry => entry is not string))",
          "                || false)")],
        [OBJECT_SHAPE],
    ),
    (
        "M9 required 的名字不再要求出现在 properties 里",
        [(GUARD,
          """                    if (!declared.ContainsKey(name))
                    {
                        violations.Add($"{path}.required names \\"{name}\\" which is not in properties");
                    }""",
          """                    _ = name;""")],
        [OBJECT_SHAPE, OWN_KEYS],
    ),
    (
        "M10 additionalProperties 不是布尔也放行",
        [(GUARD,
          """        if (record.ContainsKey("additionalProperties") && record["additionalProperties"] is not bool)
        {
            violations.Add($"{path}.additionalProperties must be a boolean");
        }""",
          "        _ = record;")],
        [OBJECT_SHAPE],
    ),
    (
        "M11 空 enum 算合法",
        [(GUARD,
          "            enumValid = entries.Count > 0 && entries.All(entry => MatchesScalar(typeName, entry));",
          "            enumValid = entries.All(entry => MatchesScalar(typeName, entry));")],
        [SCALARS],
    ),
    (
        "M12 负零当成合法 JSON 数字",
        [(GUARD,
          "        double number => double.IsFinite(number) && !(number == 0 && double.IsNegative(number)),",
          "        double number => double.IsFinite(number),")],
        [SCALARS],
    ),
    (
        "M13 数值相等退回 Equals",
        [(GUARD,
          """        if (IsJsonNumber(left) && IsJsonNumber(right))
        {
            return ToDouble(left) == ToDouble(right);
        }

""",
          "")],
        [SCALARS],
    ),
    (
        "M14 const 不在 enum 里也放行",
        [(GUARD,
          """        else if (enumValid && !allowed!.Any(entry => ScalarEquals(entry, declared)))
        {
            violations.Add($"{path}.const must be one of {path}.enum when both are declared");
        }""",
          "        _ = allowed;")],
        [SCALARS],
    ),
    (
        "M15 description 的类型不再校验",
        [(GUARD,
          """        if (record.ContainsKey("description") && record["description"] is not string)
        {
            violations.Add($"{path}.description must be a string");
        }""",
          "        _ = path;")],
        [ANNOTATIONS],
    ),
    (
        "M16 注解的 try/catch 去掉",
        [(GUARD,
          """                try
                {
                    if (!LosslessJsonValue.Is(record[keyword]))
                    {
                        violations.Add($"{path}.{keyword} annotation must be lossless JSON data");
                    }
                }
                catch (Exception)
                {
                    violations.Add($"{path}.{keyword} annotation must be lossless JSON data");
                }""",
          """                if (!LosslessJsonValue.Is(record[keyword]))
                {
                    violations.Add($"{path}.{keyword} annotation must be lossless JSON data");
                }""")],
        [THROWING],
    ),
    (
        "M17 环检测去掉",
        [(GUARD,
          """        if (!seen.Add(record))
        {
            violations.Add($"{path} is circular");
            return true;
        }""",
          "        _ = seen;")],
        [CYCLES],
    ),
    (
        "M18 尾任务提前（required 的违规排到 properties 之前）",
        [(GUARD,
          """                // 尾任务先压：它的违规排在子 schema 之后。
                tasks.Push(new ObjectTailTask(record, path, properties));

""",
          "")],
        [OBJECT_SHAPE, WORDING],
    ),
    (
        "M19 分支路径不再点下标",
        [(GUARD,
          'tasks.Push(new EnterTask(branches[index], $"{path}.oneOf[{index}]"));',
          'tasks.Push(new EnterTask(branches[index], $"{path}.oneOf"));')],
        [ONEOF, BRANCH_PATH],
    ),
    (
        "M20 数组只认 IReadOnlyList",
        [(GUARD,
          """        if (value is IList list)
        {""",
          """        if (false && value is IList list)
        {""")],
        [SHAPES],
    ),
    (
        "M21 记录只认具体 Dictionary",
        [(GUARD,
          "    public static bool IsPlainJsonRecord(object? value) => value is IReadOnlyDictionary<string, object?>;",
          "    public static bool IsPlainJsonRecord(object? value) => value is Dictionary<string, object?>;")],
        [CONTAINERS],
    ),
    (
        "M22 多条违规用 ', ' 连接",
        [(ERROR,
          '        return $"unsupported JSON schema: {string.Join("; ", violations)}";',
          '        return $"unsupported JSON schema: {string.Join(", ", violations)}";')],
        [WORDING],
    ),
    (
        "M23 注解关键字少一个（default 变成不认识的键）",
        [(GUARD,
          '        ["description", "title", "default", "examples"];',
          '        ["description", "title", "examples"];')],
        [ANNOTATIONS],
    ),
    (
        "M24 数字里的非有限值放行（NaN 也算 JSON 数字）",
        [(LOSS,
          """                case double number:
                    if (!double.IsFinite(number) || (number == 0 && double.IsNegative(number)))
                    {
                        return false;
                    }""",
          """                case double number:
                    if (number == 0 && double.IsNegative(number))
                    {
                        return false;
                    }""")],
        [ANNOTATIONS],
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
