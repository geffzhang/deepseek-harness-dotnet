"""§178 的变异测试（B3.4c：`system-prompt` 的刷新与作用域）。

模板照 §177 那份（`mutate_promptservice.py`），五条硬要求原样保留：
先 `rmtree` 再 `snapshot()`、变异后 `--no-incremental` 重建、跑的是重建出来的那个 exe、
输出走**文件重定向**而不是管道、脚本末尾从 pristine 还原并重建。

一片一条通道（`Dsh.SystemPrompt.Tests`），只动新代码：`RefreshContext` 与 `Dispatch`。
`Dsh.Scope` 那半边（层的回收、按代迭代）由 §B3.1 的 22 条判据负责，不在这里重打。

  M1  刷新时即使有提供者也用已接受的旧值
  M2  命中过的名字不再从必需表里划掉
  M3  抑制时不再跳过可选条目（先求值后丢弃）
  M4  抑制判断丢掉 required 这一支
  M5  缺席的必需条目一律追加到末尾
  M6  插入点判成"位置相同也插在前面"
  M7  未注册的条目也当插入点
  M8  分区通道不再共享实例
  M9  工具通道不再共享实例
  M10 变量通道不再共享实例
  M11 返回入参那个清单（不再用新清单）
  M12 刷新的抑制只看全局层
  M13 刷新的提供者不按作用域合并
  M14 必需表按"不是必需"来挑
  M15 分发载体丢掉作用域键
  M16 分发完全不过滤

⚠️ M3 / M4 打的是同一个 `if` 的两半（"抑制生效"与"这条是不是必需"），
M15 / M16 打的是路由的两半（"带不带键"与"过不过滤"）——**必须分开打**：
任何一半写成恒假，另一半都会让大部分用例保持绿。

实测见脚本末尾的 VERDICT TABLE。
"""

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(r"E:\GitHub\deepseek-harness-dotnet")
SOURCES = {"prompt": REPO / "src" / "Dsh.SystemPrompt"}
TEST = REPO / "test" / "Dsh.SystemPrompt.Tests" / "Dsh.SystemPrompt.Tests.csproj"
RUNNER = REPO / "test" / "Dsh.SystemPrompt.Tests" / "bin" / "Debug" / "net11.0" / "Dsh.SystemPrompt.Tests.exe"
PRISTINE = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-promptscope-pristine"
LOCK = PRISTINE.parent / "mut-promptscope.lock"
OUT = Path(os.environ.get("TEMP", r"C:\Windows\Temp")) / "mut-promptscope-run.txt"

ARGS = sys.argv[1:]
CHECK_ONLY = "--check" in ARGS
ONLY = {name.upper() for name in ARGS if not name.startswith("--")}

SERVICE = "SystemPrompt.cs"

SUPPRESSED_REFRESH = (
    "        var suppressed = !_layers.Global.RuntimeContextSuppressors.IsEmpty\n"
    "            || _layers.ChainLayers(context.Scope).Any(layer => !layer.RuntimeContextSuppressors.IsEmpty);\n"
)

REFRESH_ALL = "RefreshesThroughTheSameScopedProvidersAndSuppressionAsAssembly"
REFRESH_NO_REASSEMBLE = "RefreshesContextWithoutReassemblingSectionsToolsVariablesOrWaterfallAdditions"
REFRESH_SUPPRESSION = "AppliesCurrentSuppressionWithoutEvaluatingOptionalProvidersOrKeepingAdditions"
REFRESH_RESTORE_LATER = "RestoresMissingRequiredContextsBeforeALaterRegisteredContext"
REFRESH_BY_ORDER = "InsertsMissingRequiredContextsBetweenExistingEntriesByOrder"
REFRESH_SAME_ORDER = "InsertsAMissingRequiredContextAfterAnEntryWithTheSameOrder"
REFRESH_NO_MUTATION = "DoesNotMutateTheAcceptedContextListInPlace"
SCOPE_LISTENER = "AnAgentCtxAssembleListenerShapesOnlyItsOwnScopesAssemblies"

