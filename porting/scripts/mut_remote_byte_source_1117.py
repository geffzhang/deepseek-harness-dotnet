r"""§1117 变异：N029 真 Fs 字节源接入远端调用面。

判据：Dsh.Rpc.Host.Tests 本刀新增的 4 条（RemoteByteSourceTests）。
按用户口径只实跑本脚本必要子集，其余既有 RPC/Fs 脚本未跑单列。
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
    "rpc": (
        REPO / "test/Dsh.Rpc.Host.Tests/Dsh.Rpc.Host.Tests.csproj",
        "Dsh.Rpc.Host.Tests",
        None,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


SUITE = "RemoteByteSourceTests"
WHOLE = f"{SUITE}.T2528RealFileBytesTravelThroughTheRemoteAttachmentChannel"
RANGE = f"{SUITE}.T2529AByteRangeReadsOnlyTheWindowWithoutReadingTheWholeOversizedFile"
LIMIT = f"{SUITE}.T2530FullFileSizeFailureSurfacesTheWorkspaceTooLargeCodeAndDetails"
CANCEL = f"{SUITE}.T2531CancellationReachesTheByteSourceWhileAReadIsInFlight"

SCOPE_SUITE = "RemoteByteScopeLookupTests"
SCOPE_A = f"{SCOPE_SUITE}.T2532AScopeLookupSuppliesTheWorkspaceRootAndItsBytesTravelThroughTheAttachmentChannel"
SCOPE_B = f"{SCOPE_SUITE}.T2533DifferentScopeLookupsReadDifferentFilesAtTheSameRelativePath"

ADAPTER = REPO / "src/Dsh.Rpc.Host/RemoteByteSourceAdapter.cs"
SOURCE = REPO / "src/Dsh.Fs.Local/LocalFsByteSource.cs"

# A：把 byte[] 退化成 base64 文本（§738 明确禁止的静默错误）。
DATA_CALL = """                    ["data"] = window.Data,
"""
DATA_BASE64 = """                    ["data"] = Convert.ToBase64String(window.Data),
"""

# B：忽略字节窗口，总是读整文件。
RANGE_BRANCH = """        if (options.Range is { } range)
        {
            var offset = Math.Max(0, range.Offset);
            var length = Math.Min(Math.Max(0, range.Length), _maxBytes);
            var data = await _fs.ReadByteRangeAsync(
                target, new FsByteRange(offset, length), fsSignal).ConfigureAwait(false);
            return new RemoteByteWindow(offset, size, offset + data.LongLength >= size, data);
        }
"""
RANGE_IGNORED = """        if (options.Range is not null)
        {
            // MUTATION: ignore the byte window and read the whole file
            var whole = await _fs.ReadBytesAsync(target, fsSignal, _maxFileBytes).ConfigureAwait(false);
            return new RemoteByteWindow(0, whole.LongLength, true, whole);
        }
"""

# C：整文件超帽不映射成稳定的 workspace-file/too-large 码。
LIMIT_CATCH = """        catch (FsError error) when (error.Code == FsErrorCodes.TooLarge)
        {
            throw new RemoteByteSourceException(TooLargeCode, error.Message, path, _maxFileBytes);
        }
"""
LIMIT_UNMAPPED = """        catch (FsError error) when (error.Code == FsErrorCodes.TooLarge)
        {
            // MUTATION: do not map the business error code
            throw;
        }
"""

# D：调用字节源时不传取消令牌。
SIGNAL_CALL = """            var window = await _source.ReadBytesAsync(path, options, signal).ConfigureAwait(false);
"""
SIGNAL_DROPPED = """            var window = await _source.ReadBytesAsync(path, options, default).ConfigureAwait(false);
"""

MUTATIONS = [
    ("M1117-A", ADAPTER, DATA_CALL, DATA_BASE64, {WHOLE, RANGE, SCOPE_A, SCOPE_B}),
    ("M1117-B", SOURCE, RANGE_BRANCH, RANGE_IGNORED, {RANGE}),
    ("M1117-C", SOURCE, LIMIT_CATCH, LIMIT_UNMAPPED, {LIMIT}),
    ("M1117-D", ADAPTER, SIGNAL_CALL, SIGNAL_DROPPED, {CANCEL}),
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
            encoding="utf-8", errors="replace", timeout=180,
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
                code, out = build("rpc")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("rpc")
                (LOGDIR / f"mut1117_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("rpc", output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build("rpc")
    run_code, output = run("rpc") if restore_code == 0 else (1, "")
    baseline_total = total_of(output)
    baseline_ok = restore_code == 0 and run_code == 0 and not reds("rpc", output)
    print(f"RESTORE rpc build={restore_code} run={run_code} baseline_ok={baseline_ok} total={baseline_total}")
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
