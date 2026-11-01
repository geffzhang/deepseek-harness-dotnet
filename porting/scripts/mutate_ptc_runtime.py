"""§207 的变异测试（B3.9e：`ptc-runtime` 的服务定义）。

模板与硬要求照 §206 那份（`mutate_checkpoint.py`）：先 `rmtree` 再 `snapshot()`、
变异后 `--no-incremental` 重建、跑重建出来的那个 exe、输出走**文件重定向**、
末尾从 pristine 还原并重建。**基线绿了才拍快照。**

与上一片的两处差别：

1. **被测源有三个文件**（`PtcTypes.cs` / `PortableIdentifiers.cs` / `PtcRuntime.cs`），
   但只有一个测试工程。
2. **有 2 条判据本片打不动，如实记账**：判据 6（失败是结果字段而不是拒绝）与判据 7
   （预中止 → abort 结论）判的是 **provider 侧**的行为，而本仓一个 provider 都没有
   （执行侧 B6+）。它们的错法只能写在夹具里，改夹具不叫变异。这两条是"形状钉子"：
   等执行侧那片落地之后，它们的变异才存在。

  T1   绑定全局集合少了 `__debug__`
  T2   错误成员集合多了 `code`
  T3   dunder 正则允许空中间（`.*`）
  T4   dunder 正则用 `$` 而不是 `\\z`
  T5   保留字集合少了 `lambda`
  T6   保留字集合多了宿主语言关键字 `namespace`
  T7   基类构造不注册服务
  T8   `ReleaseAsync` 默认实现改成抛
  T9   `ProgramFormat` 默认改成 `repl`
  T10  `ExecutionInstructions` 默认不是空串
  T11  `Timeout` 默认不是 null
  T12  `worker-exit` 的拼法写成 `worker_exit`
  T13  词表之外的枚举值不抛、猜一个拼法
  T14  `TryParse` 对认不出的拼法返回真

⚠️ **T7 会同时打红 3 条**（5 / 8 / 9）：服务根本没注册，于是"能取到""卸载后消失"
"第二次注册被拒"三条都失去前提——这是**同一个因**，不是覆盖好。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]

SOURCES = [
    REPO / "src" / "Dsh.Ptc.Runtime",
]

SUITES = {
    "ptc": (
        REPO / "test" / "Dsh.Ptc.Runtime.Tests" / "Dsh.Ptc.Runtime.Tests.csproj",
        REPO / "test" / "Dsh.Ptc.Runtime.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Ptc.Runtime.Tests.exe",
    ),
}

PRISTINE = REPO / "porting" / "scripts" / "mut-ptc-pristine"
LOCK = PRISTINE.parent / "mut-ptc.lock"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

# ── 判据名字（只留方法名） ────────────────────────────────────────────────
K_BINDING_GLOBALS = "ReservedBindingGlobalsCoversEachBackendOwnedSlot"
K_ERROR_MEMBERS = "ReservedErrorMembersCoversTheJsErrorAndPythonExceptionProtocolMembers"
K_DUNDER = "DunderMemberMatchesDunderFormNamesOnly"
K_RESERVED_WORDS = "ReservedWordsIsTheUnionOfEcmaScriptAndPythonReservedWords"
K_API = "RegistersAsPtcRuntimeAndServesTheAbstractApi"
K_FAILED_RUN = "ReportsAFailedRunAsAnErrorFieldOnAResolvedResultNeverARejection"
K_PRE_ABORTED = "ReportsAPreAbortedSignalAsAnAbortFailure"
K_DISPOSAL = "IsRemovedFromTheContextWhenTheProvidingFiberDisposes"
K_DUPLICATE = "RejectsASecondImplementationInTheSameContext"
K_TRAILING_NEWLINE = "DunderMemberDoesNotAcceptATrailingNewline"
K_HOST_KEYWORDS = "DoesNotReserveTheHostLanguageKeywords"
K_NEVER_ASSERTED = "DefaultsTheCapabilitiesUpstreamNeverAsserts"
K_WIRE_ROUND_TRIP = "FailureKindsRoundTripTheirWireSpellings"
K_OUT_OF_VOCABULARY = "RejectsAFailureKindOutsideTheVocabulary"

PTC = "ptc#PtcRuntimeTests"

# 每一条：(标题, [(文件名, 原文, 变异体)], 预期命中, suite)
MUTATIONS = [
    (
        "T1 绑定全局集合少 __debug__",
        [("PortableIdentifiers.cs",
          '''        "__debug__",
''',
          '''''')],
        [K_BINDING_GLOBALS],
        PTC,
    ),
    (
        "T2 错误成员集合多了 code",
        [("PortableIdentifiers.cs",
          '''        "add_note",
    }.ToFrozenSet''',
          '''        "add_note",
        "code",
    }.ToFrozenSet''')],
        [K_ERROR_MEMBERS],
        PTC,
    ),
    (
        "T3 dunder 正则允许空中间",
        [("PortableIdentifiers.cs",
          '''@"\\A__.+__\\z"''',
          '''@"\\A__.*__\\z"''')],
        [K_DUNDER],
        PTC,
    ),
    (
        "T4 dunder 正则用 $ 而不是 \\z",
        [("PortableIdentifiers.cs",
          '''@"\\A__.+__\\z"''',
          '''@"^__.+__$"''')],
        [K_TRAILING_NEWLINE],
        PTC,
    ),
    (
        "T5 保留字集合少了 lambda",
        [("PortableIdentifiers.cs",
          '''"is", "lambda", "nonlocal",''',
          '''"is", "nonlocal",''')],
        [K_RESERVED_WORDS],
        PTC,
    ),
    (
        "T6 保留字集合多了 namespace",
        [("PortableIdentifiers.cs",
          '''"in", "instanceof", "new",''',
          '''"in", "instanceof", "namespace", "new",''')],
        [K_HOST_KEYWORDS],
        PTC,
    ),
    (
        "T7 基类构造不注册服务",
        [("PtcRuntime.cs",
          '''        ctx.Provide(ServiceName, this);''',
          '''        _ = ctx;''')],
        [K_API],
        PTC,
    ),
    (
        "T8 ReleaseAsync 默认实现改成抛",
        [("PtcRuntime.cs",
          '''        _ = owner;
        return Task.CompletedTask;''',
          '''        _ = owner;
        throw new InvalidOperationException("mutant");''')],
        [K_API],
        PTC,
    ),
    (
        "T9 ProgramFormat 默认改成 repl",
        [("PtcRuntime.cs",
          '''    public virtual string ProgramFormat => FunctionBodyProgramFormat;''',
          '''    public virtual string ProgramFormat => ReplProgramFormat;''')],
        [K_API],
        PTC,
    ),
    (
        "T10 ExecutionInstructions 默认不是空串",
        [("PtcRuntime.cs",
          '''    public virtual string ExecutionInstructions => string.Empty;''',
          '''    public virtual string ExecutionInstructions => "mutant";''')],
        [K_NEVER_ASSERTED],
        PTC,
    ),
    (
        "T11 Timeout 默认不是 null",
        [("PtcRuntime.cs",
          '''    public virtual PtcRuntimeTimeout? Timeout => null;''',
          '''    public virtual PtcRuntimeTimeout? Timeout => new(1, 2);''')],
        [K_NEVER_ASSERTED],
        PTC,
    ),
    (
        "T12 worker-exit 拼法写成 worker_exit",
        [("PtcTypes.cs",
          '''        PtcFailureKind.WorkerExit => "worker-exit",''',
          '''        PtcFailureKind.WorkerExit => "worker_exit",''')],
        [K_WIRE_ROUND_TRIP],
        PTC,
    ),
    (
        "T13 词表之外的枚举值不抛",
        [("PtcTypes.cs",
          '''        _ => throw new ArgumentOutOfRangeException(
            nameof(kind),
            kind,
            "not a PTC failure kind: the wire spelling would be invented"),''',
          '''        _ => "exception",''')],
        [K_OUT_OF_VOCABULARY],
        PTC,
    ),
    (
        "T14 TryParse 对认不出的拼法返回真",
        [("PtcTypes.cs",
          '''            default:
                kind = default;
                return false;''',
          '''            default:
                kind = default;
                return true;''')],
        [K_WIRE_ROUND_TRIP],
        PTC,
    ),
]


def target_of(filename):
    for source in SOURCES:
        if (source / filename).exists():
            return source
    raise SystemExit(f"missing file: {filename}")


def run(command, timeout=None, cwd=None):
    """跑一条命令，输出**重定向到文件**再读（接管道会挂住，§196）。"""
    log = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-ptc-run.txt"
    with log.open("wb") as handle:
        try:
            code = subprocess.run(
                command,
                stdout=handle,
                stderr=subprocess.STDOUT,
                timeout=timeout,
                cwd=cwd,
                check=False,
            ).returncode
        except subprocess.TimeoutExpired:
            return 124, log.read_text(encoding="utf-8", errors="replace")
    return code, log.read_text(encoding="utf-8", errors="replace")


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    for index, source in enumerate(SOURCES):
        bucket = PRISTINE / f"{index:02d}-{source.name}"
        bucket.mkdir(parents=True)
        for path in source.glob("*.cs"):
            shutil.copy2(path, bucket / path.name)


def restore():
    for index, source in enumerate(SOURCES):
        for path in (PRISTINE / f"{index:02d}-{source.name}").iterdir():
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
    return None


def check_fragments():
    problems = 0
    for label, patches, _expected, suite in MUTATIONS:
        if suite.partition("#")[0] not in SUITES:
            print(f"{label}: UNKNOWN SUITE {suite}", flush=True)
            problems += 1
        for filename, old, _new in patches:
            try:
                target = target_of(filename) / filename
            except SystemExit as error:
                print(f"{label}: {error}", flush=True)
                problems += 1
                continue
            count = target.read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x in {filename}: {old.strip()[:70]!r}", flush=True)
                problems += 1
    print(f"fragment check: {len(MUTATIONS)} mutations, {problems} problems", flush=True)
    return 0 if problems == 0 else 6


def baseline(suites):
    """选中的判据工程都要绿：任何一格红着，后面每一格的红都不可信。"""
    verdicts = {}
    for suite in sorted(suites):
        project, runner = SUITES[suite.partition("#")[0]]
        code, out = run(["dotnet", "build", str(project), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            print(f"BASELINE BUILD FAILED ({suite}) -- aborting", flush=True)
            print(out[-3000:], flush=True)
            return None

        found = None
        for attempt in (1, 2):
            code, out = run([str(runner)], timeout=180, cwd=REPO)
            found = summary(out)
            print(f"BASELINE {suite} (attempt {attempt}): "
                  f"{found.group(0) if found else '<no summary line>'}", flush=True)
            if code == 0 and found is not None:
                break
            found = None

        if found is None:
            print(f"BASELINE IS RED ({suite}) -- aborting", flush=True)
            print(out[-3000:], flush=True)
            return None
        verdicts[suite] = found
    return verdicts


def run_all():
    for image in ("Dsh.Ptc.Runtime.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    chosen = [entry for entry in MUTATIONS if not ONLY or entry[0].split()[0] in ONLY]
    suites = {entry[3] for entry in chosen}

    if baseline(suites) is None:
        return 4

    snapshot()
    total = sum(1 for bucket in PRISTINE.iterdir() for _ in bucket.iterdir())
    print(f"pristine snapshot: {total} files over {len(SOURCES)} dirs", flush=True)

    verdicts = []
    for label, patches, expected, suite in chosen:
        restore()

        bad = None
        for filename, old, new in patches:
            target = target_of(filename) / filename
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

        base, _, klass = suite.partition("#")
        project, runner = SUITES[base]
        code, out = run(["dotnet", "build", str(project), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            errors = [line.strip() for line in out.splitlines() if " error " in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        command = [str(runner)]
        if klass:
            command += ["-class", f"{runner.stem}.{klass}"]
        code, out = run(command, timeout=180, cwd=REPO)
        if code == 124:
            for image in ("Dsh.Ptc.Runtime.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        landed = [name for name in expected if name in reds]
        state = "RED" if code != 0 or reds else "GREEN"
        print(f"{label}: {state} | failed={reds} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    after = baseline(suites)
    print(f"RESTORE: {'ok' if after else 'FAILED'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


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


if __name__ == "__main__":
    sys.exit(main())
