r"""§492 定向变异：私有 shell 生命周期文件的准备（判定 ＋ 启动参数 ＋ 脚本内容）。

只改 src/Dsh.Tools/ShellActivityIntegration.cs，只跑 Dsh.Tools.Tests.exe。

M1 去掉 shellActivity 判定、M2 去掉 win32 判定、M3 argv 段数改成 >=2、
M4 第二段判定改成 StartsWith、M5 可执行名按整串而不是 basename、
M6 quote 的撇号转义写成 \' 、M7 目录拼接口径改成总会补斜杠、
M8 bash argv 的 --rcfile 挪到 -i 之后、M9 zsh 环境覆盖改成整份替换（丢别的变量）、
M10 bash 脚本去掉 builtin 前缀、M11 bash 脚本把 >| 写成 >、
M12 bash 脚本去掉版本门、M13 bash 脚本去掉 readonly 探测、
M14 zsh 脚本第一行恒 unset、M15 zsh 脚本去掉子 shell 围栏、
M16 zsh 脚本把 unknown 分支写成 idle、M17 PS0 那行去掉末尾的闭合括号、
M18 状态词表把 unknown 映射成 idle、M19 basename 不忽略末尾斜杠。

用法：python porting/scripts/mut_shell_activity.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"sai": REPO / "src/Dsh.Tools/ShellActivityIntegration.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T675": "ShellActivityIntegrationTests.LeavesUnsupportedExecutablesPlatformsAndCustomLaunchArgumentsUntouched",
    "T676": "ShellActivityIntegrationTests.TheShellIsRecognizedByBaseNameOnly",
    "T677": "ShellActivityIntegrationTests.ThePosixQuoteEscapesAnApostropheByClosingAndReopening",
    "T678": "ShellActivityIntegrationTests.TheBashStartupScriptIsVerbatim",
    "T679": "ShellActivityIntegrationTests.TheBashScriptKeepsEveryGuardThatMakesItSafe",
    "T680": "ShellActivityIntegrationTests.TheZshStartupScriptIsVerbatimWhenZdotdirWasUnset",
    "T681": "ShellActivityIntegrationTests.TheZshScriptRestoresAQuotedOriginalZdotdirBeforeSourcing",
    "T682": "ShellActivityIntegrationTests.TheZshScriptKeepsEveryGuardThatMakesItSafe",
    "T683": "ShellActivityIntegrationTests.TheLaunchKeepsTheInteractiveFlagAndOnlyOverridesWhatItMust",
    "T684": "ShellActivityIntegrationTests.ThePrivateFileNamesAreTheUpstreamLiterals",
    "T685": "ShellActivityIntegrationTests.TheScriptPathsFollowThePrivateDirectory",
    "T686": "ShellActivityIntegrationTests.TheActivityStateVocabularyIsTheUpstreamLiterals",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.ShellActivityIntegrationTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 去掉 shellActivity 判定 ───────────────────────────────────────────
ACTIVITY_GATE = """        if (!spec.ShellActivity)
        {
            return false;
        }
"""
ACTIVITY_GATE_OFF = ""

# ── M2 去掉 win32 判定 ───────────────────────────────────────────────────
WIN32_GATE = """        if (string.Equals(platform, "win32", StringComparison.Ordinal))
        {
            return false;
        }
