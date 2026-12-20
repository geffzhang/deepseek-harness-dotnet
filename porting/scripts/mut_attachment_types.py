from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SRC = REPO / "src/Dsh.Ai"
PROJECT = REPO / "test/Dsh.Ai.Tests/Dsh.Ai.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")
EXE = (
    Path(ARTIFACTS) / "bin/Dsh.Ai.Tests/debug/Dsh.Ai.Tests.exe"
    if ARTIFACTS
    else REPO / "test/Dsh.Ai.Tests/bin/Debug/net11.0/Dsh.Ai.Tests.exe"
)
TYPES = "AttachmentTypesTests"

MUTATIONS = [
    (
        "M1092T-A",
        SRC / "AttachmentStorage.cs",
        "        error is IAttachmentCodedError { Code: { } code } && AllCodes.Contains(code);",
        "        error is AttachmentException { Code: { } code } && AllCodes.Contains(code);",
        {f"{TYPES}.ErrorCodes_ClassifyAllSeventeenCodesIntoAdmissionAndStorageSets"},
    ),
    (
        "M1092T-B",
        SRC / "AttachmentStorage.cs",
        "        AttachmentCorrupt,\n",
        "",
        {f"{TYPES}.ErrorCodes_ClassifyAllSeventeenCodesIntoAdmissionAndStorageSets"},
    ),
    (
        "M1092T-C",
        SRC / "AttachmentStorage.cs",
        "        error is IAttachmentCodedError { Code: { } code } && ImageAdmissionCodes.Contains(code);",
        "        error is IAttachmentCodedError { Code: { } code } && AllCodes.Contains(code);",
        {f"{TYPES}.ErrorCodes_ClassifyAllSeventeenCodesIntoAdmissionAndStorageSets"},
    ),
    (
        "M1092T-D",
        SRC / "AttachmentPayloads.cs",
        "public sealed record EncodedFileAttachment(string Data, string? Name = null);",
        "public sealed record EncodedFileAttachment(string Data, string? Name = \"file\");",
        {f"{TYPES}.EncodedPayloads_PreserveWireFieldsAndOptionalNames"},
    ),
    (
        "M1092T-E",
        SRC / "AttachmentPayloads.cs",
        "public sealed record AttachmentFilePart(FileAttachmentRef Attachment) : AttachmentAdmissionPart;",
        "public sealed record AttachmentFilePart(FileAttachmentRef Attachment) : PromptContentPart;",
        {f"{TYPES}.PromptContentParts_AreAnAttachmentAdmissionSubsetAndFilePartIsNotPromptContent"},
    ),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def build():
    cmd = ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                          encoding="utf-8", errors="replace")
    return proc.returncode, proc.stdout + proc.stderr


def run():
    try:
        proc = subprocess.run([str(EXE)], cwd=str(REPO), capture_output=True, text=True,
                              encoding="utf-8", errors="replace", timeout=120)
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output):
    result = set()
    prefix = "Dsh.Ai.Tests."
    for full in FAIL_RE.findall(output):
        name = full[len(prefix):] if full.startswith(prefix) else full
        result.add(name)
    return result


def read(path):
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def write(path, text, newline):
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main():
    originals = {p: read(p) for p in {entry[1] for entry in MUTATIONS}}
    for label, src, anchor, replacement, _ in MUTATIONS:
        hits = originals[src][0].count(anchor)
        if hits != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={hits} noop={anchor == replacement}")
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
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1092t_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"Total:\s*273\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(restore_output[-800:])

    ok = baseline_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(f"{label}: {verdict} missed={sorted(expected-actual)} extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={baseline_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
