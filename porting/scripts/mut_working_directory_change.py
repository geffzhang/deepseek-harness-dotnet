"""§403 定向变异：证明「working-directory/change 强类型事件臂」五条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按原始字节还原 / 显式 LF 读写 /
`[FAIL]` 未映射全名计入 `extra`。

⚠️ 本片跨**三个**生产文件：`SessionEvents.cs`（常量）、`SessionEventJson.cs`（写）、
   `SessionEventReader.cs`（读）、`SessionEventSnapshot.cs`（快照登记）。
   每条变异只改其中一个，`finally` 把四个文件一起按原始字节还原。
⚠️ 跑**两个** exe：`Dsh.Session.Json.Tests`（五条新判据）与 `Dsh.Session.Tests`
   （封闭集两条守卫判据）。M5 只动快照登记表，红单落在后者。
⚠️ `EventLossless` 的登记刻意**不在**本脚本里：它的 `default => false` 是 fail-closed，
   漏登记会让落盘当场拒绝；本片没有落在被判路径上的判据，按 §198 不冒充判别性证据
   （后续落投影单元时补落盘真入口判据）。

用法：python porting/scripts/mut_working_directory_change.py
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "events": REPO / "src/Dsh.Session/SessionEvents.cs",
    "encoder": REPO / "src/Dsh.Session.Json/SessionEventJson.cs",
    "reader": REPO / "src/Dsh.Session.Json/SessionEventReader.cs",
    "snapshot": REPO / "src/Dsh.Session/SessionEventSnapshot.cs",
}
PROJECTS = [
    REPO / "test/Dsh.Session.Json.Tests/Dsh.Session.Json.Tests.csproj",
    REPO / "test/Dsh.Session.Tests/Dsh.Session.Tests.csproj",
]
EXES = [
    REPO / "test/Dsh.Session.Json.Tests/bin/Debug/net11.0/Dsh.Session.Json.Tests.exe",
    REPO / "test/Dsh.Session.Tests/bin/Debug/net11.0/Dsh.Session.Tests.exe",
]

TESTS = {
    "T1": "Dsh.Session.Json.Tests.WorkingDirectoryChangeJsonTests.Encode_WritesOnlyTheCwdKey",
    "T2": "Dsh.Session.Json.Tests.WorkingDirectoryChangeJsonTests.RoundTrip_PreservesTheExactBytesAndTheStrongType",
    "T3": "Dsh.Session.Json.Tests.WorkingDirectoryChangeJsonTests.Decode_RejectsAMissingCwd",
    "T4": "Dsh.Session.Json.Tests.WorkingDirectoryChangeJsonTests.Decode_RejectsANonStringCwd",
    "T5": "Dsh.Session.Json.Tests.WorkingDirectoryChangeJsonTests.Decode_LeavesUnknownTypesOpaque",
    "T6": "Dsh.Session.Tests.SessionEventNarrowingTests.EveryConcreteEventTypeHitsANamedSwitchArmInsteadOfTheDefault",
    "T7": "Dsh.Session.Tests.SessionEventSnapshotTests.EveryEventTypeIsEitherDetachedOrExplicitlyDeclaredImmutable",
}
BY_FULL = {name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Session(?:\.Json)?\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

ENCODE_ARM = '''        WorkingDirectoryChangeEvent changed => SessionJson.Object(
            ("cwd", new SessionJsonString(changed.Cwd))),

'''
ENCODE_KEY = '            ("cwd", new SessionJsonString(changed.Cwd))),'
READ_ARM = '''            case SessionEventTypes.WorkingDirectoryChange:
            {
                var data = RequireData(row, subject);
                return new WorkingDirectoryChangeEvent(
                    SessionJsonRead.Text(
                        SessionJsonRead.Required(data, "cwd", subject), subject + " working-directory cwd"));
            }

'''
READ_REQUIRED = 'SessionJsonRead.Required(data, "cwd", subject), subject + " working-directory cwd"'
SNAPSHOT_ENTRY = '''        // 【§403】一个绝对目录字符串：没有可共享的容器，走 ImmutableSurfaceTypes。
        typeof(WorkingDirectoryChangeEvent),
'''
CONST = '    public const string WorkingDirectoryChange = "working-directory/change";'

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    (
        # M1 删写盘臂：写出去会撞 EncodeData 的 default（fail-loud）。
        # ⚠️ 【首轮实测】T3/T4 的畸形载荷用手搓记录、不经写盘 ⇒ 绿，按 §198 按实测收。
        "M1", "encoder",
        ENCODE_ARM,
        "",
        {"T1", "T2"},
    ),
    (
        # M2 写盘键名改错：写出去的字节变了，读侧 Required("cwd") 也会把正对照挡下。
        "M2", "encoder",
        ENCODE_KEY,
        '            ("dir", new SessionJsonString(changed.Cwd))),',
        {"T1", "T2"},
    ),
    (
        # M3 删读盘臂：这条 type 会落回 UnknownSessionEvent。
        "M3", "reader",
        READ_ARM,
        "",
        {"T2", "T3", "T4"},
    ),
    (
        # M4 只放宽「缺 cwd」这一格（静默降级成空串），非字符串仍抛、正常往返仍绿 ⇒ 窄证据。
        "M4", "reader",
        READ_REQUIRED,
        'SessionJsonRead.Optional(data, "cwd") ?? new SessionJsonString(string.Empty), '
        'subject + " working-directory cwd"',
        {"T3"},
    ),
    (
        # M5 删快照登记表里的新臂：两条封闭集守卫判据各自从「数量相等」/「未登记」方向红。
        "M5", "snapshot",
        SNAPSHOT_ENTRY,
        "",
        {"T6", "T7"},
    ),
    (
        # M6 常量拼法写错：写出去的 type 变了，读侧也不再认这条 case ⇒ 宽变异，按实测收。
        "M6", "events",
        CONST,
        '    public const string WorkingDirectoryChange = "working-directory/changed";',
        # ⚠️ 【首轮实测】T3/T4 的畸形载荷用 `Rows.Raw` 手搓、type 也走同一个常量，
        #   读侧 case 仍匹配 ⇒ 绿；T5 用写死的未知名 ⇒ 绿。按 §198 按实测收，
        #   不把手搓路径冒充成被改到的路径。
        {"T1", "T2"},
    ),
]


def build() -> tuple[int, str]:
    for project in PROJECTS:
        proc = subprocess.run(
            ["dotnet", "build", str(project), "--nologo", "--no-incremental"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace",
        )
        if proc.returncode != 0:
            return proc.returncode, proc.stdout + proc.stderr
    return 0, ""


def run_all() -> tuple[int, str]:
    combined = []
    for exe in EXES:
        try:
            proc = subprocess.run(
                [str(exe)], cwd=str(REPO), capture_output=True, text=True,
                encoding="utf-8", errors="replace", timeout=90,
            )
        except subprocess.TimeoutExpired:
            return -1, "TIMEOUT"
        combined.append(proc.stdout + proc.stderr)
        if proc.returncode != 0 and "Failed:" not in proc.stdout:
            return proc.returncode, "\n".join(combined)
    return 0, "\n".join(combined)


def reds(output: str) -> set[str]:
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(output)}


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read()


def write(path: Path, text: str) -> None:
    with path.open("w", encoding="utf-8", newline="\n") as handle:
        handle.write(text)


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

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, key, anchor, replacement, expected in MUTATIONS:
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            write(path, originals[restore_key])

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and "Total: 199" in restore_output
        and "Total: 357" in restore_output
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-1000:])
        print(restore_output[-1000:])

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
