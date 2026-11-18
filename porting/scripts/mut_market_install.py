r"""§467 定向变异：市场安装目标派生（plugin-market-index 的 marketInstallTarget）。

只改 src/Dsh.Infra/MarketInstallTarget.cs，只跑 Dsh.Infra.Tests.exe。

M1 npm 规格漏版本、M2 registry 恒出现、M3 git 无条件追加 .git、
M4 path 用错分隔符、M5 git 规格里混进版本号、M6 path 缺席也拼片段。

用法：python porting/scripts/mut_market_install.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "mi": REPO / "src/Dsh.Infra/MarketInstallTarget.cs",
}
PROJECT = REPO / "test/Dsh.Infra.Tests/Dsh.Infra.Tests.csproj"
EXE = REPO / "test/Dsh.Infra.Tests/bin/Debug/net11.0/Dsh.Infra.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T422": "MarketInstallTargetTests.PinsNpmVersionsToTheirExactVersionAndRegistry",
    "T423": "MarketInstallTargetTests.PinsGitVersionsToTheirCommitAndPackageDirectory",
    "T424": "MarketInstallTargetTests.DoesNotDoubleTheGitSuffixWhenTheUrlAlreadyEndsWithIt",
    "T425": "MarketInstallTargetTests.GitSpecsIgnoreTheVersionNumber",
    "T426": "MarketInstallTargetTests.NpmSpecsOmitTheRegistryFieldWhenItIsAbsent",
    "T427": "MarketInstallTargetTests.OmitsThePathSegmentEntirelyWhenTheDirectoryIsAbsent",
}
BY_FULL = {"Dsh.Infra.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Infra\.Tests\.MarketInstallTargetTests\.[A-Za-z0-9_]+) \[FAIL\]", re.M)

# ── M1 npm 规格漏版本 ─────────────────────────────────────────────────────
NPM_SPEC = '                $"{name}@{version.Version}",\n'
NPM_SPEC_OFF = '                $"{name}",\n'

# ── M2 registry 恒出现 ────────────────────────────────────────────────────
NPM_REGISTRY = "                npm.Registry),\n"
NPM_REGISTRY_OFF = '                npm.Registry ?? string.Empty),\n'

# ── M3 git 无条件追加 .git ────────────────────────────────────────────────
GIT_SUFFIX = '        var repository = git.Url.EndsWith(".git", StringComparison.Ordinal) ? git.Url : $"{git.Url}.git";\n'
GIT_SUFFIX_OFF = '        var repository = $"{git.Url}.git";\n'

# ── M4 path 用错分隔符 ────────────────────────────────────────────────────
GIT_PATH = '        var path = git.Path is null ? string.Empty : $"&path:/{git.Path}";\n'
GIT_PATH_OFF = '        var path = git.Path is null ? string.Empty : $"?path:/{git.Path}";\n'

# ── M5 按 §198 删条：想让 git 规格「混进版本号」必须改字符串插值本身，
# 而那条语句与 M4/M6 的锚点重叠、无法窄锚定；`_ = unusedVersion.Length;` 不改行为 ⇒ 不可观测。

# ── M6 path 缺席也拼片段 ──────────────────────────────────────────────────
GIT_PATH_EMPTY = '        var path = git.Path is null ? string.Empty : $"&path:/{git.Path}";\n'
GIT_PATH_EMPTY_OFF = '        var path = git.Path is null ? "&path:/" : $"&path:/{git.Path}";\n'

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "mi", NPM_SPEC, NPM_SPEC_OFF, {"T422", "T426"}),
    ("M2", "mi", NPM_REGISTRY, NPM_REGISTRY_OFF, {"T422", "T426"}),
    ("M3", "mi", GIT_SUFFIX, GIT_SUFFIX_OFF, {"T423", "T424"}),
    ("M4", "mi", GIT_PATH, GIT_PATH_OFF, {"T423"}),
    ("M6", "mi", GIT_PATH_EMPTY, GIT_PATH_EMPTY_OFF, {"T423", "T424", "T427"}),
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
            encoding="utf-8", errors="replace", timeout=180,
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
                (RAWS / f"mut467_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 212" in out for _, out in restore_outs)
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
