"""§191 的变异测试（B3.6b：`json-schema.ts` 的值校验半边）。

模板照 §187 那份（`mutate_json_schema.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。**基线绿了才拍快照**
（§185 记的：被 SIGTERM 打断时 `finally` 不跑，先拍快照会把脏源码写进 pristine）。

一片一条通道（`Dsh.Tools.Tests`），动的是 `src/Dsh.Tools/JsonSchemaValueValidation.cs`
（本片新写的那个文件）与 `JsonSchemaGuard.cs` 里两个共享谓词。

  M1  oneOf 收尾改成"至少一支"（下限 1 → 0）
  M2  oneOf 违规不报命中数
  M3  required 只判在场、不判"值是 null 也算缺"
  M4  缺必填的路径不用 PropertyPath（隐式根下多一个前导点）
  M5  诊断路径不再回落到 arguments（空串原样印）
  M6  "多余的属性"整段不报
  M7  "多余的属性"插到最前（顺序契约被破）
  M8  additionalProperties 的判定反向（只有 true 才查）
  M9  "不是对象"那句误写成"不是 lossless 对象"
  M10 "不是 lossless 对象"那句退回"不是对象"
  M11 const 不再判
  M12 enum 的相等退回 Equals（int / long / double 三种盒子互不相等）
  M13 const 的相等退回 Equals
  M14 负零当成合法 JSON 数字（打共享谓词 IsJsonNumber）
  M15 number 的两句话合并（"不是数"也报"不是有限 JSON 数"）
  M16 integer 不再要求整数
  M17 数组元素不再点下标
  M18 无约束 schema 不判无损
  M19 帧不再接异常（会抛的容器直冲调用方）
  M20 帧全部变成"接得住"（伪造类型不再抛）
  M21 伪造类型不抛，直接当成合法
  M22 数字渲染不用 ECMA-262 的 Number::toString
  M23 字符串渲染不带 JSON 引号
  M24 隐式根下的属性路径总是加点
  M25 数组只认 List<object?>（值类型数组被当成"不是数组"）
  M26 oneOf 把"有违规"也算命中
  M27 SafelyIsLossless 不接异常（**预期绿**，见下）

⚠️ **M21 第一版是 BUILD-FAILED（`CS8070`）**：把 `throw` 换成 `Finish([])` 之后，`default:` 是最后
一个标签、后面没有 `break`，编译器不让控制流离开 switch。**变异自己得能编译**——这一族第三次
（§185 `CS1524`、§187 `CS9385`）⇒ 改成 `Finish([]); break;` 后红在伪造那条。

⚠️ 故意**不写**的两条：
  · 深度 5,000 那条（`ValidatesDeeplyNestedExactOneUnions…`）没有对应变异——把显式帧改成递归
    等于重写整个走法，改出来的东西已经不是这份实现。它守的是"不许改成递归"，而改成递归的
    失败形态是**测试宿主整个消失**（.NET 栈溢出不可捕获），只能靠代码结构守。
  · `switch (typeName)` 少一支——那是**编译错误**（`CS8509` 不适用：`typeName` 是 string，
    所以少一支变成静默少一条违规，但 `default:` 那条兜底会接住，红的是 M21 那条）。真正
    编不出来的是联合（§190 的 M2 / `CS9385`）。

⚠️ **M27 是故意留的绿**：值校验里有**两道**闸门护着"读它就抛"的容器——`SafelyIsLossless`
自己 try 一次，外面那圈帧的 `catch` 再兜一次。单独拆掉任一道，产出的是**同一句**违规，
所以 M27 绿。这不是"判据没牙齿"，是同一后果的两个实现位置（与 §190 记的
"M2 BUILD-FAILED"同族：如实记账，不当覆盖算）。要分别打掉它们，得有一条判据能区分
"谁接住的"——而那个区别在本仓**不可观测**（两者产出同一条文案、同一个路径）。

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
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-jsonschema-values-pristine"
LOCK = PRISTINE.parent / "mut-jsonschema-values.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-jsonschema-values-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

VALUES = "JsonSchemaValueValidation.cs"
GUARD = "JsonSchemaGuard.cs"

# ── 判据名字（只留最后一段，报告里好读） ──────────────────────────────────
ROOTS = "ValidatesScalarArrayObjectAndNullRoots"
SCALAR_TYPES = "RejectsWrongScalarTypesAndLossyNumbers"
ENUM_CONST = "EnforcesScalarEnumAndConstTogether"
OBJECT_SHAPE = "ValidatesObjectRequirednessNestedValuesAndRawOpenDefaults"
PRESENT_NULL = "TreatsAPresentNullAsMissingWhenRequiredThenAcceptsItOnAnOpenObject"
HOSTILE = "ReturnsAViolationInsteadOfThrowingForAContainerWithAHostileGetter"
ARRAYS = "ValidatesDenseArraysPerIndexAndRejectsLossyArrays"
ONEOF = "ValidatesExactOneOfSemanticsIncludingOverlap"
DEEP = "ValidatesDeeplyNestedExactOneUnionsWithoutUsingTheCallStack"
UNCONSTRAINED = "AnUnconstrainedSchemaAcceptsOnlyLosslessJsonValues"
OWN_KEYS = "UsesOwnPropertiesForRequirednessRecursionAndClosedObjectChecks"
FORGED = "KeepsUnreachableVariantAsAForgedSchemaBackstop"
IMPLICIT_ROOT = "LabelsTheImplicitRootAsArguments"
IMPLICIT_PROPERTY = "OmitsTheLeadingDotForPropertiesAtAnImplicitRoot"
NUMERIC_BOXES = "ComparesScalarLiteralsAcrossNumericBoxes"
RENDERED = "RendersEnumAndConstWithJsonStringifyText"
LIST_SHAPES = "AcceptsEveryListImplementationAsAnArray"
WALK_ORDER = "ReportsRequiredViolationsThenChildrenThenUndeclaredProperties"

MUTATIONS = [
    (
        "M1 oneOf 至少一支就算合法",
        [(VALUES, "Finish(frame.Matches == 1", "Finish(frame.Matches >= 1")],
        [ONEOF],
    ),
    (
        "M2 oneOf 违规不报命中数",
        [(VALUES,
          'must match exactly one oneOf branch (matched {frame.Matches})"',
          'must match exactly one oneOf branch"')],
        [ONEOF],
    ),
    (
        "M3 required 只判在场、不判 null",
        [(VALUES,
          """                            if (!declared.ContainsKey(key) || declared[key] is null)
                            {
                                violations.Add($"missing required property \\"{PropertyPath(frame.Path, key)}\\"");
                            }""",
          """                            if (!declared.ContainsKey(key))
                            {
                                violations.Add($"missing required property \\"{PropertyPath(frame.Path, key)}\\"");
                            }""")],
        [PRESENT_NULL],
    ),
    (
        "M4 缺必填的路径不用 PropertyPath",
        [(VALUES,
          'violations.Add($"missing required property \\"{PropertyPath(frame.Path, key)}\\"")',
          'violations.Add($"missing required property \\"{frame.Path}.{key}\\"")')],
        [IMPLICIT_PROPERTY],
    ),
    (
        "M5 诊断路径不再回落到 arguments",
        [(VALUES,
          "private static string DiagnosticPath(string path) => path.Length == 0 ? ImplicitRootLabel : path;",
          "private static string DiagnosticPath(string path) => path;")],
        [IMPLICIT_ROOT],
    ),
    (
        "M6 多余的属性整段不报",
        [(VALUES,
          "                    frame.Violations.AddRange(frame.TailViolations);",
          "                    // 变异：多余的属性不再报。")],
        [OBJECT_SHAPE, OWN_KEYS, WALK_ORDER],
    ),
    (
        "M7 多余的属性插到最前（顺序契约被破）",
        [(VALUES,
          "                    frame.Violations.AddRange(frame.TailViolations);",
          "                    frame.Violations.InsertRange(0, frame.TailViolations);")],
        [WALK_ORDER],
    ),
    (
        "M8 additionalProperties 的判定反向",
        [(VALUES, "&& additional is false)", "&& additional is true)")],
        [OBJECT_SHAPE, OWN_KEYS, WALK_ORDER],
    ),
    (
        "M9 '不是对象'那句误写成'不是 lossless 对象'",
        [(VALUES,
          'Finish([$"\\"{DiagnosticPath(frame.Path)}\\" must be an object"]);',
          'Finish([$"\\"{DiagnosticPath(frame.Path)}\\" must be a lossless JSON object"]);')],
        [OBJECT_SHAPE, PRESENT_NULL],
    ),
    (
        "M10 '不是 lossless 对象'那句退回'不是对象'",
        [(VALUES,
          ': [$"\\"{DiagnosticPath(frame.Path)}\\" must be a lossless JSON object"]);',
          ': [$"\\"{DiagnosticPath(frame.Path)}\\" must be an object"]);')],
        [PRESENT_NULL],
    ),
    (
        "M11 const 不再判",
        [(VALUES,
          'if (node.TryRead("const", out var constant) && !JsonSchemaGuard.ScalarEquals(constant, value))',
          'if (node.TryRead("const", out var constant) && false)')],
        [ENUM_CONST],
    ),
    (
        "M12 enum 的相等退回 Equals",
        [(VALUES,
          "&& !candidates.Any(candidate => JsonSchemaGuard.ScalarEquals(candidate, value)))",
          "&& !candidates.Any(candidate => Equals(candidate, value)))")],
        [NUMERIC_BOXES],
    ),
    (
        "M13 const 的相等退回 Equals",
        [(VALUES,
          'if (node.TryRead("const", out var constant) && !JsonSchemaGuard.ScalarEquals(constant, value))',
          'if (node.TryRead("const", out var constant) && !Equals(constant, value))')],
        [NUMERIC_BOXES],
    ),
    (
        "M14 负零当成合法 JSON 数字",
        [(GUARD,
          "        double number => double.IsFinite(number) && !(number == 0 && double.IsNegative(number)),",
          "        double number => double.IsFinite(number),")],
        [SCALAR_TYPES, UNCONSTRAINED],
    ),
    (
        "M15 number 的两句话合并",
        [(VALUES,
          """                        Finish(!JsonSchemaGuard.IsNumericBox(frame.Value)
                            ? [$"\\"{DiagnosticPath(frame.Path)}\\" must be a number"]
                            : !JsonSchemaGuard.IsJsonNumber(frame.Value)""",
          """                        Finish(false
                            ? [$"\\"{DiagnosticPath(frame.Path)}\\" must be a number"]
                            : !JsonSchemaGuard.IsJsonNumber(frame.Value)""")],
        [SCALAR_TYPES],
    ),
    (
        "M16 integer 不再要求整数",
        [(VALUES,
          "Finish(!JsonSchemaGuard.IsJsonNumber(frame.Value) || !JsonSchemaGuard.IsIntegral(frame.Value)",
          "Finish(!JsonSchemaGuard.IsJsonNumber(frame.Value)")],
        [SCALAR_TYPES, ARRAYS],
    ),
    (
        "M17 数组元素不再点下标",
        [(VALUES, '$"{frame.Path}[{index}]"', "frame.Path")],
        [ARRAYS],
    ),
    (
        "M18 无约束 schema 不判无损",
        [(VALUES,
          "Finish(SafelyIsLossless(frame.Value) ? [] : LosslessValueViolation(frame.Path));",
          "Finish([]);")],
        [UNCONSTRAINED],
    ),
    (
        "M19 帧不再接异常（会抛的容器直冲调用方）",
        [(VALUES,
          "frame.Catches = !hasType || JsonSchemaTypes.All.Contains(typeName!);",
          "frame.Catches = false;")],
        [HOSTILE],
    ),
    (
        "M20 帧全部变成'接得住'（伪造类型不再抛）",
        [(VALUES,
          "frame.Catches = !hasType || JsonSchemaTypes.All.Contains(typeName!);",
          "frame.Catches = true;")],
        [FORGED],
    ),
    (
        "M21 伪造类型不抛、直接当成合法",
        [(VALUES, "throw new JsonSchemaUnreachableVariantError(typeName!);", "Finish([]); break;")],
        [FORGED],
    ),
    (
        "M22 数字渲染不用 ECMA-262 的 Number::toString",
        [(VALUES,
          "? JsNumbers.Format(number)",
          "? number.ToString(System.Globalization.CultureInfo.InvariantCulture)")],
        [RENDERED],
    ),
    (
        "M23 字符串渲染不带 JSON 引号",
        [(VALUES, "builder.Append(JsText.Quote(text));", "builder.Append(text);")],
        [RENDERED],
    ),
    (
        "M24 隐式根下的属性路径总是加点",
        [(VALUES,
          "private static string PropertyPath(string path, string key) => path.Length == 0 ? key : $\"{path}.{key}\";",
          "private static string PropertyPath(string path, string key) => $\"{path}.{key}\";")],
        [IMPLICIT_PROPERTY],
    ),
    (
        "M25 数组只认 List<object?>",
        [(GUARD, "        if (value is IList list)", "        if (value is List<object?> list)")],
        [LIST_SHAPES],
    ),
    (
        "M26 oneOf 把'有违规'也算命中",
        [(VALUES,
          "                if (result.Length == 0)\n                {\n                    parent.Matches++;",
          "                if (result.Length >= 0)\n                {\n                    parent.Matches++;")],
        [ONEOF],
    ),
    (
        "M27 SafelyIsLossless 不接异常（**预期绿**）",
        [(VALUES,
          """        try
        {
            return LosslessJsonValue.Is(value);
        }
        catch (Exception)
        {
            return false;
        }""",
          "        return LosslessJsonValue.Is(value);")],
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
