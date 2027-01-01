r"""§1211 N037 Host 出货组合装配（approval/sandbox-policy/permission-presets＋/permission）加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.Desktop.Host.Tests.DesktopShippedCompositionTests），
仅 RESTORE 跑目标测试 exe 全量（220）作为无隐藏 collateral 兜底。

变异设计（8 路，每路唯一锚点）：
- M1211-A：沙箱装配 mode 换 ReadOnly，出货默认不再是 workspace-write（T3319 应红）。
- M1211-B：approval 不再挂载，permissionPresets 构造强依赖落空启动失败（T3319–T3321 应红）。
- M1211-C：defaultPreset 换 danger-full-access，出货缺省预设改变（T3319 应红）。
- M1211-D：workspaceRoot 换相对路径，SandboxPolicyService 构造拒绝启动失败（T3319–T3321 应红）。
- M1211-E：permission-presets 不再挂载，宿主装配自检拒绝启动（T3319–T3321 应红）。
- M1211-F：/permission 命令不再注册（T3320/T3321 应红）。
- M1211-G：启动结果暴露空注册表，登记的命令对外不可见（T3320/T3321 应红）。
- M1211-H：/permission 的 Description 文案改变（T3320 应红）。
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
PROJECT = REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj"
EXE = REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0/Dsh.Desktop.Host.Tests.exe"
HOST = REPO / "src/Dsh.Desktop.Host/DesktopHost.cs"
COMMAND = REPO / "src/Dsh.PermissionPresets/PermissionPresetCommand.cs"

CLASSES = [
    "Dsh.Desktop.Host.Tests.DesktopShippedCompositionTests",
]

APPROVAL_MOUNT_ANCHOR = (
    "        _ = await ctx.Plugin(ApprovalService.Plugin, new Dictionary<string, object?>(StringComparer.Ordinal))\n"
    "            .AwaitAsync().ConfigureAwait(false);"
)
PRESETS_MOUNT_ANCHOR = (
    "        _ = await ctx.Plugin(\n"
    "            PermissionPresetService.Plugin,\n"
    "            new Dictionary<string, object?>(StringComparer.Ordinal)\n"
    "            {\n"
    "                [\"defaultPreset\"] = \"workspace-write\",\n"
    "            }).AwaitAsync().ConfigureAwait(false);"
)

MUTATIONS = [
    (
        "M1211-A", HOST,
        "                [\"mode\"] = SandboxModes.ToWire(SandboxMode.WorkspaceWrite),",
        "                [\"mode\"] = SandboxModes.ToWire(SandboxMode.ReadOnly),",
        {"T3319BootsWithTheShippedApprovalSandboxAndPresetDefaults"},
    ),
    (
        "M1211-B", HOST,
        APPROVAL_MOUNT_ANCHOR,
        "        _ = ctx;",
        {"T3319BootsWithTheShippedApprovalSandboxAndPresetDefaults",
         "T3320BootExposesTheCommandRegistryWithThePermissionCommand",
         "T3321PermissionCommandSwitchesALiveDesktopAgent"},
    ),
    (
        "M1211-C", HOST,
        "                [\"defaultPreset\"] = \"workspace-write\",",
        "                [\"defaultPreset\"] = \"danger-full-access\",",
        {"T3319BootsWithTheShippedApprovalSandboxAndPresetDefaults"},
    ),
    (
        "M1211-D", HOST,
        "                [\"workspaceRoot\"] = workspace,",
        "                [\"workspaceRoot\"] = \"relative/root\",",
        {"T3319BootsWithTheShippedApprovalSandboxAndPresetDefaults",
         "T3320BootExposesTheCommandRegistryWithThePermissionCommand",
         "T3321PermissionCommandSwitchesALiveDesktopAgent"},
    ),
    (
        "M1211-E", HOST,
        PRESETS_MOUNT_ANCHOR,
        "        _ = ctx;",
        {"T3319BootsWithTheShippedApprovalSandboxAndPresetDefaults",
         "T3320BootExposesTheCommandRegistryWithThePermissionCommand",
         "T3321PermissionCommandSwitchesALiveDesktopAgent"},
    ),
    (
        "M1211-F", HOST,
        "        _ = PermissionPresetCommand.Register(commands, ctx, permissionPresets, agents);",
        "        _ = commands;",
        {"T3320BootExposesTheCommandRegistryWithThePermissionCommand",
         "T3321PermissionCommandSwitchesALiveDesktopAgent"},
    ),
    (
        "M1211-G", HOST,
        "        return new DesktopBootResult(ctx, workspace, names, subagentProviders, commands);",
        "        return new DesktopBootResult(ctx, workspace, names, subagentProviders, new CommandRegistry());",
        {"T3320BootExposesTheCommandRegistryWithThePermissionCommand",
         "T3321PermissionCommandSwitchesALiveDesktopAgent"},
    ),
    (
        "M1211-H", COMMAND,
        "    public const string Description = \"Switch the permission preset (sandbox mode + approval policy)\";",
        "    public const string Description = \"Register the permission preset\";",
        {"T3320BootExposesTheCommandRegistryWithThePermissionCommand"},
    ),
]

FAIL_RE = re.compile(r"^\s+(Dsh\.Desktop\.Host\.Tests\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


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
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1211_{label}_scope")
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
    restore_run_code, output, restore_run_s, baseline_total = run_one(fast=False, log_name="mut1211_RESTORE_full")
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