MUTATIONS = [
    (
        "M1 刷新时即使有提供者也用已接受的旧值",
        [(SERVICE,
          "            contexts.Add(provider is null ? accepted : ResolveContext(provider, context));",
          "            contexts.Add(accepted);")],
        [REFRESH_NO_REASSEMBLE, REFRESH_ALL],
    ),
    (
        "M2 命中过的名字不再从必需表里划掉",
        [(SERVICE,
          "            required.Remove(accepted.Name);",
          "            _ = accepted.Name;")],
        [REFRESH_SUPPRESSION],
    ),
    (
        "M3 抑制时不再跳过可选条目（先求值后丢弃）",
        [(SERVICE,
          "            if (suppressed && provider?.Required != true)",
          "            if (suppressed && provider?.Required != true && contexts.Count < 0)")],
        [REFRESH_SUPPRESSION],
    ),
    (
        "M4 抑制判断丢掉 required 这一支",
        [(SERVICE,
          "            if (suppressed && provider?.Required != true)",
          "            if (suppressed && provider is null)")],
        [REFRESH_SUPPRESSION],
    ),
    (
        "M5 缺席的必需条目一律追加到末尾",
        [(SERVICE,
          "            contexts.Insert(index < 0 ? contexts.Count : index, ResolveContext(provider, context));",
          "            contexts.Add(ResolveContext(provider, context));")],
        [REFRESH_RESTORE_LATER, REFRESH_BY_ORDER],
    ),
    (
        "M6 插入点判成「位置相同也插在前面」",
        [(SERVICE,
          "                providers.TryGetValue(entry.Name, out var next) && next.Order > provider.Order);",
          "                providers.TryGetValue(entry.Name, out var next) && next.Order >= provider.Order);")],
        [REFRESH_SAME_ORDER],
    ),
    (
        "M7 未注册的条目也当插入点",
        [(SERVICE,
          "                providers.TryGetValue(entry.Name, out var next) && next.Order > provider.Order);",
          "                (!providers.TryGetValue(entry.Name, out var next) || next.Order > provider.Order));")],
        [REFRESH_RESTORE_LATER],
    ),
    (
        "M8 分区通道不再共享实例",
        [(SERVICE,
          "            Sections = assembly.Sections,",
          "            Sections = [.. assembly.Sections],")],
        [REFRESH_NO_REASSEMBLE],
    ),
    (
        "M9 工具通道不再共享实例",
        [(SERVICE,
          "            Tools = assembly.Tools,",
          "            Tools = [.. assembly.Tools],")],
        [REFRESH_NO_REASSEMBLE],
    ),
    (
        "M10 变量通道不再共享实例",
        [(SERVICE,
          "            Variables = assembly.Variables,",
          "            Variables = new OrderedDictionary<string, string?>(StringComparer.Ordinal),")],
        [REFRESH_NO_REASSEMBLE],
    ),
    (
        "M11 返回入参那个清单（不再用新清单）",
        [(SERVICE,
          "            Contexts = contexts,",
          "            Contexts = assembly.Contexts,")],
        [REFRESH_NO_MUTATION],
    ),
    (
        "M12 刷新的抑制只看全局层",
        [(SERVICE, SUPPRESSED_REFRESH, SUPPRESSED_REFRESH.replace("ChainLayers(context.Scope)", "ChainLayers(null)"))],
        [REFRESH_ALL],
    ),
    (
        "M13 刷新的提供者不按作用域合并",
        [(SERVICE,
          "        var providers = _layers.Merge(context.Scope, layer => layer.Contexts);",
          "        var providers = _layers.Merge(null, layer => layer.Contexts);")],
        [REFRESH_ALL],
    ),
    (
        "M14 必需表按「不是必需」来挑",
        [(SERVICE,
          "            if (entry.Value.Required == true)",
          "            if (entry.Value.Required == false)")],
        [REFRESH_RESTORE_LATER],
    ),
    (
        "M15 分发载体丢掉作用域键",
        [(SERVICE,
          "        var carrier = ScopedCarrier.Target(_ctx, context.Scope);",
          "        var carrier = ScopedCarrier.Target(_ctx, null);")],
        [SCOPE_LISTENER],
    ),
    (
        "M16 分发完全不过滤",
        [(SERVICE,
          "        return _ctx.Filtered(carrier.Admits);",
          "        return _ctx.Filtered(_ => true);")],
        [SCOPE_LISTENER],
    ),
]


