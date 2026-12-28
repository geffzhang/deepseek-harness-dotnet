r"""§1173 变异：C313 绑定命名空间与错误类可移植标识符校验的必要子集。

判据：Dsh.Ptc.Runtime.Tests 本刀新增 14 个 test case
（T2567 五行、T2568 一行、T2569 四行、T2570 三行、T2571 一行）。
按用户口径只实跑本脚本必要子集。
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
    "rt": (
        REPO / "test/Dsh.Ptc.Runtime.Tests/Dsh.Ptc.Runtime.Tests.csproj",
        "Dsh.Ptc.Runtime.Tests",
        None,
    ),
}

NAMES = {
    2562: "PtcBindingValidationTests.T2562AReservedBindingGlobalIsRejectedBeforeExecution",
    2565: "PtcBindingValidationTests.T2565AnUnusableErrorMemberIsRejected",
    2567: "PtcBindingValidationTests.T2567RejectsUnusableBindingGlobals",
    2569: "PtcBindingValidationTests.T2569RejectsUnusableErrorClassNames",
    2570: "PtcBindingValidationTests.T2570RejectsUnusableErrorMemberProperties",
    2571: "PtcBindingValidationTests.T2571RejectsTwoInjectedConstructorsWithTheSameName",
}
FLAKY: set[str] = set()
COLLATERAL: dict[str, set[str]] = {}

RUNTIME = REPO / "src/Dsh.Ptc.Runtime/PtcRuntime.cs"

GLOBAL_IDENT = '''            RequireUsableIdentifier(ns.Global, "binding global");'''
GLOBAL_IDENT_NOOP = '''            // binding global identifier check disabled'''

GLOBAL_RESERVED = '''            if (PortableIdentifiers.ReservedBindingGlobals.Contains(ns.Global))'''
GLOBAL_RESERVED_WRONG = '''            if (PortableIdentifiers.ReservedErrorMembers.Contains(ns.Global))'''

DUP_CLASS = '''            if (bindings.ContainsKey(descriptor.Name) || !errorClassNames.Add(descriptor.Name))'''
DUP_CLASS_NOOP = '''            if (bindings.ContainsKey(descriptor.Name))'''

CLASS_IDENT = '''            RequireUsableIdentifier(descriptor.Name, "binding error class");'''
CLASS_IDENT_NOOP = '''            // binding error class identifier check disabled'''

MEMBER_GUARD = '''            if (member.Length == 0
                || PortableIdentifiers.ReservedErrorMembers.Contains(member)
                || PortableIdentifiers.DunderMember.IsMatch(member))'''
MEMBER_GUARD_NOOP = '''            if (member.Length == 0
                || PortableIdentifiers.ReservedErrorMembers.Contains(member)
                || PortableIdentifiers.ReservedErrorMembers.Contains(member + "x"))'''

MUTATIONS = [
    ("M1173-A", RUNTIME, GLOBAL_IDENT, GLOBAL_IDENT_NOOP, {NAMES[2567]}),
    ("M1173-B", RUNTIME, GLOBAL_RESERVED, GLOBAL_RESERVED_WRONG, {NAMES[2562], NAMES[2567]}),
    ("M1173-C", RUNTIME, DUP_CLASS, DUP_CLASS_NOOP, {NAMES[2571]}),
    ("M1173-D", RUNTIME, CLASS_IDENT, CLASS_IDENT_NOOP, {NAMES[2569]}),
    ("M1173-E", RUNTIME, MEMBER_GUARD, MEMBER_GUARD_NOOP, {NAMES[2565], NAMES[2570]}),
]

FAIL_RE = re.compile(r"^\s+(Dsh\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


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
    path = LOGDIR / f"mut1173_{target}_stdout.log"
    with path.open("wb") as sink:
        proc = subprocess.Popen(
            [str(exe_of(target))], cwd=str(REPO), stdout=sink, stderr=subprocess.STDOUT,
        )
        try:
            proc.wait(timeout=420)
            code = proc.returncode
        except subprocess.TimeoutExpired:
            subprocess.run(["taskkill", "/F", "/T", "/PID", str(proc.pid)],
                           capture_output=True, text=True, timeout=30)
            try:
                proc.wait(timeout=30)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.wait(timeout=10)
            code = -1
    return code, path.read_text(encoding="utf-8", errors="replace")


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
                code, out = build("rt")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("rt")
                (LOGDIR / f"mut1173_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("rt", output)
                verdict = "RED" if actual else "TIMEOUT" if run_code == -1 else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build("rt")
    run_code, output = run("rt") if restore_code == 0 else (1, "")
    baseline_total = total_of(output)
    baseline_reds = reds("rt", output)
    baseline_ok = restore_code == 0 and run_code == 0 and not (baseline_reds - FLAKY)
    print(f"RESTORE rt build={restore_code} run={run_code} baseline_ok={baseline_ok} total={baseline_total} reds={sorted(baseline_reds)}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(output[-800:])
    restore_ok = baseline_ok

    ok = restore_ok
    for label, expected, actual, verdict in rows:
        expected = set(expected) | COLLATERAL.get(label, set()) | FLAKY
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
