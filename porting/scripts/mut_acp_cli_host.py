r"""§1049 定向变异：acp 接受档到薄入口的判据各有牙齿。

判据：
- Dsh.Cli.Tests.AcpAppStartupTests（9 条）
- Dsh.Acp.Tests.AcpCliHostTests（2 条）

M1049-A CLI 把接受档路由写成别的 profile → CLI 路由判据红。
M1049-B 薄入口不装 sessions → AcpProcessHost fail-loud → 初始化判据红。
M1049-C 薄入口不装 agents → AcpProcessHost fail-loud → 初始化判据红。
M1049-D 薄入口不等 EOF → 输入失败不上抛判据红。
M1049-E 薄入口 EOF 后返回错误码 → 初始化判据红。

用法：python porting/scripts/mut_acp_cli_host.py [M1049-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
CLI = REPO / "src/Dsh.Cli/DshCli.cs"
HOST = REPO / "src/Dsh.Acp/AcpCliHost.cs"
CLI_PROJECT = REPO / "test/Dsh.Cli.Tests/Dsh.Cli.Tests.csproj"
HOST_PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

CLI_ROUTE = "Dsh.Cli.Tests.AcpAppStartupTests.CliPassesAcceptedAcpInvocationToTheAcpHost"
HOST_INIT = "Dsh.Acp.Tests.AcpCliHostTests.CliHostInstallsRequiredServicesAndAnswersInitializeOnEof"
HOST_FAIL = "Dsh.Acp.Tests.AcpCliHostTests.CliHostPropagatesInputFailureToTheCaller"

# ---- A: CLI 接受档必须把 acp 这一格交给 ACP 宿主 ----
CALL_ACP = r'''                    var call = new AcpCliInvocation(profile.Profile, profile.Args);
'''
CALL_WRONG = r'''                    var call = new AcpCliInvocation("headless", profile.Args);
'''

# ---- B/C: 两个必需服务都要装 ----
INSTALL_SESSIONS = r'''        await ctx.Plugin(SessionStore.Plugin).AwaitAsync().ConfigureAwait(false);
'''
INSTALL_SESSIONS_OFF = r'''        // sessions plugin removed
'''
INSTALL_AGENTS = r'''        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync().ConfigureAwait(false);
'''
INSTALL_AGENTS_OFF = r'''        // agents plugin removed
'''

# ---- D: 必须等输入 EOF ----
WAIT_EXIT = r'''            await host.WaitForExitAsync().ConfigureAwait(false);
'''
WAIT_EXIT_OFF = r'''            // exit wait removed
'''

# ---- E: 成功 EOF 必须给 0 ----
ZERO = r'''            return 0;
'''
ONE = r'''            return 1;
'''

MUTATIONS = [
    ("M1049-A", CLI, CALL_ACP, CALL_WRONG, {CLI_ROUTE}),
    ("M1049-B", HOST, INSTALL_SESSIONS, INSTALL_SESSIONS_OFF, {HOST_INIT, HOST_FAIL}),
    ("M1049-C", HOST, INSTALL_AGENTS, INSTALL_AGENTS_OFF, {HOST_INIT, HOST_FAIL}),
    ("M1049-D", HOST, WAIT_EXIT, WAIT_EXIT_OFF, {HOST_FAIL}),
    ("M1049-E", HOST, ZERO, ONE, {HOST_INIT}),
]

FAIL_RE = re.compile(r"失败\s+(Dsh\.\w+\.Tests\.\w+Tests\.\w+)")

PROJECT_BY_PATH = {CLI: CLI_PROJECT, HOST: HOST_PROJECT}
FILTER_BY_PATH = {
    CLI: "FullyQualifiedName~AcpAppStartupTests",
    HOST: "FullyQualifiedName~AcpCliHostTests",
}
TOTAL_BY_PATH = {CLI_PROJECT: "9", HOST_PROJECT: "2"}


def read(path: Path) -> tuple[str, str]:
    raw = path.read_bytes()
    newline = "\r\n" if b"\r\n" in raw else "\n"
    return raw.decode("utf-8").replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    payload = text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")
    tmp = path.with_name(path.name + ".muttmp")
    tmp.write_bytes(payload)
    os.replace(tmp, path)


def build(project: Path) -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(project), "--nologo", "--no-restore"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


PROJECT_PATH_TO_SOURCE = {CLI_PROJECT: CLI, HOST_PROJECT: HOST}


def run(project: Path) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            ["dotnet", "test", str(project), "--no-build",
             "--filter", FILTER_BY_PATH[PROJECT_PATH_TO_SOURCE[project]],
             "--logger", "console;verbosity=minimal"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=90,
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

    only = {arg for arg in sys.argv[1:] if arg.startswith("M1049")}
    rows = []
    try:
        for label, path, old, new, expected in MUTATIONS:
            if only and label not in only:
                continue
            project = PROJECT_BY_PATH[path]
            base, newline = originals[path]
            mutated = base.replace(old, new, 1)
            if mutated == base:
                rows.append((label, expected, set(), "NOOP"))
                continue
            write(path, mutated, newline)
            try:
                code, out = build(project)
                if code != 0:
                    rows.append((label, expected, set(), "INVALID_BUILD"))
                    print(f"{label} INVALID_BUILD\n{out[-900:]}")
                    continue
                run_code, output = run(project)
                (LOGDIR / f"mut1049_{label}.log").write_text(output, encoding="utf-8")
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

    baseline_ok = True
    for project in (CLI_PROJECT, HOST_PROJECT):
        code, out = build(project)
        run_code, output = run(project) if code == 0 else (1, "")
        ok = (
            code == 0 and run_code == 0
            and "已通过!" in output
            and "失败:     0" in output
            and f"总计:     {TOTAL_BY_PATH[project]}" in output
        )
        print(f"RESTORE {project.name} build={code} run={run_code} baseline_ok={ok}")
        if not ok:
            print(out[-800:])
            print(output[-800:])
        baseline_ok &= ok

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
