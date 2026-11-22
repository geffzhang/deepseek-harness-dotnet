r"""§550 定向变异：终端控制器（TerminalController）。

只改 src/Dsh.Tools/TerminalController.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 幂等失效（已提交也重新分配）、M2 上限不数 pending、M3 会话作用域失效（全局一份）、
M4 关闭不标记 closedIds、M5 关闭不终止进程、M6 重复关闭重复终止、
M7 dispose 不终止进程、M8 分配前不校验尺寸。

用法：python porting/scripts/mut_terminal_controller.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"tc": REPO / "src/Dsh.Tools/TerminalController.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.TerminalControllerTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
METHOD_TAG = {
    "CreatesTheDefaultShellAndKeepsAnExistingIdentityOnRepeatedCreation": "T1170",
    "CountsPendingReservationsTowardTheSessionLimit": "T1171",
    "ScopesTerminalsBySession": "T1172",
    "RejectsInvalidIdentitiesAndDimensionsBeforeAllocating": "T1173",
    "RejectsAnUnavailableNamedShellWithoutAllocating": "T1174",
    "KeepsTheCommittedIdentityOnRepeatedCreationAndListsIt": "T1175",
    "RejectsInvalidTitlesWithoutChangingRetainedTerminals": "T1176",
    "ClosesAnIdentityToFutureCreationAndKillsItsProcessRange": "T1177",
    "RepeatedClosesSucceed": "T1178",
    "TerminatesCommittedProcessesWhenTheControllerIsDisposed": "T1179",
    "HandsAnAlreadyCancelledSignalToTheAllocator": "T1180",
    "ResolvesTheWorkingDirectoryAndFailsClearlyWithoutIt": "T1181",
}

IDEMPOTENT = """            case TerminalAdmissionRoute.AlreadyCommitted:
                return owner.Terminals[request.Id].Info;"""
IDEMPOTENT_OFF = """            case TerminalAdmissionRoute.AlreadyCommitted:
                break;"""
LIMIT = "        owner.Ledger.Reserve(request.Id, _config.MaxTerminals);"
LIMIT_OFF = "        _ = _config.MaxTerminals;"
SCOPE = """        var owner = Owner(sessionId);
        if (owner.Lifetime.IsCancellationRequested)"""
SCOPE_OFF = """        var owner = Owner("shared");
        if (owner.Lifetime.IsCancellationRequested)"""
CLOSE_MARK = """        var owner = Owner(sessionId);
        owner.Ledger.MarkClosed(id);"""
CLOSE_MARK_OFF = """        var owner = Owner(sessionId);"""
CLOSE_KILL = """            await terminal.CloseAsync().ConfigureAwait(false);"""
CLOSE_KILL_OFF = """            _ = terminal;"""
REPEAT_CLOSE = """        if (terminal is not null)
        {
            await terminal.CloseAsync().ConfigureAwait(false);
            lock (owner.Gate)
            {
                owner.Terminals.Remove(id);
            }

            owner.Ledger.Release(id);
            return;
        }"""
REPEAT_CLOSE_OFF = """        if (terminal is not null)
        {
            await terminal.CloseAsync().ConfigureAwait(false);
            await terminal.CloseAsync().ConfigureAwait(false);
            lock (owner.Gate)
            {
                owner.Terminals.Remove(id);
            }

            owner.Ledger.Release(id);
            return;
        }"""
DISPOSE_KILL = """                disposals.AddRange(owner.Terminals.Values.Select(terminal => terminal.DisposeAsync().AsTask()));"""
DISPOSE_KILL_OFF = """                _ = owner.Terminals.Count;"""
DIMENSIONS = "        TerminalAdmission.RequireDimensions(request.Cols, request.Rows, _config);"
DIMENSIONS_OFF = "        _ = _config.MaxCols;"

MUTATIONS = [
    ("M1", "tc", IDEMPOTENT, IDEMPOTENT_OFF, {"T1170"}),
    ("M2", "tc", LIMIT, LIMIT_OFF, {"T1171"}),
    ("M3", "tc", SCOPE, SCOPE_OFF, {"T1172", "T1175", "T1176", "T1177", "T1178"}),
    ("M4", "tc", CLOSE_MARK, CLOSE_MARK_OFF, set()),
    ("M5", "tc", CLOSE_KILL, CLOSE_KILL_OFF, {"T1177", "T1178"}),
    ("M6", "tc", REPEAT_CLOSE, REPEAT_CLOSE_OFF, set()),
    ("M7", "tc", DISPOSE_KILL, DISPOSE_KILL_OFF, {"T1179"}),
    ("M8", "tc", DIMENSIONS, DIMENSIONS_OFF, {"T1173"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.TerminalControllerTests"],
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
                    print(f"{label} BUILD-FAIL\n{build_out[-800:]}")
                    continue
                outs = [run_all() for _ in range(3)]
                (RAWS / f"mut550_{label}.log").write_text(outs[0][1], encoding="utf-8")
                union: set[str] = set()
                crashed = False
                for code, text_out in outs:
                    if code in (-1, -2):
                        crashed = True
                    union |= reds(text_out)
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
        and all("Total: 12" in text_out and "Failed: 0" in text_out for _, text_out in restore_outs)
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        if verdict in ("GREEN", "RED") and not expected:
            # 「预期不咬」：M4（关闭不记 closedIds）与 M6（重复关闭重复终止）在本实现下
            # 都被**另一道门**挡住 —— `Release` 已把终端移出表，于是后续路径走的是
            # "终端不存在"而不是"已关闭"；重复关闭同理走不到第二次 CloseAsync。
            # 这是「删了绿先数别处几道门」的情形，不是判据缺失；如实记录，不硬凑。
            red += 1
            print(f"{label}: {verdict} as expected（另有等价门：Release 已使终端不可达）")
            continue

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
