r"""§1202 N037 进程内 provider（fork／spawn）与本地激活链路加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.AgentLoop.Tests.InProcessSubagentProvidersTests），
仅 RESTORE 跑目标测试 exe 全量（1028）作为无隐藏 collateral 兜底。

变异设计（5 路，每路唯一锚点）：
- M1202-A：fork 不再贡献已完成回合前缀种子（T3227/T3229 应红）。
- M1202-B：本地目录条目 mode 写成 external（T3229/T3230 应红）。
- M1202-C：改路线且未显式指定 effort 时不再清除父 effort（T3233 应红）。
- M1202-D：返回引导只对 Caller 投递生效（T3238 应红）。
- M1202-E：外部启动不再拒绝进程内 provider（T3240 应红）。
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
PROVIDERS = REPO / "src/Dsh.AgentLoop/InProcessSubagentProviders.cs"
CATALOG = REPO / "src/Dsh.AgentLoop/SubagentCatalog.cs"
INPROCESS = REPO / "src/Dsh.AgentLoop/SubagentRuntime.InProcess.cs"
RUNTIME = REPO / "src/Dsh.AgentLoop/SubagentRuntime.cs"
REGISTRY = REPO / "src/Dsh.AgentLoop/SubagentProvider.cs"

CLASSES = ["Dsh.AgentLoop.Tests.InProcessSubagentProvidersTests"]

MUTATIONS = [
    (
        "M1202-A", PROVIDERS,
        "        return ValueTask.FromResult(new SubagentContinuableSpec(seed.Count > 0 ? seed : null));",
        "        return ValueTask.FromResult(new SubagentContinuableSpec(null));",
        {"T3227ForkProviderPreparesCompletedTurnPrefixOnly",
         "T3229ForkLocalActivationSeedsChildAndPublishesDescriptorCatalogAndLifecycle"},
    ),
    (
        "M1202-B", CATALOG,
        '            ["mode"] = "continuable",',
        '            ["mode"] = "external",',
        {"T3229ForkLocalActivationSeedsChildAndPublishesDescriptorCatalogAndLifecycle",
         "T3230SpawnLocalActivationStartsFreshWithParentLineageAndDepth"},
    ),
    (
        "M1202-C", INPROCESS,
        "        if (routeChanged && requested?.ReasoningEffort is null)",
        "        if (false && routeChanged && requested?.ReasoningEffort is null)",
        {"T3233ResolveChildAgentOptionsInheritsRouteAndClearsEffortOnRouteChange"},
    ),
    (
        "M1202-D", INPROCESS,
        "        if (delivery == SubagentDelivery.Caller)",
        "        if (delivery != SubagentDelivery.Caller)",
        {"T3238ReturnGuidanceAppendedOnlyForParentDeliveryWithAdjacentSendMessage"},
    ),
    (
        "M1202-E", RUNTIME,
        "        if (provider.IsInProcess)\n        {\n            throw new SubagentError(\n"
        "                $\"subagent provider \\\"{providerName}\\\" does not start external runs\",\n"
        "                \"UNSUPPORTED_CAPABILITY\");\n        }",
        "        if (false)\n        {\n            throw new SubagentError(\n"
        "                $\"subagent provider \\\"{providerName}\\\" does not start external runs\",\n"
        "                \"UNSUPPORTED_CAPABILITY\");\n        }",
        {"T3240ProviderKindRoutingRejectsMismatchedEntryPoints"},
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
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1202_{label}_scope")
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
    restore_run_code, output, restore_run_s, baseline_total = run_one(fast=False, log_name="mut1202_RESTORE_full")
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
