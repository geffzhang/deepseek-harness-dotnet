"""§430 定向变异：证明 `Dsh.Acp` 0 工程第一格的三条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.Acp.Tests.exe`（§430 三条 ＋ §431 五条 ＋ §432 五条 ＋ §433 四条 ＋ §434 五条 ＝ **22 条**）/
`[FAIL]` 未映射全名计入 `extra` /
每轮双跑 exe 取红单交集（§252）+ 一次 TIMEOUT 自愈重跑（§261）。

⚠️ 只改一个生产文件 `src/Dsh.Acp/AcpCodec.cs`。
M1–M7 逐个改写七个显式分支；M8 打 `_ => EndTurn`（上游 `default`
的等价落点，由测试程序集派生的开放变体走到）；M9/M10 打 `Wire()`
的逐字映射。M1/M5 是最窄证据（只红 T1），M7/M8 只红 T3。

不做进变异表的两个观察点（写进当日日记，不当判别性证据）：
`ArgumentNullException.ThrowIfNull(reason)` 与 `Wire` 的
`_ => throw new ArgumentOutOfRangeException(...)` 都没有上游判据对应物，
改掉是绿的；本片刻意不为凑数造没有上游对应物的断言。

用法：python porting/scripts/mut_acp_codec.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "codec": REPO / "src/Dsh.Acp/AcpCodec.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T128": "AcpCodecTests.AllSixLiveTurnEndingsMapToTheirAcpStopReason",
    "T129": "AcpCodecTests.AbortedIsOrdinaryQuiescenceWhileInterruptedIsCancelled",
    "T130": "AcpCodecTests.SeedOnlyVariantsAndErrorPayloadsNeverChangeTheMapping",
}
BY_FULL = {"Dsh.Acp.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

# 本片只有三条判据，且是纯映射，没有已知偶发族；如出现按 §252 三重证伪后再动。
UNSTABLE: set[str] = set()

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "codec",
     "            CompletedTurnEnd => AcpStopReason.EndTurn,\n",
     "            CompletedTurnEnd => AcpStopReason.Cancelled,\n",
     {'T128'}),
    ("M2", "codec",
     "            MaxTokensTurnEnd => AcpStopReason.MaxTokens,\n",
     "            MaxTokensTurnEnd => AcpStopReason.EndTurn,\n",
     {'T128', 'T129', 'T130'}),
    ("M3", "codec",
     "            AbortedTurnEnd => AcpStopReason.EndTurn,\n",
     "            AbortedTurnEnd => AcpStopReason.Cancelled,\n",
     {'T128', 'T129'}),
    ("M4", "codec",
     "            InterruptedTurnEnd => AcpStopReason.Cancelled,\n",
     "            InterruptedTurnEnd => AcpStopReason.EndTurn,\n",
     {'T128', 'T129', 'T130'}),
    ("M5", "codec",
     "            BlockedTurnEnd => AcpStopReason.EndTurn,\n",
     "            BlockedTurnEnd => AcpStopReason.Cancelled,\n",
     {'T128'}),
    ("M6", "codec",
     "            ErrorTurnEnd => AcpStopReason.EndTurn,\n",
     "            ErrorTurnEnd => AcpStopReason.Cancelled,\n",
     {'T128', 'T130'}),
    ("M7", "codec",
     "            ForkedTurnEnd => AcpStopReason.EndTurn,\n",
     "            ForkedTurnEnd => AcpStopReason.MaxTokens,\n",
     {'T130'}),
    ("M8", "codec",
     "            _ => AcpStopReason.EndTurn,\n",
     "            _ => AcpStopReason.Cancelled,\n",
     {'T130'}),
    ("M9", "codec",
     "        AcpStopReason.MaxTokens => MaxTokensWire,\n",
     "        AcpStopReason.MaxTokens => EndTurnWire,\n",
     {'T128', 'T129', 'T130'}),
    ("M10", "codec",
     "        AcpStopReason.Cancelled => CancelledWire,\n",
     "        AcpStopReason.Cancelled => EndTurnWire,\n",
     {'T128', 'T129', 'T130'}),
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
                (RAWS / f"mut430_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut430_{label}_timeout1.log").write_text(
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
        and "Total: 32" in restore_output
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
