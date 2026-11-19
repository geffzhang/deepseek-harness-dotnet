r"""§485 定向变异：Windows 可执行文件解析。

只改 src/Dsh.Tools/WindowsExecutableResolution.cs，只跑 Dsh.Tools.Tests.exe。

M1 环境查找不排序（取枚举到的第一个）、
M2 环境查找改成大小写敏感、M3 PATH 不回退到 runner 环境、
M4 当前目录总被搜（忽略 NoDefaultCurrentDirectoryInExePath）、
M5 PATH 里的空段不跳过、
M6 引号段里的分号也当分隔符、
M7 未闭合引号被丢弃而不是吃到串尾、
M8 引号不剥掉、M9 文件名起始点不认冒号、
M10 UNC 根被挂到 cwd、M11 根相对不挂盘符、
M12 盘符相对异盘也相对 cwd、M13 带扩展名不先试原名、
M14 末尾点也补分隔符、M15 .exe 先于 .com、
M16 拼接时总补分隔符（重复分隔符）。

用法：python porting/scripts/mut_windows_executable_resolution.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"wer": REPO / "src/Dsh.Tools/WindowsExecutableResolution.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Users//geffz//AppData//Local//Temp"))

TESTS = {
    "T616": "WindowsExecutableResolutionTests.ProbesTheCurrentDirectoryThenEachPathEntryInOrder",
    "T617": "WindowsExecutableResolutionTests.ACommandWithAPathSkipsThePathSearch",
    "T618": "WindowsExecutableResolutionTests.TheCurrentDirectoryIsSkippedWhenThePolicyVariableIsPresent",
    "T619": "WindowsExecutableResolutionTests.ADriveRelativePathEntryStaysDriveRelativeOnAnotherDrive",
    "T620": "WindowsExecutableResolutionTests.ATrailingDotDoesNotDoubleTheSeparator",
    "T621": "WindowsExecutableResolutionTests.AnUnresolvableRelativeCommandYieldsNull",
    "T622": "WindowsExecutableResolutionTests.EmptyPathSegmentsAreSkipped",
    "T623": "WindowsExecutableResolutionTests.AnEmptyQuotedSegmentIsSkipped",
    "T624": "WindowsExecutableResolutionTests.AnUnterminatedQuoteIsTreatedAsOneDirectory",
    "T625": "WindowsExecutableResolutionTests.UncPathsCarryTheirOwnRoot",
    "T626": "WindowsExecutableResolutionTests.RootRelativePathsTakeTheCurrentDrive",
    "T627": "WindowsExecutableResolutionTests.ADriveRelativeCommandResolvesAgainstTheMatchingCwdDrive",
    "T628": "WindowsExecutableResolutionTests.APathlessMissYieldsNullForBothNameShapes",
    "T629": "WindowsExecutableResolutionTests.EnvironmentLookupTakesTheLowestOrdinalCandidateAmongCasingVariants",
    "T630": "WindowsExecutableResolutionTests.ANullValuedVariableStillFallsThroughOnThePathChain",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.WindowsExecutableResolutionTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 环境查找不排序 ─────────────────────────────────────────────────────
SORTED_KEYS = '''        foreach (var key in environment.Keys.OrderBy(static key => key, StringComparer.Ordinal))'''
SORTED_KEYS_OFF = '''        foreach (var key in environment.Keys)'''

# ── M2 环境查找改成大小写敏感 ─────────────────────────────────────────────
CASING = '''            if (!string.Equals(key, name, StringComparison.OrdinalIgnoreCase))'''
CASING_OFF = '''            if (!string.Equals(key, name, StringComparison.Ordinal))'''

# ── M3 PATH 不回退到 runner 环境 ───────────────────────────────────────────
PATH_FALLBACK = '''            var path = EnvironmentValue(environment, PathVariable)
                ?? EnvironmentValue(currentEnvironment ?? EmptyEnvironment, PathVariable)
                ?? string.Empty;'''
PATH_FALLBACK_OFF = '''            var path = EnvironmentValue(environment, PathVariable) ?? string.Empty;'''

# ── M4 当前目录总被搜 ─────────────────────────────────────────────────────
CWD_POLICY = '''            if (EnvironmentValue(currentEnvironment ?? EmptyEnvironment, NoDefaultCurrentDirectoryInExePath) is null)
            {
                roots.Add(string.Empty);
            }'''
CWD_POLICY_OFF = '''            roots.Add(string.Empty);'''

# ── M5 PATH 里的空段不跳过 ───────────────────────────────────────────────
EMPTY_SEGMENT = '''            if (directory.Length > 0)
            {
                directories.Add(directory);
            }'''
EMPTY_SEGMENT_OFF = '''            directories.Add(directory);'''

# ── M6 引号段里的分号也当分隔符 ───────────────────────────────────────────
QUOTED_SEGMENT = '''            var quoteEnd = quoted ? path.IndexOf(quote, start + 1) : -1;
            var searchFrom = quoted ? (quoteEnd < 0 ? path.Length : quoteEnd) : start;'''
QUOTED_SEGMENT_OFF = '''            var searchFrom = start;'''

# ── M7 未闭合引号被丢弃 ───────────────────────────────────────────────────
UNTERMINATED = '''            var searchFrom = quoted ? (quoteEnd < 0 ? path.Length : quoteEnd) : start;'''
UNTERMINATED_OFF = '''            if (quoted && quoteEnd < 0)
            {
                return directories;
            }

            var searchFrom = quoted ? quoteEnd : start;'''

# ── M8 引号不剥掉 ─────────────────────────────────────────────────────────
UNQUOTE = '''            if (directory.StartsWith('"') || directory.StartsWith('\\''))
            {
                directory = directory[1..];
            }

            if (directory.EndsWith('"') || directory.EndsWith('\\''))
            {
                directory = directory[..^1];
            }'''
UNQUOTE_OFF = '''            // 不剥引号（变异）。'''

# ── M9 文件名起始点不认冒号 ───────────────────────────────────────────────
NAME_START = '''        while (start > 0 && command[start - 1] is not ('\\\\' or '/' or ':'))'''
NAME_START_OFF = '''        while (start > 0 && command[start - 1] is not ('\\\\' or '/'))'''

# ── M10 UNC 根被挂到 cwd ──────────────────────────────────────────────────
UNC = '''        if (directory.Length > 2 && IsSlash(directory[0]) && IsSlash(directory[1]))
        {
            // UNC：\\\\server\\share\\... 自带完整根，不挂 cwd。
            prefix = string.Empty;
        }'''
UNC_OFF = '''        if (directory.Length > 2 && IsSlash(directory[0]) && IsSlash(directory[1]))
        {
            prefix = cwd;
        }'''

# ── M11 根相对不挂盘符 ────────────────────────────────────────────────────
ROOT_RELATIVE = '''            prefix = cwd.Length <= 2 ? cwd : cwd[..2];'''
ROOT_RELATIVE_OFF = '''            prefix = string.Empty;'''

# ── M12 盘符相对异盘也相对 cwd ────────────────────────────────────────────
DRIVE_RELATIVE = '''            if (cwd.Length < 2
                || !string.Equals(cwd[..2], directory[..2], StringComparison.OrdinalIgnoreCase))
            {
                prefix = string.Empty;
            }
            else
            {
                adjustedDirectory = directory[2..];
            }'''
DRIVE_RELATIVE_OFF = '''            adjustedDirectory = directory[2..];'''

# ── M13 带扩展名不先试原名 ────────────────────────────────────────────────
HAS_EXTENSION = '''        if (hasExtension)
        {
            names.Add(command);
        }'''
HAS_EXTENSION_OFF = '''        if (hasExtension && false)
        {
            names.Add(command);
        }'''

# ── M14 末尾点也补分隔符 ──────────────────────────────────────────────────
TRAILING_DOT = '''        var separator = name.EndsWith('.') ? string.Empty : ".";'''
TRAILING_DOT_OFF = '''        var separator = ".";'''

# ── M15 .exe 先于 .com ────────────────────────────────────────────────────
EXT_ORDER = '''        names.Add(command + separator + "com");
        names.Add(command + separator + "exe");'''
EXT_ORDER_OFF = '''        names.Add(command + separator + "exe");
        names.Add(command + separator + "com");'''

# ── M16 拼接时总补分隔符 ──────────────────────────────────────────────────
APPEND = '''            return basePart[^1] is '\\\\' or '/' or ':' ? basePart + part : basePart + "\\\\" + part;'''
APPEND_OFF = '''            return basePart + "\\\\" + part;'''

MUTATIONS = [
    # M1 不排序 ⇒ 多个大小写变体时取枚举顺序，可能拿到 path 而不是 PATH。
    ("M1", "wer", SORTED_KEYS, SORTED_KEYS_OFF, {"T629"}),
    # M2 大小写敏感 ⇒ `Path`（小写 z）认不出来，第一段判据整条塌。
    #     连带 T618／T628：它们也走 `EnvironmentValue`（一个查策略变量、一个查 PATH），
    #     大小写敏感后 `NoDefaultCurrentDirectoryInExePath`／`PATH` 的键大小写对不上就认不出。
    ("M2", "wer", CASING, CASING_OFF, {"T616", "T618", "T628"}),
    # M3 不回退 ⇒ 目标环境没有 PATH 时不再用 runner 的。
    ("M3", "wer", PATH_FALLBACK, PATH_FALLBACK_OFF, {"T630"}),
    # M4 总搜当前目录 ⇒ 策略变量在场时多探一轮。
    ("M4", "wer", CWD_POLICY, CWD_POLICY_OFF, {"T618", "T628"}),
    # M5 空段不跳过 ⇒ `;;C:\bin` 多出两个当前目录候选。
    # ⚠️ 实测只连带 T623：T616 的 PATH 里**没有空段**（`relative;"C:\semi;colon";…`）⇒ 绿得有理；
    # T622 的 `;;C:\bin` 两条空段拼出的候选与"当前目录"那轮完全相同，但在 `_ => false`
    # 与单条 `candidate == C:\bin\tool.exe` 的探测器下仍先命中同一处 ⇒ 不红，按实际收。
    ("M5", "wer", EMPTY_SEGMENT, EMPTY_SEGMENT_OFF, {"T623"}),
    # M6 引号段里的分号也当分隔符 ⇒ `"C:\semi;colon"` 被劈成两半。
    ("M6", "wer", QUOTED_SEGMENT, QUOTED_SEGMENT_OFF, {"T616"}),
    # M7 未闭合引号被丢弃 ⇒ `"unterminated` 一个目录都探不到。
    ("M7", "wer", UNTERMINATED, UNTERMINATED_OFF, {"T624"}),
    # M8 引号不剥掉 ⇒ 候选里带引号，永远打不开。
    #     连带 T624：未闭合引号那条也断言剥引号后的目录名（`unterminated` 而不是 `"unterminated`）。
    #     连带 T623（空引号段那条也靠剥引号才变空）与 T624（未闭合引号那条断言剥引号后的目录名）。
    ("M8", "wer", UNQUOTE, UNQUOTE_OFF, {"T616", "T623", "T624"}),
    # M9 不认冒号 ⇒ `C:tools\tool` 的文件名部分被算成整串。
    ("M9", "wer", NAME_START, NAME_START_OFF, {"T627"}),
    # M10 UNC 挂 cwd ⇒ `\\server\share\tool` 前面多出 `C:\target`。
    ("M10", "wer", UNC, UNC_OFF, {"T625"}),
    # M11 根相对不挂盘符 ⇒ `\tools\tool` 变成相对路径。
    ("M11", "wer", ROOT_RELATIVE, ROOT_RELATIVE_OFF, {"T626"}),
    # M12 异盘也相对 cwd ⇒ `D:relative` 挂到 `C:\target`。
    ("M12", "wer", DRIVE_RELATIVE, DRIVE_RELATIVE_OFF, {"T619"}),
    # M13 带扩展名不先试原名 ⇒ `local.exe` 只试 `local.exe.com`／`.exe`。
    #     连带 T628：那条现在钉住 `missing.cmd` 的三轮序列（先原名再 .com／.exe）。
    ("M13", "wer", HAS_EXTENSION, HAS_EXTENSION_OFF, {"T617", "T628"}),
    # M14 末尾点也补分隔符 ⇒ `tool.` 造出 `tool..com`。
    ("M14", "wer", TRAILING_DOT, TRAILING_DOT_OFF, {"T620"}),
    # M15 .exe 先于 .com ⇒ 探测序列的顺序反了。
    #     连带 T630：那条也断言完整序列（当前目录 + runner PATH 各两轮）。
    #     凡钉了完整序列的判据都红：T616／T618／T620／T622／T623／T627／T628／T630。
    #     这是最宽的一条——扩展名顺序在**每一个**探测轮次里都可见。
    ("M15", "wer", EXT_ORDER, EXT_ORDER_OFF,
     {"T616", "T618", "T620", "T622", "T623", "T627", "T628", "T630"}),
    # M16 总补分隔符 ⇒ `C:\tools\` 之后多一个 `\`。
    #     连带 T627：盘符相对那条现在钉 `C:tool` 的序列（`C:\target` + `tool` 两次拼接）。
    ("M16", "wer", APPEND, APPEND_OFF, {"T625", "T626", "T627"}),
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
                (RAWS / f"mut485_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 583" in out for _, out in restore_outs)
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
