r"""§1203 N037 委派策略覆盖与父活组合 preset 继承加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.AgentLoop.Tests.SubagentDelegationPolicyTests 与
Dsh.AgentLoop.Tests.SubagentMessagingResumeTests），
仅 RESTORE 跑目标测试 exe 全量（1033）作为无隐藏 collateral 兜底。

变异设计（6 路，每路唯一锚点）：
- M1203-A：任意非空权限预设都被继承（T3242 应红）。
- M1203-B：审批策略不再钉 never（T3241/T3242 应红）。
- M1203-C：父沙箱覆盖从不读取（T3241/T3243/T3244 应红）。
- M1203-D：委派策略事件写入顺序 sandbox／approval 对调（T3241 应红）。
- M1203-E：活组合身份恒为 null，子代理回退不到父活组合（T3245 应红）。
- M1203-F：冷恢复不再重放 subagent:delegation 上下文（T385 冷恢复判据应红）。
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
POLICY = REPO / "src/Dsh.AgentLoop/SubagentDelegatedPolicy.cs"
COMPOSITION = REPO / "src/Dsh.AgentLoop/AgentPresetComposition.cs"
RESUME = REPO / "src/Dsh.AgentLoop/SubagentMessaging.Resume.cs"

CLASSES = [
    "Dsh.AgentLoop.Tests.SubagentDelegationPolicyTests",
    "Dsh.AgentLoop.Tests.SubagentMessagingResumeTests",
]

MUTATIONS = [
    (
        "M1203-A", POLICY,
        "    internal static bool IsInheritablePreset(string? preset) =>\n"
        '        preset is "auto" or "danger-full-access";',
        "    internal static bool IsInheritablePreset(string? preset) =>\n"
        "        preset is not null;",
        {"T3242PolicyCaptureRequiresServicesAndIgnoresNonInheritablePreset"},
    ),
    (
        "M1203-B", POLICY,
        "        var pinApprovalNever = scope.Get<IToolApprovalSeam>(ToolRuntime.ApprovalServiceName, strict: false) is not null;",
        "        var pinApprovalNever = false;",
        {"T3241PolicyEventsRecordedAfterDescriptorInUpstreamOrder",
         "T3242PolicyCaptureRequiresServicesAndIgnoresNonInheritablePreset"},
    ),
    (
        "M1203-C", POLICY,
        "        for (var seq = session.Seq.Value - 1; seq >= 0; seq -= 1)",
        "        for (var seq = session.Seq.Value - 1; seq >= 0 && false; seq -= 1)",
        {"T3241PolicyEventsRecordedAfterDescriptorInUpstreamOrder",
         "T3243PolicySnapshotCapturedBeforeAwaitingProviderPreparation",
         "T3244ForkSeedPolicyOverriddenByFreshDelegatedPolicy"},
    ),
    (
        "M1203-D", POLICY,
        "        if (SandboxMode is { } sandbox)\n"
        "        {\n"
        "            childSession.Append(new SandboxModeEvent(sandbox, IsDelegation: true));\n"
        "        }\n"
        "\n"
        "        if (PinApprovalNever)\n"
        "        {\n"
        "            childSession.Append(new ApprovalPolicyEvent(ApprovalPolicy.Never, IsDelegation: true));\n"
        "        }",
        "        if (PinApprovalNever)\n"
        "        {\n"
        "            childSession.Append(new ApprovalPolicyEvent(ApprovalPolicy.Never, IsDelegation: true));\n"
        "        }\n"
        "\n"
        "        if (SandboxMode is { } sandbox)\n"
        "        {\n"
        "            childSession.Append(new SandboxModeEvent(sandbox, IsDelegation: true));\n"
        "        }",
        {"T3241PolicyEventsRecordedAfterDescriptorInUpstreamOrder"},
    ),
    (
        "M1203-E", COMPOSITION,
        "        return ScopeGraph.ParentOf(parent) is { } key && _mounted.TryGetValue(key, out var generation)\n"
        "            ? generation.PresetName\n"
        "            : null;",
        "        return null;",
        {"T3245ChildInheritsParentComposedPresetInsteadOfStaleHeader"},
    ),
    (
        "M1203-F", RESUME,
        "            var prompt = ctx.Get<SystemPrompt>(SystemPrompt.ServiceName, strict: false);\n"
        "            if (prompt is not null)\n"
        "            {\n"
        "                prompt.Context(new PromptContext\n"
        "                {\n"
        '                    Name = "subagent:delegation",\n'
        '                    Order = prompt.GetContextOrder("SUBAGENT_DELEGATION"),\n'
        "                    Text = SubagentDelegationContext,\n"
        "                }, ctx);\n"
        "            }",
        "            var prompt = ctx.Get<SystemPrompt>(SystemPrompt.ServiceName, strict: false);",
        {"RestoresPersistedSettingsAndAppliesOverridesOnlyToTheChildScope"},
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
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1203_{label}_scope")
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
    restore_run_code, output, restore_run_s, baseline_total = run_one(fast=False, log_name="mut1203_RESTORE_full")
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
