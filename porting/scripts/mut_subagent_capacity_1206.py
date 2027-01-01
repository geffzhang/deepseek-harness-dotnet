import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
AGENTLOOP_PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
DESKTOP_PROJECT = REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj"
AGENTLOOP_EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
DESKTOP_EXE = REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0/Dsh.Desktop.Host.Tests.exe"

# 加速版 -class 过滤：容量池影响的三类 AgentLoop 判据 + Desktop 端到端类。
AGENTLOOP_CLASSES = [
    "Dsh.AgentLoop.Tests.SubagentCapacityTests",
    "Dsh.AgentLoop.Tests.SubagentMessagingResumeTests",
    "Dsh.AgentLoop.Tests.SubagentExternalActivationTests",
]
DESKTOP_CLASSES = ["Dsh.Desktop.Host.Tests.DesktopDelegationTests"]

LIFECYCLE = REPO / "src/Dsh.AgentLoop/SubagentLifecycle.cs"
RUNTIME = REPO / "src/Dsh.AgentLoop/SubagentRuntime.cs"
DESKTOP = REPO / "src/Dsh.Desktop.Host/DesktopSubagent.cs"

MUTATIONS = [
    (
        "M1206-A", LIFECYCLE,
        "            if (_occupied >= capacity)",
        "            if (_occupied > capacity)",
        {"T3257ConfiguredCapacityReplacesTheDefaultPoolLimitAndFillsAfterRelease",
         "T3258CapacityIsSampledLiveForEachMaterialization",
         "T3259NullResolverRestoresTheDefaultCapacity",
         "T3260RootPoolsStayIndependentUnderAConfiguredCapacity",
         "T3261HostLimitsMaxActiveSubagentsDrivesPoolCapacityLive",
         "ResidentAcceptsPromptAtCapacityWhileColdResumeRequiresAFreeSharedSlot",
         "ExternalSlotIsSharedWithLocalStartsUntilProviderCleanupFinishes"},
    ),
    (
        "M1206-B", LIFECYCLE,
        "        pool.Reserve(capacity);",
        "        pool.Reserve(SubagentLifecycle.DefaultMaxActiveSubagents);",
        {"T3257ConfiguredCapacityReplacesTheDefaultPoolLimitAndFillsAfterRelease",
         "T3258CapacityIsSampledLiveForEachMaterialization",
         "T3259NullResolverRestoresTheDefaultCapacity",
         "T3260RootPoolsStayIndependentUnderAConfiguredCapacity",
         "T3261HostLimitsMaxActiveSubagentsDrivesPoolCapacityLive"},
    ),
    (
        "M1206-C", RUNTIME,
        "        _resolveMaxActiveSubagents = resolver ?? new Func<int>(static () => SubagentLifecycle.DefaultMaxActiveSubagents);",
        "        _resolveMaxActiveSubagents = resolver ?? _resolveMaxActiveSubagents;",
        {"T3259NullResolverRestoresTheDefaultCapacity"},
    ),
    (
        "M1206-D", DESKTOP,
        "                runtime.SetMaxActiveSubagentsResolver(controller is null\n"
        "                    ? null\n"
        "                    : () => DesktopSubagentLimitsCard.Read(controller.ConfigPath).MaxActiveSubagents);",
        "                runtime.SetMaxActiveSubagentsResolver(null);",
        {"T3261HostLimitsMaxActiveSubagentsDrivesPoolCapacityLive"},
    ),
    (
        "M1206-E", LIFECYCLE,
        "        internal void Release() => _occupied--;",
        "        internal void Release() { }",
        {"T3257ConfiguredCapacityReplacesTheDefaultPoolLimitAndFillsAfterRelease",
         "T3258CapacityIsSampledLiveForEachMaterialization",
         "ResidentAcceptsPromptAtCapacityWhileColdResumeRequiresAFreeSharedSlot",
         "ExternalSlotIsSharedWithLocalStartsUntilProviderCleanupFinishes"},
    ),
]

