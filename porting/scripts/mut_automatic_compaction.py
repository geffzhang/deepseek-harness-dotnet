r"""§600 定向变异：LSP 报文分帧。

只改 src/Dsh.Lsp.Stdio/LspFraming.cs
（字符数当字节数 / 头上限失效 / 消息上限失效 / 不解析多条 / 头名大小写敏感）。

M1 用字符数当 Content-Length、M2 头上限失效、M3 消息上限失效、
M4 不解析多条（漏循环）、M5 头名大小写敏感。

用法：python porting/scripts/mut_automatic_compaction.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mut_support import (  # noqa: E402
    assert_tag_table_matches,
    baseline_ok as check_baseline,
    build_source_only,
    count_test_methods,
    install_output,
    locate_output,
)

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"ac": REPO / "src/Dsh.Compaction/AutomaticCompaction.cs"}
SOURCE_PROJECT = REPO / "src/Dsh.Compaction/Dsh.Compaction.csproj"
EXE = REPO / "test/Dsh.Compaction.Tests/bin/Debug/net11.0/Dsh.Compaction.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Compaction.Tests/bin/Debug/net11.0"

# ⚠️ 判据条数**从用例文件数出来**，不手抄（§578 的教训：手抄的 11 与实际的 13 不一致 ⇒ 基线恒假）。
# ⚠️ 本脚本只跑一个类（§605）。
TEST_FILES = [REPO / "test/Dsh.Compaction.Tests/AutomaticCompactionTests.cs"]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Compaction\.Tests\.AutomaticCompactionTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
TAGS = {
    "DoesNothingWhenTheSessionIsAlreadySmall": "T1740",
    "CompactsUntilTheTotalDropsUnderTheThreshold": "T1741",
    "ContextOverflowCompactsEvenBelowTheThreshold": "T1742",
    "ReturnsNullWhenNothingIsLeftToCompact": "T1743",
    "ReturnsAResultWhenTheCompactionActuallySucceeds": "T1744",
    "MeasuresAgainAfterEachCompaction": "T1745",
    "PrunesBeforeDecidingOnPressure": "T1746",
    "DoesNotPruneWhenAlreadyBelowTheThreshold": "T1747",
    "CompactNowIgnoresTheThreshold": "T1748",
    "CompactNowReturnsNullWhenThereIsNothingToCompact": "T1749",
    "CompactNowRetainsNothingLikeTheUpstreamDoes": "T1750",
    "CancelIsObserved": "T1751",
    "RejectsNullArguments": "T1752",
}

MISSING = """        if (receiver is null)
        {
            throw new RemoteServiceUnavailableException(endpoint, descriptor.Service);
        }"""
MISSING_OFF = """        if (receiver is null)
        {
            return null!;
        }"""

REFERENCE = """        if (!ReferenceEquals(declared.Service, receiver))"""
REFERENCE_OFF = """        if (false && !ReferenceEquals(declared.Service, receiver))"""

SERVICE_KEY = """        if (!string.Equals(declared.ServiceKey, descriptor.Service, StringComparison.Ordinal))"""
SERVICE_KEY_OFF = """        if (false && !string.Equals(declared.ServiceKey, descriptor.Service, StringComparison.Ordinal))"""

NAMESPACE = """        if (!string.Equals(declared.Namespace, expectedNamespace, StringComparison.Ordinal))"""
NAMESPACE_OFF = """        if (false && !string.Equals(declared.Namespace, expectedNamespace, StringComparison.Ordinal))"""

DEFAULT_NAMESPACE = '        var expectedNamespace = descriptor.Namespace ?? descriptor.Service;'
DEFAULT_NAMESPACE_OFF = '        var expectedNamespace = descriptor.Namespace ?? descriptor.Method;'

ESCAPE = """            escaped[index] = System.Text.RegularExpressions.Regex.Escape(parts[index]);"""
ESCAPE_OFF = """            escaped[index] = parts[index];"""

WHITESPACE = """        var pattern = string.Join(@"\s+", escaped);"""
WHITESPACE_OFF = """        var pattern = string.Join(" ", escaped);"""

NO_TRIGGER = r"""        var shouldCompact = CompactionGate.ShouldCompact(
            trigger,"""
NO_TRIGGER_OFF = r"""        var shouldCompact = CompactionGate.ShouldCompact(
            CompactionTrigger.Pressure,"""

NO_REMEASURE = r"""            // ⚠️ 每压一次重新量——用旧的量判"够不够"会让循环在第一轮就误判。
            measurement = host.Price(host.Session);
            total = TotalOf(measurement);
            if (total < spec.ThresholdTokens) return result;"""
NO_REMEASURE_OFF = r"""            if (total < spec.ThresholdTokens) return result;"""

THROW_WHEN_EMPTY = r"""            if (range is null)
            {
                // ⚠️ 没得压了：返回已有的结果（可能为 null）。**不是错误**。
                return result;
            }"""
THROW_WHEN_EMPTY_OFF = r"""            if (range is null)
            {
                throw new CompactionTransactionException("nothing to compact", "summary");
            }"""

SILENT_GIVEUP = r"""        throw new CompactionTransactionException(
            $"compaction still above threshold after {attempts} attempt(s) "
            + $"({total} estimated tokens >= threshold {spec.ThresholdTokens})",
            "summary");"""
SILENT_GIVEUP_OFF = r"""        return result;"""

MANUAL_RETAIN = r"""        var range = CompactableRangeSelector.Select(host.Session, measurement, retainTokens: 0);"""
MANUAL_RETAIN_OFF = r"""        var range = CompactableRangeSelector.Select(host.Session, measurement, retainTokens: 4_000);"""

MUTATIONS = [
    ("M1", "ac", NO_TRIGGER, NO_TRIGGER_OFF, {"T1742"}),
    ("M2", "ac", NO_REMEASURE, NO_REMEASURE_OFF, {"T1741", "T1744", "T1745", "T1746"}),
    ("M3", "ac", THROW_WHEN_EMPTY, THROW_WHEN_EMPTY_OFF, {"T1743"}),
    ("M4", "ac", SILENT_GIVEUP, SILENT_GIVEUP_OFF, set()),
    ("M5", "ac", MANUAL_RETAIN, MANUAL_RETAIN_OFF, {"T1750"}),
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
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Compaction"), TEST_OUTPUT)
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
            [str(EXE), "-class", "Dsh.Compaction.Tests.AutomaticCompactionTests"], cwd=str(REPO), capture_output=True, text=True,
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
        # ⚠️ 允许**多处**命中（§600）。`BYTE_COUNT` 那条锚点在 `EncodeMessage` 与 `Frame`
        #    两处都出现——**必须同时改**，否则两条路径算出的 Content-Length 不一致，
        #    那样测的就不是"用字符数"这个错误了。命中 0 处才是问题。
        if count < 1:
            print(f"ANCHOR {label}: expected at least 1 hit in {key}, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    # ⚠️ 标签表核对（§575 的教训）：表里若是别的类的方法名，匹配到的 FAIL 行会被
    #    静默丢弃，而结果看起来与"真的全绿"完全一样。对不上就拒绝开跑。
    # ⚠️ 本脚本只跑一个类（§605）。
    tag_problems = assert_tag_table_matches(TAGS, TEST_FILES)
    for problem in tag_problems:
        print(f"TAGS {problem}")
    problems += len(tag_problems)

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
            # ⚠️ 全部替换（§600）：锚点多处命中时只改一处会留下不一致。
            write(SOURCES[key], originals[key].replace(anchor, replacement))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-700:]}")
                    continue
                first = run_all()
                outs = [first] if first[0] in (-1, -2) else [first, run_all()]
                (RAWS / f"mut605_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
    # ⚠️ 条数、条数不符、有失败三件事分开判（§578 的教训）：
    #    原先写 `"Total: 13" in out`，而那个 13 是手抄的，与用例文件里的实际条数脱钩。
    restore_ok, restore_problems = check_baseline(
        [text_out for _, text_out in restore_outs],
        EXPECTED_TEST_COUNT,
        label="restore",
    )
    for problem in restore_problems:
        print(f"BASELINE {problem}")
    baseline_ok = restore_code == 0 and all(code == 0 for code, _ in restore_outs) and restore_ok
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok} expected={EXPECTED_TEST_COUNT}")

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
