r"""§1124 变异：C313 PTC 子进程侧控制握手与收口 PtcChildProcess。

判据：Dsh.Tools.Tests 本刀新增的 9 条（PtcChildProcessTests）。
按用户口径只实跑本脚本必要子集，其余既有 PTC/Tools 脚本未跑单列。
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
        None,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


SUITE = "PtcChildProcessTests"
T2634 = f"{SUITE}.T2634ClearsEnvironmentDispatchesBindingReplyAndFlushesTerminalFrame"
T2635 = f"{SUITE}.T2635KeepsControlOpenForLateBindingReplyUntilHostCloses"
T2636 = f"{SUITE}.T2636RejectsInvalidBootstrapFrameLimits"
T2637 = f"{SUITE}.T2637RejectsUnexpectedFirstControlFrame"
T2638 = f"{SUITE}.T2638RecordsIoFailureBeforeTheBootFrame"
T2639 = f"{SUITE}.T2639ContainsProgramWritesThatExceedQueuedControlOutput"
T2640 = f"{SUITE}.T2640RecordsTerminalFrameThatCannotFitTheWriteBudget"
T2641 = f"{SUITE}.T2641RetainsMalformedHostFrameFailureAfterTheTerminalFrame"
T2642 = f"{SUITE}.T2642ClearProgramEnvironmentKeepsNativePathsCaseInsensitively"

PROD = REPO / "src/Dsh.Tools/PtcChildProcess.cs"

# A：首帧不再校验 boot 类型。
BOOT_CHECK = """                if (raw is not PtcJsonObject obj ||
                    !obj.Entries.TryGetValue("type", out var kind) ||
                    kind is not PtcJsonString { Value: "boot" })
                {
                    boot.TrySetException(new InvalidOperationException("expected program boot frame"));
                    return;
                }
"""
BOOT_ANY = """                if (raw is not PtcJsonObject obj) return;
"""

# B：终端帧之后仍派发宿主回复。
TERMINAL_GUARD = """            if (terminalSent) return;
            foreach (var listener in listeners.ToArray()) listener(raw);"""
TERMINAL_NO_GUARD = """            foreach (var listener in listeners.ToArray()) listener(raw);"""

# C：终端帧之后的 protocol 失败也不记。
FAILURE_CONDITION = """            if (!terminalSent || kind == JsonChannelFailureKind.Protocol)"""
FAILURE_BEFORE_TERMINAL = """            if (!terminalSent)"""

# D：环境保留改为大小写敏感。
ENV_CASE_INSENSITIVE = """                     .Where(key => !StartupEnvironmentNames.Contains(key.ToUpperInvariant(), StringComparer.Ordinal))"""
ENV_CASE_SENSITIVE = """                     .Where(key => !StartupEnvironmentNames.Contains(key, StringComparer.Ordinal))"""

# E：通道失败回调不再标记失败与退出码。
SETTLE_EXIT = """            if (!terminalSent || kind == JsonChannelFailureKind.Protocol)
            {
                failed = true;
                boot.TrySetException(error);
                channel?.Close();
                state.ExitCode = 1;
            }"""
SETTLE_NO_EXIT = """            if (!terminalSent || kind == JsonChannelFailureKind.Protocol)
            {
                boot.TrySetException(error);
                channel?.Close();
            }"""

MUTATIONS = [
    ("M1124-A", PROD, BOOT_CHECK, BOOT_ANY, {T2637}),
    ("M1124-B", PROD, TERMINAL_GUARD, TERMINAL_NO_GUARD, {T2635}),
    ("M1124-C", PROD, FAILURE_CONDITION, FAILURE_BEFORE_TERMINAL, {T2641}),
    ("M1124-D", PROD, ENV_CASE_INSENSITIVE, ENV_CASE_SENSITIVE, {T2634, T2642}),
    ("M1124-E", PROD, SETTLE_EXIT, SETTLE_NO_EXIT, {T2641}),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def build(target: str) -> tuple[int, str]:
    project, _, _ = TARGETS[target]
    cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(
        cmd, cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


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
    _, name, _ = TARGETS[target]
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
            try:
                code, out = build("tools")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("tools")
                (LOGDIR / f"mut1124_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("tools", output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build("tools")
    run_code, output = run("tools") if restore_code == 0 else (1, "")
    baseline_total = total_of(output)
    baseline_ok = restore_code == 0 and run_code == 0 and not reds("tools", output)
    print(f"RESTORE tools build={restore_code} run={run_code} baseline_ok={baseline_ok} total={baseline_total}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(output[-800:])
    restore_ok = baseline_ok

    ok = restore_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(
            f"{label}: {verdict} missed={sorted(expected-actual)} "
            f"extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}"
        )
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
