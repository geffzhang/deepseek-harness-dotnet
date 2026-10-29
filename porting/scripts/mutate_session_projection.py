"""§170 的变异测试（B3.1i：`ctx.sessionProjections` 的活驱动半边）。

模板照 §169 那份（`mutate_architecture.py`），四条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是 `--no-build` 出来的
那个 exe、脚本末尾从 pristine 还原并重建（否则紧接着手动跑读到的是最后一条变异的二进制）。

**本片变异改的是 `src/Dsh.Session.Projection`，不是判据自己**（与 §169 相反）。
每条打一条通道：

  M1  负 `stateVersion` 不拒（`< 0` 退化成 `< -1`）
  M2  版本不符仍共享同一个键
  M3  释放时不减引用计数
  M4  引用计数归零仍不摘键
  M5  状态没变也走"算视图/发通知"那条路
  M6  没有监听器也算视图
  M7  视图缓冲不轮转（`Promote` 把上一格清空而不是搬过去）
  M8  `Promote` 不清当前格（监听器断开期间的变化被一条过期的上一格压掉）
  M9  `AdvanceCell` 不轮转视图缓冲 —— **本片不可观测**，见 §170
  M10 空日志的 `asOfSeq` 不是 -1
  M11 `Snapshot` 的键子集不过滤
  M12 `Snapshot` 不物化全部状态
  M13 检查点给活动引用而不是深拷贝
  M14 检查点行的版本写成 0
  M15 `restoreFloor` 不减一
  M16 `restoreFloor` 不看版本（版本不符的行也拿来算）
  M17 `ViewCell` 不校验视图
  M18 通知路径不校验视图
  M19 数字那一档退化成引用比较
  M20 `Number` 只认 double 背书（回到 §170 修掉的那个 bug）
  M21 `+0` 与 `-0` 判成相等
  M22 `TryGetState` 对未注册的键返回 true
  M23 `CachedSnapshot` 缺 cell 时去折历史（丢掉"不折"这条性质）
  M24 纯宿主单元也进快照

用法：

    python porting/scripts/mutate_session_projection.py         # 全部
    python porting/scripts/mutate_session_projection.py M7      # 只重跑第 7 条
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
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-projection-pristine")
LOCK = PRISTINE.parent / "mut-projection.lock"

ONLY = {name.upper() for name in sys.argv[1:]}

REG = "SessionProjectionRegistry.cs"
UNIT = "ProjectionUnit.cs"

MUTATIONS = [
    (
        "M1 负 stateVersion 不拒",
        [(REG, "        if (unit.StateVersion < 0)", "        if (unit.StateVersion < -1)")],
        ["RejectsANegativeStateVersionAtRegisterTime"],
    ),
    (
        "M2 版本不符仍共享",
        [(REG, "                    if (existing.Unit.StateVersion != unit.StateVersion)",
          "                    if (existing.Unit.StateVersion < 0)")],
        ["RefusesToShareAKeyAcrossAStateVersionChange"],
    ),
    (
        "M3 释放时不减引用计数",
        # 写成 `Refs = 1` 而不是 `Refs -= 0`：后者会被分析器当成"无效果的自减"，
        # 本仓警告即错误 ⇒ 变异会死在编译上，那种红不是判据抓的。
        [(REG, "        registration.Refs -= 1;", "        registration.Refs = 1;")],
        ["KeepsTheUnitUntilTheLastRegistrantReleasesIt", "RegisterDisposerRemovesTheKeyWithItsCellsAndFreesItForReregistration"],
    ),
    (
        "M4 归零仍不摘键",
        [(REG, "        if (registration.Refs == 0)", "        if (registration.Refs < 0)")],
        ["KeepsTheUnitUntilTheLastRegistrantReleasesIt", "RegisterDisposerRemovesTheKeyWithItsCellsAndFreesItForReregistration"],
    ),
    (
        "M5 状态没变也算视图",
        [(REG, "            if (!changed || unit.Wire is null)", "            if (unit.Wire is null)")],
        ["UpdatesHostOnlyUnitsWithoutPublishingThemToWireListeners",
         "MatchesEveryFourStateIdentitySequenceAcrossListenerGapsAndRawViewIdentities"],
    ),
    (
        "M6 没有监听器也算视图",
        [(REG, "            if (_listeners.Count == 0)", "            if (_listeners.Count < 0)")],
        ["DoesNotComputeAViewWhileNoChangeListenerExists"],
    ),
    (
        "M7 视图缓冲不轮转",
        [(REG, "            Previous = Current;", "            Previous = null;")],
        ["PublishesTheFirstObservedViewAndSuppressesLaterSameReferenceViews",
         "MatchesEveryFourStateIdentitySequenceAcrossListenerGapsAndRawViewIdentities"],
    ),
    (
        "M8 Promote 不清当前格",
        [(REG, "            Previous = Current;\n            Current = null;", "            Previous = Current;")],
        ["PublishesTheFirstViewAfterAnUnobservedStateChange"],
    ),
    (
        "M9 AdvanceCell 不轮转缓冲（本片不可观测）",
        [(REG, "            if (!ProjectionIdentity.Same(next, cell.State))\n            {\n                cell.Views.Promote();\n            }",
          "            if (!ProjectionIdentity.Same(next, cell.State))\n            {\n                _ = next;\n            }")],
        [],
    ),
    (
        "M10 空日志的 asOfSeq 不是 -1",
        [(REG, "offset.Value == 0 ? -1 : offset.Value - 1", "offset.Value == 0 ? 0 : offset.Value - 1")],
        ["ServesInitDerivedStateAndAsOfSeqMinusOneForAnEmptyLog"],
    ),
    (
        "M11 快照不按键子集过滤",
        [(REG, "            if (keys is not null && !keys.Contains(registration.Unit.Key))\n            {\n                continue;\n            }\n\n            values[registration.Unit.Key] = ViewCell",
          "            values[registration.Unit.Key] = ViewCell")],
        ["SnapshotAcceptsAKeySubsetButStillMaterialisesEveryState"],
    ),
    (
        "M12 快照不物化全部状态",
        [(REG, "        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);\n        MaterializeCells(session);",
          "        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);")],
        ["SnapshotAcceptsAKeySubsetButStillMaterialisesEveryState",
         "SnapshotMaterialisesEveryStateEvenForUnselectedKeys"],
    ),
    (
        "M13 检查点给活动引用",
        [(REG, "                cell.State?.DeepClone());", "                cell.State);")],
        ["CheckpointStatesAreDetachedClones"],
    ),
    (
        "M14 检查点版本写 0",
        [(REG, "            rows[registration.Unit.Key] = new ProjectionCheckpointRow(\n                registration.Unit.StateVersion,",
          "            rows[registration.Unit.Key] = new ProjectionCheckpointRow(\n                0,")],
        ["CheckpointsEveryUnitWithItsStateVersionAndWatermark"],
    ),
    (
        "M15 restoreFloor 不减一",
        [(REG, "new SessionLogOffset(Math.Max(floor.Value - 1, 0))", "new SessionLogOffset(Math.Max(floor.Value, 0))")],
        ["RestoreFloorAnchorsOneBelowTheLowestUsableWatermark"],
    ),
    (
        "M16 restoreFloor 不看版本",
        [(REG, "            var need = row is not null && row.Ver == registration.Unit.StateVersion",
          "            var need = row is not null")],
        ["RestoreFloorAnchorsOneBelowTheLowestUsableWatermark"],
    ),
    (
        "M17 ViewCell 不校验视图",
        [(REG, "        return Parse(wire.ViewSchema, wire.View(cell.State));", "        return wire.View(cell.State);")],
        ["FailsLoudWhenAUnitViewViolatesItsOwnSchema"],
    ),
    (
        "M18 通知路径不校验视图",
        [(REG, "            var validated = Parse(unit.Wire.ViewSchema, current);", "            var validated = current;")],
        ["KeepsAnInvalidViewAwayFromTheChangeFeedWithoutLosingTheEvent"],
    ),
    (
        "M19 数字档退化成引用比较",
        [(UNIT, "        return SameNumber(Number(left), Number(right));", "        return ReferenceEquals(left, right);")],
        ["NumbersCompareByValueAcrossBothBackings", "PositiveAndNegativeZeroAreNotIdentical"],
    ),
    (
        "M20 Number 只认 double 背书",
        # 这一条就是 §170 修掉的那个 bug：`JsonValue.Create(1L)` 是 long 背书、
        # `JsonNode.Parse("1")` 是 JsonElement 背书，`TryGetValue<double>` 两种都读不出来。
        [(UNIT, "        if (value.TryGetValue<double>(out var real))\n        {\n            return real;\n        }\n\n        if (value.TryGetValue<long>(out var integer))\n        {\n            return integer;\n        }\n\n        if (value.TryGetValue<decimal>(out var exact))\n        {\n            return (double)exact;\n        }\n",
          "        if (value.TryGetValue<JsonElement>(out _))\n        {\n            return value.GetValue<double>();\n        }\n")],
        ["NumbersCompareByValueAcrossBothBackings", "PositiveAndNegativeZeroAreNotIdentical"],
    ),
    (
        "M21 ±0 判成相等",
        [(UNIT, "            return double.IsNegative(left) == double.IsNegative(right);", "            return true;")],
        ["PositiveAndNegativeZeroAreNotIdentical"],
    ),
    (
        "M22 未注册的键返回 true",
        [(REG, "            state = null;\n            return false;", "            state = null;\n            return true;")],
        ["RegisterDisposerRemovesTheKeyWithItsCellsAndFreesItForReregistration",
         "RejectsANegativeStateVersionAtRegisterTime"],
    ),
    (
        "M23 CachedSnapshot 缺 cell 时去折历史",
        [(REG, "            if (!registration.Cells.TryGetValue(session, out var cell))\n            {\n                continue;\n            }",
          "            if (!registration.Cells.TryGetValue(session, out var cell))\n            {\n                cell = CellFor(registration, session);\n            }")],
        ["CachedSnapshotServesOnlyMaterialisedCellsAndOmitsMissingOnes"],
    ),
    (
        "M24 纯宿主单元也进快照",
        # 两个地方都有这段"wire 为空就跳过"，所以片段必须带上前面 `foreach` 那一行才唯一。
        [(REG, "        foreach (var registration in _registrations.Values)\n        {\n            if (registration.Unit.Wire is null)\n            {\n                continue;\n            }\n\n            if (keys is not null && !keys.Contains(registration.Unit.Key))\n            {\n                continue;\n            }\n\n            values[registration.Unit.Key] = ViewCell(registration, CellFor(registration, session));",
          "        foreach (var registration in _registrations.Values)\n        {\n            values[registration.Unit.Key] = ViewCell(registration, CellFor(registration, session));")],
        ["UpdatesHostOnlyUnitsWithoutPublishingThemToWireListeners"],
    ),
    (
        "M25 effect 挂在注册表自己的 fiber 上",
        # 两个方法里各有一处 `(caller ?? _ctx).Effect(`，所以片段必须带到方法体内第一行才唯一。
        [(REG, "        var handle = (caller ?? _ctx).Effect(\n            () =>\n            {\n                if (_registrations.TryGetValue(unit.Key, out var existing))",
          "        var handle = _ctx.Effect(\n            () =>\n            {\n                if (_registrations.TryGetValue(unit.Key, out var existing))"),
         (REG, "        var handle = (caller ?? _ctx).Effect(\n            () =>\n            {\n                _listeners.Add(listener);",
          "        var handle = _ctx.Effect(\n            () =>\n            {\n                _listeners.Add(listener);")],
        ["RegistrationsAndListenersFollowTheOwningFiber"],
    ),
]


def run(cmd, timeout=None, cwd=None):
    # ⚠️ 输出**必须**落到文件，不能用 `capture_output=True`（那两条管道是同一件事）。
    # 实测：同一个二进制，stdout/stderr 接管道时 30 次里有 2 次整个进程不退出（无汇总行、无输出），
    # 改成文件重定向后连跑 60 次一次也没有。第 1 轮 25 条变异里 M2/M12 报 TIMEOUT（各 600 秒）
    # 就是它——单独重跑两条都正常变红。根因未查明（疑在 xunit v3 的 reporter 写管道那条路径），
    # 但规避手段明确：不走管道。
    out_path = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-projection-run.txt"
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
