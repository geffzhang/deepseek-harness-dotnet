r"""§1207 N037 permissionPresets 服务本体加速版定向变异。

按 §1188 固化纪律：增量编译 + 受影响判据类过滤
（Dsh.PermissionPresets.Tests.PermissionPresetServiceTests 与
Dsh.PermissionPresets.Tests.PermissionsProjectionTests），
仅 RESTORE 跑目标测试 exe 全量（38）作为无隐藏 collateral 兜底。

变异设计（7 路，每路唯一锚点）：
- M1207-A：apply 永不再判 current != name，每次重选都追加 permission/preset
  （T3268/T3276 应红）。
- M1207-B：全新会话钉初始权限时少写 approval/policy（T3286/T3289 应红）。
- M1207-C：apply 不再先跑 Auto 准入闸（T3268/T3269 应红）。
- M1207-D：registerAuto 注册成功后不再广播目录变化（T3297/T3298 应红）。
- M1207-E：derive 恒按 Auto 集成缺席处理，已写 Auto 身份不再匹配（T3268/T3270/T3285 应红）。
- M1207-F：钉初始权限时 Auto 缺集成不再拒绝、也不再跑准入闸（T3284/T3285 应红）。
- M1207-G：投影单元对无关事件返回新引用而不是原状态（T3295 应红）。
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
PROJECTION = REPO / "src/Dsh.PermissionPresets/PermissionsProjectionUnit.cs"

CLASSES = [
    "Dsh.PermissionPresets.Tests.PermissionPresetServiceTests",
    "Dsh.PermissionPresets.Tests.PermissionsProjectionTests",
]

MUTATIONS = [
    (
        "M1207-A", SERVICE,
        "        if (current != name)\n        {\n            AppendPreset(session, name);\n        }",
        "        if (true)\n        {\n            AppendPreset(session, name);\n        }",
        {"T3268RunsAutoAdmissionBeforeAnyWriteIncludingANoOpSelection",
         "T3276SetToTheCurrentPresetIsANoOpWhenTheKnobsAlreadyMatch",
         "T3283ReadsASchemaLessApprovalStandInAsTheAskDefault"},
    ),
    (
        "M1207-B", SERVICE,
        "            AppendPreset(session, name);\n            SandboxPolicyService.SetSandboxMode(session, spec.Sandbox);\n            ApprovalService.SetApprovalPolicy(session, spec.Approval);\n            return;",
        "            AppendPreset(session, name);\n            SandboxPolicyService.SetSandboxMode(session, spec.Sandbox);\n            return;",
        {"T3286PinsTheCurrentSettingIntoEachNewSessionWithoutChangingEarlierSessions",
         "T3289PinsSessionsThatAlreadyExistWhenTheServiceRemounts"},
    ),
    (
        "M1207-C", SERVICE,
        "        if (name == AutoPreset)\n        {\n            _autoAdmit?.Invoke();\n        }",
        "        if (name == AutoPreset)\n        {\n            _ = name;\n        }",
        {"T3268RunsAutoAdmissionBeforeAnyWriteIncludingANoOpSelection",
         "T3269LeavesTheSessionUntouchedWhenDynamicAdmissionRejectsASelection"},
    ),
    (
        "M1207-D", SERVICE,
        "            _autoAdmit = admit;\n            EmitCatalogChanged();",
        "            _autoAdmit = admit;",
        {"T3297PublishesAutoOnlyThroughTheProcessCatalogAndNeverChangesSessionSeqOrProjection",
         "T3298ContainsSynchronousAndAsynchronousCatalogNotificationFailures"},
    ),
    (
        "M1207-E", SERVICE,
        "        _rulePresets,\n        autoAvailable: _autoAdmit is not null);",
        "        _rulePresets,\n        autoAvailable: false);",
        {"T3268RunsAutoAdmissionBeforeAnyWriteIncludingANoOpSelection",
         "T3270SwitchesBetweenAutoAndFullAccessThroughIdentityAndApprovalPolicy",
         "T3285AdmitsPersistedAutoThroughTheLiveIntegrationWithoutRewritingIt"},
    ),
    (
        "M1207-F", SERVICE,
        "        if (preset == AutoPreset)\n        {\n            if (_autoAdmit is null)\n            {\n                throw new InvalidOperationException(\n                    \"permission: cannot restore preset \\\"auto\\\" without its active integration\");\n            }\n\n            _autoAdmit();\n        }",
        "        if (preset == AutoPreset && _autoAdmit is null)\n        {\n            _ = preset;\n        }",
        {"T3284RejectsPersistedAutoBeforePublicationWhenItsIntegrationIsAbsent",
         "T3285AdmitsPersistedAutoThroughTheLiveIntegrationWithoutRewritingIt"},
    ),
    (
        "M1207-G", PROJECTION,
        "        if (knob is null)\n        {\n            return state;\n        }",
        "        if (knob is null)\n        {\n            return state is null ? null : state.DeepClone();\n        }",
        {"T3295FoldsTheKnobEventsAndNotifiesTheChangeFeedPerKnobAppend"},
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
                run_code, output, run_s, total = run_one(fast=True, log_name=f"mut1207_{label}_scope")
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
    restore_run_code, output, restore_run_s, baseline_total = run_one(fast=False, log_name="mut1207_RESTORE_full")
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
