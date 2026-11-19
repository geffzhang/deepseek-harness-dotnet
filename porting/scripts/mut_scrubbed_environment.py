r"""§490 定向变异：子进程环境的脱敏起点。

只改 src/Dsh.Tools/ScrubbedEnvironment.cs，只跑 Dsh.Tools.Tests.exe。

M1 凭据匹配改成大小写敏感、M2 只认 KEY 一个片段、
M3 DSH_ 前缀匹配改成大小写敏感、M4 DSH_ 前缀只判 DSH（不要求下划线）、
M5 null 值保留成空串、M6 保留凭据形状的名字（判断取反）、
M7 保留 DSH_ 名字（判断取反）、M8 改入参而不是造新字典、
M9 IsSensitiveName 恒 false、M10 IsHarnessName 恒 false。

用法：python porting/scripts/mut_scrubbed_environment.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"se": REPO / "src/Dsh.Tools/ScrubbedEnvironment.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T652": "ScrubbedEnvironmentTests.DropsCredentialShapedAndHarnessNamesCaseInsensitively",
    "T653": "ScrubbedEnvironmentTests.RecognizesEachSensitiveFragmentInAnyCasing",
    "T654": "ScrubbedEnvironmentTests.TheHarnessPrefixIsCaseInsensitiveAndRequiresTheUnderscore",
    "T655": "ScrubbedEnvironmentTests.DropsNullValuesButKeepsEmptyStringsAndLeavesTheParentAlone",
    "T656": "ScrubbedEnvironmentTests.ScrubbingIsIdempotent",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.ScrubbedEnvironmentTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 凭据匹配大小写敏感 ─────────────────────────────────────────────────
SENSITIVE_CASING = '''            if (name.Contains(fragment, StringComparison.OrdinalIgnoreCase))'''
SENSITIVE_CASING_OFF = '''            if (name.Contains(fragment, StringComparison.Ordinal))'''

# ── M2 只认 KEY ──────────────────────────────────────────────────────────
FRAGMENTS = '''    public static readonly string[] SensitiveNameFragments = ["KEY", "PASSWORD", "SECRET", "TOKEN"];'''
FRAGMENTS_OFF = '''    public static readonly string[] SensitiveNameFragments = ["KEY"];'''

# ── M3 DSH_ 匹配大小写敏感 ───────────────────────────────────────────────
HARNESS_CASING = '''        return name.StartsWith(EnvironmentPrefix, StringComparison.OrdinalIgnoreCase);'''
HARNESS_CASING_OFF = '''        return name.StartsWith(EnvironmentPrefix, StringComparison.Ordinal);'''

# ── M4 前缀只判 DSH ──────────────────────────────────────────────────────
PREFIX = '''    public const string EnvironmentPrefix = "DSH_";'''
PREFIX_OFF = '''    public const string EnvironmentPrefix = "DSH";'''

# ── M5 null 保留成空串 ───────────────────────────────────────────────────
NULL_DROP = '''            if (value is null || IsSensitiveName(name) || IsHarnessName(name))
            {
                continue;
            }

            scrubbed[name] = value;'''
NULL_DROP_OFF = '''            if (IsSensitiveName(name) || IsHarnessName(name))
            {
                continue;
            }

            scrubbed[name] = value ?? string.Empty;'''

# ── M6 保留凭据名字（取反）────────────────────────────────────────────────
SENSITIVE_INVERT = '''            if (value is null || IsSensitiveName(name) || IsHarnessName(name))'''
SENSITIVE_INVERT_OFF = '''            if (value is null || !IsSensitiveName(name) || IsHarnessName(name))'''

# ── M7 保留 DSH_ 名字（取反）─────────────────────────────────────────────
HARNESS_INVERT = '''            if (value is null || IsSensitiveName(name) || IsHarnessName(name))'''
HARNESS_INVERT_OFF = '''            if (value is null || IsSensitiveName(name) || !IsHarnessName(name))'''

# ── M8 改入参 ────────────────────────────────────────────────────────────
NEW_DICT = '''        var scrubbed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in parent)'''
# M8 改入参：先在入参上删键、再把同一份（已脱敏的）内容当新字典返回。
#    ⚠️ 不能写成强转 `(Dictionary<string,string>)parent`——`IReadOnlyDictionary` 转不过去，
#    那是 BUILD-FAIL 不是判别性证据。
NEW_DICT_OFF = '''        if (parent is not Dictionary<string, string?> removable)
        {
            throw new InvalidOperationException("mutation requires a mutable parent");
        }

        foreach (var name in removable.Keys.ToList())
        {
            var value = removable[name];
            if (value is null || IsSensitiveName(name) || IsHarnessName(name))
            {
                removable.Remove(name);
            }
        }

        var scrubbed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in removable)'''

# ── M9 IsSensitiveName 恒 false ──────────────────────────────────────────
SENSITIVE_ALWAYS = '''        foreach (var fragment in SensitiveNameFragments)
        {
            if (name.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;'''
SENSITIVE_ALWAYS_OFF = '''        _ = SensitiveNameFragments;
        return false;'''

# ── M10 IsHarnessName 恒 false ───────────────────────────────────────────
HARNESS_ALWAYS = '''        return name.StartsWith(EnvironmentPrefix, StringComparison.OrdinalIgnoreCase);'''
HARNESS_ALWAYS_OFF = '''        _ = EnvironmentPrefix;
        return false;'''

MUTATIONS = [
    # M1 大小写敏感 ⇒ 小写 key/token/secret/password 漏网。
    ("M1", "se", SENSITIVE_CASING, SENSITIVE_CASING_OFF, {"T653"}),
    # M2 只认 KEY ⇒ TOKEN/PASSWORD/SECRET 家族全漏。
    ("M2", "se", FRAGMENTS, FRAGMENTS_OFF, {"T652", "T653"}),
    # M3 DSH_ 大小写敏感 ⇒ `dsh_scrub_probe_lower` 活下来。
    ("M3", "se", HARNESS_CASING, HARNESS_CASING_OFF, {"T652", "T654"}),
    # M4 前缀只要 DSH ⇒ DSHARP_HOME 被误杀。
    ("M4", "se", PREFIX, PREFIX_OFF, {"T654"}),
    # M5 null 保留成空串 ⇒ NULLED 变成 ""。
    ("M5", "se", NULL_DROP, NULL_DROP_OFF, {"T655"}),
    # M6 凭据名字取反 ⇒ 只有凭据留下、正常名字被删。
    # 连带 T656：幂等那条里也有 `API_KEY`，判断取反会让"脱敏两遍"与"一遍"不同。
    ("M6", "se", SENSITIVE_INVERT, SENSITIVE_INVERT_OFF, {"T652", "T655", "T656"}),
    # M7 DSH_ 名字取反 ⇒ 同理。
    # 连带 T656：幂等那条里也有 `DSH_X`。
    ("M7", "se", HARNESS_INVERT, HARNESS_INVERT_OFF, {"T652", "T655", "T656"}),
    # M8 改入参 ⇒ T655 断言 `parent.Count == 3`（入参没被改）会红。
    ("M8", "se", NEW_DICT, NEW_DICT_OFF, {"T655"}),
    # M9 IsSensitiveName 恒 false ⇒ 凭据全漏。
    ("M9", "se", SENSITIVE_ALWAYS, SENSITIVE_ALWAYS_OFF, {"T652", "T653"}),
    # M10 IsHarnessName 恒 false ⇒ DSH_ 全漏。
    ("M10", "se", HARNESS_ALWAYS, HARNESS_ALWAYS_OFF, {"T652", "T654"}),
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
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut490_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 610" in out for _, out in restore_outs)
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
