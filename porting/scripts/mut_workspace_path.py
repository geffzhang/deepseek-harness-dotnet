"""§455 定向变异：工作区路径与文件地址（util/workspace-path）。

只改 src/Dsh.Infra/WorkspacePath.cs，只跑 Dsh.Infra.Tests.exe。
M1 打 Windows 风格判定、M2 打 resolve 的分隔符选择、M3 打家目录缩写的根替换、
M4 打 title 的尾分隔符、M5 打 parts 的「纯分隔符」分支、M6 打相对化的前缀门、
M7 打 encodeURIComponent 的保留集、M8 打 UNC 的空首段、M9 打盘符判定、
M10 打 parse 的 PATH 拼装、M11 打 fileMediaUrl 的控制字符门。

⚠️ 本片脚本与 §450–§454 共用 Dsh.Infra.Tests 工程，必须串行。
⚠️ 本片不做进变异表的分支：util/partial-json.ts（666 行、留作独立片）。

用法：python porting/scripts/mut_workspace_path.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "wp": REPO / "src/Dsh.Infra/WorkspacePath.cs",
}
PROJECT = REPO / "test/Dsh.Infra.Tests/Dsh.Infra.Tests.csproj"
EXE = REPO / "test/Dsh.Infra.Tests/bin/Debug/net11.0/Dsh.Infra.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T276": "WorkspacePathTests.AddressesEveryPathBySessionAndKeepsAbsolutePathsOutsideTheWorkspace",
    "T277": "WorkspacePathTests.RoundTripsAParentRelativeAddress",
    "T278": "WorkspacePathTests.ClassifiesPosixDriveAndUncPathsAsAbsolute",
    "T279": "WorkspacePathTests.ResolvesRelativePathsWithoutChangingAbsolutePaths",
    "T280": "WorkspacePathTests.KeepsWindowsDriveRootAndDirectoryJoinsFullyQualified",
    "T281": "WorkspacePathTests.AbbreviatesOnlyDescendantsOfAPosixHome",
    "T282": "WorkspacePathTests.ReadsTheFinalPathSegmentOnBothStyles",
    "T283": "WorkspacePathTests.SplitsAPathForDisplayAfterTheLastSeparator",
    "T284": "WorkspacePathTests.MakesASeparatorLessOrSeparatorOnlyPathAllName",
    "T285": "WorkspacePathTests.DisplaysRelativeToCwdOnlyWithinThatWorkspace",
    "T286": "WorkspacePathTests.RoundTripsASessionRelativePathWithEncodedSegments",
    "T287": "WorkspacePathTests.DropsALeadingDotSlashAndNamesTheRootWithAnEmptyPath",
    "T288": "WorkspacePathTests.RoundTripsTheAbsolutePathInASessionAddress",
    "T289": "WorkspacePathTests.GivesTheSameAbsolutePathDifferentAddressesInDifferentSessions",
    "T290": "WorkspacePathTests.KeepsTheSessionIdAndTheUnresolvedPath",
    "T291": "WorkspacePathTests.KeepsTheUnresolvedAbsolutePathWithoutASession",
    "T292": "WorkspacePathTests.DecodesOnceWithoutResolvingDotSegments",
    "T293": "WorkspacePathTests.IgnoresTheLiteralSuffixWithoutConsumingEncodedFilenameCharacters",
    "T294": "WorkspacePathTests.RoundTripsAnAbsolutePosixPathWithTheLeadingSlashDropped",
    "T295": "WorkspacePathTests.RoundTripsAnAbsoluteWindowsDrivePath",
    "T296": "WorkspacePathTests.KeepsUncPathIdentityInAnAbsoluteAddress",
    "T297": "WorkspacePathTests.DecodesEitherSpellingOfAPathSegment",
    "T298": "WorkspacePathTests.RejectsEveryMalformedAddress",
    "T299": "WorkspacePathTests.PreservesTheDecodedNativePathUnderAMountedApplication",
    "T300": "WorkspacePathTests.RejectsANonLocalOrInvalidPath",
    "T301": "WorkspacePathTests.ServesDecodedNativePathsThroughTheDesktopApplication",
    "T302": "WorkspacePathTests.RejectsAnUnsupportedApplicationBase",
}
BY_FULL = {"Dsh.Infra.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Infra\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

# ── Windows 风格判定 ──────────────────────────────────────────────────────
WINDOWS_STYLE = "        || value.StartsWith(\"\\\\\\\\\", StringComparison.Ordinal);\n"
WINDOWS_STYLE_OFF = "        || false && value.StartsWith(\"\\\\\\\\\", StringComparison.Ordinal);\n"

# ── resolve 的分隔符选择 ─────────────────────────────────────────────────
SEPARATOR = "        var separator = IsWindowsStylePath(cwd) && cwd.Contains('\\\\') ? '\\\\' : '/';\n"
SEPARATOR_OFF = "        var separator = IsWindowsStylePath(cwd) ? '\\\\' : '/';\n"

# ── 家目录缩写的根替换 ────────────────────────────────────────────────────
HOME_DESCENDANT = "        return path.StartsWith(root + \"/\", StringComparison.Ordinal)\n"
HOME_DESCENDANT_OFF = "        return path.StartsWith(root, StringComparison.Ordinal)\n"

# ── title 的尾分隔符 ──────────────────────────────────────────────────────
TITLE_TRIM = "        var trimmed = TrimTrailingSeparators(path);\n        var separator = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\\\'));\n"
TITLE_TRIM_OFF = "        var trimmed = path;\n        var separator = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\\\'));\n"

# ── parts 的「纯分隔符」分支 ──────────────────────────────────────────────
PARTS_EMPTY = (
    "        var trimmed = TrimTrailingSeparators(path);\n"
    "        if (trimmed.Length == 0)\n"
    "        {\n"
    "            return (string.Empty, path);\n"
    "        }\n"
)
PARTS_EMPTY_OFF = (
    "        var trimmed = TrimTrailingSeparators(path);\n"
    "        if (trimmed.Length == 0 && false)\n"
    "        {\n"
    "            return (string.Empty, path);\n"
    "        }\n"
)

# ── 相对化的前缀门 ────────────────────────────────────────────────────────
RELATIVIZE_GATE = "        return text.StartsWith(root + \"/\", StringComparison.Ordinal)\n"
RELATIVIZE_GATE_OFF = "        return text.StartsWith(root, StringComparison.Ordinal)\n"

# ── encodeURIComponent 的保留集 ───────────────────────────────────────────
JS_UNRESERVED = "        || character is '-' or '_' or '.' or '!' or '~' or '*' or '\\'' or '(' or ')';\n"
# 收成 EscapeDataString 的集（少了 ! ' ( ) * 五个）⇒ 含那些字符的地址形状变。
JS_UNRESERVED_OFF = "        || character is '-' or '_' or '.' or '~';\n"

# ── UNC 的空首段 ──────────────────────────────────────────────────────────
UNC_MARK = "        return $\"{Prefix}absolute/{(unc ? \"/\" : string.Empty)}{EncodePath(absolute)}\";\n"
UNC_MARK_OFF = "        return $\"{Prefix}absolute/{EncodePath(absolute)}\";\n"

# ⚠️ 「盘符判定 `== 2` → `>= 2`」这一门**不可观测**：本片判据里没有
# `C:xx`（长度 > 2 的首段）形态的档，所以两种写法结果相同。
# 按 §198 删条并记账——上游也没有那一档判据。

# ── parse 的 PATH 拼装 ────────────────────────────────────────────────────
PARSE_POSIX_SLASH = "                IsDriveSegment(segments[0]) ? joined : \"/\" + joined);\n"
PARSE_POSIX_SLASH_OFF = "                false ? joined : \"/\" + joined);\n"

# ── fileMediaUrl 的控制字符门 ─────────────────────────────────────────────
CONTROL_CHAR = (
    "            if (character < 0x20 || character == 0x7f)\n"
    "            {\n"
    "                return true;\n"
    "            }\n"
)
CONTROL_CHAR_OFF = (
    "            if (character == 0x7f)\n"
    "            {\n"
    "                return true;\n"
    "            }\n"
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # Windows 风格判定：UNC 不再判绝对；按实测连带 T281（家目录缩写也查这条）。
    ("M1", "wp", WINDOWS_STYLE, WINDOWS_STYLE_OFF, {"T278", "T279", "T281"}),
    # 分隔符选择：C:/work/ 也走反斜杠。
    ("M2", "wp", SEPARATOR, SEPARATOR_OFF, {"T280"}),
    # 家目录根替换：/Users/u2 被误当后代。
    ("M3", "wp", HOME_DESCENDANT, HOME_DESCENDANT_OFF, {"T281"}),
    # title 不裁尾分隔符。
    ("M4", "wp", TITLE_TRIM, TITLE_TRIM_OFF, {"T282"}),
    # parts 的纯分隔符分支失效。
    ("M5", "wp", PARTS_EMPTY, PARTS_EMPTY_OFF, {"T284"}),
    # 相对化前缀门放宽：/work-other 被误判在其下。
    ("M6", "wp", RELATIVIZE_GATE, RELATIVIZE_GATE_OFF, {"T285"}),
    # 保留集收窄：`! ' ( ) *` 被编码。
    # ⚠️ 首轮 expects 空集、GREEN——上游没有直测那五个字符的判据；
    # 在 T286 内补一条「它们保持字面」的断言（不新增条数）后变红。
    ("M7", "wp", JS_UNRESERVED, JS_UNRESERVED_OFF, {"T286"}),
    # 绝对地址丢掉 UNC 标记；按实测连带 T291（那条也走绝对地址往返）。
    ("M8", "wp", UNC_MARK, UNC_MARK_OFF, {"T291", "T296"}),
    # parse 的 POSIX 前导斜杠丢失（恒加）；按实测连带 T295（盘符路径也走这条）。
    ("M10", "wp", PARSE_POSIX_SLASH, PARSE_POSIX_SLASH_OFF, {"T291", "T295"}),
    # 控制字符门收窄：只拒 DEL。
    ("M11", "wp", CONTROL_CHAR, CONTROL_CHAR_OFF, {"T300"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=180,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {
        BY_FULL.get(full, full)
        for full in FAIL_RE.findall(output)
        if full not in UNSTABLE
    }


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
                run_code, output = run_all()
                (RAWS / f"mut455_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                actual = reds(output) & reds(output_2)
                verdict = (
                    "TIMEOUT" if run_code == -1 or run_code_2 == -1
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
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    _, restore_output_2 = run_all() if restore_code == 0 else (1, "")
    restore_reds = reds(restore_output) & reds(restore_output_2)
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not restore_reds
        and "Total: 108" in restore_output
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")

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
