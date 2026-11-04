r"""§247 的变异测试（`C368` 收口：`EventLossless` 白名单补全封闭集）。

模板照 §246 那份（`mut_round_trip.py`），硬要求原样保留：
起手先 `rmtree` 再 `snapshot()`、基线前**无条件重建**、变异后 `--nologo --no-incremental` 重建、
跑的是重建出来的那个 exe、输出走**文件重定向**而不是管道、每条变异的原始输出另存一份、
脚本末尾从 pristine 还原并重建。

单文件单工程：变异只动 `src/Dsh.Session.Persistence/EventLossless.cs`，
判据全在 `test/Dsh.Session.Persistence.Tests/StorageContractTests.cs`，
exe 沿 ProjectReference 直接重建后端，没有 §244 那种跨子目录问题。

⚠️ **这一片的 src 变了（§246 以来第一次动持久层的 src）**：`C368` 记的 gap 在本片关闭——
`AgentInboxSplicedEvent` 逐条过 `MessageCanStore`（通道⑧），同时反射探针把封闭集
扫出来后发现**审批三件套也没登记**（同族缺陷，症状一模一样：`Dsh.Approval` 里的
`session.Append` 在真后端上会被 fail-closed 拒掉），一并补进简单事件组。
封闭集二十类的探针结论见 EventLossless.cs 类头注。

判据名字（StorageContractTests，全为本仓补格——上游判整树，没有事件类型专项用例）：
  · A1 ACCEPT  = AcceptsASplicedBatchOfPlainInsertions
  · A2 REJECT  = RejectsANonJsonReplayStateInsideASplicedInsertion
  · A3 EVERY   = ChecksEveryInsertedMessageNotJustOneOfThem
  · A4 TRIO    = AcceptsTheApprovalAuditTrio

⚠️ **判别性设计**：A3 的插入列表是「一条好 + 一条坏」**两个方向各放一遍**——
M3（只查第一条）会漏掉第二条坏、M3 反过来只查最后一条的写法会漏掉第一条坏，
两个方向都红才钉住「每一条都下钻」。A2 是 M1（臂改恒真）的唯一落点之一；
A1 是 M2（臂改恒假）的落点。四条变异各红各的格子，没有一条靠别人兜底。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {
    "Dsh.Session.Persistence": REPO / "src" / "Dsh.Session.Persistence",
}
TEST = REPO / "test" / "Dsh.Session.Persistence.Tests" / "Dsh.Session.Persistence.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.Session.Persistence.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.Session.Persistence.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-lossless-spliced-pristine"
LOCK = PRISTINE.parent / "mut-lossless-spliced.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-lossless-spliced-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

LOSSLESS = "EventLossless.cs"
FILES = {
    LOSSLESS: SOURCES["Dsh.Session.Persistence"] / LOSSLESS,
}

# ── 本片四条 ──────────────────────────────────────────────────────────────
ACCEPT = "AcceptsASplicedBatchOfPlainInsertions"
REJECT = "RejectsANonJsonReplayStateInsideASplicedInsertion"
EVERY = "ChecksEveryInsertedMessageNotJustOneOfThem"
TRIO = "AcceptsTheApprovalAuditTrio"

# 整个测试工程的规模下限：StorageContractTests 22 条 + PersistenceErrorsTests 的存量。
# 变异若把工程打穿（编译错误被当成"没红"），汇总行要么没有要么数字骤减。
TOTAL_FLOOR = 20

# ── 片段（缩进带全，避免子串命中） ────────────────────────────────────────
SPLICE_ARM = """        AgentInboxSplicedEvent spliced => SplicedCanStore(spliced.Inserted),"""
FOREACH_ALL = """        foreach (var message in inserted)
        {
            if (!MessageCanStore(message))
            {
                return false;
            }
        }"""
APPROVAL_TAIL = """            or ApprovalAskedEvent or ApprovalDecidedEvent or ApprovalPolicyEvent => true,"""

MUTATIONS = [
    (
        # 臂改恒真：坏值随插入消息落盘，A2／A3 当场红。
        # A1／A4 仍绿——它们判的是接受，这一支放行不改变接受行为。
        "M1 splice 臂改恒真（不下钻插入消息）",
        [(LOSSLESS, SPLICE_ARM, """        AgentInboxSplicedEvent spliced => true,""")],
        [REJECT, EVERY],
    ),
    (
        # 臂改恒假（等于退回 fail-closed 的 `_ => false`）：C368 的原始症状，
        # 真回合的 inbox/spliced 落盘被拒，A1 当场红。
        "M2 splice 臂改恒假（退回未登记）",
        [(LOSSLESS, SPLICE_ARM, """        AgentInboxSplicedEvent spliced => false,""")],
        [ACCEPT],
    ),
    (
        # 只查第一条插入消息：A3 的「好 + 坏」方向拦不住（好在前坏在后）。
        # A2 只有一条插入消息，仍红得对——这正是"判别性"要求 A3 两个方向放坏值的原因。
        "M3 只下钻第一条插入消息",
        [(LOSSLESS, FOREACH_ALL,
          """        if (inserted.Count > 0 && !MessageCanStore(inserted[0]))
        {
            return false;
        }""")],
        [EVERY],
    ),
    (
        # 审批三件套从简单事件组除名：退回 fail-closed，A4 当场红。
        # 这是探针续章的牙齿：审批事件有自己的产出点（Dsh.Approval 的 session.Append），
        # 不是只在测试里构造得出来的类型。
        "M4 审批三件套除名（退回未登记）",
        [(LOSSLESS, APPROVAL_TAIL, """            => true,""")],
        [TRIO],
    ),
]


def run(cmd, timeout=900, cwd=None):
    with open(OUT, "wb") as sink:
        try:
            done = subprocess.run(
                cmd,
                cwd=str(cwd or REPO),
                stdout=sink,
                stderr=subprocess.STDOUT,
                timeout=timeout,
            )
        except subprocess.TimeoutExpired:
            for image in ("Dsh.Session.Persistence.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            return 124, f"<timeout after {timeout}s>"

    return done.returncode, OUT.read_text(encoding="utf-8", errors="replace")


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    for name, folder in SOURCES.items():
        destination = PRISTINE / name
        destination.mkdir(parents=True)
        for path in folder.glob("*.cs"):
            shutil.copy2(path, destination / path.name)


def restore():
    for name, folder in SOURCES.items():
        for path in folder.glob("*.cs"):
            shutil.copyfile(PRISTINE / name / path.name, path)
            os.utime(path, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.endswith("[FAIL]"):
            names.append(stripped.split()[0].split("(")[0].split(".")[-1])
    return sorted(set(names))


def summary(output):
    for line in output.splitlines():
        match = re.search(r"Total:\s*(\d+), Errors:\s*(\d+), Failed:\s*(\d+), Skipped:\s*(\d+)", line)
        if match:
            total, errors, failed, skipped = (int(match.group(i)) for i in (1, 2, 3, 4))
            return f"Total: {total}, Errors: {errors}, Failed: {failed}, Skipped: {skipped}"
        match = re.search(r"失败:\s*(\d+)，通过:\s*(\d+)，已跳过:\s*(\d+)，总计:\s*(\d+)", line)
        if match:
            failed, passed, skipped, total = (int(match.group(i)) for i in (1, 2, 3, 4))
            return f"Total: {total}, Errors: 0, Failed: {failed}, Skipped: {skipped}"
    return None


def check_fragments():
    problems = 0
    for label, patches, _expected in MUTATIONS:
        for filename, old, _new in patches:
            path = FILES.get(filename)
            if path is None:
                print(f"{label}: UNKNOWN FILE {filename}", flush=True)
                problems += 1
                continue
            count = path.read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x: {old.strip()[:70]!r}", flush=True)
                problems += 1
    print(f"fragment check: {len(MUTATIONS)} mutations, {problems} problems", flush=True)
    return 0 if problems == 0 else 6


def main():
    if CHECK_ONLY:
        return check_fragments()

    try:
        handle = os.open(str(LOCK), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
    except FileExistsError:
        print(f"ANOTHER RUN IN PROGRESS (lock: {LOCK}) -- 删掉锁文件再跑", flush=True)
        return 5

    os.write(handle, str(os.getpid()).encode("ascii"))
    os.close(handle)
    try:
        return run_all()
    finally:
        LOCK.unlink(missing_ok=True)


def run_all():
    for image in ("Dsh.Session.Persistence.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    print(f"pristine snapshot: {sum(len(list((PRISTINE / n).iterdir())) for n in SOURCES)} files", flush=True)

    # ⚠️ 基线前**无条件重建**：判据是 mtime，源码比 DLL 新就是脏。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
    base = summary(out)
    print(f"BASELINE TEST: {base or '<no summary line>'}", flush=True)
    if code != 0 or base is None:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4
    total = int(re.search(r"Total:\s*(\d+)", base).group(1))
    if total < TOTAL_FLOOR:
        print(f"BASELINE TOO SMALL: Total={total} < floor {TOTAL_FLOOR} -- 报数口径可疑，先查 exe", flush=True)
        return 7

    verdicts = []
    for label, patches, expected in MUTATIONS:
        if ONLY and label.split()[0] not in ONLY:
            continue
        restore()

        bad = None
        for filename, old, new in patches:
            target = FILES[filename]
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8", newline="")
            os.utime(target, None)

        if bad is not None:
            print(f"{label}: INVALID -- {bad}", flush=True)
            verdicts.append((label, "INVALID", [], expected))
            continue

        code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
        if code != 0 or " error " in out:
            errors = [line.strip() for line in out.splitlines() if " error " in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", [], expected))
            continue

        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", [], expected))
            continue

        # ⚠️ 只记判据名会丢掉"红在哪一格"：每条变异的原始输出另存一份。
        (OUT.parent / f"mut-lossless-spliced-{label.split()[0]}.txt").write_text(
            out, encoding="utf-8", errors="replace")

        reds = failed_tests(out)
        state = "RED" if code != 0 or reds else "GREEN"
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        print(f"{label}: {state} | failed={reds} | missed={missed} | extra={extra}", flush=True)
        verdicts.append((label, state, reds, expected))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    if code != 0:
        print(out[-3000:], flush=True)
        print("RESTORE TEST: skipped（源码已还原，但产物是空的）", flush=True)
    else:
        code, out = run([str(RUNNER)], timeout=180, cwd=REPO)
        print(f"RESTORE TEST: {summary(out) or '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    problems = 0
    for label, state, reds, expected in verdicts:
        missed = [name for name in expected if name not in reds]
        extra = [name for name in reds if name not in expected]
        if state != "RED" or missed or extra:
            problems += 1
        print(f"{label}: {state}", flush=True)
        print(f"    expected={expected}", flush=True)
        print(f"    missed={missed} extra={extra}", flush=True)

    reds = sum(1 for _label, state, _r, _e in verdicts if state == "RED")
    greens = sum(1 for _label, state, _r, _e in verdicts if state == "GREEN")
    print(f"\nRED={reds} GREEN={greens} OTHER={len(verdicts) - reds - greens}", flush=True)
    print(f"MUTATION SUITE: {'ALL DISCRIMINATING' if problems == 0 else f'{problems} PROBLEM(S)'}", flush=True)
    return 0 if problems == 0 else 8


if __name__ == "__main__":
    sys.exit(main())
