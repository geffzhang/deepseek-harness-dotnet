"""§436 定向变异：content.ts::assistantBlockToAcp 的 readImage 投影。

只改 src/Dsh.Acp/AcpAssistantContent.cs，只跑 Dsh.Acp.Tests.exe。
M1/M2/M3 打 text 三档与非 image 块的 undefined 门、M4/M5/M6 打 store 门、
M7/M8/M9 打读失败 internal 的逐字消息 / cause 链 / catch 范围、
M10/M11/M12 打成功档的「读回 ref 的 mediaType」与「读回字节的 base64」。

⚠️ 本片不单列「canonical base64 解码」变异：那是 §394 已判过的旧格
（N017），本片是编码方向且不重复报数；也不单列 §432 的 text 过滤，
那是 AcpSessionUpdate 输出面且 reasoning 方向相反。

用法：python porting/scripts/mut_acp_assistant.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "assistant": REPO / "src/Dsh.Acp/AcpAssistantContent.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T156": "AcpAssistantContentTests.ProjectsOnlyNonEmptyVisibleTextAndNeverTouchesTheStore",
    "T157": "AcpAssistantContentTests.RequiresAMountedStoreBeforeReadingAssistantImages",
    "T158": "AcpAssistantContentTests.ReadFailuresBecomeInternalWithTheExactProtocolMessage",
    "T159": "AcpAssistantContentTests.DeliversVerifiedBytesAndTheReadBackMediaType",
}
BY_FULL = {"Dsh.Acp.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

TEXT_GATE = (
    "            return text.Text.Length == 0 ? null : new AcpTextPromptBlock(text.Text);\n"
)
TEXT_GATE_TRIM = (
    "            return text.Text.Trim().Length == 0 ? null : new AcpTextPromptBlock(text.Text);\n"
)
TEXT_GATE_GONE = "            return new AcpTextPromptBlock(text.Text);\n"

NON_IMAGE_GATE = (
    "        if (block is not ImageBlock image)\n"
    "        {\n"
    "            return null;\n"
    "        }\n"
)
NON_IMAGE_LEAK = (
    "        if (block is not ImageBlock image)\n"
    "        {\n"
    "            return new AcpTextPromptBlock(\"leak\");\n"
    "        }\n"
)

STORE_GATE = "        if (services is null || !services.StoreMounted)\n"
STORE_GATE_OPEN = "        if (services is null)\n"

STORE_THROW = (
    "            throw new AcpContentException(\n"
    "                \"cannot deliver assistant image: no attachment store is mounted\",\n"
    "                AcpContentFailureKind.Internal);\n"
)
STORE_KIND_WRONG = (
    "            throw new AcpContentException(\n"
    "                \"cannot deliver assistant image: no attachment store is mounted\",\n"
    "                AcpContentFailureKind.Invalid);\n"
)
STORE_MESSAGE_WRONG = (
    "            throw new AcpContentException(\n"
    "                \"cannot deliver assistant image: store missing\",\n"
    "                AcpContentFailureKind.Internal);\n"
)

READ_THROW = (
    "            throw new AcpContentException(\n"
    "                \"cannot deliver assistant image: the attachment is unavailable or corrupt\",\n"
    "                AcpContentFailureKind.Internal,\n"
    "                error);\n"
)
READ_MESSAGE_WRONG = (
    "            throw new AcpContentException(\n"
    "                \"cannot deliver assistant image: read failed\",\n"
    "                AcpContentFailureKind.Internal,\n"
    "                error);\n"
)
# ⚠️ 首版直接删掉三参构造的 error ⇒ CS0168（catch 变量未使用，警告即错误）。
# 按 §432 M3 同款：保留变量使用，只把 InnerException 换成派生物，
# 钉「因果链必须是原始异常」而不是「有没有构造参数」。
READ_CAUSE_DROPPED = (
    "            throw new AcpContentException(\n"
    "                \"cannot deliver assistant image: the attachment is unavailable or corrupt\",\n"
    "                AcpContentFailureKind.Internal,\n"
    "                new Exception(error.Message));\n"
)

CATCH_ALL = "        catch (Exception error)\n"
CATCH_NARROW = "        catch (AcpAttachmentException error)\n"

READBACK_MEDIA = "            stored.Ref.MediaType.ToWire());\n"
INPUT_MEDIA = "            image.Attachment.MediaType.ToWire());\n"
HARDCODED_MEDIA = "            ImageMediaType.Png.ToWire());\n"

READBACK_DATA = "            Convert.ToBase64String(stored.Data),\n"
HARDCODED_DATA = "            \"AQ==\",\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "assistant", TEXT_GATE, TEXT_GATE_TRIM, {'T156'}),
    ("M2", "assistant", TEXT_GATE, TEXT_GATE_GONE, {'T156'}),
    ("M3", "assistant", NON_IMAGE_GATE, NON_IMAGE_LEAK, {'T156'}),
    ("M4", "assistant", STORE_GATE, STORE_GATE_OPEN, {'T157'}),
    ("M5", "assistant", STORE_THROW, STORE_KIND_WRONG, {'T157'}),
    ("M6", "assistant", STORE_THROW, STORE_MESSAGE_WRONG, {'T157'}),
    ("M7", "assistant", READ_THROW, READ_MESSAGE_WRONG, {'T158'}),
    ("M8", "assistant", READ_THROW, READ_CAUSE_DROPPED, {'T158'}),
    ("M9", "assistant", CATCH_ALL, CATCH_NARROW, {'T158'}),
    ("M10", "assistant", READBACK_MEDIA, INPUT_MEDIA, {'T159'}),
    ("M11", "assistant", READBACK_DATA, HARDCODED_DATA, {'T159'}),
    ("M12", "assistant", READBACK_MEDIA, HARDCODED_MEDIA, {'T159'}),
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
                (RAWS / f"mut436_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut436_{label}_timeout1.log").write_text(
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
        and "Total: 69" in restore_output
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
