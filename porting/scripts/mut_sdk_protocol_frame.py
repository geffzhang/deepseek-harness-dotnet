"""§385 定向变异：证明 B5 帧层的 6 条判据各自能红，且每条变异只碰目标那一格。

纪律（§276 / §198）：
- 每条变异先 `--check` 锚点唯一（count == 1），整段锚定，不用短锚点碰运气；
- 每次改完 `--no-incremental` 重建，跑单个类的 exe，解析 `[FAIL]` 红单；
- `finally` 里按原始字节还原，禁用 `git checkout --`；
- 还原后再重建 + 全类跑一遍，确认回到 6/0/0；
- 目标是 `RED=8 GREEN=0 OTHER=0` / `ALL DISCRIMINATING` / 逐条 `missed=[] extra=[]`。

用法：python porting/scripts/mut_sdk_protocol_frame.py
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
CLASS = "Dsh.Sdk.Protocol.Tests.JsonRpcLineTransportTests"

TESTS = {
    "T1": "SupportsBidirectionalRequestsAndNotificationsOverNewlineDelimitedJsonRpc",
    "T2": "ReportsJsonRpcRequestErrorsFromTheRemotePeerWithTheirWireCode",
    "T3": "ReportsMethodNotFoundWhenNoRequestHandlerIsInstalled",
    "T4": "IgnoresMalformedFramesAndStartIsIdempotentAndCloseDetaches",
    "T5": "NormalizesNonObjectRequestParamsAndDropsNotificationsWithoutARequestHandler",
    "T6": "PreservesMultibyteUtf8CharactersSplitAcrossBufferChunks",
}
BY_METHOD = {name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"JsonRpcLineTransportTests\.([A-Za-z0-9_]+) \[FAIL\]")

# (编号, 锚点, 改写, 期望红单)。锚点一律是生产代码里唯一的一整段。
MUTATIONS: list[tuple[str, str, str, set[str]]] = [
    (
        "M1",
        "            WriteError(id, -32603, error.Message);",
        "            WriteError(id, -32000, error.Message);",
        {"T2"},
    ),
    (
        "M2",
        '            WriteError(id, -32601, "method not found: " + method);',
        '            WriteError(id, -32603, "method not found: " + method);',
        {"T3"},
    ),
    (
        "M3",
        '"method not found: " + method);',
        '"unknown method: " + method);',
        {"T3"},
    ),
    (
        # ⚠️ 首版直接删掉 `if (_started) return;` 会 BUILD-FAIL：字段变成只写，
        # CS0414「已赋值但从未使用它的值」在本仓「警告即错误」下是硬错误。
        # 按 §198 换落点：保留对字段的读取，只把守卫的 return 废掉。
        "M4",
        "        if (_started) return;\n        _started = true;",
        "        if (_started) _started = false;\n        _started = true;",
        {"T4"},
    ),
    (
        "M5",
        "        _input.Data -= OnData;\n",
        "",
        {"T4"},
    ),
    (
        "M6",
        "        parameters is JsonObject value ? value : new JsonObject();",
        "        parameters is JsonObject value ? value\n"
        "            : parameters is JsonArray ? new JsonObject { [\"array\"] = parameters.DeepClone() }\n"
        "            : new JsonObject();",
        {"T5"},
    ),
    (
        "M7",
        "        var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length) + 1];",
        "        _decoder.Reset();\n"
        "        var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length) + 1];",
        {"T6"},
    ),
    (
        "M8",
        '            ["jsonrpc"] = "2.0",\n'
        '            ["method"] = method,\n'
        "        };\n"
        "        if (parameters is not null) frame[\"params\"] = parameters.DeepClone();\n"
        "        Write(frame);",
        '            ["jsonrpc"] = "2.0",\n'
        '            ["method"] = method,\n'
        "        };\n"
        '        frame["params"] = parameters?.DeepClone();\n'
        "        Write(frame);",
        {"T1"},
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


def run_class() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE), "-class", CLASS],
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
    found = {BY_METHOD[name] for name in FAIL_RE.findall(output) if name in BY_METHOD}
    return found


def read_src() -> str:
    # Windows 上 `read_text` 会把 CRLF 吞成 LF、`write_text` 又会把 LF 吐成 CRLF；
    # 一次变异跑完就把生产文件悄悄改成另一种行尾。显式钉成仓内 .cs 的 LF 口径。
    with SRC.open("r", encoding="utf-8", newline="") as handle:
        return handle.read()


def write_src(text: str) -> None:
    with SRC.open("w", encoding="utf-8", newline="\n") as handle:
        handle.write(text)


def main() -> int:
    original = read_src()

    # 先验：锚点唯一，且每个变异确实改了文本。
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
                run_code, output = run_class()
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}")
            finally:
                write_src(original)
    finally:
        write_src(original)

    # 还原后基线：必须真的回到 6/0/0。
    restore_code, restore_out = build()
    restore_run, restore_output = run_class() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and "Failed: 0" in restore_output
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
        if verdict == "RED" and not missed and not extra:
            red += 1
        elif verdict == "GREEN":
            green += 1
        else:
            other += 1
        ok = verdict == "RED" and not missed and not extra
        all_discriminating &= ok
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
