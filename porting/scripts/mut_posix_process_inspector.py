r"""§486 定向变异：Linux／macOS 进程表检查器。

只改 src/Dsh.Tools/PosixProcessInspector.cs，只跑 Dsh.Tools.Tests.exe。

M1 stat 解析按空白切（不按括号定位）、
M2 stat 状态不要求单字符、M3 stat 起始身份取错下标、
M4 /proc 读不到时返回空快照而不是抛、
M5 组内匹配不上时返回 false 而不是 null、
M6 僵尸不算静默（活着）、
M7 树遍历改成父优先、M8 树遍历去掉成环保护、
M9 树遍历不按根裁剪（返回整张表）、
M10 会话成员恒空、M11 alive 不看启动身份、
M12 alive 不看状态、M13 Linux 前台组不看 tpgid>0、
M14 macOS 前台组不看 >0、M15 macOS 前台组不在场上抛、
M16 macOS 每次发信号前不重读表、
M17 平台不支持时退回 Windows 检查器、M18 非数字目录名也当进程。

用法：python porting/scripts/mut_posix_process_inspector.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"ppi": REPO / "src/Dsh.Tools/PosixProcessInspector.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T631": "PosixProcessInspectorTests.RefusesToPublishAnEmptySnapshotWhenProcEnumerationFails",
    "T632": "PosixProcessInspectorTests.MakesNoStdinWaitClaimWhenProcessOrTaskDirectoriesCannotBeEnumerated",
    "T633": "PosixProcessInspectorTests.TreatsZombieOnlyProcessGroupsAsQuiescentAndFailsClosedWhenUnobservable",
    "T634": "PosixProcessInspectorTests.ParsesStatSafelyCapturesOnlyTheRootedTreeAndSignalsIdentities",
    "T635": "PosixProcessInspectorTests.ReadsTpgidAndProcessTreesContainsCyclesAndIdentityFencesSignals",
    "T636": "PosixProcessInspectorTests.ReReadsTheProcessTableBeforeSignallingInsteadOfTrustingAnEarlierObservation",
    "T637": "PosixProcessInspectorTests.ReturnsNullForMissingOrInvalidForegroundGroupsAndDispatchesPlatformInspectors",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.PosixProcessInspectorTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 stat 解析按空白切 ─────────────────────────────────────────────────
PAREN_PARSE = '''        var open = text.IndexOf('(', StringComparison.Ordinal);
        var close = text.LastIndexOf(')', StringComparison.Ordinal);
        if (open <= 0 || close <= open)
        {
            return null;
        }

        if (!int.TryParse(text[..open].Trim(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var pid))
        {
            return null;
        }'''
PAREN_PARSE_OFF = '''        var fields0 = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields0.Length == 0
            || !int.TryParse(fields0[0], System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var pid))
        {
            return null;
        }

        // 变异：不再按括号定位，改成"最后一个空白之后算剩余字段"。
        var close = text.LastIndexOf(' ', StringComparison.Ordinal);
        if (close < 0)
        {
            return null;
        }'''

# ── M2 stat 状态不要求单字符 ─────────────────────────────────────────────
STATE_ONE = '''        var state = fields.Length > 0 ? fields[0] : string.Empty;
        if (state.Length != 1)
        {
            return null;
        }'''
STATE_ONE_OFF = '''        var state = fields.Length > 0 ? fields[0] : string.Empty;'''

# ── M3 stat 起始身份取错下标 ─────────────────────────────────────────────
STARTED_INDEX = '''        var started = fields[19];'''
STARTED_INDEX_OFF = '''        var started = fields[18];'''

# ── M4 /proc 读不到时返回空快照 ──────────────────────────────────────────
SNAPSHOT_THROW = '''        var pids = NumericEntries(internals, ProcessInspectors.ProcRoot)
            ?? throw new InvalidOperationException("Cannot inspect processes: /proc directory is unreadable");'''
SNAPSHOT_THROW_OFF = '''        var pids = NumericEntries(internals, ProcessInspectors.ProcRoot) ?? [];'''

# ── M5 匹配不上时返回 false 而不是 null ──────────────────────────────────
NO_MATCH = '''        return matched ? false : null;'''
NO_MATCH_OFF = '''        _ = matched;
        return false;'''

# ── M6 僵尸不算静默 ──────────────────────────────────────────────────────
QUIESCENT = '''        state is { Length: 1 } && state[0] is 'Z' or 'X' or 'x';'''
QUIESCENT_OFF = '''        false;'''

# ── M7 树遍历改成父优先 ──────────────────────────────────────────────────
CHILDREN_FIRST = '''            if (byParent.TryGetValue(row.Pid, out var children))
            {
                foreach (var child in children)
                {
                    Visit(child);
                }
            }

            result.Add(new ProcessIdentity(row.Pid, row.Started));'''
CHILDREN_FIRST_OFF = '''            result.Add(new ProcessIdentity(row.Pid, row.Started));

            if (byParent.TryGetValue(row.Pid, out var children))
            {
                foreach (var child in children)
                {
                    Visit(child);
                }
            }'''

# ── M8 树遍历去掉成环保护 ────────────────────────────────────────────────
VISITED = '''            if (!visited.Add(row.Pid))
            {
                return;
            }'''
VISITED_OFF = '''            visited.Add(row.Pid);'''

# ── M9 树遍历不按根裁剪 ──────────────────────────────────────────────────
ROOT_CHECK = '''        if (!byPid.TryGetValue(rootPid, out var root))
        {
            return [];
        }'''
ROOT_CHECK_OFF = '''        if (!byPid.TryGetValue(rootPid, out var root))
        {
            root = rows.Count > 0 ? rows[0] : new ProcessRow(rootPid, 0, string.Empty, null, null);
        }'''

# ── M10 会话成员恒空 ─────────────────────────────────────────────────────
SESSION_FILTER = '''                if (row.Session == sessionId)
                {
                    members.Add(new ProcessIdentity(row.Pid, row.Started));
                }'''
SESSION_FILTER_OFF = '''                _ = sessionId;'''

# ── M11 alive 不看启动身份 ───────────────────────────────────────────────
ALIVE_STARTED = '''            && row.Started == identity.Started
            && !IsQuiescent(row.State);'''
ALIVE_STARTED_OFF = '''            && !IsQuiescent(row.State);'''

# ── M12 alive 不看状态 ───────────────────────────────────────────────────
ALIVE_STATE = '''            && row.Started == identity.Started
            && !IsQuiescent(row.State);'''
ALIVE_STATE_OFF = '''            && row.Started == identity.Started;'''

# ── M13 Linux 前台组不看 tpgid>0 ─────────────────────────────────────────
LINUX_FOREGROUND = '''        return tpgid is { } value && value > 0 ? value : null;'''
LINUX_FOREGROUND_OFF = '''        return tpgid;'''

# ── M14 macOS 前台组不看 >0 ──────────────────────────────────────────────
MAC_FOREGROUND = '''                System.Globalization.CultureInfo.InvariantCulture, out var value) && value > 0
                ? value
                : null;'''
MAC_FOREGROUND_OFF = '''                System.Globalization.CultureInfo.InvariantCulture, out var value)
                ? value
                : null;'''

# ── M15 macOS 前台组不在场上抛 ───────────────────────────────────────────
MAC_TRY = '''        catch (Exception)
        {
            return null;
        }
    }

    /// <inheritdoc />
    /// <remarks>与上游一致的常量 <see langword="false"/>：<c>ps</c> 给不出 stdin 等待的证据。</remarks>'''
MAC_TRY_OFF = '''        finally
        {
            _ = shellPid;
        }
    }

    /// <inheritdoc />
    /// <remarks>与上游一致的常量 <see langword="false"/>：<c>ps</c> 给不出 stdin 等待的证据。</remarks>'''

# ── M16 macOS 发信号前不重读表 ───────────────────────────────────────────
MAC_FENCE = '''        // ⚠️ 这里的 IsAlive **重新读表**，不复用调用方可能持有的观察。
        if (IsAlive(identity))
        {
            internals.Kill(identity.Pid, ProcessTerminationSignals.ToWire(signal));
        }'''
MAC_FENCE_OFF = '''        internals.Kill(identity.Pid, ProcessTerminationSignals.ToWire(signal));'''

# ── M17 平台不支持时退回 Windows ─────────────────────────────────────────
UNSUPPORTED = '''            _ => throw new ArgumentOutOfRangeException(
                nameof(platform),
                platform,
                $"subprocess-local: terminal inspection is unsupported on platform {platform}"),'''
UNSUPPORTED_OFF = '''            _ => new WindowsProcessInspector(),'''

MUTATIONS = [
    # M1 按空白切 ⇒ 进程名带空格时字段错位，解析出错的 pgrp／身份。
    #     实测连带三条：T631（断言 Tree 的身份）、T633（断言组内匹配，pgrp 错位就匹配不上）、
    #     T634（直接断言解析结果）——它们都走 `LinuxProcStat.Parse`。
    ("M1", "ppi", PAREN_PARSE, PAREN_PARSE_OFF, {"T631", "T633", "T634"}),
    # M2 状态不要求单字符 ⇒ `SS` 也当合法。
    ("M2", "ppi", STATE_ONE, STATE_ONE_OFF, {"T634"}),
    # M3 起始身份取错下标 ⇒ 身份变成别的字段（`fields[18]` 是 starttime 前面那个 padding 0）。
    #     ⚠️ 实测连带 T631 而不是 T635：T631 也断言 `Tree(10)` 给出的身份，而 T635 的 macOS 表
    #     走 ps 的 `lstart` 列、根本不经 `LinuxProcStat.Parse` ⇒ 绿得有理。
    ("M3", "ppi", STARTED_INDEX, STARTED_INDEX_OFF, {"T631", "T634"}),
    # M4 读不到时给空快照 ⇒ "我不知道"伪装成"是空的"。
    ("M4", "ppi", SNAPSHOT_THROW, SNAPSHOT_THROW_OFF, {"T631"}),
    # M5 匹配不上给 false ⇒ 与"全是僵尸"混成一件事。
    ("M5", "ppi", NO_MATCH, NO_MATCH_OFF, {"T633"}),
    # M6 僵尸算活着 ⇒ 不可发信号的行变成可发。
    ("M6", "ppi", QUIESCENT, QUIESCENT_OFF, {"T633", "T634"}),
    # M7 父优先 ⇒ 拆除时先杀父，子被重新拉起。
    ("M7", "ppi", CHILDREN_FIRST, CHILDREN_FIRST_OFF, {"T634", "T635"}),
    # M8 去掉成环保护 ⇒ 父指针成环时栈溢出（崩溃型）。
    ("M8", "ppi", VISITED, VISITED_OFF, {"T635"},
     "Dsh.Tools.Tests.PosixProcessInspectorTests.ReadsTpgidAndProcessTreesContainsCyclesAndIdentityFencesSignals"),
    # M9 不按根裁剪 ⇒ 缺席的根也返回整张表。
    ("M9", "ppi", ROOT_CHECK, ROOT_CHECK_OFF, {"T634", "T635"}),
    # M10 会话恒空 ⇒ session 问句永远给空。
    ("M10", "ppi", SESSION_FILTER, SESSION_FILTER_OFF, {"T634"}),
    # M11 alive 不看启动身份 ⇒ PID 复用护栏失效。
    ("M11", "ppi", ALIVE_STARTED, ALIVE_STARTED_OFF, {"T634"}),
    # M12 alive 不看状态 ⇒ 僵尸算活着。
    ("M12", "ppi", ALIVE_STATE, ALIVE_STATE_OFF, {"T634"}),
    # M13 Linux 前台组不看 tpgid>0 ⇒ 给调用方一个 -1 组。
    ("M13", "ppi", LINUX_FOREGROUND, LINUX_FOREGROUND_OFF, {"T634"}),
    # M14 macOS 前台组不看 >0 ⇒ 同上。
    ("M14", "ppi", MAC_FOREGROUND, MAC_FOREGROUND_OFF, {"T637"}),
    # M15 macOS 前台组不在场就抛 ⇒ 该给 null 的地方炸出来。
    ("M15", "ppi", MAC_TRY, MAC_TRY_OFF, {"T637"}),
    # M16 发信号前不重读表 ⇒ 早先的观察顶替信号前一刻的检查。
    #     连带 T635：那条也断言 macOS 的 `signalProcess(…, "missing")` 不发信号。
    ("M16", "ppi", MAC_FENCE, MAC_FENCE_OFF, {"T635", "T636"}),
    # M17 平台不支持时退回 Windows ⇒ "不知道"伪装成"能查"。
    ("M17", "ppi", UNSUPPORTED, UNSUPPORTED_OFF, {"T637"}),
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


def run_one(method: str) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE), "-method", method], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=300,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


CRASH_RE = re.compile(r"^(?:Stack overflow\.|Fatal error\.)", re.M)


def crashed_on(output: str, method: str) -> bool:
    return bool(CRASH_RE.search(output)) and method in output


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
    for row in MUTATIONS:
        label, key, anchor, replacement = row[0], row[1], row[2], row[3]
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
        for row in mutations:
            label, key, anchor, replacement, expected = row[0], row[1], row[2], row[3], row[4]
            crash_target = row[5] if len(row) > 5 else ""
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                if crash_target:
                    outs = [run_one(crash_target) for _ in range(2)]
                    (RAWS / f"mut486_{label}.log").write_text(outs[0][1], encoding="utf-8")
                    crashed = [crashed_on(out, crash_target) for _, out in outs]
                    actual = expected if all(crashed) else set()
                    verdict = (
                        "TIMEOUT" if any(c == -1 for c, _ in outs)
                        else "RED" if all(crashed) else "GREEN"
                    )
                    rows.append((label, expected, actual, verdict))
                    print(f"{label} {verdict} crash={crashed} actual={sorted(actual)}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut486_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 591" in out for _, out in restore_outs)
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
