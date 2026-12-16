"""§1040 定向变异：ACP 整桥卸载生命周期的四条边各有牙齿。

M2187 只取消第一个 prompt / M2188 不移除活跃会话 / M2189 不进入卸载态 / M2190 卸载不共享完成边界。

用法：python porting/scripts/mut_acp_bridge_disposal.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
CANCEL = REPO / "src/Dsh.Acp/AcpPromptCancellation.cs"
HOST = REPO / "src/Dsh.Acp/AcpBridgeHost.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

CANCEL_ALL = "        foreach (var sessionId in ActiveSessions)"
CANCEL_ALL_OFF = "        foreach (var sessionId in ActiveSessions.Take(1))  // 变异 M2187"
REMOVE = "                Sessions.RemoveActive(sessionId);"
REMOVE_OFF = "                _ = sessionId;  // 变异 M2188"
MARK = "        _lifecycle.MarkDisposed();"
MARK_OFF = "        _ = _lifecycle;  // 变异 M2189"
# §1042 起断连回调也用 `_disposeTask ??= DisposeCoreAsync();`，单行锚点变成两处命中；
# 带上下一行 return 使锚点唯一（只在 DisposeAsync 内出现）。
SHARE = """            _disposeTask ??= DisposeCoreAsync();
            return new ValueTask(_disposeTask);"""
SHARE_OFF = """            _disposeTask = DisposeCoreAsync();  // 变异 M2190
            return new ValueTask(_disposeTask);"""

# §1041 起 T413/T414/T415 也断言活跃表清空，RemoveActive 是公共落点：
# M2188 的 T413/T414/T415 是 collateral（与 T409/T410/T412 同一因），
# 判别性仍由 T409/T410/T412 证明，不把 collateral 冒充为独立判别。
# §1042 起 T416/T417/T418 也断言活跃表清空/disposed/共享边界：
# M2188 的 T416/T417/T418、M2189 的 T418、M2190 的 T418 均为同一因 collateral，
# 判别性分别由 T409/T410/T412 与 T416/T417/T418 自身证明。
MUTATIONS = [
    ("M2187", CANCEL, CANCEL_ALL, CANCEL_ALL_OFF, {"T409"}),
    ("M2188", HOST, REMOVE, REMOVE_OFF,
     {"T409", "T410", "T412", "T413", "T414", "T415", "T416", "T417", "T418", "T419", "T420", "T421"}),
    ("M2189", HOST, MARK, MARK_OFF, {"T409", "T411", "T418", "T419"}),
    ("M2190", HOST, SHARE, SHARE_OFF, {"T412", "T418"}),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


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


def main() -> int:
    originals = {path: read(path) for _, path, _, _, _ in MUTATIONS}
    for label, path, anchor, replacement, _ in MUTATIONS:
        source, _ = originals[path]
        if source.count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={source.count(anchor)} noop={anchor == replacement}")
            return 2

    rows = []
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "INVALID_BUILD"))
                    print(f"{label} INVALID_BUILD\n{out[-1200:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1040_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = "TIMEOUT" if run_code < 0 else "RED" if actual else "FAKE_GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0
        and run_code == 0
        and "Total: 483, Errors: 0, Failed: 0" in output
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-1200:])
        print(output[-1200:])

    ok = baseline_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and actual == expected
        ok &= good
        print(
            f"{label}: {verdict} missed={sorted(expected - actual)} "
            f"extra={sorted(actual - expected)} {'OK' if good else 'NOT-DISCRIMINATING'}"
        )
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
