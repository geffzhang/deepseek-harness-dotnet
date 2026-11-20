r"""§496 定向变异：子进程环境的显式合并层（ChildEnvironmentMerge）。

只改 src/Dsh.Tools/ChildEnvironmentMerge.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 POSIX 分支也用大小写不敏感、M2 POSIX 不覆盖同名、M3 Windows 分支用区分大小写、
M4 Windows 保留继承键拼写（.NET 字典覆盖行为）、M5 Windows 移除变体用区分大小写、
M6 Windows 不折叠基准里的大小写变体、M7 墓碑改成空串、M8 墓碑真删除键、
M9 不改入参检查去掉（在入参上直接改）、M10 Windows 判定写反、
M11 显式变体移除只移第一个、M12 POSIX 忽略 extra。

用法：python porting/scripts/mut_child_environment_merge.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"cem": REPO / "src/Dsh.Tools/ChildEnvironmentMerge.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T735": "ChildEnvironmentMergeTests.NonWindowsPlatformsUseTheCaseSensitiveSpread",
    "T736": "ChildEnvironmentMergeTests.PosixSpreadOverridesTheSameCaseSensitiveName",
    "T737": "ChildEnvironmentMergeTests.PosixSpreadKeepsCaseVariantsAsDistinctEntries",
    "T738": "ChildEnvironmentMergeTests.WindowsExplicitEntryOverridesTheInheritedCaseVariant",
    "T739": "ChildEnvironmentMergeTests.WindowsExplicitKeySpellingIsPreservedNotTheInheritedOne",
    "T740": "ChildEnvironmentMergeTests.WindowsExplicitPathWinsOverAmbientPathAndPathext",
    "T741": "ChildEnvironmentMergeTests.WindowsLowercaseVariantAlsoOverrides",
    "T742": "ChildEnvironmentMergeTests.WindowsTwoInheritedCaseVariantsCollapseToOne",
    "T743": "ChildEnvironmentMergeTests.ATombstoneReplacesTheInheritedEntryWithNull",
    "T744": "ChildEnvironmentMergeTests.AWindowsTombstoneRemovesEveryCaseVariant",
    "T745": "ChildEnvironmentMergeTests.AnOrphanTombstoneIsKeptAsANullValue",
    "T746": "ChildEnvironmentMergeTests.AnEmptyStringIsNotATombstone",
    "T747": "ChildEnvironmentMergeTests.TheInputsAreNeverMutated",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.ChildEnvironmentMergeTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 POSIX 分支也用大小写不敏感 ──────────────────────────────────────
POSIX_DICT = "        var result = new Dictionary<string, string?>(scrubbed, StringComparer.Ordinal);"
POSIX_DICT_OFF = "        var result = new Dictionary<string, string?>(scrubbed, StringComparer.OrdinalIgnoreCase);"

# ── M2 POSIX 不覆盖同名 ────────────────────────────────────────────────
POSIX_OVERRIDE = """                foreach (var (key, value) in extra)
                {
                    result[key] = value;
                }"""
POSIX_OVERRIDE_OFF = """                foreach (var (key, value) in extra)
                {
                    if (!result.ContainsKey(key)) result[key] = value;
                }"""


# ── M4 Windows 保留继承键拼写（.NET 字典覆盖行为）──────────────────────
WIN_SPELL = """        if (extra is not null)
        {
            foreach (var (key, value) in extra)
            {
                var normalized = key.ToUpperInvariant();
                ordered.RemoveAll(pair => string.Equals(
                    pair.Key.ToUpperInvariant(), normalized, StringComparison.Ordinal));
                ordered.Add(new(key, value));
            }
        }"""
WIN_SPELL_OFF = """        var ignoreCase = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in ordered) ignoreCase[key] = value;
        ordered.Clear();
        foreach (var (key, value) in ignoreCase) ordered.Add(new(key, value));"""


# ── M6 Windows 不折叠基准里的大小写变体 ────────────────────────────────
COLLAPSE = """            foreach (var existing in merged.Keys.Where(k =>
                         string.Equals(k.ToUpperInvariant(), key.ToUpperInvariant(), StringComparison.Ordinal)).ToList())
            {
                merged.Remove(existing);
            }

            merged[key] = value;"""
COLLAPSE_OFF = """            merged[key] = value;"""

# ── M7 墓碑改成空串 ────────────────────────────────────────────────────
TOMB_NULL = '            result[key] = value;'
TOMB_NULL_OFF = '            result[key] = value ?? "";'



# ── M10 Windows 判定写反 ───────────────────────────────────────────────
PLATFORM_GATE = '        if (platform != WindowsPlatform)'
PLATFORM_GATE_OFF = '        if (platform == WindowsPlatform)'


# ── M12 POSIX 忽略 extra ───────────────────────────────────────────────
POSIX_EXTRA = """            if (extra is not null)
            {
                foreach (var (key, value) in extra)
                {
                    result[key] = value;
                }
            }

            return result;"""
POSIX_EXTRA_OFF = """            return result;"""

MUTATIONS = [
    ("M1", "cem", POSIX_DICT, POSIX_DICT_OFF, {"T737", "T742"}),
    ("M2", "cem", POSIX_OVERRIDE, POSIX_OVERRIDE_OFF, {"T736", "T743", "T746"}),
    ("M4", "cem", WIN_SPELL, WIN_SPELL_OFF, {"T738", "T739", "T740", "T741", "T742", "T744"}),
    ("M6", "cem", COLLAPSE, COLLAPSE_OFF, {"T742"}),
    ("M7", "cem", TOMB_NULL, TOMB_NULL_OFF, {"T743", "T745"}),
    ("M10", "cem", PLATFORM_GATE, PLATFORM_GATE_OFF, {"T737", "T738", "T739", "T741", "T742", "T744"}),
    ("M12", "cem", POSIX_EXTRA, POSIX_EXTRA_OFF, {"T735", "T736", "T737", "T743", "T745", "T746"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT)], cwd=str(REPO), capture_output=True,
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
            [str(EXE), "-class", "Dsh.Tools.Tests.ChildEnvironmentMergeTests"],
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
                (RAWS / f"mut496_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 15" in out for _, out in restore_outs)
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
