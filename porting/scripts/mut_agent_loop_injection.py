"""§419 定向变异：证明「C264 依赖注入装配」五条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按原始字节还原 /
显式 LF 读写 / 跑整个 `Dsh.AgentLoop.Tests.exe`（519 条）/
`[FAIL]` 未映射全名计入 `extra`。

⚠️ 只改一个生产文件 `src/Dsh.AgentLoop/AgentLoop.cs`，且每条变异都落在
   §419 新增的 `FactoryPlugin` 区块里：`AgentLoop.Plugin`（配置装载）、
   两个既有构造重载与 29 处 `new AgentLoop(...)` 调用点一字不碰。
   既有 514 条判据因此不应被连带打红（`extra` 为空是先验）。
⚠️ ★ 两条最窄互补证据：
   · M3（坏配置回落到默认）只红 T91；
   · M7（交换 inject 前两行）只红 T88 —— 依赖集合没变、就绪判定不受影响，
     只有「顺序也是判据」那一格抓得到。
⚠️ M1（删 tools）／M2（删 sessionProjections）是按 §418 点名的「只缺 tools」
   与六格矩阵设计的宽变异，按实测收 expected，不冒充判别性证据。
⚠️ **M4 原设计（拆掉 `Effect.Disposer(() => loop.DisposeAsync())`）实测 GREEN**：
   `loop.DisposeAsync()` 与插件 fiber 自动卸载是**同一后果的两道门** ——
   `AgentLoop` 构造里的 `_factorySlot`／`_transactions` 都挂在同一个插件 Ctx 上，
   插件卸载时按组内逆序自己就会撤工厂槽、拆账、撤投影，
   于是 T92 的三条后果一条都没变。按 §198「删了绿先数别处有几道门」换落点
   （改成把 `llm` 从 `tools` 名下读），不把这条绿冒充判别性证据。

用法：python porting/scripts/mut_agent_loop_injection.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "loop": REPO / "src/Dsh.AgentLoop/AgentLoop.cs",
}
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

# T88–T92 是 §419 新增五条；既有 514 条不列进表，若有 [FAIL] 会以全名计入 extra。
TESTS = {
    "T88": "AgentLoopFactoryInjectionTests.TheFactoryPluginDeclaresTheSixUpstreamInjectNamesAndWaitsForTools",
    "T89": "AgentLoopFactoryInjectionTests.EachInjectedServiceIsAHardRequirementAndAllSixTogetherActivateTheCallback",
    "T90": "AgentLoopFactoryInjectionTests.TheAssembledFactoryReadsItsConfigAndDrivesTheContextServices",
    "T91": "AgentLoopFactoryInjectionTests.AnUnloadedConfigFailsLoudEvenWhenAllSixServicesArePresent",
    "T92": "AgentLoopFactoryInjectionTests.WithdrawingAnInjectedServiceUnloadsTheFactoryAndReleasesTheFactorySlot",
}
BY_FULL = {"Dsh.AgentLoop.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.AgentLoop\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

TOOLS_LINE = "            [ToolRuntime.ServiceName] = null,"
PROJECTIONS_LINE = "            [SessionProjectionRegistry.ServiceName] = null,"
ORDER_TWO = (
    "            [AgentRegistry.ServiceName] = null,\n"
    "            [SessionStore.ServiceName] = null,"
)
ORDER_TWO_BAD = (
    "            [SessionStore.ServiceName] = null,\n"
    "            [AgentRegistry.ServiceName] = null,"
)
CONFIG_READ = (
    "            var config = ctx.Get<AgentLoopConfig>(ConfigServiceName, strict: false)\n"
    '                ?? throw new InvalidOperationException(\n'
    '                    "agent-loop config has not been loaded; load AgentLoop.Plugin first");'
)
CONFIG_READ_BAD = (
    "            var config = ctx.Get<AgentLoopConfig>(ConfigServiceName, strict: false)\n"
    "                ?? new AgentLoopConfig();"
)
SESSIONS_READ = "            var sessions = ctx.Get<SessionStore>(SessionStore.ServiceName)"
SESSIONS_READ_BAD = "            var sessions = ctx.Get<SessionStore>(LlmRuntime.ServiceName)"
LLM_READ = "            var llm = ctx.Get<ILlmCallSource>(LlmRuntime.ServiceName)"
LLM_READ_BAD = "            var llm = ctx.Get<ILlmCallSource>(ToolRuntime.ServiceName)"
PROVIDE_LINE = "            ctx.Provide(ServiceName, loop);"
PROVIDE_LINE_BAD = "            GC.KeepAlive(loop);"

ALL_FIVE = {"T88", "T89", "T90", "T91", "T92"}

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    (
        # M1 删掉 tools 依赖：六名字数组少一个、六格矩阵的 tools 档会激活、
        # 撤回 tools 不再卸载 —— 正是 §418 点名的那一格。
        "M1", "loop", TOOLS_LINE, "", {"T88", "T89", "T92"},
    ),
    (
        # M2 删掉 sessionProjections 依赖：名字数组少一个、矩阵末档会激活；
        # 真装配档因该服务仍在场而照常成功。
        "M2", "loop", PROJECTIONS_LINE, "", {"T88", "T89"},
    ),
    (
        # M3 没装载配置时回落到默认配置：只有 T91 的 fail-loud 抓得到。★ 最窄。
        "M3", "loop", CONFIG_READ, CONFIG_READ_BAD, {"T91"},
    ),
    (
        # M4 把 llm 从 tools 名下读：真装配档一律 fail-loud（宽变异）。
        # 原设计（拆 disposer）实测 GREEN，理由见文件头 —— 两道门，换落点不冒充窄证据。
        "M4", "loop", LLM_READ, LLM_READ_BAD,
        {"T88", "T90", "T91", "T92"},
    ),
    (
        # M5 不把工厂注册成服务：所有「服务在场」断言都红（宽变异）。
        "M5", "loop", PROVIDE_LINE, PROVIDE_LINE_BAD,
        {"T88", "T90", "T91", "T92"},
    ),
    (
        # M6 把 sessions 从 llm 名下读：真装配档一律 fail-loud（宽变异）。
        "M6", "loop", SESSIONS_READ, SESSIONS_READ_BAD,
        {"T88", "T90", "T91", "T92"},
    ),
    (
        # M7 交换 inject 前两行：依赖集合不变、就绪不受影响，只有顺序断言红。★ 最窄。
        "M7", "loop", ORDER_TWO, ORDER_TWO_BAD, {"T88"},
    ),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(output)}


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read()


def write(path: Path, text: str) -> None:
    with path.open("w", encoding="utf-8", newline="\n") as handle:
        handle.write(text)


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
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

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, key, anchor, replacement, expected in MUTATIONS:
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut419_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            write(path, originals[restore_key])

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and "Total: 519" in restore_output
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-1000:])
        print(restore_output[-1000:])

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
