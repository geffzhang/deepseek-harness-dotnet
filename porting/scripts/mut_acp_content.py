"""§433 定向变异：证明 `Dsh.Acp` 第四格（图片能力广告）的四条判据各自能红。

同套纪律：锚点唯一 / `--no-incremental` / `finally` 按**原始行尾**还原 /
跑整个 `Dsh.Acp.Tests.exe`（22 条：§430 三条 + §431 五条 + §432 五条 + 本片四条 + §434 五条）/
`[FAIL]` 未映射全名计入 `extra` / 双跑 exe 取红单交集（§252）。

⚠️ 只改一个生产文件 `src/Dsh.Acp/AcpContent.cs`。
M1/M2 打两个服务缺席门、M3/M4 打两个路由缺席门、M5 打媒体白名单的
`.some` 后果、M6 打白名单成员、M7/M10 打模态三态、M8 打目录失败兜底、
M9 打精确路由参数。每条 expected 只含本片判据。

不做进变异表的分支（写在当日日记，不当判别性证据）：
`decodeImage` 的 canonical base64（§394 已判过，按 §198 不重复报数）、
`AttachmentError` 分类、取消信号、`saveImages`／`readImage` 与
`resource_link` 重建 —— 本片只收 capability 广告一格。

用法：python porting/scripts/mut_acp_content.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "content": REPO / "src/Dsh.Acp/AcpContent.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T141": "AcpContentTests.AbsentStoreOrLlmNeverAdvertisesImageInput",
    "T142": "AcpContentTests.MissingProviderOrModelNeverAdvertises",
    "T143": "AcpContentTests.MediaWhitelistAndModelModalitiesAreBothRequired",
    "T144": "AcpContentTests.AllFourRasterMediaTypesAreRecognizedAndTheExactRouteIsResolved",
    # ⚠️ §434 `DecodeImage` 与本片 `SupportsAcpImagePrompts` 共用同一份
    # `RasterMediaTypes` 白名单 ⇒ M6 改成员会真实连带打红这一条。
    "T147": "AcpPromptAdmissionTests.OnlyTheFourRasterMimeTypesPassTheWhitelist",
}
BY_FULL = {"Dsh.Acp.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

CATCH_BLOCK = (
    "        catch (Exception)\n"
    "        {\n"
    "            // 上游 `catch { return false }`：目录查询失败一律当作「不能广告」。\n"
    "            return false;\n"
    "        }"
)
CATCH_TRUE = (
    "        catch (Exception)\n"
    "        {\n"
    "            // 上游 `catch { return false }`：目录查询失败一律当作「不能广告」。\n"
    "            return true;\n"
    "        }"
)

MODALITY_CHECK = (
    "            return info is not null\n"
    "                && ModelModalities.Contains(info.InputModalities, ModelModality.Image);"
)
# ⚠️ 首版直接 `return info.InputModalities is not null` 触发 CS8602：
# 删掉 `info is not null` 门后编译器不再证明 info 非空。按 §432 同款
# 保留那道与被测分支无关的门，只放开模态判定。
MODALITY_SHAPE = "            return info is not null && info.InputModalities is not null;"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "content", "            || !facts.StoreMounted\n", "", {'T141'}),
    ("M2", "content", "            || !facts.LlmMounted\n", "", {'T141'}),
    ("M3", "content", "            || provider is null\n", "", {'T142'}),
    # ⚠️ `model is null)` 是条件里最后一项，删掉这行必须保留右括号。
    ("M4", "content", "            || model is null)\n", "            || false)\n", {'T142'}),
    ("M5", "content",
     "        if (!facts.StoreMediaTypes.Any(RasterMediaTypes.Contains))\n",
     "        if (!facts.StoreMediaTypes.Any(_ => true))\n",
     {'T143'}),
    # §434 与本片共用白名单 ⇒ webp 被换掉时两条判据都红，如实补进 expected、不收窄。
    ("M6", "content",
     "        \"image/webp\",\n",
     "        \"image/svg+xml\",\n",
     {'T144', 'T147'}),
    ("M7", "content",
     "                && ModelModalities.Contains(info.InputModalities, ModelModality.Image);\n",
     "                && ModelModalities.Contains(info.InputModalities, ModelModality.Text);\n",
     {'T143'}),
    ("M8", "content", CATCH_BLOCK, CATCH_TRUE, {'T143'}),
    ("M9", "content",
     "            var info = facts.ResolveModelInfo(provider, model);\n",
     "            var info = facts.ResolveModelInfo(\"wrong\", model);\n",
     {'T144'}),
    ("M10", "content", MODALITY_CHECK, MODALITY_SHAPE, {'T143'}),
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
                (RAWS / f"mut433_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut433_{label}_timeout1.log").write_text(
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
        and "Total: 66" in restore_output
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
