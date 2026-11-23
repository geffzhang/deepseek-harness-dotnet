r"""§568 定向变异：压缩 checkpoint 来源。

只改 src/Dsh.Compaction/{CompactionId,CompactCheckpointSource}.cs。

M1 谓词只看类型不看 Kind、M2 Kind 常量改词、M3 允许空 compaction id、
M4 Equals 比内部字段而非 Value、M5 Value 退回 null、M6 AsCheckpoint 走 Kind 分支伪造。

用法：python porting/scripts/mut_compaction_checkpoint.py [--check|--only M1]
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
ID_FILE = REPO / "src/Dsh.Compaction/CompactionId.cs"
SRC_FILE = REPO / "src/Dsh.Compaction/CompactCheckpointSource.cs"
SOURCES = {"id": ID_FILE, "src": SRC_FILE}
SOURCE_PROJECT = REPO / "src/Dsh.Compaction/Dsh.Compaction.csproj"
EXE = REPO / "test/Dsh.Compaction.Tests/bin/Debug/net11.0/Dsh.Compaction.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Compaction.Tests/bin/Debug/net11.0"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Compaction\.Tests\.CompactCheckpointSourceTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
TAGS = {
    "CarriesTheCheckpointMarkerAsItsKind": "T1271",
    "KeepsTheCompactionIdAndOmitsAnAbsentCommand": "T1272",
    "KeepsTheCommandIdWhenOneIsSupplied": "T1273",
    "RecognizesItselfAsACheckpoint": "T1274",
    "RejectsOtherMessageSources": "T1275",
    "RecognizesItselfByTypeNotByStringComparison": "T1276",
    "RecognizesAnOpaqueSourceWhoseKindMatches": "T1277",
    "DoesNotRecognizeAnOpaqueSourceWithAnotherKind": "T1283",
    "RejectsAnEmptyCompactionId": "T1278",
    "CompactionIdDefaultsToAnEmptyValueNotANull": "T1279",
    "ComparesCompactionIdsByValue": "T1280",
    "ComparesCommandIdsByValue": "T1281",
    "DistinguishesCompactionIdsFromCommandIds": "T1282",
}

KIND_CHECK = """        OpaqueMessageSource opaque => string.Equals(
            opaque.SourceKind, CompactCheckpointMessageSource.MarkerKind, StringComparison.Ordinal),
        _ => false,"""
KIND_CHECK_OFF = """        _ => true,"""

MARKER = '    public const string MarkerKind = "compact-checkpoint";'
MARKER_OFF = '    public const string MarkerKind = "compaction-checkpoint";'

EMPTY_GUARD = """        if (compactionId.IsEmpty)
        {
            throw new ArgumentException(
                "a compaction checkpoint must name a non-empty compaction id", nameof(compactionId));
        }

"""
EMPTY_GUARD_OFF = ""

EQ_C = """    public bool Equals(CompactionId other) =>
        string.Equals(Value, other.Value, StringComparison.Ordinal);"""
EQ_C_OFF = """    public bool Equals(CompactionId other) =>
        string.Equals(_value, other._value, StringComparison.Ordinal);"""

# M5：变异 CommandId 的 IsEmpty（`string.IsNullOrEmpty` → `_value is null`），
# 于是"空串"不再被当成"没有 id"。用构造器签名定位（两个 struct 的内部一模一样，
# 只有 `public CompactionId(string value)` / `public CommandId(string value)` 能区分）。
VALUE = """    public CommandId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>标识字符串；默认值为空串而非 <see langword="null"/>。</summary>
    public string Value => _value ?? string.Empty;"""
VALUE_OFF = """    public CommandId(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>标识字符串；默认值为空串而非 <see langword="null"/>。</summary>
    public string Value => _value!;"""

AS_CHECKPOINT = """    public static CompactCheckpointMessageSource? AsCheckpoint(MessageSource? source) =>
        source as CompactCheckpointMessageSource;"""
AS_CHECKPOINT_OFF = """    public static CompactCheckpointMessageSource? AsCheckpoint(MessageSource? source) =>
        source as CompactCheckpointMessageSource
        ?? (IsCheckpoint(source) ? Create(new CompactionId("recovered")) : null);"""

MUTATIONS = [
    ("M1", "src", KIND_CHECK, KIND_CHECK_OFF, {"T1275", "T1283"}),
    ("M2", "src", MARKER, MARKER_OFF, {"T1271", "T1277"}),
    ("M3", "src", EMPTY_GUARD, EMPTY_GUARD_OFF, {"T1278"}),
    ("M4", "id", EQ_C, EQ_C_OFF, {"T1280"}),
    ("M5", "id", VALUE, VALUE_OFF, {"T1281"}),
    ("M6", "src", AS_CHECKPOINT, AS_CHECKPOINT_OFF, {"T1277"}),
]


def build() -> tuple[int, str]:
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
            [str(EXE), "-class", "Dsh.Compaction.Tests.CompactCheckpointSourceTests"], cwd=str(REPO), capture_output=True, text=True,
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
                (RAWS / f"mut568_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
