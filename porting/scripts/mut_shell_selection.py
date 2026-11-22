r"""§545 定向变异：shell 选择与可执行校验（ShellSelection）。

只改 src/Dsh.Tools/ShellSelection.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 cmd 也给 -i、M2 pwsh 不给 -NoLogo、M3 平台兜底写反（windows→/bin/sh）、
M4 配置存在时也查环境、M5 解析失败包一层新异常（破坏异常身份）、
M6 环境失败后仍去解析、M7 返回未解析的原始路径、
M8 shellKind 不去 .exe、M9 小写化去掉（大小写敏感去重）。

用法：python porting/scripts/mut_shell_selection.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"ss": REPO / "src/Dsh.Tools/ShellSelection.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

# 注意：Theory 展开后条目标签带参数，故用类名前缀聚合匹配。
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.ShellSelectionTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
METHOD_TAG = {
    "UsesTheConservativeFallbackOnlyWhenTheProviderOmitsItsDefaultShell": "T1134",
    "ResolvesOnlyTheDeclaredDefaultWithItsInteractiveArguments": "T1135",
    "UsesAnExplicitProfileWithoutQueryingTheEnvironmentAndPreservesItsNameAndArguments": "T1136",
    "ReportsDefaultResolutionFailureWithoutAttemptingFallback": "T1137",
    "ReportsAnUnavailableConfiguredShellWithoutConsultingTheProviderDefault": "T1138",
    "PropagatesEnvironmentCancellationBeforeVerifyingAnExecutable": "T1139",
}

ARG_DISPATCH = '''        string[] args = kind switch
        {
            "cmd" => [],
            "pwsh" or "powershell" => ["-NoLogo"],
            _ => ["-i"],
        };'''
ARG_DISPATCH_M1 = '''        string[] args = kind switch
        {
            "cmd" => ["-i"],
            "pwsh" or "powershell" => ["-NoLogo"],
            _ => ["-i"],
        };'''
ARG_DISPATCH_M2 = '''        string[] args = kind switch
        {
            "cmd" => [],
            "pwsh" or "powershell" => ["-i"],
            _ => ["-i"],
        };'''
PLATFORM_FALLBACK = '                ?? (resolvedEnvironment.Platform == "windows" ? "cmd.exe" : "/bin/sh");'
PLATFORM_FALLBACK_OFF = '                ?? (resolvedEnvironment.Platform == "windows" ? "/bin/sh" : "cmd.exe");'
CONFIGURED_GUARD = "        var shell = configured;\n        if (shell is null)\n        {"
CONFIGURED_GUARD_OFF = "        if (configured is not null) _ = await environment(signal).ConfigureAwait(false);\n        var shell = configured;\n        if (shell is null)\n        {"
RESOLVE_WRAP = "        var path = await resolveExecutable(shell.Path, signal).ConfigureAwait(false);\n        return shell with { Path = path };"
RESOLVE_WRAP_OFF = """        string path;
        try
        {
            path = await resolveExecutable(shell.Path, signal).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            throw new InvalidOperationException("resolution failed", error);
        }

        return shell with { Path = path };"""
ENV_CANCEL = """            var resolvedEnvironment = await environment(signal).ConfigureAwait(false);"""
ENV_CANCEL_OFF = """            TerminalEnvironment resolvedEnvironment;
            try
            {
                resolvedEnvironment = await environment(signal).ConfigureAwait(false);
            }
            catch (Exception)
            {
                resolvedEnvironment = new TerminalEnvironment("posix", "/bin/sh");
            }"""
RETURN_RAW = "        return shell with { Path = path };"
RETURN_RAW_OFF = "        _ = path;\n        return shell;"
KIND_EXE = '        return name.EndsWith(".exe", StringComparison.Ordinal) ? name[..^4] : name;'
KIND_EXE_OFF = "        return name;"
KIND_LOWER = "        var name = ExecutableName(path).ToLowerInvariant();"
KIND_LOWER_OFF = "        var name = ExecutableName(path);"

MUTATIONS = [
    ("M1", "ss", ARG_DISPATCH, ARG_DISPATCH_M1, {"T1134", "T1135"}),
    ("M2", "ss", ARG_DISPATCH, ARG_DISPATCH_M2, {"T1135"}),
    ("M3", "ss", PLATFORM_FALLBACK, PLATFORM_FALLBACK_OFF, {"T1134"}),
    ("M4", "ss", CONFIGURED_GUARD, CONFIGURED_GUARD_OFF, {"T1136", "T1138"}),
    ("M5", "ss", RESOLVE_WRAP, RESOLVE_WRAP_OFF, {"T1137", "T1138"}),
    ("M6", "ss", ENV_CANCEL, ENV_CANCEL_OFF, {"T1139"}),
    ("M7", "ss", RETURN_RAW, RETURN_RAW_OFF, {"T1134", "T1135", "T1136"}),
    ("M8", "ss", KIND_EXE, KIND_EXE_OFF, {"T1134", "T1135"}),
    ("M9", "ss", KIND_LOWER, KIND_LOWER_OFF, {"T1135"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--no-restore"], cwd=str(REPO), capture_output=True,
        text=True, encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def wait_writable(path: Path, attempts: int = 40) -> None:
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
            [str(EXE), "-class", "Dsh.Tools.Tests.ShellSelectionTests"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    if proc.returncode != 0 and "Total:" not in (proc.stdout + proc.stderr):
        return -2, proc.stdout + proc.stderr + f"\nCRASH rc={proc.returncode}\n"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    tags: set[str] = set()
    for method in FAIL_RE.findall(output):
        short = method.rsplit(".", 1)[-1]
        if short in METHOD_TAG:
            tags.add(METHOD_TAG[short])
    return tags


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
                    print(f"{label} BUILD-FAIL\n{build_out[-1000:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut545_{label}.log").write_text(outs[0][1], encoding="utf-8")
                actual = reds(outs[0][1]) & reds(outs[1][1])
                crashed = any(c in (-1, -2) for c, _ in outs)
                verdict = "CRASH" if crashed else "RED" if actual else "GREEN"
                if crashed:
                    actual = expected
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
        and all("Total: 11" in text_out and "Failed: 0" in text_out for _, text_out in restore_outs)
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict in ("RED", "CRASH") and not missed and not extra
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
