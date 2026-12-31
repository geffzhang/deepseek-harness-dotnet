r"""§1205 N037 外部 run 诊断 4096 字节截断（替代拒绝）加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.AgentLoop.Tests.SubagentDiagnosticsTests 与
Dsh.AgentLoop.Tests.SubagentExternalActivationTests），
仅 RESTORE 跑目标测试 exe 全量（1044）作为无隐藏 collateral 兜底。

变异设计（5 路，每路唯一锚点）：
- M1205-A：Limit 永不截断，超限也原样返回（T3253/T3254/T3256/端到端应红，T3255 正对照不红）。- M1205-B：整字回退的条件改成永假，前缀劈在 UTF-8 序列中间（T3254/T3256 应红）。
- M1205-C：截断结果不再附加可见后缀（T3253/T3254/T3256/端到端应红）。
- M1205-D：运行时入口不再 Normalize，保留 provider 原始诊断（端到端应红）。
- M1205-E：前缀不再预留后缀字节，截断结果超上限（T3253/T3254/T3256/端到端应红）。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
DIAGNOSTICS = REPO / "src/Dsh.AgentLoop/SubagentDiagnostics.cs"
RUNTIME = REPO / "src/Dsh.AgentLoop/SubagentRuntime.cs"

CLASSES = [
    "Dsh.AgentLoop.Tests.SubagentDiagnosticsTests",
    "Dsh.AgentLoop.Tests.SubagentExternalActivationTests",
]

MUTATIONS = [
    (
        "M1205-A", DIAGNOSTICS,
        "        if (bytes.Length <= MaxBytes)\n        {\n            return diagnostic;\n        }",
        "        if (bytes.Length <= MaxBytes || diagnostic.Length >= 0)\n        {\n            return diagnostic;\n        }",
        {"T3253TruncatesOversizedAsciiDiagnosticWithinTheByteLimitWithVisibleSuffix",
         "T3254TruncationFallsBackToAWholeUtf8CharacterBoundary",
         "T3256NormalizeTruncatesProviderDiagnosticsOnResult",
         "OversizedDiagnosticIsTruncatedAndResultStillSettles"},
    ),
    (
        "M1205-B", DIAGNOSTICS,
        "        while (prefixBytes > 0 && (bytes[prefixBytes] & 0b1100_0000) == 0b1000_0000)",
        "        while (prefixBytes > 0 && (bytes[prefixBytes] & 0b1100_0000) == 0b1111_1111)",
        {"T3254TruncationFallsBackToAWholeUtf8CharacterBoundary",
         "T3256NormalizeTruncatesProviderDiagnosticsOnResult"},
    ),
    (
        "M1205-C", DIAGNOSTICS,
        "        return Encoding.UTF8.GetString(bytes, 0, prefixBytes) + TruncationSuffix;",
        "        return Encoding.UTF8.GetString(bytes, 0, prefixBytes);",
        {"T3253TruncatesOversizedAsciiDiagnosticWithinTheByteLimitWithVisibleSuffix",
         "T3254TruncationFallsBackToAWholeUtf8CharacterBoundary",
         "T3256NormalizeTruncatesProviderDiagnosticsOnResult",
         "OversizedDiagnosticIsTruncatedAndResultStillSettles"},
    ),
    (
        "M1205-D", RUNTIME,
        "            result = SubagentDiagnostics.Normalize(await run.Result.ConfigureAwait(false));",
        "            result = await run.Result.ConfigureAwait(false);",
        {"OversizedDiagnosticIsTruncatedAndResultStillSettles"},
    ),
    (
        "M1205-E", DIAGNOSTICS,
        "        var prefixBytes = MaxBytes - Encoding.UTF8.GetByteCount(TruncationSuffix);",
        "        var prefixBytes = MaxBytes;",
        {"T3253TruncatesOversizedAsciiDiagnosticWithinTheByteLimitWithVisibleSuffix",
         "T3254TruncationFallsBackToAWholeUtf8CharacterBoundary",
         "T3256NormalizeTruncatesProviderDiagnosticsOnResult",
         "OversizedDiagnosticIsTruncatedAndResultStillSettles"},
    ),
]

FAIL_RE = re.compile(r"^\s+(Dsh\.AgentLoop\.Tests\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


def build() -> tuple[int, str, float]:
    started = time.monotonic()
    cmd = ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore",
           "-nodeReuse:false", "-p:UseSharedCompilation=false"]
    proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                          encoding="utf-8", errors="replace", timeout=600)
    return proc.returncode, proc.stdout + proc.stderr, time.monotonic() - started


def run_one(fast: bool, log_name: str) -> tuple[int, str, float, int | None]:
    cmd = [str(EXE)]
    if fast:
        for name in CLASSES:
            cmd += ["-class", name]
    started = time.monotonic()
    output = ""
    for attempt in range(2):
        try:
            proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                                  encoding="utf-8", errors="replace", timeout=420)
            output = proc.stdout + proc.stderr
            break
        except subprocess.TimeoutExpired:
            if attempt == 1:
                raise
            output = "TIMEOUT-RETRY"
    (LOGDIR / f"{log_name}.log").write_text(output, encoding="utf-8")
    match = re.search(r"Total:\s*(\d+),", output)
    return proc.returncode, output, time.monotonic() - started, (int(match.group(1)) if match else None)


def reds(output: str) -> set[str]:
    return {full.rsplit(".", 1)[-1] for full in FAIL_RE.findall(output)}


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        raw = handle.read()
    newline = "\r\n" if "\r\n" in raw else "\n"
    return raw.replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {path: read(path) for _, path, _, _, _ in MUTATIONS}
    for label, path, anchor, replacement, _ in MUTATIONS:
        hits = originals[path][0].count(anchor)
        if hits != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={hits} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    started = time.monotonic()
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, build_out, build_s = build()
                if code != 0:
                    rows.append((label, expected, None, "BUILD-FAIL", build_s, 0.0))
                    print(f"{label} BUILD-FAIL\n{build_out[-1000:]}")
                    continue
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1205_{label}_scope")
                actual = reds(output)
                verdict = "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict, build_s, run_s))
                print(f"{label} build={build_s:.1f}s run={run_s:.1f}s total={total} "
                      f"actual={sorted(actual)} expected={sorted(expected)}", flush=True)
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out, restore_build_s = build()
    restore_run_code, output, restore_run_s, baseline_total = run_one(fast=False, log_name="mut1205_RESTORE_full")
    baseline_reds = reds(output)
    restore_ok = restore_code == 0 and restore_run_code == 0 and not baseline_reds
    print(f"RESTORE build={restore_code} run={restore_run_code} baseline_ok={restore_ok} "
          f"build_s={restore_build_s:.1f}s run_s={restore_run_s:.1f}s "
          f"total={baseline_total} reds={sorted(baseline_reds)}", flush=True)
    if not restore_ok:
        print(restore_out[-800:])
        print(output[-800:])

    ok = restore_ok
    for label, expected, actual, verdict, build_s, run_s in rows:
        if verdict == "BUILD-FAIL":
            ok = False
            print(f"{label}: BUILD-FAIL")
            continue
        missed = expected - actual
        extra = actual - expected
        good = verdict == "RED" and not missed and not extra
        ok &= good
        print(f"{label} {verdict} missed={sorted(missed)} extra={sorted(extra)} "
              f"elapsed={build_s + run_s:.1f}s {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"TOTAL elapsed={time.monotonic() - started:.1f}s")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
