r"""§469 定向变异：fs 服务定义（FileSystem 抽象基类的默认实现与挂载）。

只改 src/Dsh.Tools/FileSystem.cs，只跑 Dsh.Tools.Tests.exe。

⚠️ 判据里 `Contains`／`readBytes`／`readByteRange`／`listDir` 的实现都在测试内的
FakeFileSystem（那是「后端必须遵守什么」的示范），**不在生产代码里** ⇒ 不进变异表。
本片可变异的是基类的三个默认实现与 `Mount`。

M1 watch 不拒绝（静默成功）、M2 watch 不先检查取消、M3 sandboxMode 假报一个模式、
M4 ProcessPathFromHostPath 假映射、M5 Mount 用错服务名、M6 Mount 不传实例。

用法：python porting/scripts/mut_filesystem_service.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "fsvc": REPO / "src/Dsh.Tools/FileSystem.cs",
}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T428": "FileSystemServiceTests.RegistersAsTheFsServiceAndServesThePrimitives",
    "T429": "FileSystemServiceTests.RejectsASecondImplementation",
    "T430": "FileSystemServiceTests.RemovesTheServiceWhenTheProvidingFiberIsDisposed",
    "T431": "FileSystemServiceTests.StreamTextYieldsTheSameTextReadTextReturns",
    "T432": "FileSystemServiceTests.ReadByteRangeReturnsTheWindowShorterAtTheEndAndEmptyPastIt",
    "T433": "FileSystemServiceTests.ReadBytesReturnsRawContentAndEnforcesTheByteCap",
    "T434": "FileSystemServiceTests.RejectsWatchingWhenAProviderDoesNotImplementObservation",
    "T435": "FileSystemServiceTests.ListDirReturnsChildEntryTargetsWithoutReadingFileContent",
    "T436": "FileSystemServiceTests.StatReturnsNullForAnAbsentTarget",
    "T437": "FileSystemServiceTests.LStatReturnsPathMetadataBeforeResolvingATarget",
    "T438": "FileSystemServiceTests.TheBaseClassDefaultsAreHonestlyEmpty",
    "T439": "FileSystemServiceTests.ContainsTreatsPathSegmentsNotRawPrefixes",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Tools\.Tests\.FileSystemServiceTests\.[A-Za-z0-9_]+) \[FAIL\]", re.M)

# ── M1 watch 不拒绝（静默成功）────────────────────────────────────────────
WATCH_REJECT = '''        return Task.FromException<Func<Task>>(
            new FsError("Filesystem watching is not supported by this provider.", "FS_IO_ERROR"));'''
WATCH_REJECT_OFF = '''        return Task.FromResult<Func<Task>>(() => Task.CompletedTask);'''

# ── M2 watch 不先检查取消 ─────────────────────────────────────────────────
WATCH_CANCEL = "        signal.ThrowIfCancellationRequested();\n"
WATCH_CANCEL_OFF = "        _ = signal;\n"

# ── M3 sandboxMode 假报一个模式 ───────────────────────────────────────────
SANDBOX_NULL = "    public virtual string? SandboxMode => null;\n"
SANDBOX_NULL_OFF = '    public virtual string? SandboxMode => "workspace-write";\n'

# ── M4 ProcessPathFromHostPath 假映射 ─────────────────────────────────────
HOSTPATH_NULL = "        ArgumentNullException.ThrowIfNull(hostPath);\n        return null;\n"
HOSTPATH_NULL_OFF = "        ArgumentNullException.ThrowIfNull(hostPath);\n        return hostPath;\n"

# ── M5 Mount 用错服务名 ───────────────────────────────────────────────────
MOUNT_NAME = "        return ctx.Provide(ServiceName, fileSystem);\n"
MOUNT_NAME_OFF = '        return ctx.Provide("filesystem", fileSystem);\n'

# ── M6 Mount 不传实例 ─────────────────────────────────────────────────────
MOUNT_VALUE = "        return ctx.Provide(ServiceName, fileSystem);\n"
MOUNT_VALUE_OFF = "        return ctx.Provide(ServiceName, null);\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "fsvc", WATCH_REJECT, WATCH_REJECT_OFF, {"T434"}),
    ("M2", "fsvc", WATCH_CANCEL, WATCH_CANCEL_OFF, {"T438"}),
    ("M3", "fsvc", SANDBOX_NULL, SANDBOX_NULL_OFF, {"T438"}),
    ("M4", "fsvc", HOSTPATH_NULL, HOSTPATH_NULL_OFF, {"T438"}),
    ("M5", "fsvc", MOUNT_NAME, MOUNT_NAME_OFF, {"T428", "T430"}),
    ("M6", "fsvc", MOUNT_VALUE, MOUNT_VALUE_OFF, {"T428", "T430"}),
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
                (RAWS / f"mut469_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 399" in out for _, out in restore_outs)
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
