r"""§483 定向变异：封闭 runner 传输协议。

只改 src/Dsh.Tools/RunnerProtocol.cs，只跑 Dsh.Tools.Tests.exe。

M1 键集合不查「多出来的键」（多出来的键也放过）、
M2 允许名单不加入可选键（control 与三个可选错误字段都变成「多出来的键」）、
M3 控制通道接受任意值、M4 控制通道缺席时默认 pipe、
M5 错误字段的可选键不进名单、M6 错误字段少一个必填键、
M7 非字符串的 code 也留下、M8 target-exit 的退出码不查非负、
M9 target-exit 允许额外键、M10 终止控制允许额外键、
M11 环境里出现非字符串的值也放过、M12 Windows 启动请求不查 type。

用法：python porting/scripts/mut_runner_protocol.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"rp": REPO / "src/Dsh.Tools/RunnerProtocol.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T591": "RunnerProtocolTests.KeepsTheExplicitControlRequestOnBothSides",
    "T592": "RunnerProtocolTests.AnAbsentControlChannelStaysAbsent",
    "T593": "RunnerProtocolTests.RejectsAnyOtherTransportValueForTheControlChannel",
    "T594": "RunnerProtocolTests.CarriesTheBoundedErrorFieldsAcrossTheBoundary",
    "T595": "RunnerProtocolTests.AnAbsentOptionalFieldIsAbsentRatherThanEmpty",
    "T596": "RunnerProtocolTests.StrictlyRejectsMalformedLinuxMessages",
    "T597": "RunnerProtocolTests.StrictlyRejectsMalformedWindowsStartMessages",
    "T598": "RunnerProtocolTests.TheTerminateControlMustCarryNoPayloadAtAll",
    "T599": "RunnerProtocolTests.AcceptsOnlyTheTwoDirectResultBranches",
    "T600": "RunnerProtocolTests.RejectsEveryMalformedWindowsDirectResult",
    "T601": "RunnerProtocolTests.DerivesTheLaunchPathsOnlyFromAnAbsoluteRequestLocator",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.RunnerProtocolTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 键集合只查必填（多出来的键也放过）──────────────────────────────────
EXACT_LOOP = '''        foreach (var (key, _) in record)
        {
            if (!allowed.Contains(key))
            {
                return false;
            }
        }

        return true;
    }'''
EXACT_LOOP_OFF = '''        return true;
    }'''

# ── M2 allowed 集合不加入可选键 ─────────────────────────────────────────────
ALLOWED_ADD = '''        var allowed = new HashSet<string>(required, StringComparer.Ordinal);
        if (optional is not null)
        {
            foreach (var key in optional)
            {
                allowed.Add(key);
            }
        }'''
ALLOWED_ADD_OFF = '''        var allowed = new HashSet<string>(required, StringComparer.Ordinal);'''

# ── M3 控制通道接受任意值 ──────────────────────────────────────────────────
CONTROL_VALUE = '''        if (record["control"] is not JsonValue controlValue
            || controlValue.GetValueKind() != JsonValueKind.String
            || controlValue.GetValue<string>() != PipeControl)
        {
            throw Invalid(message);
        }

        return PipeControl;'''
CONTROL_VALUE_OFF = '''        if (record["control"] is not JsonValue controlValue
            || controlValue.GetValueKind() != JsonValueKind.String)
        {
            throw Invalid(message);
        }

        return controlValue.GetValue<string>();'''

# ── M4 控制通道缺席时默认 pipe ─────────────────────────────────────────────
CONTROL_ABSENT = '''        if (!record.ContainsKey("control")) return null;'''
CONTROL_ABSENT_OFF = '''        if (!record.ContainsKey("control")) return PipeControl;'''

# ── M5 错误字段多一个键也放过 ──────────────────────────────────────────────
ERROR_EXACT = '''        RequireExactKeys(error, ErrorRequired, ErrorOptional, invalidShape);'''
ERROR_EXACT_OFF = '''        RequireExactKeys(error, ErrorRequired, [], invalidShape);'''

# ── M6 错误字段少一个键也放过 ──────────────────────────────────────────────
ERROR_REQUIRED = '''    private static readonly IReadOnlyList<string> ErrorRequired = ["name", "message"];'''
ERROR_REQUIRED_OFF = '''    private static readonly IReadOnlyList<string> ErrorRequired = ["name"];'''

# ── M7 非字符串的 code 也留下 ──────────────────────────────────────────────
STRING_FIELD = '''        return error.Data[field] as string;'''
STRING_FIELD_OFF = '''        return error.Data[field]?.ToString();'''

# ── M8 target-exit 的退出码不查非负 ────────────────────────────────────────
EXIT_NONNEG = '''            if (!TryReadNonNegativeSafeInteger(record["exitCode"], out var exitCode))
            {
                throw Invalid(message);
            }'''
EXIT_NONNEG_OFF = '''            if (!TryReadNonNegativeSafeInteger(record["exitCode"], out var exitCode))
            {
                exitCode = 0;
            }'''

# ── M9 target-exit 允许额外键 ──────────────────────────────────────────────
TARGET_EXIT_KEYS = '''            RequireExactKeys(record, TargetExitRequired, [], message);'''
TARGET_EXIT_KEYS_OFF = '''            RequireExactKeys(record, TargetExitRequired, ["signal"], message);'''

# ── M10 终止控制允许额外键 ─────────────────────────────────────────────────
TERMINATE_KEYS = '''        && HasExactKeys(record, ["type"])'''
TERMINATE_KEYS_OFF = '''        && HasExactKeys(record, ["type"], ["reason"])'''

# ── M11 环境里出现非字符串的值也放过 ──────────────────────────────────────
ENV_VALUE = '''            if (entry is not JsonValue text || text.GetValueKind() != JsonValueKind.String)
            {
                throw Invalid(message);
            }

            environment[name] = text.GetValue<string>();'''
ENV_VALUE_OFF = '''            environment[name] = entry is JsonValue text && text.GetValueKind() == JsonValueKind.String
                ? text.GetValue<string>()
                : string.Empty;'''

# ── M12 Windows 启动请求不查 type ──────────────────────────────────────────
WINDOWS_TYPE = '''        if (record["type"] is not JsonValue typeValue
            || typeValue.GetValueKind() != JsonValueKind.String
            || typeValue.GetValue<string>() != "start")
        {
            throw Invalid(message);
        }'''
WINDOWS_TYPE_OFF = '''        if (record["type"] is not JsonValue typeValue
            || typeValue.GetValueKind() != JsonValueKind.String)
        {
            throw Invalid(message);
        }'''

MUTATIONS = [
    # M1 多出来的键也放过 → 所有"多一个键"的拒绝判据连带红。
    ("M1", "rp", EXACT_LOOP, EXACT_LOOP_OFF,
     {"T596", "T597", "T598", "T600"}),
    # M2 可选键不进允许名单 ⇒ `control` 与错误记录的三个可选字段都变成"多出来的键"。
    #     连带：凡载荷里带可选键的判据都红（T591 带 control；T594 的错误记录带三个可选字段）。
    #     T592/T593 的载荷不带 control ⇒ 不红，绿得有理。
    ("M2", "rp", ALLOWED_ADD, ALLOWED_ADD_OFF, {"T591", "T594"}),
    ("M3", "rp", CONTROL_VALUE, CONTROL_VALUE_OFF, {"T593"}),
    ("M4", "rp", CONTROL_ABSENT, CONTROL_ABSENT_OFF, {"T592"}),
    # M5 错误字段的可选键不进名单 ⇒ 三个可选字段变成"多出来的键" ⇒ T594 红。
    #     T596/T600 的失败载荷里错误字段多一个 `cause`（本来就不在名单里）⇒ 仍被拒，绿得有理。
    ("M5", "rp", ERROR_EXACT, ERROR_EXACT_OFF, {"T594"}),
    # M6 错误字段少一个必填键 ⇒ `message` 不再必填 ⇒ 凡"错误字段合法"的判据都红
    #     （T594 走 Linux 侧、T599 走 Windows 侧、T596 那条 `type: unknown` 的期望文案也变了）。
    #     T600 不红：它的 `cause` 那条被 M5 同一条路径先拒。
    ("M6", "rp", ERROR_REQUIRED, ERROR_REQUIRED_OFF, {"T594", "T596", "T599"}),
    ("M7", "rp", STRING_FIELD, STRING_FIELD_OFF, {"T595"}),
    ("M8", "rp", EXIT_NONNEG, EXIT_NONNEG_OFF, {"T600"}),
    ("M9", "rp", TARGET_EXIT_KEYS, TARGET_EXIT_KEYS_OFF, {"T600"}),
    ("M10", "rp", TERMINATE_KEYS, TERMINATE_KEYS_OFF, {"T598"}),
    # M11 环境里出现非字符串的值也放过 → 两侧共用一个 env 读取器 ⇒ 两侧都红。
    ("M11", "rp", ENV_VALUE, ENV_VALUE_OFF, {"T596", "T597"}),
    ("M12", "rp", WINDOWS_TYPE, WINDOWS_TYPE_OFF, {"T597"}),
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
                (RAWS / f"mut483_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 554" in out for _, out in restore_outs)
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
