r"""§162/B4.23b 的变异测试（`SchemaProjector` ＋ 两个基础件，上游 `config-schema/projector.ts`）。

沿用的硬要求（理由见 `mutate_pattern.py` 头注）：先验基线再拍快照、整文件复制 ＋ `os.utime`、
片段次数 ≠ 1 记 INVALID、`--no-incremental`、**没有汇总行不许判**（BROKEN）、SIGTERM 先还原。

只跑 `SchemaProjectorTests`：`JsonMapTests` / `JsonSchemaMatchTests` 的判据在别的通道上
（它们各自的变异在 `mutate_jsonschema.py`），混进来会让"哪条判据红了"读不出来。

各打一条通道：

  M1  没有默认值时不再判"可缺席"
  M2  `type` 里无限去重（`null` 会被写两遍）
  M3  父对象的 `required` 由"可缺席"推出（正好写反）
  M4  联合分支的"能改写输入"用 `effectful` 顶替（放宽一格）
  M5  元组的长度下限取"全部位"而不是"最后一个必填位"
  M6  数组忽略"元素自带默认值"这个前提
  M7  对象常量的 `required` 不排除 null 值成员
  M8  对象常量的额外成员写成 `string`（而不是"只能是 null"）
  M9  正则的可移植性闸门被短路
  M10 lazy 的元数据传播只认"内外都写了"
  M11 volatile 只在"没被挡住"时报错（位置检查反过来）
  M12 `exact` 不看本节点的 limitation
  M13 字典的严格模式只认 `strict`、不认"键会被归一化"
  M14 默认值不再拿去跑校验（直接判"可缺席"）
  M15 委托被当成 JSON 值

⚠️ 两条**不写**，都是"在本仓造不出差别"，不是"判据没判住"：

  · **注解成环那条**（`OmitsCyclicDefaultAnnotationsWhileRetainingTheSchema`）：把
    `active.Add` 的检查删掉，症状是**栈溢出**（进程直接没了）而不是变红——那既不是
    RED 也不是 BROKEN，是一条会把整轮跑废的假结论。判据本身在，只是不能用变异证明。

  · **`expressions` 的 `valuePosition=false` 两条**（`not` 与 `propertyNames`）：本仓现有的
    用例都不在这些位置放表达式，改了没有观测量。要补判据得先有一份"结构位置写了表达式
    ⇒ 不通过"的用例；那是下一片（`document.ts` 会把整份文档拼起来，那时才有这个位置）。
"""

import os
import signal
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SRC = REPO / "src" / "Dsh.Boot.AppBoot"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-projector-pristine")
LOCK = PRISTINE.parent / "mut-projector.lock"

TESTS = str(REPO / "test" / "Dsh.Boot.AppBoot.Tests" / "Dsh.Boot.AppBoot.Tests.csproj")
FILTER = "FullyQualifiedName~SchemaProjectorTests"

MAIN = "SchemaProjector.cs"

IN_FLIGHT = ""

