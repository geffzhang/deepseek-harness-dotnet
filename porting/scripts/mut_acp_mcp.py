"""§431 定向变异：证明 `Dsh.Acp` 第二格（MCP 声明映射）的五条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.Acp.Tests.exe`（22 条：§430 三条 + 本片五条 + §432 五条 + §433 四条 + §434 五条）/
`[FAIL]` 未映射全名计入 `extra` / 双跑 exe 取红单交集（§252）。

⚠️ 只改一个生产文件 `src/Dsh.Acp/AcpMcp.cs`。
M1/M2 打名称规范化（独立 SHA256 oracle 与 slug 截断）；
M3/M4 打 env 四档校验；M5/M6/M7 打 header 判重／URL／键保留；
M8 打 `__proto__` 的 token 准入；M9/M10 打带索引的 schema 失败包装。
每条 expected 都只含本片判据，既有三条 codec 判据不应出现在红单里。

不做进变异表的分支（写在当日日记，不当判别性证据）：
重复规范化服务名、相对 command 路径、其余 transport、header 非法字符、
非 ASCII 的 NFKD —— 上游 `mcp.spec.ts` 没有对应观察点，改掉是绿的；
按 §198 不为凑数造没有上游对应物的断言。

用法：python porting/scripts/mut_acp_mcp.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "mcp": REPO / "src/Dsh.Acp/AcpMcp.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T131": "AcpMcpTests.NormalizesHumanServerNamesAndPreservesBothStandardTransports",
    "T132": "AcpMcpTests.RejectsInvalidEnvironmentEntriesInEveryDocumentedShape",
    "T133": "AcpMcpTests.RejectsCaseInsensitiveDuplicateHeadersAndNonHttpUrls",
    "T134": "AcpMcpTests.KeepsPrototypeCollidingNamesAsOrdinaryDictionaryKeys",
    "T135": "AcpMcpTests.MapsProviderSchemaFailuresIntoIndexedDeclarationErrors",
}
BY_FULL = {"Dsh.Acp.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

ENV_ALL = (
    "            else if (\n"
    "                entry.Name.Length == 0\n"
    "                || entry.Name.Contains('=')\n"
    "                || entry.Name.Contains('\\0')\n"
    "                || entry.Value.Contains('\\0'))"
)
ENV_NO_EMPTY = (
    "            else if (\n"
    "                entry.Name.Contains('=')\n"
    "                || entry.Name.Contains('\\0')\n"
    "                || entry.Value.Contains('\\0'))"
)
ENV_NO_NUL = (
    "            else if (\n"
    "                entry.Name.Length == 0\n"
    "                || entry.Name.Contains('='))"
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "mcp",
     "            SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..8].ToLowerInvariant();\n",
     "            SHA256.HashData(Encoding.UTF8.GetBytes(\"constant\")))[..8].ToLowerInvariant();\n",
     {'T131'}),
    ("M2", "mcp",
     "        if (slug.Length > 20)\n"
     "        {\n"
     "            slug = slug[..20];\n"
     "        }\n",
     "        slug = slug[..Math.Min(8, slug.Length)];\n",
     {'T131'}),
    ("M3", "mcp", ENV_ALL, ENV_NO_EMPTY, {'T132'}),
    ("M4", "mcp", ENV_ALL, ENV_NO_NUL, {'T132'}),
    ("M5", "mcp",
     "            var identity = header ? entry.Name.ToLowerInvariant() : entry.Name;\n",
     "            var identity = entry.Name;\n",
     {'T133'}),
    ("M6", "mcp",
     "            throw new AcpMcpConfigException($\"{field} must be an absolute HTTP(S) URL\");\n",
     "            return;\n",
     {'T133'}),
    ("M7", "mcp",
     "            result[entry.Name] = entry.Value;\n",
     "            result[identity] = entry.Value;\n",
     # T1 也逐字判 `Authorization` 这个原名键 ⇒ 如实补进 expected，不收窄。
     {'T131', 'T133'}),
    ("M8", "mcp",
     "                or '-' or '.' or '^' or '_' or '`' or '|' or '~';\n",
     "                or '-' or '.' or '^' or '`' or '|' or '~';\n",
     {'T134'}),
    ("M9", "mcp",
     "                $\"mcpServers[{index}] is invalid: {error.Message}\");\n",
     "                $\"mcpServers[0] is invalid: {error.Message}\");\n",
     {'T135'}),
    ("M10", "mcp",
     "            throw new ArgumentException(\"args must be an array of strings\");\n",
     "            args = Array.Empty<string>();\n",
     {'T135'}),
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
            encoding="utf-8", errors="replace", timeout=120,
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
                (RAWS / f"mut431_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut431_{label}_timeout1.log").write_text(
                        output + "\n=== SECOND RUN ===\n" + output_2, encoding="utf-8")
                    run_code, output = run_all()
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
        and "Total: 54" in restore_output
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