"""
WIN32_GATE_OFF = ""

# ── M5 可执行名按整串而不是 basename ─────────────────────────────────────
BASENAME_USE = "        return PosixBaseName(program) switch"
BASENAME_USE_OFF = "        return program switch"

# ── M6 quote 的撇号转义写成 \\' ─────────────────────────────────────────
QUOTE_BODY = """        return "'" + value.Replace("'", "'\\\\''", StringComparison.Ordinal) + "'";"""
QUOTE_BODY_OFF = """        return "'" + value.Replace("'", "\\\\'", StringComparison.Ordinal) + "'";"""

# ── M7 目录拼接口径改成总会补斜杠 ────────────────────────────────────────
JOIN_BODY = """        return left[^1] == '/' ? left + right : left + "/" + right;"""
JOIN_BODY_OFF = """        return left + "/" + right;"""

# ── M8 bash argv 的 --rcfile 挪到 -i 之后 ────────────────────────────────
BASH_ARGV = '        return [program, "--rcfile", JoinPosix(directory, BashRcFileName), "-i"];'
BASH_ARGV_OFF = '        return [program, "-i", "--rcfile", JoinPosix(directory, BashRcFileName)];'

# ── M9 zsh 环境覆盖改成整份替换 ──────────────────────────────────────────
ZSH_ENV = """        var result = new Dictionary<string, string>(environment, StringComparer.Ordinal)
        {
            ["ZDOTDIR"] = directory,
        };"""
ZSH_ENV_OFF = """        var result = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ZDOTDIR"] = directory,
        };"""

# ── M10 bash 脚本去掉 builtin 前缀 ───────────────────────────────────────
BASH_BUILTIN = '            "      builtin trap -p >| " + guards,'
BASH_BUILTIN_OFF = '            "      trap -p >| " + guards,'

# ── M11 bash 脚本把 >| 写成 > ────────────────────────────────────────────
BASH_CLOBBER = '            "      builtin trap -p >| " + guards,'
BASH_CLOBBER_OFF = '            "      builtin trap -p > " + guards,'

# ── M12 bash 脚本去掉版本门 ──────────────────────────────────────────────
BASH_VERSION = '            "if (( BASH_VERSINFO[0] > 4 || (BASH_VERSINFO[0] == 4 && BASH_VERSINFO[1] >= 4) )) && [[ ! $(declare -p PROMPT_COMMAND PS0 2>/dev/null) =~ declare\\\\ -[^[:space:]]*r ]]; then",'
BASH_VERSION_OFF = '            "if [[ ! $(declare -p PROMPT_COMMAND PS0 2>/dev/null) =~ declare\\\\ -[^[:space:]]*r ]]; then",'

# ── M13 bash 脚本去掉 readonly 探测 ──────────────────────────────────────
BASH_READONLY = '            "if (( BASH_VERSINFO[0] > 4 || (BASH_VERSINFO[0] == 4 && BASH_VERSINFO[1] >= 4) )) && [[ ! $(declare -p PROMPT_COMMAND PS0 2>/dev/null) =~ declare\\\\ -[^[:space:]]*r ]]; then",'
BASH_READONLY_OFF = '            "if (( BASH_VERSINFO[0] > 4 || (BASH_VERSINFO[0] == 4 && BASH_VERSINFO[1] >= 4) )); then",'

# ── M14 zsh 脚本第一行恒 unset ───────────────────────────────────────────
ZSH_FIRST = '            originalZdotdir is null ? "unset ZDOTDIR" : "ZDOTDIR=" + Quote(originalZdotdir),'
ZSH_FIRST_OFF = '            "unset ZDOTDIR",'

# ── M15 zsh 脚本去掉子 shell 围栏 ────────────────────────────────────────
ZSH_FENCE = '            "  (( ZSH_SUBSHELL == 0 && $$ == __dsh_shell_pid )) || return",'
ZSH_FENCE_OFF = '            "  :",'

# ── M16 zsh 脚本把 unknown 分支写成 idle ─────────────────────────────────
ZSH_UNKNOWN = '            "  elif [[ -s " + guards + " || -n ${(k)functions[(I)TRAP*]} ]]; then __dsh_shell_activity unknown",'
ZSH_UNKNOWN_OFF = '            "  elif [[ -s " + guards + " || -n ${(k)functions[(I)TRAP*]} ]]; then __dsh_shell_activity idle",'

# ── M17 PS0 那行去掉末尾的闭合括号 ───────────────────────────────────────
PS0_PAREN = '''            "  PS0+=" + Quote("$(builtin printf '%s:%s:busy' \\"$__dsh_shell_pid\\" \\"$__dsh_shell_sequence\\" >| " + state + ")"),'''
PS0_PAREN_OFF = '''            "  PS0+=" + Quote("$(builtin printf '%s:%s:busy' \\"$__dsh_shell_pid\\" \\"$__dsh_shell_sequence\\" >| " + state),'''

# ── M18 状态词表把 unknown 映射成 idle ───────────────────────────────────
STATE_WIRE = '        TerminalActivityState.Unknown => "unknown",'
STATE_WIRE_OFF = '        TerminalActivityState.Unknown => "idle",'

# ── M19 basename 不忽略末尾斜杠 ──────────────────────────────────────────
BASENAME_TRIM = """        var end = path.Length;
        while (end > 0 && path[end - 1] == '/')
        {
            end--;
        }"""
BASENAME_TRIM_OFF = """        var end = path.Length;"""

MUTATIONS = [
    # M1 去掉 shellActivity 判定 ⇒ `shellActivity: false` 也会集成。
    ("M1", "sai", ACTIVITY_GATE, ACTIVITY_GATE_OFF, {"T675"}),
    # M2 去掉 win32 判定 ⇒ win32 上也会集成（那套机制不存在）。
    ("M2", "sai", WIN32_GATE, WIN32_GATE_OFF, {"T675"}),
    # M5 按整串认可执行名 ⇒ 绝对路径全判成不认识。
    ("M5", "sai", BASENAME_USE, BASENAME_USE_OFF, {"T675", "T676"}),
    # M6 撇号转义写成 \' ⇒ 带撇号的 ZDOTDIR 在真 shell 里断成两段。
    ("M6", "sai", QUOTE_BODY, QUOTE_BODY_OFF, {"T677", "T678", "T679", "T681"}),
    # M7 目录拼接总补斜杠 ⇒ 末尾已带斜杠的目录拼出双斜杠。
    ("M7", "sai", JOIN_BODY, JOIN_BODY_OFF, {"T685"}),
    # M8 --rcfile 挪到 -i 之后 ⇒ bash 忽略 --rcfile，集成根本没被读。
    ("M8", "sai", BASH_ARGV, BASH_ARGV_OFF, {"T683", "T684"}),
    # M9 zsh 环境整份替换 ⇒ 用户的 PATH 等变量全丢。
    ("M9", "sai", ZSH_ENV, ZSH_ENV_OFF, {"T683"}),
    # M10 去掉 builtin ⇒ 被用户的同名函数劫持。
    ("M10", "sai", BASH_BUILTIN, BASH_BUILTIN_OFF, {"T678", "T679"}),
    # M11 >| 写成 > ⇒ 开了 noclobber 的 shell 写不进去。
    ("M11", "sai", BASH_CLOBBER, BASH_CLOBBER_OFF, {"T678", "T679"}),
    # M12 去掉版本门 ⇒ 低于 4.4 的 bash 装上去永不更新状态。
    ("M12", "sai", BASH_VERSION, BASH_VERSION_OFF, {"T678", "T679"}),
    # M13 去掉 readonly 探测 ⇒ 往 readonly 变量写让整个 shell 报错。
    ("M13", "sai", BASH_READONLY, BASH_READONLY_OFF, {"T678", "T679"}),
    # M14 zsh 第一行恒 unset ⇒ 原来设了 ZDOTDIR 的用户被凭空清掉。
    ("M14", "sai", ZSH_FIRST, ZSH_FIRST_OFF, {"T681", "T682"}),
    # M15 去掉子 shell 围栏 ⇒ 子 shell 的提示符被记成顶层转换。
    ("M15", "sai", ZSH_FENCE, ZSH_FENCE_OFF, {"T680", "T682"}),
    # M16 unknown 分支写成 idle ⇒ 有自定义陷阱时报「空闲」，回收路径会误伤。
    ("M16", "sai", ZSH_UNKNOWN, ZSH_UNKNOWN_OFF, {"T680", "T682"}),
    # M17 PS0 那行去掉闭合括号 ⇒ 提示符里是未闭合的命令替换。
    ("M17", "sai", PS0_PAREN, PS0_PAREN_OFF, {"T678", "T679"}),
    # M18 unknown 映射成 idle ⇒ 三态被折成两态。
    ("M18", "sai", STATE_WIRE, STATE_WIRE_OFF, {"T686"}),
    # M19 basename 不忽略末尾斜杠 ⇒ `/bin/zsh/` 认不出来。
    ("M19", "sai", BASENAME_TRIM, BASENAME_TRIM_OFF, {"T676"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT)], cwd=str(REPO), capture_output=True,
        text=True, encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def wait_writable(path: Path, attempts: int = 40) -> None:
    """等源文件不再被占用（MSBuild 节点偶尔还占着句柄）。"""
    for _ in range(attempts):
        try:
            with path.open("ab"):
                pass
            return
        except PermissionError:
            time.sleep(0.25)
    raise TimeoutError(f"{path} stayed locked")


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL[m] for m in FAIL_RE.findall(output) if m in BY_FULL}


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    payload = raw.encode("utf-8")
    last: Exception | None = None
    for attempt in range(12):
        try:
            path.write_bytes(payload)
            return
        except PermissionError as error:
            last = error
            time.sleep(0.25 * (attempt + 1))
    raise last if last is not None else RuntimeError("write failed")


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for row in MUTATIONS:
        label, key, anchor, replacement = row[0], row[1], row[2], row[3]
        count = originals[key].count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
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
        for row in mutations:
            label, key, anchor, replacement, expected = row[0], row[1], row[2], row[3], row[4]
            wait_writable(SOURCES[key])
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut492_{label}.log").write_text(outs[0][1], encoding="utf-8")
                actual = reds(outs[0][1]) & reds(outs[1][1])
                verdict = (
                    "TIMEOUT" if any(c == -1 for c, _ in outs)
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    wait_writable(path)
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            wait_writable(path)
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(2)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 642" in out for _, out in restore_outs)
        and not (reds(restore_outs[0][1]) & reds(restore_outs[1][1]))
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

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
