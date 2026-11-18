r"""§473 定向变异：本地读取原语（fs-local 的 readWholeText/streamWholeText/readTextForDiff）。

只改 src/Dsh.Tools/LocalFsRead.cs，只跑 Dsh.Tools.Tests.exe。

M1 目录不单独判（报 FS_NOT_FOUND 而不是 FS_NOT_REGULAR_FILE）、M2 二进制采样不限 8192、
M3 非法 UTF-8 静默替换、M4 流不做跨块拼接、M5 diff 的「严格低于」写成 <=、
M6 取消降级成 null（而不是照抛）。

用法：python porting/scripts/mut_local_fs_read.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "lr": REPO / "src/Dsh.Tools/LocalFsRead.cs",
}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T474": "LocalFsReadTests.ReadsASmallFile",
    "T475": "LocalFsReadTests.RejectsAMissingFileAndADirectory",
    "T476": "LocalFsReadTests.RejectsBinaryAndInvalidUtf8",
    "T477": "LocalFsReadTests.HonorsAPreAbortedSignal",
    "T478": "LocalFsReadTests.PassesALiveSignalThrough",
    "T479": "LocalFsReadTests.TranslatesAMidReadAbortIntoFsAborted",
    "T480": "LocalFsReadTests.StreamsTheWholeFileAsDecodedText",
    "T481": "LocalFsReadTests.StreamsALargeMultiChunkFileCorrectly",
    "T482": "LocalFsReadTests.RejectsMissingDirectoryBinaryAndInvalidUtf8",
    "T483": "LocalFsReadTests.StreamHonorsAPreAbortedSignal",
    "T484": "LocalFsReadTests.StreamPassesALiveSignalThrough",
    "T485": "LocalFsReadTests.StreamTranslatesAMidStreamAbortIntoFsAborted",
    "T486": "LocalFsReadTests.ReturnsNormalizedTextOnlyWhenStrictlyBelowTheLimit",
    "T487": "LocalFsReadTests.BoundsTheActualOpenedFileRatherThanAnEarlierPathSize",
    "T488": "LocalFsReadTests.ReturnsNullWhenTheFileVanishesBeforeTheBasisOpen",
    "T489": "LocalFsReadTests.ReturnsNullForBinaryAndInvalidUtf8",
    "T490": "LocalFsReadTests.DiffHonorsAPreAbortedSignal",
    "T491": "LocalFsReadTests.DiffTranslatesAMidReadAbortIntoFsAborted",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
# ⚠️ 必须锚定 [FAIL]：同一份输出里还有 [SKIP]（§471 的教训）。
FAIL_RE = re.compile(r"^\s+(Dsh\.Tools\.Tests\.LocalFsReadTests\.[A-Za-z0-9_]+) \[FAIL\]", re.M)

# ── M1 目录不单独判 ───────────────────────────────────────────────────────
DIR_GUARD = '''        if (Directory.Exists(target.TargetKey.Value))
        {
            throw new FsError(
                $"cannot read \\"{target.DisplayPath}\\": not a regular file",
                "FS_NOT_REGULAR_FILE");
        }
'''
DIR_GUARD_OFF = '''        if (Directory.Exists(target.TargetKey.Value) && false)
        {
            throw new FsError(
                $"cannot read \\"{target.DisplayPath}\\": not a regular file",
                "FS_NOT_REGULAR_FILE");
        }
'''

# ── M2 二进制采样不限 8192（全文件扫）────────────────────────────────────
NUL_SAMPLE = "        raw.AsSpan(0, Math.Min(raw.Length, limit)).IndexOf((byte)0) >= 0;\n"
NUL_SAMPLE_OFF = "        raw.AsSpan(0, raw.Length).IndexOf((byte)0) >= 0;\n"

# ── M3 非法 UTF-8 静默替换 ───────────────────────────────────────────────
STRICT_DECODE = "            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(raw);\n"
STRICT_DECODE_OFF = "            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false).GetString(raw);\n"

# ── M4 流不做跨块拼接 ─────────────────────────────────────────────────────
CARRY_JOIN = "            var combined = carry.Length == 0 ? chunk : [.. carry, .. chunk];\n"
CARRY_JOIN_OFF = "            var combined = chunk;\n"

# ── M5 diff 的「严格低于」写成 <= ─────────────────────────────────────────
STRICT_LIMIT = "            if (info.Length >= maxBytes)\n"
STRICT_LIMIT_OFF = "            if (info.Length > maxBytes)\n"

# ── M6 按 §198 删条（错位变异，不是不可观测）──────────────────────────────
# 取消在本仓抛的是 `OperationCanceledException`（`ThrowIfCancellationRequested`），
# **不是** `FsError` ⇒ `catch (FsError)` 那个分支永远不会捕获取消，
# 改它（throw → return null）对取消行为毫无影响。
# 上游之所以在那里拦 `FsError`，是因为它的取消被包成 `FsError('FS_ABORTED')`；
# 本仓用 .NET 的原生取消异常，这层转换不存在（形状差，已记在 §472/§473 的账里）。
# ⚠️ 所以这是**变异选错了落点**，不是判据漏了什么。

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "lr", DIR_GUARD, DIR_GUARD_OFF, {"T475", "T482"}),
    # M2 按 §198 删条：上游判据里没有「NUL 在第 8192 字节之后」的用例，
    # 而全文件扫与采样扫在已有用例上结果相同 ⇒ 本机不可观测。
    ("M3", "lr", STRICT_DECODE, STRICT_DECODE_OFF, {"T476"}),
    ("M4", "lr", CARRY_JOIN, CARRY_JOIN_OFF, {"T481"}),
    ("M5", "lr", STRICT_LIMIT, STRICT_LIMIT_OFF, {"T486"}),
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
                (RAWS / f"mut473_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 433" in out for _, out in restore_outs)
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
