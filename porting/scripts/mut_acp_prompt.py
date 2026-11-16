"""§434 定向变异：证明 `Dsh.Acp` 第五格（wire 准入 + 文本重建）的五条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.Acp.Tests.exe`（28 条：§430 三条 + §431 五条 + §432 五条 +
§433 四条 + §434 五条 + §435 六条）/ `[FAIL]` 未映射全名计入 `extra` /
双跑 exe 取红单交集（§252）。

⚠️ 只改一个生产文件 `src/Dsh.Acp/AcpPromptAdmission.cs`。
M1/M2 打 audio/resource 拒绝、M3 打 capability 门、M4/M10 打 mimeType 白名单、
M5/M6/M7/M9 打 resource_link 文本重建（引号转义 / 换行 / 编码器 / 累加）、
M8 打空白 prompt 的 Trim 门。
⚠️ §435 起第一遍校验与第二遍重建被抽成**共享核心**：M1/M2/M4/M10 放开
wire 拒绝分支会真实连带打红 §435 的 `T151`（服务零调用），按 §198 把
`T151` 映射进 BY_FULL 并如实补进 expected；M8 锚点换到
`HasMeaningfulContent`，M10 的跳过 DecodeImage 改写要构造 `AcpSavedImage`。

不做进变异表的分支（写在当日日记，不当判别性证据）：
canonical base64 反查（§394 已判过，按 §198 不重复报数）、
第一遍 default 的 unknown 块（上游 `v8 ignore` 未判）、
图片持久化的 fail-loud 分支（本片有意留作后续片）。

用法：python porting/scripts/mut_acp_prompt.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "prompt": REPO / "src/Dsh.Acp/AcpPromptAdmission.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T145": "AcpPromptAdmissionTests.RejectsUnsupportedWireBlocksBeforeAnyReconstruction",
    "T146": "AcpPromptAdmissionTests.RequiresAdvertisedCapabilityBeforeAnyInlineImage",
    "T147": "AcpPromptAdmissionTests.OnlyTheFourRasterMimeTypesPassTheWhitelist",
    "T148": "AcpPromptAdmissionTests.RebuildsBaselineTextAndResourceLinksInWireOrder",
    "T149": "AcpPromptAdmissionTests.RejectsWhitespaceOnlyPromptsAfterReconstruction",
    # §435 的「wire 校验失败时服务零调用」与本片共用第一遍 ValidateWire：
    # 放开任一 wire 拒绝分支都会真实连带打红它，按 §198 如实补进 expected。
    "T151": "AcpImageAdmissionTests.WireRejectionHappensBeforeAnyServiceCall",
    # M10 跳过 DecodeImage 后批次里的字节变成空数组，§435 两格对批次字节
    # 有逐位断言，按 §198 如实补进 expected。
    "T150": "AcpImageAdmissionTests.RequiresMountedStoreAndResolvableRouteBeforeAnyWrite",
    "T155": "AcpImageAdmissionTests.RebuildsImagesAndTextInWireOrderWithoutEmptyBlocks",
}
BY_FULL = {"Dsh.Acp.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

AUDIO_REJECT = (
    "                case AcpAudioPromptBlock:\n"
    "                    throw new AcpContentException(\n"
    "                        \"audio prompt content is not supported\",\n"
    "                        AcpContentFailureKind.Invalid);\n"
)
AUDIO_FREE = "                case AcpAudioPromptBlock:\n                    break;\n"

RESOURCE_REJECT = (
    "                case AcpEmbeddedResourcePromptBlock:\n"
    "                    throw new AcpContentException(\n"
    "                        \"embedded resource prompt content is not supported\",\n"
    "                        AcpContentFailureKind.Invalid);\n"
)
RESOURCE_FREE = "                case AcpEmbeddedResourcePromptBlock:\n                    break;\n"

CAPABILITY_GATE = (
    "                    if (!imageEnabled)\n"
    "                    {\n"
    "                        throw new AcpContentException(\n"
    "                            \"inline image prompts were not advertised by this connection\",\n"
    "                            AcpContentFailureKind.Invalid);\n"
    "                    }\n"
    "\n"
)

QUOTE_BODY = (
    "    private static string Quote(string value) =>\n"
    "        \"\\\"\" + JsonEncodedText.Encode(\n"
    "            value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() + \"\\\"\";"
)
QUOTE_PLAIN = "    private static string Quote(string value) => value;"

RESOURCE_LINE = (
    "                        \"\\n[resource_link name=\" + Quote(link.Name)\n"
    "                        + \" uri=\" + Quote(link.Uri) + \"]\\n\";"
)
RESOURCE_LINE_NO_NEWLINE = (
    "                        \"[resource_link name=\" + Quote(link.Name)\n"
    "                        + \" uri=\" + Quote(link.Uri) + \"]\";"
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "prompt", AUDIO_REJECT, AUDIO_FREE, {'T145', 'T151'}),
    ("M2", "prompt", RESOURCE_REJECT, RESOURCE_FREE, {'T145', 'T151'}),
    ("M3", "prompt", CAPABILITY_GATE, "", {'T146'}),
    ("M4", "prompt",
     "        if (!AcpContent.IsRasterMediaType(block.MimeType))\n",
     "        if (block.MimeType.Length == 0)\n",
     {'T147', 'T151'}),
    ("M5", "prompt", QUOTE_BODY, QUOTE_PLAIN, {'T148'}),
    ("M6", "prompt", RESOURCE_LINE, RESOURCE_LINE_NO_NEWLINE, {'T148'}),
    ("M7", "prompt",
     "            value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() + \"\\\"\";\n",
     "            value, JavaScriptEncoder.Default).ToString() + \"\\\"\";\n",
     {'T148'}),
    # §435 把 empty-prompt 门收进共享的 HasMeaningfulContent，锚点随之换落点：
    # 只放开 Trim，空白文本就不再是空 prompt。
    ("M8", "prompt",
     "            if (block is TextBlock text && text.Text.Trim().Length > 0) return true;\n",
     "            if (block is TextBlock text && text.Text.Length > 0) return true;\n",
     {'T149'}),
    ("M9", "prompt",
     "                    pendingText += text.Text;\n",
     "                    pendingText = text.Text;\n",
     {'T148'}),
    # §435 起 ValidateWire 返回 List<AcpSavedImage>；跳过 DecodeImage 的等价改写
    # 要构造一个同类型元素，否则 BUILD-FAIL。
    ("M10", "prompt",
     "                    images.Add(DecodeImage(image));\n",
     "                    images.Add(new AcpSavedImage([], image.MimeType));\n",
     {'T147', 'T151', 'T150', 'T155'}),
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
                (RAWS / f"mut434_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut434_{label}_timeout1.log").write_text(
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
        and "Total: 47" in restore_output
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
