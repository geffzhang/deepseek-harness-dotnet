r"""§475 定向变异：本地原子写（writeFileAtomic）。

只改 src/Dsh.Tools/LocalFsWrite.cs，只跑 Dsh.Tools.Tests.exe。

M1 暂存目录不独占、M2 DACL 复制到写内容之后、M3 EEXIST 不归 FS_NOT_OBSERVED、
M4 提交后清理失败照抛、M5 目标检查的缺失当「非普通文件」、M6 不调 inspectTemp、
M7 发布前不检查取消、M8 重建时不覆盖同名。

用法：python porting/scripts/mut_local_fs_write.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "lw": REPO / "src/Dsh.Tools/LocalFsWrite.cs",
}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T501": "LocalFsWriteTests.WritesThroughAPrivateStagingDirAndOwnerOnlyTempFile",
    "T502": "LocalFsWriteTests.ProtectsStagedContentWithTheTargetDaclAndPreservesIt",
    "T503": "LocalFsWriteTests.CopiesDaclBeforeContentAndPublishesThroughSecureReplacement",
    "T504": "LocalFsWriteTests.CreatesNewWindowsFileWithoutReplacementCalls",
    "T505": "LocalFsWriteTests.RecreatesAVanishedWindowsTargetWithTheProtectedTemp",
    "T506": "LocalFsWriteTests.SurfacesAWindowsReplacementFailureAndCleansStaging",
    "T507": "LocalFsWriteTests.MapsANonCollisionGuardedCreateFailureAndCleansStaging",
    "T508": "LocalFsWriteTests.MapsAGuardedCreateTargetInspectionFailureAndCleansStaging",
    "T509": "LocalFsWriteTests.RejectsAGuardedCreateCollisionThatVanishesBeforeInspection",
    "T510": "LocalFsWriteTests.UsesDisplayPathAndTargetTypeForAGuardedCompetitor",
    "T511": "LocalFsWriteTests.DoesNotTurnPostCommitCleanupFailureIntoAFailedWrite",
    "T512": "LocalFsWriteTests.CreatesNewFilesOwnerOnlyByDefault",
    "T513": "LocalFsWriteTests.OpensStagingPathsExclusively",
    "T514": "LocalFsWriteTests.CreatesParentDirectoriesAsNeeded",
    "T515": "LocalFsWriteTests.PassesALiveSignalThroughTheWrite",
    "T516": "LocalFsWriteTests.AbortsBeforeWritingWhenTheSignalIsAlreadyAborted",
    "T517": "LocalFsWriteTests.CleansUpTheTempFileWhenTheFinalRenameFails",
    "T518": "LocalFsWriteTests.AbortsBetweenStagingAndPublication",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
# ⚠️ 必须锚定 [FAIL]：同一份输出里还有 [SKIP]（§471 的教训）。
FAIL_RE = re.compile(r"^\s+(Dsh\.Tools\.Tests\.LocalFsWriteTests\.[A-Za-z0-9_]+) \[FAIL\]", re.M)

# ── M1 暂存目录不独占 ─────────────────────────────────────────────────────
STAGING_EXCL = '''            if (Directory.Exists(stagingDir))
            {
                throw new FsIoException("EEXIST", $"staging directory already exists: {stagingDir}");
            }
'''
STAGING_EXCL_OFF = '''            if (Directory.Exists(stagingDir) && false)
            {
                throw new FsIoException("EEXIST", $"staging directory already exists: {stagingDir}");
            }
'''

# ── M2 DACL 复制到内容落盘之后（整段搬移，单点替换够不到）─────────────────
DACL_BEFORE = '''            if (string.Equals(platform, Win32Platform, StringComparison.Ordinal) && mode is not null)
            {
                await copyFileDacl(absolutePath, tempPath).ConfigureAwait(false);
            }

            var bytes = System.Text.Encoding.UTF8.GetBytes(content);
            await handle.WriteAsync(bytes, signal).ConfigureAwait(false);
            // 上游 handle.sync()：FlushAsync 没有 flushToDisk 重载 ⇒ 用同步 Flush 落盘。
            handle.Flush(flushToDisk: true);
'''
DACL_AFTER = '''            var bytes = System.Text.Encoding.UTF8.GetBytes(content);
            await handle.WriteAsync(bytes, signal).ConfigureAwait(false);
            // 上游 handle.sync()：FlushAsync 没有 flushToDisk 重载 ⇒ 用同步 Flush 落盘。
            handle.Flush(flushToDisk: true);
            if (string.Equals(platform, Win32Platform, StringComparison.Ordinal) && mode is not null)
            {
                await copyFileDacl(absolutePath, tempPath).ConfigureAwait(false);
            }
'''
# ⚠️ 只移到 WriteAsync 之后不可观测：FileStream 还没 Flush，测试钩子读临时文件仍是空的。
# 移到 Flush 之后才真正颠倒「先保护、后落内容」的顺序。

# ── M3 EEXIST 不归 FS_NOT_OBSERVED ────────────────────────────────────────
EEXIST = '''        if (IsEexist(error))
        {
            throw new FsError(
                $"cannot overwrite existing \\"{displayPath}\\" without reading it first",
                "FS_NOT_OBSERVED",
                error);
        }
'''
EEXIST_OFF = '''        if (IsEexist(error) && false)
        {
            throw new FsError(
                $"cannot overwrite existing \\"{displayPath}\\" without reading it first",
                "FS_NOT_OBSERVED",
                error);
        }
'''

# ── M4 提交后清理失败照抛 ─────────────────────────────────────────────────
SWALLOW = '''            catch (Exception)
            {
            }
        }
        catch (Exception error)
'''
SWALLOW_OFF = '''            catch (Exception)
            {
                throw;
            }
        }
        catch (Exception error)
'''

# ── M5 目标检查的缺失当「非普通文件」──────────────────────────────────────
MISSING = '''        if (!File.Exists(path) && !Directory.Exists(path))
        {
            throw new FsIoException("ENOENT", $"no such file: {path}");
        }
'''
MISSING_OFF = '''        if (false && !File.Exists(path) && !Directory.Exists(path))
        {
            throw new FsIoException("ENOENT", $"no such file: {path}");
        }
'''

# ── M6 不调 inspectTemp ───────────────────────────────────────────────────
INSPECT = '''            if (di.InspectTemp is { } inspect)
            {
                await inspect(new FsWriteTempPaths(stagingDir, tempPath)).ConfigureAwait(false);
            }
'''
INSPECT_OFF = '''            if (di.InspectTemp is { } inspect && false)
            {
                await inspect(new FsWriteTempPaths(stagingDir, tempPath)).ConfigureAwait(false);
            }
'''

# ── M7 发布前不检查取消 ───────────────────────────────────────────────────
PREPUBLISH = '''            signal.ThrowIfCancellationRequested();
            if (createIfAbsent is not null)
'''
PREPUBLISH_OFF = '''            if (createIfAbsent is not null)
'''

# ── M8 重建时不覆盖同名 ───────────────────────────────────────────────────
OVERWRITE = '''                    File.Move(tempPath, absolutePath, overwrite: true);'''
OVERWRITE_OFF = '''                    File.Move(tempPath, absolutePath);'''

MUTATIONS = [
    ("M1", "lw", STAGING_EXCL, STAGING_EXCL_OFF, {"T513"}),
    ("M2", "lw", DACL_BEFORE, DACL_AFTER, {"T503"}),
    ("M3", "lw", EEXIST, EEXIST_OFF, {"T509"}),
    ("M4", "lw", SWALLOW, SWALLOW_OFF, {"T511"}),
    ("M5", "lw", MISSING, MISSING_OFF, {"T507", "T509"}),
    ("M6", "lw", INSPECT, INSPECT_OFF, {"T501", "T502", "T510", "T518"}),
    ("M7", "lw", PREPUBLISH, PREPUBLISH_OFF, {"T518"}),
    ("M8", "lw", OVERWRITE, OVERWRITE_OFF, {"T505"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT)], cwd=str(REPO), capture_output=True,
        text=True, encoding="utf-8", errors="replace",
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
                (RAWS / f"mut475_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 460" in out for _, out in restore_outs)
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
