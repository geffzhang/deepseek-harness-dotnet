r"""§538 定向变异：安装说明读取与失败归类（InstallSpec）。

只改 src/Dsh.Tools/InstallSpec.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 空串不拒、M2 相对路径不拒、M3 非绝对 file: 放过、M4 URL 非 tarball 放过、
M5 包名不校验、M6 空 range 不拒、M7 git shorthand host 错、M8 401/403/404 归 network、
M9 超时判定去掉、M10 日志顺序颠倒（network 提前）。

用法：python porting/scripts/mut_install_spec.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"is": REPO / "src/Dsh.Tools/InstallSpec.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T1095": "InstallSpecTests.ReadsRegistryNamesWithAnOptionalRangeScopedOrNot",
    "T1096": "InstallSpecTests.ReadsAbsolutePathsWithOrWithoutPrefixAndTarballsOnDisk",
    "T1097": "InstallSpecTests.ReadsGitHostsNamingTheHostTheSpecIsFetchedFrom",
    "T1098": "InstallSpecTests.ReadsATarballUrlNamingItsHost",
    "T1099": "InstallSpecTests.RefusesWhatNeitherTheRegistryNorPnpmWouldTakeNamingWhy",
    "T1100": "InstallSpecTests.RefusesAPackageNameLongerThan214Characters",
    "T1101": "InstallSpecTests.LeavesGitHttpErrorResponsesOutOfConnectionRecovery",
    "T1102": "InstallSpecTests.NamesTheRunsEndBeforeReadingItsOutputThenTheMostSpecificCode",
    "T1103": "InstallSpecTests.DependencySpecResolvesLocalPathsAndKeepsRegistryRanges",
    "T1104": "InstallSpecTests.PrefersTheSpecificBuildBlockedCodeOverBothItsOwnAndGenericFamilies",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.InstallSpecTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

EMPTY = '        if (spec.Length == 0) throw new InvalidInstallSpecException(spec, "the package spec must not be empty");'
EMPTY_OFF = "        _ = spec;"
RELATIVE = "        if (RelativePathStart().IsMatch(spec))"
RELATIVE_OFF = "        if (RelativePathStart().IsMatch(spec) && spec.Length < 0)"
NOTABS = '''            if (!WorkspacePath.IsAbsoluteWorkspacePath(path))
            {
                throw new InvalidInstallSpecException(spec, "a local path must be absolute");
            }'''
NOTABS_OFF = "            _ = path;"
URLNOTTAR = '            throw new InvalidInstallSpecException(spec, "a URL must point at a git repository or a tarball");'
URLNOTTAR_OFF = "            return new ParsedInstallSpec(InstallSpecKind.Registry, spec, Name: spec);"
PKGNAME = "        if (name.Length > PackageNameMaxLength || !PackageName().IsMatch(name))"
PKGNAME_OFF = "        if (name.Length > PackageNameMaxLength && name.Length < 0)"
EMPTYRANGE = '        if (range is "")'
EMPTYRANGE_OFF = '        if (range is "" && range.Length < 0)'
GISTHOST = '        ["gist"] = "gist.github.com",'
GISTHOST_OFF = '        ["gist"] = "github.com",'
STATUSNEG = '        ("unknown", new Regex(@"The requested URL returned error: 40[134]\\b", RegexOptions.CultureInvariant)),'
STATUSNEG_OFF = '        ("unreachable-never", new Regex(@"The requested URL returned error: 40[134]\\b", RegexOptions.CultureInvariant)),'
TIMEOUT = "        if (facts.TimedOut) return \"timeout\";"
TIMEOUT_OFF = "        if (facts.TimedOut && facts.Log.Length < 0) return \"timeout\";"
ORDER = """        ("build-blocked", new Regex(@"ERR_PNPM_IGNORED_BUILDS|Ignored build scripts", RegexOptions.CultureInvariant)),
        ("not-found", new Regex(@"ERR_PNPM_FETCH_404|\\bE404\\b|404 Not Found|Not Found - GET", RegexOptions.CultureInvariant)),"""
ORDER_OFF = """        ("not-found", new Regex(@"ERR_PNPM_FETCH_404|\\bE404\\b|404 Not Found|Not Found - GET", RegexOptions.CultureInvariant)),
        ("build-blocked", new Regex(@"ERR_PNPM_IGNORED_BUILDS|Ignored build scripts", RegexOptions.CultureInvariant)),"""

MUTATIONS = [
    ("M1", "is", EMPTY, EMPTY_OFF, {"T1099"}),
    ("M2", "is", RELATIVE, RELATIVE_OFF, {"T1099"}),
    ("M3", "is", NOTABS, NOTABS_OFF, {"T1099"}),
    ("M4", "is", URLNOTTAR, URLNOTTAR_OFF, {"T1099"}),
    ("M5", "is", PKGNAME, PKGNAME_OFF, {"T1099", "T1100"}),
    ("M6", "is", EMPTYRANGE, EMPTYRANGE_OFF, {"T1099"}),
    ("M7", "is", GISTHOST, GISTHOST_OFF, {"T1097"}),
    ("M8", "is", STATUSNEG, STATUSNEG_OFF, {"T1101"}),
    ("M9", "is", TIMEOUT, TIMEOUT_OFF, {"T1102"}),
    ("M10", "is", ORDER, ORDER_OFF, {"T1104"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--no-restore"], cwd=str(REPO), capture_output=True,
        text=True, encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def wait_writable(path: Path, attempts: int = 40) -> None:
    for _ in range(attempts):
        try:
            with path.open("ab"):
                pass
            return
        except PermissionError:
            time.sleep(0.25)
    raise TimeoutError(f"{path} stayed locked")


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE), "-class", "Dsh.Tools.Tests.InstallSpecTests"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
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
    payload = raw.encode("utf-8")
    last: Exception | None = None
    for attempt in range(12):
        try:
            path.write_bytes(payload)
            return
        except PermissionError as error:
            last = error
            time.sleep(0.25 * (attempt + 1))
    raise last if last is not None else RuntimeError("write failed")


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for row in MUTATIONS:
        label, key, anchor, replacement = row[0], row[1], row[2], row[3]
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
        for row in mutations:
            label, key, anchor, replacement, expected = row[0], row[1], row[2], row[3], row[4]
            wait_writable(SOURCES[key])
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut538_{label}.log").write_text(outs[0][1], encoding="utf-8")
                actual = reds(outs[0][1]) & reds(outs[1][1])
                verdict = (
                    "TIMEOUT" if any(c == -1 for c, _ in outs)
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    wait_writable(path)
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            wait_writable(path)
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(2)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 45" in out for _, out in restore_outs)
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
