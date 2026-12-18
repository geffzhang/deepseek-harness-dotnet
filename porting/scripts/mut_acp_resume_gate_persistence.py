r"""§1077 定向变异：跨进程 resume 入口门接真 SessionPersistence.StatAsync。

判据：Dsh.Acp.Tests 518 条中的 2 条 §1077 判据：

  T_COLD_OK      AcpResumeEndToEndTests.ColdContextResumeReadsTheHeaderFromTheRealPersistenceBackend
  T_COLD_REJECT  AcpResumeEndToEndTests.ColdContextResumeGateRejectsNonResumablePersistedHeaders

回收盲区：冷进程（新 Context、空注册表）的 session/resume 门此前只看内存
StatHeader，盘上已落盘的可恢复头永远过不了门。

  M1077-A  宿主不把 JSONL 后端的点 stat 接给门（条件恒假） → 冷进程 stat 缺席。
  M1077-B  SessionHeader.IsSubagentOrigin 不映射成 Origin → 子代理头被当成可恢复。
  M1077-C  SessionHeader.ParentSession 不映射成 ParentSession → fork 头被当成可恢复。
  M1077-D  门不回退查持久化 stat（内存无头即拒） → 冷进程全拒。
  M1077-E  门不查 Origin/ParentSession 血缘（只查 cwd） → 子代理/fork 头放行。
  M1077-F  门通过后不把盘上头补登记进注册表 → TryBeginResume 对冷 id 报 already active。
  M1077-G  resume handler 不把 persistedHeaderStat 传给门 → 穿线断。
  M1077-H  AcpBridgeRuntime 不把 persistedHeaderStat 转发给桥 → 穿线断。

用法：python porting/scripts/mut_acp_resume_gate_persistence.py [M1077-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
HOST = REPO / "src/Dsh.Acp/AcpProcessHost.cs"
GATE = REPO / "src/Dsh.Acp/AcpResumeRequestGate.cs"
HANDLERS = REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs"
RUNTIME = REPO / "src/Dsh.Acp/AcpBridgeRuntime.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"

T_COLD_OK = "AcpResumeEndToEndTests.ColdContextResumeReadsTheHeaderFromTheRealPersistenceBackend"
T_COLD_REJECT = "AcpResumeEndToEndTests.ColdContextResumeGateRejectsNonResumablePersistedHeaders"

HOST_STAT = "        if (persistedHeaderStat is null && persistence is not null)"
HOST_STAT_OFF = "        if (persistedHeaderStat is null && persistence is not null && DateTime.UtcNow.Ticks < 0)"

ORIGIN = "            header.IsSubagentOrigin ? \"subagent\" : null,"
ORIGIN_OFF = "            null,"

PARENT = "            header.ParentSession is { } parent ? parent.ToString() : null);"
PARENT_OFF = "            null);"

FALLBACK = "        if (header is null && persistedStat is not null)"
FALLBACK_OFF = "        if (header is null && persistedStat is not null && DateTime.UtcNow.Ticks < 0)"

LINEAGE = "        if (header.Origin is not null || header.ParentSession is not null)"
LINEAGE_OFF = (
    "        if ((header.Origin is not null || header.ParentSession is not null)"
    " && DateTime.UtcNow.Ticks < 0)"
)

REGISTER = "        if (!registry.IsPersisted(sessionId))"
REGISTER_OFF = "        if (!registry.IsPersisted(sessionId) && DateTime.UtcNow.Ticks < 0)"

HANDLER_CALL = (
    "                registry, parameters, realPath, isLiveElsewhere,"
    " persistedHeaderStat, cancellationToken)"
)
HANDLER_CALL_OFF = (
    "                registry, parameters, realPath, isLiveElsewhere,"
    " null, cancellationToken)"
)

RUNTIME_FORWARD = (
    "            persistedHeaderStat: persistedHeaderStat,\n"
    "            persistedHeaderList: persistedHeaderList,\n"
    "            outputTail: _outputTail);"
)
RUNTIME_FORWARD_OFF = (
    "            persistedHeaderStat: null,\n"
    "            persistedHeaderList: persistedHeaderList,\n"
    "            outputTail: _outputTail);"
)

MUTATIONS = [
    ("M1077-A", HOST, HOST_STAT, HOST_STAT_OFF, {T_COLD_OK, T_COLD_REJECT}),
    ("M1077-B", HOST, ORIGIN, ORIGIN_OFF, {T_COLD_REJECT}),
    ("M1077-C", HOST, PARENT, PARENT_OFF, {T_COLD_REJECT}),
    ("M1077-D", GATE, FALLBACK, FALLBACK_OFF, {T_COLD_OK, T_COLD_REJECT}),
    ("M1077-E", GATE, LINEAGE, LINEAGE_OFF, {T_COLD_REJECT}),
    ("M1077-F", GATE, REGISTER, REGISTER_OFF, {T_COLD_OK}),
    ("M1077-G", HANDLERS, HANDLER_CALL, HANDLER_CALL_OFF, {T_COLD_OK, T_COLD_REJECT}),
    ("M1077-H", RUNTIME, RUNTIME_FORWARD, RUNTIME_FORWARD_OFF, {T_COLD_OK, T_COLD_REJECT}),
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1077")}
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
        and re.search(r"总计:\s*518", output) is not None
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
