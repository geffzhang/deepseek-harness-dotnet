r"""§478 定向变异：作业归档准入的 job 族。

只改 src/Dsh.Tools/JobRegistry.cs，只跑 Dsh.Tools.Tests.exe。

M1 不过滤 owner（把别人的作业也列进来）、M2 不过滤状态（已结算的也列）、
M3 Kill 的异常不吞（一个生产方拒绝就中断整轮）、M4 没有作业时早返回（不等 next）、
M5 Kill 不传归档理由、M6 items 不带 label。

用法：python porting/scripts/mut_job_archive_admission.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "jr": REPO / "src/Dsh.Tools/JobRegistry.cs",
}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T544": "JobArchiveAdmissionTests.ReportsOnlyTheRunningOrStoppingJobsTheSessionOwns",
    "T545": "JobArchiveAdmissionTests.KillsEachOwnedLiveJobAndKeepsGoingWhenOneProducerRefuses",
    "T546": "JobArchiveAdmissionTests.StopsAnsweringOnceTheRegistryFiberIsDisposed",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
# ⚠️ 必须锚定 [FAIL]：同一份输出里还有 [SKIP]（§471 的教训）。
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.JobArchiveAdmissionTests\.[A-Za-z0-9_]+) \[FAIL\]",
    re.M,
)

# ── M1 不过滤 owner ───────────────────────────────────────────────────────
OWNER_FILTER = '''            .Where(job => job.Owner == owner && job.Status is JobStatus.Running or JobStatus.Stopping)'''
OWNER_FILTER_OFF = '''            .Where(job => job.Status is JobStatus.Running or JobStatus.Stopping)'''

# ── M2 不过滤状态 ─────────────────────────────────────────────────────────
STATUS_FILTER = '''job.Owner == owner && job.Status is JobStatus.Running or JobStatus.Stopping'''
STATUS_FILTER_OFF = '''job.Owner == owner'''

# ── M3 Kill 的异常不吞 ────────────────────────────────────────────────────
SWALLOW = '''                    catch (Exception error)
                    {
                        // ⚠️ 一个生产方拒绝取消，不能把同一会话的其它作业一起拖着跑。
                        ctx.Logger.Log(LogLevel.Warning, $"jobs: killing \\"{job.Id}\\" for an archived Session failed: {error.Message}");
                    }'''
SWALLOW_OFF = '''                    catch (Exception)
                    {
                        throw;
                    }'''

# ── M4 没有作业时早返回（不等 next）────────────────────────────────────────
EARLY_RETURN = '''        if (jobs.Count == 0)
        {
            return rest;
        }
'''
EARLY_RETURN_OFF = ''

# ── M5 Kill 不传归档理由 ──────────────────────────────────────────────────
ARCHIVE_REASON = '''_ = registry.Kill(job.Id, request.SessionId, "session archived");'''
ARCHIVE_REASON_OFF = '''_ = registry.Kill(job.Id, request.SessionId);'''

# ── M6 items 不带 label ───────────────────────────────────────────────────
LABEL = '''Items = jobs.Select(job => new SessionActivityItem(job.Id) { Label = job.Label }).ToList(),'''
LABEL_OFF = '''Items = jobs.Select(job => new SessionActivityItem(job.Id)).ToList(),'''

MUTATIONS = [
    ("M1", "jr", OWNER_FILTER, OWNER_FILTER_OFF, {"T544"}),
    ("M2", "jr", STATUS_FILTER, STATUS_FILTER_OFF, {"T544"}),
    ("M3", "jr", SWALLOW, SWALLOW_OFF, {"T545"}),
    # M4 早返回不调 next ⇒ 内层那条 turn 条目消失，T544 会红。
    ("M4", "jr", EARLY_RETURN, EARLY_RETURN_OFF, {"T544"}),
    ("M5", "jr", ARCHIVE_REASON, ARCHIVE_REASON_OFF, {"T545"}),
    ("M6", "jr", LABEL, LABEL_OFF, {"T544"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT)], cwd=str(REPO), capture_output=True,
        text=True, encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL[m] for m in FAIL_RE.findall(output) if m in BY_FULL}


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    path.write_bytes(raw.encode("utf-8"))


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
        count = originals[key].count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2
    if "--check" in sys.argv:
        print("ANCHOR CHECK OK")
        return 0

    only = ""
    if "--only" in sys.argv:
        only = sys.argv[sys.argv.index("--only") + 1]
    mutations = [row for row in MUTATIONS if not only or row[0] == only]

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, key, anchor, replacement, expected in mutations:
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut478_{label}.log").write_text(outs[0][1], encoding="utf-8")
                actual = reds(outs[0][1]) & reds(outs[1][1])
                verdict = (
                    "TIMEOUT" if any(c == -1 for c, _ in outs)
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(2)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 487" in out for _, out in restore_outs)
        and not (reds(restore_outs[0][1]) & reds(restore_outs[1][1]))
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_discriminating &= ok
        if ok:
            red += 1
        elif verdict == "GREEN":
            green += 1
        else:
            other += 1
        print(
            f"{label}: {verdict} expected={sorted(expected)} actual={sorted(actual)} "
            f"missed={missed} extra={extra} {'OK' if ok else 'NOT-DISCRIMINATING'}"
        )
    print(
        f"RED={red} GREEN={green} OTHER={other} "
        f"{'ALL DISCRIMINATING' if all_discriminating else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_discriminating and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
