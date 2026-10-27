"""§157/B4.22a 的变异测试（`ProfileComposition.cs` ＋ `AppReadyLatch.cs`）。

沿用的硬要求（逐条都是前几片实测换来的，理由写在 `mutate_boothost.py` 的头注里）：

  1. 先验基线全绿，再拍 pristine 快照（脏树会让整批的还原全错）；
  2. 还原用整文件复制 ＋ `os.utime`（`copy2` 保留旧 mtime 会让 MSBuild 跳过编译）；
  3. 片段出现次数 ≠ 1 记 INVALID；
  4. `run_all()` 先 `rmtree` 再 `snapshot()`；
  5. 编译用 `--no-incremental`，编译与跑测试分成两条命令；
  6. **没有汇总行不许判**（BROKEN），否则"没跑起来"会被记成"跑绿"；
  7. 前台 SIGTERM/SIGINT 退出前还原工作树。

这一片只有**一个**测试工程（`Dsh.Cli.Tests`），没有跨工程的问题。

各打一条通道：

  M1  覆盖层按倒序拼（argv 顺序被改）
  M2  只读第一个覆盖层（后面的静默丢掉）
  M3  `Path.Join` 代替 `Path.GetFullPath(path, base)`（绝对路径被拼成 `E:\\a\\E:\\b`）
  M4  cwd 用进程的，不听参数（测试里那个目录就找不到了）
  M5  不重写应用自有 profile 的根配置（组合后的行会被烤进文件）
  M6  总是走具名装载（应用自有的 profile 被绕过）
  M7  安装锚点用参数那份而不是应用那份（包表指向别人的 node_modules）
  M8  `userLayer: false`（用户补丁静默不生效）
  M9  覆盖层诊断前缀恒 `dsh`（报错里那句路径不是调用方认得的）
  M10 提交时先跑监听器再置 ready（"在提交里再注册"的那一个永不执行）
  M11 已提交时注册的监听器不立即跑（迟到者被挂住）
  M12 注册句柄摘不掉（提交前摘掉的监听器照样跑）

**一条没列**：把 `Commit` 里那句 `_listeners.Clear()` 删掉。它**不可观测**——提交之后
`_ready` 已为真，`OnReady` 走的是"立即执行"那条路，`Commit` 直接早退，那个集合再也不会被读到。
写了就是一条永远绿的变异，等于装饰。
"""

import os
import signal
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
CLI_SRC = REPO / "src" / "Dsh.Cli"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-profilecomposition-pristine")
LOCK = PRISTINE.parent / "mut-profilecomposition.lock"

CLI_TESTS = str(REPO / "test" / "Dsh.Cli.Tests" / "Dsh.Cli.Tests.csproj")

COMPOSE = "ProfileComposition.cs"
LATCH = "AppReadyLatch.cs"

IN_FLIGHT = ""

