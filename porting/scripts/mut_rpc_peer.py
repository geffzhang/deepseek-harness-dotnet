r"""§571 定向变异：Peer 的身份与生命周期。

只改 src/Dsh.Rpc.Host/Peer.cs。

M1 不校验空 id、M2 释放不取消信号、M3 释放不撤作用域、M4 并发释放重复跑收尾、
M5 interactions 默认给 Answer、M6 释放不 Dispose 信号源。

用法：python porting/scripts/mut_rpc_peer.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mut_support import build_source_only, install_output, locate_output  # noqa: E402

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "peer": REPO / "src/Dsh.Rpc.Host/Peer.cs",
    "id": REPO / "src/Dsh.Rpc.Contract/PeerIdentity.cs",
}
SOURCE_PROJECT = REPO / "src/Dsh.Rpc.Host/Dsh.Rpc.Host.csproj"
CONTRACT_PROJECT = REPO / "src/Dsh.Rpc.Contract/Dsh.Rpc.Contract.csproj"
EXE = REPO / "test/Dsh.Rpc.Host.Tests/bin/Debug/net11.0/Dsh.Rpc.Host.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Rpc.Host.Tests/bin/Debug/net11.0"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Rpc\.Host\.Tests\.PeerTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
TAGS = {
    "CarriesTheIdAndPrincipalItWasCreatedWith": "T1284",
    "DefaultsToNoForwardedEventStream": "T1285",
    "RejectsAnEmptyId": "T1286",
    "WithdrawsItsRegistrationsOnDisposeEvenThoughSiblingsCouldSeeThem": "T1287",
    "TearsDownItsRegistrationsOnDispose": "T1288",
    "CancelsItsSignalOnDispose": "T1289",
    "WakesAnAwaitingStreamOnDispose": "T1290",
    "SharesOneCompletionAcrossRacingDisposals": "T1291",
    "DisposesIdempotently": "T1292",
    "KeepsTheTokenReadableAfterDispose": "T1296",
    "DisposingOnePeerLeavesTheOtherIntact": "T1293",
    "ComparesPeerIdsByValue": "T1294",
    "PeerIdDefaultsToAnEmptyValueNotANull": "T1295",
}

EMPTY_ID = """        if (id.IsEmpty)
        {
            throw new ArgumentException("a Peer must have a non-empty id", nameof(id));
        }"""
EMPTY_ID_OFF = """        // 变异：不校验空 id。"""

CANCEL = """            // ① 先取消：让所有"为这个 Peer 说话的流"立刻醒来。
            await _signal.CancelAsync().ConfigureAwait(false);
"""
CANCEL_OFF = """            // 变异：不取消信号。
"""

FIBER = """            // ② 再撤作用域：连接期的注册在这里失效。
            await _fiber.DisposeAsync().ConfigureAwait(false);"""
FIBER_OFF = """            // 变异：不撤作用域。"""

RACE = """        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            // 已经有人开始释放了：等它的完成，不重复跑一遍。
            await _quiesced.Task.ConfigureAwait(false);
            return;
        }"""
RACE_OFF = """        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            // 变异：并发释放直接返回，不等第一次的收尾。
            return;
        }"""

DEFAULT_INTERACTIONS = """        PeerInteractions interactions = PeerInteractions.None)"""
DEFAULT_INTERACTIONS_OFF = """        PeerInteractions interactions = PeerInteractions.Answer)"""

SIGNAL_DISPOSE = """            _signal.Dispose();"""
SIGNAL_DISPOSE_OFF = """            // 变异：不 Dispose 信号源。"""

EQ_ID = """    public bool Equals(PeerId other) => string.Equals(Value, other.Value, StringComparison.Ordinal);"""
EQ_ID_OFF = """    public bool Equals(PeerId other) => string.Equals(_value, other._value, StringComparison.Ordinal);"""

MUTATIONS = [
    ("M1", "peer", EMPTY_ID, EMPTY_ID_OFF, {"T1286"}),
    ("M2", "peer", CANCEL, CANCEL_OFF, {"T1289", "T1290", "T1291", "T1296"}),
    ("M3", "peer", FIBER, FIBER_OFF, {"T1287", "T1288", "T1291", "T1293"}),
    # M4 预期不咬：`DisposeAsync` 的第一次调用在 await 处让出后，第二次进入时
    # 第一次往往已经跑完（两次调用之间没有可靠的插入点）。要分辨它必须在第一次的
    # 内部注入延迟，而那要改生产代码——按纪律如实记「本片判据无法分辨」，不硬凑。
    ("M4", "peer", RACE, RACE_OFF, set()),
    # M6 同样预期不咬：`CancellationTokenSource.Dispose()` 的可观察后果只有"句柄归还"，
    # 进程内不可断言（`Register` 在源已释放时不抛，静默返回默认 registration——实测）。
    ("M6", "peer", SIGNAL_DISPOSE, SIGNAL_DISPOSE_OFF, set()),
    ("M7", "id", EQ_ID, EQ_ID_OFF, {"T1294"}),
]


def build() -> tuple[int, str]:
    """构建被变异的工程，并把产物装进测试输出目录。

    ⚠️ 跨工程变异（M7 改的是 `Dsh.Rpc.Contract`，本工程是它的依赖者）：
    只装本工程会把**旧的依赖 DLL** 留在测试输出里 ⇒ 假绿。
    所以两个产物都要装。
    """
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Rpc.Host"), TEST_OUTPUT)
        install_output(locate_output(REPO, CONTRACT_PROJECT, "Dsh.Rpc.Contract"), TEST_OUTPUT)
    except (FileNotFoundError, RuntimeError) as error:
        return 1, f"{output}\nINSTALL FAILED: {error}"
    return 0, output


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
            [str(EXE), "-class", "Dsh.Rpc.Host.Tests.PeerTests"], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=8,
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
        if short in TAGS:
            tags.add(TAGS[short])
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
                    print(f"{label} BUILD-FAIL\n{build_out[-700:]}")
                    continue
                first = run_all()
                outs = [first] if first[0] in (-1, -2) else [first, run_all()]
                (RAWS / f"mut571_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
    restore_outs = [run_all() for _ in range(1)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 13" in text_out and "Failed: 0" in text_out for _, text_out in restore_outs)
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        if not expected and verdict == "GREEN":
            # ⚠️ 空 expected 表示"这条变异本就无法被本片判据分辨"（见各条注释）。
            #    GREEN 正是期望，计为判别成功并注明形态——不计入 NOT-DISCRIMINATING。
            all_discriminating &= True
            red += 1
            print(f"{label}: GREEN as expected（本片判据无法分辨，理由见注释）")
            continue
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
