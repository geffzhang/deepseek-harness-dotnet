r"""§1090 定向变异：工具结果图片投影（`toolResultUpdate` 逐块复用 `assistantBlockToAcp` + 输出尾 wire）。

判据：Dsh.Acp.Tests 609 条中 2 条 §1090 判据（另有一条既有正对照）：

  T_UPDATES  AcpUpdatesTests.ProjectsToolResultImageThroughAttachmentAndOmitsUnsupportedBlocks
  T_TAIL     AcpProductionBridgeTests.OutputTailProjectsToolResultImageAndContainsMissingStoreFailure
  T_BASE     AcpUpdatesTests.ProjectsFailedResultWithoutHiddenReasoningContent（既有正对照）

  M1090-A   ToolResultUpdateAsync 只收文本块、丢 image → 结果图片被静默省略。
  M1090-B   ToolResultUpdateAsync 的 content 项恒换成固定文本 → 内容漂移、类型丢失。
  M1090-C   输出尾不把 _delivery 交给 ToolResultUpdateAsync → 真实附件服务缺席。
  M1090-D   输出尾把 content 项内容抹成空文本 → wire 内容丢失。
  M1090-E   ToolContentWire 的图片分支 type 打成 text → wire 判别字面量漂移。
  M1090-F   ProjectToolResultAsync 的 catch 不记失败 → FirstError 丢失。

用法：python porting/scripts/mut_acp_tool_result_image.py [M1090-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
UPDATES = REPO / "src/Dsh.Acp/AcpUpdates.cs"
TAIL = REPO / "src/Dsh.Acp/AcpOutputTail.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

# 可选：E 盘紧张时把构建产物放 C 盘（先不带 --no-restore 跑一次建好 artifacts obj）。
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")
EXE = (
    Path(ARTIFACTS) / "bin/Dsh.Acp.Tests/debug/Dsh.Acp.Tests.exe"
    if ARTIFACTS
    else REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
)

T_UPDATES = "AcpUpdatesTests.ProjectsToolResultImageThroughAttachmentAndOmitsUnsupportedBlocks"
T_TAIL = "AcpProductionBridgeTests.OutputTailProjectsToolResultImageAndContainsMissingStoreFailure"
T_BASE = "AcpUpdatesTests.ProjectsFailedResultWithoutHiddenReasoningContent"

RESULT_CATCH = """        }
        catch (Exception error)
        {
            RecordFailure(error);
        }
    }

    private static JsonObject ToolContentWire(AcpPromptBlock block) => block switch
"""
RESULT_CATCH_SWALLOW = """        }
        catch (Exception error)
        {
            _ = error;  // 变异 M1090-F：不记失败
        }
    }

    private static JsonObject ToolContentWire(AcpPromptBlock block) => block switch
"""

MUTATIONS = [
    (
        "M1090-A",
        UPDATES,
        "            if (converted is not null)\n",
        "            if (converted is AcpTextPromptBlock)  // 变异 M1090-A\n",
        {T_UPDATES, T_TAIL},
    ),
    (
        "M1090-B",
        UPDATES,
        "                content.Add(new AcpToolCallContent(converted));\n",
        '                content.Add(new AcpToolCallContent(new AcpTextPromptBlock("!")));  // 变异 M1090-B\n',
        {T_UPDATES, T_TAIL, T_BASE},
    ),
    (
        "M1090-C",
        TAIL,
        "                .ToolResultUpdateAsync(@event, _delivery).ConfigureAwait(false);\n",
        "                .ToolResultUpdateAsync(@event, null).ConfigureAwait(false);  // 变异 M1090-C\n",
        {T_TAIL},
    ),
    (
        "M1090-D",
        TAIL,
        '                    ["content"] = ToolContentWire(item.Content),\n',
        '                    ["content"] = new JsonObject { ["type"] = "text", ["text"] = string.Empty },  // 变异 M1090-D\n',
        {T_TAIL},
    ),
    (
        "M1090-E",
        TAIL,
        '        AcpImagePromptBlock image => new JsonObject\n        {\n            ["type"] = "image",\n',
        '        AcpImagePromptBlock image => new JsonObject\n        {\n            ["type"] = "text",  // 变异 M1090-E\n',
        {T_TAIL},
    ),
    (
        "M1090-F",
        TAIL,
        RESULT_CATCH,
        RESULT_CATCH_SWALLOW,
        {T_TAIL},
    ),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def build() -> tuple[int, str]:
    cmd = ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(
        cmd,
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    result = set()
    for full in FAIL_RE.findall(output):
        prefix = "Dsh.Acp.Tests."
        name = full[len(prefix):] if full.startswith(prefix) else full
        result.add(name)
    return result


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {p: read(p) for p in {entry[1] for entry in MUTATIONS}}
    for label, src, anchor, replacement, _ in MUTATIONS:
        if originals[src][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[src][0].count(anchor)} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1000:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1090_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                rows.append((label, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_code, restore_out = build()
    restore_run, restore_output = run() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"Total:\s*609\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-800:])
        print(restore_output[-800:])

    ok = baseline_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(f"{label}: {verdict} missed={sorted(expected-actual)} extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={baseline_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