MUTATIONS = [
    (
        "M1 覆盖层倒序",
        COMPOSE,
        "        foreach (var file in patchFiles)\n"
        "        {\n"
        "            overlays.AddRange(",
        "        foreach (var file in patchFiles.Reverse())\n"
        "        {\n"
        "            overlays.AddRange(",
        ["ComposesOverlaysInArgvOrder"],
    ),
    (
        "M2 只读第一个覆盖层",
        COMPOSE,
        "        foreach (var file in patchFiles)\n",
        "        foreach (var file in patchFiles.Take(1))\n",
        ["ComposesOverlaysInArgvOrder"],
    ),
    (
        "M3 Path.Join 代替 GetFullPath",
        COMPOSE,
        "PatchDocument.LoadOverlay(prefix, Path.GetFullPath(file, baseDir))",
        "PatchDocument.LoadOverlay(prefix, Path.Join(baseDir, file))",
        ["KeepsAnAbsoluteOverlayPathUnchanged"],
    ),
    (
        "M4 cwd 用进程的",
        COMPOSE,
        "        var baseDir = cwd ?? Directory.GetCurrentDirectory();",
        "        var baseDir = Directory.GetCurrentDirectory();\n        _ = cwd;",
        ["ResolvesARelativeOverlayAgainstTheGivenBaseDirectory"],
    ),
    (
        "M5 不重写根配置",
        COMPOSE,
        "        if (resolvedProfile is not null)\n"
        "        {\n"
        "            File.WriteAllText(Path.Join(profile.Dir, ProfileRootFileName), ProfileRootConfig);\n"
        "        }\n\n",
        "",
        ["RewritesTheRootConfigOfAnApplicationOwnedProfile"],
    ),
    (
        "M6 总是走具名装载",
        COMPOSE,
        "        var profile = resolvedProfile?.Profile\n            ?? PrepareProfile(",
        "        var profile = PrepareProfile(",
        ["BypassesNamedProfileLoadingWhenAnApplicationOwnedProfileIsSupplied"],
    ),
    (
        "M7 安装锚点用参数那份",
        COMPOSE,
        "        var anchor = resolvedProfile?.InstallAnchor ?? installAnchor;",
        "        var anchor = installAnchor;",
        ["TakesTheInstallAnchorFromTheApplicationOwnedProfileOnly"],
    ),
    (
        "M8 userLayer 传 false",
        COMPOSE,
        "                name, installAnchor, runtimeVersion, userLayer: true,",
        "                name, installAnchor, runtimeVersion, userLayer: false,",
        ["ReadsTheProfilesOwnUserLayer"],
    ),
    (
        "M9 诊断前缀恒 dsh",
        COMPOSE,
        "PatchDocument.LoadOverlay(prefix, Path.GetFullPath(file, baseDir))",
        "PatchDocument.LoadOverlay(BinName, Path.GetFullPath(file, baseDir))",
        ["PropagatesAMissingOverlayAsAFailure"],
    ),
    (
        "M10 提交时先跑监听器再置 ready",
        LATCH,
        "            if (_ready) return;\n"
        "            _ready = true;\n"
        "            pending = [.. _listeners];\n"
        "            _listeners.Clear();\n"
        "        }\n"
        "\n"
        "        foreach (var listener in pending) listener();",
        "            if (_ready) return;\n"
        "            pending = [.. _listeners];\n"
        "            _listeners.Clear();\n"
        "        }\n"
        "\n"
        "        foreach (var listener in pending) listener();\n"
        "        _ready = true;",
        ["RunsAListenerRegisteredDuringCommitExactlyOnce"],
    ),
    (
        "M11 已提交的监听器不立即跑",
        LATCH,
        "        listener();\n        return NoSubscription.Instance;",
        "        _ = listener;\n        return NoSubscription.Instance;",
        ["RunsALateListenerImmediatelyWithAnInertHandle"],
    ),
    (
        "M12 注册句柄摘不掉",
        LATCH,
        # ⚠️ 这条变异改了两版才编译得过，两次都是"变异本身没编译"，而脚本把它们记成 BROKEN
        # （闸门是对的：没有汇总行就不许判）。① `_ = owner;` ⇒ 主构造函数的 `listener` 变成
        # "未读"（CS9113）；② `if (listener is null) owner.Unsubscribe(listener);` ⇒ 流分析把
        # `listener` 窄成 null，CS8604（本仓警告即错误）。最终用"语义恒假且不窄化"的形状：
        # `_disposed` 只会被置成 1，那个比较永远为假。
        "            owner.Unsubscribe(listener);",
        "            if (Volatile.Read(ref _disposed) < 0) owner.Unsubscribe(listener);",
        ["DoesNotRunADisposedListener"],
    ),
]


