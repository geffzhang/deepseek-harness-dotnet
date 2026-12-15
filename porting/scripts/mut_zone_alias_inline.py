"""§1065 定向变异：时区别名表内联消除反射。

M1 把 SystemZone 的常量读取改回 GetManifestResourceStream 反射 → 反射护栏红。
M2 把表里一行别名写错 → 别名行为判据红。
M3 把整张表清空 → 别名行为判据红。

⚠️ M1 跑 Dsh.Architecture.Tests，M2/M3 跑 Dsh.Desktop.Host.Tests；两个工程都要先 build 再 test。
用法：python porting/scripts/mut_zone_alias_inline.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "systemzone": REPO / "src/Dsh.Desktop.Host/SubagentPromptRequest.cs",
    "table": REPO / "src/Dsh.Desktop.Host/BrowserZones.cs",
}
ARCH_PROJECT = REPO / "test/Dsh.Architecture.Tests/Dsh.Architecture.Tests.csproj"
HOST_PROJECT = REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj"

GUARD = "ReflectionConfinementTests.OnlyTheAllowedSourceAssembliesUseReflection"
ALIAS = ["InlinedZoneAliasesResolveThroughRealRpc"]

ARCH_FAIL_RE = re.compile(
    r"\[xUnit\.net[^\]]*\]\s+"
    r"(Dsh\.Architecture\.Tests\.[A-Za-z0-9_.]+)"
    r"(?:\([^\n]*\))?\s+\[FAIL\]"
)
HOST_FAIL_RE = re.compile(
    r"\[xUnit\.net[^\]]*\]\s+"
    r"(Dsh\.Desktop\.Host\.Tests\.[A-Za-z0-9_.]+)"
    r"(?:\([^\n]*\))?\s+\[FAIL\]"
)

# M1：把常量读取改回嵌入资源反射，重新引入 System.Reflection.Assembly TypeRef。
READ = "            using var reader = new StringReader(BrowserZones.Data);\n"
READ_OFF = (
    "            using var reader = new StreamReader(typeof(SystemZone).Assembly.GetManifestResourceStream(\"Dsh.Desktop.Host.BrowserZones\")\n"
    "                ?? throw new InvalidOperationException(\"Missing browser time-zone data\"));\n"
)

# M2：把一行别名写错（Timbuktu 的规范名不再是 Bamako）。
ALIAS_LINE = "        Africa/Timbuktu=Africa/Bamako\n"
ALIAS_LINE_OFF = "        Africa/Timbuktu=Africa/Mutant\n"

# M3：把整张表删到只剩一行（raw string 至少要有一行，清空会 CS9002 编译失败不算有效红）。
TABLE_START = "    internal const string Data =\n        \"\"\"\n"
TABLE_END = "        \"\"\";\n"
TABLE_STUB = "        UTC=UTC\n"


def table_body(text: str) -> str:
    """取出表数据区间（含首尾换行）用于整体删除。"""
    start = text.index(TABLE_START) + len(TABLE_START)
    end = text.index(TABLE_END, start)
    return text[start:end]


MUTATIONS: list[tuple[str, str, str]] = [
    ("M1", "arch", GUARD),
    ("M2", "host", "aliases"),
    ("M3", "host", "aliases"),
]


def apply(label: str, current: dict[str, str]) -> None:
    if label == "M1":
        current["systemzone"] = current["systemzone"].replace(READ, READ_OFF, 1)
    elif label == "M2":
        current["table"] = current["table"].replace(ALIAS_LINE, ALIAS_LINE_OFF, 1)
    elif label == "M3":
        body = table_body(current["table"])
        current["table"] = current["table"].replace(body, TABLE_STUB, 1)


def build(project: Path) -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(project), "-c", "Debug", "--no-restore", "--nologo",
         "-m:1", "-nodeReuse:false"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all(project: Path) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            ["dotnet", "test", str(project), "-c", "Debug", "--no-build", "--no-restore",
             "--nologo", "-m:1", "-nodeReuse:false"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return proc.returncode, proc.stdout + proc.stderr


def reds(output: str, project: Path) -> set[str]:
    regex = ARCH_FAIL_RE if project == ARCH_PROJECT else HOST_FAIL_RE
    return set(regex.findall(output))


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    path.write_bytes(raw.encode("utf-8"))


def anchor_check(originals: dict[str, str]) -> int:
    problems = 0
    if originals["systemzone"].count(READ) != 1:
        print("ANCHOR M1: READ must hit exactly once")
        problems += 1
    if originals["table"].count(ALIAS_LINE) != 1:
        print("ANCHOR M2: ALIAS_LINE must hit exactly once")
        problems += 1
    body = table_body(originals["table"])
    if len(body.splitlines()) != 554:
        print(f"ANCHOR M3: expected 554 table rows, got {len(body.splitlines())}")
        problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
    else:
        print("ANCHOR CHECK OK")
    return problems


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}
    if anchor_check(originals):
        return 2
    if "--check" in sys.argv:
        return 0

    only = ""
    if "--only" in sys.argv:
        only = sys.argv[sys.argv.index("--only") + 1]
    mutations = [row for row in MUTATIONS if not only or row[0] == only]

    rows: list[tuple[str, str, bool, set[str]]] = []
    try:
        for label, project_key, expected_key in mutations:
            current = dict(originals)
            apply(label, current)
            for key, path in SOURCES.items():
                write(path, current[key])

            project = ARCH_PROJECT if project_key == "arch" else HOST_PROJECT
            rc, out = build(project)
            if rc != 0:
                rows.append((label, project_key, False, {"INVALID_BUILD"}))
                print(f"{label}: BUILD-FAIL")
                continue
            trc, tout = run_all(project)
            found = reds(tout, project)
            names = set(found)
            if expected_key == GUARD:
                ok = any("OnlyTheAllowedSourceAssembliesUseReflection" in n for n in names)
            else:
                ok = any("InlinedZoneAliasesResolveThroughRealRpc" in n for n in names)
            rows.append((label, project_key, ok, names))
            print(f"{label}: {'DISCRIMINATING' if ok else 'NOT-DISCRIMINATING'} reds={sorted(names)}")
    finally:
        for key, path in SOURCES.items():
            write(path, originals[key])
        # 变异改的是生产源码，恢复后必须重新 build 两个工程再跑全量。
        for project in (ARCH_PROJECT, HOST_PROJECT):
            rc, _ = build(project)
            print(f"RESTORE BUILD {project.name}: rc={rc}")

    bad = [label for label, _, ok, _ in rows if not ok]
    if bad:
        print(f"FAILED DISCRIMINATION: {', '.join(bad)}")
        return 1
    print(f"ALL DISCRIMINATING: {', '.join(label for label, _, _, _ in rows)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
