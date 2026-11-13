"""§404 定向变异：证明「workingDirectory 投影单元 ＋ 服务骨架」六条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按原始字节还原 / 显式 LF 读写 /
`[FAIL]` 未映射全名计入 `extra`。

⚠️ 本片跨**三个**生产文件：`WorkingDirectoryProjectionUnit.cs`（init/apply）、
   `WorkingDirectoryStateSchema.cs`（状态与视图共用校验）、
   `WorkingDirectoryService.cs`（构造期注册、加载期拒绝、get 后备）。
   每条变异只改其中一个，`finally` 把三个文件一起按原始字节还原。
⚠️ 只跑一个 exe：`Dsh.WorkingDirectory.Tests`（六条新判据）。
⚠️ M5 是最窄的一条：只把 `Register(..., ctx)` 的 `caller` 去掉，卸载后键仍在
   （`C233` 的同款理由），六条里只有 T5 该红。

用法：python porting/scripts/mut_working_directory_projection.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "unit": REPO / "src/Dsh.WorkingDirectory/WorkingDirectoryProjectionUnit.cs",
    "schema": REPO / "src/Dsh.WorkingDirectory/WorkingDirectoryStateSchema.cs",
    "service": REPO / "src/Dsh.WorkingDirectory/WorkingDirectoryService.cs",
}
PROJECT = REPO / "test/Dsh.WorkingDirectory.Tests/Dsh.WorkingDirectory.Tests.csproj"
EXE = REPO / "test/Dsh.WorkingDirectory.Tests/bin/Debug/net11.0/Dsh.WorkingDirectory.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

# ⚠️ 【§405】本工程的判据从 6 条扩到 12 条：新增的 6 条上下文判据登记为 T7–T12，
#   否则「§404 的变异顺带打红新判据」会被当成未映射的 `extra`（§198 判重数到格）。
TESTS = {
    "T1": "Dsh.WorkingDirectory.Tests.WorkingDirectoryProjectionTests.HeaderInitializesTheWireViewWhileGetSuppliesTheDeploymentFallback",
    "T2": "Dsh.WorkingDirectory.Tests.WorkingDirectoryProjectionTests.ReplayRestoresTheLastCommittedDirectoryWithoutRewritingTheHeader",
    "T3": "Dsh.WorkingDirectory.Tests.WorkingDirectoryProjectionTests.OnlyACommittedDirectoryChangeMovesTheWireView",
    "T4": "Dsh.WorkingDirectory.Tests.WorkingDirectoryProjectionTests.RejectsARelativeOrNonStringDeploymentDefaultAtLoad",
    "T5": "Dsh.WorkingDirectory.Tests.WorkingDirectoryProjectionTests.DisposingThePluginRemovesTheWireKeyAndTheService",
    "T6": "Dsh.WorkingDirectory.Tests.WorkingDirectoryProjectionTests.PersistedRowsMustBeAbsoluteBeforeTheyBecomeWireValues",
    "T7": "Dsh.WorkingDirectory.Tests.WorkingDirectoryContextTests.RendersTheCurrentDirectoryIntoTheContextSnapshotButNotTheSystemPrompt",
    "T8": "Dsh.WorkingDirectory.Tests.WorkingDirectoryContextTests.TheContextFollowsTheCommittedDirectoryInsteadOfTheImmutableHeader",
    "T9": "Dsh.WorkingDirectory.Tests.WorkingDirectoryContextTests.ARequiredContextSurvivesRuntimeContextSuppressionWhileOptionalOnesDoNot",
    "T10": "Dsh.WorkingDirectory.Tests.WorkingDirectoryContextTests.VariableLookingDirectoryNamesStayLiteralInTheSnapshot",
    "T11": "Dsh.WorkingDirectory.Tests.WorkingDirectoryContextTests.QuotesAndBackslashesInTheDirectoryUseTheJsonStringifyShape",
    "T12": "Dsh.WorkingDirectory.Tests.WorkingDirectoryContextTests.DisposingThePluginRemovesTheContextContribution",
}
BY_FULL = {name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.WorkingDirectory\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

INIT_LINE = "        header.Cwd is null ? null : JsonValue.Create(header.Cwd);"
APPLY_BODY = """        sessionEvent is WorkingDirectoryChangeEvent changed
            ? JsonValue.Create(changed.Cwd)
            : state;"""
SCHEMA_SHAPE_CHECKS = """        var path = node.GetValue<string>();
        if (path.Length == 0)
        {
            return Invalid("working-directory state must not be an empty path");
        }

        if (!SessionFormatPaths.IsAbsolute(path))
        {
            return Invalid("working-directory state must be an absolute path");
        }

"""
REGISTER_LINE = "        _ = _projections.Register(WorkingDirectoryProjectionUnit.Instance, ctx);"
RELATIVE_GUARD = """        if (!SessionFormatPaths.IsAbsolute(directory))
        {
            throw new InvalidOperationException(RelativeDefaultMessage);
        }

"""
GET_FALLBACK = """        if (state is null)
        {
            return DefaultDirectory;
        }

"""

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    (
        # M1 init 不看会话头：所有"头里有 cwd"的成功档都塌成部署默认。
        # ⚠️ 【§405 实测】新增的六条上下文判据（T7–T12）也都用带 cwd 的会话，
        #   正文逐字断言因此一起红 —— 稳定 collateral，按 §198 逐条点名补进 expected，
        #   不冒充额外判别性证据。
        "M1", "unit",
        INIT_LINE,
        "        null;",
        {"T1", "T2", "T3", "T5", "T7", "T8", "T9", "T10", "T11", "T12"},
    ),
    (
        # M2 apply 不认强类型变更臂：日志重放与活驱动都停在初始值。
        # ⚠️ 【§405 实测】T8 是「上下文跟随已提交变更」，同样停在初始目录 ⇒ 稳定 collateral。
        "M2", "unit",
        APPLY_BODY,
        "        state;",
        {"T2", "T3", "T8"},
    ),
    (
        # M3 apply 对无关事件也造一份新节点：每个无关事件都凭空广播一条变更通知。
        # 与 M2 是同一行的互补改写（§403 沉淀：最窄证据）。
        "M3", "unit",
        APPLY_BODY,
        """        sessionEvent is WorkingDirectoryChangeEvent changed
            ? JsonValue.Create(changed.Cwd)
            : state is null ? null : JsonValue.Create(state.GetValue<string>());""",
        {"T3"},
    ),
    (
        # M4 状态/视图 schema 只留"是字符串"：相对路径与空串都能成为 wire 值。
        "M4", "schema",
        SCHEMA_SHAPE_CHECKS,
        "        var path = node.GetValue<string>();\n\n",
        {"T6"},
    ),
    (
        # M5 注册不挂插件自己的 fiber：卸载服务后 workingDirectory 键还留在快照里。
        "M5", "service",
        REGISTER_LINE,
        "        _ = _projections.Register(WorkingDirectoryProjectionUnit.Instance);",
        {"T5"},
    ),
    (
        # M6 去掉相对默认的加载期拒绝：坏配置一路装成"看起来没问题"的服务。
        "M6", "service",
        RELATIVE_GUARD,
        "",
        {"T4"},
    ),
    (
        # M7 get 的部署后备改成空串：只有"会话没有原始目录"那一档会红。
        "M7", "service",
        GET_FALLBACK,
        """        if (state is null)
        {
            return string.Empty;
        }

""",
        {"T1"},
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
            encoding="utf-8", errors="replace", timeout=90,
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
                (RAWS / f"mut404_{label}.log").write_text(output, encoding="utf-8")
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
        and "Total: 12" in restore_output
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
