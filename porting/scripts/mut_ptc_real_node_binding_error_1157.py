r"""§1157 变异：C313 真 Node REPL 错误类描述符、异步异常结算与过期回调拒绝必要子集。

判据：Dsh.Tools.Tests 本刀新增 3 个 test case（PtcRealNodePersistentTests
T2909、T2910、T2911）。按用户口径只实跑本脚本必要子集。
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
    2909: f"{SUITE}.T2909RealNodeUsesCurrentErrorDescriptorThroughSavedBindingAndKeepsConstructorIdentity",
    2910: f"{SUITE}.T2910RealNodeSettlesAsynchronousExceptionOnceWhileLaterEvaluationAwaitsTool",
    2911: f"{SUITE}.T2911RealNodeRejectsCompletedEvaluationCallbackWithoutConsumingNextBindingIdentity",
}

BUNDLE = REPO / "src/Dsh.Tools/Assets/ptc-runtime-node/persistent-process.js"
CONTROL = REPO / "src/Dsh.Tools/PtcPersistentKernelControl.cs"
HOST = REPO / "src/Dsh.Tools/PtcPersistentKernelHost.cs"

# A：宿主剥离绑定命名空间的 errorClass 描述符。
HOST_ERROR_CLASSES = """            if (ns.ErrorClass is { } errorClass) result[global] = errorClass;"""
HOST_ERROR_CLASSES_NOOP = """            _ = ns.ErrorClass;"""

# B：控制机派发 run 帧时永不命中 errorClass。
CONTROL_ERROR_CLASS = """            if (evaluation.ErrorClasses.TryGetValue(binding.Key, out var errorClass))"""
CONTROL_ERROR_CLASS_NOOP = """            if (evaluation.ErrorClasses.TryGetValue("missing", out var errorClass))"""

# C：REPL 上下文不复用同名错误类，同请求跨求值构造器身份漂移。
REUSE_CLASS = """\t\t\t\t\tif (previous?.name === descriptor.name && previous.memberNameProperty === descriptor.memberNameProperty) continue;"""
REUSE_CLASS_NOOP = """\t\t\t\t\tif (previous?.name === "__never__") continue;"""

# D：求值结算失去一次性门，旧的挂起续体会二次结算已完成的求值。
FINISH_GUARD = """\t\t\t\tif (!evaluation.active) return;"""
FINISH_GUARD_NOOP = """\t\t\t\tif (evaluation === void 0) return;"""

# E：绑定端口按全局在飞求值而不是本次调用所属求值判断活跃，过期回调可继续发调用帧。
POST_ACTIVE = """\t\t\tif (!evaluation?.active) throw new Error("PTC evaluation has ended; call this function from a new run_code evaluation");"""
POST_ACTIVE_NOOP = """\t\t\tif (!current?.active) throw new Error("PTC evaluation has ended; call this function from a new run_code evaluation");"""

MUTATIONS = [
    ("M1157-A", HOST, HOST_ERROR_CLASSES, HOST_ERROR_CLASSES_NOOP, {NAMES[2909]}),
    ("M1157-B", CONTROL, CONTROL_ERROR_CLASS, CONTROL_ERROR_CLASS_NOOP, {NAMES[2909]}),
    ("M1157-C", BUNDLE, REUSE_CLASS, REUSE_CLASS_NOOP, {NAMES[2909]}),
    ("M1157-D", BUNDLE, FINISH_GUARD, FINISH_GUARD_NOOP, {NAMES[2910]}),
    ("M1157-E", BUNDLE, POST_ACTIVE, POST_ACTIVE_NOOP, {NAMES[2911]}),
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
    originals = {p: read(p) for _, p, _, _, _ in MUTATIONS}
    for label, src, anchor, replacement, _ in MUTATIONS:
        if originals[src][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[src][0].count(anchor)} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build("tools")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("tools")
                (LOGDIR / f"mut1157_{label}.log").write_text(output, encoding="utf-8")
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
        good = verdict == "RED" and expected == actual
        ok &= good
        print(
            f"{label}: {verdict} missed={sorted(expected-actual)} "
            f"extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}"
        )
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
