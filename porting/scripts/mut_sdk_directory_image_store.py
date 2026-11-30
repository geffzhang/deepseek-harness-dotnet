"""§746 定向变异：目录图片存储的地址、形状、去重与格式边界各有牙齿。

M115 丢 sha256 前缀 / M116 不验 IHDR / M117 覆盖已发布对象 / M118 放行 jpeg。

用法：python porting/scripts/mut_sdk_directory_image_store.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SOURCE = REPO / "src/Dsh.Sdk/SdkDirectoryImageStore.cs"
PROJECT = REPO / "test/Dsh.Sdk.Tests/Dsh.Sdk.Tests.csproj"
EXE = REPO / "test/Dsh.Sdk.Tests/bin/Debug/net11.0/Dsh.Sdk.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

PREFIX = "Dsh.Sdk.Tests.SdkDirectoryImageStoreTests."
TESTS = {
    f"T{n}": PREFIX + name
    for n, name in {
        2537: "T2537APngIsStoredAtItsSha256Address",
        2539: "T2539ADifferentObjectAtTheSameAddressFailsLoud",
        2540: "T2540AnUnsupportedMediaTypeIsRejectedByName",
        2541: "T2541AMalformedPngIsRejected",
    }.items()
}
BY_FULL = {name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Sdk\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

PREFIX_ID = 'new AttachmentId("sha256:" + digest),'
PREFIX_ID_OFF = 'new AttachmentId(digest),  // 变异 M115'
IHDR = """        if (data.Length < 24
            || !data.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature)
            || !BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8, 4)).Equals(13)
            || !data.AsSpan(12, 4).SequenceEqual("IHDR"u8))"""
IHDR_OFF = """        if (!BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8, 4)).Equals(13)
            || !data.AsSpan(12, 4).SequenceEqual("IHDR"u8))  // 变异 M116：不验长度与签名"""
COLLISION = """            if (!existing.AsSpan().SequenceEqual(bytes))
            {
                throw new InvalidOperationException(
                    "SDK image store found a different object at the content-addressed path: " + target);
            }

            return;"""
COLLISION_OFF = """            return;  // 变异 M117：撞名不比对，直接当同一对象"""
MEDIA = """            if (!string.Equals(input.MediaType, "image/png", StringComparison.Ordinal))
            {
                throw new NotSupportedException(
                    $"SDK image store does not decode \\"{input.MediaType}\\"; only image/png is supported");
            }
"""
MEDIA_OFF = """            // 变异 M118：jpeg 也放行
"""

MUTATIONS: list[tuple[str, str, str, set[str]]] = [
    ("M115", PREFIX_ID, PREFIX_ID_OFF, {"T2537"}),
    ("M116", IHDR, IHDR_OFF, {"T2541"}),
    ("M117", COLLISION, COLLISION_OFF, {"T2539"}),
    ("M118", MEDIA, MEDIA_OFF, {"T2540"}),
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
                (RAWS / f"mut746_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"(?:Total:|总计:)\s*126\b", restore_output) is not None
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
