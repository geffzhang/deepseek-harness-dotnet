r"""§1078 定向变异：session/list 接真 SessionPersistence.ListAsync。

判据：Dsh.Acp.Tests 602 条中的 3 条 §1078 判据：

  T_LIST_COLD      AcpSessionListPersistenceTests.ColdContextListsPersistedSessionsFromTheRealBackend
  T_LIST_FILTER    AcpSessionListPersistenceTests.ColdContextListFiltersPersistedHeadersAndPaginates
  T_LIST_HANDLER   AcpSessionListPersistenceTests.ListReadsInjectedPersistedHeadersAfterValidatingRequest

回收盲区：冷进程（新 Context、空注册表）的 session/list 此前只看内存注册表，
盘上已关闭、可恢复的会话永远列不出来。

  M1078-A  宿主不把 JSONL 后端的 list 接给桥（条件恒假） → 冷进程列表为空。
  M1078-B  handler 不向持久化后端要头（恒 null） → 冷进程列表为空。
  M1078-C  handler 要到头却丢弃（registry 收 null） → 冷进程列表为空。
  M1078-D  注册表合并不并入持久化头（只留内存镜像） → 冷进程列表为空。
  M1078-E  handler 先 list 后校验（无效 cwd/游标也打后端） → 校验顺序判据红。
  M1078-F  AcpBridgeRuntime 不把 persistedHeaderList 转发给桥 → 冷进程列表为空。
  M1078-G  同 id 合并时内存镜像压过持久化头（持久化不再优先） → handler 排序判据红。
  M1078-H  有持久化头时丢掉内存镜像补充（只列后端返回的 id） → handler 补漏判据红。

用法：python porting/scripts/mut_acp_session_list_persistence.py [M1078-A ...]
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
REGISTRY = REPO / "src/Dsh.Acp/AcpSessionRegistry.cs"
RUNTIME = REPO / "src/Dsh.Acp/AcpBridgeRuntime.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"

T_LIST_COLD = "AcpSessionListPersistenceTests.ColdContextListsPersistedSessionsFromTheRealBackend"
T_LIST_FILTER = "AcpSessionListPersistenceTests.ColdContextListFiltersPersistedHeadersAndPaginates"
T_LIST_HANDLER = "AcpSessionListPersistenceTests.ListReadsInjectedPersistedHeadersAfterValidatingRequest"

HOST_LIST = "        if (persistedHeaderList is null && persistence is not null)"
HOST_LIST_OFF = (
    "        if (persistedHeaderList is null && persistence is not null"
    " && DateTime.UtcNow.Ticks < 0)"
)

HANDLER_LIST = (
    "                IReadOnlyList<AcpPersistedHeader>? persistedHeaders = persistedHeaderList is null\n"
    "                    ? null\n"
    "                    : await persistedHeaderList(cancellationToken).ConfigureAwait(false);"
)
HANDLER_LIST_OFF = (
    "                IReadOnlyList<AcpPersistedHeader>? persistedHeaders = null;  // 变异 M1078-B"
)

HANDLER_PASS = (
    "                    isLiveElsewhere: isLiveElsewhere,\n"
    "                    persistedHeaders: persistedHeaders);"
)
HANDLER_PASS_OFF = (
    "                    isLiveElsewhere: isLiveElsewhere,\n"
    "                    persistedHeaders: null);  // 变异 M1078-C"
)

MERGE_LOOP = "        foreach (var header in persistedHeaders) merged[header.SessionId] = header;"
MERGE_LOOP_OFF = "        GC.KeepAlive(persistedHeaders);  // 变异 M1078-D"

VALIDATE_THEN_LIST = (
    "                var decodedCursor = AcpSessionRegistry.ValidateListRequest(cwd, cursor);\n"
    "                IReadOnlyList<AcpPersistedHeader>? persistedHeaders = persistedHeaderList is null\n"
    "                    ? null\n"
    "                    : await persistedHeaderList(cancellationToken).ConfigureAwait(false);"
)
VALIDATE_THEN_LIST_OFF = (
    "                IReadOnlyList<AcpPersistedHeader>? persistedHeaders = persistedHeaderList is null\n"
    "                    ? null\n"
    "                    : await persistedHeaderList(cancellationToken).ConfigureAwait(false);\n"
    "                var decodedCursor = AcpSessionRegistry.ValidateListRequest(cwd, cursor);  // 变异 M1078-E"
)

RUNTIME_FORWARD = (
    "            persistedHeaderStat: persistedHeaderStat,\n"
    "            persistedHeaderList: persistedHeaderList,\n"
    "            outputTail: _outputTail);"
)
RUNTIME_FORWARD_OFF = (
    "            persistedHeaderStat: persistedHeaderStat,\n"
    "            persistedHeaderList: null,\n"
    "            outputTail: _outputTail);"
)

MERGE_ORDER = (
    "        foreach (var pair in _headers) merged[pair.Key] = pair.Value;\n"
    "        foreach (var header in persistedHeaders) merged[header.SessionId] = header;"
)
MERGE_ORDER_OFF = (
    "        foreach (var pair in _headers) merged[pair.Key] = pair.Value;\n"
    "        foreach (var header in persistedHeaders)\n"
    "        {\n"
    "            if (!merged.ContainsKey(header.SessionId)) merged[header.SessionId] = header;  // 变异 M1078-G\n"
    "        }"
)

MERGE_LOCAL = "        foreach (var pair in _headers) merged[pair.Key] = pair.Value;"
MERGE_LOCAL_OFF = "        // 变异 M1078-H：不合并内存镜像"

MUTATIONS = [
    ("M1078-A", HOST, HOST_LIST, HOST_LIST_OFF, {T_LIST_COLD, T_LIST_FILTER}),
    ("M1078-B", HANDLERS, HANDLER_LIST, HANDLER_LIST_OFF,
     {T_LIST_COLD, T_LIST_FILTER, T_LIST_HANDLER}),
    ("M1078-C", HANDLERS, HANDLER_PASS, HANDLER_PASS_OFF,
     {T_LIST_COLD, T_LIST_FILTER, T_LIST_HANDLER}),
    ("M1078-D", REGISTRY, MERGE_LOOP, MERGE_LOOP_OFF,
     {T_LIST_COLD, T_LIST_FILTER, T_LIST_HANDLER}),
    ("M1078-E", HANDLERS, VALIDATE_THEN_LIST, VALIDATE_THEN_LIST_OFF, {T_LIST_HANDLER}),
    ("M1078-F", RUNTIME, RUNTIME_FORWARD, RUNTIME_FORWARD_OFF, {T_LIST_COLD, T_LIST_FILTER}),
    ("M1078-G", REGISTRY, MERGE_ORDER, MERGE_ORDER_OFF, {T_LIST_HANDLER}),
    ("M1078-H", REGISTRY, MERGE_LOCAL, MERGE_LOCAL_OFF, {T_LIST_HANDLER}),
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1078")}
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
        and re.search(r"总计:\s*602", output) is not None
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
