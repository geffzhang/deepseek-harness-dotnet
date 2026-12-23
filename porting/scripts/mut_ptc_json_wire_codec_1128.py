r"""§1128 变异：C313 PTC 扁平前序 JSON 线格式编解码 PtcJsonWireCodec。

判据：Dsh.Tools.Tests 本刀新增的 5 条（PtcJsonWireCodecTests）。
按用户口径只实跑本脚本必要子集，其余既有 PTC/Tools 脚本未跑单列。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")

TARGETS = {
    "tools": (
        REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj",
        "Dsh.Tools.Tests",
        None,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


SUITE = "PtcJsonWireCodecTests"
T2673 = f"{SUITE}.T2673RoundTripsEveryJsonRootPreservingKeysAndContainerOrder"
T2674 = f"{SUITE}.T2674RoundTripsDeepValuesThroughBoundedDepthTokenArray"
T2675 = f"{SUITE}.T2675RejectsMalformedIncompleteAndLossyWireTokens"
T2676 = f"{SUITE}.T2676RejectsDecoratedMarkersAndInvalidLengthsOrKeys"
T2677 = f"{SUITE}.T2677EncodeRejectsUndefinedArrayItemsAndObjectProperties"

PROD = REPO / "src/Dsh.Tools/PtcJsonWireCodec.cs"

# A：不再拒绝 -0。
MINUS_ZERO = """                    if (!double.IsFinite(number.Value) || (number.Value == 0 && double.IsNegative(number.Value))) return null;"""
MINUS_ZERO_ALLOWED = """                    if (!double.IsFinite(number.Value)) return null;"""

# B：容器标记不再校验恰好两个字段。
MARKER_FIELDS = """        if (marker.Entries.Count != 2 ||
            !marker.Entries.TryGetValue("kind", out var kindValue) ||"""
MARKER_ANY_FIELDS = """        if (!marker.Entries.TryGetValue("kind", out var kindValue) ||"""

# C：结尾不再要求所有容器帧已完成。
FRAMES_DONE = """        return frames.Count == 0 ? root : null;"""
FRAMES_ANY = """        return root;"""

# D：对象标记不再拒绝重复键。
UNIQUE_KEYS = """                if (item is not PtcJsonString name || !seen.Add(name.Value)) return false;"""
UNIQUE_KEYS_NOOP = """                if (item is not PtcJsonString name) return false;"""

# E：编码不再拒绝稀疏数组里的 undefined 项。
SPARSE_CHECK = """                        if (array.Items[index] is PtcJsonUndefined)
                        {
                            throw new ArgumentException("cannot encode a sparse JSON array", nameof(value));
                        }
"""
SPARSE_NO_CHECK = ""

MUTATIONS = [
    ("M1128-A", PROD, MINUS_ZERO, MINUS_ZERO_ALLOWED, {T2675}),
    ("M1128-B", PROD, MARKER_FIELDS, MARKER_ANY_FIELDS, {T2676}),
    ("M1128-C", PROD, FRAMES_DONE, FRAMES_ANY, {T2675}),
    ("M1128-D", PROD, UNIQUE_KEYS, UNIQUE_KEYS_NOOP, {T2675}),
    ("M1128-E", PROD, SPARSE_CHECK, SPARSE_NO_CHECK, {T2677}),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def build(target: str) -> tuple[int, str]:
    project, _, _ = TARGETS[target]
    cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(
        cmd, cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run(target: str) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(exe_of(target))], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(target: str, output: str) -> set[str]:
    _, name, _ = TARGETS[target]
    prefix = f"{name}."
    result = set()
    for full in FAIL_RE.findall(output):
        found = full[len(prefix):] if full.startswith(prefix) else full
        result.add(found)
    return result


def total_of(output: str) -> int | None:
    m = re.search(r"Total:\s*(\d+),", output)
    return int(m.group(1)) if m else None


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        raw = handle.read()
    newline = "\r\n" if "\r\n" in raw else "\n"
    return raw.replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {p: read(p) for p in {entry[1] for entry in MUTATIONS}}
    for label, src, anchor, replacement, _ in MUTATIONS:
        if originals[src][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[src][0].count(anchor)} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build("tools")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("tools")
                (LOGDIR / f"mut1128_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("tools", output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build("tools")
    run_code, output = run("tools") if restore_code == 0 else (1, "")
    baseline_total = total_of(output)
    baseline_ok = restore_code == 0 and run_code == 0 and not reds("tools", output)
    print(f"RESTORE tools build={restore_code} run={run_code} baseline_ok={baseline_ok} total={baseline_total}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(output[-800:])
    restore_ok = baseline_ok

    ok = restore_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(
            f"{label}: {verdict} missed={sorted(expected-actual)} "
            f"extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}"
        )
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
