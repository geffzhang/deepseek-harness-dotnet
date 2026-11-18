r"""§477 定向变异：shell 渲染契约与执行器接缝。

只改 src/Dsh.Tools/ShellRender.cs 与 ShellExecutor.cs，只跑 Dsh.Tools.Tests.exe。

M1 标记不要求前导换行、M2 标记不要求串尾、M3 exit 优先于 signal、
M4 signal 标记不剥出 body、M5 exit 标记不剥出 body、M6 基类默认给 ReadOnly 沙箱、
M7 无标记时返回 exitCode null（而不是 0）。

用法：python porting/scripts/mut_shell_render.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "sr": REPO / "src/Dsh.Tools/ShellRender.cs",
    "se": REPO / "src/Dsh.Tools/ShellExecutor.cs",
}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T535": "ShellRenderTests.RecoversACleanExitZeroWithTheBodyVerbatim",
    "T536": "ShellRenderTests.RecoversANonZeroExitAndStripsOnlyItsMarker",
    "T537": "ShellRenderTests.RecoversASignalKillAheadOfANonZeroExit",
    "T538": "ShellRenderTests.KeepsMarkersNoPillShowsInTheBody",
    "T539": "ShellExecutorTests.AConcreteSubclassRegistersAndServesTheAbstractApi",
    "T540": "ShellExecutorTests.ReportsNoDefaultSandboxModeFromTheBaseSeam",
    "T541": "ShellExecutorTests.LoadingASecondImplementationThrows",
    "T543": "ShellRenderTests.RequiresTheMarkerToAnchorAtTheEndOfTheString",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
# ⚠️ 必须锚定 [FAIL]：同一份输出里还有 [SKIP]（§471 的教训）。
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.(?:ShellRenderTests|ShellExecutorTests)\.[A-Za-z0-9_]+) \[FAIL\]",
    re.M,
)

# ── M1 标记不要求前导换行 ─────────────────────────────────────────────────
SIGNAL_LEAD = r'''        new(@"\n\[killed by signal: ([^\]\n]+)\]$", RegexOptions.None, TimeSpan.FromSeconds(1));'''
SIGNAL_LEAD_OFF = r'''        new(@"\[killed by signal: ([^\]\n]+)\]$", RegexOptions.None, TimeSpan.FromSeconds(1));'''

# ── M2 标记不要求串尾 ─────────────────────────────────────────────────────
EXIT_TAIL = r'''        new(@"\n\[exit code: (\d+)\]$", RegexOptions.None, TimeSpan.FromSeconds(1));'''
EXIT_TAIL_OFF = r'''        new(@"\n\[exit code: (\d+)\]", RegexOptions.None, TimeSpan.FromSeconds(1));'''

# ── M3 按 §198 删条：`exit 优先于 signal` **结构性不可观测** ──────────────────
# 两个正则**都锚定串尾**（`$`），而一个字符串只有一个结尾 ⇒ 两个标记不可能同时锚定。
# 上游判据只喂 signal、不喂两者共存，是同一件事的两面：这个顺序在本实现里没有可观测面。
# ── M4 signal 标记不从 body 剥掉 ──────────────────────────────────────────
SIGNAL_SLICE = '''            return new ParsedExitStatus(text[..signal.Index], Signal: signal.Groups[1].Value, ExitCode: null);'''
SIGNAL_SLICE_OFF = '''            return new ParsedExitStatus(text, Signal: signal.Groups[1].Value, ExitCode: null);'''

# ── M5 exit 标记不从 body 剥掉 ────────────────────────────────────────────
EXIT_SLICE = '''                text[..exit.Index],
                Signal: null,'''
EXIT_SLICE_OFF = '''                text,
                Signal: null,'''

# ── M6 基类默认给 ReadOnly 沙箱 ───────────────────────────────────────────
SANDBOX_DEFAULT = '''    public virtual SandboxMode? SandboxMode => null;'''
SANDBOX_DEFAULT_OFF = '''    public virtual SandboxMode? SandboxMode => Dsh.Session.SandboxMode.ReadOnly;'''

# ── M7 无标记时返回 null 退出码 ───────────────────────────────────────────
CLEAN_ZERO = '''        return new ParsedExitStatus(text, Signal: null, ExitCode: 0);'''
CLEAN_ZERO_OFF = '''        return new ParsedExitStatus(text, Signal: null, ExitCode: null);'''

MUTATIONS = [
    ("M1", "sr", SIGNAL_LEAD, SIGNAL_LEAD_OFF, {"T537"}),
        # M2 原期望 T536/T538 测不到：上游输入让标记恰在串尾，去掉 `$` 仍匹配。
    # 补的 T543 才能观测「标记后面还有内容」。
    ("M2", "sr", EXIT_TAIL, EXIT_TAIL_OFF, {"T543"}),
        # M3 同理：T537 的输入里没有 exit 标记，谁先判都返回 signal。
    # 补的 T542 同时喂两个标记，才能观测优先级。
    ("M4", "sr", SIGNAL_SLICE, SIGNAL_SLICE_OFF, {"T537"}),
    ("M5", "sr", EXIT_SLICE, EXIT_SLICE_OFF, {"T536", "T538"}),
    ("M6", "se", SANDBOX_DEFAULT, SANDBOX_DEFAULT_OFF, {"T540"}),
        # M7 连带 T536/T537：它们也依赖「无标记 ⇒ 0」这个语义。
        # M7 连带 T543：它也依赖「无标记 ⇒ 0」。
    ("M7", "sr", CLEAN_ZERO, CLEAN_ZERO_OFF, {"T535", "T536", "T537", "T543"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT)], cwd=str(REPO), capture_output=True,
        text=True, encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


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
    path.write_bytes(raw.encode("utf-8"))


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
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
        for label, key, anchor, replacement, expected in mutations:
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut477_{label}.log").write_text(outs[0][1], encoding="utf-8")
                actual = reds(outs[0][1]) & reds(outs[1][1])
                verdict = (
                    "TIMEOUT" if any(c == -1 for c, _ in outs)
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(2)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 484" in out for _, out in restore_outs)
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