def run(cmd, timeout=None, cwd=None):
    # ⚠️ 输出**必须**落到文件，不能用 `capture_output=True`（那两条管道是同一件事）。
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
            for image in ("Dsh.SystemPrompt.Tests.exe", "testhost.exe"):
                subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
            return 124, f"<timeout after {timeout}s>"

    return done.returncode, OUT.read_text(encoding="utf-8", errors="replace")


def target_of(filename):
    tag, sep, name = filename.partition(":")
    return SOURCES[tag] / name if sep else SOURCES["prompt"] / filename


def snapshot():
    if PRISTINE.exists():
        shutil.rmtree(PRISTINE)
    for tag, source in SOURCES.items():
        bucket = PRISTINE / tag
        bucket.mkdir(parents=True)
        for path in source.glob("*.cs"):
            shutil.copy2(path, bucket / path.name)


def restore():
    for tag, source in SOURCES.items():
        for path in (PRISTINE / tag).iterdir():
            target = source / path.name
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


def check_fragments():
    problems = 0
    for label, patches in ((entry[0], entry[1]) for entry in MUTATIONS):
        for filename, old, _new in patches:
            target = target_of(filename)
            if not target.exists():
                print(f"{label}: MISSING FILE {target}", flush=True)
                problems += 1
                continue
            count = target.read_text(encoding="utf-8").count(old)
            if count != 1:
                print(f"{label}: fragment occurs {count}x in {filename}: {old.strip()[:70]!r}", flush=True)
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
    for image in ("Dsh.SystemPrompt.Tests.exe", "testhost.exe"):
        subprocess.run(["taskkill", "/F", "/IM", image], capture_output=True)
    subprocess.run(["dotnet", "build-server", "shutdown"], capture_output=True)

    snapshot()
    total = sum(1 for tag in SOURCES for _ in (PRISTINE / tag).iterdir())
    print(f"pristine snapshot: {total} files over {len(SOURCES)} dirs", flush=True)

    # 先确认基线是绿的：否则后面每一格的红都不可信。
    code, out = run(["dotnet", "build", str(TEST), "--nologo", "--no-incremental"])
    if code != 0 or "error" in out:
        print("BASELINE BUILD FAILED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 3

    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    base = summary(out)
    print(f"BASELINE TEST: {base.group(0) if base else '<no summary line>'}", flush=True)
    if code != 0 or base is None or int(base.group(2)) != 0 or int(base.group(3)) != 0:
        print("BASELINE IS RED -- aborting", flush=True)
        print(out[-3000:], flush=True)
        return 4

    verdicts = []
    for label, patches, expected in ((entry[0], entry[1], entry[2]) for entry in MUTATIONS):
        if ONLY and label.split()[0] not in ONLY:
            continue
        restore()

        bad = None
        for filename, old, new in patches:
            target = target_of(filename)
            text = target.read_text(encoding="utf-8")
            count = text.count(old)
            if count != 1:
                bad = f"fragment occurs {count} times in {filename}: {old.strip()[:70]!r}"
                break
            target.write_text(text.replace(old, new, 1), encoding="utf-8", newline="")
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

        code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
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
    code, out = run([str(RUNNER)], timeout=300, cwd=RUNNER.parent)
    tail = summary(out)
    print(f"RESTORE TEST: {tail.group(0) if tail else '<no summary line>'}", flush=True)

    print("\n===== VERDICT TABLE =====", flush=True)
    for label, state, reds in verdicts:
        print(f"{state:12s} {label} -> {reds}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
