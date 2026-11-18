r"""§479 定向变异：shell 环境变量注册表。

只改 src/Dsh.Tools/ShellEnvRegistry.cs，只跑 Dsh.Tools.Tests.exe。

M1 不校验保留键、M2 不校验键格式、M3 不校验重复键所有权、M4 不校验空名字、
M5 不校验空描述、M6 不校验未声明键、M7 不校验非字符串值、
M8 不按名字排序、M9 不输出 DSH_SHELL、M10 注销时不删 keyOwners（泄漏所有权）。

用法：python porting/scripts/mut_shell_env_registry.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "se": REPO / "src/Dsh.Tools/ShellEnvRegistry.cs",
}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T547": "ShellEnvRegistryTests.CollectsUnconditionalFactsAndTheCurrentSessionId",
    "T548": "ShellEnvRegistryTests.CollectsTheLauncherProfileWhenPresentAndReservesItsKeys",
    "T549": "ShellEnvRegistryTests.UsesExactlyTheResolvedHomeItWasGiven",
    "T550": "ShellEnvRegistryTests.CollectsDeclaredContributorVariablesAndOmitsUnavailableValues",
    "T551": "ShellEnvRegistryTests.RejectsDuplicateVariableOwnershipAtRegistrationTime",
    "T552": "ShellEnvRegistryTests.RejectsDuplicateNamesAndMalformedDeclarations",
    "T553": "ShellEnvRegistryTests.RejectsUndeclaredVariablesReturnedByAContributor",
    "T554": "ShellEnvRegistryTests.RejectsNonStringValuesReturnedByAContributor",
    "T555": "ShellEnvRegistryTests.RemovesAnEffectScopedContributorWhenItsPluginIsDisposed",
    "T556": "ShellEnvRegistryTests.ReturnsAnExplicitContributorDisposer",
    "T557": "ShellEnvRegistryTests.ThePluginRegistersTheServiceWithNoContributorsOnLoad",
    "T558": "ShellEnvRegistryTests.ResolvesContributorsInNameOrderRegardlessOfRegistrationOrder",
    "T559": "ShellEnvRegistryTests.ReleasesKeyOwnershipWhenAContributorIsDisposed",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
# ⚠️ 必须锚定 [FAIL]：同一份输出里还有 [SKIP]（§471 的教训）。
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.ShellEnvRegistryTests\.[A-Za-z0-9_]+) \[FAIL\]",
    re.M,
)

# ── M1 不校验保留键 ───────────────────────────────────────────────────────
RESERVED = '''                    if (ReservedKeys.Contains(key))
                    {
                        throw new InvalidOperationException(
                            $"bash env contributor \\"{contributor.Name}\\" cannot own reserved key \\"{key}\\"");
                    }
'''
RESERVED_OFF = '''                    if (ReservedKeys.Contains(key) && false)
                    {
                        throw new InvalidOperationException(
                            $"bash env contributor \\"{contributor.Name}\\" cannot own reserved key \\"{key}\\"");
                    }
'''

# ── M2 不校验键格式 ───────────────────────────────────────────────────────
KEY_FORMAT = '''                    if (!key.StartsWith(EnvPrefix, StringComparison.Ordinal)
                        || !KeySuffix.IsMatch(key[EnvPrefix.Length..]))
                    {'''
KEY_FORMAT_OFF = '''                    if (false && !key.StartsWith(EnvPrefix, StringComparison.Ordinal))
                    {'''

# ── M3 不校验重复键所有权 ─────────────────────────────────────────────────
KEY_OWNER = '''                    if (_keyOwners.TryGetValue(key, out var owner))
                    {'''
KEY_OWNER_OFF = '''                    if (_keyOwners.TryGetValue(key, out var owner) && false)
                    {'''

# ── M4 不校验空名字 ───────────────────────────────────────────────────────
EMPTY_NAME = '''                if (contributor.Name.Trim().Length == 0)
                {'''
EMPTY_NAME_OFF = '''                if (false && contributor.Name.Trim().Length == 0)
                {'''

# ── M5 不校验空描述 ───────────────────────────────────────────────────────
EMPTY_DESC = '''                    if (variable.Description.Trim().Length == 0)
                    {'''
EMPTY_DESC_OFF = '''                    if (false && variable.Description.Trim().Length == 0)
                    {'''

# ── M6 不校验未声明键 ─────────────────────────────────────────────────────
UNDECLARED = '''                if (!contributor.Variables.ContainsKey(key))
                {'''
UNDECLARED_OFF = '''                if (false && !contributor.Variables.ContainsKey(key))
                {'''

# ── M7 不校验非字符串值 ───────────────────────────────────────────────────
# NOTE: 关闭检查后 `values[key] = value;` 会收到可空值（CS8601 是错误）⇒
# 锚点一直延伸到赋值那一行，把变异体写成 `value!`，否则结果是「编译失败」而不是「判据变红」。
NON_STRING = """                if (value is null)
                {
                    throw new InvalidOperationException(
                        $"bash env contributor \\"{contributor.Name}\\" returned a non-string value for \\"{key}\\"");
                }

                values[key] = value;"""
NON_STRING_OFF = """                if (value is null && false)
                {
                    throw new InvalidOperationException(
                        $"bash env contributor \\"{contributor.Name}\\" returned a non-string value for \\"{key}\\"");
                }

                values[key] = value!;"""

# ── M8 不按名字排序（List() 时）──────────────────────────────────────────
# ⚠️ 原锚点在 `Collect` 的贡献者遍历序上，那是**结构性不可观测**的：
# 键所有权互斥 ⇒ 各贡献者的键集合两两不相交 ⇒ 遍历顺序不影响结果。
# 真正可观测的是 `List()` 的排序（判据 T550/T558 都钉了它）。
SORTED = '''            .OrderBy(info => info.Key, StringComparer.Ordinal)'''
SORTED_OFF = '''            .OrderBy(info => info.Key, StringComparer.Ordinal).Reverse()'''

# ── M9 不输出 DSH_SHELL ───────────────────────────────────────────────────
SHELL_FACT = '''            [ShellKey] = "1",'''
SHELL_FACT_OFF = '''            [ShellKey] = "0",'''

# ── M10 注销时不删 keyOwners ──────────────────────────────────────────────
DISPOSE_KEYS = '''                    foreach (var (key, _) in contributor.Variables)
                    {
                        _ = _keyOwners.Remove(key);
                    }
'''
DISPOSE_KEYS_OFF = '''                    // 变异：不释放所有权。
'''

MUTATIONS = [
    ("M1", "se", RESERVED, RESERVED_OFF, {"T548", "T552"}),
    ("M2", "se", KEY_FORMAT, KEY_FORMAT_OFF, {"T552"}),
    ("M3", "se", KEY_OWNER, KEY_OWNER_OFF, {"T551"}),
    ("M4", "se", EMPTY_NAME, EMPTY_NAME_OFF, {"T552"}),
    ("M5", "se", EMPTY_DESC, EMPTY_DESC_OFF, {"T552"}),
    ("M6", "se", UNDECLARED, UNDECLARED_OFF, {"T553"}),
    ("M7", "se", NON_STRING, NON_STRING_OFF, {"T554"}),
        # M8 原望 T550 测不到（两个贡献者的注册序恰等于字典序）；
    # 补的 T558 按相反顺序注册，才能观测到排序。
        # T550 也判 List() 的键序 ⇒ 同一处改动带连它。
    ("M8", "se", SORTED, SORTED_OFF, {"T550", "T558"}),
    ("M9", "se", SHELL_FACT, SHELL_FACT_OFF, {"T547"}),
        # M10 原望 T556 只判变量消失；泄漏的所有权要到「之后再注册同一键」才暴露（T559）。
    ("M10", "se", DISPOSE_KEYS, DISPOSE_KEYS_OFF, {"T559"}),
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
                (RAWS / f"mut479_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 500" in out for _, out in restore_outs)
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
