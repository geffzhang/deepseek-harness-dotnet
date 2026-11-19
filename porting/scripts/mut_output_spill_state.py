r"""§493 定向变异：一次落盘的决策状态机（OutputSpillState）。

只改 src/Dsh.Tools/OutputSpillState.cs，只跑 Dsh.Tools.Tests.exe。

M1 不溢出也落盘、M2 溢出之后不再追加（只在溢出时写）、M3 超上限先开再判、
M4 首次开文件不回填、M5 关失败照清句柄、M6 弃掉时删失败就抛、
M7 弃掉之后允许重开、M8 开失败也发布路径（会删别人的文件）、
M9 报告者抛就冒出去、M10 删文件失败就重试、M11 文件名丢随机后缀、
M12 文件名丢序号、M13 Seal 不幂等（关两次）、M14 负上限不抛、
M15 Offer 里 disabled 检查去掉。

用法：python porting/scripts/mut_output_spill_state.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"oss": REPO / "src/Dsh.Tools/OutputSpillState.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T687": "OutputSpillStateTests.TheFirstOverflowOpensASpillAndBackfillsTheWholeStream",
    "T688": "OutputSpillStateTests.EveryLaterChunkIsAppendedEvenWhenItDoesNotOverflow",
    "T689": "OutputSpillStateTests.NoSpillFileIsCreatedWhileTheStreamStaysWithinTheCap",
    "T690": "OutputSpillStateTests.ASpillOverItsCapIsDiscardedAndItsFileRemoved",
    "T691": "OutputSpillStateTests.TheFirstOverflowNeverOpensAFileWhenTheWholeStreamAlreadyExceedsTheCap",
    "T692": "OutputSpillStateTests.ACloseFailureWithdrawsTheSpillPathWithoutThrowing",
    "T693": "OutputSpillStateTests.ACleanupFailureIsContainedAndTheHandleIsKeptForARetry",
    "T694": "OutputSpillStateTests.AnOpenFailureIsReportedOnceAndCollectionContinues",
    "T695": "OutputSpillStateTests.AWriteFailureAfterTheFileExistsDiscardsTheSpill",
    "T696": "OutputSpillStateTests.AFailedExclusiveOpenNeverUnlinksAPathItDidNotCreate",
    "T697": "OutputSpillStateTests.AReporterThatThrowsIsContained",
    "T698": "OutputSpillStateTests.TheSpillFileNameCarriesThePidTheCounterTheRandomSuffixAndTheLabel",
    "T699": "OutputSpillStateTests.SealingTwiceClosesOnlyOnceAndIsANoOpWithoutASpill",
    "T700": "OutputSpillStateTests.ANegativeCapIsRejectedAtConstruction",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.OutputSpillStateTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 不溢出也落盘 ─────────────────────────────────────────────────────
NO_OVERFLOW_GATE = """        // 不溢出且还没开过文件 ⇒ 这一块不落盘（上游那个 `overflows || spillFd !== undefined`）。
        if (!overflows && _handle is null)
        {
            return;
        }
"""
NO_OVERFLOW_GATE_OFF = ""

# ── M2 溢出之后不再追加（只在溢出时写）─────────────────────────────────
ALWAYS_APPEND = """        // 不溢出且还没开过文件 ⇒ 这一块不落盘（上游那个 `overflows || spillFd !== undefined`）。
        if (!overflows && _handle is null)
        {
            return;
        }
"""
ALWAYS_APPEND_OFF = """        if (!overflows)
        {
            return;
        }
"""

# ── M3 超上限先开再判 ──────────────────────────────────────────────────
CAP_ORDER = """        if (totalBytes > _maxBytes)
        {
            Discard();
            return;
        }

        if (_handle is null && !Open(priorChunks))
        {
            return;
        }
"""
CAP_ORDER_OFF = """        if (_handle is null && !Open(priorChunks))
        {
            return;
        }

        if (totalBytes > _maxBytes)
        {
            Discard();
            return;
        }
