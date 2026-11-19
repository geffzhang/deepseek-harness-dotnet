r"""§489 定向变异：Windows Job 能力探测。

只改 src/Dsh.Tools/WindowsJobProbe.cs，只跑 Dsh.Tools.Tests.exe。

M1 catch 只兜 NotSupportedException（别的异常冒出去）、
M2 跳过 runner 可用性检查、M3 跳过绑定加载、M4 跳过 Job 支持探测、
M5 显式 invocation 不优先（先调解析）、M6 解析失败时返回 true、
M7 探可用性恒 true、M8 探测成功时返回 false、M9 绑定加载默认实现不抛。

⚠️ 「缓存结果只查一次」那条变异**不列**：它要给类加一个静态字段（原始代码里没有），
   而本脚本一条变异只换一个锚点。硬凑成两处锚点会让变异体要么编译不过、要么
   第二处不生效——那两条都是在骗自己。语义上它已被 M4／M2（漏掉某一步 ⇒ 少调一次）覆盖了
   同一个观察面（`Expect(2, probeCalls)`）。

用法：python porting/scripts/mut_windows_job_probe.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"wjp": REPO / "src/Dsh.Tools/WindowsJobProbe.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

TESTS = {
    "T648": "WindowsJobProbeTests.RechecksRunnerAndJobSupportOnEveryProbe",
    "T649": "WindowsJobProbeTests.FallsBackWhenEitherRunnerOrJobCapabilityIsUnavailable",
    "T650": "WindowsJobProbeTests.AProbeWithoutSeamsReportsUnavailableInsteadOfThrowing",
    "T651": "WindowsJobProbeTests.AnExplicitInvocationWinsAndSkipsResolution",
}
BY_FULL = {"Dsh.Tools.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.WindowsJobProbeTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ── M1 catch 只兜 NotSupportedException ──────────────────────────────────
CATCH_ALL = '''        catch (Exception)
        {
            return false;
        }'''
CATCH_NARROW = '''        catch (NotSupportedException)
        {
            return false;
        }'''

# ── M2 跳过 runner 可用性检查 ─────────────────────────────────────────────
RUNNER_CHECK = '''            if (!(seams.RunnerAvailable ?? RunnerInvocation.IsAvailable)(invocation))
            {
                return false;
            }'''
RUNNER_CHECK_OFF = '''            _ = invocation;'''

# ── M3 跳过绑定加载 ───────────────────────────────────────────────────────
LOAD_BINDINGS = '''            var bindings = (seams.LoadProcessBindings ?? ProcessBindings.LoadDefault)();'''
LOAD_BINDINGS_OFF = '''            object? bindings = new object();'''

# ── M4 跳过 Job 支持探测 ─────────────────────────────────────────────────
PROBE_SUPPORT = '''            (seams.ProbeCurrentTokenJobSupport ?? ProcessBindings.ProbeCurrentTokenJobSupportDefault)(bindings);'''
PROBE_SUPPORT_OFF = '''            _ = bindings;'''

# ── M5 显式 invocation 不优先 ─────────────────────────────────────────────
INVOCATION_ORDER = '''            var invocation = seams.RunnerInvocation
                ?? (seams.ResolveRunnerInvocation ?? RunnerInvocation.ResolveDefault)();'''
INVOCATION_ORDER_OFF = '''            var invocation = (seams.ResolveRunnerInvocation ?? RunnerInvocation.ResolveDefault)();'''

# ── M6 解析失败时返回 true ───────────────────────────────────────────────
CATCH_RETURN = '''        catch (Exception)
        {
            return false;
        }'''
CATCH_RETURN_OFF = '''        catch (InvalidOperationException)
        {
            return true;
        }'''

# ── M7 探可用性恒 true ───────────────────────────────────────────────────
AVAILABLE = '''    public static bool IsAvailable(RunnerInvocation invocation) => false;'''
AVAILABLE_OFF = '''    public static bool IsAvailable(RunnerInvocation invocation) => true;'''

# ── M8 探测成功时返回 false ───────────────────────────────────────────────
RETURN_TRUE = '''            return true;
        }
        catch (Exception)'''
RETURN_TRUE_OFF = '''            return false;
        }
        catch (Exception)'''

# ── M9 绑定加载默认实现不抛 ──────────────────────────────────────────────
LOAD_THROW = '''    public static object LoadDefault() =>
        throw new NotSupportedException(
            "subprocess-local: Win32 Job bindings are not ported (see C371)");'''
LOAD_THROW_OFF = '''    public static object LoadDefault() => new object();'''

MUTATIONS = [
    # M1 只兜 NotSupportedException ⇒ T649 那三条抛的 InvalidOperationException 冒出去。
    ("M1", "wjp", CATCH_ALL, CATCH_NARROW, {"T649"}),
    # M2 不查 runner 可用性 ⇒ "解析出来了就当能用"。
    # ⚠️ 实测红在 T648 而不是 T649：T648 断 `runnerAvailableCalls == 2`，
    #    跳过这一步就变成 0。T649 第 ② 条只给 `RunnerAvailable = _ => false`，
    #    跳过检查反而"通过"——但它后面既没有 load 缝也没有 probe 缝，
    #    于是默认实现抛、被 catch 兜住 ⇒ 仍返回 false，绿得有理。
    ("M2", "wjp", RUNNER_CHECK, RUNNER_CHECK_OFF, {"T648"}),
    # M3 不加载绑定 ⇒ 少了第三道门（T649 第 ③ 条的 load 抛被跳过）。
    # ⚠️ 实测红在 T648：T648 断 `loadCalls == 2`。T649 第 ③ 条显式给了 load 抛，
    #    跳过加载反而让流程走完 ⇒ 返回 true……不，它没有 probe 缝 ⇒ 默认 probe 抛 ⇒ false。
    #    两句都成立但只有 T648 断"调用次数"。
    ("M3", "wjp", LOAD_BINDINGS, LOAD_BINDINGS_OFF, {"T648"}),
    # M4 不探 Job 支持 ⇒ 第三次调用不发生。
    ("M4", "wjp", PROBE_SUPPORT, PROBE_SUPPORT_OFF, {"T648"}),
    # M5 显式值不优先 ⇒ 解析函数被调用（T651 里那个会抛）。
    # 连带 T648：它没给 ResolveRunnerInvocation，跳过显式值后默认解析抛 ⇒ false。
    ("M5", "wjp", INVOCATION_ORDER, INVOCATION_ORDER_OFF, {"T648", "T651"}),
    # M6 解析失败返回 true ⇒ 默认路径（抛）被当成"可用"。
    # 连带 T649：第 ① 条抛 InvalidOperationException，改成返回 true 就红了。
    ("M6", "wjp", CATCH_RETURN, CATCH_RETURN_OFF, {"T649", "T650"}),
    # 探可用性恒 true ⇒ T650 直接断言 `IsAvailable(...) == false`。
    #    ⚠️ 我一开始判它"无判据可观察"（以为默认入口恒抛、走不到那一步），实测推翻：
    #    T650 是**直接调**那个静态方法的，不经 Probe。
    ("M7", "wjp", AVAILABLE, AVAILABLE_OFF, {"T650"}),
    # M8 探测成功时返回 false ⇒ 永远走慢路径。
    # 连带 T651：那条也断 `Probe(...) == true`。
    ("M8", "wjp", RETURN_TRUE, RETURN_TRUE_OFF, {"T648", "T651"}),
    # 绑定加载不抛 ⇒ T650 直接断言 `Assert.Throws<NotSupportedException>(() => LoadDefault())`。
    #    ⚠️ 同上：我判它"语义无变化"，实测推翻——判据是**直接调**它，没经 Probe 兜底。
    ("M9", "wjp", LOAD_THROW, LOAD_THROW_OFF, {"T650"}),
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
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut489_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 605" in out for _, out in restore_outs)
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
