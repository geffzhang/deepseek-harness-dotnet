r"""§471 定向变异：文件系统夹具（Dsh.TestSupport/Fixtures/FileSystemFixture.cs）。

只改夹具源码，只跑 Dsh.TestSupport.Tests.exe。

M1 PathOf 不换分隔符、M2 WriteText 不建父目录、M3 ListNames 不排序、
M4 LinkExists 恒 false、M5 MakeReadOnly 不设只读位、M6 Dispose 不幂等、
M7 Dispose 不清只读位、M8 探测恒 true。

用法：python porting/scripts/mut_filesystem_fixture.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "fx": REPO / "test/Dsh.TestSupport/Fixtures/FileSystemFixture.cs",
}
PROJECT = REPO / "test/Dsh.TestSupport.Tests/Dsh.TestSupport.Tests.csproj"
EXE = REPO / "test/Dsh.TestSupport.Tests/bin/Debug/net11.0/Dsh.TestSupport.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T450": "FileSystemFixtureTests.CreatesARealAbsoluteRootDirectory",
    "T451": "FileSystemFixtureTests.WritingCreatesMissingParentsAndReadsBackBothWays",
    "T452": "FileSystemFixtureTests.SymbolicLinksAreObservableAsLinks",
    "T454": "FileSystemFixtureTests.MakeReadOnlyIsReversible",
    "T455": "FileSystemFixtureTests.ListNamesIsSortedDirectChildrenOnly",
    "T456": "FileSystemFixtureTests.DisposeRemovesTheTreeAndIsIdempotent",
    "T457": "FileSystemFixtureTests.ReadOnlyFilesDoNotBlockCleanup",
}
BY_FULL = {"Dsh.TestSupport.Tests." + name: tid for tid, name in TESTS.items()}
# ⚠️ 必须显式锚定 [FAIL]：同一份输出里还有 [SKIP]，
# 不锚定会把跳过的判据当成红单，整张表就全错了（本片踩过）。
FAIL_RE = re.compile(r"^\s+(Dsh\.TestSupport\.Tests\.FileSystemFixtureTests\.[A-Za-z0-9_]+) \[FAIL\]", re.M)

# ── M1 PathOf 不换分隔符 ──────────────────────────────────────────────────
PATH_OF = "        return Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));\n"
PATH_OF_OFF = "        return Path.Combine(Root, relative);\n"

# ── M2 WriteText 不建父目录 ───────────────────────────────────────────────
MKDIR_PARENT = "        var parent = Path.GetDirectoryName(full);\n        if (!string.IsNullOrEmpty(parent))\n        {\n            _ = Directory.CreateDirectory(parent);\n        }\n\n        File.WriteAllText(full, content);\n"
MKDIR_PARENT_OFF = "        File.WriteAllText(full, content);\n"

# ── M3 ListNames 不排序 ───────────────────────────────────────────────────
SORTED = "            .OrderBy(name => name, StringComparer.Ordinal)];\n"
SORTED_OFF = "            ];\n"

# ── M4 LinkExists 恒 false ────────────────────────────────────────────────
LINK_EXISTS = "            return new FileInfo(PathOf(relative)).LinkTarget is not null;\n"
LINK_EXISTS_OFF = "            return false;\n"

# ── M5 MakeReadOnly 不设只读位 ────────────────────────────────────────────
READONLY_SET = "        File.SetAttributes(full, attributes | FileAttributes.ReadOnly);\n"
READONLY_SET_OFF = "        _ = attributes;\n"

# ── M6 Dispose 不幂等 ─────────────────────────────────────────────────────
IDEMPOTENT = "        if (_disposed)\n"
IDEMPOTENT_OFF = "        if (_disposed && false)\n"

# ── M7 Dispose 不清只读位 ─────────────────────────────────────────────────
CLEAR_READONLY = "                if ((attributes & FileAttributes.ReadOnly) != 0)\n                {\n                    File.SetAttributes(entry, attributes & ~FileAttributes.ReadOnly);\n                }\n"
CLEAR_READONLY_OFF = "                _ = attributes;\n"

# ── M8 探测恒 true ────────────────────────────────────────────────────────
PROBE_FALSE = "                _symlinkProbe = false;\n            }\n            catch (UnauthorizedAccessException)\n            {\n                _symlinkProbe = false;\n            }\n"
PROBE_FALSE_OFF = "                _symlinkProbe = true;\n            }\n            catch (UnauthorizedAccessException)\n            {\n                _symlinkProbe = true;\n            }\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # M1 按 §198 删条：Windows 上 `Path.Combine` 对 `/` 是容忍的，不换分隔符仍能工作
    # ⇒ 该变异在本机不可观测（换到 POSIX 上也不一定，因为 `Path.Combine` 对 `/` 同样容忍）。
    ("M2", "fx", MKDIR_PARENT, MKDIR_PARENT_OFF, {"T451", "T455", "T456", "T457"}),
    # M3 按 §198 删条：NTFS 的枚举顺序恰好已排序，去掉 `OrderBy` 行为不变 ⇒ 不可观测。
    # M4（LinkExists 恒 false）只影响符号链接那条，而它在 Windows 上跳过 ⇒ 本机不可观测。
    ("M5", "fx", READONLY_SET, READONLY_SET_OFF, {"T454"}),
    # M6 按 §198 删条：第二次 `Dispose` 时目录已不存在，`Directory.Delete` 抛异常被吞掉
    # ⇒ 行为不变（幂等靠的是吞异常，不是 `_disposed` 标志位）。
    ("M7", "fx", CLEAR_READONLY, CLEAR_READONLY_OFF, {"T457"}),
    # M8 原本变异「探测恒 true」；探测已按平台跳过、不再存在 ⇒ 按 §198 删条。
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
                (RAWS / f"mut471_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 156" in out for _, out in restore_outs)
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
