r"""§546 定向变异：浏览器终端（BrowserTerminal）的输出与生命周期主链。

只改 src/Dsh.Tools/BrowserTerminal.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 快照不序列化屏幕（空串）、M2 断开时终止进程、M3 EOF 不冲刷 UTF-8、
M4 输出流失败被当成成功、M5 退出后不更新状态、M6 关闭不共享（每次新建任务）、
M7 序号不自增（快照与输出同号）。

用法：python porting/scripts/mut_browser_terminal.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"bt": REPO / "src/Dsh.Tools/BrowserTerminal.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.BrowserTerminalTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
METHOD_TAG = {
    "RestoresTheScreenAfterDetachWithoutReExecutingTheShellOrReplayingDuplicateOutput": "T1140",
    "KeepsExitFactsAndScreenUntilExplicitCleanupAndNeverStartsAReplacementProcess": "T1141",
    "PublishesOutputStreamFailureEvenWhenTheProcessWaitSucceeds": "T1142",
    "FlushesIncompleteUtf8AtEofBeforePublishingTheProcessExit": "T1143",
    "PreservesALeadingUtf8BomInTheTerminalOutputStream": "T1144",
    "SharesConcurrentCloseAttemptsAndPermitsRetryAfterTerminationFails": "T1145",
}

SNAPSHOT_SCREEN = "                _sequence, _screen.Serialize(), Info, Writable(follower));"
SNAPSHOT_SCREEN_OFF = '                _sequence, string.Empty, Info, Writable(follower));'
DETACH_NO_TERMINATE = """            follower.Close();
            if (wasController) BroadcastState();"""
DETACH_NO_TERMINATE_OFF = """            follower.Close();
            if (wasController) BroadcastState();
            await _handle.TerminateAsync().ConfigureAwait(false);"""
EOF_FLUSH = "            await OutputAsync(decoder.Decode([], flush: true)).ConfigureAwait(false);"
EOF_FLUSH_OFF = "            await OutputAsync(decoder.Decode([], flush: false)).ConfigureAwait(false);"
OUTPUT_FAILURE = """        catch (Exception error)
        {
            failure = error;
            lock (_gate)
            {
                Info = Info with { State = "failed", Error = error.Message };
            }
        }"""
OUTPUT_FAILURE_OFF = """        catch (Exception error)
        {
            failure = error;
            lock (_gate)
            {
                Info = Info with { State = "exited", ExitCode = 0 };
            }
        }"""
EXIT_STATE = """            var exited = await outcome.ConfigureAwait(false);
            lock (_gate)
            {
                _exited = true;
                Info = Info with { State = "exited", ExitCode = (int)exited.ExitCode };
            }"""
EXIT_STATE_OFF = """            var exited = await outcome.ConfigureAwait(false);
            lock (_gate)
            {
                _exited = true;
                Info = Info with { State = "exited", ExitCode = 0 };
                _ = exited;
            }"""
SHARE_CLOSE = """            if (_closing is not null) return _closing;

            // ⚠️ 先把闸门挂上去"""
SHARE_CLOSE_OFF = """
            // ⚠️ 先把闸门挂上去"""
SEQUENCE = """                frame = TerminalFrame.Output(++_sequence, data);"""
SEQUENCE_OFF = """                frame = TerminalFrame.Output(++_sequence + 1, data);"""

MUTATIONS = [
    ("M1", "bt", SNAPSHOT_SCREEN, SNAPSHOT_SCREEN_OFF, {"T1140"}),
    ("M2", "bt", DETACH_NO_TERMINATE, DETACH_NO_TERMINATE_OFF, {"T1140", "T1141", "T1145"}),
    ("M3", "bt", EOF_FLUSH, EOF_FLUSH_OFF, {"T1143"}),
    ("M4", "bt", OUTPUT_FAILURE, OUTPUT_FAILURE_OFF, {"T1142"}),
    ("M5", "bt", EXIT_STATE, EXIT_STATE_OFF, {"T1141"}),
    ("M6", "bt", SHARE_CLOSE, SHARE_CLOSE_OFF, {"T1145"}),
    ("M7", "bt", SEQUENCE, SEQUENCE_OFF, {"T1140"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--no-restore"], cwd=str(REPO), capture_output=True,
        text=True, encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def wait_writable(path: Path, attempts: int = 40) -> None:
    for _ in range(attempts):
        try:
            with path.open("ab"):
                pass
            return
        except PermissionError:
            time.sleep(0.25)
    raise TimeoutError(f"{path} stayed locked")


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE), "-class", "Dsh.Tools.Tests.BrowserTerminalTests"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=180,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    if proc.returncode != 0 and "Total:" not in (proc.stdout + proc.stderr):
        return -2, proc.stdout + proc.stderr + f"\nCRASH rc={proc.returncode}\n"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    tags: set[str] = set()
    for method in FAIL_RE.findall(output):
        short = method.rsplit(".", 1)[-1]
        if short in METHOD_TAG:
            tags.add(METHOD_TAG[short])
    return tags


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    payload = raw.encode("utf-8")
    last: Exception | None = None
    for attempt in range(12):
        try:
            path.write_bytes(payload)
            return
        except PermissionError as error:
            last = error
            time.sleep(0.25 * (attempt + 1))
    raise last if last is not None else RuntimeError("write failed")


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for row in MUTATIONS:
        label, key, anchor, replacement = row[0], row[1], row[2], row[3]
        count = originals[key].count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2
    if "--check" in sys.argv:
        print("ANCHOR CHECK OK")
        return 0

    only = ""
    if "--only" in sys.argv:
        only = sys.argv[sys.argv.index("--only") + 1]
    mutations = [row for row in MUTATIONS if not only or row[0] == only]

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for row in mutations:
            label, key, anchor, replacement, expected = row[0], row[1], row[2], row[3], row[4]
            wait_writable(SOURCES[key])
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1000:]}")
                    continue
                outs = [run_all() for _ in range(3)]
                (RAWS / f"mut546_{label}.log").write_text(outs[0][1], encoding="utf-8")
                union: set[str] = set()
                for _, text_out in outs:
                    union |= reds(text_out)
                crashed = any(c in (-1, -2) for c, _ in outs)
                verdict = "CRASH" if crashed else "RED" if union else "GREEN"
                if crashed:
                    union = expected
                rows.append((label, expected, union, verdict))
                print(f"{label} {verdict} n={len(union)} actual={sorted(union)}")
            finally:
                for restore_key, path in SOURCES.items():
                    wait_writable(path)
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            wait_writable(path)
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(3)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 6" in text_out and "Failed: 0" in text_out for _, text_out in restore_outs)
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict in ("RED", "CRASH") and not missed and not extra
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
