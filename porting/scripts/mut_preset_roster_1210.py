r"""§1210 N037 agentPresets 声明面（list/roster/defaultId/inventory/resolve）加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.AgentLoop.Tests.AgentPresetRosterTests），
仅 RESTORE 跑目标测试 exe 全量（1061）作为无隐藏 collateral 兜底。

变异设计（8 路，每路唯一锚点）：
- M1210-A：list 的 order ?? ∞ 换成 ?? 0，未声明 order 的行排最前（T3313 应红）。
- M1210-B：list 的同序身份并列排序被拆掉，插入序顶替（T3313 应红）。
- M1210-C：roster 的 isDefault 标记恒假（T3313/T3316 应红）。
- M1210-D：defaultId 忽略保存的覆盖，只读部署默认（T3314/T3316 应红）。
- M1210-E：resolve 的未知身份校验被拆掉（T3315 应红）。
- M1210-F：list 的 broken 诊断被抹掉（T3315 应红）。
- M1210-G：inventory 的 broken 诊断被抹掉（T3315 应红）。
- M1210-H：inventory 的 isDefault 标记恒假（T3313 应红）。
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
COMPOSITION = REPO / "src/Dsh.AgentLoop/AgentPresetComposition.cs"

CLASSES = [
    "Dsh.AgentLoop.Tests.AgentPresetRosterTests",
]

MUTATIONS = [
    (
        "M1210-A", COMPOSITION,
        "                .OrderBy(row => row.Order ?? int.MaxValue)",
        "                .OrderBy(row => row.Order ?? 0)",
        {"T3313OrdersListByDeclaredOrderThenIdentityAndMarksTheRosterDefault"},
    ),
    (
        "M1210-B", COMPOSITION,
        "                .ThenBy(row => row.Id, Comparer<string>.Create((a, b) => string.Compare(a, b, StringComparison.CurrentCulture)))",
        "                .ThenBy(row => row.Order ?? int.MaxValue)",
        {"T3313OrdersListByDeclaredOrderThenIdentityAndMarksTheRosterDefault"},
    ),
    (
        "M1210-C", COMPOSITION,
        "                string.Equals(row.Id, defaultId, StringComparison.Ordinal)))",
        "                false))",
        {"T3313OrdersListByDeclaredOrderThenIdentityAndMarksTheRosterDefault",
         "T3316RosterFollowsTheSavedDefaultOverTheDeploymentDefault"},
    ),
    (
        "M1210-D", COMPOSITION,
        "        get { lock (_gate) { return _selectedDefault ?? _default; } }",
        "        get { lock (_gate) { return _default; } }",
        {"T3314ResolvesTheSavedDefaultOverTheDeploymentDefaultAndDropsARemovedOverride",
         "T3316RosterFollowsTheSavedDefaultOverTheDeploymentDefault"},
    ),
    (
        "M1210-E", COMPOSITION,
        "            if (!_definitions.TryGet(wanted, out _))\n"
        "            {\n"
        "                throw new InvalidOperationException($\"Unknown agent preset: {wanted}\");\n"
        "            }",
        "            _ = _definitions.TryGet(wanted, out _);",
        {"T3315ResolveReportsActivationDiagnosticsAndRejectsUnknownIdentities"},
    ),
    (
        "M1210-F", COMPOSITION,
        "                    pair.Value.Order,\n"
        "                    _broken.TryGetValue(pair.Key, out var broken) ? broken : null))",
        "                    pair.Value.Order,\n"
        "                    null))",
        {"T3315ResolveReportsActivationDiagnosticsAndRejectsUnknownIdentities"},
    ),
    (
        "M1210-G", COMPOSITION,
        "                    string.Equals(pair.Key, defaultId, StringComparison.Ordinal),\n"
        "                    _broken.TryGetValue(pair.Key, out var broken) ? broken : null))",
        "                    string.Equals(pair.Key, defaultId, StringComparison.Ordinal),\n"
        "                    null))",
        {"T3315ResolveReportsActivationDiagnosticsAndRejectsUnknownIdentities"},
    ),
    (
        "M1210-H", COMPOSITION,
        "                    string.Equals(pair.Key, defaultId, StringComparison.Ordinal),",
        "                    false,",
        {"T3313OrdersListByDeclaredOrderThenIdentityAndMarksTheRosterDefault"},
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
    proc_code = -1
    for attempt in range(2):
        try:
            proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                                  encoding="utf-8", errors="replace", timeout=420)
            output = proc.stdout + proc.stderr
            proc_code = proc.returncode
            break
        except subprocess.TimeoutExpired:
            if attempt == 1:
                raise
            output = "TIMEOUT-RETRY"
    (LOGDIR / f"{log_name}.log").write_text(output, encoding="utf-8")
    match = re.search(r"Total:\s*(\d+),", output)
    return proc_code, output, time.monotonic() - started, (int(match.group(1)) if match else None)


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
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1210_{label}_scope")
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
    restore_run_code, output, restore_run_s, baseline_total = run_one(fast=False, log_name="mut1210_RESTORE_full")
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
