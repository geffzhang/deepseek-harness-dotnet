r"""§1155 变异：C313 真 Node REPL 保留状态与绑定语义必要子集。

判据：Dsh.Tools.Tests 本刀新增 3 个 test case（PtcRealNodePersistentTests
T2903、T2904、T2905）。按用户口径只实跑本脚本必要子集。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")

TARGETS = {
    "tools": (
        REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj",
        "Dsh.Tools.Tests",
        None,
    ),
}

SUITE = "PtcRealNodePersistentTests"
NAMES = {
    2903: f"{SUITE}.T2903RealNodeRetainsDeclarationsClosuresObjectIdentityAndImports",
    2904: f"{SUITE}.T2904RealNodeRetainsImplicitGlobalsAndIsolatesLateCallbackException",
    2905: f"{SUITE}.T2905RealNodeUsesCurrentHostBindingsThroughSavedFunctionReferences",
}
NAMES_2890 = f"{SUITE}.T2890RealNodeRetainsVariablesAndCapturesConsoleLogsAcrossEvaluations"
NAMES_2891 = f"{SUITE}.T2891RealNodeCallsBindingsAndKeepsCallerAsyncLocalAcrossEvaluations"
NAMES_2892 = f"{SUITE}.T2892RealNodeAttributesRawStreamsToActiveEvaluationOnly"
NAMES_2898 = f"{SUITE}.T2898RealNodeAssetsAndBootstrapArgsResolveVerbatimUpstreamExecutionBody"

BUNDLE = REPO / "src/Dsh.Tools/Assets/ptc-runtime-node/persistent-process.js"

# A：真 Node 求值前不再剥离 TypeScript 语法。
STRIP = """\t\t\t\t\tstripped = stripTypeScriptTypes(data.code);"""
STRIP_NOOP = """\t\t\t\t\tstripped = data.code;"""

# B：同时拆掉输出写入与求值结算的双层活跃门，迟到回调异常可二次结算并污染后续求值。
FINISH_ACTIVE = """\t\t\tfinish(result) {
\t\t\t\tif (!evaluation.active) return;"""
FINISH_ACTIVE_NOOP = """\t\t\tfinish(result) {
\t\t\t\tvoid evaluation;"""
OUTPUT_ACTIVE = """\t\tif (current?.active && message) current.finish("""
OUTPUT_ACTIVE_NOOP = """\t\tif (current && message) current.finish("""

# C：不清洗子进程环境，process.env 不再为空。
CLEAR_ENV = """\tclearProgramEnvironment(processState);"""
CLEAR_ENV_NOOP = """\tvoid processState;"""

# D：不再把本次求值的绑定命名空间安装到 REPL 上下文。
NAMESPACE_DEFINE = """\t\t\t\t\tObject.defineProperty(repl.context, namespace.global, {
\t\t\t\t\t\tconfigurable: true,
\t\t\t\t\t\tvalue: namespaces[index]
\t\t\t\t\t});"""
NAMESPACE_DEFINE_NOOP = """\t\t\t\t\tvoid namespaces[index];"""

# E：REPL console 不再接到当前求值的日志账本。
CONSOLE_SHIM = """\trepl.context.console = makeConsoleShim(logSink);"""
CONSOLE_SHIM_NOOP = """\t// console shim detached"""

# 账本记载的历史偶发抖动（非本脚本同因项）：按用户要求补登进 expected，
# 并作为可缺席项不参与“必中”判定，避免无抖动轮因 missed 误判。
FLAKY = {
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
}

MUTATIONS = [
    ("M1155-A", BUNDLE, [(STRIP, STRIP_NOOP)],
     {NAMES[2903], NAMES_2890, NAMES_2898} | FLAKY),
    ("M1155-B", BUNDLE, [(FINISH_ACTIVE, FINISH_ACTIVE_NOOP), (OUTPUT_ACTIVE, OUTPUT_ACTIVE_NOOP)],
     {NAMES[2904]}),
    ("M1155-C", BUNDLE, [(CLEAR_ENV, CLEAR_ENV_NOOP)],
     {NAMES[2903], NAMES_2890}),
    ("M1155-D", BUNDLE, [(NAMESPACE_DEFINE, NAMESPACE_DEFINE_NOOP)],
     {NAMES[2905], NAMES_2891}),
    ("M1155-E", BUNDLE, [(CONSOLE_SHIM, CONSOLE_SHIM_NOOP)],
     {NAMES[2903], NAMES_2890, NAMES_2892}),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def build(target: str) -> tuple[int, str]:
    project, _, _ = TARGETS[target]
    cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(
        cmd, cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run(target: str) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(exe_of(target))], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=240,
        )
    except subprocess.TimeoutExpired as error:
        tail = error.stdout or b""
        if isinstance(tail, bytes):
            tail = tail.decode("utf-8", errors="replace")
        return -1, tail + "\nTIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(target: str, output: str) -> set[str]:
    _, name, _ = TARGETS[target]
    prefix = f"{name}."
    result = set()
    for full in FAIL_RE.findall(output):
        result.add(full[len(prefix):] if full.startswith(prefix) else full)
    return result


def total_of(output: str) -> int | None:
    m = re.search(r"Total:\s*(\d+),", output)
    return int(m.group(1)) if m else None


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        raw = handle.read()
    newline = "\r\n" if "\r\n" in raw else "\n"
    return raw.replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    # 原子替换：磁盘瞬时写满时不会把源文件截断成 0 字节。
    payload = text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")
    tmp = path.with_name(path.name + ".mut-tmp")
    try:
        with tmp.open("wb") as handle:
            handle.write(payload)
        os.replace(tmp, path)
    finally:
        if tmp.exists():
            tmp.unlink()


def main() -> int:
    originals = {p: read(p) for p in {entry[1] for entry in MUTATIONS}}
    for label, src, pairs, _ in MUTATIONS:
        for anchor, replacement in pairs:
            if originals[src][0].count(anchor) != 1 or anchor == replacement:
                print(f"ANCHOR {label}: hits={originals[src][0].count(anchor)} noop={anchor == replacement}")
                return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, path, pairs, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            mutated = original
            for anchor, replacement in pairs:
                mutated = mutated.replace(anchor, replacement, 1)
            write(path, mutated, newline)
            try:
                code, out = build("tools")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("tools")
                (LOGDIR / f"mut1155_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("tools", output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build("tools")
    run_code, output = run("tools") if restore_code == 0 else (1, "")
    baseline_total = total_of(output)
    baseline_ok = restore_code == 0 and run_code == 0 and not reds("tools", output)
    print(f"RESTORE tools build={restore_code} run={run_code} baseline_ok={baseline_ok} total={baseline_total}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(output[-800:])
    restore_ok = baseline_ok

    ok = restore_ok
    for label, expected, actual, verdict in rows:
        required = expected - FLAKY
        missed = required - actual
        extra = actual - expected
        good = verdict == "RED" and not missed and not extra
        ok &= good
        print(
            f"{label}: {verdict} missed={sorted(missed)} "
            f"extra={sorted(extra)} {'OK' if good else 'NOT-DISCRIMINATING'}"
        )
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
