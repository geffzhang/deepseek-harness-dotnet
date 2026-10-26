"""§144 的变异测试：`@deepseek-ai/dsh-atomic-write`（`writeFileAtomic` ＋ `withFileLock`）。

模板照 §135–§143 那几份，四条硬要求原样保留：pristine 且**校验基线全绿**、还原用整文件复制
＋ `utime`、片段次数≠1 记 `INVALID`、`timeout` ＋ 单实例锁。只动一个工程、只跑一个测试工程。

二十三条，每条打一条通道（括号里是应当变红的那条用例）：

基础件（`PhysicalFileSystem` / 记录形状）
  M1  记录锚点 `\\z` 换成 `$`（`"12\\n\\n"` 被当成合法记录）      WaitsForTheLockOfEveryRecord…
  M2  不再拒 pid 0（进程组）                                    WaitsForTheLockOfEveryRecord…
  M3  不再拒自己的 pid（探不到自己的运行时接管自己的锁）          KeepsItsOwnLockWhenTheRuntimeCannotProbeItself
  M4  探针结论无视（一律当作"已经走了"）                          WaitsForTheLockOfEveryRecord…
  M5  int32 上限去掉（`2147483648` 当真 pid）                    WaitsForTheLockOfEveryRecord…

改名（`writeFileAtomic`）
  M6  重试上限 8 → 7（九次尝试变八次）                            LeavesNoTempSiblingAfterBoundedWindowsRetriesExpire
  M7  瞬时错误集合丢 `Busy`                                      RetriesTransientWindowsRenameInterference
  M8  退避不乘 2                                                 RetriesTransientWindowsRenameInterference
  M9  退避上限 200ms → 2000ms                                    LeavesNoTempSiblingAfterBoundedWindowsRetriesExpire
  M10 非 Windows 也重试                                          DoesNotRetryRenamePermissionFailuresOutsideWindows
  M11 失败时不删临时文件                                          LeavesNoTempSiblingAfterBoundedWindowsRetriesExpire

取锁（`withFileLock`）
  M12 `AlreadyExists` 不算争用（直接抛）                          TakesOverALockWhoseHolderExited
  M13 `EPERM` 一律算争用（不看那条路在不在）                       PreservesPersistentEpermWhenNoLockPathExists
  M14 未确认的 `EPERM` 无限原谅（不再只原谅一次）                   PreservesPersistentEpermWhenNoLockPathExists
  M15 接管之后不 `continue`（不立刻重试）                          TakesOverALockWhoseHolderExited
  M16 接管前不重读记录（只看"还在不在"）                           KeepsALockThatAnotherContenderAcquiredWhile…
  M17 接管时不再复核持锁者仍不在                                   KeepsALockWhoseHolderReusedTheExitedPidWhile…
  M18 claim 名字不再由记录内容决定                                  LeavesAnExitedHoldersLockToTheContenderThatClaimedItsRecord
  M19 claim 的 `EPERM` 不算争用（改抛）                            RetriesAfterAClaimIsRefusedWithEperm
  M20 claim 的其他错误返回 false（不抛）                            SurfacesAClaimFailureThatIsNotContention
  M21 claim 删不掉就抛                                            RunsTheOperationWhenItsClaimCannotBeRemovedAfterwards
  M22 `finally` 里删锁失败又被吞掉                                 SurfacesAnUnreleasableLockAfterRunningTheOperation
  M23 `Wait ?? DefaultLockWait` 退回 `options.Wait`（永不超时）     WaitsForTheDefaultLimitWhenTheCallerStatesNone

两条刻意的取舍：

  - **不给 `TryReadTextAsync` / `WriteNewAsync` 的共享位写变异。** 它确实是实测出来的缺陷
    （`FileShare.Delete` 缺失让"读着就删不掉"，八路竞争者十次红六次），但**判据本身是并发的**：
    改成 `FileShare.Read` 之后 `AdmitsOneContenderAtATime…` 只有约六成概率变红。写一条靠概率
    变红的变异等于在表里放一个假绿，所以它只记在 `C185` 与路线图里，不进这张表。
  - **不给 `RandomSuffix()` 写变异**（临时文件名多随机一位）：没有任何用例判它的长度，
    而那一位的用处是"别撞车"，撞车本身要几亿次才出现。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
ATOMIC = REPO / "src" / "Dsh.AtomicWrite"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-atomic-pristine")
LOCK = PRISTINE.parent / "mut-atomic.lock"

FILE = (ATOMIC, "AtomicFile.cs")
PHYSICAL = (ATOMIC, "PhysicalFileSystem.cs")

TESTS = "test/Dsh.AtomicWrite.Tests/Dsh.AtomicWrite.Tests.csproj"

MUTATIONS = [
    (
        "M1 记录锚点换 $",
        FILE,
        r'[GeneratedRegex(@"\A[0-9]+\n\z", RegexOptions.CultureInvariant)]',
        r'[GeneratedRegex(@"^[0-9]+\n$", RegexOptions.CultureInvariant)]',
        ["WaitsForTheLockOfEveryRecordThatProvesNothingAboutItsHolder"],
    ),
    (
        "M2 不拒 pid 0",
        FILE,
        "        if (pid == 0 || pid > 0x7fffffff) return false;\n",
        "        if (pid > 0x7fffffff) return false;\n",
        ["WaitsForTheLockOfEveryRecordThatProvesNothingAboutItsHolder"],
    ),
    (
        "M3 不拒自己的 pid",
        FILE,
        "        if (pid == fileSystem.CurrentProcessId) return false;\n",
        # 恒假但**不是编译期常量**：既不触发 CS0162，也不把 `CurrentProcessId` 变成"从未使用"。
        "        if (pid == fileSystem.CurrentProcessId && pid < 0) return false;\n",
        ["KeepsItsOwnLockWhenTheRuntimeCannotProbeItself"],
    ),
    (
        "M4 探针结论无视",
        FILE,
        "        return fileSystem.ReportsAbsent((int)pid);\n",
        "        _ = fileSystem.ReportsAbsent((int)pid);\n        return true;\n",
        ["WaitsForTheLockOfEveryRecordThatProvesNothingAboutItsHolder"],
    ),
    (
        "M5 去掉 int32 上限",
        FILE,
        "        if (pid == 0 || pid > 0x7fffffff) return false;\n",
        "        if (pid == 0) return false;\n",
        ["WaitsForTheLockOfEveryRecordThatProvesNothingAboutItsHolder"],
    ),
    (
        "M6 重试上限 8→7",
        FILE,
        "    private const int RenameRetryLimit = 8;\n",
        "    private const int RenameRetryLimit = 7;\n",
        ["LeavesNoTempSiblingAfterBoundedWindowsRetriesExpire"],
    ),
    (
        "M7 瞬时集合丢 Busy",
        FILE,
        "        && error.Code is AtomicFileErrorCode.Access or AtomicFileErrorCode.Busy or AtomicFileErrorCode.Permission;\n",
        "        && error.Code is AtomicFileErrorCode.Access or AtomicFileErrorCode.Permission;\n",
        ["RetriesTransientWindowsRenameInterference"],
    ),
    (
        "M8 退避不翻倍",
        FILE,
        "        TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, RetryMax.TotalMilliseconds));\n",
        "        TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 1, RetryMax.TotalMilliseconds));\n",
        ["RetriesTransientWindowsRenameInterference"],
    ),
    (
        "M9 退避上限放大",
        FILE,
        "    private static readonly TimeSpan RetryMax = TimeSpan.FromMilliseconds(200);\n",
        "    private static readonly TimeSpan RetryMax = TimeSpan.FromMilliseconds(2000);\n",
        ["LeavesNoTempSiblingAfterBoundedWindowsRetriesExpire"],
    ),
    (
        "M10 平台判断取反",
        FILE,
        "        fileSystem.IsWindows\n        && error.Code is AtomicFileErrorCode.Access",
        "        !fileSystem.IsWindows\n        && error.Code is AtomicFileErrorCode.Access",
        ["DoesNotRetryRenamePermissionFailuresOutsideWindows"],
    ),
    (
        "M11 失败不删临时文件",
        FILE,
        "            await fileSystem.DeleteAsync(temp).ConfigureAwait(false);\n            throw;\n",
        "            _ = temp;\n            throw;\n",
        ["LeavesNoTempSiblingAfterBoundedWindowsRetriesExpire"],
    ),
    (
        "M12 AlreadyExists 不算争用",
        FILE,
        "        if (error.Code == AtomicFileErrorCode.AlreadyExists) return true;\n",
        "        if (error.Code == AtomicFileErrorCode.AlreadyExists) return false;\n",
        ["TakesOverALockWhoseHolderExited"],
    ),
    (
        "M13 EPERM 一律算争用",
        FILE,
        "        return await fileSystem.ExistsAsync(lockPath).ConfigureAwait(false);\n",
        "        _ = await fileSystem.ExistsAsync(lockPath).ConfigureAwait(false);\n        return true;\n",
        ["PreservesPersistentEpermWhenNoLockPathExists"],
    ),
    (
        "M14 未确认 EPERM 无限原谅",
        FILE,
        "                    retriedUnconfirmedPermissionError = true;\n",
        "                    retriedUnconfirmedPermissionError = false;\n",
        ["PreservesPersistentEpermWhenNoLockPathExists"],
    ),
    (
        "M15 接管后不立刻重试",
        FILE,
        "                    // 差这一下，`waitMs: 0` 的接管就永远失败。\n                    continue;\n",
        "                    // 差这一下，`waitMs: 0` 的接管就永远失败。\n                    break;\n",
        ["TakesOverALockWhoseHolderExited"],
    ),
    (
        "M16 接管前不重读记录",
        FILE,
        "            if (!string.Equals(current, record, StringComparison.Ordinal) || !HolderExited(fileSystem, record))\n",
        "            if (current is null)\n",
        ["KeepsALockThatAnotherContenderAcquiredWhileThisOneClaimedTheExitedRecord"],
    ),
    (
        "M17 接管不复核持锁者",
        FILE,
        "            if (!string.Equals(current, record, StringComparison.Ordinal) || !HolderExited(fileSystem, record))\n",
        "            if (!string.Equals(current, record, StringComparison.Ordinal))\n",
        ["KeepsALockWhoseHolderReusedTheExitedPidWhileThisContenderClaimedIt"],
    ),
    (
        "M18 claim 名字与记录无关",
        FILE,
        "        Convert.ToHexStringLower(SHA256.HashData(Utf8(record).Span))[..16];\n",
        "        Convert.ToHexStringLower(SHA256.HashData(Utf8(record).Span))[..8]\n"
        "        + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));\n",
        ["LeavesAnExitedHoldersLockToTheContenderThatClaimedItsRecord"],
    ),
    (
        "M19 claim 的 EPERM 不算争用",
        FILE,
        "            if (error.Code is AtomicFileErrorCode.AlreadyExists or AtomicFileErrorCode.Permission) return false;\n",
        "            if (error.Code is AtomicFileErrorCode.AlreadyExists) return false;\n",
        ["RetriesAfterAClaimIsRefusedWithEperm"],
    ),
    (
        "M20 claim 的其他错误返回 false",
        FILE,
        "            if (error.Code is AtomicFileErrorCode.AlreadyExists or AtomicFileErrorCode.Permission) return false;\n"
        "            throw;\n",
        "            if (error.Code is AtomicFileErrorCode.AlreadyExists or AtomicFileErrorCode.Permission) return false;\n"
        "            _ = error;\n"
        "            return false;\n",
        ["SurfacesAClaimFailureThatIsNotContention"],
    ),
    (
        "M21 claim 删不掉就抛",
        FILE,
        "                // 残留的 claim 命名的是一条**已经不是当前锁**的记录，所以它挡不住以后任何接管。\n"
        "                _ = error;\n",
        "                throw;\n",
        ["RunsTheOperationWhenItsClaimCannotBeRemovedAfterwards"],
    ),
    (
        "M22 finally 又吞掉删锁失败",
        FILE,
        "            await fileSystem.DeleteAsync(lockPath).ConfigureAwait(false);\n        }\n    }\n",
        "            try\n"
        "            {\n"
        "                await fileSystem.DeleteAsync(lockPath).ConfigureAwait(false);\n"
        "            }\n"
        "            catch (Exception error) when (error is IOException)\n"
        "            {\n"
        "                _ = error;\n"
        "            }\n"
        "        }\n    }\n",
        ["SurfacesAnUnreleasableLockAfterRunningTheOperation"],
    ),
    (
        "M23 没给上限就永不超时",
        FILE,
        "            if (Stopwatch.GetElapsedTime(started) >= (options.Wait ?? DefaultLockWait))\n",
        "            if (Stopwatch.GetElapsedTime(started) >= options.Wait)\n",
        ["WaitsForTheDefaultLimitWhenTheCallerStatesNone"],
    ),
]


def run(args, timeout=None):
    done = subprocess.run(
        args,
        cwd=str(REPO),
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=timeout,
    )
    return done.returncode, (done.stdout or "") + (done.stderr or "")


def snapshot():
    if not PRISTINE.exists():
        PRISTINE.mkdir(parents=True)
    for path in ATOMIC.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PRISTINE.glob("*.cs"):
        destination = ATOMIC / path.name
        if destination.exists():
            shutil.copyfile(path, destination)
            os.utime(destination, None)


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.startswith("失败 ") and ".Tests" in stripped:
            names.append(stripped.split()[1].split("(")[0])
    return sorted(set(names))


def summary(output):
    for line in output.splitlines():
        if line.startswith("已通过!") or line.startswith("失败!"):
            return line.strip()
    return "<no summary line>"


def baseline():
    code, out = run(["dotnet", "build", str(REPO / TESTS), "-v", "q", "--nologo"])
    if code != 0:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return False

    code, out = run(["dotnet", "test", str(REPO / TESTS), "--no-build", "--nologo"])
    line = summary(out)
    print(f"BASELINE: {line}", flush=True)
    match = re.search(r"失败:\s*(\d+)", line)
    if code != 0 or match is None or int(match.group(1)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        return False

    return True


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
    for image in ("Dsh.AtomicWrite.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    # **先丢旧快照再拍新的**，不能先 restore：上一次运行留下的 pristine 是**上一轮**的源码，
    # 用它去还原会把这一轮刚写的代码盖掉（§145 实测踩到：基线编不过，报的却是
    # 「SetVersionExemptionAsync 未定义」——它被上一轮的快照覆盖了）。
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    if not baseline():
        return 3

    wanted = [arg.upper() for arg in sys.argv[1:]]
    chosen = [m for m in MUTATIONS if not wanted or m[0].split()[0] in wanted]
    print(f"selected {len(chosen)}/{len(MUTATIONS)} mutations", flush=True)

    verdicts = []
    for label, (directory, filename), old, new, expected in chosen:
        restore()
        target = directory / filename
        text = target.read_text(encoding="utf-8")

        if text.count(old) != 1:
            print(f"{label}: INVALID -- fragment occurs {text.count(old)} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(text.replace(old, new, 1), encoding="utf-8")

        code, out = run(["dotnet", "build", str(REPO / TESTS), "-v", "q", "--nologo"])
        if code != 0:
            errors = [line.strip() for line in out.splitlines() if "error" in line]
            print(f"{label}: BUILD FAILED -- {errors[:2]}", flush=True)
            verdicts.append((label, "BUILD-FAILED", []))
            continue

        code, out = run(["dotnet", "test", str(REPO / TESTS), "--no-build", "--nologo"], timeout=240)
        if code == 124:
            print(f"{label}: TIMEOUT -- 某条用例挂住了（不是红灯，也不是绿）", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        reds = failed_tests(out)
        state = "RED" if code != 0 or reds else "GREEN"
        landed = [name for name in expected if any(name in red for red in reds)]
        print(f"{label}: {state} | failed={reds[:4]} | expected-hit={landed}", flush=True)
        verdicts.append((label, state, reds))

    restore()
    shutil.rmtree(PRISTINE, ignore_errors=True)
    snapshot()
    code, _ = run(["dotnet", "build", str(REPO / TESTS), "-v", "q", "--nologo"])
    print(f"RESTORE BUILD: {'ok' if code == 0 else 'FAILED'}", flush=True)
    code, out = run(["dotnet", "test", str(REPO / TESTS), "--no-build", "--nologo"])
    print(f"RESTORE TEST: {summary(out)}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
