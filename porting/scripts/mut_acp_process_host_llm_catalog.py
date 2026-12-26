r"""§1091 定向变异：宿主 `llm` 目录回退（`AcpProcessHost` 与 `AcpModelCatalog.FromLlmRuntime`）。

判据：Dsh.Acp.Tests 612 条中 3 条 §1091 判据：

  T_FALLBACK  AcpProcessHostTests.ContextLlmCatalogSeedsSessionNewConfigOptionsWithoutExplicitCatalog
  T_EXPLICIT  AcpProcessHostTests.ExplicitModelCatalogStillWinsOverContextLlmFallback
  T_EMPTY     AcpProcessHostTests.EmptyContextLlmCatalogDoesNotBreakSessionNewConfigOptions

  M1091-A   去掉宿主 llm 回退（只用 options.ModelCatalog）→ 有 llm 目录也不生效。
  M1091-B   去掉空壳 LlmRuntime 门（无 provider 也回退）→ 空目录使 session/new 失败（含 CliHost 3 条）。
  M1091-C   回退覆盖显式 ModelCatalog → 显式优先被反转。
  M1091-D   FromLlmRuntime 的 ListModels 传错 provider → 目录模型组退化成只含当前值。
  M1091-E   FromLlmRuntime 的 ResolveCallConfig 传错 provider → 首次路由解析失败。

用法：python porting/scripts/mut_acp_process_host_llm_catalog.py [M1091-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
HOST = REPO / "src/Dsh.Acp/AcpProcessHost.cs"
CONTROL = REPO / "src/Dsh.Acp/AcpModelControl.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")
EXE = (
    Path(ARTIFACTS) / "bin/Dsh.Acp.Tests/debug/Dsh.Acp.Tests.exe"
    if ARTIFACTS
    else REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
)

T_FALLBACK = "AcpProcessHostTests.ContextLlmCatalogSeedsSessionNewConfigOptionsWithoutExplicitCatalog"
T_EXPLICIT = "AcpProcessHostTests.ExplicitModelCatalogStillWinsOverContextLlmFallback"
T_EMPTY = "AcpProcessHostTests.EmptyContextLlmCatalogDoesNotBreakSessionNewConfigOptions"
CLI_CLOSE = "AcpCliHostTests.CliHostSessionCloseDisposesTheOwnedAgent"
CLI_MCP = "AcpCliHostTests.CliHostSessionNewMountsDeclaredMcpServerInsideAgentSetup"
CLI_NEW = "AcpCliHostTests.CliHostSessionNewCreatesAgentThroughTheRealFactory"

FALLBACK = """        var modelCatalog = options.ModelCatalog
            ?? (llmService is { } llm && llm.ListProviders().Count > 0
                ? AcpModelCatalog.FromLlmRuntime(llm)
                : null);
"""
FALLBACK_OFF = """        var modelCatalog = options.ModelCatalog;  // 变异 M1091-A
"""
FALLBACK_ANY_PROVIDER = """        var modelCatalog = options.ModelCatalog
            ?? (llmService is { } llm
                ? AcpModelCatalog.FromLlmRuntime(llm)
                : null);  // 变异 M1091-B
"""
FALLBACK_OVER_EXPLICIT = """        var modelCatalog = llmService is { } llm
            && llm.ListProviders().Count > 0
            ? AcpModelCatalog.FromLlmRuntime(llm)
            : options.ModelCatalog;  // 变异 M1091-C
"""

# 账本记载的历史偶发抖动（非本脚本同因项）：按用户要求补登进 expected，
# 并作为可缺席项不参与“必中”判定，避免无抖动轮因 missed 误判。
FLAKY = {
    "AcpBridgeHostTests.T414DisposalCancelsOwnPromptBeforeAwaitingDescendantDrain",
}

MUTATIONS = [
    ("M1091-A", HOST, FALLBACK, FALLBACK_OFF, {T_FALLBACK}),
    ("M1091-B", HOST, FALLBACK, FALLBACK_ANY_PROVIDER, {T_EMPTY, CLI_CLOSE, CLI_MCP, CLI_NEW}),
    ("M1091-C", HOST, FALLBACK, FALLBACK_OVER_EXPLICIT, {T_EXPLICIT}),
    (
        "M1091-D",
        CONTROL,
        "            provider => new ValueTask<IReadOnlyList<LlmModelInfo>>(llm.ListModelsAsync(provider)),\n",
        '            provider => new ValueTask<IReadOnlyList<LlmModelInfo>>(llm.ListModelsAsync("missing")),  // 变异 M1091-D\n',
        {T_FALLBACK} | FLAKY,
    ),
    (
        "M1091-E",
        CONTROL,
        "                Provider = requested.Provider,\n",
        '                Provider = "missing",  // 变异 M1091-E\n',
        {T_FALLBACK},
    ),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def build() -> tuple[int, str]:
    cmd = ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(
        cmd,
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    result = set()
    for full in FAIL_RE.findall(output):
        prefix = "Dsh.Acp.Tests."
        name = full[len(prefix):] if full.startswith(prefix) else full
        result.add(name)
    return result


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    newline = "\r\n" if "\r\n" in text else "\n"
    return text.replace("\r\n", "\n"), newline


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
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1091_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"Total:\s*706\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(restore_output[-800:])

    ok = baseline_ok
    for label, expected, actual, verdict in rows:
        required = expected - FLAKY
        missed = required - actual
        extra = actual - expected
        good = verdict == "RED" and not missed and not extra
        ok &= good
        print(f"{label}: {verdict} missed={sorted(missed)} extra={sorted(extra)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={baseline_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
