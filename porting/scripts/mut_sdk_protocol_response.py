"""§388 定向变异：证明响应帧三格（structured data / fallback / 未知 id）各自能红。

与前三份同套纪律：锚点唯一 / `--no-incremental` / `finally` 按原始字节还原 /
显式 LF 读写 / 跑整个测试工程（17 条）/ `[FAIL]` 未映射全名计入 `extra`。

⚠️ 本片 `src` 0 改动：三条行为在 §385 一比一实现时已落地，变异只证明判据有牙齿。
⚠️ M4/M5 是同一个「认领在途条目」落点的两个互补方向：
误认领一个在途条目 vs 把在途表全清掉，都只红 T17。

用法：python porting/scripts/mut_sdk_protocol_response.py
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
    "T15": "JsonRpcResponseFrameTests.PreservesStructuredErrorDataFromAnErrorResponseFrame",
    "T16": "JsonRpcResponseFrameTests.UsesAFallbackMessageAndCodeForMalformedJsonRpcErrorResponses",
    "T17": "JsonRpcResponseFrameTests.IgnoresResponsesThatDoNotMatchAPendingRequest",
}
BY_FULL = {"Dsh.Sdk.Protocol.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Sdk\.Protocol\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

CLAIM_ANCHOR = "        if (!_pending.Remove(IdKey(id), out var pending)) return;"

MUTATIONS: list[tuple[str, str, str, set[str]]] = [
    (
        # 丢掉结构化 data。
        "M1",
        '                error["data"]?.DeepClone()));',
        "                null));",
        {"T15"},
    ),
    (
        # fallback 文案改掉（只在字段缺失时走这一支）。
        "M2",
        '            : "JSON-RPC error";',
        '            : "JSON-RPC failure";',
        {"T16"},
    ),
    (
        # code 缺省从 null 变成 0：T16 的 `HasValue == false` 会红，
        # T2/T3/T15 的 code 都非缺省、走 then 分支，不受影响。
        "M3",
        "        node is JsonValue value && value.TryGetValue<int>(out var code) ? code : null;",
        "        node is JsonValue value && value.TryGetValue<int>(out var code) ? code : 0;",
        {"T16"},
    ),
    (
        # 未知响应误认领一个在途条目（不删表，但把结果结算掉）。
        "M4",
        CLAIM_ANCHOR,
        "        if (!_pending.Remove(IdKey(id), out var pending))\n"
        "            pending = _pending.Values.FirstOrDefault()!;",
        {"T17"},
    ),
    (
        # 互补方向：未知响应把在途表全清掉。
        "M5",
        CLAIM_ANCHOR,
        '        if (!_pending.Remove(IdKey(id), out var pending))\n'
        '        {\n'
        '            FailPending(new JsonRpcAbortException("unknown"));\n'
        "            return;\n"
        "        }",
        {"T17"},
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
        and "Total: 17" in restore_output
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
