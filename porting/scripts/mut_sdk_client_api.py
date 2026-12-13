r"""§1051 定向变异：SDK client 高层 run API 与通知订阅判据各有牙齿。

判据：Dsh.Sdk.Client.Tests 的 SdkApiTests（25 条）。

  M1051-A 去掉入队收据门控 → 收据前事件被当成本次 run 的事件。
  M1051-B session tree 只认直接父 → 多跳血缘与 child idle 都掉出订阅。
  M1051-C 订阅 close 不清队列 → 显式退订后仍能排空已送达通知。
  M1051-D 抛异常的过滤器被吞掉 → 坏订阅不再独立进入终态。
  M1051-E finalResponse 取第一条 assistant 而非最后一条。
  M1051-F 握手失败不重置 memo → 失败后不再换 client 重试。
  M1051-G assistant/message 不校验 content → 畸形 envelope 混进 RunResult。

用法：python porting/scripts/mut_sdk_client_api.py [M1051-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
API = REPO / "src/Dsh.Sdk.Client/SdkApi.cs"
CLIENT = REPO / "src/Dsh.Sdk.Client/SdkHarnessClient.cs"
NOTIFICATIONS = REPO / "src/Dsh.Sdk.Client/SdkNotifications.cs"
PROJECT = REPO / "test/Dsh.Sdk.Client.Tests/Dsh.Sdk.Client.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

# ---- 锚点（逐字，含行尾）-------------------------------------------------
RECEIPT_GATE = r'''                        || !SdkRunProjection.IsInboxReceipt(raw, messageId))
'''
RECEIPT_GATE_OFF = r'''                        || false)
'''

LINEAGE = r'''        var visited = new HashSet<string>(StringComparer.Ordinal);
        var current = sessionId;
        while (visited.Add(current))
        {
            if (current == rootSessionId) return true;
            string? parent;
            lock (_parentsGate) _sessionParents.TryGetValue(current, out parent);
            if (parent is null) return false;
            current = parent;
        }
        return false;
'''
LINEAGE_OFF = r'''        return sessionId == rootSessionId;
'''

QUEUE_CLEAR = r'''            _queue.Clear();
'''
QUEUE_CLEAR_OFF = r'''            // queue retained on explicit close
'''

FILTER_FAIL = r'''                _unsubscribe();
                Fail(error);
                return;
'''
FILTER_FAIL_OFF = r'''                matches = true;
                _ = error;
'''

FINAL_REVERSE = r'''        for (var index = events.Count - 1; index >= 0; index--)
'''
FINAL_REVERSE_OFF = r'''        for (var index = 0; index < events.Count; index++)
'''

RESET_MEMO = r'''            _initialized = null;
'''
RESET_MEMO_OFF = r'''            // failed handshake keeps the memoized failure
'''

CONTENT_GUARD = r'''            if (content is not JsonArray blocks
                || !blocks.All(block => block is JsonObject item
                    && item["type"] is JsonValue blockType
                    && blockType.TryGetValue<string>(out _)))
            {
                throw new SdkProtocolException("assistant/message event carried malformed content: " + WireText(value));
            }
'''
CONTENT_GUARD_OFF = r'''            _ = content;
'''


def replace_once(text: str, old: str, new: str) -> str:
    if text.count(old) != 1:
        raise SystemExit(f"anchor count {text.count(old)} for {old[:70]!r}")
    return text.replace(old, new, 1)


def api(text: str, old: str, new: str) -> str:
    return replace_once(text, old, new)


MUTATIONS = [
    ("M1051-A", API, RECEIPT_GATE, RECEIPT_GATE_OFF,
     {"SdkApiTests.NotificationsBeforeTheReceiptAreObservedButLeftOutOfTheInterval"}),
    ("M1051-B", CLIENT, LINEAGE, LINEAGE_OFF,
     {"SdkApiTests.SessionTreeScopesMultiHopLineageAndIgnoresForeignSessions",
      "SdkApiTests.EventsAreRootScopedWhileNotificationsCoverTheSessionTree"}),
    ("M1051-C", NOTIFICATIONS, QUEUE_CLEAR, QUEUE_CLEAR_OFF,
     {"SdkApiTests.SubscriptionCloseDropsTheQueueAndRejectsParkedWaiters"}),
    ("M1051-D", NOTIFICATIONS, FILTER_FAIL, FILTER_FAIL_OFF,
     {"SdkApiTests.AThrowingFilterOnlyFailsItsOwnSubscription"}),
    ("M1051-E", API, FINAL_REVERSE, FINAL_REVERSE_OFF,
     {"SdkApiTests.FinalResponseReadsTheLastAssistantMessageAndToleratesAbsence"}),
    ("M1051-F", API, RESET_MEMO, RESET_MEMO_OFF,
     {"SdkApiTests.FailedHandshakeRetriesWithAFreshClientAfterSdkOwnedCleanup"}),
    ("M1051-G", API, CONTENT_GUARD, CONTENT_GUARD_OFF,
     {"SdkApiTests.MalformedEventFailsAsAProtocolErrorBeforeReachingTheObserver"}),
]

FILES = {API: "mutapi", CLIENT: "mutclient", NOTIFICATIONS: "mutnotify"}


def read(path: Path) -> tuple[str, str]:
    raw = path.read_bytes()
    newline = "\r\n" if b"\r\n" in raw else "\n"
    return raw.decode("utf-8").replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    payload = text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")
    tmp = path.with_name(path.name + ".muttmp")
    tmp.write_bytes(payload)
    os.replace(tmp, path)


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "test", str(PROJECT), "--no-build", "--nologo"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace", timeout=180,
    )
    return proc.returncode, proc.stdout + proc.stderr


FAIL_RE = re.compile(r"失败\s+Dsh\.Sdk\.Client\.Tests\.(\w+)\.(\w+)(?:\(([^)]*)\))?")


def red_cases(output: str) -> set[str]:
    found: set[str] = set()
    for line in output.splitlines():
        if "失败 " not in line and "[FAIL]" not in line:
            continue
        match = FAIL_RE.search(line)
        if match:
            cls, method, _ = match.groups()
            found.add(f"{cls}.{method}")
    return found


def main() -> int:
    originals = {path: read(path) for path in FILES}
    for _, path, old, _, _ in MUTATIONS:
        if originals[path][0].count(old) != 1:
            print(f"ANCHOR {path.name} count={originals[path][0].count(old)} for {old[:60]!r}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M1051")}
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
                    rows.append((label, "INVALID_BUILD", set(), expected, out[-1200:]))
                    print(f"{label} INVALID_BUILD")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1051_{label}.log").write_text(output, encoding="utf-8")
                actual = red_cases(output)
                verdict = "TIMEOUT" if run_code < 0 else "RED" if actual else "FAKE_GREEN"
                missed = expected - actual
                rows.append((label, verdict, actual, missed, ""))
                print(f"{label} {verdict} actual={sorted(actual)} missed={sorted(missed)}")
            finally:
                base, newline = originals[path]
                write(path, base, newline)
    finally:
        for path, (base, newline) in originals.items():
            write(path, base, newline)

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0 and run_code == 0
        and "已通过!" in output and "失败:     0" in output
        and "总计:    71" in output
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-800:])
        print(output[-800:])

    ok = baseline_ok
    for label, verdict, actual, missed, detail in rows:
        good = verdict == "RED" and not missed
        ok &= good
        print(f"{label}: {verdict} missed={sorted(missed)} {'OK' if good else 'NOT-DISCRIMINATING'}")
        if detail:
            print(detail)
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
