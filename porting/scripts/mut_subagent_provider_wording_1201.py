r"""§1201 N037 tool-subagent 模型侧措辞与委派引导分区加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.AgentLoop.Tests.SubagentProviderWordingTests），
仅 RESTORE 跑目标测试 exe 全量（1012）作为无隐藏 collateral 兜底。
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
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
WORDING = REPO / "src/Dsh.AgentLoop/SubagentProviderWording.cs"
DELEGATION = REPO / "src/Dsh.AgentLoop/SubagentDelegationTool.cs"

CLASSES = ["Dsh.AgentLoop.Tests.SubagentProviderWordingTests"]

MUTATIONS = [
    (
        "M1201-A", WORDING,
        "    public static SubagentProviderWording For(bool inheritsParentContext) => inheritsParentContext",
        "    public static SubagentProviderWording For(bool inheritsParentContext) => !inheritsParentContext && inheritsParentContext",
        {"T3215ProviderWordingMatchesUpstreamForkAndSpawnTextVerbatim",
         "T3219ForkProviderDerivesInheritedConversationWording",
         "T3220ModelSelectionDescriptionWarnsForkPrefixReuseOnlyForInheritedProviders",
         "T3224ProviderReRegistrationReDerivesWordingInsteadOfReusingStaleDescription"},
    ),
    (
        "M1201-B", WORDING,
        """        + (inheritsParentContext
            ? " Changing the route can prevent provider-side reuse of the inherited conversation prefix."
            : string.Empty);""",
        "        + string.Empty;",
        {"T3216SelectionDescriptionCoversRouteDefaultsAndPrefixReuse",
         "T3220ModelSelectionDescriptionWarnsForkPrefixReuseOnlyForInheritedProviders"},
    ),
    (
        "M1201-C", DELEGATION,
        '            ["prompt"] = StringField(wording.PromptDescription, true),',
        '            ["prompt"] = StringField("The task for the subagent.", true),',
        {"T3218SpawnProviderDerivesSelfContainedWording",
         "T3219ForkProviderDerivesInheritedConversationWording"},
    ),
    (
        "M1201-D", DELEGATION,
        "                return visible.Length > 0 && visible[0] == toolName",
        "                return visible.Length > 0",
        {"T3222GuidanceListsAllVisibleDelegationToolsInSortedOrder"},
    ),
    (
        "M1201-E", WORDING,
        """        var names = string.Join(" or ", visibleToolNames.OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => $"`{name}`"));""",
        """        var names = string.Join(" or ", visibleToolNames
            .Select(name => $"`{name}`"));""",
        {"T3217GuidanceSortsAndQuotesVisibleToolNames"},
    ),
]

FAIL_RE = re.compile(r"^\s+(Dsh\.AgentLoop\.Tests\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


def build() -> tuple[int, str, float]:
    started = time.monotonic()
    cmd = ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore",
           "-nodeReuse:false", "-p:UseSharedCompilation=false"]
    proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                          encoding="utf-8", errors="replace", timeout=600)
    return proc.returncode, proc.stdout + proc.stderr, time.monotonic() - started


def run_one(fast: bool, log_name: str) -> tuple[int, str, float, int | None]:
    cmd = [str(EXE)]
    if fast:
        for name in CLASSES:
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
    match = re.search(r"Total:\s*(\d+),", output)
    return proc.returncode, output, time.monotonic() - started, (int(match.group(1)) if match else None)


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
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1201_{label}_scope")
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

    restore_code, restore_out, restore_build_s = build()
    restore_run_code, output, restore_run_s, baseline_total = run_one(fast=False, log_name="mut1201_RESTORE_full")
    baseline_reds = reds(output)
    restore_ok = restore_code == 0 and restore_run_code == 0 and not baseline_reds
    print(f"RESTORE build={restore_code} run={restore_run_code} baseline_ok={restore_ok} "
          f"build_s={restore_build_s:.1f}s run_s={restore_run_s:.1f}s "
          f"total={baseline_total} reds={sorted(baseline_reds)}", flush=True)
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
