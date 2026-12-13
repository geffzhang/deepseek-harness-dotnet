r"""§1045 定向变异：SDK client launch/dispose 生命周期判据各有牙齿。

判据：Dsh.Sdk.Client.Tests 的 SdkLaunchRulesTests（13 条）与 SdkDisposeLadderTests（16 条）。

launch 侧：
  M1045-A 删掉同版本校验 → VersionMismatchFailsLoud 红。
  M1045-B bin 只认 string 形态（不认 npm 对象形态）→ DefaultsResolveBuiltEntryWhenPresent 红。
  M1045-C source 三件套从「任一缺即失败」改成「全缺才失败」→ 缺 1/2 个文件的三态判据红。
  M1045-D caller patch 排到入口 patch 之前 → 顺序判据红。
  M1045-E environment 从惰性改成构造时快照 → 惰性物化判据红。
dispose 侧：
  M1045-F 把 SIGTERM 信号名改掉（Posix 阶梯失效）→ 二级/三级/无 stdin 判据红。
  M1045-G ExitsWithinAsync 不拆 exit 监听 → 走异步等待的判据红（同一因 collateral）。
  M1045-H 强制终止超时措辞恒为 accepted → refused 那条界判据红。
  M1045-I 同步退出也订阅并不拆监听 → 同步 EOF 路径的监听器清理判据红。

用法：python porting/scripts/mut_sdk_client_lifecycle.py [M1045-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
LAUNCH = REPO / "src/Dsh.Sdk.Client/SdkLaunchRules.cs"
DISPOSE = REPO / "src/Dsh.Sdk.Client/SdkDisposeLadder.cs"
PROJECT = REPO / "test/Dsh.Sdk.Client.Tests/Dsh.Sdk.Client.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C:/Windows/Temp"))

# ---- launch 锚点 -------------------------------------------------------
VERSION_CHECK = r'''        if (dsh.Version is null || dsh.Version != client.Version)
        {
            throw new InvalidOperationException(
                $"dsh SDK client {client.Version ?? "undefined"} requires the same dsh version, got {dsh.Version ?? "undefined"}");
        }
'''
BIN_OBJECT = r'''                bin = b.ValueKind == JsonValueKind.String
                    ? b.GetString()
                    : b.ValueKind == JsonValueKind.Object && b.TryGetProperty("dsh", out var d)
                        && d.ValueKind == JsonValueKind.String
                            ? d.GetString()
                            : null;
'''
BIN_STRING_ONLY = r'''                bin = b.ValueKind == JsonValueKind.String ? b.GetString() : null;
'''
SOURCE_GUARD = r'''        if (!exists(sourceBin) || !exists(sourcePatch) || !exists(sourceTsconfig))
'''
SOURCE_GUARD_AND = r'''        if (!exists(sourceBin) && !exists(sourcePatch) && !exists(sourceTsconfig))
'''
PATCH_BLOCK = r'''        var patches = new List<string>(nodeLaunch.Patches);
        foreach (var patch in options.Patches ?? [])
        {
            patches.Add(Path.GetFullPath(patch, callerCwd));
        }
'''
PATCH_BLOCK_REVERSED = r'''        var patches = new List<string>();
        foreach (var patch in options.Patches ?? [])
        {
            patches.Add(Path.GetFullPath(patch, callerCwd));
        }
        patches.AddRange(nodeLaunch.Patches);
'''
RETURN_LAUNCH = r'''        return new SdkRuntimeLaunch(
'''
EAGER_ENV_DECL = r'''        var eagerEnvironment = new Dictionary<string, string?>(options.Environment ?? ReadProcessEnvironment());
        return new SdkRuntimeLaunch(
'''
ENV_SOURCE = r'''                var source = options.Environment ?? ReadProcessEnvironment();
'''
ENV_SOURCE_EAGER = r'''                var source = eagerEnvironment;
'''

# ---- dispose 锚点 ------------------------------------------------------
SIGTERM_KILL = r'''            child.Kill("SIGTERM");
'''
SIGTERM_KILL_DISABLED = r'''            child.Kill("SIGTERM_DISABLED");
'''
EXIT_SUB = r'''        using var subscription = child.ObserveExit(() => exited.TrySetResult());
'''
EXIT_SUB_LEAK = r'''        _ = child.ObserveExit(() => exited.TrySetResult());
'''
HAS_EXITED_EARLY = r'''        if (HasExited(child)) return true;

        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = child.ObserveExit(() => exited.TrySetResult());
'''
HAS_EXITED_EARLY_LEAK = r'''        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = child.ObserveExit(() => exited.TrySetResult());
'''
DISPOSITION = r'''                var disposition = accepted ? "accepted" : "refused";
'''
DISPOSITION_ACCEPTED = r'''                var disposition = "accepted";
'''


def drop_version(text: str) -> str:
    return text.replace(VERSION_CHECK, "", 1)


def bin_string_only(text: str) -> str:
    return text.replace(BIN_OBJECT, BIN_STRING_ONLY, 1)


def source_all_missing(text: str) -> str:
    return text.replace(SOURCE_GUARD, SOURCE_GUARD_AND, 1)


def reverse_patches(text: str) -> str:
    return text.replace(PATCH_BLOCK, PATCH_BLOCK_REVERSED, 1)


def eager_environment(text: str) -> str:
    out = text.replace(RETURN_LAUNCH, EAGER_ENV_DECL, 1)
    return out.replace(ENV_SOURCE, ENV_SOURCE_EAGER, 1)


def disable_sigterm(text: str) -> str:
    return text.replace(SIGTERM_KILL, SIGTERM_KILL_DISABLED, 1)


def leak_exit_observer(text: str) -> str:
    return text.replace(EXIT_SUB, EXIT_SUB_LEAK, 1)


def leak_on_synchronous_exit(text: str) -> str:
    # 同步退出路径本来靠 HasExited 早退完全不订阅；去掉早退又不拆监听，
    # 让 SynchronousEofExitLeavesNoObservers 能看见残留 observer。
    return text.replace(HAS_EXITED_EARLY, HAS_EXITED_EARLY_LEAK, 1)


def disposition_always_accepted(text: str) -> str:
    return text.replace(DISPOSITION, DISPOSITION_ACCEPTED, 1)


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "test", str(PROJECT), "--no-build",
         "--logger", "console;verbosity=minimal"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace", timeout=180,
    )
    return proc.returncode, proc.stdout + proc.stderr


# xUnit 走 VSTest 的失败行： 失败 Dsh.Sdk.Client.Tests.<Class>.<Method>(param: value) [3 ms]
FAIL_RE = re.compile(
    r"失败\s+Dsh\.Sdk\.Client\.Tests\.(\w+)\.(\w+)(?:\(([^)]*)\))?"
)


def red_cases(output: str) -> set[tuple[str, str]]:
    found: set[tuple[str, str]] = set()
    for line in output.splitlines():
        if "失败 " not in line and "[FAIL]" not in line:
            continue
        match = FAIL_RE.search(line)
        if match:
            cls, method, params = match.groups()
            key = f"{cls}.{method}"
            found.add((key, (params or "").lower()))
    return found


def read(path: Path) -> tuple[str, str]:
    raw = path.read_bytes()
    newline = "\r\n" if b"\r\n" in raw else "\n"
    return raw.decode("utf-8").replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    payload = text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")
    tmp = path.with_name(path.name + ".muttmp")
    tmp.write_bytes(payload)
    os.replace(tmp, path)


# expected: (判据方法全名, 可选参数子串)；参数子串 None 表示只钉方法。
MUTATIONS = [
    # (label, 文件, 变换, 期望红)
    ("M1045-A", LAUNCH, drop_version,
     {("SdkLaunchRulesTests.VersionMismatchFailsLoud", None)}),
    ("M1045-B", LAUNCH, bin_string_only,
     {("SdkLaunchRulesTests.DefaultsResolveBuiltEntryWhenPresent", None)}),
    ("M1045-C", LAUNCH, source_all_missing,
     {("SdkLaunchRulesTests.SourceFallbackFailsLoudWhenAnyRequiredFileMissing", "presentcount: 1"),
      ("SdkLaunchRulesTests.SourceFallbackFailsLoudWhenAnyRequiredFileMissing", "presentcount: 2")}),
    ("M1045-D", LAUNCH, reverse_patches,
     {("SdkLaunchRulesTests.ResolvesCallerRelativeInputsAndPreservesPatchOrder", None)}),
    ("M1045-E", LAUNCH, eager_environment,
     {("SdkLaunchRulesTests.EnvironmentIsMaterializedLazilyAtCallTime", None)}),
    ("M1045-F", DISPOSE, disable_sigterm,
     {("SdkDisposeLadderTests.TierTwoSigtermChildDiesOnMiddleRung", None),
      ("SdkDisposeLadderTests.SynchronousSigtermExitIsRecognized", None),
      ("SdkDisposeLadderTests.TierThreeSigtermTrappingChildIsSigkilledAndQuiesced", None),
      ("SdkDisposeLadderTests.LadderWalksForChildWithoutStdinPipe", None)}),
    # G：同步退出走 HasExited 早退、本就不订阅，故这条变异钉不到 SynchronousEofExitLeavesNoObservers；
    #    实际红的是所有走异步等待且断言 observer 清零的判据（同一因 collateral，全部补进 expected）。
    ("M1045-G", DISPOSE, leak_exit_observer,
     {("SdkDisposeLadderTests.TierTwoSigtermChildDiesOnMiddleRung", None),
      ("SdkDisposeLadderTests.SynchronousSigtermExitIsRecognized", None),
      ("SdkDisposeLadderTests.ForcedTerminationErrorPropagatesWithoutWaitingGrace", None),
      ("SdkDisposeLadderTests.ForcedTerminationWithoutExitEdgeIsBounded", "accepted: false"),
      ("SdkDisposeLadderTests.ForcedTerminationWithoutExitEdgeIsBounded", "accepted: true"),
      ("SdkDisposeLadderTests.SynchronousForcedTerminationExceptionIsWrapped", None)}),
    ("M1045-H", DISPOSE, disposition_always_accepted,
     {("SdkDisposeLadderTests.ForcedTerminationWithoutExitEdgeIsBounded", "accepted: false")}),
    ("M1045-I", DISPOSE, leak_on_synchronous_exit,
     {("SdkDisposeLadderTests.SynchronousEofExitLeavesNoObservers", None)}),
]


def hit(expected: set[tuple[str, str | None]], actual: set[tuple[str, str]]) -> set[tuple[str, str | None]]:
    missed = set()
    for exp_method, exp_param in expected:
        matched = any(
            method == exp_method and (exp_param is None or exp_param in params)
            for method, params in actual
        )
        if not matched:
            missed.add((exp_method, exp_param))
    return missed


def main() -> int:
    originals: dict[Path, tuple[str, str]] = {
        LAUNCH: read(LAUNCH), DISPOSE: read(DISPOSE),
    }
    anchor_counts = {
        "version": originals[LAUNCH][0].count(VERSION_CHECK),
        "bin_object": originals[LAUNCH][0].count(BIN_OBJECT),
        "source_guard": originals[LAUNCH][0].count(SOURCE_GUARD),
        "patch_block": originals[LAUNCH][0].count(PATCH_BLOCK),
        "return_launch": originals[LAUNCH][0].count(RETURN_LAUNCH),
        "env_source": originals[LAUNCH][0].count(ENV_SOURCE),
        "sigterm_kill": originals[DISPOSE][0].count(SIGTERM_KILL),
        "exit_sub": originals[DISPOSE][0].count(EXIT_SUB),
        "disposition": originals[DISPOSE][0].count(DISPOSITION),
    }
    if any(v != 1 for v in anchor_counts.values()):
        print(f"ANCHOR {anchor_counts}")
        return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M1045")}
    rows = []
    try:
        for label, target, transform, expected in MUTATIONS:
            if only and label not in only:
                continue
            base, newline = originals[target]
            mutated = transform(base)
            if mutated == base:
                rows.append((label, expected, set(), "NOOP"))
                print(f"{label} NOOP")
                continue
            write(target, mutated, newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "INVALID_BUILD"))
                    print(f"{label} INVALID_BUILD\n{out[-1200:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1045_{label}.log").write_text(output, encoding="utf-8")
                actual = red_cases(output)
                verdict = (
                    "TIMEOUT" if run_code < 0
                    else "RED" if actual
                    else "FAKE_GREEN"
                )
                missed = hit(expected, actual)
                rows.append((label, expected, actual, verdict, missed))
                print(f"{label} {verdict} actual={sorted(actual)} missed={sorted(missed)}")
            finally:
                write(target, base, newline)
    finally:
        for path, (text, newline) in originals.items():
            write(path, text, newline)

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0 and run_code == 0
        and "已通过!" in output and "失败:     0" in output
        and "总计:    29" in output
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-800:])
        print(output[-800:])

    ok = baseline_ok
    for row in rows:
        label, expected, actual, verdict, *rest = row
        missed = rest[0] if rest else expected
        good = verdict == "RED" and not missed
        ok &= good
        print(f"{label}: {verdict} missed={sorted(missed)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
