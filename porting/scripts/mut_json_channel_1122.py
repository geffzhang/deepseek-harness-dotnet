r"""§1122 变异：C313 PTC 有界 JSON 帧通道 JsonChannel。

判据：Dsh.Tools.Tests 本刀新增的 11 条（JsonChannelTests）。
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


SUITE = "JsonChannelTests"
T2614 = f"{SUITE}.T2614ReassemblesSplitHeadersAndMultibyteUtf8Bodies"
T2615 = f"{SUITE}.T2615ConsecutiveFramesKeepOrderAndDrainAwaitsReceipts"
T2616 = f"{SUITE}.T2616RejectsEmptyAndOversizedDeclaredFramesBeforeTheirBody"
T2617 = f"{SUITE}.T2617ContainsMalformedJsonInvalidUtf8AndReceiverFailures"
T2618 = f"{SUITE}.T2618RejectsOversizedWritesAndClosedChannelWrites"
T2619 = f"{SUITE}.T2619ReportsPeerEndWhileAProgramIsActive"
T2620 = f"{SUITE}.T2620CloseStopsDispatchingDataEndAndError"
T2621 = f"{SUITE}.T2621CloseRejectsPendingWritesAndDrainSwallowsTheirFailures"
T2622 = f"{SUITE}.T2622QueuedBytesCountUnsettledWritesAgainstTheSameCap"
T2623 = f"{SUITE}.T2623TransportErrorReportsIoAndCloseOnlySettlesWrites"
T2624 = f"{SUITE}.T2624SerializedBytesUseTheSameMeterVocabularyAsThePrecheck"

PROD = REPO / "src/Dsh.Tools/JsonChannel.cs"

# A：不必再界定帧长度，超长帧头被接受。
LENGTH_CHECK = """                    if (length == 0 || length > (uint)_maxBytes)
                    {
                        throw new InvalidOperationException(
                            $"control frame exceeds {_maxBytes} bytes or is empty");
                    }
"""
NO_LENGTH_CHECK = ""

# B：队列预算只看单帧，不把在途写字节计入。
QUEUE_CHECK = """        if (size is null || _queuedBytes + size.Value > _maxBytes)
"""
QUEUE_SINGLE = """        if (size is null)
"""

# C：close 不清在途写。
CLOSE_WRITES = """        FinishWrites(new InvalidOperationException("control channel is closed"));
        _transport.Detach();"""
CLOSE_NO_WRITES = """        _transport.Detach();"""

# D：peer EOF 不再报 failure。
END_FAILURE = """            _failure(
                new InvalidOperationException("control channel ended before the program settled"),
                JsonChannelFailureKind.Io);
"""
END_NO_FAILURE = ""

# E：非 ASCII 也按 \uXXXX 转义（默认 JsonNode 口径），与 meter 不一致。
SERIALIZE_APPEND = """                            text.Append(code);"""
SERIALIZE_NODE = r'''                            text.Append("\\u").Append(((int)code).ToString("x4", CultureInfo.InvariantCulture));'''

MUTATIONS = [
    ("M1122-A", PROD, LENGTH_CHECK, NO_LENGTH_CHECK, {T2616}),
    ("M1122-B", PROD, QUEUE_CHECK, QUEUE_SINGLE, {T2622}),
    ("M1122-C", PROD, CLOSE_WRITES, CLOSE_NO_WRITES, {T2621}),
    ("M1122-D", PROD, END_FAILURE, END_NO_FAILURE, {T2619}),
    ("M1122-E", PROD, SERIALIZE_APPEND, SERIALIZE_NODE, {T2624}),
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
                (LOGDIR / f"mut1122_{label}.log").write_text(output, encoding="utf-8")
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