"""

# ── M4 首次开文件不回填 ────────────────────────────────────────────────
BACKFILL = """        foreach (var prior in priorChunks)
        {
            if (!_store.Write(handle, prior, out var backfillFailure))
            {
                Fail(backfillFailure ?? new IOException("spill backfill failed"));
                return false;
            }
        }
"""
BACKFILL_OFF = """        _ = priorChunks;
"""

# ── M5 关失败照清句柄 ──────────────────────────────────────────────────
KEEP_HANDLE = """        if (handle is not null)
        {
            if (_store.Close(handle))
            {
                _handle = null;
            }
            // 关不掉就把句柄留着：Seal 还要再试一次。
        }
"""
KEEP_HANDLE_OFF = """        if (handle is not null)
        {
            _ = _store.Close(handle);
            _handle = null;
        }
"""

# ── M6 弃掉时删失败就抛 ────────────────────────────────────────────────
REMOVE_TOLERATE = """        if (path is not null)
        {
            _store.Remove(path);
        }
"""
REMOVE_TOLERATE_OFF = """        if (path is not null)
        {
            _store.Remove(path);
            throw new IOException("mutation: unlink failed");
        }
"""

# ── M7 弃掉之后允许重开 ────────────────────────────────────────────────
DISABLED_GATE = """        if (_disabled)
        {
            return;
        }
"""
DISABLED_GATE_OFF = ""

# ── M8 开失败也发布路径 ────────────────────────────────────────────────
# ⚠️ 变异必须**真的**造出落差：只在成功分支里改 `?? _path` 是空转
#    （失败时 `handle is null` 早就 return 了）。要在**失败分支**里发布路径。
PUBLISH_AFTER = """        var handle = _store.Open(fileName, out var path, out var openFailure);
        if (handle is null)
        {
            Fail(openFailure ?? new IOException("spill open failed"));
            return false;
        }"""
PUBLISH_AFTER_OFF = """        var handle = _store.Open(fileName, out var path, out var openFailure);
        if (handle is null)
        {
            _path = path;
            Fail(openFailure ?? new IOException("spill open failed"));
            return false;
        }"""

# ── M9 报告者抛就冒出去 ────────────────────────────────────────────────
REPORTER_CONTAIN = """        try
        {
            _onFailure(error, _label);
        }
        catch
        {
            // 故意吞掉：这一路存在的目的就是**不让失败冒泡**。
        }
"""
REPORTER_CONTAIN_OFF = """        _onFailure(error, _label);
"""

# ── M10 删文件失败就重试 ──────────────────────────────────────────────
# （用「删两次」表达「重试一次」）
REMOVE_ONCE = """        if (path is not null)
        {
            _store.Remove(path);
        }
"""
REMOVE_ONCE_OFF = """        if (path is not null)
        {
            _store.Remove(path);
            _store.Remove(path);
        }
"""

# ── M11 文件名丢随机后缀 ───────────────────────────────────────────────
NAME_RANDOM = """        return "dsh-subprocess-"
            + processId.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "-"
            + counter.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "-"
            + randomSuffix
            + "-"
            + label
            + ".log";"""
NAME_RANDOM_OFF = """        _ = randomSuffix;
        return "dsh-subprocess-"
            + processId.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "-"
            + counter.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "-"
            + label
            + ".log";"""

# ── M12 文件名丢序号 ──────────────────────────────────────────────────
NAME_COUNTER = """        return "dsh-subprocess-"
            + processId.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "-"
            + counter.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "-"
            + randomSuffix
            + "-"
            + label
            + ".log";"""
NAME_COUNTER_OFF = """        _ = counter;
        return "dsh-subprocess-"
            + processId.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "-"
            + randomSuffix
            + "-"
            + label
            + ".log";"""

# ── M14 负上限不抛 ────────────────────────────────────────────────────
NEGATIVE_CAP = "        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);"
NEGATIVE_CAP_OFF = "        _ = maxBytes < 0;"

# ── M15 Seal 关失败不撤路径 ───────────────────────────────────────────
SEAL_WITHDRAW = """        if (!_store.Close(handle))
        {
            // 落盘不可信：内存结果照留，但不再宣称有个落盘文件。
            _path = null;
        }
