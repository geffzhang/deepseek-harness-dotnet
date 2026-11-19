r"""§482 定向变异：Linux scope 选择状态机。

只改 src/Dsh.Tools/LinuxScopeSelector.cs，只跑 Dsh.Tools.Tests.exe。

M1 正面裁决也每次重探、M2 探测前不读 listener/launcher、M3 正面裁决不确认 manager、
M4 正面裁决不检查 launcher 变化、M5 负面裁决不检查新 listener、
M6 不按代数失效 scope-not-started、M7 scope 的 reason 写错、
M8 fallback 的 reason 写错、M9 探测失败也当成 available、
M10 负面裁决仍去 confirm manager（观测次数）。

用法：python porting/scripts/mut_linux_scope_selector.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"ls": REPO / "src/Dsh.Tools/LinuxScopeSelector.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T579": "LinuxScopeSelectorTests.NoUserManagerProbesOnceThenFallsBackWithoutProbing",
    "T580": "LinuxScopeSelectorTests.Systemd254AndLaterProbeOnceThenConfirmManagerPerLaunch",
    "T581": "LinuxScopeSelectorTests.Systemd236To253ScopeLaunchesCarryNoExpansionOption",
    "T582": "LinuxScopeSelectorTests.ManagerThatStopsAndReturnsFallsBackOnlyWhileGone",
    "T583": "LinuxScopeSelectorTests.ManagerHungAtFirstProbeIsNotProbedAgainUntilANewManagerListens",
    "T584": "LinuxScopeSelectorTests.ManagerHungUnderPositiveVerdictCostsOneProbeAfterScopeNeverStarts",
    "T585": "LinuxScopeSelectorTests.ScopeThatNeverStartsUnderHealthyManagerProbesAgainAndKeepsScope",
    "T586": "LinuxScopeSelectorTests.ManagerThatStartsAfterFailedFirstProbeIsUsedWithoutRestart",
    "T587": "LinuxScopeSelectorTests.ManagerThatStartsDuringAFailedProbeCountsAsANewListener",
    "T588": "LinuxScopeSelectorTests.SystemdRunUpgradeAcrossV254ProbesLiteralArgvOptionsAgain",
    "T589": "LinuxScopeSelectorTests.RemovedSystemdRunTurnsAPositiveVerdictNegative",
    "T590": "LinuxScopeSelectorTests.ConsultsOnlyTheObservationsEachVerdictNeeds",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
# Theory 名字带 (...) 参数后缀；本片虽全是 Fact，仍允许它以备复用（§481 教训）。
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.LinuxScopeSelectorTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 每次都探测（不复用裁决）─────────────────────────────────────────────
ALWAYS_PROBE = '''                return _observe.ConfirmManager()
                    ? new ScopeDecision
                    {
                        Reason = "manager-confirmed",
                        LiteralArgv = available.LiteralArgv,
                        GenerationValue = _generation,
                        Probe = null,
                    }
                    : new FallbackDecision { Reason = "manager-unconfirmed", Probe = null };'''
ALWAYS_PROBE_OFF = '''                // 变异：正面裁决也每次重探，不复用已有裁决。
                return Probe(LinuxProbeTrigger.First);'''

# ── M2 探测前不读 listener/launcher（破坏"先读后探"的时序）──────────────────
READ_BEFORE = '''        // ⚠️ 先读这两个观测，再探测：探测期间才起来的 manager，要算"新监听者"。
        var listener = _observe.ManagerListener();
        var launcher = _observe.LauncherIdentity();
        var literalArgv = _observe.Probe();'''
READ_BEFORE_OFF = '''        var literalArgv = _observe.Probe();
        var listener = _observe.ManagerListener();
        var launcher = _observe.LauncherIdentity();'''

# ── M3 正面裁决不确认 manager ───────────────────────────────────────────────
CONFIRM = '''                return _observe.ConfirmManager()
                    ? new ScopeDecision'''
CONFIRM_OFF = '''                return true
                    ? new ScopeDecision'''

# ── M4 正面裁决不检查 launcher 变化 ─────────────────────────────────────────
LAUNCHER_CHECK = '''                if (_observe.LauncherIdentity() != available.Launcher) return Probe(LinuxProbeTrigger.LauncherChanged);'''
LAUNCHER_CHECK_OFF = '''                // 变异：不再检查 launcher 变化'''

# ── M5 负面裁决不检查新 listener ────────────────────────────────────────────
LISTENER_CHECK = '''                if (listener == unavailable.Listener) return new FallbackDecision { Reason = "same-listener", Probe = null };
                return Probe(LinuxProbeTrigger.NewListener);'''
LISTENER_CHECK_OFF = '''                return new FallbackDecision { Reason = "same-listener", Probe = null };'''

# ── M6 不按代数失效 scope-not-started ───────────────────────────────────────
GENERATION_GUARD = '''        if (generation == _generation) _state = new Unprobed(LinuxProbeTrigger.ScopeNotStarted);'''
GENERATION_GUARD_OFF = '''        _state = new Unprobed(LinuxProbeTrigger.ScopeNotStarted);'''

# ── M7 scope 的 reason 写错 ─────────────────────────────────────────────────
SCOPE_REASON = '''                        Reason = "manager-confirmed",'''
SCOPE_REASON_OFF = '''                        Reason = "probe-available",'''

# ── M8 fallback 的 reason 写错 ──────────────────────────────────────────────
FALLBACK_REASON = '''                if (listener is null) return new FallbackDecision { Reason = "no-listener", Probe = null };'''
FALLBACK_REASON_OFF = '''                if (listener is null) return new FallbackDecision { Reason = "same-listener", Probe = null };'''

# ── M9 探测失败也当成 available ─────────────────────────────────────────────
PROBE_NULL = '''        if (literalArgv is null)
        {
            _state = new Unavailable(listener);
            return new FallbackDecision { Reason = "probe-unavailable", Probe = trigger };
        }'''
PROBE_NULL_OFF = '''        if (literalArgv is null)
        {
            literalArgv = [];
        }'''

# ── M10 负面裁决仍去 confirm manager（观测次数）──────────────────────────────
NEGATIVE_CONFIRM = '''                var listener = _observe.ManagerListener();
                if (listener is null) return new FallbackDecision'''
NEGATIVE_CONFIRM_OFF = '''                _ = _observe.ConfirmManager();
                var listener = _observe.ManagerListener();
                if (listener is null) return new FallbackDecision'''

MUTATIONS = [
        # M1 \u6b63\u9762\u88c1\u51b3\u91cd\u63a2 \u2192 \u6240\u6709\u6b63\u9762\u573a\u666f + \u8ba1\u6570\u65ad\u8a00\u8fde\u5e26\u3002
    ("M1", "ls", ALWAYS_PROBE, ALWAYS_PROBE_OFF,
     {"T580", "T581", "T582", "T583", "T584", "T585", "T586", "T588", "T590"}),
    ("M2", "ls", READ_BEFORE, READ_BEFORE_OFF, {"T587"}),
        # M3 \u8fde\u5e26 T590\uff1a\u8ba1\u6570\u65ad\u8a00\u91cc confirm \u8c03\u7528\u6570\u4e5f\u53d8\u4e86\u3002
    ("M3", "ls", CONFIRM, CONFIRM_OFF, {"T582", "T590"}),
    ("M4", "ls", LAUNCHER_CHECK, LAUNCHER_CHECK_OFF, {"T588", "T589"}),
        # T589 \u91cc listener \u672c\u6765\u5c31\u76f8\u540c\uff08systemd-run \u79fb\u9664\uff09\u21d2 M5 \u5f71\u54cd\u4e0d\u5230\u5b83\uff0c\u7eff\u5f97\u6709\u7406\u3002
    ("M5", "ls", LISTENER_CHECK, LISTENER_CHECK_OFF, {"T583", "T584", "T586", "T587", "T590"}),
    ("M6", "ls", GENERATION_GUARD, GENERATION_GUARD_OFF, {"T584"}),
        # \u6b63\u9762\u88c1\u51b3\u7684\u6240\u6709\u573a\u666f\u90fd\u7528\u8fd9\u4e2a reason \u2192 \u8fde\u5e26\u5168\u90e8\u3002
    ("M7", "ls", SCOPE_REASON, SCOPE_REASON_OFF,
     {"T580", "T581", "T582", "T583", "T584", "T585", "T586", "T588"}),
    ("M8", "ls", FALLBACK_REASON, FALLBACK_REASON_OFF, {"T579", "T586"}),
        # \u63a2\u6d4b\u5931\u8d25\u4e5f\u6210 available \u2192 T584/T589/T590 \u8fde\u5e26\u3002
    ("M9", "ls", PROBE_NULL, PROBE_NULL_OFF,
     {"T579", "T583", "T584", "T586", "T587", "T589", "T590"}),
    ("M10", "ls", NEGATIVE_CONFIRM, NEGATIVE_CONFIRM_OFF, {"T590"}),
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
                (RAWS / f"mut482_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 543" in out for _, out in restore_outs)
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
