r"""§1057 定向变异：把已落盘请求头接进 ACP session/resume 的路由恢复。

判据：Dsh.Acp.Tests 406 条中的 AcpProcessHostTests（+3 真 wire）与
AcpSessionSelectionTests 的适配器物化档。

  M1057-A ProcessHost 不把 sessions.RequestHeader() 交给桥 → 两条有头 wire 红。
  M1057-B resume 仍吃内存快照，不读已落盘头 → 三条 wire 红。
  M1057-C 恢复规则忽略 adapterDefaults.reasoningEffort → 纯规则与有头 wire 红。
  M1057-D 无头时用内存快照而非部署默认 → 无头 wire 红。
  M1057-E resume 算出恢复路由但不写回控制器 → 两条有头 wire 与三条内存快照 collateral 同因红。

用法：python porting/scripts/mut_acp_resume_logged_header.py [M1057-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
HOST = REPO / "src/Dsh.Acp/AcpProcessHost.cs"
HANDLERS = REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs"
SELECTION = REPO / "src/Dsh.Acp/AcpSessionSelection.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

PURE_MATERIALIZED = "AcpSessionSelectionTests.DropsAnAdapterMaterializedReasoningEffort"
WIRE_LOGGED = "AcpProcessHostTests.ResumeRestoresTheRouteFromThePersistedRequestHeader"
WIRE_NO_HEADER = "AcpProcessHostTests.ResumeWithoutAPersistedHeaderIgnoresTheInMemorySelectionSnapshot"
WIRE_MATERIALIZED = "AcpProcessHostTests.ResumeDropsAnAdapterMaterializedReasoningEffortFromThePersistedHeader"
LEGACY_SAVED_347 = "AcpBridgeHandlersTests.T347ResumeRestoresAnExplicitReasoningEffort"
LEGACY_SAVED_349 = "AcpBridgeHandlersTests.T349ARestoredSelectionOverridesAFreshController"
LEGACY_SAVED_350 = "AcpBridgeHandlersTests.T350SavedSelectionsArePerSession"

# §1056 给 RequestHeader 回调加了 loggedRequestHeader: 命名参数、结尾由 ) 变 ,（后面还有 agentIdle 等）。
# 锚点收窄到当前两行，变异语义不变（桥拿不到已落盘请求头）。
HOST_HEADER = (
    "            configOptionsFactory,\n"
    "            loggedRequestHeader: options.LoggedRequestHeader\n"
    "                ?? (id => sessions.Get(new SessionId(id))?.RequestHeader()),"
)
HOST_HEADER_OFF = (
    "            configOptionsFactory,\n"
    "            loggedRequestHeader: _ => (EpochHeader?)null,"
)

RESUME_RULE = (
    "                var selection = loggedRequestHeader is null\n"
    "                    ? savedSelection\n"
    "                    : AcpSessionSelection.Restore(loggedRequestHeader(sessionId), control.Snapshot());"
)
RESUME_SAVED = "                var selection = savedSelection;"
RESUME_FALLBACK_SAVED = (
    "                var selection = loggedRequestHeader is null\n"
    "                    ? savedSelection\n"
    "                    : AcpSessionSelection.Restore(loggedRequestHeader(sessionId), savedSelection);"
)
RESUME_NO_WRITE = (
    "                var selection = loggedRequestHeader is null\n"
    "                    ? savedSelection\n"
    "                    : AcpSessionSelection.Restore(loggedRequestHeader(sessionId), control.Snapshot());\n"
    "                _ = selection;"
)

MATERIALIZED = "        var materialized = logged.AdapterDefaults?.ReasoningEffort == true;"
MATERIALIZED_OFF = "        var materialized = false;"

MUTATIONS = [
    ("M1057-A", HOST, HOST_HEADER, HOST_HEADER_OFF,
     {WIRE_LOGGED, WIRE_MATERIALIZED}),
    ("M1057-B", HANDLERS, RESUME_RULE, RESUME_SAVED,
     {WIRE_LOGGED, WIRE_NO_HEADER, WIRE_MATERIALIZED}),
    ("M1057-C", SELECTION, MATERIALIZED, MATERIALIZED_OFF,
     {PURE_MATERIALIZED, WIRE_MATERIALIZED}),
    ("M1057-D", HANDLERS, RESUME_RULE, RESUME_FALLBACK_SAVED,
     {WIRE_NO_HEADER}),
    ("M1057-E", HANDLERS,
     "                if (selection is not null) control.Selection.Current = selection;",
     "                GC.KeepAlive(selection);",
     {WIRE_LOGGED, WIRE_MATERIALIZED, LEGACY_SAVED_347, LEGACY_SAVED_349, LEGACY_SAVED_350}),
]

FAIL_RE = re.compile(r"失败\s+Dsh\.Acp\.Tests\.([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)")


def replace_once(text: str, old: str, new: str) -> str:
    if text.count(old) != 1:
        raise SystemExit(f"anchor count {text.count(old)} for {old[:80]!r}")
    return text.replace(old, new, 1)


def build() -> tuple[int, str]:
    result = subprocess.run(
        [
            "dotnet", "build", str(PROJECT), "--nologo", "-m:1",
            "-nodeReuse:false", "-v", "quiet",
        ],
        cwd=REPO,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=600,
        env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"},
    )
    return result.returncode, result.stdout + result.stderr


def run() -> tuple[int, str]:
    result = subprocess.run(
        [
            "dotnet", "test", str(PROJECT), "--no-build", "--nologo",
            "-m:1", "-nodeReuse:false", "-v", "minimal",
        ],
        cwd=REPO,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=600,
        env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"},
    )
    return result.returncode, result.stdout + result.stderr


def red_cases(output: str) -> set[str]:
    found: set[str] = set()
    for line in output.splitlines():
        if "失败 " not in line and "[FAIL]" not in line:
            continue
        match = FAIL_RE.search(line)
        if match:
            cls, method = match.groups()
            found.add(f"{cls}.{method}")
    return found


def read(path: Path) -> tuple[str, str]:
    raw = path.read_bytes()
    newline = "\r\n" if b"\r\n" in raw else "\n"
    return raw.decode("utf-8").replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    payload = text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")
    tmp = path.with_name(path.name + ".muttmp")
    tmp.write_bytes(payload)
    os.replace(tmp, path)


def main() -> int:
    originals = {path: read(path) for path in {m[1] for m in MUTATIONS}}
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1057")}
    rows = []
    try:
        for label, path, old, new, expected in MUTATIONS:
            if only and label not in only:
                continue
            base, newline = originals[path]
            write(path, replace_once(base, old, new), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, "INVALID_BUILD", set(), expected, set()))
                    print(f"{label} INVALID_BUILD\n{out[-1200:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1057_{label}.log").write_text(output, encoding="utf-8")
                actual = red_cases(output)
                verdict = "TIMEOUT" if run_code < 0 else "RED" if actual else "FAKE_GREEN"
                missed = expected - actual
                rows.append((label, verdict, actual, expected, missed))
                print(f"{label} {verdict} actual={sorted(actual)} missed={sorted(missed)}")
            finally:
                write(path, base, newline)
    finally:
        for path, (base, newline) in originals.items():
            write(path, base, newline)

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0 and run_code == 0
        and "已通过!" in output
        and "失败:     0" in output
        and re.search(r"总计:\s*508", output) is not None
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-800:])
        print(output[-800:])

    ok = baseline_ok
    for label, verdict, actual, expected, missed in rows:
        good = verdict == "RED" and not missed
        ok &= good
        print(f"{label}: {verdict} missed={sorted(missed)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
