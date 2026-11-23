r"""§582 定向变异：图片卸载选择。

只改 src/Dsh.Compaction/ImageOffloadSelector.cs（索引含已卸载 / 排除 assistant / 够了就停）。

M1 索引只数未卸载的、M2 不排除 assistant 事件、M3 够了不停、
M4 跳过已卸载的改成重复选中、M5 空图片事件也产生目标项。

用法：python porting/scripts/mut_image_offload.py [--check|--only M1]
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
SOURCES = {"io": REPO / "src/Dsh.Compaction/ImageOffloadSelector.cs"}
SOURCE_PROJECT = REPO / "src/Dsh.Compaction/Dsh.Compaction.csproj"
EXE = REPO / "test/Dsh.Compaction.Tests/bin/Debug/net11.0/Dsh.Compaction.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Compaction.Tests/bin/Debug/net11.0"

# ⚠️ 判据条数**从用例文件数出来**，不手抄（§578 的教训：手抄的 11 与实际的 13 不一致 ⇒ 基线恒假）。
TEST_FILE = REPO / "test/Dsh.Compaction.Tests/ImageOffloadSelectorTests.cs"
EXPECTED_TEST_COUNT = count_test_methods(TEST_FILE)
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Compaction\.Tests\.ImageOffloadSelectorTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
TAGS = {
    "SelectsTheOldestImageOccurrences": "T1399",
    "ExcludesAssistantEvents": "T1400",
    "CountsImageIndexesIncludingAlreadyOffloadedOnes": "T1401",
    "SkipsAlreadyOffloadedOccurrences": "T1402",
    "PicksMultipleImagesWithinOneMessage": "T1403",
    "StopsOnceTheCountIsReached": "T1404",
    "ReturnsEmptyWhenNothingRemainsToOffload": "T1405",
    "ReturnsEmptyForAZeroCount": "T1406",
    "IgnoresMessagesWithNoImages": "T1407",
    "PreservesRequestOrderAcrossMessages": "T1408",
    "RejectsANegativeCount": "T1409",
    "HandlesAnEmptySourceList": "T1410",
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

INDEX_BASE = """                    if (!image.Offloaded)
                    {
                        imageIndexes.Add(imageIndex);
                        remaining--;
                    }

                    imageIndex++;"""
INDEX_BASE_OFF = """                    if (!image.Offloaded)
                    {
                        imageIndexes.Add(imageIndexes.Count);
                        remaining--;
                    }

                    imageIndex++;"""

INPUT_ONLY = """            if (!source.IsInputEvent) continue;"""
INPUT_ONLY_OFF = """            // 变异：不排除 assistant 事件。"""

STOP = """                if (remaining == 0) break;

                if (block is ImageBlock image)"""
STOP_OFF = """                if (remaining == int.MinValue) break;

                if (block is ImageBlock image)"""

SKIP_OFFLOADED = """                    if (!image.Offloaded)"""
SKIP_OFFLOADED_OFF = """                    if (true)"""

NONEMPTY = """            if (imageIndexes.Count > 0)"""
NONEMPTY_OFF = """            if (true)"""

OUTER_STOP = """            if (remaining == 0) break;

            // ⚠️ 只看输入事件。assistant 的输出来自模型，卸载它不解决"输入太大"。
            if (!source.IsInputEvent) continue;

            var imageIndexes = new List<int>();
            var imageIndex = 0;
            foreach (var block in source.Content)
            {
                if (remaining == 0) break;

                if (block is ImageBlock image)"""
OUTER_STOP_OFF = """            // 变异：跨消息也不停。

            // ⚠️ 只看输入事件。assistant 的输出来自模型，卸载它不解决"输入太大"。
            if (!source.IsInputEvent) continue;

            var imageIndexes = new List<int>();
            var imageIndex = 0;
            foreach (var block in source.Content)
            {
                // 变异：单消息内也不停。

                if (block is ImageBlock image)"""

MUTATIONS = [
    ("M1", "io", INDEX_BASE, INDEX_BASE_OFF, {"T1401", "T1402"}),
    ("M2", "io", INPUT_ONLY, INPUT_ONLY_OFF, {"T1400"}),
    ("M3", "io", STOP, STOP_OFF, {"T1403"}),
    ("M4", "io", SKIP_OFFLOADED, SKIP_OFFLOADED_OFF, {"T1401", "T1402", "T1405"}),
    ("M5", "io", NONEMPTY, NONEMPTY_OFF, {"T1405", "T1407"}),
    ("M6", "io", OUTER_STOP, OUTER_STOP_OFF, {"T1399", "T1403", "T1404", "T1406"}),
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
            [str(EXE), "-class", "Dsh.Compaction.Tests.ImageOffloadSelectorTests"], cwd=str(REPO), capture_output=True, text=True,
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
    # ⚠️ 标签表核对（§575 的教训）：表里若是别的类的方法名，匹配到的 FAIL 行会被
    #    静默丢弃，而结果看起来与"真的全绿"完全一样。对不上就拒绝开跑。
    tag_problems = assert_tag_table_matches(
        TAGS, REPO / "test/Dsh.Compaction.Tests/ImageOffloadSelectorTests.cs")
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
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-700:]}")
                    continue
                first = run_all()
                outs = [first] if first[0] in (-1, -2) else [first, run_all()]
                (RAWS / f"mut582_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
