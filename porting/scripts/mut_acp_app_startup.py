r"""§1048 定向变异：acp-app 启动准入判据各有牙齿。

判据：Dsh.Cli.Tests.AcpAppStartupTests（9 条，含 Theory 两例）。

M1048-A 帮助只在单参数时生效 → `--help --bogus` 判据红。
M1048-B 未知选项也被当成接受 → 纯判定与 CLI 早分派两条判据红。
M1048-C 接受后不绑 stdin EOF → 就绪/寿命判据红。
M1048-D CLI 去掉 acp 早分派 → 帮助/错误进入 profile 启动链，两条判据红。

用法：python porting/scripts/mut_acp_app_startup.py [M1048-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
STARTUP = REPO / "src/Dsh.Cli/AcpAppStartup.cs"
CLI = REPO / "src/Dsh.Cli/DshCli.cs"
PROJECT = REPO / "test/Dsh.Cli.Tests/Dsh.Cli.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

HELP = "HelpWinsEvenWhenAnotherTokenFollowsIt"
UNKNOWN = "UnknownOptionGoesToStderrWithExitOne"
ACCEPT = "AcceptedInvocationPublishesReadinessAndBindsStdinEof"
CLI_HELP = "CliDispatchesHelpBeforeProfileBootAndWithoutClaimingStdin"
CLI_UNKNOWN = "CliDispatchesUnknownOptionToStderrBeforeProfileBoot"

# ---- A: 帮助必须优先于其它 token ----
HELP_ANY = r'''        if (args.Any(static arg => arg is "-h" or "--help"))
'''
HELP_SINGLE = r'''        if (args.Count == 1 && (args[0] is "-h" or "--help"))
'''

# ---- B: 未知选项不许当成接受 ----
ACCEPT_EMPTY = r'''        if (args.Count == 0)
        {
            return new Decision(true, 0, string.Empty, false);
        }
'''
ACCEPT_ALL = r'''        if (args.Count >= 0)
        {
            return new Decision(true, 0, string.Empty, false);
        }
'''

# ---- C: 接受后必须绑 stdin 寿命 ----
BIND_STDIN = r'''            Cmdline.ExitOnStdinEnd(ctx, StdinEffectLabel);
'''
BIND_STDIN_OFF = r'''            // stdin lifetime binding removed
'''

# ---- D: CLI 必须先分派帮助/错误 ----
EARLY_DISPATCH = r'''                if (string.Equals(profile.Profile, "acp", StringComparison.Ordinal))
                {
                    var decision = AcpAppStartup.Decide(profile.Args);
                    if (!decision.Accepted)
                    {
                        await AcpAppStartup.WriterOf(decision)
                            .WriteAsync(decision.Text).ConfigureAwait(false);
                        return decision.ExitCode;
                    }
                }
'''
EARLY_DISPATCH_OFF = r'''                // early acp dispatch removed
'''

MUTATIONS = [
    ("M1048-A", STARTUP, HELP_ANY, HELP_SINGLE, {HELP}),
    ("M1048-B", STARTUP, ACCEPT_EMPTY, ACCEPT_ALL, {UNKNOWN, CLI_UNKNOWN}),
    ("M1048-C", STARTUP, BIND_STDIN, BIND_STDIN_OFF, {ACCEPT}),
    ("M1048-D", CLI, EARLY_DISPATCH, EARLY_DISPATCH_OFF, {CLI_HELP, CLI_UNKNOWN}),
]

FAIL_RE = re.compile(r"失败\s+Dsh\.Cli\.Tests\.AcpAppStartupTests\.(\w+)")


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
             "--filter", "FullyQualifiedName~AcpAppStartupTests",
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

    only = {arg for arg in sys.argv[1:] if arg.startswith("M1048")}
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
                (LOGDIR / f"mut1048_{label}.log").write_text(output, encoding="utf-8")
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
        and "已通过!" in output and "失败:     0" in output and "总计:     9" in output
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
