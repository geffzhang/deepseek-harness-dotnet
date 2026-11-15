"""§432 定向变异：证明 `Dsh.Acp` 第三格（ACP 更新投影）的五条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.Acp.Tests.exe`（22 条：§430 三条 + §431 五条 + 本片五条 + §433 四条 + §434 五条）/
`[FAIL]` 未映射全名计入 `extra` / 双跑 exe 取红单交集（§252）。

⚠️ 只改一个生产文件 `src/Dsh.Acp/AcpUpdates.cs`。
M1 打空 reasoning 的省略；M2–M5 打 usage 门的三道检查与计量委托；
M6/M7 打畸形参数兜底与 tool_call 字段；M8/M9 打结果状态与可见内容；
M10 打 thought/message 的块序投影。每条 expected 只含本片判据。

不做进变异表的分支（写在当日日记，不当判别性证据）：
`assistantBlockToAcp` 的 image 分支（需要附件服务、上游判据未覆盖）、
`AcpTextContent.Type` / `AcpToolCallContent.Type` 的判别字面量
（上游 `updates.spec.ts` 未单独判，T4 只在正对照里顺带读到）、
以及 `ArgumentNullException.ThrowIfNull` 守卫。

用法：python porting/scripts/mut_acp_updates.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "updates": REPO / "src/Dsh.Acp/AcpUpdates.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T136": "AcpUpdatesTests.OmitsEmptyReasoningUnsupportedBlocksAndAbsentUsage",
    "T137": "AcpUpdatesTests.RequiresBothMeasuredUsageAndContextCapacity",
    "T138": "AcpUpdatesTests.PreservesMalformedToolArgumentsAsOpaqueRawInput",
    "T139": "AcpUpdatesTests.ProjectsFailedResultWithoutHiddenReasoningContent",
    "T140": "AcpUpdatesTests.EmitsThoughtChunksInBlockOrderForNonEmptyReasoning",
}
BY_FULL = {"Dsh.Acp.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

CAPACITY_GATE = (
    "        if (facts?.ContextWindow is not long size)\n"
    "        {\n"
    "            return null;\n"
    "        }\n"
)
CAPACITY_FREE = (
    "        var size = facts?.ContextWindow ?? 0L;\n"
    "        if (facts is null)\n"
    "        {\n"
    "            return null;\n"
    "        }\n"
)

MEASURE_GATE = (
    "        if (facts.Measure is not Func<long> measure)\n"
    "        {\n"
    "            return null;\n"
    "        }\n"
)
MEASURE_FREE = "        Func<long> measure = facts.Measure ?? (() => 0L);\n"

CATCH_BLOCK = (
    "        catch (JsonException)\n"
    "        {\n"
    "            // 上游注释：把畸形模型输出当作不透明输入保留，而不是丢掉整条 call update。\n"
    "            return value;\n"
    "        }"
)
CATCH_NULL = (
    "        catch (JsonException)\n"
    "        {\n"
    "            // 上游注释：把畸形模型输出当作不透明输入保留，而不是丢掉整条 call update。\n"
    "            return null;\n"
    "        }"
)

THOUGHT_ADD = (
    "                        updates.Add(new AcpAgentThoughtChunk(\n"
    "                            @event.Message.Id, new AcpTextContent(reasoning.Text)));"
)
THOUGHT_AS_MESSAGE = (
    "                        updates.Add(new AcpAgentMessageChunk(\n"
    "                            @event.Message.Id, new AcpTextContent(reasoning.Text)));"
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "updates",
     "                    if (reasoning.Text.Length > 0)\n",
     "                    if (reasoning.Text.Length >= 0)\n",
     {'T136'}),
    ("M2", "updates",
     "        if (@event.Usage is null)\n",
     "        if (@event.Usage is not null)\n",
     {'T137'}),
    ("M3", "updates", CAPACITY_GATE, CAPACITY_FREE, {'T137'}),
    ("M4", "updates", MEASURE_GATE, MEASURE_FREE, {'T137'}),
    ("M5", "updates",
     "        return new AcpUsageUpdate(measure(), size);\n",
     "        return new AcpUsageUpdate(7, size);\n",
     {'T137'}),
    ("M6", "updates", CATCH_BLOCK, CATCH_NULL, {'T138'}),
    ("M7", "updates",
     "            \"in_progress\",\n",
     "            \"completed\",\n",
     {'T138'}),
    ("M8", "updates",
     "            @event.Message.IsError ? \"failed\" : \"completed\",\n",
     "            @event.Message.IsError ? \"completed\" : \"failed\",\n",
     {'T139'}),
    ("M9", "updates",
     "                content.Add(new AcpToolCallContent(new AcpTextContent(text.Text)));\n",
     "                content.Add(new AcpToolCallContent(new AcpTextContent(text.Text + \"!\")));\n",
     {'T139'}),
    ("M10", "updates", THOUGHT_ADD, THOUGHT_AS_MESSAGE, {'T140'}),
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
    return {
        BY_FULL.get(full, full)
        for full in FAIL_RE.findall(output)
        if full not in UNSTABLE
    }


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
    if "--check" in sys.argv:
        print("ANCHOR CHECK OK")
        return 0

    only = ""
    if "--only" in sys.argv:
        only = sys.argv[sys.argv.index("--only") + 1]
    mutations = [row for row in MUTATIONS if not only or row[0] == only]

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, key, anchor, replacement, expected in mutations:
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut432_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut432_{label}_timeout1.log").write_text(
                        output + "\n=== SECOND RUN ===\n" + output_2, encoding="utf-8")
                    run_code, output = run_all()
                    run_code_2, output_2 = run_all()
                actual = reds(output) & reds(output_2)
                verdict = (
                    "TIMEOUT" if run_code == -1 or run_code_2 == -1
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
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    _, restore_output_2 = run_all() if restore_code == 0 else (1, "")
    restore_reds = reds(restore_output) & reds(restore_output_2)
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not restore_reds
        and "Total: 28" in restore_output
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")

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
