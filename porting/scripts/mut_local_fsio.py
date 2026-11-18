r"""§472 定向变异：本地路径解析与元数据探测（fs-local 的 fsio 路径/探测部分）。

只改 src/Dsh.Tools/LocalFsio.cs，只跑 Dsh.Tools.Tests.exe。

⚠️ 符号链接族与 POSIX 专属判据在 Windows 上跳过，涉及它们的变异按 §198 删条。

M1 空白路径不拒、M2 缺失时不 realpath 祖先（直接返回显示路径）、
M3 probe 跟随符号链接（用 File.Exists 判）、M4 probeNoFollow 不识别链接、
M5 祖先段是文件时不抛、M6 目录报成 file。

用法：python porting/scripts/mut_local_fsio.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "lf": REPO / "src/Dsh.Tools/LocalFsio.cs",
}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T458": "LocalFsioTests.ResolvesARelativePathFromCwdAndRealpathsIt",
    "T459": "LocalFsioTests.UsesTheRealpathedParentAndBasenameWhenTheFileDoesNotExist",
    "T460": "LocalFsioTests.TwoPathsToTheSameFileViaASymlinkShareOneTargetKey",
    "T461": "LocalFsioTests.RealpathsTheNearestExistingAncestorWhenIntermediateDirsAreMissing",
    "T462": "LocalFsioTests.KeepsTheKeyStableAcrossCreateWhenAnAncestorIsASymlink",
    "T463": "LocalFsioTests.RejectsABlankPath",
    "T464": "LocalFsioTests.AnchorsARelativeCwdAndRetainsParentTraversalInTheDisplayPath",
    "T465": "LocalFsioTests.RejectsParentTraversalThroughAMissingDirectoryHierarchy",
    "T466": "LocalFsioTests.RejectsAPathWhoseParentSegmentIsAFile",
    "T467": "LocalFsioTests.ResolvesAnAbsolutePathWithoutPrefixingTheCwd",
    "T468": "LocalFsioTests.ProbeReturnsNullForAMissingPathAndMetadataForAFile",
    "T469": "LocalFsioTests.ProbeReportsADirectory",
    "T470": "LocalFsioTests.ProbeReportsASpecialEntryAsOther",
    "T471": "LocalFsioTests.ProbeReturnsNullWhenAnAncestorSegmentIsAFile",
    "T472": "LocalFsioTests.ProbeNoFollowReportsSymlinksWithoutFollowingThem",
    "T473": "LocalFsioTests.ProbeNoFollowReturnsNullForAMissingPathOrAFileValuedAncestor",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
# ⚠️ 必须锚定 [FAIL]：同一份输出里还有 [SKIP]（§471 的教训）。
FAIL_RE = re.compile(r"^\s+(Dsh\.Tools\.Tests\.LocalFsioTests\.[A-Za-z0-9_]+) \[FAIL\]", re.M)

# ── M1 空白路径不拒 ───────────────────────────────────────────────────────
BLANK_GUARD = '        if (path.Trim().Length == 0)\n        {\n            throw new FsError("file_path must be a non-empty string", "FS_NOT_FOUND");\n        }\n'
BLANK_GUARD_OFF = '        if (path.Trim().Length == 0 && false)\n        {\n            throw new FsError("file_path must be a non-empty string", "FS_NOT_FOUND");\n        }\n'

# ── M2 缺失时不 realpath 祖先（直接返回显示路径）──────────────────────────
# 变异：祖先循环不再拼回真实路径，直接用显示路径当键。
ANCESTOR_WALK = "                var joined = Path.Combine([realAncestor, .. missing]);\n                return Task.FromResult(new LocalTarget(displayPath, FsVocabulary.TargetKey(joined)));\n"
ANCESTOR_WALK_OFF = "                _ = missing;\n                return Task.FromResult(new LocalTarget(displayPath, FsVocabulary.TargetKey(displayPath)));\n"

# ── M3 probe 跟随符号链接（把目录判成文件）────────────────────────────────
PROBE_DIR = "        var isDir = Directory.Exists(absolutePath);\n        var type = isDir ? FsEntryType.Directory : (ExistsAsFile(absolutePath) ? FsEntryType.File : FsEntryType.Other);\n"
PROBE_DIR_OFF = "        var isDir = false;\n        var type = ExistsAsFile(absolutePath) ? FsEntryType.File : FsEntryType.Other;\n"

# ── M4 probeNoFollow 不识别链接 ───────────────────────────────────────────
NOFOLLOW_LINK = "        if (info.LinkTarget is { } linkTarget)\n"
NOFOLLOW_LINK_OFF = "        if (info.LinkTarget is { } linkTarget && false)\n"

# ── M5 祖先段是文件时不抛 ─────────────────────────────────────────────────
ANCESTOR_FILE_GUARD = "        if (AncestorIsFile(displayPath))\n"
ANCESTOR_FILE_GUARD_OFF = "        if (AncestorIsFile(displayPath) && false)\n"

# ── M6 目录的 size 报成文件长度 ───────────────────────────────────────────
DIR_SIZE = "            isDir ? 0 : info.Length);\n"
DIR_SIZE_OFF = "            info.Length);\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "lf", BLANK_GUARD, BLANK_GUARD_OFF, {"T463"}),
    # M2 按 §198 删条：本机不可观测。临时目录**没有符号链接成分**（`realpath(root) == root`），
    # 而 Windows 上 `LocalDisplayPath` 已对 `..` 归一化 ⇒ 变异后用 `displayPath` 当键结果**恰好相等**。
    # 它不是判据缺陷，是环境限制：要让它可观测需要「根目录本身是链接」的场景，而那需要建符号链接。
    ("M3", "lf", PROBE_DIR, PROBE_DIR_OFF, {"T469"}),
    ("M5", "lf", ANCESTOR_FILE_GUARD, ANCESTOR_FILE_GUARD_OFF, {"T466"}),
    ("M6", "lf", DIR_SIZE, DIR_SIZE_OFF, {"T469"}),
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
                (RAWS / f"mut472_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 415" in out for _, out in restore_outs)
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
