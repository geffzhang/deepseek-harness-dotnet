r"""§1176 变异：C313 持久内核绑定回执成功/异常/不可用/有损语义必要子集。

判据：Dsh.Tools.Tests 本刀新增 5 个 test case（T2979 五行 Theory）。
按用户口径只实跑本脚本必要子集。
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
        None,
    ),
}

NAMES = {
    2660: "PtcHostControlTests.T2660ReturnsNonLosslessBindingResolutionAsProgramVisibleFailure",
    2664: "PtcHostControlTests.T2664ReplyToBindingMapsMissingThrownAndLosslessResolutions",
    2829: "PtcPersistentKernelControlTests.T2829RoundTripsBindingRepliesWithLosslessWire",
    2979: "PtcPersistentKernelControlTests.T2979ReturnsCurrentBindingSuccessesExceptionsAndUnavailableBindings",
}
FLAKY = {
    "DetachedRunsTests.DrainWaitsForARunTrackedWhileAPriorWaveWasSettling",
    "PtcOsProcessTests.T2797DeliversControlFramesAndEofThenClosesOnce",
    "PtcOsProcessTests.T2799ClassifiesBadUtf8FromRealChildAsProtocolFailure",
    "PtcHostExecutionTests.T2939TerminatesProcessTreeBeforePublishingProgramResult",
    "PtcPersistentKernelHostTests.T2886DoesNotDispatchToExitedIdleProcessDuringHandling",
    "BrowserTerminalTests.SharesConcurrentCloseAttemptsAndPermitsRetryAfterTerminationFails",
}
COLLATERAL: dict[str, set[str]] = {
    "M1176-A": {
        "PtcRealNodePersistentTests.T2905RealNodeUsesCurrentHostBindingsThroughSavedFunctionReferences",
    },
    "M1176-D": {
        "PtcRealNodePersistentTests.T2905RealNodeUsesCurrentHostBindingsThroughSavedFunctionReferences",
        "PtcRealNodePersistentTests.T2909RealNodeUsesCurrentErrorDescriptorThroughSavedBindingAndKeepsConstructorIdentity",
    },
    "M1176-B": {
        "PtcHostControlTests.T2660ReturnsNonLosslessBindingResolutionAsProgramVisibleFailure",
        "PtcPersistentKernelControlTests.T2829RoundTripsBindingRepliesWithLosslessWire",
        "PtcRealNodeProgramTests.T2925RealNodeProgramReturnsBindingValuesAndPreservesTypedRejection",
    },
    "M1176-E": {
        "PtcHostControlTests.T2660ReturnsNonLosslessBindingResolutionAsProgramVisibleFailure",
        "PtcPersistentKernelControlTests.T2829RoundTripsBindingRepliesWithLosslessWire",
        "PtcRealNodePersistentTests.T2905RealNodeUsesCurrentHostBindingsThroughSavedFunctionReferences",
        "PtcRealNodePersistentTests.T2909RealNodeUsesCurrentErrorDescriptorThroughSavedBindingAndKeepsConstructorIdentity",
        "PtcRealNodeProgramTests.T2925RealNodeProgramReturnsBindingValuesAndPreservesTypedRejection",
    },
}

CONTROL = REPO / "src/Dsh.Tools/PtcHostControl.cs"
KERNEL = REPO / "src/Dsh.Tools/PtcPersistentKernelControl.cs"

MISSING_THROW = """            if (binding is null)
            {
                throw new InvalidOperationException("binding is unavailable in this evaluation; reacquire the current tool");
            }"""
MISSING_SUCCESS = """            if (binding is null)
            {
                return Object(
                    ("type", new PtcJsonString("reply")),
                    ("id", new PtcJsonNumber(id)),
                    ("ok", new PtcJsonBool(true)),
                    ("value", new PtcJsonNull()));
            }"""

LOSSLESS_CHECK = """            if (!IsLossless(value))
            {
                throw new InvalidOperationException("binding resolution must be lossless JSON");
            }"""

CATCH_BLOCK = """        catch (Exception error)
        {
            return Object(
                ("type", new PtcJsonString("reply")),
                ("id", new PtcJsonNumber(id)),
                ("ok", new PtcJsonBool(false)),
                ("message", new PtcJsonString(error.Message)));
        }"""
CATCH_MESSAGE = """                ("message", new PtcJsonString(error.Message)));"""
CATCH_FIXED = """                ("message", new PtcJsonString("binding failed")));"""
CATCH_AS_SUCCESS = """        catch (Exception error)
        {
            _ = error;
            return Object(
                ("type", new PtcJsonString("reply")),
                ("id", new PtcJsonNumber(id)),
                ("ok", new PtcJsonBool(true)),
                ("value", new PtcJsonNull()));
        }"""

SEND_REPLY = """            await SendAsync(PtcHostExecution.EncodeWireFrame(reply), evaluation).ConfigureAwait(false);"""
SEND_REPLY_OK_ONLY = """            if (reply.Entries.TryGetValue("ok", out var okValue) && okValue is PtcJsonBool { Value: true })
            {
                await SendAsync(PtcHostExecution.EncodeWireFrame(reply), evaluation).ConfigureAwait(false);
            }"""

CATCH_FIXED_BLOCK = """        catch (Exception error)
        {
            _ = error;
            return Object(
                ("type", new PtcJsonString("reply")),
                ("id", new PtcJsonNumber(id)),
                ("ok", new PtcJsonBool(false)),
                ("message", new PtcJsonString("binding failed")));
        }"""

MUTATIONS = [
    ("M1176-A", CONTROL, MISSING_THROW, MISSING_SUCCESS,
     {NAMES[2979], NAMES[2664], NAMES[2829]}),
    ("M1176-B", CONTROL, CATCH_BLOCK, CATCH_FIXED_BLOCK,
     {NAMES[2979], NAMES[2664]}),
    ("M1176-C", CONTROL, LOSSLESS_CHECK, "",
     {NAMES[2979], NAMES[2660]}),
    ("M1176-D", KERNEL, SEND_REPLY, SEND_REPLY_OK_ONLY,
     {NAMES[2979], NAMES[2829]}),
    ("M1176-E", CONTROL, CATCH_BLOCK, CATCH_AS_SUCCESS,
     {NAMES[2979], NAMES[2664], NAMES[2660]}),
]

FAIL_RE = re.compile(r"^\s+(Dsh\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]", re.M)


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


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
    path = LOGDIR / f"mut1176_{target}_stdout.log"
    with path.open("wb") as sink:
        proc = subprocess.Popen(
            [str(exe_of(target))], cwd=str(REPO), stdout=sink, stderr=subprocess.STDOUT,
        )
        try:
            proc.wait(timeout=420)
            code = proc.returncode
        except subprocess.TimeoutExpired:
            subprocess.run(["taskkill", "/F", "/T", "/PID", str(proc.pid)],
                           capture_output=True, text=True, timeout=30)
            try:
                proc.wait(timeout=30)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.wait(timeout=10)
            code = -1
    return code, path.read_text(encoding="utf-8", errors="replace")


def reds(target: str, output: str) -> set[str]:
    _, name, _ = TARGETS[target]
    prefix = f"{name}."
    result = set()
    for full in FAIL_RE.findall(output):
        result.add(full[len(prefix):] if full.startswith(prefix) else full)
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
    payload = text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")
    tmp = path.with_name(path.name + ".mut-tmp")
    try:
        with tmp.open("wb") as handle:
            handle.write(payload)
        os.replace(tmp, path)
    finally:
        if tmp.exists():
            tmp.unlink()


def main() -> int:
    originals = {p: read(p) for _, p, _, _, _ in MUTATIONS}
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
                code, out = build("tools")
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run("tools")
                (LOGDIR / f"mut1176_{label}.log").write_text(output, encoding="utf-8")
                actual = reds("tools", output)
                verdict = "RED" if actual else "TIMEOUT" if run_code == -1 else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build("tools")
    run_code, output = run("tools") if restore_code == 0 else (1, "")
    baseline_total = total_of(output)
    baseline_reds = reds("tools", output)
    baseline_ok = restore_code == 0 and run_code == 0 and not (baseline_reds - FLAKY)
    print(f"RESTORE tools build={restore_code} run={run_code} baseline_ok={baseline_ok} total={baseline_total} reds={sorted(baseline_reds)}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(output[-800:])
    restore_ok = baseline_ok

    ok = restore_ok
    for label, expected, actual, verdict in rows:
        expected = set(expected) | COLLATERAL.get(label, set()) | FLAKY
        required = expected - FLAKY
        missed = required - actual
        extra = actual - expected
        good = verdict == "RED" and not missed and not extra
        ok &= good
        print(
            f"{label}: {verdict} missed={sorted(missed)} "
            f"extra={sorted(extra)} {'OK' if good else 'NOT-DISCRIMINATING'}"
        )
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
