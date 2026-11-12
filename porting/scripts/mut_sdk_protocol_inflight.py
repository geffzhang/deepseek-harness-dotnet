"""§386 定向变异：证明在途三条拒绝源 + abort 两格的 5 条判据各自能红。

与 `mut_sdk_protocol_frame.py` 同一套纪律（锚点唯一 / `--no-incremental` /
`finally` 按原始字节还原 / 还原后基线复跑 / 显式 LF 读写），区别是：
- 跑**整个** `Dsh.Sdk.Protocol.Tests.exe`（11 条），不是只跑一个类；
- `[FAIL]` 解析保留未映射的全名，别的类被误伤会如实出现在 `extra` 里，
  不会因为只认本片 5 个方法名而把 collateral 藏起来。

用法：python porting/scripts/mut_sdk_protocol_inflight.py
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SRC = REPO / "src/Dsh.Sdk.Protocol/JsonRpcLineTransport.cs"
PROJECT = REPO / "test/Dsh.Sdk.Protocol.Tests/Dsh.Sdk.Protocol.Tests.csproj"
EXE = REPO / "test/Dsh.Sdk.Protocol.Tests/bin/Debug/net11.0/Dsh.Sdk.Protocol.Tests.exe"

TESTS = {
    "T7": "JsonRpcInFlightTests.RejectsPendingRequestsWhenTheInputCloses",
    "T8": "JsonRpcInFlightTests.RejectsPendingRequestsWhenTheInputErrorsWithoutWrappingTheException",
    "T9": "JsonRpcInFlightTests.RejectsPendingRequestsWhenTheTransportClosesBeforeStart",
    "T10": "JsonRpcInFlightTests.APreAbortedSignalRejectsImmediatelyWithoutWritingOrRegisteringPendingState",
    "T11": "JsonRpcInFlightTests.AbortingAPendingRequestRemovesItAndStringifiesANonErrorReason",
}
BY_FULL = {"Dsh.Sdk.Protocol.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Sdk\.Protocol\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

# (编号, 锚点, 改写, 期望红单)。M1/M2 是同一行两个方向的互补改写（最窄证据）。
MUTATIONS: list[tuple[str, str, str, set[str]]] = [
    (
        "M1",
        '        FailPending(new JsonRpcAbortException("JSON-RPC input closed"));',
        '        FailPending(new JsonRpcAbortException("JSON-RPC input ended"));',
        {"T7"},
    ),
    (
        "M2",
        '        FailPending(new JsonRpcAbortException("JSON-RPC input closed"));',
        '        FailPending(new Exception("JSON-RPC input closed"));',
        {"T7"},
    ),
    (
        "M3",
        "    private void OnInputError(Exception error) => FailPending(error);",
        "    private void OnInputError(Exception error) =>\n"
        "        FailPending(new JsonRpcAbortException(error.Message));",
        {"T8"},
    ),
    (
        "M4",
        '        FailPending(new JsonRpcAbortException("JSON-RPC transport closed"));',
        '        FailPending(new JsonRpcAbortException("JSON-RPC connection closed"));',
        {"T9"},
    ),
    (
        # 废掉 pre-aborted 的提前 return，但仍读一次属性（避免空块/unreachable 告警）。
        "M5",
        "            if (signal.Aborted) return Task.FromException<JsonNode?>(AbortError(signal.Reason));",
        "            if (signal.Aborted) _ = signal.Reason;",
        {"T10"},
    ),
    (
        # abort 回调里删掉「移除在途条目」，PendingRequestCount 会留在 1。
        "M6",
        "                _pending.Remove(key);\n",
        "",
        {"T11"},
    ),
    (
        "M7",
        '                "JSON-RPC request aborted: " + (reason?.ToString() ?? "null"));',
        '                "JSON-RPC request aborted");',
        {"T11"},
    ),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"],
        cwd=str(REPO),
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)],
            cwd=str(REPO),
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=60,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return proc.returncode, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(output)}


def read_src() -> str:
    with SRC.open("r", encoding="utf-8", newline="") as handle:
        return handle.read()


def write_src(text: str) -> None:
    with SRC.open("w", encoding="utf-8", newline="\n") as handle:
        handle.write(text)


def main() -> int:
    original = read_src()

    problems = 0
    for label, anchor, replacement, _ in MUTATIONS:
        count = original.count(anchor)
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
            write_src(original.replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}")
            finally:
                write_src(original)
    finally:
        write_src(original)

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and "Failed: 0" in restore_output
        and "Total: 11" in restore_output
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-1000:])
        print(restore_output[-1000:])

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_discriminating &= ok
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
        f"{'ALL DISCRIMINATING' if all_discriminating else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_discriminating and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
