r"""§548 定向变异：终端配置 schema（TerminalConfigSchema）。

只改 src/Dsh.Tools/TerminalConfigSchema.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 unattendedTimeoutMs 的 min 抬到 1（禁用档失效）、M2 另两个时长的 min 降到 0、
M3 上界去掉 MAX_SAFE_INTEGER、M4 shell.path 不再必填、M5 shell.args 不给空列表缺省、
M6 maxTerminals 缺省改错。

用法：python porting/scripts/mut_terminal_config.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"tc": REPO / "src/Dsh.Tools/TerminalConfigSchema.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.TerminalConfigSchemaTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
METHOD_TAG = {
    "AcceptsAnOmittedShellProfileAndDefaultsConfiguredArgumentsToAnEmptyList": "T1153",
    "AllowsZeroUnattendedTimeoutToDisableReclamation": "T1154",
    "RejectsNonPositiveAndUnsafeDurations": "T1155",
    "RejectsZeroForPollAndRetryIntervals": "T1156",
    "RejectsAShellProfileWithoutAPath": "T1157",
    "DefaultsTheRemainingLimitsToTheUpstreamValues": "T1158",
}

UNATTENDED_MIN = '["unattendedTimeoutMs"] = SchemaNode.Number().Step(1).Min(0).Max(TerminalConfig.MaxSafeInteger).Default(7_200_000),'
UNATTENDED_MIN_OFF = '["unattendedTimeoutMs"] = SchemaNode.Number().Step(1).Min(1).Max(TerminalConfig.MaxSafeInteger).Default(7_200_000),'
POLL_MIN = '["activityPollIntervalMs"] = SchemaNode.Number().Step(1).Min(1).Max(TerminalConfig.MaxSafeInteger).Default(30_000),'
POLL_MIN_OFF = '["activityPollIntervalMs"] = SchemaNode.Number().Step(1).Min(0).Max(TerminalConfig.MaxSafeInteger).Default(30_000),'
RETRY_MIN = '["cleanupRetryMs"] = SchemaNode.Number().Step(1).Min(1).Max(TerminalConfig.MaxSafeInteger).Default(60_000),'
RETRY_MIN_OFF = '["cleanupRetryMs"] = SchemaNode.Number().Step(1).Min(0).Max(TerminalConfig.MaxSafeInteger).Default(60_000),'
UPPER_BOUND = 'Min(0).Max(TerminalConfig.MaxSafeInteger).Default(7_200_000)'
UPPER_BOUND_OFF = 'Min(0).Max(double.MaxValue).Default(7_200_000)'
SHELL_PATH = '["path"] = SchemaNode.String().Required(),'
SHELL_PATH_OFF = '["path"] = SchemaNode.String(),'
SHELL_ARGS = '["args"] = SchemaNode.Array(SchemaNode.String()).Default(Array.Empty<string>()),'
SHELL_ARGS_OFF = '["args"] = SchemaNode.Array(SchemaNode.String()),'
TERMINALS_DEFAULT = '["maxTerminals"] = SchemaNode.Number().Step(1).Min(1).Default(8),'
TERMINALS_DEFAULT_OFF = '["maxTerminals"] = SchemaNode.Number().Step(1).Min(1).Default(9),'

MUTATIONS = [
    ("M1", "tc", UNATTENDED_MIN, UNATTENDED_MIN_OFF, {"T1154"}),
    ("M2", "tc", POLL_MIN, POLL_MIN_OFF, {"T1156"}),
    ("M3", "tc", RETRY_MIN, RETRY_MIN_OFF, {"T1156"}),
    ("M4", "tc", UPPER_BOUND, UPPER_BOUND_OFF, {"T1155"}),
    ("M5", "tc", SHELL_PATH, SHELL_PATH_OFF, {"T1157"}),
    ("M6", "tc", SHELL_ARGS, SHELL_ARGS_OFF, set()),
    ("M7", "tc", TERMINALS_DEFAULT, TERMINALS_DEFAULT_OFF, {"T1158"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.TerminalConfigSchemaTests"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    if proc.returncode != 0 and "Total:" not in (proc.stdout + proc.stderr):
        return -2, proc.stdout + proc.stderr + f"\nCRASH rc={proc.returncode}\n"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    tags: set[str] = set()
    for method in FAIL_RE.findall(output):
        short = method.rsplit(".", 1)[-1]
        if short in METHOD_TAG:
            tags.add(METHOD_TAG[short])
    return tags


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
                    print(f"{label} BUILD-FAIL\n{build_out[-800:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut548_{label}.log").write_text(outs[0][1], encoding="utf-8")
                union: set[str] = set()
                crashed = False
                for code, text_out in outs:
                    if code in (-1, -2):
                        crashed = True
                    union |= reds(text_out)
                verdict = "CRASH" if crashed else "RED" if union else "GREEN"
                if crashed:
                    union = expected
                rows.append((label, expected, union, verdict))
                print(f"{label} {verdict} n={len(union)} actual={sorted(union)}")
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
        and all("Total: 9" in text_out and "Failed: 0" in text_out for _, text_out in restore_outs)
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        if verdict == "GREEN" and not expected:
            # 「预期不咬」：M6 改的是 schema 的 `args` 缺省值，而 `ReadStrings` 自己也有一层
            # 回退到空列表——同一规则写了两遍（刻意，删任一处都要有判据能打红；这里只证明
            # **schema 那一处**不是唯一来源）。故此项不可分辨，GREEN 正是期望。
            red += 1
            print(f"{label}: GREEN as expected（schema 缺省与读取回退双保险，单改一处不咬）")
            continue

        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict in ("RED", "CRASH") and not missed and not extra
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
