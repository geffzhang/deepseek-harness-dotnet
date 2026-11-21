r"""§526 定向变异：hook matcher 方言判别与组选择（HookMatcher）。

只改 src/Dsh.Tools/HookMatcher.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 哨兵去掉、M2 claude 字面量正则放宽、M3 claude 字面量走子串、
M4 claude 字面量改择一为整串包含、M5 非字面量改锚定、M6 非法正则抛、
M7 诊断串去 mode、M8 诊断串字面引号、M9 groups=null 抛、
M10 空 hooks 组也选、M11 选择丢原引用、M12 方言诊断名互换。

用法：python porting/scripts/mut_hook_matcher.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"hm": REPO / "src/Dsh.Tools/HookMatcher.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T981": "HookMatcherTests.AbsentEmptyAndStarMatchEverything",
    "T982": "HookMatcherTests.ClaudeWordPatternIsALiteralExactMatch",
    "T983": "HookMatcherTests.ClaudePipePatternIsLiteralAlternation",
    "T984": "HookMatcherTests.ClaudeNonWordPatternFallsThroughToRegex",
    "T985": "HookMatcherTests.CodexWordPatternIsAnUnanchoredRegex",
    "T986": "HookMatcherTests.CodexRegexAlternationAndAnchorsWork",
    "T987": "HookMatcherTests.InvalidRegexIsANonMatchNeverThrows",
    "T988": "HookMatcherTests.DiagnosticAcceptsSentinelsLiteralsAndValidRegexes",
    "T989": "HookMatcherTests.DiagnosticReturnsAStableStringForInvalidRegexes",
    "T990": "HookMatcherTests.AbsentAndEmptyHookPointsSelectNoCommands",
    "T991": "HookMatcherTests.SelectsNonemptyMatchingGroupsInConfigOrderKeepingReferences",
    "T992": "HookMatcherTests.KeepsClaudeLiteralDistinctFromCodexRegex",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.HookMatcherTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

SENTINEL = '        matcher is null or "" or "*";'
SENTINEL_OFF = '        matcher is null;'
LITERAL_REGEX = '    private static readonly Regex ClaudeLiteral = new("^[A-Za-z0-9_|]+$", RegexOptions.CultureInvariant);'
LITERAL_REGEX_OFF = '    private static readonly Regex ClaudeLiteral = new("^\\\\w+$", RegexOptions.CultureInvariant);'
LITERAL_CONTAINS = "            return pattern.Split('|').Contains(query, StringComparer.Ordinal);"
LITERAL_CONTAINS_OFF = "            return query.Contains(pattern, StringComparison.Ordinal);"
ANCHORED = "            return new Regex(pattern, RegexOptions.CultureInvariant);"
ANCHORED_OFF = '            return new Regex("^" + pattern + "$", RegexOptions.CultureInvariant);'
INVALID_THROW = "        catch (ArgumentException)\n        {\n            return null;\n        }"
INVALID_THROW_OFF = "        catch (ArgumentException)\n        {\n            throw;\n        }"
DIAG_MODE = '            ? $"invalid {ModeName(mode)} regex matcher {ToJsonString(pattern)}"'
DIAG_MODE_OFF = '            ? $"invalid regex matcher {ToJsonString(pattern)}"'
GROUP_NULL = "        if (groups is null) return [];"
GROUP_NULL_OFF = "        if (groups is null) throw new ArgumentNullException(nameof(groups));"
GROUP_FILTER = "            .Where(group => group.Hooks.Count > 0 && Matches(group.Matcher, query, mode))"
GROUP_FILTER_OFF = "            .Where(group => Matches(group.Matcher, query, mode))"
GROUP_REF = "            .ToArray();"
GROUP_REF_OFF = "            .Select(group => new MatcherGroup(group.Matcher, group.Hooks)).ToArray();"
MODE_NAME = '        MatcherMode.ClaudeCode => "claude-code",'
MODE_NAME_OFF = '        MatcherMode.ClaudeCode => "codex",'

MUTATIONS = [
    ("M1", "hm", SENTINEL, SENTINEL_OFF, {"T981", "T988", "T991"}),
    ("M2", "hm", LITERAL_REGEX, LITERAL_REGEX_OFF, {"T983"}),
    ("M3", "hm", LITERAL_CONTAINS, LITERAL_CONTAINS_OFF, {"T982", "T983", "T992"}),
    ("M5", "hm", ANCHORED, ANCHORED_OFF, {"T985", "T992"}),
    ("M6", "hm", INVALID_THROW, INVALID_THROW_OFF, {"T987", "T989"}),
    ("M7", "hm", DIAG_MODE, DIAG_MODE_OFF, {"T989"}),
    ("M9", "hm", GROUP_NULL, GROUP_NULL_OFF, {"T990"}),
    ("M10", "hm", GROUP_FILTER, GROUP_FILTER_OFF, {"T991"}),
    ("M11", "hm", GROUP_REF, GROUP_REF_OFF, {"T991"}),
    ("M12", "hm", MODE_NAME, MODE_NAME_OFF, {"T989"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.HookMatcherTests"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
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
                (RAWS / f"mut526_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 14" in out for _, out in restore_outs)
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
