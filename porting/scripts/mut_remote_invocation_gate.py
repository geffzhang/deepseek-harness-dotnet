"""§728 定向变异：准入流水前半段的顺序与责任各有牙齿。

M66 忽略访问判定 / M67 跳过精确键集 / M68 不解析定义 / M69 lookup id 不解成字符串。

用法：python porting/scripts/mut_remote_invocation_gate.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCE = REPO / "src/Dsh.Rpc.Host/RemoteInvocationGate.cs"
PROJECT = REPO / "test/Dsh.Rpc.Host.Tests/Dsh.Rpc.Host.Tests.csproj"
EXE = REPO / "test/Dsh.Rpc.Host.Tests/bin/Debug/net11.0/Dsh.Rpc.Host.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

PREFIX = "Dsh.Rpc.Host.Tests.RemoteInvocationGateTests."
TESTS = {
    "T2446": PREFIX + "T2446TheGateResolvesTheLookupAndDropsTheWireField",
    "T2447": PREFIX + "T2447BadArgumentsStopBeforeAccessAndLookup",
    "T2448": PREFIX + "T2448ADeniedCallNeverActivatesTheLookup",
    "T2449": PREFIX + "T2449AMissingDefinitionFailsBeforeArgumentsAndAccess",
    "T2450": PREFIX + "T2450AccessSeesTheWireIdentityBeforeTheHostObject",
}
BY_FULL = {name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Rpc\.Host\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

ACCESS = """        var decision = decide(new RemoteAccessRequest
        {
            Principal = peer.Principal,
            Action = endpoint,
            Resources = resources,
            Args = wireArgs,
        });
        if (!decision.IsAllow)
        {
            throw new RemoteInvocationException(
                endpoint,
                "remote-access/denied",
                $"remote access denied: {decision.Reason ?? "no-allow"}");
        }
"""
ACCESS_OFF = """        var decision = RemoteAccessDecision.Allow;  // 变异 M66
"""
GUARD = "        RemoteArgumentGuard.AssertExactArguments(arguments, descriptor, endpoint);"
GUARD_OFF = "        // 变异 M67：不判精确键集。"
DEFINITION = """        var descriptor = catalog.Find(endpoint)
            ?? throw new RemoteInvocationException(
                endpoint, "gateway/definition-unavailable", $"no remote definition for \\"{endpoint}\\"");
"""
DEFINITION_OFF = "        var descriptor = catalog.Descriptors[0];  // 变异 M68"
DECODE = """                lookup && pair.Value.ValueKind == JsonValueKind.String
                    ? pair.Value.GetString()
                    : pair.Value);
"""
DECODE_OFF = """                pair.Value);  // 变异 M69：lookup id 不解成字符串
"""

MUTATIONS: list[tuple[str, str, str, set[str]]] = [
    ("M66", ACCESS, ACCESS_OFF, {"T2446", "T2448", "T2450"}),
    ("M67", GUARD, GUARD_OFF, {"T2447"}),
    ("M68", DEFINITION, DEFINITION_OFF, {"T2449"}),
    ("M69", DECODE, DECODE_OFF, {"T2450"}),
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
                (RAWS / f"mut728_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"(?:Total:|总计:)\s*49\b", restore_output) is not None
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
