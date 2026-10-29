"""§171 的变异测试（B3.1j：`sessionProjections` 的读阶梯 —— `viewCheckpoint` / `restore` / `hydrate`）。

模板照 §170 那份（`mutate_session_projection.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是 `--no-build` 出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

每条打一条通道：

  M1  `viewCheckpoint` 不看版本（版本不符的行照样给值）
  M2  `viewCheckpoint` 的状态校验改成抛（"旧但永远不错"变成"旧就炸"）
  M3  `viewCheckpoint` 不排除纯宿主单元（把它们的状态当视图端出去）
  M4  `restore` 在中途起读时对不可用行不拒绝（静默重折，丢掉前缀）
  M5  `restore` 的可用判定漏掉"不越过末端"
  M6  `restore` 的可用判定漏掉"不早于 `baseSeq - 1`"
  M7  `restore` 的折叠起点多算一条
  M8  `restore` 刷新后的行用 `baseSeq` 当水位（空尾部才看得出来）
  M9  `restore` 不校验跨过缺失的序号
  M10 `restore` 把纯宿主状态也写进视图
  M11 `restore` 不校验可用行的状态
  M12 `cachedSnapshot` 的共享水位取最大而不是最小 —— **本片不可观测**，见 §171
  M13 `advanceCell` 变化时不轮转视图缓冲 —— **本片不可观测**，见 §170 / §171
  M14 `hydrate` 允许把已经更靠前的 cell 退回去

用法：

    python porting/scripts/mutate_projection_read_ladder.py         # 全部
    python porting/scripts/mutate_projection_read_ladder.py M7      # 只重跑第 7 条
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCE = REPO / "src" / "Dsh.Session.Projection"
TEST = REPO / "test" / "Dsh.Session.Projection.Tests" / "Dsh.Session.Projection.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.Session.Projection.Tests" / "bin" / "Debug" / "net10.0" / "Dsh.Session.Projection.Tests.exe"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-read-ladder-pristine")
LOCK = PRISTINE.parent / "mut-read-ladder.lock"

ONLY = {name.upper() for name in sys.argv[1:]}

REG = "SessionProjectionRegistry.cs"

MUTATIONS = [
    (
        "M1 viewCheckpoint 不看版本",
        [(REG,
          "            var row = checkpoint.Row(registration.Unit.Key);\n"
          "            if (row is null || row.Ver != registration.Unit.StateVersion)",
          "            var row = checkpoint.Row(registration.Unit.Key);\n"
          "            if (row is null)")],
        ["ViewCheckpointServesVersionMatchingRowsWithoutAnyLog"],
    ),
    (
        "M2 viewCheckpoint 的坏状态改成抛",
        [(REG,
          "            if (!TryParse(registration.Unit.StateSchema, row.Value, out var state))\n"
          "            {\n"
          "                continue;\n"
          "            }",
          "            var state = Parse(registration.Unit.StateSchema, row.Value);")],
        ["RejectsVersionMatchingRowsWhoseStateNoLongerMatchesTheSchema"],
    ),
    (
        "M3 viewCheckpoint 不排除纯宿主",
        # 两段同改：先把"没有 wire 就跳过"摘掉，再让没有 wire 的键直接端状态出去。
        # 只摘第一段的话，`wire.View(state)` 会在空引用上炸——那种红是平台判的，不是判据。
        [(REG,
          "            var wire = registration.Unit.Wire;\n"
          "            if (wire is null)\n"
          "            {\n"
          "                continue;\n"
          "            }\n\n",
          "            var wire = registration.Unit.Wire;\n\n"),
         (REG,
          "            values[registration.Unit.Key] = Parse(wire.ViewSchema, wire.View(state));\n"
          "        }\n\n        return values;",
          "            values[registration.Unit.Key] = wire is null\n"
          "                ? state\n"
          "                : Parse(wire.ViewSchema, wire.View(state));\n"
          "        }\n\n        return values;")],
        ["ViewCheckpointAndRestoreExcludeHostOnlyStateWhileRetainingItsCheckpoint"],
    ),
    (
        "M4 restore 中途起读不拒绝不可用行",
        # 改成 `!= 0`（恒假）而不是 `> 1`：后者只在 baseSeq == 1 时才有差别，
        # 而三条用例的 baseSeq 分别是 3、3、9 —— 那种变异跑出来是绿的，但绿的原因是
        # "改的那一格根本落不到被判的路径上"，不是"判据没判住"（第一版就这么绿的）。
        [(REG, "            if (!usable && baseSeq.Value > 0)", "            if (!usable && baseSeq.Value < 0)")],
        ["RestoreFoldsTheTailPastEachUsableRowAndRefoldsFromInitOnVersionMismatch",
         "RestoreOverASuffixFoldsOnlyPastEachRowWatermarkAndServesAnExactEmptyTailCut",
         "RestoreRejectsARowClaimingEventsPastTheSuppliedLogEnd"],
    ),
    (
        "M5 restore 可用判定漏掉末端上界",
        [(REG, "                && row.Seq <= endSeq;", "                && row.Seq <= endSeq + 1;")],
        ["RestoreRejectsARowClaimingEventsPastTheSuppliedLogEnd"],
    ),
    (
        "M6 restore 可用判定漏掉起点下界",
        [(REG, "                && row.Seq >= beforeBase", "                && row.Seq >= -1")],
        ["RestoreOverASuffixFoldsOnlyPastEachRowWatermarkAndServesAnExactEmptyTailCut"],
    ),
    (
        "M7 restore 折叠起点多算一条",
        [(REG, "            for (var index = from - baseSeq.Value + 1; index < events.Count; index++)",
          "            for (var index = from - baseSeq.Value + 2; index < events.Count; index++)")],
        ["RestoreOverASuffixFoldsOnlyPastEachRowWatermarkAndServesAnExactEmptyTailCut"],
    ),
    (
        "M8 刷新行的水位写成 baseSeq",
        [(REG, "            refreshed[unit.Key] = new ProjectionCheckpointRow(unit.StateVersion, endSeq, state);",
          "            refreshed[unit.Key] = new ProjectionCheckpointRow(\n"
          "                unit.StateVersion,\n"
          "                events.Count > 0 ? endSeq : baseSeq.Value,\n"
          "                state);")],
        ["ViewCheckpointAndRestoreExcludeHostOnlyStateWhileRetainingItsCheckpoint"],
    ),
    (
        "M9 restore 不校验缺号",
        # 换掉整段 throw 之后 `expectedSeq` 会变成"赋值未用"（IDE0059 / CS0219），
        # 本仓警告即错误 ⇒ 补一句 `_ = expectedSeq;` 让变异自己也能编译。
        [(REG,
          "                var expectedSeq = baseSeq.Value + index;\n"
          "                var sessionEvent = events[(int)index];\n"
          "                if (sessionEvent is null || sessionEvent.Seq.Value != expectedSeq)\n"
          "                {\n"
          "                    throw new InvalidOperationException(\n"
          "                        $\"session projection {Quote(unit.Key)} cannot restore across missing seq {expectedSeq}\");\n"
          "                }",
          "                var expectedSeq = baseSeq.Value + index;\n"
          "                _ = expectedSeq;\n"
          "                var sessionEvent = events[(int)index];")],
        ["RestoreFoldsTheTailPastEachUsableRowAndRefoldsFromInitOnVersionMismatch"],
    ),
    (
        "M10 restore 把纯宿主状态也写进视图",
        [(REG,
          "            if (unit.Wire is { } wire)\n"
          "            {\n"
          "                values[unit.Key] = Parse(wire.ViewSchema, wire.View(state));\n"
          "            }",
          "            if (unit.Wire is { } wire)\n"
          "            {\n"
          "                values[unit.Key] = Parse(wire.ViewSchema, wire.View(state));\n"
          "            }\n"
          "            else\n"
          "            {\n"
          "                values[unit.Key] = state;\n"
          "            }")],
        ["RestoreFoldsTheTailPastEachUsableRowAndRefoldsFromInitOnVersionMismatch",
         "ViewCheckpointAndRestoreExcludeHostOnlyStateWhileRetainingItsCheckpoint"],
    ),
    (
        "M11 restore 不校验可用行的状态",
        [(REG,
          "            var state = usable ? Parse(unit.StateSchema, row!.Value) : unit.Init(header, inheritedEventCount);",
          "            var state = usable ? row!.Value : unit.Init(header, inheritedEventCount);")],
        ["RejectsVersionMatchingRowsWhoseStateNoLongerMatchesTheSchema"],
    ),
    (
        "M12 cachedSnapshot 的共享水位取最大（不可观测）",
        [(REG, "            if (asOfSeq is null || cell.ObservedSeq < asOfSeq)",
          "            if (asOfSeq is null || cell.ObservedSeq > asOfSeq)")],
        ["CachedSnapshotServesOnlyMaterialisedCellsAndOmitsMissingOnes"],
    ),
    (
        "M13 advanceCell 不轮转视图缓冲（不可观测）",
        # `Prompt`/`Promote` 只在这里与 `Drive` 里各出现一次，片段带上方法内的上下文才唯一。
        [(REG,
          "            var next = unit.Apply(cell.State, sessionEvent);\n"
          "            if (!ProjectionIdentity.Same(next, cell.State))\n"
          "            {\n"
          "                cell.Views.Promote();\n"
          "            }",
          "            var next = unit.Apply(cell.State, sessionEvent);\n"
          "            if (!ProjectionIdentity.Same(next, cell.State))\n"
          "            {\n"
          "                _ = cell.Views;\n"
          "            }")],
        [],
    ),
    (
        "M14 hydrate 允许把更靠前的 cell 退回去",
        [(REG,
          "            if (registration.Cells.TryGetValue(session, out var cell) && cell.ObservedSeq > row.Seq)",
          "            if (registration.Cells.TryGetValue(session, out var cell) && cell.ObservedSeq < row.Seq)")],
        ["HydrateNeverRollsAnAlreadyFurtherCellBack"],
    ),
    (
        "M15 restore 的可用判定漏掉版本",
        [(REG, "                && row.Ver == unit.StateVersion", "                && row.Ver >= 0")],
        ["RestoreFoldsTheTailPastEachUsableRowAndRefoldsFromInitOnVersionMismatch"],
    ),
]


def run(cmd, timeout=None, cwd=None):
    # ⚠️ 输出**必须**落到文件，不能用 `capture_output=True`（那两条管道是同一件事）。
    # 实测（§170）：同一个二进制，stdout/stderr 接管道时 30 次里有 2 次整个进程不退出。
    out_path = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-read-ladder-run.txt"
    with open(out_path, "wb") as sink:
        try:
            done = subprocess.run(
                cmd,
                cwd=str(cwd or REPO),
                stdout=sink,
                stderr=subprocess.STDOUT,
                timeout=timeout,
            )
        except subprocess.TimeoutExpired:
            for image in ("Dsh.Session.Projection.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            return 124, f"<timeout after {timeout}s>"

    return done.returncode, out_path.read_text(encoding="utf-8", errors="replace")


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    for path in SOURCE.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.iterdir():
        target = SOURCE / path.name
        shutil.copyfile(path, target)
        os.utime(target, None)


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
            return match
    return None


def main():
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
    for image in ("Dsh.Session.Projection.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.iterdir()))} files", flush=True)

    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or "error" in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER), "-parallel", "none"], timeout=600, cwd=RUNNER.parent)
    base = summary(out)
    print(f"BASELINE TEST: {base.group(0) if base else '<no summary line>'}", flush=True)
    if code != 0 or base is None or int(base.group(2)) != 0 or int(base.group(3)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4

    verdicts = []
    for label, patches, expected in MUTATIONS:
        if ONLY and label.split()[0] not in ONLY:
            continue
        restore()

        bad = None
        for filename, old, new in patches:
            target = SOURCE / filename
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times in {filename}: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8")
            os.utime(target, None)

        if bad is not None:
            print(f"{label}: INVALID -- {bad}", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
        if code != 0 or "error" in out:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run([str(RUNNER), "-parallel", "none"], timeout=600, cwd=RUNNER.parent)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        landed = [name for name in expected if name in reds]
        state = "RED" if code != 0 or reds else "GREEN"
        print(f"{label}: {state} | failed={reds} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = run([str(RUNNER), "-parallel", "none"], timeout=600, cwd=RUNNER.parent)
    tail = summary(out)
    print(f"RESTORE TEST: {tail.group(0) if tail else '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
