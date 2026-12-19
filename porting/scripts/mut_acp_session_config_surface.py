r"""§1080 定向变异：AcpSession 配置与拓扑方法面（控制器归属 + configOptions/setConfig/topologyChanged/ownsSession/drainUpdates）。

判据：Dsh.Acp.Tests 609 条中的 4 条 §1080 判据：

  T_CFG   AcpSessionTests.ConfigSurfaceServesBoundControlAndRejectsWhileClosing
  T_ORD   AcpSessionTests.TopologyChangedQueuesConfigUpdateBehindPendingOutput
  T_WCFG  AcpProcessHostTests.OwnedSessionConfigSurfaceRejectsSetConfigWhileClosing
  T_WTOP  AcpProcessHostTests.OwnedSessionPublishesTopologyChange

  M1080-A  ConfigOptionsAsync 跳过 closing 门 → closing 后配置投影不再拒绝。
  M1080-B  SetConfigAsync 跳过 closing 门 → closing 后配置变更照常执行。
  M1080-C  PublishTopologyAsync 跳过 closing 复检 → closing 后仍发 config_option_update。
  M1080-D  PublishTopologyAsync 不排队更新 → 拓扑通知丢失。
  M1080-E  AcpOutputTail.DeliverUpdateAsync 不通知 → 拓扑通知丢失。
  M1080-F  DeliverUpdateAsync 不接在前一条输出尾后 → 拓扑通知抢在在途投递前。
  M1080-G  OwnsSession 恒真 → 别的会话也被认作本会话。
  M1080-H  BindModelControl 重复绑定不再拒绝 → 控制器可被悄悄替换。
  M1080-I  session/new 不把控制器归到会话模块 → setConfig 退回工厂直写，closing 门失效。
  M1080-J  session/close 不置 closing → closing 期间 setConfig 不被拒。
  M1080-K  set_config_option 不走会话模块 → closing 期间仍写控制器。
  M1080-L  session/resume 的选项发现不走会话模块 → 恢复响应配置选项为空。
  M1080-M  DrainUpdatesAsync 不等输出尾 → 在途投递未排空就返回。

用法：python porting/scripts/mut_acp_session_config_surface.py [M1080-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SESSION = REPO / "src/Dsh.Acp/AcpSession.cs"
HANDLERS = REPO / "src/Dsh.Acp/AcpBridgeHandlers.cs"
TAIL = REPO / "src/Dsh.Acp/AcpOutputTail.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"

T_CFG = "AcpSessionTests.ConfigSurfaceServesBoundControlAndRejectsWhileClosing"
T_ORD = "AcpSessionTests.TopologyChangedQueuesConfigUpdateBehindPendingOutput"
T_WCFG = "AcpProcessHostTests.OwnedSessionConfigSurfaceRejectsSetConfigWhileClosing"
T_WTOP = "AcpProcessHostTests.OwnedSessionPublishesTopologyChange"

CFG_OPTIONS = """    public ValueTask<IReadOnlyList<AcpConfigOption>> ConfigOptionsAsync()
    {
        AssertActive();
        return RequireModelControl().OptionsAsync();
    }"""
CFG_OPTIONS_OFF = """    public ValueTask<IReadOnlyList<AcpConfigOption>> ConfigOptionsAsync()
    {
        return RequireModelControl().OptionsAsync();  // 变异 M1080-A
    }"""

SET_CONFIG = """    public ValueTask<IReadOnlyList<AcpConfigOption>> SetConfigAsync(string configId, object? value)
    {
        ArgumentNullException.ThrowIfNull(configId);
        AssertActive();
        return RequireModelControl().SetAsync(configId, value);
    }"""
SET_CONFIG_OFF = """    public ValueTask<IReadOnlyList<AcpConfigOption>> SetConfigAsync(string configId, object? value)
    {
        ArgumentNullException.ThrowIfNull(configId);
        return RequireModelControl().SetAsync(configId, value);  // 变异 M1080-B
    }"""

TOPOLOGY_CLOSING = """            var options = await control.OptionsAsync().ConfigureAwait(false);
            if (_closing) return;
            var tail = _outputTail;"""
TOPOLOGY_CLOSING_OFF = """            var options = await control.OptionsAsync().ConfigureAwait(false);
            if (_closing && DateTime.UtcNow.Ticks < 0) return;  // 变异 M1080-C
            var tail = _outputTail;"""

TOPOLOGY_DELIVER = "            await tail.DeliverUpdateAsync(SessionId, update).ConfigureAwait(false);"
TOPOLOGY_DELIVER_OFF = "            _ = update;  // 变异 M1080-D"

TAIL_NOTIFY = """                    try
                    {
                        _notify(sessionId, update);
                    }
                    catch (Exception)
                    {
                        // 通知投递失败按上游 .catch(warn) 自吞：不影响之后的更新与 drain。
                    }"""
TAIL_NOTIFY_OFF = """                    try
                    {
                        GC.KeepAlive(update);  // 变异 M1080-E
                    }
                    catch (Exception)
                    {
                        // 通知投递失败按上游 .catch(warn) 自吞：不影响之后的更新与 drain。
                    }"""

TAIL_PREVIOUS = """    public Task DeliverUpdateAsync(string sessionId, JsonObject update)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(update);
        lock (_tailGate)
        {
            var previous = _tail;"""
TAIL_PREVIOUS_OFF = """    public Task DeliverUpdateAsync(string sessionId, JsonObject update)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(update);
        lock (_tailGate)
        {
            var previous = Task.CompletedTask;  // 变异 M1080-F"""

OWNS_SESSION = "        return ReferenceEquals(Agent.Session, session);"
OWNS_SESSION_OFF = "        return true;  // 变异 M1080-G"

BIND_GUARD = """        if (Interlocked.CompareExchange(ref _modelControl, control, null) is not null)
        {
            throw new InvalidOperationException("session model control is already bound");
        }"""
BIND_GUARD_OFF = """        if (Interlocked.CompareExchange(ref _modelControl, control, null) is not null)
        {
            _ = control;  // 变异 M1080-H
        }"""

NEW_BIND = """                    // §1080：把桥建好的控制器与输出尾归到会话模块，后续配置/拓扑面走会话方法。
                    // §1081：生命周期接缝同刻绑进会话模块，prompt/cancel/close/事件回调走会话方法。
                    owned.BindLifecycle(lifecycle);
                    if (control is not null) owned.BindModelControl(control, outputTail);
                    ownedSessions[sessionId] = owned;"""
NEW_BIND_OFF = """                    // 变异 M1080-I
                    ownedSessions[sessionId] = owned;"""

CLOSE_MARK = """            // §1081：已绑接缝的会话模块走上游 close 编排（closing 置位、保存选择、取消并等退场、
            // 协调器 flush 后释放句柄与桥表记录）；薄入口仍走桥的旧编排。
            if (closingOwned is not null && closingOwned.IsLifecycleBound)
            {
                await closingOwned.CloseAsync("session close").ConfigureAwait(false);
                return (JsonNode?)new JsonObject();
            }

            // §1080：上游 close() 一进入就同步置 closing；本仓 close 编排仍在桥里，
            // 起点先让会话模块的 assertActive 生效（配置读写据此按 session is closing 拒绝）。
            closingOwned?.MarkClosing();"""
CLOSE_MARK_OFF = """            // 变异 M1080-J：session/close 不置 closing（绑接缝会话也落薄入口旧编排）
            GC.KeepAlive(closingOwned);"""

SET_OWNED = """                    if (owned is not null && owned.ModelControl is not null)
                    {
                        return await owned.SetConfigAsync(configId, value).ConfigureAwait(false);
                    }"""
SET_OWNED_OFF = """                    if (owned is not null && owned.ModelControl is not null
                        && DateTime.UtcNow.Ticks < 0)  // 变异 M1080-K
                    {
                        return await owned.SetConfigAsync(configId, value).ConfigureAwait(false);
                    }"""

RESUME_OPTIONS = """                options = ownedResume is not null && ownedResume.ModelControl is not null
                    ? await ownedResume.ConfigOptionsAsync().ConfigureAwait(false)
                    : control is not null"""
RESUME_OPTIONS_OFF = """                options = ownedResume is not null && ownedResume.ModelControl is not null
                    ? Array.Empty<AcpConfigOption>()  // 变异 M1080-L
                    : control is not null"""

DRAIN_UPDATES = "    public Task DrainUpdatesAsync() => _outputTail?.DrainAsync() ?? Task.CompletedTask;"
DRAIN_UPDATES_OFF = "    public Task DrainUpdatesAsync() => Task.CompletedTask;  // 变异 M1080-M"

MUTATIONS = [
    ("M1080-A", SESSION, CFG_OPTIONS, CFG_OPTIONS_OFF, {T_CFG}),
    ("M1080-B", SESSION, SET_CONFIG, SET_CONFIG_OFF, {T_CFG, T_WCFG}),
    ("M1080-C", SESSION, TOPOLOGY_CLOSING, TOPOLOGY_CLOSING_OFF, {T_CFG}),
    ("M1080-D", SESSION, TOPOLOGY_DELIVER, TOPOLOGY_DELIVER_OFF, {T_ORD, T_WTOP}),
    ("M1080-E", TAIL, TAIL_NOTIFY, TAIL_NOTIFY_OFF, {T_ORD, T_WTOP}),
    ("M1080-F", TAIL, TAIL_PREVIOUS, TAIL_PREVIOUS_OFF, {T_ORD}),
    ("M1080-G", SESSION, OWNS_SESSION, OWNS_SESSION_OFF, {T_CFG}),
    ("M1080-H", SESSION, BIND_GUARD, BIND_GUARD_OFF, {T_CFG}),
    ("M1080-I", HANDLERS, NEW_BIND, NEW_BIND_OFF, {T_WCFG, T_WTOP}),
    ("M1080-J", HANDLERS, CLOSE_MARK, CLOSE_MARK_OFF, {T_WCFG}),
    ("M1080-K", HANDLERS, SET_OWNED, SET_OWNED_OFF, {T_WCFG}),
    ("M1080-L", HANDLERS, RESUME_OPTIONS, RESUME_OPTIONS_OFF,
     {"AcpResumeEndToEndTests.ColdContextResumeReadsTheHeaderFromTheRealPersistenceBackend"}),
    ("M1080-M", SESSION, DRAIN_UPDATES, DRAIN_UPDATES_OFF, {T_ORD}),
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1080")}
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
        and re.search(r"总计:\s*609", output) is not None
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
