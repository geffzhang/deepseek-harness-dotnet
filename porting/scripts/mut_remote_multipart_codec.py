"""§740 定向变异：multipart 的路径类型、part 去重、未认领、重叠与一取各有牙齿。

M99 数字串当数字下标 / M100 重复 part 不拒 / M101 未认领 part 不拒 /
M102 重叠路径不拒 / M103 附件可取第二次。

用法：python porting/scripts/mut_remote_multipart_codec.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SOURCE = REPO / "src/Dsh.Rpc.Host/RemoteMultipartCodec.cs"
PROJECT = REPO / "test/Dsh.Rpc.Host.Tests/Dsh.Rpc.Host.Tests.csproj"
EXE = REPO / "test/Dsh.Rpc.Host.Tests/bin/Debug/net11.0/Dsh.Rpc.Host.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

PREFIX = "Dsh.Rpc.Host.Tests.RemoteMultipartCodecTests."
TESTS = {
    f"T{n}": PREFIX + name
    for n, name in {
        2515: "T2515NestedBytesSurviveTheMultipartRoundTrip",
        2516: "T2516TheMetadataTableCarriesPathCodecAndPartId",
        2517: "T2517DuplicatePartIdsAreRejected",
        2518: "T2518AnUnclaimedPartIsRejected",
        2519: "T2519AMissingPartIsRejected",
        2520: "T2520OverlappingPathsAreRejected",
        2521: "T2521AStringZeroAndAnArrayIndexAreDifferentPaths",
        2522: "T2522AFrameCannotTakeTheSameAttachmentTwice",
    }.items()
}
BY_FULL = {name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Rpc\.Host\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

NUMERIC_FIELD = """                JsonValueKind.String when !string.IsNullOrEmpty(step.GetString()) =>
                    RemoteAttachmentPathStep.OfField(step.GetString()!),"""
NUMERIC_FIELD_OFF = """                JsonValueKind.String when int.TryParse(step.GetString(), out var fieldIndex) =>
                    RemoteAttachmentPathStep.OfIndex(fieldIndex),  // 变异 M99
                JsonValueKind.String when !string.IsNullOrEmpty(step.GetString()) =>
                    RemoteAttachmentPathStep.OfField(step.GetString()!),"""
DUP_PART = """                if (!declared.Add(metadata.Part))
                {
                    throw new RemoteAttachmentException(
                        "gateway/input-invalid", $"duplicate attachment part \\"{metadata.Part}\\"");
                }
"""
DUP_PART_OFF = """                declared.Add(metadata.Part);  // 变异 M100：重复 part 不拒
"""
UNCLAIMED = """            foreach (var part in message.Parts.Keys)
            {
                if (!declared.Contains(part))
                {
                    throw new RemoteAttachmentException(
                        "gateway/input-invalid", $"unclaimed attachment part \\"{part}\\"");
                }
            }
"""
UNCLAIMED_OFF = """            foreach (var part in message.Parts.Keys)
            {
                _ = part;  // 变异 M101：未认领 part 不拒
            }
"""
OVERLAP = """                if (paths.Any(existing => Overlaps(existing, metadata.Path)))
                {
                    throw new RemoteAttachmentException(
                        "gateway/input-invalid", "attachment paths overlap");
                }
"""
OVERLAP_OFF = """                _ = paths;  // 变异 M102：重叠路径不拒
"""
TAKE_ONCE = """            if (!encoded.Store.TryTake(entry.Reference, out var bytes))
            {
                throw new RemoteAttachmentException(
                    "gateway/internal", $"attachment part \\"{entry.Reference.Id}\\" was already taken");
            }
"""
TAKE_ONCE_OFF = """            encoded.Store.TryTake(entry.Reference, out var bytes);  // 变异 M103：可取第二次
"""

MUTATIONS: list[tuple[str, str, str, set[str]]] = [
    ("M99", NUMERIC_FIELD, NUMERIC_FIELD_OFF, {"T2521"}),
    ("M100", DUP_PART, DUP_PART_OFF, {"T2517"}),
    ("M101", UNCLAIMED, UNCLAIMED_OFF, {"T2518"}),
    ("M102", OVERLAP, OVERLAP_OFF, {"T2520"}),
    ("M103", TAKE_ONCE, TAKE_ONCE_OFF, {"T2522"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(output)}


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def adapt(text: str, newline: str) -> str:
    return text.replace("\r\n", "\n").replace("\n", newline)


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(adapt(text, newline))


def main() -> int:
    original, newline = read(SOURCE)
    problems = 0
    for label, anchor, replacement, _ in MUTATIONS:
        count = original.count(adapt(anchor, newline))
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, anchor, replacement, expected in MUTATIONS:
            write(SOURCE, original.replace(adapt(anchor, newline), adapt(replacement, newline), 1), newline)
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1500:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut740_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}")
            finally:
                write(SOURCE, original, newline)
    finally:
        write(SOURCE, original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"(?:Total:|总计:)\s*94\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-1000:])
        print(restore_output[-1000:])

    print("\n=== VERDICT TABLE ===")
    all_ok = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_ok &= ok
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
        f"{'ALL DISCRIMINATING' if all_ok else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_ok and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
