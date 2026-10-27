"""§159/B4.22c 的变异测试（`Dsh.LaunchEnvironment`）。

沿用的硬要求（理由见 `mutate_boothost.py` 头注）：先验基线再拍快照、整文件复制 ＋ `os.utime`、
片段次数 ≠ 1 记 INVALID、`--no-incremental`、**没有汇总行不许判**（BROKEN）、SIGTERM 先还原。

各打一条通道：

  M1  信任顺序倒过来（user-env 最可信）
  M2  不过滤 sources（列了的与没列的都能读到）
  M3  按调用方给的顺序遍历（而不是常量信任顺序）
  M4  层不复制（存进去的是调用方那个字典本身）
  M5  空串当"缺席"
  M6  名字不折叠（Windows 上 Path 与 PATH 各存一份）
  M7  SSH 标记看所有层（项目目录里的 .env 也能把进程判成远端）
  M8  SSH 标记只看"存在"不看非空
  M9  宿主没给快照时退回空快照（而不是继承来的环境）
  M10 同一层给两次变成合并（而不是整份替换）
  M11 只认 SSH_CONNECTION（漏掉 SSH_TTY）

⚠️ 一条**不写**：`KeyOf` 无条件折叠（POSIX 上也折叠）。本机是 Windows，那个分支在 Windows 上
是死代码，写了就是一条永远绿的变异——它属于"判据在这一层读不到"，不是"判据没判住"。
POSIX 那半边的判据写在测试里（`FoldsNamesOnWindowsAndKeepsThemExactElsewhere` 的后半段），
真要在 POSIX 上判得在那边跑一次。
"""

import os
import signal
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SRC = REPO / "src" / "Dsh.LaunchEnvironment"
PRISTINE = Path(r"C:\Users\geffz\AppData\Local\Temp\mut-launchenv-pristine")
LOCK = PRISTINE.parent / "mut-launchenv.lock"

TESTS = str(REPO / "test" / "Dsh.LaunchEnvironment.Tests" / "Dsh.LaunchEnvironment.Tests.csproj")

MAIN = "LaunchEnvironment.cs"

IN_FLIGHT = ""

