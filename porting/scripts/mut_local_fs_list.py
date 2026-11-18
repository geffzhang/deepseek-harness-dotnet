r"""§474 定向变异：本地目录列举与编辑用读取（listDirectory / readForEdit）。

只改 src/Dsh.Tools/LocalFsList.cs，只跑 Dsh.Tools.Tests.exe。

M1 不判「不是目录」、M2 不排序、M3 readForEdit 只采样前 8192 字节（应当全扫）、
M4 行尾检测看全文而非前 4096、M5 行尾平局判 CRLF（上游是 > 而不是 >=）、
M6 子项探不到时报 file（而不是 other）。

用法：python porting/scripts/mut_local_fs_list.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "ll": REPO / "src/Dsh.Tools/LocalFsList.cs",
}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T492": "LocalFsListTests.ListsDirectChildrenInStableOrderWithoutReadingContent",
    "T493": "LocalFsListTests.RejectsMissingNonDirectoryAndAbortedListingRequests",
    "T494": "LocalFsListTests.TranslatesDirectoryPermissionFailures",
    "T495": "LocalFsListTests.RoundTripsCrlfThroughARealFileRead",
    "T496": "LocalFsListTests.ReadForEditRejectsBinaryAndInvalidUtf8",
    "T497": "LocalFsListTests.ReadForEditPassesALiveSignalThrough",
    "T498": "LocalFsListTests.ReadForEditTranslatesAMidReadAbort",
    "T499": "LocalFsListTests.ReadForEditScansTheWholeFileForBinaryUnlikeReadWholeText",
    "T500": "LocalFsListTests.DetectLineEndingsSamplesOnlyTheFirst4096Chars",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
# ⚠️ 必须锚定 [FAIL]：同一份输出里还有 [SKIP]（§471 的教训）。
FAIL_RE = re.compile(r"^\s+(Dsh\.Tools\.Tests\.LocalFsListTests\.[A-Za-z0-9_]+) \[FAIL\]", re.M)

# ── M1 不判「不是目录」────────────────────────────────────────────────────
NOT_DIR = '''        if (info.Type != FsEntryType.Directory)
        {
            throw new FsError($"cannot list \\"{target.DisplayPath}\\": not a directory", "FS_NOT_DIRECTORY");
        }
'''
NOT_DIR_OFF = '''        if (info.Type != FsEntryType.Directory && false)
        {
            throw new FsError($"cannot list \\"{target.DisplayPath}\\": not a directory", "FS_NOT_DIRECTORY");
        }
'''

# ── M2 不排序 ─────────────────────────────────────────────────────────────
SORT = "        Array.Sort(names, StringComparer.Ordinal);\n"
SORT_OFF = "        // Array.Sort(names, StringComparer.Ordinal);\n"

# ── M3 readForEdit 只采样前 8192 字节 ─────────────────────────────────────
EDIT_FULL_SCAN = "        if (buffer.AsSpan().IndexOf((byte)0) >= 0)\n"
EDIT_FULL_SCAN_OFF = "        if (buffer.AsSpan(0, Math.Min(buffer.Length, 8192)).IndexOf((byte)0) >= 0)\n"

# ── M4 行尾检测看全文 ─────────────────────────────────────────────────────
SAMPLE_SLICE = "        var sample = raw.Length > LineEndingSampleChars ? raw[..LineEndingSampleChars] : raw;\n"
SAMPLE_SLICE_OFF = "        var sample = raw;\n"

# ── M5 行尾平局判 CRLF ────────────────────────────────────────────────────
TIE = "        return crlfCount > lfCount ? LineEndings.Crlf : LineEndings.Lf;\n"
TIE_OFF = "        return crlfCount >= lfCount ? LineEndings.Crlf : LineEndings.Lf;\n"

# ── M6 子项探不到时报 file ────────────────────────────────────────────────
OTHER_FALLBACK = "                childInfo?.Type ?? FsEntryType.Other,\n"
OTHER_FALLBACK_OFF = "                childInfo?.Type ?? FsEntryType.File,\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "ll", NOT_DIR, NOT_DIR_OFF, {"T493"}),
    # M2 按 §198 删条：NTFS 的 `EnumerateFileSystemEntries` **总是按字典序**返回
    # （即使创建顺序打乱也一样）⇒ 去掉 `Array.Sort` 行为不变、本机不可观测。
    # 倒过来说，本机的「已排序」结果**不能证明**我们排了序——这是该判据在 Windows 上的已知局限。
    ("M3", "ll", EDIT_FULL_SCAN, EDIT_FULL_SCAN_OFF, {"T499"}),
    ("M4", "ll", SAMPLE_SLICE, SAMPLE_SLICE_OFF, {"T500"}),
    ("M5", "ll", TIE, TIE_OFF, {"T500"}),
    # M6 按 §198 删条：子项探不到的兜底（`other`）只在悬空链接场景可观测，
    # 而那需要建符号链接（本机无特权）⇒ 本机不可观测。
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
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL[m] for m in FAIL_RE.findall(output) if m in BY_FULL}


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
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut474_{label}.log").write_text(outs[0][1], encoding="utf-8")
                actual = reds(outs[0][1]) & reds(outs[1][1])
                verdict = (
                    "TIMEOUT" if any(c == -1 for c, _ in outs)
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
    restore_outs = [run_all() for _ in range(2)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 442" in out for _, out in restore_outs)
        and not (reds(restore_outs[0][1]) & reds(restore_outs[1][1]))
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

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
