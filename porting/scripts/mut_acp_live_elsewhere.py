r"""§1079 定向变异：宿主把「会话在别处活着」接给桥的 isLiveElsewhere。

判据：Dsh.Acp.Tests 607 条中的 1 条 §1079 判据：

  T_LIVE   AcpProcessHostTests.LiveSessionOutsideTheBridgeIsExcludedFromListAndResume

上游 listSessions / resumeSession 都判 `ctx.sessions.get(id) !== undefined`：被别的
桥/前端持有的活会话不能列出、不能被 resume 占用（already active）。

  M1079-A  宿主不把 SessionStore 持有状态接给桥（isLiveElsewhere: null） → 活会话被列出、resume 打进工厂。
  M1079-B  AcpBridgeRuntime 不把 isLiveElsewhere 转发给桥 → 同因。
  M1079-C  注册表列表过滤丢掉 isLiveElsewhere 谓词 → 活会话出现在 session/list。
  M1079-D  resume 入口门不查 isLiveElsewhere → 活会话不再报 already active（转报 not resumable）。
  M1079-E  宿主忽略 LoggedRequestHeader 接缝（改回读 SessionStore）→ 3 条恢复选择判据红。

用法：python porting/scripts/mut_acp_live_elsewhere.py [M1079-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
HOST = REPO / "src/Dsh.Acp/AcpProcessHost.cs"
REGISTRY = REPO / "src/Dsh.Acp/AcpSessionRegistry.cs"
GATE = REPO / "src/Dsh.Acp/AcpResumeRequestGate.cs"
RUNTIME = REPO / "src/Dsh.Acp/AcpBridgeRuntime.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"

T_LIVE = "AcpProcessHostTests.LiveSessionOutsideTheBridgeIsExcludedFromListAndResume"

HOST_WIRE = "            isLiveElsewhere: id => sessions.Get(new SessionId(id)) is not null,"
HOST_WIRE_OFF = "            isLiveElsewhere: null,  // 变异 M1079-A"

RUNTIME_WIRE = "            isLiveElsewhere: isLiveElsewhere,"
RUNTIME_WIRE_OFF = "            isLiveElsewhere: null,  // 变异 M1079-B"

LIST_FILTER = ".Where(header => isLiveElsewhere?.Invoke(header.SessionId) != true)"
LIST_FILTER_OFF = ".Where(header => true || isLiveElsewhere?.Invoke(header.SessionId) != true)  // 变异 M1079-C"

GATE_CHECK = "        if (isLiveElsewhere?.Invoke(sessionId) == true)"
GATE_CHECK_OFF = (
    "        if (isLiveElsewhere?.Invoke(sessionId) == true && DateTime.UtcNow.Ticks < 0)  // 变异 M1079-D"
)

HOST_LOGGED = "            loggedRequestHeader: options.LoggedRequestHeader\n                ?? (id => sessions.Get(new SessionId(id))?.RequestHeader()),"
HOST_LOGGED_OFF = "            loggedRequestHeader: id => sessions.Get(new SessionId(id))?.RequestHeader(),  // 变异 M1079-E"

MUTATIONS = [
    ("M1079-A", HOST, HOST_WIRE, HOST_WIRE_OFF, {T_LIVE}),
    ("M1079-B", RUNTIME, RUNTIME_WIRE, RUNTIME_WIRE_OFF, {T_LIVE}),
    ("M1079-C", REGISTRY, LIST_FILTER, LIST_FILTER_OFF, {T_LIVE}),
    ("M1079-D", GATE, GATE_CHECK, GATE_CHECK_OFF, {T_LIVE}),
    ("M1079-E", HOST, HOST_LOGGED, HOST_LOGGED_OFF,
     {"AcpProcessHostTests.SessionResumeHandsTheRestoredSelectionRefToResumer",
      "AcpProcessHostTests.ResumeRestoresTheRouteFromThePersistedRequestHeader",
      "AcpProcessHostTests.ResumeDropsAnAdapterMaterializedReasoningEffortFromThePersistedHeader"}),
]

FAIL_RE = re.compile(r"失败\s+Dsh\.Acp\.Tests\.([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)")


def replace_once(text: str, old: str, new: str) -> str:
    if text.count(old) != 1:
        raise SystemExit(f"anchor count {text.count(old)} for {old[:80]!r}")
    return text.replace(old, new, 1)


def build() -> tuple[int, str]:
    result = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "-m:1",
         "-nodeReuse:false", "-v", "quiet"],
        cwd=REPO, capture_output=True, text=True, encoding="utf-8", errors="replace",
        timeout=600, env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"},
    )
    return result.returncode, result.stdout + result.stderr


def run() -> tuple[int, str]:
    result = subprocess.run(
        ["dotnet", "test", str(PROJECT), "--no-build", "--nologo",
         "-m:1", "-nodeReuse:false", "-v", "minimal"],
        cwd=REPO, capture_output=True, text=True, encoding="utf-8", errors="replace",
        timeout=600, env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"},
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1079")}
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
        and re.search(r"总计:\s*607", output) is not None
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
    raise SystemExit(main())
