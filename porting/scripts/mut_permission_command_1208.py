r"""§1208 N037 /permission 命令注册加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.PermissionPresets.Tests.PermissionPresetCommandTests），
仅 RESTORE 跑目标测试 exe 全量（44）作为无隐藏 collateral 兜底。

变异设计（8 路，每路唯一锚点）：
- M1208-A：Set(session, name, agent) 仍走会话级静态 setter，不再经代理的 SetPolicy 发通知
  （T3301 应红）。
- M1208-B：命令不再前置拒绝未知预设，直接落进 Set→Resolve 抛错（T3303/T3304 应红）。
- M1208-C：命令参数不 Trim，带前导空白的预设名认不出来（T3300/T3301/T3303/T3304 应红）。
- M1208-D：未知预设错误文案自报家门（T3303 应红）。
- M1208-E：可选预设表改成只看已配置项（漏掉活的 Auto）（T3300 应红）。
- M1208-F：切换路径不再校验活代理、直接放过 null（T3304 应红）。
- M1208-G：注册的命令说明被改短（T3305 应红）。
- M1208-H：命令声明不记录原始输入（T3301 的 command/run args 断言与 T3305 的元数据断言应红）。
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
PROJECT = REPO / "test/Dsh.PermissionPresets.Tests/Dsh.PermissionPresets.Tests.csproj"
EXE = REPO / "test/Dsh.PermissionPresets.Tests/bin/Debug/net11.0/Dsh.PermissionPresets.Tests.exe"
SERVICE = REPO / "src/Dsh.PermissionPresets/PermissionPresetService.cs"
COMMAND = REPO / "src/Dsh.PermissionPresets/PermissionPresetCommand.cs"

CLASSES = [
    "Dsh.PermissionPresets.Tests.PermissionPresetCommandTests",
]

MUTATIONS = [
    (
        "M1208-A", SERVICE,
        "        ArgumentNullException.ThrowIfNull(agent);\n        Apply(session, name, policy => _approval.SetPolicy(agent, policy));",
        "        ArgumentNullException.ThrowIfNull(agent);\n        Apply(session, name, policy => ApprovalService.SetApprovalPolicy(session, policy));",
        {"T3301SwitchesThroughPermissionSetAndLogsTheLifecyclePair"},
    ),
    (
        "M1208-B", COMMAND,
        "                if (!presets.Names.Contains(input, StringComparer.Ordinal))\n                {\n                    return Task.FromResult(new CommandResult(\n                        false,\n                        $\"unknown preset \\\"{input}\\\" (available: {available})\"));\n                }",
        "                _ = available;",
        {"T3303RejectsAnUnknownPresetWithoutTouchingTheLog",
         "T3304SwitchNeedsALiveAgentWhileReportAndRejectDoNot"},
    ),
    (
        "M1208-C", COMMAND,
        "                var input = invocation.RawInput.Trim();",
        "                var input = invocation.RawInput;",
        {"T3300ListsAndSwitchesAContributedCurrentSessionPreset",
         "T3301SwitchesThroughPermissionSetAndLogsTheLifecyclePair",
         "T3303RejectsAnUnknownPresetWithoutTouchingTheLog",
         "T3304SwitchNeedsALiveAgentWhileReportAndRejectDoNot"},
    ),
    (
        "M1208-D", COMMAND,
        "                        $\"unknown preset \\\"{input}\\\" (available: {available})\"));",
        "                        $\"unknown permission preset \\\"{input}\\\" (available: {available})\"));",
        {"T3303RejectsAnUnknownPresetWithoutTouchingTheLog"},
    ),
    (
        "M1208-E", COMMAND,
        "                if (!presets.Names.Contains(input, StringComparer.Ordinal))",
        "                if (!presets.Catalog().DefaultOptions.Any(option => option.Value == input))",
        {"T3300ListsAndSwitchesAContributedCurrentSessionPreset"},
    ),
    (
        "M1208-F", COMMAND,
        "                var agent = agents.Get(invocation.Session.Id)\n                    ?? throw new InvalidOperationException(\n                        $\"no live agent for session \\\"{invocation.Session.Id.Value}\\\"; \"\n                        + \"the /permission command must be invoked for a live agent's session\");",
        "                var agent = agents.Get(invocation.Session.Id)!;",
        {"T3304SwitchNeedsALiveAgentWhileReportAndRejectDoNot"},
    ),
    (
        "M1208-G", COMMAND,
        "    public const string Description = \"Switch the permission preset (sandbox mode + approval policy)\";",
        "    public const string Description = \"Switch the permission preset\";",
        {"T3305RegistersOneGlobalCommandWithItsDeclaredMetadataAndDisposesIt"},
    ),
    (
        "M1208-H", COMMAND,
        "            RecordInput: true));",
        "            RecordInput: false));",
        {"T3301SwitchesThroughPermissionSetAndLogsTheLifecyclePair",
         "T3305RegistersOneGlobalCommandWithItsDeclaredMetadataAndDisposesIt"},
    ),
]

FAIL_RE = re.compile(r"^\s+(Dsh\.PermissionPresets\.Tests\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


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
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1208_{label}_scope")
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
    restore_run_code, output, restore_run_s, baseline_total = run_one(fast=False, log_name="mut1208_RESTORE_full")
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
