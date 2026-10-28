r"""§161/B4.23a 的变异测试（`PatternPortability`，上游 `config-schema/pattern.ts`）。

沿用的硬要求（理由见 `mutate_boothost.py` 头注）：先验基线再拍快照、整文件复制 ＋ `os.utime`、
片段次数 ≠ 1 记 INVALID、`--no-incremental`、**没有汇总行不许判**（BROKEN）、SIGTERM 先还原。

各打一条通道：

  M1  标志位不挡（JSON Schema 的 pattern 表达不了 `i` / `g` / `m`）
  M2  删掉"带 `u` 就能解析即返回"那条捷径
  M3  字符类取反也当可移植（把半个代理对收进来）
  M4  宽集合的量词不限次数（两个就能各吃半个代理对）
  M5  宽集合的量词不管词边界断言（`\b` 能落在代理对中间）
  M6  删掉"孤零零一个宽集合"那条特例
  M7  `BroadSet` 认成不取反的那三个（`\d` 变宽、`\D` 变不宽）
  M8  区间不查代理块（两端都在 BMP 就够了）
  M9  单个字符不查代理块（孤立代理也算 BMP）
  M10 `SchemaPattern` 重载读错字段
  M11 解析不过时返回"可移植"（而不是降级）
  M12 量词区间不查顺序（`a{2,1}` 也收）

⚠️ 三条**不写**，都是"在本仓造不出差别"，不是"判据没判住"：

  · **`signature(native) === signature(unicode)` 那半句**：本仓没有实现 Annex B
    （不带 `u` 时 `\u{…}` / `{` / `}` 的宽容解释），于是两种解析一旦不同，
    差异必然落在 astral 码点或代理块上——而那两者 `bmpOnly` 也都判 false。
    换句话说这条比较在当前实现里是**冗余**的；保留它是照抄上游的顺序与形状，
    但它不是一条能红的判据。（若哪天补了 Annex B，`\u{1F600}` 不带 `u` 会变成
    "字面量 u ＋ 一串字符"——全是 BMP——那时它才真正起作用。）

  · **不带 `u` 时 `{` / `}` / `]` 当字面量**（Annex B）：带 `u` 的那次解析先跑、
    语法错当场返回 false，所以这些构造永远走不到第二次解析（Node 实测
    `/a{/u`、`/]/u`、`/}/u` 全是 SyntaxError，不带 `u` 的三个都过）。
    实现里因此**没有**那几个分支，也不该有。

  · **`\p{L}` / `(?<x>a)` / `(a)\1` 的"可移植"那一侧**：上游带 `u` 时给 true，
    本仓一律给 false（`C223`），那一侧在本仓不存在，改变异只会把已经红的弄得更红。
"""

import os
import signal
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SRC = REPO / "src" / "Dsh.Boot.AppBoot"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-pattern-pristine")
LOCK = PRISTINE.parent / "mut-pattern.lock"

TESTS = str(REPO / "test" / "Dsh.Boot.AppBoot.Tests" / "Dsh.Boot.AppBoot.Tests.csproj")

MAIN = "PatternPortability.cs"

IN_FLIGHT = ""

MUTATIONS = [
    (
        "M1 标志位不挡",
        "        if (flags.Length != 0 && !string.Equals(flags, \"u\", StringComparison.Ordinal))",
        "        if (flags.Length < 0 && !string.Equals(flags, \"u\", StringComparison.Ordinal))",
        ["RejectsFlagsThatJsonSchemaPatternsCannotExpress"],
    ),
    (
        "M2 删掉带 u 的那条捷径",
        "        if (flags.Length != 0)\n        {\n            return true;\n        }",
        "        if (flags.Length != 0 && withFlag.Alternatives.Count < 0)\n        {\n            return true;\n        }",
        ["TrustsAnyParsablePatternThatAlreadyCarriesTheUnicodeFlag"],
    ),
    (
        "M3 字符类取反也放行",
        "        ClassNode group => !group.Negate && group.Elements.TrueForAll(BmpOnly),",
        "        ClassNode group => group.Elements.TrueForAll(BmpOnly),",
        ["RejectsNegatedCharacterClasses"],
    ),
    (
        "M4 宽集合量词不限次数",
        "                if (wordAssertion || ++broadRepetitions != 1)",
        "                if (wordAssertion || ++broadRepetitions < 1)",
        ["AllowsAtMostOneBroadRepetitionAndForbidsItBesideAWordAssertion"],
    ),
    (
        "M5 宽集合量词不管词边界",
        "                if (wordAssertion || ++broadRepetitions != 1)",
        "                if (++broadRepetitions != 1)",
        ["AllowsAtMostOneBroadRepetitionAndForbidsItBesideAWordAssertion"],
    ),
    (
        "M6 删掉孤零零宽集合那条特例",
        "        if (alternative.Elements.Count == 1 && alternative.Elements.Exists(BroadSet))",
        "        if (alternative.Elements.Count == 2 && alternative.Elements.Exists(BroadSet))",
        ["DistinguishesALoneBroadSetFromTheSameSetBesideOtherElements"],
    ),
    (
        "M7 BroadSet 认成不取反的那三个",
        "                && set.Negate));",
        "                && !set.Negate));",
        ["DistinguishesALoneBroadSetFromTheSameSetBesideOtherElements"],
    ),
    (
        "M8 区间不查代理块",
        "        RangeNode range => Bmp(range.Min) && Bmp(range.Max) && (range.Max < 0xD800 || range.Min > 0xDFFF),",
        "        RangeNode range => Bmp(range.Min) && Bmp(range.Max),",
        ["RejectsARangeThatSpansTheSurrogateBlock"],
    ),
    (
        "M9 单个字符不查代理块",
        "        CharacterNode character => Bmp(character.Value),",
        "        CharacterNode character => character.Value <= 0xFFFF,",
        ["RejectsAstralCharactersWhoseShapeDiffersBetweenTheTwoParses"],
    ),
    (
        "M10 SchemaPattern 重载读错字段",
        "        return IsPortable(pattern.Source, pattern.Flags);",
        "        return IsPortable(pattern.Flags, pattern.Source);",
        ["ReadsTheSourceAndFlagsOffTheSchemaPattern"],
    ),
    (
        "M11 解析不过时返回可移植",
        "        catch (PatternSyntaxException)\n        {\n            return false;\n        }\n\n"
        "        // 带 `u` 的正则与 JSON Schema 的语义一致，能解析就可以原样写出去。",
        "        catch (PatternSyntaxException)\n        {\n            return true;\n        }\n\n"
        "        // 带 `u` 的正则与 JSON Schema 的语义一致，能解析就可以原样写出去。",
        ["ReportsSyntaxErrorsAsNotPortableWhateverTheFlagSays"],
    ),
    (
        "M12 量词区间不查顺序",
        "            if (max < min)",
        "            if (min < 0)",
        ["ReportsUnparsablePatternsAsNotPortable"],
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
            names.append(stripped.split()[1].split("(")[0])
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
    return run(["dotnet", "test", TESTS, "--no-build", "--nologo"], timeout=300)


def baseline():
    code, out = run(["dotnet", "build", TESTS, "--nologo"], timeout=420)
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return None

    for attempt in ("第一次", "重跑"):
        _, out = run(["dotnet", "test", TESTS, "--no-build", "--nologo"], timeout=300)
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
