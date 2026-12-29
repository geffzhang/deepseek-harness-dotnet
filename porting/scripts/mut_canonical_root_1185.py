r"""§1185 变异：C313 可写根词法归一失败时保持绝对路径的必要子集。

判据：Dsh.Tools.Tests 本刀新增 4 个 test case（T2999、T3000、T3001 两行 Theory），
并令 Dsh.Fs.Sandbox.Tests 预存项 T2313 转正（10→11）。按用户口径只实跑本脚本必要子集。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")

TARGETS = {
    "tools": (
        REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj",
        "Dsh.Tools.Tests",
    ),
    "fssandbox": (
        REPO / "test/Dsh.Fs.Sandbox.Tests/Dsh.Fs.Sandbox.Tests.csproj",
        "Dsh.Fs.Sandbox.Tests",
    ),
}

ROOTS = REPO / "src/Dsh.Sandbox.Escalation/SandboxWritableRoots.cs"

T2313 = "ContainmentTests.T2313WritableRootsExistOnlyInWorkspaceWriteMode"
T2999 = "SandboxRootsTests.T2999KeepsFullyQualifiedRootWhenLinkResolutionFails"
T3000 = "SandboxRootsTests.T3000WritableRootsStayAbsoluteAndDeduplicatedWhenHostTmpIsAbsent"
T3001 = "SandboxRootsTests.T3001LexicallyNormalizesRootsThatCannotBeResolved"
EXISTING_TMP = "SandboxRootsTests.WorkspaceWriteGrantsTheRootPlusPlatformTempAreasCanonicalAndDeduplicated"
EXISTING_DEDUP = "SandboxRootsTests.DeduplicatesWhenTheWorkspaceRootIsItselfATempArea"
EXISTING_READONLY = "SandboxRootsTests.ReadOnlyGrantsNothing"
T2314 = "ContainmentTests.T2314WritableRootsAreCanonicalizedAndDeduplicated"

# A：链接解析失败退回原始拼写（§1184 前的生产落差）。
CATCH_RETURN = """            // 退回词法归一的绝对路径而不是原始 "/tmp" 拼写——允许名单的每条根都必须是绝对路径，
            // 否则包含判定会出现「看起来相同但串不同」的假否定；不存在的根仍匹配不了任何东西。
            return full;"""
CATCH_RETURN_RAW = """            return path;"""

# B：链接解析失败编造平台临时目录作后备值（违反保守语义）。
CATCH_RETURN_TMP = """            return Path.GetTempPath();"""

# C：workspace-write 漏授宿主 /tmp。
TMP_CANDIDATE = """        foreach (var candidate in new[] { policy.WorkspaceRoot, "/tmp", Path.GetTempPath() })"""
TMP_CANDIDATE_DROP = """        foreach (var candidate in new[] { policy.WorkspaceRoot, "/var/tmp", Path.GetTempPath() })"""

# D：规范化后不去重。
DEDUP = """            if (seen.Add(canonical))
            {
                roots.Add(canonical);
            }"""
DEDUP_NOOP = """            roots.Add(canonical);"""

# E：read-only 也被授予可写根。
MODE_GUARD = """        if (policy.Mode != SandboxMode.WorkspaceWrite)"""
MODE_GUARD_INVERT = """        if (policy.Mode == SandboxMode.DangerFullAccess)"""

MUTATIONS = [
    ("M1185-A", ROOTS, CATCH_RETURN, CATCH_RETURN_RAW, {"tools": {T2999, T3000, T3001}, "fssandbox": {T2313}}),
    ("M1185-B", ROOTS, CATCH_RETURN, CATCH_RETURN_TMP, {"tools": {T2999, T3001}, "fssandbox": set()}),
    ("M1185-C", ROOTS, TMP_CANDIDATE, TMP_CANDIDATE_DROP, {"tools": {T3000, EXISTING_TMP}, "fssandbox": set()}),
    ("M1185-D", ROOTS, DEDUP, DEDUP_NOOP, {"tools": {EXISTING_DEDUP}, "fssandbox": {T2314}}),
    ("M1185-E", ROOTS, MODE_GUARD, MODE_GUARD_INVERT, {"tools": {EXISTING_READONLY}, "fssandbox": {T2313}}),
]

FLAKY = {
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcOsProcessTests.T2799ClassifiesBadUtf8FromRealChildAsProtocolFailure",
    "PtcOsProcessTests.T2791RetainsRealChildLogsAndNativeStderrTailOnFailure",
    "PtcPersistentKernelHostTests.T2888ReportsStreamErrorsAndProcessFailuresWithoutRetainingState",
    "PtcPersistentKernelHostTests.T2840AttributesNativeOutputOnlyWhileEvaluationIsActive",
}

COLLATERAL: dict[str, dict[str, set[str]]] = {
    "M1185-B": {
        "tools": {"SandboxRootsTests.ReturnsTheSpellingAsIsWhenThePathCannotBeResolved"},
        "fssandbox": {T2313},
    },
}

FAIL_RE = re.compile(r"^\s+(Dsh\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


def build(target: str) -> tuple[int, str]:
    project, _ = TARGETS[target]
    cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore",
           "-nodeReuse:false", "-p:UseSharedCompilation=false"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(
        cmd, cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def exe_of(target: str) -> Path:
    _, name = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def run(target: str) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(exe_of(target))], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(target: str, output: str) -> set[str]:
    _, name = TARGETS[target]
    prefix = f"{name}."
    result = set()
    for full in FAIL_RE.findall(output):
        found = full[len(prefix):] if full.startswith(prefix) else full
        result.add(found)
    return result


def total_of(output: str) -> int | None:
    m = re.search(r"Total:\s*(\d+),", output)
    return int(m.group(1)) if m else None


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        raw = handle.read()
    newline = "\r\n" if "\r\n" in raw else "\n"
    return raw.replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {p: read(p) for p in {entry[1] for entry in MUTATIONS}}
    for label, src, anchor, replacement, _ in MUTATIONS:
        if originals[src][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[src][0].count(anchor)} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            actual: dict[str, set[str]] = {}
            build_fail = False
            try:
                for target in TARGETS:
                    code, out = build(target)
                    if code != 0:
                        rows.append((label, expected, actual, "BUILD-FAIL"))
                        print(f"{label} {target} BUILD-FAIL\n{out[-1200:]}")
                        build_fail = True
                        break
                    run_code, output = run(target)
                    (LOGDIR / f"mut1185_{label}_{target}.log").write_text(output, encoding="utf-8")
                    actual[target] = reds(target, output)
                if build_fail:
                    continue
                verdict = "RED" if any(actual.values()) else "GREEN"
                rows.append((label, expected, actual, verdict))
                for target in TARGETS:
                    print(f"{label} {target} actual={sorted(actual[target])} expected={sorted(expected[target])}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_ok = True
    for target in TARGETS:
        restore_code, restore_out = build(target)
        run_code, output = run(target) if restore_code == 0 else (1, "")
        baseline_total = total_of(output)
        baseline_reds = reds(target, output)
        ok = restore_code == 0 and run_code == 0 and not (baseline_reds - FLAKY)
        restore_ok &= ok
        print(f"RESTORE {target} build={restore_code} run={run_code} baseline_ok={ok} total={baseline_total} reds={sorted(baseline_reds)}")
        if not ok:
            print(restore_out[-800:])
            print(output[-800:])

    ok = restore_ok
    for label, expected, actual, verdict in rows:
        if verdict == "BUILD-FAIL":
            ok = False
            print(f"{label}: BUILD-FAIL NOT-DISCRIMINATING")
            continue
        all_ok = True
        for target in TARGETS:
            exp = set(expected.get(target, set())) | COLLATERAL.get(label, {}).get(target, set()) | FLAKY
            required = exp - FLAKY
            missed = required - actual.get(target, set())
            extra = actual.get(target, set()) - exp
            good = verdict == "RED" and not missed and not extra
            all_ok &= good
            print(f"{label} {target}: {verdict} missed={sorted(missed)} extra={sorted(extra)} {'OK' if good else 'NOT-DISCRIMINATING'}")
        ok &= all_ok
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
