r"""§1047 定向变异：ACP 进程级装配判据各有牙齿。

判据：Dsh.Acp.Tests.AcpProcessHostTests（4 条）。

M1047-A runtime 不把 prompt 执行器交给桥 → 真 stdio prompt 判据红。
M1047-B 宿主 session/update 出口不写 stdout → 真 session/event 投影判据红。
M1047-C 不订输入 EOF → WaitForExitAsync 永不完成，两条 stdio 寿命判据同因红。
M1047-D sessions 服务缺席不再 fail-loud → 必需服务判据红。

注：prompt 执行器自己产出的 message chunk 走 AcpBridgeHost 内部 sink，
    不是本刀新增的宿主 session/event sink；B 的判据必须盯后者。

用法：python porting/scripts/mut_acp_process_host.py [M1047-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
RUNTIME = REPO / "src/Dsh.Acp/AcpBridgeRuntime.cs"
HOST = REPO / "src/Dsh.Acp/AcpProcessHost.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

PROMPT = "PromptExecutorReceivesRealStdioPromptAndMessageGoesToStdout"
LIFETIME = "StdioProcessHostAnswersInitializeAndCompletesOnEof"
SESSION_EVENT = "SessionEventProjectsToStdoutThroughTheProcessHostSink"
REQUIRED = "ProcessHostFailsLoudWhenRequiredHostServicesAreMissing"

# ---- A: runtime 不转发 prompt 执行器 ----
PROMPT_WIRE = r'''            promptExecutor: promptExecutor,
'''
PROMPT_OFF = r'''            promptExecutor: null,
'''

# ---- B: 宿主 session/update 出口丢掉 ----
WRITE_UPDATE = r'''            rpcOutput.Write(frame.ToJsonString(WireOptions) + "\n");
'''
WRITE_UPDATE_OFF = r'''            _ = frame;
'''

# ---- C: 不订输入 EOF ----
SUBSCRIBE_END = r'''        _input.End += OnInputEnd;
        _input.Error += OnInputError;
'''
SUBSCRIBE_END_OFF = r'''        _input.Error += OnInputError;
'''

# ---- D: 必需 sessions 服务缺席静默放行 ----
REQUIRE_SESSIONS = r'''        var sessions = context.Get<SessionStore>(SessionStore.ServiceName, strict: false)
            ?? throw new InvalidOperationException(
                "acp process host requires the sessions service; upstream inject declares it");
'''
REQUIRE_SESSIONS_OFF = r'''        var sessions = context.Get<SessionStore>(SessionStore.ServiceName, strict: false)!;
'''

MUTATIONS = [
    ("M1047-A", RUNTIME, PROMPT_WIRE, PROMPT_OFF, {PROMPT}),
    ("M1047-B", HOST, WRITE_UPDATE, WRITE_UPDATE_OFF, {SESSION_EVENT}),
    ("M1047-C", HOST, SUBSCRIBE_END, SUBSCRIBE_END_OFF, {LIFETIME, PROMPT}),
    ("M1047-D", HOST, REQUIRE_SESSIONS, REQUIRE_SESSIONS_OFF, {REQUIRED}),
]

FAIL_RE = re.compile(r"失败\s+Dsh\.Acp\.Tests\.AcpProcessHostTests\.(\w+)")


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
    try:
        proc = subprocess.run(
            ["dotnet", "test", str(PROJECT), "--no-build",
             "--filter", "FullyQualifiedName~AcpProcessHostTests",
             "--logger", "console;verbosity=minimal"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=60,
        )
        return proc.returncode, proc.stdout + proc.stderr
    except subprocess.TimeoutExpired as error:
        return -1, (error.stdout or "") + (error.stderr or "")


def red_methods(output: str) -> set[str]:
    found = set()
    for line in output.splitlines():
        if "失败 " in line or "[FAIL]" in line:
            match = FAIL_RE.search(line)
            if match:
                found.add(match.group(1))
    return found


def main() -> int:
    originals = {p: read(p) for p in {m[1] for m in MUTATIONS}}
    anchors = {label: originals[path][0].count(old) for label, path, old, _, _ in MUTATIONS}
    if any(v != 1 for v in anchors.values()):
        print(f"ANCHOR {anchors}")
        return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M1047")}
    rows = []
    try:
        for label, path, old, new, expected in MUTATIONS:
            if only and label not in only:
                continue
            base, newline = originals[path]
            mutated = base.replace(old, new, 1)
            if mutated == base:
                rows.append((label, expected, set(), "NOOP"))
                continue
            write(path, mutated, newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "INVALID_BUILD"))
                    print(f"{label} INVALID_BUILD\n{out[-900:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1047_{label}.log").write_text(output, encoding="utf-8")
                actual = red_methods(output)
                verdict = "TIMEOUT" if run_code < 0 else "RED" if actual else "FAKE_GREEN"
                missed = expected - actual
                rows.append((label, expected, actual, verdict, missed))
                print(f"{label} {verdict} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, base, newline)
    finally:
        for path, (text, newline) in originals.items():
            write(path, text, newline)

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0 and run_code == 0
        and "已通过!" in output and "失败:     0" in output and "总计:     4" in output
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-800:])
        print(output[-800:])

    ok = baseline_ok
    for row in rows:
        label, expected, actual, verdict, *rest = row
        missed = rest[0] if rest else expected
        good = verdict == "RED" and not missed
        ok &= good
        print(f"{label}: {verdict} missed={sorted(missed)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
