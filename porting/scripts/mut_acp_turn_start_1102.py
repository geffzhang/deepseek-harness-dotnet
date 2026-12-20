r"""§1102 变异：turn/start 重试回合重关联（ObserveTurnStart + OnSessionEvent 接线）。

判据：Dsh.Acp.Tests 664 条中本刀新增的 §1102 判据（AcpClaimedTurnRegistryTests 3 条、
AcpSessionTests 2 条）与受所有权门影响的既有会话事件判据。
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
        664,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def t(name: str, method: str) -> str:
    return f"{name}.{method}"


REGISTRY = "AcpClaimedTurnRegistryTests"
SESSION = "AcpSessionTests"

RETRY = t(REGISTRY, "ARetryTurnStartAdoptsTheTurnAndClearsTheOldEndReason")
BEFORE_CLAIM = t(REGISTRY, "ATurnStartBeforeClaimIsNotAdopted")
AFTER_TAKE = t(REGISTRY, "ATurnStartAfterTakeCannotClaimTheNextPrompt")
SESSION_RETRY = t(SESSION, "RetryTurnStartAdoptsTheClaimAndDropsTheOldEndReason")
SESSION_FOREIGN = t(SESSION, "TurnStartBeforeClaimOrFromForeignSessionIsIgnored")
SESSION_EVENTS = t(SESSION, "EventCallbacksRouteProjectionClaimsErrorsAndStatusThroughBoundLifecycle")
SESSION_TOOL = t(SESSION, "SessionEventToolCallRoutesThroughBoundOutputTail")

CLAIM_GUARD = """            if (!entry.Claimed)
            {
                return false;
            }

            entry.Turn = turn;
"""

TURN_AND_CLEAR = """            entry.Turn = turn;
            entry.EndReason = null;
            return true;
        }
    }

    /// <summary>观察一次回合终点；只有回合号与 claim 相同才记下终局。</summary>
"""

RETURN_ADOPTED = """            entry.EndReason = null;
            return true;
        }
    }

    /// <summary>观察一次回合终点；只有回合号与 claim 相同才记下终局。</summary>
"""

SESSION_WIRING = """        if (@event is TurnStartEvent turnStart)
        {
            lifecycle.ClaimedTurns.ObserveTurnStart(SessionId, turnStart.Turn);
        }
"""

OWNERSHIP_GATE = """        if (!OwnsSession(session))
        {
            return;
        }

        var lifecycle = RequireLifecycle();
"""

MUTATIONS = [
    (
        "M1102-A",
        SRC_ACP / "AcpClaimedTurnRegistry.cs",
        CLAIM_GUARD,
        "            entry.Turn = turn;\n",
        {BEFORE_CLAIM, AFTER_TAKE},
    ),
    (
        "M1102-B",
        SRC_ACP / "AcpClaimedTurnRegistry.cs",
        TURN_AND_CLEAR,
        """            entry.Turn = turn;
            return true;
        }
    }

    /// <summary>观察一次回合终点；只有回合号与 claim 相同才记下终局。</summary>
""",
        {RETRY, SESSION_RETRY},
    ),
    (
        "M1102-C",
        SRC_ACP / "AcpClaimedTurnRegistry.cs",
        CLAIM_GUARD,
        """            if (!entry.Claimed)
            {
                return false;
            }

""",
        {RETRY, SESSION_RETRY},
    ),
    (
        "M1102-D",
        SRC_ACP / "AcpClaimedTurnRegistry.cs",
        RETURN_ADOPTED,
        """            entry.EndReason = null;
            return false;
        }
    }

    /// <summary>观察一次回合终点；只有回合号与 claim 相同才记下终局。</summary>
""",
        {RETRY},
    ),
    (
        "M1102-E",
        SRC_ACP / "AcpSession.cs",
        SESSION_WIRING,
        "",
        {SESSION_RETRY},
    ),
    (
        "M1102-F",
        SRC_ACP / "AcpSession.cs",
        "            lifecycle.ClaimedTurns.ObserveTurnStart(SessionId, turnStart.Turn);\n",
        "            lifecycle.ClaimedTurns.ObserveTurnStart(SessionId, unchecked(turnStart.Turn + 1));\n",
        {SESSION_RETRY},
    ),
    (
        "M1102-G",
        SRC_ACP / "AcpSession.cs",
        OWNERSHIP_GATE,
        "        var lifecycle = RequireLifecycle();\n",
        {SESSION_EVENTS, SESSION_TOOL, SESSION_FOREIGN},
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
                (LOGDIR / f"mut1102_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("acp", output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_ok = True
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
    restore_ok &= baseline_ok

    ok = restore_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(f"{label}: {verdict} missed={sorted(expected-actual)} extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
