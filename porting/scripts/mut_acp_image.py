"""§435 定向变异：content.ts 图片持久化全链（AcpImageAdmission + 共享 Rebuild）。

只改 src/Dsh.Acp/AcpImageAdmission.cs 与 AcpPromptAdmission.cs，只跑 Dsh.Acp.Tests.exe。
M1/M2 打服务门、M3 打精确路由参数、M4 打目录失败分类、M5 打模态三态、
M6/M7/M8 打九个 code 的结构化分类与消息透传、M9/M10 打写前/写后取消两侧、
M11 打图片处 flushText、M12 打含图片时的 empty-prompt 门。

⚠️ T151（wire 校验失败时服务零调用）不单列变异：wire 校验分支本身已由
mut_acp_prompt.py 的 M1/M2/M4/M10 十部定向变异覆盖，本片只新增「服务零调用」
这个观察点，按 §198 不重复造同一族的判别性证据。

用法：python porting/scripts/mut_acp_image.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "image": REPO / "src/Dsh.Acp/AcpImageAdmission.cs",
    "prompt": REPO / "src/Dsh.Acp/AcpPromptAdmission.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T150": "AcpImageAdmissionTests.RequiresMountedStoreAndResolvableRouteBeforeAnyWrite",
    "T151": "AcpImageAdmissionTests.WireRejectionHappensBeforeAnyServiceCall",
    "T152": "AcpImageAdmissionTests.CatalogFailuresAreInternalWhileMissingModalitiesAreInvalid",
    "T153": "AcpImageAdmissionTests.NinePolicyCodesStayInvalidWhileWriteFaultsBecomeInternal",
    "T154": "AcpImageAdmissionTests.CancellationOnBothSidesNeverQueuesContent",
    "T155": "AcpImageAdmissionTests.RebuildsImagesAndTextInWireOrderWithoutEmptyBlocks",
}
BY_FULL = {"Dsh.Acp.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

STORE_GATE = "            if (services is null || !services.StoreMounted)\n"
STORE_GATE_OPEN = "            if (services is null)\n"

LLM_GATE = "        if (route is null || !services.LlmMounted)\n"
LLM_GATE_OPEN = "        if (route is null)\n"

EXACT_ROUTE = "                route.Provider, route.Model, cancellationToken);\n"
EXACT_ROUTE_HARDCODED = "                \"mock\", \"vision\", cancellationToken);\n"

CATALOG_KIND = (
    "                \"the current model route could not be verified for image input\",\n"
    "                AcpContentFailureKind.Internal);\n"
)
CATALOG_KIND_WRONG = (
    "                \"the current model route could not be verified for image input\",\n"
    "                AcpContentFailureKind.Invalid);\n"
)

MODALITY_GATE = (
    "        if (!ModelModalities.Contains(info?.InputModalities, ModelModality.Image))\n"
)
MODALITY_GATE_WRONG = (
    "        if (!ModelModalities.Contains(info?.InputModalities, ModelModality.Text))\n"
)

CODE_LOOKUP = "        && ImageAdmissionCodes.Contains(code);\n"
CODE_LOOKUP_BROKEN = "        && ImageAdmissionCodes.Contains(code + \"!\");\n"

POLICY_MEMBER = "        \"TOO_MANY_IMAGES\",\n"
POLICY_MEMBER_BROKEN = "        \"NOT_A_CODE\",\n"

POLICY_MESSAGE = (
    "                        error.Message,\n"
    "                        AcpContentFailureKind.Invalid);\n"
)
POLICY_MESSAGE_FIXED = (
    "                        \"unable to persist the prompt image batch\",\n"
    "                        AcpContentFailureKind.Invalid);\n"
)

BEFORE_WRITE_CANCEL = (
    "            await AssertImageRouteAsync(services, route, cancellationToken);\n"
    "            cancellationToken.ThrowIfCancellationRequested();\n"
    "\n"
    "            try\n"
)
BEFORE_WRITE_CANCEL_REMOVED = (
    "            await AssertImageRouteAsync(services, route, cancellationToken);\n"
    "\n"
    "            try\n"
)

AFTER_WRITE_CANCEL = (
    "            cancellationToken.ThrowIfCancellationRequested();\n"
    "        }\n"
    "\n"
    "        var content = AcpPromptAdmission.Rebuild(prompt, refs);\n"
)
AFTER_WRITE_CANCEL_REMOVED = (
    "        }\n"
    "\n"
    "        var content = AcpPromptAdmission.Rebuild(prompt, refs);\n"
)

FLUSH_AT_IMAGE = (
    "                case AcpImagePromptBlock:\n"
    "                    FlushText();\n"
    "                    content.Add(new ImageBlock(refs[imageIndex++]));\n"
    "                    break;\n"
)
FLUSH_AT_IMAGE_REMOVED = (
    "                case AcpImagePromptBlock:\n"
    "                    content.Add(new ImageBlock(refs[imageIndex++]));\n"
    "                    break;\n"
)

IMAGE_COUNTS_AS_CONTENT = "            if (block is ImageBlock) return true;\n"
IMAGE_COUNTS_AS_CONTENT_BROKEN = "            if (block is ImageBlock) return false;\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "image", STORE_GATE, STORE_GATE_OPEN, {'T150'}),
    ("M2", "image", LLM_GATE, LLM_GATE_OPEN, {'T150'}),
    ("M3", "image", EXACT_ROUTE, EXACT_ROUTE_HARDCODED, {'T150'}),
    ("M4", "image", CATALOG_KIND, CATALOG_KIND_WRONG, {'T152'}),
    ("M5", "image", MODALITY_GATE, MODALITY_GATE_WRONG, {'T152'}),
    ("M6", "image", CODE_LOOKUP, CODE_LOOKUP_BROKEN, {'T153'}),
    ("M7", "image", POLICY_MEMBER, POLICY_MEMBER_BROKEN, {'T153'}),
    ("M8", "image", POLICY_MESSAGE, POLICY_MESSAGE_FIXED, {'T153'}),
    ("M9", "image", BEFORE_WRITE_CANCEL, BEFORE_WRITE_CANCEL_REMOVED, {'T154'}),
    ("M10", "image", AFTER_WRITE_CANCEL, AFTER_WRITE_CANCEL_REMOVED, {'T154'}),
    ("M11", "prompt", FLUSH_AT_IMAGE, FLUSH_AT_IMAGE_REMOVED, {'T155'}),
    # M12 打的是 §435 修正过的共享 empty-prompt 门：所有 image-only 成功路径
    # 都经过它，实测真实连带 T150/T151/T152/T154/T155 五格。按 §198 如实补
    # expected、不收窄、不伪造「最窄证据」。
    ("M12", "prompt", IMAGE_COUNTS_AS_CONTENT, IMAGE_COUNTS_AS_CONTENT_BROKEN,
     {'T150', 'T151', 'T152', 'T154', 'T155'}),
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
                (RAWS / f"mut435_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut435_{label}_timeout1.log").write_text(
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