MUTATIONS = [
    (
        "M1 没有默认值时不再判可缺席",
        "            else if (working.Default is null)\n"
        "            {\n"
        "                acceptsMissing = MissingAcceptance.Accepts;\n"
        "            }",
        "            else if (working.Default is null)\n"
        "            {\n"
        "                acceptsMissing = MissingAcceptance.Rejects;\n"
        "            }",
        ["PreservesOmissionAndNullAcceptance", "DerivesRequiredParentFieldsFromFallbackValidationNotOnlyMetaRequired"],
    ),
    (
        "M2 type 里无限去重",
        "                if (!final.Contains(\"null\", StringComparer.Ordinal))\n"
        "                {\n"
        "                    final.Add(\"null\");\n"
        "                }",
        "                final.Add(\"null\");",
        ["DoesNotDuplicateNullInTheTypeListOfAWrappedNullOnlyProjection"],
    ),
    (
        "M3 父对象 required 由可缺席推出",
        "                                if (value.AcceptsMissing == MissingAcceptance.Rejects)",
        "                                if (value.AcceptsMissing == MissingAcceptance.Accepts)",
        ["DerivesRequiredParentFieldsFromFallbackValidationNotOnlyMetaRequired", "PreservesOmissionAndNullAcceptance"],
    ),
    (
        "M4 联合分支用 effectful 顶替 mutating",
        "                            rewrites |= variants[index].Mutating;",
        "                            rewrites |= variants[index].Effectful;",
        ["KeepsAnyOfWhenAnEarlierPrimitiveTransformBranchCannotWriteBackIntoTheInput"],
    ),
    (
        "M5 元组下限取全部位",
        "                                floor = index + 1;",
        "                                floor = values.Count;",
        ["KeepsNativeContainerBehaviorForArraysDictionariesAndTuples"],
    ),
    (
        "M6 数组忽略元素自带的默认值",
        "                        if (working.Min is { } minimum && node.Inner?.Meta.Default is null)",
        "                        if (working.Min is { } minimum)",
        ["KeepsNativeContainerBehaviorForArraysDictionariesAndTuples"],
    ),
    (
        "M7 对象常量的 required 不排除 null 值成员",
        "                    if (!InheritedNames.Contains(name, StringComparer.Ordinal) && members[name] is not null)",
        "                    if (!InheritedNames.Contains(name, StringComparer.Ordinal) && members[name] is null)",
        ["MatchesNativeNullableConstantObjectMembers"],
    ),
    (
        "M8 对象常量的额外成员写成 string",
        "                map.Set(\"additionalProperties\", Schema(\"type\", \"null\"));",
        "                map.Set(\"additionalProperties\", Schema(\"type\", \"string\"));",
        ["PermitsExpressionsInsideStructuredConstants"],
    ),
    (
        "M9 正则可移植性闸门被短路",
        "                if (owner._portablePattern(pattern.Source, pattern.Flags))",
        "                if (pattern.Source.Length >= 0)",
        ["DoesNotEmitUnsafeFlaglessRegexConstraints"],
    ),
    (
        "M10 lazy 元数据传播只认内外都写了",
        "            (outer.Required && !inner.Required)",
        "            (outer.Required && inner.Required)",
        ["PreservesEffectiveCachedLazyMetadataInsteadOfApplyingLaterOuterRequiredness"],
    ),
    (
        "M11 volatile 的位置检查反过来",
        "            if (meta.Volatile && blocked)",
        "            if (meta.Volatile && !blocked)",
        ["RejectsVolatileFieldsWithoutAFixedNonvolatileParentPath"],
    ),
    (
        "M12 exact 不看本节点的 limitation",
        "            var exact = inputLimitations.Count == 0 && exactChildren;",
        "            var exact = exactChildren;",
        ["DoesNotRunTransformCallbacksAndMarksTheirValidationPartial"],
    ),
    (
        "M13 字典严格模式只认 strict",
        "                            if (!totalString && (strict || key.Effectful))",
        "                            if (!totalString && strict)",
        ["AllowsOriginalDictionaryValuesAffectedByKeyCollisions"],
    ),
    (
        "M14 默认值不再拿去跑校验",
        "                acceptsMissing = JsonSchemaMatch.Matches(core, fallback)\n"
        "                    ? MissingAcceptance.Accepts\n"
        "                    : MissingAcceptance.Rejects;",
        "                acceptsMissing = MissingAcceptance.Accepts;",
        ["PreservesOmissionAndNullAcceptance"],
    ),
    (
        "M15 委托被当成 JSON 值",
        "            case Delegate:\n"
        "                throw new InvalidOperationException(\"schema annotation is not JSON-compatible\");",
        "            case Delegate:\n                return;",
        ["OmitsNonJsonDefaultsWithAnExplicitPartialAnnotation"],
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
    code, out = run(["dotnet", "build", TESTS, "--nologo"], timeout=420)
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return None

    for attempt in ("第一次", "重跑"):
        _, out = run(
            ["dotnet", "test", TESTS, "--no-build", "--nologo", "--filter", FILTER],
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

    if baseline() is None:
        return 4

    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    verdicts = []
    global IN_FLIGHT
    for label, old, new, expected in selected():
        IN_FLIGHT = label
        restore()
        target = SRC / MAIN
        if not target.exists():
            print(f"{label}: INVALID -- {MAIN} not found", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        text = target.read_text(encoding="utf-8")
        if text.count(old) != 1:
            print(f"{label}: INVALID -- fragment occurs {text.count(old)} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(text.replace(old, new, 1), encoding="utf-8")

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
