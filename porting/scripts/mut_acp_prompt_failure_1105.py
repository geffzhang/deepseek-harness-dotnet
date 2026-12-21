r"""§1105 变异：prompt admissionFailure 兜底、协议错误原样透传与失败清 pending。

判据：Dsh.Acp.Tests 684 条中本刀新增的 6 条（AcpPromptFailureTests）。
按用户口径只实跑本脚本必要子集，其余既有 ACP 脚本未跑单列。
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
        684,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def t(name: str, method: str) -> str:
    return f"{name}.{method}"


SUITE = "AcpPromptFailureTests"

WRAPPED = t(SUITE, "TExecutorFailureIsWrappedAsPromptWasNotQueued")
SLOT = t(SUITE, "TExecutorFailureFreesThePromptSlot")
PROTOCOL = t(SUITE, "TProtocolErrorPassesThroughUnwrapped")
CONTENT = t(SUITE, "TContentFailureKeepsItsInvalidParamsMapping")
DROPS = t(SUITE, "TFailedPromptDropsThePendingSelection")
NO_REPIN = t(SUITE, "TClaimAfterFailureDoesNotRepinTheStaleSelection")

SESSION = SRC_ACP / "AcpSession.cs"

GENERIC_TEXT = '                    $"prompt was not queued: {Dsh.Ai.HarnessErrors.RenderChain(error)}");'

GENERIC_CLEAR = """                // 免得下一次 claim 把旧选择重钉到新回合（上游 followup catch 的 pendingSelections.delete）。
                lifecycle.PendingSelections.Clear(sessionId);
                throw AcpProtocolError.Internal(
                    $"prompt was not queued: {Dsh.Ai.HarnessErrors.RenderChain(error)}");"""

REQUEST_CATCH = """            catch (AcpRequestException)
            {
                // §1105：上游 `if (admissionFailure instanceof RequestError) throw admissionFailure`——
                // 已经是协议面的错误（含 §1103 的 agent 身份门）原样透传，不二次包装。
                lifecycle.PendingSelections.Clear(sessionId);
                throw;
            }
"""

CONTENT_INVALID = """            catch (AcpContentException error) when (error.Kind == AcpContentFailureKind.Invalid)
            {
                // §1105：上游 admissionFailure 的 AcpContentError 映射之前先丢未认领快照。
                lifecycle.PendingSelections.Clear(sessionId);
                throw AcpProtocolError.InvalidParams(error.Message);
            }
"""

GENERIC_CATCH = """            catch (Exception error)
            {
                // §1105：上游 admissionFailure 兜底 `internalError('prompt was not queued: ' +
                // errorChain(error))`；followup 同步失败同因。清掉本 prompt 准入期暂存的快照，
                // 免得下一次 claim 把旧选择重钉到新回合（上游 followup catch 的 pendingSelections.delete）。
                lifecycle.PendingSelections.Clear(sessionId);
                throw AcpProtocolError.Internal(
                    $"prompt was not queued: {Dsh.Ai.HarnessErrors.RenderChain(error)}");
            }
"""

MUTATIONS = [
    (
        "M1105-A",
        SESSION,
        GENERIC_TEXT,
        '                    $"{Dsh.Ai.HarnessErrors.RenderChain(error)}");',
        {WRAPPED},
    ),
    (
        "M1105-B",
        SESSION,
        GENERIC_CLEAR,
        """                // 免得下一次 claim 把旧选择重钉到新回合（上游 followup catch 的 pendingSelections.delete）。
                throw AcpProtocolError.Internal(
                    $"prompt was not queued: {Dsh.Ai.HarnessErrors.RenderChain(error)}");""",
        {DROPS},
    ),
    (
        "M1105-C",
        SESSION,
        REQUEST_CATCH,
        "",
        {PROTOCOL, "AcpSessionTests.PromptAfterAdmissionRejectsAgentRetiredDuringStorage"},
    ),
    (
        "M1105-D",
        SESSION,
        CONTENT_INVALID,
        """            catch (AcpContentException error) when (error.Kind == AcpContentFailureKind.Invalid)
            {
                lifecycle.PendingSelections.Clear(sessionId);
                throw AcpProtocolError.Internal(error.Message);
            }
""",
        {
            CONTENT,
            "AcpBridgeHandlersTests.T321AWhitespaceOnlyPromptIsRejectedBeforeTheExecutor",
            "AcpBridgeHandlersTests.T322AnAudioBlockIsRejectedBeforeTheExecutor",
            "AcpBridgeHandlersTests.T324AnImagePromptRequiresADeclaredImageRoute",
            "AcpBridgeHandlersTests.T325AnUnadvertisedImageIsRejectedBeforePersistence",
            "AcpBridgeHandlersTests.T327AMalformedImageBatchIsRejectedBeforeAnySaveAndFreesTheSlot",
            "AcpBridgeHandlersTests.T329ACodedAttachmentPolicyFailureStaysInvalidParams",
            "AcpBridgeHandlersTests.T381ImageAdmissionAndRoutingShareOnePromptSelection",
        },
    ),
    (
        "M1105-E",
        SESSION,
        GENERIC_CATCH,
        "",
        {WRAPPED, DROPS, NO_REPIN, SLOT},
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
                code, out = build("acp")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("acp")
                (LOGDIR / f"mut1105_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("acp", output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build("acp")
    run_code, output = run("acp") if restore_code == 0 else (1, "")
    _, name, total = TARGETS["acp"]
    baseline_ok = (
        restore_code == 0
        and run_code == 0
        and not reds("acp", output)
        and f"Total: {total}," in output
    )
    print(f"RESTORE acp build={restore_code} run={run_code} baseline_ok={baseline_ok}")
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
