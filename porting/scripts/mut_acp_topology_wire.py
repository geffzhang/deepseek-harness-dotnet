"""§1060 定向变异：llm/adapters-updated → 活跃会话 topologyChanged 真接线。

只改 Dsh.Acp 的 runtime 与 Dsh.Acp.Tests 的进程宿主判据，只跑 Dsh.Acp.Tests。
M1 打订阅事件名、M2 打活跃会话集合、M3 打已关闭会话排除、M4 打 fire-and-forget、
M5 打卸载后不再发布。

⚠️ 与所有 Dsh.Acp 变异脚本共用工程，必须串行运行。
用法：python porting/scripts/mut_acp_topology_wire.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "runtime": REPO / "src/Dsh.Acp/AcpBridgeRuntime.cs",
    "tests": REPO / "test/Dsh.Acp.Tests/AcpProcessHostTests.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

T1 = "AcpProcessHostTests.AdapterTopologyChangePublishesCompleteConfigOptionsToTheActiveSession"
T2 = "AcpProcessHostTests.AdapterTopologyChangePublishesToEveryActiveSession"
T3 = "AcpProcessHostTests.AdapterTopologyChangeNeverRepublishesAClosedSession"
T4 = "AcpProcessHostTests.HungTopologyDiscoveryDoesNotBlockPromptOrClose"
T5 = "AcpProcessHostTests.DisposedBridgeStopsListeningToAdapterTopologyChanges"
BY_FULL = {"Dsh.Acp.Tests." + name: name for name in (T1, T2, T3, T4, T5)}
FAIL_RE = re.compile(
    r"\[xUnit\.net[^\]]*\]\s+"
    r"(Dsh\.Acp\.Tests\.AcpProcessHostTests\.[A-Za-z0-9_.]+)"
    r"(?:\([^\n]*\))?\s+\[FAIL\]"
)

# M1：订阅一个错误的事件名，五条真接线判据全失效。
EVENT = (
    "        _topologySubscription = context.On(\n"
    "            LlmRuntime.AdaptersUpdatedEvent,\n"
    "            _ => OnAdaptersUpdated());\n"
)
EVENT_OFF = (
    "        _topologySubscription = context.On(\n"
    "            \"llm/adapters-updated-mutant\",\n"
    "            _ => OnAdaptersUpdated());\n"
)

# M2：只看第一条活跃会话，第二条活跃会话拿不到 config update。
ACTIVE = "        foreach (var sessionId in _host.Sessions.ActiveSessionIds())\n"
ACTIVE_OFF = "        foreach (var sessionId in _host.Sessions.ActiveSessionIds().Take(1))\n"

# M3：把已关闭的持久化会话也当活跃记录，T3 立刻红。
ACTIVE_ALL = (
    "        foreach (var sessionId in _host.Sessions.ActiveSessionIds()\n"
    "            .Concat(_host.Sessions.List().Page.Select(entry => entry.SessionId)))\n"
)

# M4：拓扑发现同步阻塞 emit 方，挂住的 provider 会卡住整座桥。
NOTIFY = "            _host.NotifyTopologyChanged(sessionId);\n"
NOTIFY_OFF = (
    "            _host.ConfigCatalog?.PublishAsync(sessionId)\n"
    "                .GetAwaiter().GetResult();\n"
)

# M5：桥卸载后仍监听并发布。测试在 Dispose 后再造一条活跃记录，
#     所以既要去掉 subscription.Dispose，也要去掉 _disposed 门。
DISPOSED_GUARD = "        if (_disposed) return null;\n\n        foreach (var sessionId in _host.Sessions.ActiveSessionIds())\n"
DISPOSED_GUARD_OFF = "        foreach (var sessionId in _host.Sessions.ActiveSessionIds())\n"
DISPOSE_SYNC = "        _topologySubscription.Dispose();\n        _approvalSubscription.Dispose();\n        _eventSubscription.Dispose();\n        _clientRequests.CancelAll();\n        _host.Dispose();\n"
DISPOSE_SYNC_OFF = "        _approvalSubscription.Dispose();\n        _eventSubscription.Dispose();\n        _clientRequests.CancelAll();\n        _host.Dispose();\n"
DISPOSE_ASYNC = "        _topologySubscription.Dispose();\n        _approvalSubscription.Dispose();\n        _eventSubscription.Dispose();\n        _clientRequests.CancelAll();\n        await _host.DisposeAsync().ConfigureAwait(false);\n"
DISPOSE_ASYNC_OFF = "        _approvalSubscription.Dispose();\n        _eventSubscription.Dispose();\n        _clientRequests.CancelAll();\n        await _host.DisposeAsync().ConfigureAwait(false);\n"

# (label, [(file_key, anchor, replacement), ...], expected test names)
MUTATIONS: list[tuple[str, list[tuple[str, str, str]], set[str]]] = [
    ("M1", [("runtime", EVENT, EVENT_OFF)], {T1, T2, T3, T4}),
    ("M2", [("runtime", ACTIVE, ACTIVE_OFF)], {T2}),
    ("M3", [("runtime", ACTIVE, ACTIVE_ALL)], {T3}),
    ("M4", [("runtime", NOTIFY, NOTIFY_OFF)], {T4}),
    (
        "M5",
        [
            ("runtime", DISPOSED_GUARD, DISPOSED_GUARD_OFF),
            ("runtime", DISPOSE_SYNC, DISPOSE_SYNC_OFF),
            ("runtime", DISPOSE_ASYNC, DISPOSE_ASYNC_OFF),
        ],
        {T5},
    ),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "-c", "Debug", "--no-restore", "--nologo",
         "-m:1", "-nodeReuse:false"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            ["dotnet", "test", str(PROJECT), "-c", "Debug", "--no-build", "--no-restore",
             "--nologo", "-m:1", "-nodeReuse:false"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=180,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return proc.returncode, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(output)}


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    path.write_bytes(raw.encode("utf-8"))


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}
    working = dict(originals)

    problems = 0
    for label, edits, _ in MUTATIONS:
        for key, anchor, replacement in edits:
            count = working[key].count(anchor)
            if count != 1:
                print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
                problems += 1
            if anchor == replacement:
                print(f"NO-OP {label}")
                problems += 1
        # 每条变异结束后要能还原本轮的 edits，重算而不是沿用上一条的文本。
        working = dict(originals)
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2
    if "--check" in sys.argv:
        print("ANCHOR CHECK OK")
        return 0

    only = ""
    if "--only" in sys.argv:
        only = sys.argv[sys.argv.index("--only") + 1]
    mutations = [row for row in MUTATIONS if not only or row[0] == only]

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, edits, expected in mutations:
            current = dict(originals)
            for key, anchor, replacement in edits:
                current[key] = current[key].replace(anchor, replacement, 1)
            for key, path in SOURCES.items():
                write(path, current[key])
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut1060_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = (
                    "TIMEOUT" if run_code == -1
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for key, path in SOURCES.items():
                    write(path, originals[key])
    finally:
        for key, path in SOURCES.items():
            write(path, originals[key])

    restore_code, build_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"通过:\s*443", restore_output) is not None
    )
    if not baseline_ok:
        print(f"RESTORE build={restore_code} run={restore_run}\n{build_out[-800:]}\n{restore_output[-2000:]}")
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_discriminating &= ok
        if ok:
            red += 1
        elif verdict == "GREEN":
            green += 1
        else:
            other += 1
        print(
            f"{label}: {verdict} expected={sorted(expected)} actual={sorted(actual)} "
            f"missed={missed} extra={extra} {'OK' if ok else 'NOT-DISCRIMINATING'}"
        )
    print(
        f"RED={red} GREEN={green} OTHER={other} "
        f"{'ALL DISCRIMINATING' if all_discriminating else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_discriminating and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
