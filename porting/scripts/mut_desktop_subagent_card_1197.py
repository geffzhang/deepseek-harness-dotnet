r"""§1197 N037 原生设置卡片加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.Desktop.Host.Tests.DesktopSubagentCardTests 与
Dsh.Desktop.Tests.DesktopSubagentSettingsCardViewTests），
仅 RESTORE 跑两个目标测试 exe 全量（214 + 53）作为无隐藏 collateral 兜底。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
HOST_PROJECT = REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj"
UI_PROJECT = REPO / "test/Dsh.Desktop.Tests/Dsh.Desktop.Tests.csproj"
HOST_EXE = REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0/Dsh.Desktop.Host.Tests.exe"
UI_EXE = REPO / "test/Dsh.Desktop.Tests/bin/Debug/net11.0/Dsh.Desktop.Tests.exe"
LIMITS = REPO / "src/Dsh.Desktop.Host/DesktopSubagentLimitsCard.cs"
MODELS = REPO / "src/Dsh.Desktop.Host/DesktopSubagentModelSelectionCard.cs"
WINDOW = REPO / "src/Dsh.Desktop/MainWindow.axaml.cs"

HOST_CLASSES = ["Dsh.Desktop.Host.Tests.DesktopSubagentCardTests"]
UI_CLASSES = ["Dsh.Desktop.Tests.DesktopSubagentSettingsCardViewTests"]

MUTATIONS = [
    (
        "M1197-A", LIMITS,
        "        if (text.Length == 0 || text == \"-0\" || text == \"+0\")",
        "        if (text.Length == 0 || false)",
        {"H:T3147LimitsDraftRejectsInvalidSafeIntegers",
         "U:T3169EditsLimitsThroughUiAndShowsValidationError"},
    ),
    (
        "M1197-B", LIMITS,
        """                plan[field] = field == MaxDepthField
                    ? SubagentLimitsSettings.DefaultMaxDepth
                    : SubagentLimitsSettings.DefaultMaxActiveSubagents;""",
        """                plan[field] = field == MaxDepthField
                    ? Accepted.MaxDepth
                    : Accepted.MaxActiveSubagents;""",
        {"H:T3149LimitsEditAndResetFieldAreIndependent",
         "U:T3170ResetLimitsThroughUiRestoresDefaultsAndStagesClear"},
    ),
    (
        "M1197-C", MODELS,
        "        _draftEnabled ??= Accepted.Enabled;",
        "        _draftEnabled = Accepted.Enabled;",
        {"H:T3159ToggleEnabledAndToggleModelStageDraftAndSave",
         "U:T3171ToggleModelSelectionAndCandidateThroughUiSavesCard"},
    ),
    (
        "M1197-D", MODELS,
        "        foreach (var route in storedByKey.Values)",
        "        foreach (var route in Array.Empty<AllowedSubagentModel>())",
        {"H:T3157CandidatesMergeLiveCatalogAndRetainStaleStoredRoutes",
         "H:T3162ModelSelectionDiscardClearsDraftAndConflict"},
    ),
    (
        "M1197-E", WINDOW,
        "            _settingsCard.Card.Save();",
        "            // _settingsCard.Card.Save();",
        {"U:T3169EditsLimitsThroughUiAndShowsValidationError",
         "U:T3170ResetLimitsThroughUiRestoresDefaultsAndStagesClear",
         "U:T3171ToggleModelSelectionAndCandidateThroughUiSavesCard"},
    ),
]

FAIL_RE = {
    "H": re.compile(r"^\s+(Dsh\.Desktop\.Host\.Tests\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M),
    "U": re.compile(r"^\s+(Dsh\.Desktop\.Tests\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M),
}


def build() -> tuple[int, str, float]:
    started = time.monotonic()
    outs = []
    code = 0
    for project in (HOST_PROJECT, UI_PROJECT):
        cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore",
               "-nodeReuse:false", "-p:UseSharedCompilation=false"]
        proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                              encoding="utf-8", errors="replace", timeout=600)
        code |= proc.returncode
        outs.append(proc.stdout + proc.stderr)
    return code, "\n".join(outs), time.monotonic() - started


def run_one(kind: str, fast: bool, log_name: str) -> tuple[int, str, float]:
    exe = HOST_EXE if kind == "H" else UI_EXE
    classes = HOST_CLASSES if kind == "H" else UI_CLASSES
    cmd = [str(exe)]
    if fast:
        for name in classes:
            cmd += ["-class", name]
    started = time.monotonic()
    output = ""
    for attempt in range(2):
        try:
            proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                                  encoding="utf-8", errors="replace", timeout=420)
            output = proc.stdout + proc.stderr
            break
        except subprocess.TimeoutExpired:
            if attempt == 1:
                raise
            output = "TIMEOUT-RETRY"
    (LOGDIR / f"{log_name}.log").write_text(output, encoding="utf-8")
    return proc.returncode, output, time.monotonic() - started


def run(fast: bool, log_name: str) -> tuple[int, str, float, dict[str, int | None]]:
    code = 0
    outs = []
    elapsed = 0.0
    totals = {}
    for kind in ("H", "U"):
        rc, out, duration = run_one(kind, fast, f"{log_name}_{kind}")
        code |= rc
        outs.append(out)
        elapsed += duration
        m = re.search(r"Total:\s*(\d+),", out)
        totals[kind] = int(m.group(1)) if m else None
    return code, "\n".join(outs), elapsed, totals


def reds(output: str) -> set[str]:
    result = set()
    for kind, pattern in FAIL_RE.items():
        for full in pattern.findall(output):
            result.add(kind + ":" + full.rsplit(".", 1)[-1])
    return result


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
                code, out, build_s = build()
                if code != 0:
                    rows.append((label, expected, None, "BUILD-FAIL", build_s, 0.0))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output, run_s, totals = run(fast=True, log_name=f"mut1197_{label}_scope")
                actual = reds(output)
                verdict = "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict, build_s, run_s))
                print(f"{label} build={build_s:.1f}s run={run_s:.1f}s totals={totals} "
                      f"actual={sorted(actual)} expected={sorted(expected)}", flush=True)
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out, restore_build_s = build()
    restore_run_code, output, restore_run_s, totals = run(fast=False, log_name="mut1197_RESTORE_full")
    baseline_total = totals
    baseline_reds = reds(output)
    restore_ok = restore_code == 0 and restore_run_code == 0 and not baseline_reds
    print(f"RESTORE build={restore_code} run={restore_run_code} baseline_ok={restore_ok} "
          f"build_s={restore_build_s:.1f}s run_s={restore_run_s:.1f}s "
          f"totals={baseline_total} reds={sorted(baseline_reds)}", flush=True)
    if not restore_ok:
        print(restore_out[-800:])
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
