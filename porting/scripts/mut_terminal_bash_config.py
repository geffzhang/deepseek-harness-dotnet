r"""§512 定向变异：terminal-bash 配置解析与校验（TerminalBashConfigRules）。

只改 src/Dsh.Tools/TerminalBashConfig.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 backendType 空不拒、M2 shellPath 空不拒、M3 safe integer 去掉整数检查（1.5 收）、
M4 safe integer 去掉上界（超大值收）、M5 正值检查放宽成非零、M6 read cap 组合界去掉、
M7 handoff grace 组合界去掉、M8 promptTailGrace 组合界去掉、M9 方言默认改掉、
M10 显式 shellPath 不再胜出、M11 空 shellArgs 不再当未设、M12 promptTailGrace 跳过去掉。

用法：python porting/scripts/mut_terminal_bash_config.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"tbc": REPO / "src/Dsh.Tools/TerminalBashConfig.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T884": "TerminalBashConfigTests.AcceptsResolvedPositiveBounds",
    "T885": "TerminalBashConfigTests.RejectsEmptyNamesInvalidNumbersAndAReadCapAboveRetention",
    "T886": "TerminalBashConfigTests.RejectsAHandoffGraceShorterThanOneReadinessPoll",
    "T887": "TerminalBashConfigTests.AcceptsPromptTailGraceAtZeroButRejectsNegativeOrFractional",
    "T888": "TerminalBashConfigTests.AcceptsPromptTailGraceAtZeroOrAtLeastOneReadinessPoll",
    "T889": "TerminalBashConfigTests.DefaultsBashArgvToTheInteractiveProfileFreeForm",
    "T890": "TerminalBashConfigTests.DefaultsPwshArgvAndUsesTheInjectedExecutableResolver",
    "T891": "TerminalBashConfigTests.AnExplicitShellSpecificationWinsOverDialectDefaults",
    "T892": "TerminalBashConfigTests.EmptyShellValuesAreUnsetSoDialectDefaultsSurviveMaterialization",
    "T893": "TerminalBashConfigTests.ValidatesTheEffectiveShellPathNotOnlyTheRawOne",
    "T894": "TerminalBashConfigTests.RejectsAValueBeyondTheSafeIntegerUpperBound",
    "T895": "TerminalBashConfigTests.RejectsNegativeValues",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.TerminalBashConfigTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 backendType 空不拒 ───────────────────────────────────────────
BACKEND_EMPTY = "        if (string.IsNullOrEmpty(config.BackendType))"
BACKEND_EMPTY_OFF = "        if (config.BackendType is null)"

# ── M2 shellPath 空不拒 ─────────────────────────────────────────────
PATH_EMPTY = "        if (string.IsNullOrEmpty(config.ShellPath))"
PATH_EMPTY_OFF = "        if (config.ShellPath is null)"

# ── M3 safe integer 去掉整数检查 ───────────────────────────────────
INTEGER_CHECK = "        && value == Math.Floor(value)"
INTEGER_CHECK_OFF = "        && true"

# ── M4 safe integer 去掉上界 ───────────────────────────────────────
SAFE_UPPER = "        && Math.Abs(value) <= MaxSafeInteger;"
SAFE_UPPER_OFF = "        && true;"

# ── M5 正值检查放宽成非零 ─────────────────────────────────────────
POSITIVE = "    private static bool IsPositiveSafeInteger(double value) => value > 0 && IsSafeInteger(value);"
POSITIVE_OFF = "    private static bool IsPositiveSafeInteger(double value) => value != 0 && IsSafeInteger(value);"

# ── M6 read cap 组合界去掉 ─────────────────────────────────────────
READ_CAP = "        if (config.MaxReadBytes > config.ScrollbackMaxBytes)"
READ_CAP_OFF = "        if (false)"

# ── M7 handoff grace 组合界去掉 ────────────────────────────────────
HANDOFF = "        if (config.HandoffGraceMs < config.PollIntervalMs)"
HANDOFF_OFF = "        if (false)"

# ── M8 promptTailGrace 组合界去掉 ─────────────────────────────────
TAIL_COMBO = "        if (tailGrace != 0 && tailGrace < config.PollIntervalMs)"
TAIL_COMBO_OFF = "        if (false)"

# ── M9 方言默认改掉（bash 参数少一个 -i）─────────────────────────
BASH_ARGS = '    public static readonly IReadOnlyList<string> DefaultBashArgs = ["--noprofile", "--norc", "-i"];'
BASH_ARGS_OFF = '    public static readonly IReadOnlyList<string> DefaultBashArgs = ["--noprofile", "--norc"];'

# ── M10 显式 shellPath 不再胜出 ───────────────────────────────────
EXPLICIT_PATH = "        if (!string.IsNullOrEmpty(config.ShellPath))"
EXPLICIT_PATH_OFF = "        if (config.ShellPath?.Length < 0)"

# ── M11 空 shellArgs 不再当未设 ───────────────────────────────────
EXPLICIT_ARGS = "        if (config.ShellArgs is { Count: > 0 })"
EXPLICIT_ARGS_OFF = "        if (config.ShellArgs is not null)"

# ── M12 promptTailGrace 跳过去掉（0 会被当普通正整数字段拒）──────
TAIL_SKIP = '        if (name == "promptTailGraceMs")'
TAIL_SKIP_OFF = '        if (name.Length == 0)'

MUTATIONS = [
    ("M1", "tbc", BACKEND_EMPTY, BACKEND_EMPTY_OFF, {"T885"}),
    ("M2", "tbc", PATH_EMPTY, PATH_EMPTY_OFF, {"T885", "T893"}),
    ("M3", "tbc", INTEGER_CHECK, INTEGER_CHECK_OFF, {"T885", "T887"}),
    ("M4", "tbc", SAFE_UPPER, SAFE_UPPER_OFF, {"T894"}),
    ("M5", "tbc", POSITIVE, POSITIVE_OFF, {"T895"}),
    ("M6", "tbc", READ_CAP, READ_CAP_OFF, {"T885"}),
    ("M7", "tbc", HANDOFF, HANDOFF_OFF, {"T886"}),
    ("M8", "tbc", TAIL_COMBO, TAIL_COMBO_OFF, {"T888"}),
    ("M9", "tbc", BASH_ARGS, BASH_ARGS_OFF, {"T889", "T892"}),
    ("M10", "tbc", EXPLICIT_PATH, EXPLICIT_PATH_OFF, {"T891"}),
    ("M11", "tbc", EXPLICIT_ARGS, EXPLICIT_ARGS_OFF, {"T892"}),
    ("M12", "tbc", TAIL_SKIP, TAIL_SKIP_OFF, {"T884", "T885", "T886", "T887", "T888", "T893", "T894"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.TerminalBashConfigTests"],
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
                (RAWS / f"mut512_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 12" in out for _, out in restore_outs)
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
