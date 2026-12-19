"""§1042 定向变异：transport disconnect 三条判据各有牙齿。

M2194 OnEnd 不再通知断连（正常 end 不 teardown）→ T416
M2195 OnError 不再通知断连（abort 不 teardown）→ T417
M2196 断连回调不复用共享 quiescence task（每次新建）→ T418

用法：python porting/scripts/mut_acp_transport_disconnect.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
BRIDGE = REPO / "src/Dsh.Acp/AcpStdioBridge.cs"
HOST = REPO / "src/Dsh.Acp/AcpBridgeHost.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

END_NOTIFY = """        // 尾字节先 dispatch，再通知断连：否则最后一行 response 会被 teardown 吞掉。
        _onTransportEnded?.Invoke();"""
END_MUT = """        // 尾字节先 dispatch，再通知断连：否则最后一行 response 会被 teardown 吞掉。
        _ = 0;  // 变异 M2194：end 不通知断连"""

ERROR_NOTIFY = """        // 上游 writer.abort() 走 error 事件：输入侧已死，但仍要把 owned sessions 收掉。
        _onTransportEnded?.Invoke();"""
ERROR_MUT = """        // 上游 writer.abort() 走 error 事件：输入侧已死，但仍要把 owned sessions 收掉。
        _ = error;  // 变异 M2195：error 不通知断连"""

CALLBACK = """    private void OnTransportDisconnected()
    {
        lock (_disposeGate)
        {
            _disposeTask ??= DisposeCoreAsync();
        }
    }"""
CALLBACK_MUT = """    private void OnTransportDisconnected()
    {
        lock (_disposeGate)
        {
            _ = DisposeCoreAsync();  // 变异 M2196：断连不复用共享边界
        }
    }"""


def replace_once(source: str, old: str, new: str, label: str) -> str:
    count = source.count(old)
    if count != 1:
        raise RuntimeError(f"{label} anchor count={count}")
    return source.replace(old, new, 1)


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
        return proc.returncode, proc.stdout + proc.stderr
    except subprocess.TimeoutExpired as error:
        return -1, (error.stdout or "") + (error.stderr or "")


FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def reds(output: str) -> set[str]:
    found = set()
    for full in FAIL_RE.findall(output):
        match = re.search(r"T\d+", full)
        if match:
            found.add(match.group(0))
    return found


def read(path: Path) -> tuple[str, str]:
    raw = path.read_bytes()
    return raw.decode("utf-8"), "\r\n" if b"\r\n" in raw else "\n"


def write(path: Path, text: str, newline: str) -> None:
    path.write_bytes(text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8"))


# M2194 打在 end 通知公共落点：T418/T421 也用 input.Finish() 触发断连，随之一起红属同一因
# collateral，判别性仍由 T416（end 断连 teardown）单独证明。
MUTATIONS = [
    ("M2194", BRIDGE, END_NOTIFY, END_MUT, {"T416", "T418", "T421"}),
    ("M2195", BRIDGE, ERROR_NOTIFY, ERROR_MUT, {"T417"}),
    ("M2196", HOST, CALLBACK, CALLBACK_MUT, {"T418"}),
]


def main() -> int:
    originals = {p: read(p) for p in (BRIDGE, HOST)}
    rows = []
    try:
        for label, path, old, new, expected in MUTATIONS:
            src, newline = read(path)
            mutated = replace_once(src, old, new, label)
            write(path, mutated, newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "INVALID_BUILD"))
                    print(f"{label} INVALID_BUILD\n{out[-1200:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1042_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = "TIMEOUT" if run_code < 0 else "RED" if actual else "FAKE_GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                for p, (orig, nl) in originals.items():
                    write(p, orig, nl)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0
        and run_code == 0
        and "Total: 609, Errors: 0, Failed: 0" in output
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-1200:])
        print(output[-1200:])

    ok = baseline_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected <= actual
        ok &= good
        print(
            f"{label}: {verdict} missed={sorted(expected - actual)} "
            f"extra={sorted(actual - expected)} {'OK' if good else 'NOT-DISCRIMINATING'}"
        )
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
