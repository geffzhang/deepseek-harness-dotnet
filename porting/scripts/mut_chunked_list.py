"""§448 定向变异：持久分块列表（util/chunked-list/src/index.ts）。

只改 src/Dsh.Session.Projection/ChunkedList.cs，只跑 Dsh.Session.Projection.Tests.exe。
M1 打容量门（>= / >）、M2 打「没满时共享更早的块」（previous 指向）、
M3 打 iterate 的反向展开顺序、M4 打空块校验、M5 打超容量校验、
M6 打未知字段校验、M7 打链完整性双向判定、M8 打值校验。

⚠️ 本片脚本跑 Dsh.Session.Projection.Tests 工程，与动该工程的其它脚本共用工程
⇒ build 会互相踩，必须串行。
⚠️ 本片不做进变异表的分支：upstream catalog.ts / structured.ts / 其余 17 个文件。

用法：python porting/scripts/mut_chunked_list.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "chunked": REPO / "src/Dsh.Session.Projection/ChunkedList.cs",
}
PROJECT = REPO / "test/Dsh.Session.Projection.Tests/Dsh.Session.Projection.Tests.csproj"
EXE = REPO / "test/Dsh.Session.Projection.Tests/bin/Debug/net11.0/Dsh.Session.Projection.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T214": "ChunkedListTests.IteratesAnEmptyListAndRetainsNullValues",
    "T215": "ChunkedListTests.KeepsEveryPrefixUnchangedAcrossChunkRolloversAndDivergentAppends",
    "T216": "ChunkedListTests.RetainsStoredObjectsByReference",
    "T217": "ChunkedListTests.RestoresJsonCheckpointsAndAppendsAtAndAfterRollover",
    "T218": "ChunkedListTests.RejectsAnInvalidCheckpoint",
}
BY_FULL = {"Dsh.Session.Projection.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Session\.Projection\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

# ── 容量门（满块才开新块）──────────────────────────────────────────────────
CAPACITY_GATE = (
    "        if (head is null || head.Values.Count >= ChunkedLists.ChunkCapacity)\n"
)
# 用 > ⇒ 块会长到 65 个值才翻转（前缀 64 的 previous 判据红）。
CAPACITY_GATE_OFF = (
    "        if (head is null || head.Values.Count > ChunkedLists.ChunkCapacity)\n"
)

# ── 没满时共享更早的块（previous 指向）─────────────────────────────────────
APPEND_PREVIOUS = "        return new ChunkedList<T>(extended, head.Previous);\n"
# 把 head 自己当 previous ⇒ 每块多套一层、结构共享判据红。
APPEND_PREVIOUS_OFF = "        return new ChunkedList<T>(extended, head);\n"

# ── iterate 的反向展开顺序 ─────────────────────────────────────────────────
ITERATE_ORDER = "        for (var index = chunks.Count - 1; index >= 0; index -= 1)\n"
# 正向展开 ⇒ 最新块在前，顺序全反。
ITERATE_ORDER_OFF = "        for (var index = 0; index < chunks.Count; index += 1)\n"

# ── 空块校验 ────────────────────────────────────────────────────────────────
EMPTY_CHUNK = (
    "            if (node.Values.Count == 0)\n"
    "            {\n"
    "                return ChunkedListFailureKind.EmptyChunk;\n"
    "            }\n"
)
# 只拒「负数量」这种不可能的值 ⇒ 空块漏过。
EMPTY_CHUNK_OFF = (
    "            if (node.Values.Count < 0)\n"
    "            {\n"
    "                return ChunkedListFailureKind.EmptyChunk;\n"
    "            }\n"
)

# ── 超容量校验 ──────────────────────────────────────────────────────────────
OVERSIZED_CHUNK = (
    "            if (node.Values.Count > ChunkedLists.ChunkCapacity)\n"
    "            {\n"
    "                return ChunkedListFailureKind.OversizedChunk;\n"
    "            }\n"
)
# 上限放宽到 65 ⇒ 65 个值那一档漏过。
OVERSIZED_CHUNK_OFF = (
    "            if (node.Values.Count > ChunkedLists.ChunkCapacity + 1)\n"
    "            {\n"
    "                return ChunkedListFailureKind.OversizedChunk;\n"
    "            }\n"
)

# ── 未知字段校验 ────────────────────────────────────────────────────────────
UNKNOWN_FIELD = (
    "            if (node.HasUnknownFields)\n"
    "            {\n"
    "                return ChunkedListFailureKind.UnknownField;\n"
    "            }\n"
)
# 不认识 extra 字段 ⇒ 上游 .strict() 那条后果丢了。
UNKNOWN_FIELD_OFF = (
    "            if (node.HasUnknownFields && node.Values.Count == 0)\n"
    "            {\n"
    "                return ChunkedListFailureKind.UnknownField;\n"
    "            }\n"
)

# ── 链完整性双向判定 ────────────────────────────────────────────────────────
CHAIN = (
    "            var isLast = index == nodes.Count - 1;\n"
    "            if (isLast == node.HasPrevious)\n"
    "            {\n"
    "                return ChunkedListFailureKind.InvalidPrevious;\n"
    "            }\n"
)
# 只判「非最后一块必须声明有 previous」⇒ 最后一块声明了却缺下一截也能过。
CHAIN_OFF = (
    "            var isLast = index == nodes.Count - 1;\n"
    "            if (!isLast && !node.HasPrevious)\n"
    "            {\n"
    "                return ChunkedListFailureKind.InvalidPrevious;\n"
    "            }\n"
)

# ── 值校验 ──────────────────────────────────────────────────────────────────
VALUE_CHECK = (
    "                    if (!isValidValue(value))\n"
    "                    {\n"
    "                        return ChunkedListFailureKind.InvalidValue;\n"
    "                    }\n"
)
# 不校验值 ⇒ 非法值那一档漏过。
VALUE_CHECK_OFF = (
    "                    if (isValidValue(value) && value is null)\n"
    "                    {\n"
    "                        return ChunkedListFailureKind.InvalidValue;\n"
    "                    }\n"
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # 容量门 >：前缀 64/65 的 previous 判据红。
    # ⚠️ 按实测连带 T217（那条也构造 130 个值、每轮 Flatten 校验）。
    ("M1", "chunked", CAPACITY_GATE, CAPACITY_GATE_OFF, {"T215", "T217"}),
    # previous 指向自己：结构共享判据红。
    # ⚠️ 按实测连带 T217（它的 Flatten 沿 previous 走、链被套坏后节点数不对）。
    ("M2", "chunked", APPEND_PREVIOUS, APPEND_PREVIOUS_OFF, {"T215", "T217"}),
    # iterate 正向：所有顺序判据红。
    # ⚠️ 按实测连带 T217（它逐位断言 0..129 的顺序）。
    ("M3", "chunked", ITERATE_ORDER, ITERATE_ORDER_OFF, {"T215", "T217"}),
    # 空块：T218 的空块那档红。
    ("M4", "chunked", EMPTY_CHUNK, EMPTY_CHUNK_OFF, {"T218"}),
    # 超容量：T218 的 65 个值那档红。
    ("M5", "chunked", OVERSIZED_CHUNK, OVERSIZED_CHUNK_OFF, {"T218"}),
    # 未知字段：T218 的 extra 两档红。
    ("M6", "chunked", UNKNOWN_FIELD, UNKNOWN_FIELD_OFF, {"T218"}),
    # 链完整性单向：T218 的最后一条正对照红。
    ("M7", "chunked", CHAIN, CHAIN_OFF, {"T218"}),
    # 值校验：T218 的非法值两档红。
    ("M8", "chunked", VALUE_CHECK, VALUE_CHECK_OFF, {"T218"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=180,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {
        BY_FULL.get(full, full)
        for full in FAIL_RE.findall(output)
        if full not in UNSTABLE
    }


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    path.write_bytes(raw.encode("utf-8"))


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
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
        for label, key, anchor, replacement, expected in mutations:
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut448_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut448_{label}_timeout1.log").write_text(
                        output + "\n=== SECOND RUN ===\n" + output_2, encoding="utf-8")
                    run_code, output = run_all()
                    run_code_2, output_2 = run_all()
                actual = reds(output) & reds(output_2)
                verdict = (
                    "TIMEOUT" if run_code == -1 or run_code_2 == -1
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    _, restore_output_2 = run_all() if restore_code == 0 else (1, "")
    restore_reds = reds(restore_output) & reds(restore_output_2)
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not restore_reds
        and "Total: 44" in restore_output
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")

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