FAIL_RE = re.compile(r"^\s+(Dsh\.[A-Za-z0-9_.]+Tests\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


def build() -> tuple[int, str, float]:
    started = time.monotonic()
    outputs = ""
    code = 0
    for project in (AGENTLOOP_PROJECT, DESKTOP_PROJECT):
        cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore",
               "-nodeReuse:false", "-p:UseSharedCompilation=false"]
        proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                              encoding="utf-8", errors="replace", timeout=600)
        outputs += proc.stdout + proc.stderr
        if proc.returncode != 0:
            code = proc.returncode
    return code, outputs, time.monotonic() - started


def run_one(fast: bool, log_name: str) -> tuple[int, str, float, int | None]:
    started = time.monotonic()
    output = ""
    code = 0
    total = 0
    plans = [(AGENTLOOP_EXE, AGENTLOOP_CLASSES), (DESKTOP_EXE, DESKTOP_CLASSES)] if fast \
        else [(AGENTLOOP_EXE, None), (DESKTOP_EXE, None)]
    for exe, classes in plans:
        cmd = [str(exe)]
        if fast and classes:
            for name in classes:
                cmd += ["-class", name]
        try:
            proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                                  encoding="utf-8", errors="replace", timeout=420)
            output += proc.stdout + proc.stderr
            code = max(code, proc.returncode)
        except subprocess.TimeoutExpired:
            output += f"{exe} TIMEOUT"
            code = 124
        match = re.search(r"Total:\s*(\d+),", output)
        if match:
            total += int(match.group(1))
    (LOGDIR / f"{log_name}.log").write_text(output, encoding="utf-8")
    return code, output, time.monotonic() - started, total


def reds(output: str) -> set[str]:
    return {full.rsplit(".", 1)[-1] for full in FAIL_RE.findall(output)}


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        raw = handle.read()
    newline = "\r\n" if "\r\n" in raw else "\n"
    return raw.replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {path: read(path) for _, path, _, _, _ in MUTATIONS}
    for label, path, anchor, replacement, _ in MUTATIONS:
        hits = originals[path][0].count(anchor)
        if hits != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={hits} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    started = time.monotonic()
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, build_out, build_s = build()
                if code != 0:
                    rows.append((label, expected, None, "BUILD-FAIL", build_s, 0.0))
                    print(f"{label} BUILD-FAIL\n{build_out[-1000:]}")
                    continue
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1206_{label}_scope")
                actual = reds(output)
                verdict = "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict, build_s, run_s))
                print(f"{label} build={build_s:.1f}s run={run_s:.1f}s total={total} "
                      f"actual={sorted(actual)} expected={sorted(expected)}", flush=True)
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, _restore_out, restore_build_s = build()
    restore_run_code, output, restore_run_s, baseline_total = run_one(fast=False, log_name="mut1206_RESTORE_full")
    baseline_reds = reds(output)
    restore_ok = restore_code == 0 and restore_run_code == 0 and not baseline_reds
    print(f"RESTORE build={restore_code} run={restore_run_code} baseline_ok={restore_ok} "
          f"build_s={restore_build_s:.1f}s run_s={restore_run_s:.1f}s "
          f"total={baseline_total} reds={sorted(baseline_reds)}", flush=True)
    if not restore_ok:
        print(output[-800:])

    ok = restore_ok
    for label, expected, actual, verdict, build_s, run_s in rows:
        if verdict == "BUILD-FAIL":
            ok = False
            print(f"{label}: BUILD-FAIL")
            continue
        missed = expected - actual
        extra = actual - expected
        good = verdict == "RED" and not missed and not extra
        ok &= good
        print(f"{label} {verdict} missed={sorted(missed)} extra={sorted(extra)} "
              f"elapsed={build_s + run_s:.1f}s {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"TOTAL elapsed={time.monotonic() - started:.1f}s")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
