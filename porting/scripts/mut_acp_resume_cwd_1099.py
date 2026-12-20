r"""§1099 变异：session/resume 恢复出的会话头 cwd 复核 + mismatch close 编排。

判据：Dsh.Acp.Tests 646 条中本刀新增的 §1099 判据（AcpResumeCwdVerificationTests 2 条）。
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
        646,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def t(target: str, name: str, method: str) -> str:
    return f"{name}.{method}"


VERIFY = "AcpResumeCwdVerificationTests"
MISMATCH = t("acp", VERIFY, "ResumeCwdMismatchClosesRestoredRecordAndRejects")
MISMATCH_CLOSE_FAIL = t("acp", VERIFY, "ResumeCwdMismatchReportsCloseFlushFailureOverMismatch")

BLOCK_ANCHOR = """                // §1099：上游 index.ts:274-279 在恢复出的代理上复核 session.header.cwd 与请求 cwd
                // 同一目录（入口门只校验持久化头，工厂正常恢复同一头时不触发——上游标 v8 ignore）。
                if (ownedResume is not null
                    && !AcpWorkspaceIdentity.SameDirectory(
                        ownedResume.Agent.Session.Header.Cwd,
                        resumeCwd,
                        realPath ?? Path.GetFullPath))
                {
                    try
                    {
                        if (ownedResume.IsLifecycleBound)
                        {
                            await ownedResume.CloseAsync("session/resume cwd mismatch")
                                .ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        registry.EndResume(sessionId, activated: false);
                        await DisposeOwnedAsync(ownedSessions, sessionId).ConfigureAwait(false);
                    }

                    throw AcpProtocolError.InvalidParams($"session cwd does not match: {resumeCwd}");
                }

"""

CLOSE_ANCHOR = """                    try
                    {
                        if (ownedResume.IsLifecycleBound)
                        {
                            await ownedResume.CloseAsync("session/resume cwd mismatch")
                                .ConfigureAwait(false);
                        }
                    }
"""

MUTATIONS = [
    (
        "M1099-A",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        BLOCK_ANCHOR,
        "",
        {MISMATCH, MISMATCH_CLOSE_FAIL},
    ),
    (
        "M1099-B",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        CLOSE_ANCHOR,
        """                    try
                    {
                    }
""",
        {MISMATCH, MISMATCH_CLOSE_FAIL},
    ),
    (
        "M1099-C",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        CLOSE_ANCHOR,
        """                    registry.EndResume(sessionId, activated: false);
""" + CLOSE_ANCHOR,
        {MISMATCH, MISMATCH_CLOSE_FAIL},
    ),
    (
        "M1099-D",
        "acp",
        SRC_ACP / "AcpBridgeHandlers.cs",
        """                    throw AcpProtocolError.InvalidParams($"session cwd does not match: {resumeCwd}");
""",
        """                    throw AcpProtocolError.InvalidParams("session cwd does not match");
""",
        {MISMATCH},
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
                (LOGDIR / f"mut1099_{label}.log").write_text(output, encoding="utf-8")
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
