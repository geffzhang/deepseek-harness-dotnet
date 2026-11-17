r"""§462 定向变异：凭据引用与键的语法（credentials/credentials）。

只改 src/Dsh.Infra/CredentialGrammar.cs，只跑 Dsh.Infra.Tests.exe。
M1 引用首字符类、M2 引用后续字符类、M3 键段首字符类、M4 键段后续字符类、
M5 引用的 \z 锚、M6 键段的 \z 锚、M7 Key 只校验第一段、M8 KeyId 的偏移。

⚠️ 本片脚本与 §450–§461 共用 Dsh.Infra.Tests 工程，必须串行。

用法：python porting/scripts/mut_credential_grammar.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "cg": REPO / "src/Dsh.Infra/CredentialGrammar.cs",
}
PROJECT = REPO / "test/Dsh.Infra.Tests/Dsh.Infra.Tests.csproj"
EXE = REPO / "test/Dsh.Infra.Tests/bin/Debug/net11.0/Dsh.Infra.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T393": "CredentialGrammarTests.BrandsPosixShellIdentifiers",
    "T394": "CredentialGrammarTests.RejectsEveryOtherShape",
    "T395": "CredentialGrammarTests.AnswersWhetherCredentialKeyWouldAcceptTheSegment",
    "T396": "CredentialGrammarTests.TheTwoGrammarsAreDeliberatelyDisjoint",
    "T397": "CredentialGrammarTests.IsReferenceNameAgreesWithRefOnEveryShape",
    "T398": "CredentialGrammarTests.KeyRoundTripsBothSegments",
    "T399": "CredentialGrammarTests.KeyRejectsAnInvalidSegmentOnEitherSide",
    "T400": "CredentialGrammarTests.NeitherGrammarAcceptsATrailingNewline",
}
BY_FULL = {"Dsh.Infra.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Infra\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

# ── M1 引用首字符类（不允许下划线开头）──────────────────────────────────
REF_HEAD = '        new(@"\\A[A-Za-z_][A-Za-z0-9_]*\\z", RegexOptions.CultureInvariant);\n'
REF_HEAD_OFF = '        new(@"\\A[A-Za-z][A-Za-z0-9_]*\\z", RegexOptions.CultureInvariant);\n'

# ── M2 引用后续字符类（去掉下划线）──────────────────────────────────────
REF_TAIL = '        new(@"\\A[A-Za-z_][A-Za-z0-9_]*\\z", RegexOptions.CultureInvariant);\n'
REF_TAIL_OFF = '        new(@"\\A[A-Za-z_][A-Za-z0-9]*\\z", RegexOptions.CultureInvariant);\n'

# ── M3 键段首字符类（允许数字开头）──────────────────────────────────────
SEG_HEAD = '        new(@"\\A[a-z][a-z0-9-]*\\z", RegexOptions.CultureInvariant);\n'
SEG_HEAD_OFF = '        new(@"\\A[a-z0-9][a-z0-9-]*\\z", RegexOptions.CultureInvariant);\n'

# ── M4 键段后续字符类（允许下划线，两个语法就相交了）────────────────────
SEG_TAIL = '        new(@"\\A[a-z][a-z0-9-]*\\z", RegexOptions.CultureInvariant);\n'
SEG_TAIL_OFF = '        new(@"\\A[a-z][a-z0-9_-]*\\z", RegexOptions.CultureInvariant);\n'

# ── M5 引用的 \z 锚改回 $ ────────────────────────────────────────────────
REF_ANCHOR = '        new(@"\\A[A-Za-z_][A-Za-z0-9_]*\\z", RegexOptions.CultureInvariant);\n'
REF_ANCHOR_OFF = '        new(@"\\A[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);\n'

# ── M6 键段的 \z 锚改回 $ ────────────────────────────────────────────────
SEG_ANCHOR = '        new(@"\\A[a-z][a-z0-9-]*\\z", RegexOptions.CultureInvariant);\n'
SEG_ANCHOR_OFF = '        new(@"\\A[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant);\n'

# ── M7 Key 只校验第一段 ──────────────────────────────────────────────────
CHECK_BOTH = "        foreach (var segment in new[] { scope, id })\n"
CHECK_BOTH_OFF = "        foreach (var segment in new[] { scope })\n"

# ── M8 KeyId 的偏移 ──────────────────────────────────────────────────────
KEY_ID = "    public static string KeyId(CredentialKey key) => key.Value[(key.Value.IndexOf('/', StringComparison.Ordinal) + 1)..];\n"
KEY_ID_OFF = "    public static string KeyId(CredentialKey key) => key.Value[key.Value.IndexOf('/', StringComparison.Ordinal)..];\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # M1／M2 与 M5／M6 分别共用同一行，用 --only 逐条跑（同一行两方向的互补改写）。
    ("M1", "cg", REF_HEAD, REF_HEAD_OFF, {"T393"}),
    ("M2", "cg", REF_TAIL, REF_TAIL_OFF, {"T393", "T396"}),
    ("M3", "cg", SEG_HEAD, SEG_HEAD_OFF, {"T395"}),
    ("M4", "cg", SEG_TAIL, SEG_TAIL_OFF, {"T395"}),
    ("M5", "cg", REF_ANCHOR, REF_ANCHOR_OFF, {"T400"}),
    ("M6", "cg", SEG_ANCHOR, SEG_ANCHOR_OFF, {"T400"}),
    ("M7", "cg", CHECK_BOTH, CHECK_BOTH_OFF, {"T399"}),
    ("M8", "cg", KEY_ID, KEY_ID_OFF, {"T398"}),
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
    return {
        BY_FULL.get(full, full)
        for full in FAIL_RE.findall(output)
        if full not in UNSTABLE
    }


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
                run_code, output = run_all()
                (RAWS / f"mut462_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                actual = reds(output) & reds(output_2)
                verdict = (
                    "TIMEOUT" if run_code == -1 or run_code_2 == -1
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
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    _, restore_output_2 = run_all() if restore_code == 0 else (1, "")
    restore_reds = reds(restore_output) & reds(restore_output_2)
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not restore_reds
        and "Total: 206" in restore_output
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")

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
