r"""§1096 变异：AcpAgentCreator/Resumer 工厂接缝的 signal（请求取消）透传。

判据：Dsh.Acp.Tests 639 条中本刀新增的 §1096 判据（AcpSessionTests 4 条、
AcpResumeEndToEndTests 1 条、AcpCliHostTests 2 条）与既有创建/恢复判据。
按用户口径只实跑本脚本必要子集，其余既有脚本未跑单列。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SRC_ACP = REPO / "src/Dsh.Acp"
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")

TARGETS = {
    "acp": (
        REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj",
        "Dsh.Acp.Tests",
        639,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def t(target: str, name: str, method: str) -> str:
    return f"{name}.{method}"


SESSION = "AcpSessionTests"
RESUME = "AcpResumeEndToEndTests"
CLI = "AcpCliHostTests"

CREATE_PRECANCEL = t("acp", SESSION, "CreateForwardsPreCancelledRequestTokenToAgentCreationSignal")
CREATE_INFLIGHT = t("acp", SESSION, "CreateAbortsInFlightSetupWhenRequestTokenCancels")
NEW_CREATOR_TOKEN = t("acp", SESSION, "NewForwardsTheRequestTokenToAgentCreator")
RESUME_RESUMER_TOKEN = t("acp", SESSION, "ResumeForwardsTheRequestTokenToAgentResumer")
RESUME_PRECANCEL = t("acp", RESUME, "ResumeForwardsPreCancelledRequestTokenToAgentResumeSignal")
WIRE_CREATE_TOKEN = t("acp", CLI, "WireFactoryCreatorForwardsRequestTokenToRealAgentCreation")
WIRE_RESUME_TOKEN = t("acp", CLI, "WireFactoryResumerForwardsRequestTokenToRealAgentResume")

BOTH_SIGNAL = {
    CREATE_PRECANCEL,
    CREATE_INFLIGHT,
    RESUME_PRECANCEL,
    WIRE_CREATE_TOKEN,
    WIRE_RESUME_TOKEN,
}

MUTATIONS = [
    (
        "M1096-A",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        """                    owned = await agentCreator(
                        sessionId, cwd, agentOptions, mcpServers, control?.SelectionRef, cancellationToken)
                        .ConfigureAwait(false);""",
        """                    owned = await agentCreator(
                        sessionId, cwd, agentOptions, mcpServers, control?.SelectionRef, default)
                        .ConfigureAwait(false);""",
        {NEW_CREATOR_TOKEN},
    ),
    (
        "M1096-B",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        """                        ownedResume = await agentResumer(
                            sessionId, resumeCwd, agentOptions, mcpServers, control?.SelectionRef,
                            cancellationToken)
                            .ConfigureAwait(false);""",
        """                        ownedResume = await agentResumer(
                            sessionId, resumeCwd, agentOptions, mcpServers, control?.SelectionRef,
                            default)
                            .ConfigureAwait(false);""",
        {RESUME_RESUMER_TOKEN},
    ),
    (
        "M1096-C",
        "acp",
        SRC_ACP / "AcpSession.cs",
        """                AgentOptions = agentOptions,
                Signal = requestSignal.Signal,
                Setup = ComposeSetup(agentOptions, mcpServers, cwd, mcpPlugin, selection),""",
        """                AgentOptions = agentOptions,
                Setup = ComposeSetup(agentOptions, mcpServers, cwd, mcpPlugin, selection),""",
        {CREATE_PRECANCEL, CREATE_INFLIGHT, WIRE_CREATE_TOKEN},
    ),
    (
        "M1096-D",
        "acp",
        SRC_ACP / "AcpSession.cs",
        """                AgentOptions = agentOptions,
                Signal = requestSignal.Signal,
                Setup = ComposeSetup(
                    agentOptions, mcpServers, cwd, mcpPlugin, selection, restoreSelectionFromSession: true),""",
        """                AgentOptions = agentOptions,
                Setup = ComposeSetup(
                    agentOptions, mcpServers, cwd, mcpPlugin, selection, restoreSelectionFromSession: true),""",
        {RESUME_PRECANCEL, WIRE_RESUME_TOKEN},
    ),
    (
        "M1096-E",
        "acp",
        SRC_ACP / "AcpCliHost.cs",
        """                await AcpSession.CreateAsync(
                    ctx, agents, sessionId, cwd, agentOptions, mcpServers, mcpPlugin, selection, cancellationToken)
                    .ConfigureAwait(false)),""",
        """                await AcpSession.CreateAsync(
                    ctx, agents, sessionId, cwd, agentOptions, mcpServers, mcpPlugin, selection, default)
                    .ConfigureAwait(false)),""",
        {WIRE_CREATE_TOKEN},
    ),
    (
        "M1096-F",
        "acp",
        SRC_ACP / "AcpCliHost.cs",
        """                await AcpSession.ResumeAsync(
                    ctx, agents, sessionId, cwd, agentOptions, mcpServers, mcpPlugin, selection, cancellationToken)
                    .ConfigureAwait(false)),""",
        """                await AcpSession.ResumeAsync(
                    ctx, agents, sessionId, cwd, agentOptions, mcpServers, mcpPlugin, selection, default)
                    .ConfigureAwait(false)),""",
        {WIRE_RESUME_TOKEN},
    ),
    (
        "M1096-G",
        "acp",
        SRC_ACP / "AcpSession.cs",
        """            _registration = cancellationToken.CanBeCanceled
                ? cancellationToken.Register(
                    static state =>
                    {
                        var (controller, token) = ((AbortController Controller, CancellationToken Token))state!;
                        controller.Abort(new OperationCanceledException(token));
                    },
                    (_controller, cancellationToken))
                : default;""",
        """            _registration = default;""",
        BOTH_SIGNAL,
    ),
    (
        "M1096-H",
        "acp",
        SRC_ACP / "AcpSession.cs",
        """                        controller.Abort(new OperationCanceledException(token));""",
        """                        controller.Abort(new InvalidOperationException($"request aborted: {token}"));""",
        BOTH_SIGNAL,
    ),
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
            encoding="utf-8", errors="replace", timeout=180,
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


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {p: read(p) for p in {entry[2] for entry in MUTATIONS}}
    for label, _, src, anchor, replacement, _ in MUTATIONS:
        if originals[src][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[src][0].count(anchor)} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, target, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build(target)
                if code != 0:
                    rows.append((label, target, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run(target)
                (LOGDIR / f"mut1096_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(target, output)
                rows.append((label, target, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_ok = True
    touched_targets = sorted({entry[1] for entry in MUTATIONS})
    for target in touched_targets:
        restore_code, restore_out = build(target)
        run_code, output = run(target) if restore_code == 0 else (1, "")
        _, name, total = TARGETS[target]
        baseline_ok = (
            restore_code == 0
            and run_code == 0
            and not reds(target, output)
            and f"Total: {total}," in output
        )
        print(f"RESTORE {target} build={restore_code} run={run_code} baseline_ok={baseline_ok}")
        if not baseline_ok:
            print(restore_out[-800:])
            print(output[-800:])
        restore_ok &= baseline_ok

    ok = restore_ok
    for label, _, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(f"{label}: {verdict} missed={sorted(expected-actual)} extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
