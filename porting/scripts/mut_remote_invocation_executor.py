"""§729 定向变异：远端执行器的 receiver/绑定/invoker 三道门各有牙齿。

M71 跳过绑定校验 / M72 没有 invoker 时静默返回 / M73 服务缺席时拿替身顶替。

用法：python porting/scripts/mut_remote_invocation_executor.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCE = REPO / "src/Dsh.Rpc.Host/RemoteInvocationExecutor.cs"
PROJECT = REPO / "test/Dsh.Rpc.Host.Tests/Dsh.Rpc.Host.Tests.csproj"
EXE = REPO / "test/Dsh.Rpc.Host.Tests/bin/Debug/net11.0/Dsh.Rpc.Host.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

PREFIX = "Dsh.Rpc.Host.Tests.RemoteInvocationExecutorTests."
TESTS = {
    "T2451": PREFIX + "T2451AGatePreparedCallReachesTheDeclaredInvoker",
    "T2452": PREFIX + "T2452ABindingCopiedFromAnotherInstanceIsRejected",
    "T2453": PREFIX + "T2453AMissingServiceFailsLoudly",
    "T2454": PREFIX + "T2454ANamespaceMismatchIsRejectedBeforeTheCall",
    "T2455": PREFIX + "T2455AServiceWithoutAnInvokerCannotBeCalledByName",
}
BY_FULL = {name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Rpc\.Host\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

BINDING = "        RemoteReceiverResolver.AssertBinding(service, Bindings.Of(service), descriptor, endpoint);"
BINDING_OFF = "        // 变异 M71：不校验绑定。"
NO_INVOKER = """            throw new RemoteInvocationException(
                endpoint,
                "gateway/method-unavailable",
                $"Service \\"{descriptor.Service}\\" does not expose a remote method invoker");"""
NO_INVOKER_OFF = """            return null;  // 变异 M72"""
SERVICE = """        var service = ctx.Get<object>(descriptor.Service)
            ?? throw new RemoteServiceUnavailableException(endpoint, descriptor.Service);"""
SERVICE_OFF = """        var service = ctx.Get<object>(descriptor.Service) ?? new object();  // 变异 M73"""

MUTATIONS: list[tuple[str, str, str, set[str]]] = [
    ("M71", BINDING, BINDING_OFF, {"T2452", "T2454"}),
    ("M72", NO_INVOKER, NO_INVOKER_OFF, {"T2455"}),
    ("M73", SERVICE, SERVICE_OFF, {"T2453"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(output)}


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def adapt(text: str, newline: str) -> str:
    return text.replace("\r\n", "\n").replace("\n", newline)


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(adapt(text, newline))


def main() -> int:
    original, newline = read(SOURCE)
    problems = 0
    for label, anchor, replacement, _ in MUTATIONS:
        count = original.count(adapt(anchor, newline))
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, anchor, replacement, expected in MUTATIONS:
            write(SOURCE, original.replace(adapt(anchor, newline), adapt(replacement, newline), 1), newline)
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1500:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut729_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}")
            finally:
                write(SOURCE, original, newline)
    finally:
        write(SOURCE, original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"(?:Total:|总计:)\s*54\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-1000:])
        print(restore_output[-1000:])

    print("\n=== VERDICT TABLE ===")
    all_ok = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_ok &= ok
        if ok:
            red += 1
        elif verdict == "GREEN":
            green += 1
        else:
            other += 1
        print(
            f"{label}: {verdict} expected={sorted(expected)} actual={sorted(actual)} "
            f"missed={missed} extra={extra} {'OK' if ok else 'NOT-DISCRIMINATING'}"
        )
    print(
        f"RED={red} GREEN={green} OTHER={other} "
        f"{'ALL DISCRIMINATING' if all_ok else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_ok and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
