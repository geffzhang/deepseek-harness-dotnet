r"""§1076 定向变异：resume 端到端打通（真 JSONL 后端接进 ACP 最小链 + 组合期恢复选择）。

判据：Dsh.Acp.Tests 508 条中的 2 条 §1076 判据：

  T_COLD  AcpResumeEndToEndTests.ColdResumeRestoresHeaderSelectionAndMountsMcpIntoAgentScope
  T_RPC   AcpResumeEndToEndTests.CliHostCloseThenResumeRestoresFromTheRealBackend

回收三处「resume 无判据」盲区：
  §1073-D resume 委托不传 Setup（M1076-C）
  §1074-H resume 组合不传 Setup / 不挂 MCP（M1076-C／M1076-D）
  §1075-K WireFactory resume 丢弃共享选择（M1076-E）

  M1076-A  InstallAsync 不装 JSONL 后端（sessionsRoot 条件恒假） → 无盘可落/无后端可读。
  M1076-B  AcpCliHost 调 InstallAsync 时不传 sessionsRoot → 生产入口无后端。
  M1076-C  resume 委托不放 Setup（上游 setup 整格缺席） → 选择/MCP 都不装配。
  M1076-D  resume setup 把 mcpServers 换成空表 → 恢复的组合期不挂 MCP。
  M1076-E  resume setup 忽略传入的共享 ref（传 null） → 恢复选择写不进控制器 ref。
  M1076-F  组合期不从 agent.Session.RequestHeader() 读日志头（只留 fallback） → 恢复变兜底。
  M1076-G  读出的恢复选择不写回共享 ref → 作用域与控制器看到的不是恢复路由。
  M1076-H  AcpModelControl.Selected 退回只读私有 _selected → 外部写进 ref 的恢复路由不可见。
  M1076-I  PinTurn 不先把共享 ref 当前值存进 _selected → 恢复后首回合释放退回旧 selected。

不列入：
  · closeFlusher 接线（AcpProcessHost → SessionStore.FlushAsync）：disposeAgent 侧的 handle.CloseAsync
    也会排干写句柄，去掉它判据仍绿（无判别力）；保留为上游 close 顺序的显式接线。
  · DshCli 把 dshHomePath('sessions') 传给 AcpCliHost：生产路径，stub seam 之外无观察点。
  · CatalogGenerationFormat.CurrentVersion 归零：只被格式迁移路径（JsonlGeneration.PrepareAsync 的
    版本分支）消费，本轮两条 resume 判据走不到迁移分支（实测 FAKE_GREEN），故不列。

用法：python porting/scripts/mut_acp_resume_end_to_end.py [M1076-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
BOOTSTRAP = REPO / "src/Dsh.AgentLoop/AgentFactoryBootstrap.cs"
CLIHOST = REPO / "src/Dsh.Acp/AcpCliHost.cs"
SESSION = REPO / "src/Dsh.Acp/AcpSession.cs"
MODEL = REPO / "src/Dsh.Acp/AcpModelControl.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"

T_COLD = "AcpResumeEndToEndTests.ColdResumeRestoresHeaderSelectionAndMountsMcpIntoAgentScope"
T_RPC = "AcpResumeEndToEndTests.CliHostCloseThenResumeRestoresFromTheRealBackend"

BOOTSTRAP_ANCHOR = (
    "        if (sessionsRoot is not null\n"
    "            && ctx.Get<SessionPersistence>(SessionPersistence.ServiceName, strict: false) is null)\n"
    "        {\n"
    "            _ = new JsonlSessionPersistence(ctx, new JsonlBackendConfig(sessionsRoot), new CatalogGenerationFormat());\n"
    "        }"
)
BOOTSTRAP_OFF = (
    "        if (sessionsRoot is not null\n"
    "            && ctx.Get<SessionPersistence>(SessionPersistence.ServiceName, strict: false) is null\n"
    "            && DateTime.UtcNow.Ticks < 0)\n"
    "        {\n"
    "            _ = new JsonlSessionPersistence(ctx, new JsonlBackendConfig(sessionsRoot), new CatalogGenerationFormat());\n"
    "        }"
)

CLIHOST_ANCHOR = "                factoryFiber = await AgentFactoryBootstrap.InstallAsync(ctx, sessionsRoot).ConfigureAwait(false);"
CLIHOST_OFF = "                factoryFiber = await AgentFactoryBootstrap.InstallAsync(ctx).ConfigureAwait(false);"

RESUME_SETUP = (
    "                ResumeSessionId = new SessionId(sessionId),\n"
    "                AgentOptions = agentOptions,\n"
    "                Setup = ComposeSetup(\n"
    "                    agentOptions, mcpServers, cwd, mcpPlugin, selection, restoreSelectionFromSession: true),"
)
RESUME_SETUP_OFF = (
    "                ResumeSessionId = new SessionId(sessionId),\n"
    "                AgentOptions = agentOptions,"
)

RESUME_ARGS = "                    agentOptions, mcpServers, cwd, mcpPlugin, selection, restoreSelectionFromSession: true),"
RESUME_ARGS_NO_MCP = "                    agentOptions, [], cwd, mcpPlugin, selection, restoreSelectionFromSession: true),"
RESUME_ARGS_NO_SELECTION = "                    agentOptions, mcpServers, cwd, mcpPlugin, null, restoreSelectionFromSession: true),"

RESTORE_READ = "                var restored = AcpSessionSelection.Restore(agent.Session.RequestHeader(), installed.Current);"
RESTORE_READ_OFF = "                var restored = installed.Current;"

RESTORE_WRITE = (
    "                if (restored is not null)\n"
    "                {\n"
    "                    installed.Current = restored;\n"
    "                }"
)
RESTORE_WRITE_OFF = (
    "                if (restored is not null)\n"
    "                {\n"
    "                    _ = restored;\n"
    "                }"
)

SELECTED = "    private ModelSelection? Selected => _turnSelection is null ? _selection.Current : _selected;"
SELECTED_OFF = "    private ModelSelection? Selected => _selected;"

PIN_SNAPSHOT = (
    "        if (_turnSelection is null)\n"
    "        {\n"
    "            _selected = _selection.Current;\n"
    "        }"
)
PIN_SNAPSHOT_OFF = (
    "        if (_turnSelection is null && DateTime.UtcNow.Ticks < 0)\n"
    "        {\n"
    "            _selected = _selection.Current;\n"
    "        }"
)

MUTATIONS = [
    ("M1076-A", BOOTSTRAP, BOOTSTRAP_ANCHOR, BOOTSTRAP_OFF, {T_COLD, T_RPC}),
    ("M1076-B", CLIHOST, CLIHOST_ANCHOR, CLIHOST_OFF, {T_RPC}),
    ("M1076-C", SESSION, RESUME_SETUP, RESUME_SETUP_OFF, {T_COLD, T_RPC}),
    ("M1076-D", SESSION, RESUME_ARGS, RESUME_ARGS_NO_MCP, {T_COLD, T_RPC}),
    ("M1076-E", SESSION, RESUME_ARGS, RESUME_ARGS_NO_SELECTION, {T_COLD}),
    ("M1076-F", SESSION, RESTORE_READ, RESTORE_READ_OFF, {T_COLD}),
    ("M1076-G", SESSION, RESTORE_WRITE, RESTORE_WRITE_OFF, {T_COLD}),
    ("M1076-H", MODEL, SELECTED, SELECTED_OFF, {T_COLD}),
    ("M1076-I", MODEL, PIN_SNAPSHOT, PIN_SNAPSHOT_OFF, {T_COLD}),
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
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1076")}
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
    raise SystemExit(main())