MUTATIONS = [
    (
        "M1 信任顺序倒过来",
        MAIN,
        "        [LaunchEnvironmentSource.Process, LaunchEnvironmentSource.ProjectEnv, LaunchEnvironmentSource.UserEnv];",
        "        [LaunchEnvironmentSource.UserEnv, LaunchEnvironmentSource.ProjectEnv, LaunchEnvironmentSource.Process];",
        ["ResolvesAcrossEveryLayerMostTrustedFirstAndReportsTheWinningSource"],
    ),
    (
        "M2 不过滤 sources",
        MAIN,
        "            if (!sources.Contains(source)) continue;",
        "            if (sources.Count < 0) continue;",
        ["FiltersLayersWithoutChangingTheirTrustOrder"],
    ),
    (
        "M3 按调用方顺序遍历",
        MAIN,
        "        foreach (var source in TrustOrder)",
        "        foreach (var source in sources)",
        ["FiltersLayersWithoutChangingTheirTrustOrder"],
    ),
    (
        "M4 层不复制",
        MAIN,
        "            bySource[layer.Source] = new Layer(values, layer.Path);",
        "            bySource[layer.Source] = new Layer(layer.Values as Dictionary<string, string> ?? values, layer.Path);",
        ["CopiesEachLayerSoALaterMutationCannotChangeIt"],
    ),
    (
        "M5 空串当缺席",
        MAIN,
        "            if (!layer.Values.TryGetValue(key, out var value)) continue;",
        "            if (!layer.Values.TryGetValue(key, out var value) || value.Length == 0) continue;",
        ["KeepsAnEmptyValueAsAPresentValue"],
    ),
    (
        "M6 名字不折叠",
        MAIN,
        "        OperatingSystem.IsWindows() ? name.ToUpperInvariant() : name;",
        "        name;",
        ["FoldsNamesOnWindowsAndKeepsThemExactElsewhere"],
    ),
    (
        "M7 SSH 标记看所有层",
        MAIN,
        "    private static readonly LaunchEnvironmentSource[] ProcessOnly = [LaunchEnvironmentSource.Process];",
        "    private static readonly LaunchEnvironmentSource[] ProcessOnly =\n"
        "        [LaunchEnvironmentSource.Process, LaunchEnvironmentSource.ProjectEnv, LaunchEnvironmentSource.UserEnv];",
        ["KeepsAbsentOrEmptyInheritedMarkersLocal"],
    ),
    (
        "M8 SSH 标记只看存在",
        MAIN,
        "            if (environment.GetFrom(name, ProcessOnly) is { Value.Length: > 0 })",
        "            if (environment.GetFrom(name, ProcessOnly) is not null)",
        ["KeepsAbsentOrEmptyInheritedMarkersLocal"],
    ),
    (
        "M9 退回空快照",
        MAIN,
        "        return ctx.Get<LaunchEnvironmentSnapshot>(ServiceKey, strict: false)\n"
        "            ?? LaunchEnvironmentSnapshot.Create(\n"
        "                [new LaunchEnvironmentLayer(LaunchEnvironmentSource.Process, ProcessValues())]);",
        "        return ctx.Get<LaunchEnvironmentSnapshot>(ServiceKey, strict: false)\n"
        "            ?? LaunchEnvironmentSnapshot.Create([]);",
        ["FallsBackToTheInheritedEnvironmentAsTheOnlyLayer"],
    ),
    (
        "M10 同层两次变成合并",
        MAIN,
        "            bySource[layer.Source] = new Layer(values, layer.Path);",
        "            if (bySource.TryGetValue(layer.Source, out var existing))\n"
        "            {\n"
        "                foreach (var (otherName, otherValue) in values) existing.Values[otherName] = otherValue;\n"
        "            }\n"
        "            else\n"
        "            {\n"
        "                bySource[layer.Source] = new Layer(values, layer.Path);\n"
        "            }",
        ["ReplacesAWholeLayerWhenTheSameSourceIsGivenTwice"],
    ),
    (
        "M11 只认 SSH_CONNECTION",
        MAIN,
        '        foreach (var name in (string[])["SSH_CONNECTION", "SSH_TTY"])',
        '        foreach (var name in (string[])["SSH_CONNECTION"])',
        ["ClassifiesSshMarkersOnlyFromTheProcessLayer"],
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
        for image in ("Dsh.LaunchEnvironment.Tests.exe", "testhost.exe"):
            subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
        try:
            out, _ = proc.communicate(timeout=30)
        except subprocess.TimeoutExpired:
            return 124, f"<timeout after {timeout}s; 管道仍未关闭>"
        return 124, (out or "") + f"\n<timeout after {timeout}s>"


def snapshot():
    for path in SRC.glob("*.cs"):
        shutil.copy2(path, PRISTINE / path.name)


def restore():
    for path in SRC.glob("*.cs"):
        saved = PRISTINE / path.name
        if saved.exists():
            shutil.copyfile(saved, path)
            os.utime(path, None)


def still_mutated():
    dirty = []
    for path in SRC.glob("*.cs"):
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
    code, out = run(["dotnet", "build", TESTS, "--nologo", "--no-incremental"], timeout=420)
    if code == 124:
        return code, out
    if code != 0 or " error " in out:
        return code, out
    return run(["dotnet", "test", TESTS, "--no-build", "--nologo"], timeout=300)


def baseline():
    code, out = run(["dotnet", "build", TESTS, "--nologo"], timeout=420)
    if code != 0 or " error " in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return None

    for attempt in ("第一次", "重跑"):
        _, out = run(["dotnet", "test", TESTS, "--no-build", "--nologo"], timeout=300)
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
    for image in ("Dsh.LaunchEnvironment.Tests.exe", "testhost.exe"):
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
        target = SRC / name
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