def run(cmd, timeout=None):
    """跑一条命令，超时后**先杀整棵树、再收尾读管道**（同 `mutate_boothost.py`）。"""
    proc = subprocess.Popen(
        cmd,
        cwd=str(REPO),
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        encoding="utf-8",
        errors="replace",
    )

    try:
        out, _ = proc.communicate(timeout=timeout)
        return proc.returncode, out or ""
    except subprocess.TimeoutExpired:
        subprocess.run(["taskkill", "/F", "/T", "/PID", str(proc.pid)], capture_output=True)
        for image in ("Dsh.Cli.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        try:
            out, _ = proc.communicate(timeout=30)
        except subprocess.TimeoutExpired:
            return 124, f"<timeout after {timeout}s; 管道仍未关闭>"
        return 124, (out or "") + f"\n<timeout after {timeout}s>"


def snapshot():
    for path in CLI_SRC.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in CLI_SRC.glob("*.cs"):
        saved = PRISTINE / path.name
        if saved.exists():
            shutil.copyfile(saved, path)
            os.utime(path, None)


def still_mutated():
    dirty = []
    for path in CLI_SRC.glob("*.cs"):
        saved = PRISTINE / path.name
        if saved.exists() and saved.read_bytes() != path.read_bytes():
            dirty.append(path.name)
    return dirty


def source_of(name):
    candidate = CLI_SRC / name
    return candidate if candidate.exists() else None


def failed_tests(output):
    names = []
    for line in output.splitlines():
        stripped = line.strip()
        if stripped.startswith("失败 ") and ".Tests" in stripped:
            names.append(stripped.split()[1].split("(")[0])
    return sorted(set(names))


def summaries(output):
    return [
        line.strip()
        for line in output.splitlines()
        if line.startswith("已通过!") or line.startswith("失败!")
    ]


def probe():
    code, out = run(["dotnet", "build", CLI_TESTS, "--nologo", "--no-incremental"], timeout=420)
    if code == 124:
        return code, out
    if code != 0 or " error " in out:
        return code, out
    return run(["dotnet", "test", CLI_TESTS, "--no-build", "--nologo"], timeout=300)


def baseline():
    code, out = run(["dotnet", "build", CLI_TESTS, "--nologo"], timeout=420)
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return None

    for attempt in ("第一次", "重跑"):
        _, out = run(["dotnet", "test", CLI_TESTS, "--no-build", "--nologo"], timeout=300)
        lines = summaries(out)
        if any(line.startswith("已通过!") for line in lines):
            print(f"BASELINE: {lines}", flush=True)
            return lines
        print(f"BASELINE（{attempt}）没有汇总行", flush=True)
        print("\n".join(out.splitlines()[-12:]), flush=True)

    print("BASELINE MISSING A SUMMARY -- aborting", flush=True)
    return None


def selected():
    for index, arg in enumerate(sys.argv):
        if arg == "--only" and index + 1 < len(sys.argv):
            wanted = {item.strip() for item in sys.argv[index + 1].split(",") if item.strip()}
            return [row for row in MUTATIONS if row[0].split()[0] in wanted]
    return MUTATIONS


def main():
    try:
        handle = os.open(str(LOCK), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
    except FileExistsError:
        print(f"ANOTHER RUN IN PROGRESS (lock: {LOCK}) -- 删掉锁文件再跑", flush=True)
        return 5

    os.write(handle, str(os.getpid()).encode("ascii"))
    os.close(handle)

    def bail(signum, _frame):
        if PRISTINE.exists():
            restore()
        LOCK.unlink(missing_ok=True)
        print(f"\nSIGNAL {signum}: 已还原工作树（在跑 {IN_FLIGHT or '（未开始）'}）", flush=True)
        sys.exit(128 + signum)

    signal.signal(signal.SIGTERM, bail)
    signal.signal(signal.SIGINT, bail)

    try:
        return run_all()
    finally:
        LOCK.unlink(missing_ok=True)


def run_all():
    for image in ("Dsh.Cli.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    if baseline() is None:
        return 4

    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    PRISTINE.mkdir(parents=True)
    snapshot()
    print(f"pristine snapshot: {len(list(PRISTINE.glob('*.cs')))} files", flush=True)

    verdicts = []
    global IN_FLIGHT
    for label, name, old, new, expected in selected():
        IN_FLIGHT = label
        restore()
        target = source_of(name)
        if target is None:
            print(f"{label}: INVALID -- {name} not found", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        text = target.read_text(encoding="utf-8")
        if text.count(old) != 1:
            print(f"{label}: INVALID -- fragment occurs {text.count(old)} times", flush=True)
            verdicts.append((label, "INVALID", []))
            continue

        target.write_text(text.replace(old, new, 1), encoding="utf-8")

        code, out = probe()
        if code == 124:
            print(f"{label}: TIMEOUT -- 到了 build/test 的上限", flush=True)
            verdicts.append((label, "TIMEOUT", []))
            continue

        sums = summaries(out)
        if not any(line.startswith("已通过!") or line.startswith("失败!") for line in sums):
            print(f"{label}: BROKEN -- 没有汇总行（编译失败，或测试进程没跑起来）", flush=True)
            for line in out.splitlines():
                if " error " in line or "error CS" in line:
                    print("    " + line.strip(), flush=True)
            verdicts.append((label, "BROKEN", []))
            continue

        failures = failed_tests(out)
        if failures:
            print(f"{label}: RED -- {failures}", flush=True)
            verdicts.append((label, "RED", failures))
        else:
            print(f"{label}: GREEN -- 判据没判住（期望它红的是 {expected}）", flush=True)
            verdicts.append((label, "GREEN", []))

    restore()
    dirty = still_mutated()
    if dirty:
        print(f"\nSTILL MUTATED: {dirty}", flush=True)

    print("\n=== 汇总 ===", flush=True)
    for label, verdict, failures in verdicts:
        print(f"{verdict:8} {label}", flush=True)

    counts = {}
    for _, verdict, _ in verdicts:
        counts[verdict] = counts.get(verdict, 0) + 1
    print(f"\n{counts}", flush=True)
    return 0 if counts.get("RED", 0) == len(verdicts) and not dirty else 1


if __name__ == "__main__":
    sys.exit(main())
