r"""§1100 变异：session/new·resume 的 closed 竞态复核与 session/new 的 assertOpen 后置检查。

判据：Dsh.Acp.Tests 652 条中本刀新增的 §1100 判据（AcpBridgeClosedRaceTests 6 条）。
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
        652,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def t(target: str, name: str, method: str) -> str:
    return f"{name}.{method}"


VERIFY = "AcpBridgeClosedRaceTests"
NEW_CLOSED = t("acp", VERIFY, "NewClosedDuringCreateClosesSessionAndReportsConnectionClosed")
NEW_CLOSED_CLOSE_FAIL = t("acp", VERIFY, "NewClosedDuringCreateReportsCloseFlushFailureOverConnectionClosed")
RESUME_CLOSED = t("acp", VERIFY, "ResumeClosedDuringResumeClosesRestoredSessionAndReportsConnectionClosed")
NEW_DISCOVERY = t("acp", VERIFY, "NewDisposedDuringOptionDiscoveryRejectsAsDisposedBeforeFlush")
NEW_FLUSH = t("acp", VERIFY, "NewDisposedDuringFlushClosesSessionAsActivationFailure")
HOST = t("acp", VERIFY, "HostDisposalDuringNewSessionReportsConnectionClosed")

NEW_BLOCK = """            // §1100：上游 index.ts:224-227 在 AcpSession.create 返回后复核 closed：
            // 建会话途中桥已卸载时先 `record.close('connection closed during session/new')`
            // （取消在途/等退场/flush/释放句柄），再报同文 internalError，不写入桥表。
            if (isBridgeDisposed?.Invoke() == true)
            {
                try
                {
                    if (owned is not null && owned.IsLifecycleBound)
                    {
                        await owned.CloseAsync("connection closed during session/new")
                            .ConfigureAwait(false);
                    }
                }
                finally
                {
                    registry.RollbackNew(sessionId);
                    cancellations.RetireSessionSlot(sessionId);
                    await DisposeOwnedAsync(ownedSessions, sessionId).ConfigureAwait(false);
                }

                throw AcpProtocolError.Internal("connection closed during session/new");
            }

"""

RESUME_BLOCK = """                // §1100：上游 index.ts:281-284 在 AcpSession.resume（与 cwd 复核）之后复核 closed：
                // 恢复途中桥已卸载时先 `record.close('connection closed during session/resume')`
                // 再报同文 internalError（resume 成功路径上游不另做 assertOpen 后置检查）。
                if (isBridgeDisposed?.Invoke() == true)
                {
                    try
                    {
                        if (ownedResume is not null && ownedResume.IsLifecycleBound)
                        {
                            await ownedResume.CloseAsync("connection closed during session/resume")
                                .ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        registry.EndResume(sessionId, activated: false);
                        await DisposeOwnedAsync(ownedSessions, sessionId).ConfigureAwait(false);
                    }

                    throw AcpProtocolError.Internal("connection closed during session/resume");
                }

"""

MUTATIONS = [
    (
        "M1100-A",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        NEW_BLOCK,
        "",
        {NEW_CLOSED, HOST},
    ),
    (
        "M1100-B",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        RESUME_BLOCK,
        "",
        {RESUME_CLOSED},
    ),
    (
        "M1100-C",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        RESUME_BLOCK,
        """                if (isBridgeDisposed?.Invoke() == true)
                {
                    registry.EndResume(sessionId, activated: false);
                    try
                    {
                        if (ownedResume is not null && ownedResume.IsLifecycleBound)
                        {
                            await ownedResume.CloseAsync("connection closed during session/resume")
                                .ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        await DisposeOwnedAsync(ownedSessions, sessionId).ConfigureAwait(false);
                    }

                    throw AcpProtocolError.Internal("connection closed during session/resume");
                }

""",
        {RESUME_CLOSED},
    ),
    (
        "M1100-D",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        """                throw AcpProtocolError.Internal("connection closed during session/new");
""",
        """                throw AcpProtocolError.Internal("connection closed during session");
""",
        {NEW_CLOSED, HOST},
    ),
    (
        "M1100-E",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        """                AssertBridgeOpen();
                // §1097：上游 session/new 返回前""",
        """                // §1097：上游 session/new 返回前""",
        {NEW_DISCOVERY},
    ),
    (
        "M1100-F",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        """                AssertBridgeOpen();
            }
            catch
            {""",
        """            }
            catch
            {""",
        {NEW_FLUSH},
    ),
    (
        "M1100-G",
        "acp",
        SRC_ACP / "AcpBridgeHost.cs",
        """                outputTail, () => _lifecycle.IsDisposed);
        }
        else""",
        """                outputTail);
        }
        else""",
        {HOST},
    ),
    (
        "M1100-H",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        """                    if (owned is not null && owned.IsLifecycleBound)
                    {
                        await owned.CloseAsync("connection closed during session/new")
                            .ConfigureAwait(false);
                    }""",
        """                    if (owned is not null && owned.IsLifecycleBound)
                    {
                        try
                        {
                            await owned.CloseAsync("connection closed during session/new")
                                .ConfigureAwait(false);
                        }
                        catch
                        {
                        }
                    }""",
        {NEW_CLOSED_CLOSE_FAIL},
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
                (LOGDIR / f"mut1100_{label}.log").write_text(output, encoding="utf-8")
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
