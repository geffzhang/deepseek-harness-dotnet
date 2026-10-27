"""§158/B4.22b 的变异测试（`ProcessProxyInstall.cs`）。

沿用的硬要求（理由见 `mutate_boothost.py` 头注）：先验基线再拍快照、整文件复制 ＋ `os.utime`、
片段次数 ≠ 1 记 INVALID、`--no-incremental`、**没有汇总行不许判**（BROKEN）、SIGTERM 先还原。

各打一条通道：

  M1  "什么都没装"那条早退永不成立（于是进程默认总是被换成我们自己造的直连对象）
  M2  直连策略装在已装的一层之上时**只记策略**、不换对象（上游点名的"静默空操作"）
  M3  释放时不还原 `HttpClient.DefaultProxy`（只还原自己记的策略）
  M4  先装后报（用户看到警告时策略已经在生效）
  M5  只报第一条诊断（其余静默丢掉）
  M6  重复释放**抛**（清理路径上"拆两遍"会把原来的启动错误盖掉）
  M7  装上去的永远是直连策略（读不出策略就等于没装）

⚠️ M5 第一次跑绿过，原因是**夹具**：环境里只有一个坏变量 ⇒ 解析器只产出一条诊断 ⇒
"只报第一条"与"每条都报"在观测上同形。已按"改夹具不改变异"修掉（加 `ALL_PROXY=socks4://…`
让诊断变成两条，条数另写字面量 `Assert.Equal(2, …)`），现在 7/7 全红。若哪天又绿，
先数夹具能产出几条诊断——不是删变异。
"""

import os
import signal
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
PROXY_SRC = REPO / "src" / "Dsh.Http.Proxy"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-processproxy-pristine")
LOCK = PRISTINE.parent / "mut-processproxy.lock"

PROXY_TESTS = str(REPO / "test" / "Dsh.Http.Proxy.Tests" / "Dsh.Http.Proxy.Tests.csproj")

INSTALL = "ProcessProxyInstall.cs"

IN_FLIGHT = ""

MUTATIONS = [
    (
        "M1 空装早退永不成立",
        INSTALL,
        "            if (policy.Source == ProxyPolicySource.None && _installed is null)",
        "            if (policy.Source == ProxyPolicySource.None && _installed is null && policy.NoProxy.Length < 0)",
        ["ADirectPolicyWithNothingInstalledLeavesTheProcessDefaultAlone"],
    ),
    (
        "M2 直连over已装只记策略",
        INSTALL,
        "            // 这一份就是\"装之前进程里的默认\"，还原时原样放回去。\n"
        "            var previousDefault = HttpClient.DefaultProxy;",
        "            if (policy.Source == ProxyPolicySource.None)\n"
        "            {\n"
        "                _active = policy;\n"
        "                return new Restore(() =>\n"
        "                {\n"
        "                    _active = previousPolicy;\n"
        "                    _installed = previousInstalled;\n"
        "                });\n"
        "            }\n\n"
        "            // 这一份就是\"装之前进程里的默认\"，还原时原样放回去。\n"
        "            var previousDefault = HttpClient.DefaultProxy;",
        ["ADirectPolicyOverAnInstalledOneStopsProxyingAndRestoresIt"],
    ),
    (
        "M3 释放不还原进程默认",
        INSTALL,
        "                HttpClient.DefaultProxy = previousDefault;\n"
        "                _active = previousPolicy;",
        "                _ = previousDefault;\n"
        "                _active = previousPolicy;",
        ["InstallsTheResolvedPolicyForEveryDefaultHttpClient"],
    ),
    (
        "M4 先装后报",
        INSTALL,
        "        var resolution = ProxyResolver.ResolveProxyPolicy(environment);\n"
        "        foreach (var diagnostic in resolution.Diagnostics) report(diagnostic.Message);\n"
        "        return Install(resolution.Policy);",
        "        var resolution = ProxyResolver.ResolveProxyPolicy(environment);\n"
        "        var handle = Install(resolution.Policy);\n"
        "        foreach (var diagnostic in resolution.Diagnostics) report(diagnostic.Message);\n"
        "        return handle;",
        ["ReportsEveryDiagnosticBeforeAnythingIsInstalled"],
    ),
    (
        "M5 只报第一条诊断",
        INSTALL,
        "        foreach (var diagnostic in resolution.Diagnostics) report(diagnostic.Message);",
        "        if (resolution.Diagnostics.Count > 0) report(resolution.Diagnostics[0].Message);",
        ["ReportsEveryDiagnosticBeforeAnythingIsInstalled"],
    ),
    (
        "M6 重复释放抛",
        INSTALL,
        "            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;",
        "            if (Interlocked.Exchange(ref _disposed, 1) != 0) throw new ObjectDisposedException(nameof(Restore));",
        ["DisposingTwiceIsHarmless"],
    ),
    (
        "M7 装上去的永远是直连",
        INSTALL,
        "                : new PolicyWebProxy(policy);",
        "                : new PolicyWebProxy(ProxyResolver.Direct);",
        ["InstallsTheResolvedPolicyForEveryDefaultHttpClient"],
    ),
]


def run(cmd, timeout=None):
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
        for image in ("Dsh.Http.Proxy.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        try:
            out, _ = proc.communicate(timeout=30)
        except subprocess.TimeoutExpired:
            return 124, f"<timeout after {timeout}s; 管道仍未关闭>"
        return 124, (out or "") + f"\n<timeout after {timeout}s>"


def snapshot():
    for path in PROXY_SRC.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in PROXY_SRC.glob("*.cs"):
        saved = PRISTINE / path.name
        if saved.exists():
            shutil.copyfile(saved, path)
            os.utime(path, None)


def still_mutated():
    dirty = []
    for path in PROXY_SRC.glob("*.cs"):
        saved = PRISTINE / path.name
        if saved.exists() and saved.read_bytes() != path.read_bytes():
            dirty.append(path.name)
    return dirty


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
    code, out = run(["dotnet", "build", PROXY_TESTS, "--nologo", "--no-incremental"], timeout=420)
    if code == 124:
        return code, out
    if code != 0 or " error " in out:
        return code, out
    return run(["dotnet", "test", PROXY_TESTS, "--no-build", "--nologo"], timeout=300)


def baseline():
    code, out = run(["dotnet", "build", PROXY_TESTS, "--nologo"], timeout=420)
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return None

    for attempt in ("第一次", "重跑"):
        _, out = run(["dotnet", "test", PROXY_TESTS, "--no-build", "--nologo"], timeout=300)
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
    for image in ("Dsh.Http.Proxy.Tests.exe", "testhost.exe"):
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
        target = PROXY_SRC / name
        if not target.exists():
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
