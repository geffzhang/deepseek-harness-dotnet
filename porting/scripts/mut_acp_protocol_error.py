"""§614 定向变异：证明 ACP 协议错误与失败分类的十条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.Acp.Tests.exe` / `[FAIL]` 未映射全名计入 `extra`。

⚠️ 只改一个生产文件 `src/Dsh.Acp/AcpProtocolError.cs`。

本片钉的是「谁的错」这条分界线（`-32602` 调用方给错 / `-32603` 宿主坏了），
不是「多严重」。三个变异各打一处：
M1 把两个码写成同一个（**会让所有分类判据变成平凡绿**，这是最该防的一类）；
M2 把 MCP 配置失败算成宿主的；
M3 不再透传已分类的异常（再包一层）。

用法：python porting/scripts/mut_acp_protocol_error.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "pe": REPO / "src/Dsh.Acp/AcpProtocolError.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T140": "AcpProtocolErrorTests.InvalidParamsCarriesTheJsonRpcCode",
    "T141": "AcpProtocolErrorTests.InternalCarriesTheJsonRpcCode",
    "T142": "AcpProtocolErrorTests.TheTwoCodesAreDistinct",
    "T143": "AcpProtocolErrorTests.IsInvalidParamsTellsTheCallerWhichKind",
    "T144": "AcpProtocolErrorTests.AnMcpConfigFailureIsTheCallersFault",
    "T145": "AcpProtocolErrorTests.AnModelConfigFailureIsTheCallersFault",
    "T146": "AcpProtocolErrorTests.AnUnknownFailureIsTheHostsProblem",
    "T147": "AcpProtocolErrorTests.AnAlreadyClassifiedErrorPassesThroughUnchanged",
    "T148": "AcpProtocolErrorTests.TheDetailIsCarriedVerbatim",
    "T149": "AcpProtocolErrorTests.NullArgumentsAreRejected",
}
BY_FULL = {"Dsh.Acp.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

# 本片是纯映射，无已知偶发族。
UNSTABLE: set[str] = set()

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "pe",
     "    public const int InvalidParamsCode = -32602;\n",
     "    public const int InvalidParamsCode = -32603;\n",
     {'T140', 'T142', 'T143', 'T144', 'T145', 'T146'}),
    ("M2", "pe",
     "            AcpMcpConfigException mcp => InvalidParams(mcp.Message),\n",
     "            AcpMcpConfigException mcp => Internal(mcp.Message),\n",
     {'T144'}),
    ("M3", "pe",
     "            AcpRequestException protocol => protocol,\n",
     "            AcpRequestException protocol => Internal(protocol.Message),\n",
     {'T147'}),
]

BUILD_TIMEOUT = 600


def run(cmd: list[str], cwd: Path, timeout: int) -> subprocess.CompletedProcess[str]:
    return subprocess.run(cmd, cwd=str(cwd), capture_output=True, text=True, timeout=timeout)


def original_bytes(rel: Path) -> bytes:
    return rel.read_bytes()


def build(quiet: bool = True) -> int:
    result = run(["dotnet", "build", str(PROJECT), "--no-restore", "-v", "q"], REPO, BUILD_TIMEOUT)
    if not quiet and result.returncode != 0:
        print(result.stdout[-3000:], result.stderr[-2000:])
    return result.returncode


def run_tests() -> tuple[set[str], str]:
    result = run([str(EXE)], REPO, 300)
    text = result.stdout + result.stderr
    reds: set[str] = set()
    for full in FAIL_RE.findall(text):
        reds.add(BY_FULL.get(full, full))
    return reds, text


def check_anchors() -> int:
    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
        path = SOURCES[key]
        raw = path.read_bytes().decode("utf-8")
        hits = raw.count(anchor)
        if hits != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {hits}")
            problems += 1
        if anchor == replacement:
            print(f"ANCHOR {label}: replacement equals anchor")
            problems += 1
    # 标签表覆盖检查：本片判据必须全部有编号。
    src = (REPO / "test/Dsh.Acp.Tests/AcpProtocolErrorTests.cs").read_text(encoding="utf-8")
    declared = set(re.findall(r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\(", src))
    tagged = {name.split(".")[-1] for name in TESTS.values()}
    missing = declared - tagged
    if missing:
        print("TAGS these test methods have no tag (their failures would be silently dropped): "
              + ", ".join(sorted(missing)))
        problems += 1
    if problems == 0:
        print("ANCHOR CHECK OK")
    else:
        print(f"ANCHOR CHECK problems={problems}")
    return problems


def main() -> int:
    args = sys.argv[1:]
    if "--check" in args:
        return 1 if check_anchors() else 0

    only = None
    if "--only" in args:
        only = args[args.index("--only") + 1]

    if check_anchors():
        return 1

    if build() != 0:
        print("base build failed; nothing to do")
        return 1

    baseline, text = run_tests()
    if not declared_ok(baseline):
        print("baseline not clean; aborting")
        return 1
    print(f"BASELINE green; expected={len(TESTS)}")

    verdicts: list[tuple[str, set[str], set[str], bool]] = []
    for label, key, anchor, replacement, expected in MUTATIONS:
        if only and label != only:
            continue
        path = SOURCES[key]
        saved = original_bytes(path)
        try:
            raw = saved.decode("utf-8")
            path.write_bytes(raw.replace(anchor, replacement, 1).encode("utf-8"))
            if build() != 0:
                verdicts.append((label, expected, set(), False))
                print(f"{label}: BUILD-FAIL")
                continue
            reds, _ = run_tests()
            verdicts.append((label, expected, reds, True))
        finally:
            path.write_bytes(saved)
            build()

    print("")
    print("=== VERDICT TABLE ===")
    for label, expected, actual, built in verdicts:
        missed = expected - actual
        extra = actual - expected
        ok = built and not missed and not extra
        print(f"{label}: {'RED' if actual else 'GREEN'} expected={sorted(expected)} "
              f"actual={sorted(actual)} missed={sorted(missed)} extra={sorted(extra)} "
              f"{'OK' if ok else 'NOT-DISCRIMINATING'}")
    return 0


def declared_ok(baseline: set[str]) -> bool:
    """基线上不该有红：本片判据全是纯函数，没有依赖顺序或时钟的。"""
    return not baseline


if __name__ == "__main__":
    raise SystemExit(main())
