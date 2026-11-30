"""§744 定向变异：SDK 内联图片的引用顺序、实际投影与计数守卫各有牙齿。

M109 所有图片都用第一个引用 / M110 图片被丢掉 / M111 少给引用不拒。

用法：python porting/scripts/mut_sdk_image_attachments.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SOURCE = REPO / "src/Dsh.Sdk/SdkPromptContent.cs"
PROJECT = REPO / "test/Dsh.Sdk.Tests/Dsh.Sdk.Tests.csproj"
EXE = REPO / "test/Dsh.Sdk.Tests/bin/Debug/net11.0/Dsh.Sdk.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

PREFIX = "Dsh.Sdk.Tests.SdkPromptContentTests."
TESTS = {
    "T2528": PREFIX + "T2528InlineImagesBecomeOrderedImageBlocks",
    "T2529": PREFIX + "T2529AMismatchedReferenceCountFailsLoud",
}
BY_FULL = {name: tid for tid, name in TESTS.items()}
BY_FULL.update({
    PREFIX + "AStoreFailureIsPropagatedWithoutWrapping": "IMG_STORE_FAILURE",
    PREFIX + "InlineImagesAreDecodedIntoOneOrderedBatchWithCallerNames": "IMG_ORDERED_BATCH",
    PREFIX + "NonCanonicalBase64IsRejectedBeforeAnyStoreCall": "IMG_NON_CANONICAL",
    "Dsh.Sdk.Tests.SdkPromptLiveAgentTests.TheEntranceCheckRejectsADetachedAgentBeforeAnyImageAdmission": "IMG_ENTRANCE",
    "Dsh.Sdk.Tests.SdkPromptLiveAgentTests.ThePostAdmissionRecheckCatchesADetachAcrossTheAsyncBoundary": "IMG_POST_RECHECK",
})
FAIL_RE = re.compile(r"^\s+(Dsh\.Sdk\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

ORDER = "                blocks.Add(new ImageBlock(references[next++]));"
ORDER_OFF = "                blocks.Add(new ImageBlock(references[0]));  // 变异 M109"
DROP = "                blocks.Add(new ImageBlock(references[next++]));"
DROP_OFF = "                _ = references[next++];  // 变异 M110：图片被丢掉"
TOO_FEW = """                if (next >= references.Count)
                {
                    throw new InvalidOperationException("the attachment store returned fewer image references than inputs");
                }
"""
TOO_FEW_OFF = """                // 变异 M111：少给引用不拒
"""

MUTATIONS: list[tuple[str, str, str, set[str]]] = [
    # M109 把第二张图也换成了第一张图的引用，所有"多图有序往返"判据都该红。
    ("M109", ORDER, ORDER_OFF, {
        "T2528", "IMG_STORE_FAILURE", "IMG_ORDERED_BATCH", "IMG_NON_CANONICAL",
        "IMG_ENTRANCE", "IMG_POST_RECHECK",
    }),
    ("M110", DROP, DROP_OFF, {"T2528"}),
    ("M111", TOO_FEW, TOO_FEW_OFF, {"T2529"}),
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
                (RAWS / f"mut744_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"(?:Total:|总计:)\s*119\b", restore_output) is not None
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
