r"""§1186 变异：C313 lossless JSON 的 -0 不变量必要子集。

判据：Dsh.Tools.Tests 本刀新增 7 个 test case（T3002、T3003 三行 Theory、T3004–T3006）。
上游 json-wire.spec.ts:9/:225 与 output-json.ts 一致拒绝 -0 并按 String(-0)="0" 计字节。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")

TARGETS = {
    "tools": (
        REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj",
        "Dsh.Tools.Tests",
    ),
}

WIRE = REPO / "src/Dsh.Tools/PtcJsonWireCodec.cs"
VALUE = REPO / "src/Dsh.Tools/PtcJsonValue.cs"
LEDGER = REPO / "src/Dsh.Tools/OutputLedger.cs"

T3002 = "PtcJsonWireCodecTests.T3002EncodeRejectsNegativeZeroAtEveryPosition"
T3003 = "PtcJsonWireCodecTests.T3003EncodeRejectsNonFiniteNumbers"
T3004 = "JsonByteMeterTests.T3004RejectsNegativeZeroAndSerializesZeroAsJsDoes"
T3005 = "JsonChannelTests.T3005SendRejectsNegativeZeroWithoutQueueingAFrame"
T3006 = "OutputLedgerTests.T3006FromJsonNodeRejectsNegativeZero"

# A：Encode 不拒绝 -0（编解码不对称，上游 snapshotPtcJsonValue 拒绝 -0）。
ENC_NEGZERO = """                    if (number.Value == 0 && double.IsNegative(number.Value))
                    {
                        throw new ArgumentException("cannot encode a negative-zero JSON number", nameof(value));
                    }
"""
ENC_NOOP = ""

# B：Encode 不拒绝非有限数。
ENC_NONFINITE = """                    if (!double.IsFinite(number.Value))
                    {
                        throw new ArgumentException("cannot encode a non-finite JSON number", nameof(value));
                    }
"""

# C：ValueBytesUpTo 不拒绝 -0。
METER_NEGZERO = """                        if (!LosslessJsonNumber.IsValid(number.Value)) return null;
"""
METER_NOOP = ""

# D：数字文本退回 .NET 的 "R"（负零输出 "-0"，与 JS String(-0)="0" 分叉）。
NUMBER_TEXT = """    public static string Text(double value) =>
        value == 0 ? "0" : value.ToString("R", CultureInfo.InvariantCulture);"""
NUMBER_TEXT_DOTNET = """    public static string Text(double value) =>
        value.ToString("R", CultureInfo.InvariantCulture);"""

# E：FromJsonNode 的无损数字校验不拒绝 -0。
LEDGER_NEGZERO = """    private static PtcJsonNumber LosslessNumber(double value) =>
        LosslessJsonNumber.IsValid(value)
            ? new PtcJsonNumber(value)
            : throw new ArgumentException("not a lossless JSON number", nameof(value));"""
LEDGER_NOOP = """    private static PtcJsonNumber LosslessNumber(double value) => new PtcJsonNumber(value);"""

MUTATIONS = [
    ("M1186-A", WIRE, ENC_NEGZERO, ENC_NOOP, {"tools": {T3002}}),
    ("M1186-B", WIRE, ENC_NONFINITE, ENC_NOOP, {"tools": {T3003}}),
    ("M1186-C", VALUE, METER_NEGZERO, METER_NOOP, {"tools": {T3004, T3005}}),
    ("M1186-D", VALUE, NUMBER_TEXT, NUMBER_TEXT_DOTNET, {"tools": {T3004}}),
    ("M1186-E", LEDGER, LEDGER_NEGZERO, LEDGER_NOOP, {"tools": {T3006}}),
]

FLAKY = {
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcOsProcessTests.T2799ClassifiesBadUtf8FromRealChildAsProtocolFailure",
    "PtcOsProcessTests.T2791RetainsRealChildLogsAndNativeStderrTailOnFailure",
    "PtcPersistentKernelHostTests.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
}

COLLATERAL: dict[str, dict[str, set[str]]] = {}

FAIL_RE = re.compile(r"^\s+(Dsh\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


def build(target: str) -> tuple[int, str]:
    project, _ = TARGETS[target]
    cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore",
           "-nodeReuse:false", "-p:UseSharedCompilation=false"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(
        cmd, cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def exe_of(target: str) -> Path:
    _, name = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def run(target: str) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(exe_of(target))], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(target: str, output: str) -> set[str]:
    _, name = TARGETS[target]
    prefix = f"{name}."
    result = set()
    for full in FAIL_RE.findall(output):
        found = full[len(prefix):] if full.startswith(prefix) else full
        result.add(found)
    return result


def total_of(output: str) -> int | None:
    m = re.search(r"Total:\s*(\d+),", output)
    return int(m.group(1)) if m else None


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        raw = handle.read()
    newline = "\r\n" if "\r\n" in raw else "\n"
    return raw.replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {p: read(p) for p in {entry[1] for entry in MUTATIONS}}
    for label, src, anchor, replacement, _ in MUTATIONS:
        if originals[src][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[src][0].count(anchor)} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            actual: dict[str, set[str]] = {}
            build_fail = False
            try:
                for target in TARGETS:
                    code, out = build(target)
                    if code != 0:
                        rows.append((label, expected, actual, "BUILD-FAIL"))
                        print(f"{label} {target} BUILD-FAIL\n{out[-1200:]}")
                        build_fail = True
                        break
                    run_code, output = run(target)
                    (LOGDIR / f"mut1186_{label}_{target}.log").write_text(output, encoding="utf-8")
                    actual[target] = reds(target, output)
                if build_fail:
                    continue
                verdict = "RED" if any(actual.values()) else "GREEN"
                rows.append((label, expected, actual, verdict))
                for target in TARGETS:
                    print(f"{label} {target} actual={sorted(actual[target])} expected={sorted(expected[target])}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_ok = True
    for target in TARGETS:
        restore_code, restore_out = build(target)
        run_code, output = run(target) if restore_code == 0 else (1, "")
        baseline_total = total_of(output)
        baseline_reds = reds(target, output)
        ok = restore_code == 0 and run_code == 0 and not (baseline_reds - FLAKY)
        restore_ok &= ok
        print(f"RESTORE {target} build={restore_code} run={run_code} baseline_ok={ok} total={baseline_total} reds={sorted(baseline_reds)}")
        if not ok:
            print(restore_out[-800:])
            print(output[-800:])

    ok = restore_ok
    for label, expected, actual, verdict in rows:
        if verdict == "BUILD-FAIL":
            ok = False
            print(f"{label}: BUILD-FAIL NOT-DISCRIMINATING")
            continue
        all_ok = True
        for target in TARGETS:
            exp = set(expected.get(target, set())) | COLLATERAL.get(label, {}).get(target, set()) | FLAKY
            required = exp - FLAKY
            missed = required - actual.get(target, set())
            extra = actual.get(target, set()) - exp
            good = verdict == "RED" and not missed and not extra
            all_ok &= good
            print(f"{label} {target}: {verdict} missed={sorted(missed)} extra={sorted(extra)} {'OK' if good else 'NOT-DISCRIMINATING'}")
        ok &= all_ok
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
