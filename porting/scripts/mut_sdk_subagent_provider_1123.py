r"""§1123 变异：N037 SDK 子代理 provider 配置准入、路由解析与启动前门。

判据：Dsh.AgentLoop.Tests 本刀新增的 9 条（SdkSubagentProviderTests）。
按用户口径只实跑本脚本必要子集，其余既有 AgentLoop/SDK 脚本未跑单列。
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
    "agentloop": (
        REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj",
        "Dsh.AgentLoop.Tests",
        None,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


SUITE = "SdkSubagentProviderTests"
T2625 = f"{SUITE}.T2625RejectsNonPositiveTimingBoundsInvalidMaxTokensAndRelativeDshHomeAtLoad"
T2626 = f"{SUITE}.T2626ResolvesRelativeLaunchFilesAndForwardsAbsolutePaths"
T2627 = f"{SUITE}.T2627AdvertisesOnlyAgentOptionsAndRegistersUnderConfiguredNameUntilFiberDispose"
T2628 = f"{SUITE}.T2628PreservesInstanceDefaultsAroundAPartialRequestRouteOverride"
T2629 = f"{SUITE}.T2629IsolatesCompletePerRunRouteOverridesAcrossConcurrentStarts"
T2630 = f"{SUITE}.T2630ScrubsAmbientCredentialsButForwardsExplicitConfigEnv"
T2631 = f"{SUITE}.T2631RejectsPreCancelledRequestsWithoutSpawningBeforeResolvingCwd"
T2632 = f"{SUITE}.T2632ConvertsRemovedChildCwdIntoSafeConfigurationDiagnosticWithoutSpawning"
T2633 = f"{SUITE}.T2633SeparatesExplicitChildCwdFromParentOriginDirectory"

PROD = REPO / "src/Dsh.AgentLoop/SdkSubagentProvider.cs"

# A：去掉预取消门。
PRE_ABORT = """        if (request.CancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("subagent request was aborted before the SDK child started");
        }
"""
PRE_ABORT_NONE = ""

# B：忽略请求级路由覆盖，只取 provider 默认。
ROUTE = """            SdkSubagentRoute.Resolve(_config, request.AgentOptions),"""
ROUTE_DEFAULT = """            SdkSubagentRoute.Resolve(_config, null),"""

# C：显式 config.env 先合入父环境再一起脱敏，且不再后置合入（显式凭据被抹掉）。
ENV_SCRUB = """        var scrubbed = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in ScrubbedEnvironment.Scrub(_parentEnvironment()))
        {
            scrubbed[key] = value;
        }

        var explicitEnv = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in _config.Env)
        {
            explicitEnv[key] = value;
        }

        var merged = ChildEnvironmentMerge.Merge(
            scrubbed,
            explicitEnv,
            OperatingSystem.IsWindows() ? ChildEnvironmentMerge.WindowsPlatform : "linux");"""
ENV_SCRUB_ALL = """        var unscrubbed = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in _parentEnvironment()) unscrubbed[key] = value;
        foreach (var (key, value) in _config.Env) unscrubbed[key] = value;
        var scrubbed = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in ScrubbedEnvironment.Scrub(unscrubbed))
        {
            scrubbed[key] = value;
        }

        var merged = ChildEnvironmentMerge.Merge(
            scrubbed,
            null,
            OperatingSystem.IsWindows() ? ChildEnvironmentMerge.WindowsPlatform : "linux");"""

# D：失效 cwd 直接抛原始异常，不折成安全配置诊断。
CWD_SAFE = """            try { _logWarn?.Invoke(error); } catch { /* 宿主诊断槽不能替代主失败 */ }
            throw SdkSubagentFailure.ConfigurationFailure(error);"""
CWD_RAW = """            try { _logWarn?.Invoke(error); } catch { /* 宿主诊断槽不能替代主失败 */ }
            throw;"""

# E：originCwd 一律用 cwd，丢失父 origin。
ORIGIN = """            request.Parent.Session.Header.Cwd,"""
ORIGIN_CWD = """            cwd,"""

MUTATIONS = [
    ("M1123-A", PROD, PRE_ABORT, PRE_ABORT_NONE, {T2631}),
    ("M1123-B", PROD, ROUTE, ROUTE_DEFAULT, {T2628, T2629}),
    ("M1123-C", PROD, ENV_SCRUB, ENV_SCRUB_ALL, {T2630}),
    ("M1123-D", PROD, CWD_SAFE, CWD_RAW, {T2632}),
    ("M1123-E", PROD, ORIGIN, ORIGIN_CWD, {T2633}),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def build(target: str) -> tuple[int, str]:
    project, _, _ = TARGETS[target]
    cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(
        cmd, cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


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
    _, name, _ = TARGETS[target]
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
            try:
                code, out = build("agentloop")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("agentloop")
                (LOGDIR / f"mut1123_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("agentloop", output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build("agentloop")
    run_code, output = run("agentloop") if restore_code == 0 else (1, "")
    baseline_total = total_of(output)
    baseline_ok = restore_code == 0 and run_code == 0 and not reds("agentloop", output)
    print(f"RESTORE agentloop build={restore_code} run={run_code} baseline_ok={baseline_ok} total={baseline_total}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(output[-800:])
    restore_ok = baseline_ok

    ok = restore_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(
            f"{label}: {verdict} missed={sorted(expected-actual)} "
            f"extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}"
        )
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
