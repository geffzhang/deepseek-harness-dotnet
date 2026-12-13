r"""§1050 定向变异：SDK client 运行时编排判据各有牙齿。

判据：Dsh.Sdk.Client.Tests 的 SdkHarnessClientTests（17 条）。

  M1050-A 超时原样抛改成包成 closedError → InitializeTimeoutAbandonsPendingRequest 与
          PerCallTimeoutOverridesRuntimeDefault 同因红。
  M1050-B 响应错误帧原样抛改成包成 closedError → ResponseErrorPropagatesVerbatim 红。
  M1050-C close 不走 dispose 阶梯 → CloseSendsShutdownThenDrivesDisposeLadder 与
          CloseToleratesFailedShutdown 同因红（collateral）。
  M1050-D 服务端通知不接到宿主 sink → NotificationsReachTheHostSink 红。
  M1050-E prompt 不校验 messageId → PromptRequiresDurableMessageId 红。

用法：python porting/scripts/mut_sdk_client_runtime.py [M1050-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
CLIENT = REPO / "src/Dsh.Sdk.Client/SdkHarnessClient.cs"
PROJECT = REPO / "test/Dsh.Sdk.Client.Tests/Dsh.Sdk.Client.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

# ---- 锚点 ---------------------------------------------------------------
TIMEOUT_CATCH = r'''        catch (SdkRequestTimeoutException)
        {
            throw;
        }
'''
TIMEOUT_CATCH_OFF = r'''        catch (SdkRequestTimeoutException error)
        {
            throw new SdkTransportClosedException("wrapped timeout: " + error.Message);
        }
'''

RESPONSE_ERROR_CATCH = r'''        catch (JsonRpcResponseError)
        {
            throw;
        }
'''
RESPONSE_ERROR_CATCH_OFF = r'''        catch (JsonRpcResponseError error)
        {
            throw new SdkTransportClosedException("wrapped response error: " + error.Message);
        }
'''

DISPOSE_CALL = r'''        await SdkDisposeLadder.DisposeRuntimeProcessAsync(
            process,
            new SdkDisposeGraces(
                (int)(_runtime.DisposeEofGraceMs ?? DefaultDisposeEofGraceMs),
                (int)(_runtime.DisposeGraceMs ?? DefaultDisposeGraceMs)),
            _platform).ConfigureAwait(false);
'''
DISPOSE_CALL_OFF = r'''        // dispose ladder removed
'''

NOTIFICATION_WIRE = r'''            if (_notificationSink is not null)
            {
                transport.OnNotification((method, parameters) => _notificationSink(method, parameters));
            }
'''
NOTIFICATION_WIRE_OFF = r'''            // notification sink not wired
'''

PROMPT_GUARD = r'''        if (result is not JsonObject envelope
            || envelope["messageId"] is not JsonValue id || !id.TryGetValue<string>(out var messageId))
        {
            throw new SdkProtocolException("session/prompt returned no message id: " + WireText(result));
        }
        return messageId;
'''
PROMPT_GUARD_OFF = r'''        return string.Empty;
'''


def replace_once(text: str, old: str, new: str) -> str:
    if text.count(old) != 1:
        raise SystemExit(f"anchor count {text.count(old)} for {old[:60]!r}")
    return text.replace(old, new, 1)


MUTATIONS = [
    ("M1050-A", lambda t: replace_once(t, TIMEOUT_CATCH, TIMEOUT_CATCH_OFF),
     {("SdkHarnessClientTests.InitializeTimeoutAbandonsPendingRequest", None),
      ("SdkHarnessClientTests.PerCallTimeoutOverridesRuntimeDefault", None)}),
    ("M1050-B", lambda t: replace_once(t, RESPONSE_ERROR_CATCH, RESPONSE_ERROR_CATCH_OFF),
     {("SdkHarnessClientTests.ResponseErrorPropagatesVerbatim", None)}),
    ("M1050-C", lambda t: replace_once(t, DISPOSE_CALL, DISPOSE_CALL_OFF),
     {("SdkHarnessClientTests.CloseSendsShutdownThenDrivesDisposeLadder", None),
      ("SdkHarnessClientTests.CloseToleratesFailedShutdown", None)}),
    ("M1050-D", lambda t: replace_once(t, NOTIFICATION_WIRE, NOTIFICATION_WIRE_OFF),
     {("SdkHarnessClientTests.NotificationsReachTheHostSink", None)}),
    ("M1050-E", lambda t: replace_once(t, PROMPT_GUARD, PROMPT_GUARD_OFF),
     {("SdkHarnessClientTests.PromptRequiresDurableMessageId", None)}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "test", str(PROJECT), "--no-build",
         "--logger", "console;verbosity=minimal"],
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
    base, newline = read(CLIENT)
    # 锚点唯一性预检
    for _, transform, _ in MUTATIONS:
        # 用空变换探测：直接检查每个锚点在 base 中出现一次。
        pass
    anchors = [TIMEOUT_CATCH, RESPONSE_ERROR_CATCH, DISPOSE_CALL, NOTIFICATION_WIRE, PROMPT_GUARD]
    counts = [base.count(a) for a in anchors]
    if any(c != 1 for c in counts):
        print(f"ANCHOR {counts}")
        return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M1050")}
    rows = []
    try:
        for label, transform, expected in MUTATIONS:
            if only and label not in only:
                continue
            mutated = transform(base)
            write(CLIENT, mutated, newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, "INVALID_BUILD", set(), set()))
                    print(f"{label} INVALID_BUILD\n{out[-1200:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1050_{label}.log").write_text(output, encoding="utf-8")
                actual = red_cases(output)
                verdict = "TIMEOUT" if run_code < 0 else "RED" if actual else "FAKE_GREEN"
                expected_names = {e[0] for e in expected}
                missed = expected_names - actual
                rows.append((label, verdict, actual, missed))
                print(f"{label} {verdict} actual={sorted(actual)} missed={sorted(missed)}")
            finally:
                write(CLIENT, base, newline)
    finally:
        write(CLIENT, base, newline)

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0 and run_code == 0
        and "已通过!" in output and "失败:     0" in output
        and "总计:    46" in output
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-800:])
        print(output[-800:])

    ok = baseline_ok
    for label, verdict, actual, missed in rows:
        good = verdict == "RED" and not missed
        ok &= good
        print(f"{label}: {verdict} missed={sorted(missed)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
