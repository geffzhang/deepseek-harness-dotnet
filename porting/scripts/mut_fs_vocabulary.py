r"""§466 定向变异：fs 词汇层（fs/fs 的品牌与错误）。

只改 src/Dsh.Tools/FsVocabulary.cs，只跑 Dsh.Tools.Tests.exe。

M1 TargetKey 非恒等（加前缀）、M2 Version 非恒等、M3 FsError 的 code 被覆盖、
M4 Name 退化成父类、M5 cause 不链、M6 品牌加校验（Trim）。

⚠️ 本工程当前未见偶发（§466 实测 5 次全绿），脚本仍连跑两次取交集以防万一。

用法：python porting/scripts/mut_fs_vocabulary.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "fv": REPO / "src/Dsh.Tools/FsVocabulary.cs",
}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T416": "FsVocabularyTests.BrandsAStringAtCompileTimeOnly",
    "T417": "FsVocabularyTests.CarriesAStableCodeAndFsErrorName",
    "T418": "FsVocabularyTests.ChainsAnUnderlyingCause",
    "T419": "FsVocabularyTests.BrandsPerformNoValidation",
    "T420": "FsVocabularyTests.TheTwoBrandsAreDistinctTypesThatStillCompareByValue",
    "T421": "FsVocabularyTests.TheErrorReportsItsOwnNameNotTheParentName",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Tools\.Tests\.FsVocabularyTests\.[A-Za-z0-9_]+) \[FAIL\]", re.M)

# ── M1 TargetKey 非恒等 ───────────────────────────────────────────────────
TARGET_IDENT = "        return new FsTargetKey(key);\n"
TARGET_IDENT_OFF = '        return new FsTargetKey("x" + key);\n'

# ── M2 Version 非恒等 ─────────────────────────────────────────────────────
VERSION_IDENT = "        return new FsVersion(version);\n"
VERSION_IDENT_OFF = '        return new FsVersion("x" + version);\n'

# ── M3 FsError 的 code 被覆盖 ─────────────────────────────────────────────
ERROR_CODE = "        : base(message, code, innerException)\n"
ERROR_CODE_OFF = '        : base(message, "FS_UNKNOWN", innerException)\n'

# ── M4 Name 退化成父类 ────────────────────────────────────────────────────
ERROR_NAME = '    public new string Name => "FsError";\n'
ERROR_NAME_OFF = '    public new string Name => "HarnessError";\n'

# ── M5 cause 不链 ─────────────────────────────────────────────────────────
ERROR_CAUSE = "        : base(message, code, innerException)\n"
ERROR_CAUSE_OFF = "        : base(message, code, null)\n"

# ── M6 品牌加校验（Trim）──────────────────────────────────────────────────
TARGET_VALIDATE = "        return new FsTargetKey(key);\n"
TARGET_VALIDATE_OFF = "        return new FsTargetKey(key.Trim());\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "fv", TARGET_IDENT, TARGET_IDENT_OFF, {"T416", "T419", "T420"}),
    ("M2", "fv", VERSION_IDENT, VERSION_IDENT_OFF, {"T416", "T419", "T420"}),
    ("M3", "fv", ERROR_CODE, ERROR_CODE_OFF, {"T417", "T418"}),
    ("M4", "fv", ERROR_NAME, ERROR_NAME_OFF, {"T417", "T421"}),
    ("M5", "fv", ERROR_CAUSE, ERROR_CAUSE_OFF, {"T418"}),
    ("M6", "fv", TARGET_VALIDATE, TARGET_VALIDATE_OFF, {"T419"}),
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
                (RAWS / f"mut466_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