"""
SEAL_WITHDRAW_OFF = """        _ = _store.Close(handle);
"""

MUTATIONS = [
    # M1 不溢出也落盘 ⇒ 上限内的流也建文件。
    ("M1", "oss", NO_OVERFLOW_GATE, NO_OVERFLOW_GATE_OFF, {"T689"}),
    # M2 只在溢出时写 ⇒ 落盘缺段。
    ("M2", "oss", ALWAYS_APPEND, ALWAYS_APPEND_OFF, {"T688", "T695"}),
    # M3 超上限先开再判 ⇒ 超限之后还开一个新文件。
    ("M3", "oss", CAP_ORDER, CAP_ORDER_OFF, {"T691"}),
    # M4 首次开文件不回填 ⇒ 落盘只有溢出之后的部分。
    ("M4", "oss", BACKFILL, BACKFILL_OFF, {"T687", "T688", "T690"}),
    # M5 关失败照清句柄 ⇒ Seal 再也没机会关它。
    ("M5", "oss", KEEP_HANDLE, KEEP_HANDLE_OFF, {"T693"}),
    # M6 删失败就抛 ⇒ 落盘失败冒进流的 data 监听。
    ("M6", "oss", REMOVE_TOLERATE, REMOVE_TOLERATE_OFF, {"T690", "T693", "T695"}),
    # M7 弃掉之后允许重开 ⇒ 白开一个注定不完整的文件。
    ("M7", "oss", DISABLED_GATE, DISABLED_GATE_OFF, {"T694"}),
    # M8 开失败也发布路径 ⇒ Discard 会删一个本进程没建过的路径。
    ("M8", "oss", PUBLISH_AFTER, PUBLISH_AFTER_OFF, {"T696"}),
    # M9 报告者抛就冒出去 ⇒ 未捕获异常。
    ("M9", "oss", REPORTER_CONTAIN, REPORTER_CONTAIN_OFF, {"T697"}),
    # M10 删两次 ⇒ 判据里 RemoveCalls 翻倍。
    ("M10", "oss", REMOVE_ONCE, REMOVE_ONCE_OFF, {"T690", "T693"}),
    # M11 文件名丢随机后缀 ⇒ 共享 tmp 目录可预测。
    ("M11", "oss", NAME_RANDOM, NAME_RANDOM_OFF, {"T698"}),
    # M12 文件名丢序号 ⇒ 同进程两次落盘可能撞名。
    ("M12", "oss", NAME_COUNTER, NAME_COUNTER_OFF, {"T698"}),
    # M14 负上限不抛 ⇒ 「超上限」恒成立、落盘一次都开不了。
    ("M14", "oss", NEGATIVE_CAP, NEGATIVE_CAP_OFF, {"T700"}),
    # M15 关失败不撤路径 ⇒ 调用方拿到一个少了尾巴的「完整流」。
    ("M15", "oss", SEAL_WITHDRAW, SEAL_WITHDRAW_OFF, {"T692"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT)], cwd=str(REPO), capture_output=True,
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
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL[m] for m in FAIL_RE.findall(output) if m in BY_FULL}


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
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut493_{label}.log").write_text(outs[0][1], encoding="utf-8")
                actual = reds(outs[0][1]) & reds(outs[1][1])
                verdict = (
                    "TIMEOUT" if any(c == -1 for c, _ in outs)
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    wait_writable(path)
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            wait_writable(path)
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(2)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 656" in out for _, out in restore_outs)
        and not (reds(restore_outs[0][1]) & reds(restore_outs[1][1]))
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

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
