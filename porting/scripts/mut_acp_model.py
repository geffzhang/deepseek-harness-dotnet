"""§437 定向变异：model-control.ts 的静态配置投影。

只改 src/Dsh.Acp/AcpModelControl.cs，只跑 Dsh.Acp.Tests.exe。
M1 打 snapshot 脱钩、M2/M3/M4 打 wire 字面量与 JSON.stringify 等价物、
M5/M6/M7 打目录分组与未列出路由合成、M8/M9/M10/M11 打 reasoning 投影与
resolveSelection 字段裁剪、M12 打首次/后续解析失败的兜底。

⚠️ 不做进变异表的分支：上游 groups.filter 的空组过滤在本片判据里**没有落差**
（合成当前路由总让至少一组非空），按 §198 不造无牙齿的变异；
set() 变更面、pinTurn/releaseTurn/install 属后续片，不入表。

用法：python porting/scripts/mut_acp_model.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "model": REPO / "src/Dsh.Acp/AcpModelControl.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T160": "AcpModelControlTests.AnAbsentRouteProjectsNoOptionsAndDoesNotTouchTheCatalog",
    "T161": "AcpModelControlTests.SynthesizesAnUnlistedRouteAndExposesReasoningDescriptions",
    "T162": "AcpModelControlTests.KeepsTheSelectedRouteWhenItsProviderCatalogIsUnavailable",
    "T163": "AcpModelControlTests.ExposesProviderDefaultAndDropsNonSelectionCallConfigFields",
    "T164": "AcpModelControlTests.AFirstResolutionFailureThrowsButALaterOneFallsBackToTheRoute",
    # ⚠️ §438 起本脚本与 mut_acp_set.py 共用 AcpModelControl.cs：
    # M8（provider default 展示名）与 M11（丢弃 resolved effort）真实连带
    # 打红 §438 的三格判据。按 §198 映射进 BY_FULL 并如实补进 expected。
    "T167": "AcpModelSetTests.RejectsUnadvertisedEffortsAndAcceptsLaterValidChanges",
    "T168": "AcpModelSetTests.RestoresTheProviderOwnedReasoningDefault",
    "T169": "AcpModelSetTests.SerializesInReceiveOrderAndNeverWedgesAfterRejection",
}
BY_FULL = {"Dsh.Acp.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

SNAPSHOT_DETACHED = (
    "    public ModelSelection? Snapshot() => _selected is null ? null : _selected with { };\n"
)
SNAPSHOT_ALIAS = (
    "    public ModelSelection? Snapshot() => _selected is null ? null : _selected;\n"
)

QUOTE_ENCODER = "            value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() + \"\\\"\";\n"
QUOTE_DEFAULT = "            value, JavaScriptEncoder.Default).ToString() + \"\\\"\";\n"

MODEL_NAME = (
    "    : AcpConfigOption(\"model\", \"Model\", \"model\", \"select\", CurrentValue);\n"
)
MODEL_NAME_WRONG = (
    "    : AcpConfigOption(\"model\", \"model\", \"model\", \"select\", CurrentValue);\n"
)

REASONING_CATEGORY = (
    "        \"reasoning_effort\", \"Reasoning effort\", \"thought_level\", \"select\", CurrentValue);\n"
)
REASONING_CATEGORY_WRONG = (
    "        \"reasoning_effort\", \"Reasoning effort\", \"reasoning\", \"select\", CurrentValue);\n"
)

GROUP_NAME = (
    "            groups.Add(new AcpConfigOptionGroup(provider.Id, provider.Name, entries));\n"
)
GROUP_NAME_WRONG = (
    "            groups.Add(new AcpConfigOptionGroup(provider.Id, provider.Id, entries));\n"
)

SYNTHESIZED_ENTRY = (
    "                Options = new[] { new AcpConfigOptionValue(currentValue, resolved.Model) }\n"
    "                    .Concat(groups[index].Options)\n"
    "                    .ToArray(),\n"
)
SYNTHESIZED_ENTRY_REMOVED = "                Options = groups[index].Options,\n"

CATALOG_FALLBACK = "                models = [];\n"
CATALOG_RETHROW = "                throw;\n"

PROVIDER_DEFAULT = (
    "                        ProviderDefaultReasoningValue, \"Provider default\"));\n"
)
PROVIDER_DEFAULT_WRONG = (
    "                        ProviderDefaultReasoningValue, \"Default\"));\n"
)

EFFORT_DESCRIPTION = (
    "                        effort.Id.Value, effort.Name, effort.Description));\n"
)
EFFORT_DESCRIPTION_DROPPED = (
    "                        effort.Id.Value, effort.Name, null));\n"
)

RESOLVED_MODEL = "            Model = call.Model,\n"
INPUT_MODEL = "            Model = selection.Model,\n"

RESOLVED_EFFORT = "            ReasoningEffort = call.ReasoningEffort,\n"
NO_EFFORT = "            ReasoningEffort = null,\n"

FIRST_FAILURE_GATE = (
    "            if (!_hasResolvedState)\n"
    "            {\n"
    "                throw;\n"
    "            }\n"
    "\n"
)
# ⚠️ 首版整段删掉门触发 CS0414（_hasResolvedState 只被赋值、从未读取，
# 警告即错误）。改成把条件**反向**：字段仍被读取，首次失败不抛、
# 后续失败反而抛 —— 同一行两个方向的互补改写是最窄证据。
FIRST_FAILURE_GATE_INVERTED = (
    "            if (_hasResolvedState)\n"
    "            {\n"
    "                throw;\n"
    "            }\n"
    "\n"
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "model", SNAPSHOT_DETACHED, SNAPSHOT_ALIAS, {'T163'}),
    ("M2", "model", QUOTE_ENCODER, QUOTE_DEFAULT, {'T161'}),
    ("M3", "model", MODEL_NAME, MODEL_NAME_WRONG, {'T161'}),
    ("M4", "model", REASONING_CATEGORY, REASONING_CATEGORY_WRONG, {'T161'}),
    ("M5", "model", GROUP_NAME, GROUP_NAME_WRONG, {'T162'}),
    # 未列出路由的合成项同时是 T161 与 T162 的唯一组条目，真实连带两格。
    ("M6", "model", SYNTHESIZED_ENTRY, SYNTHESIZED_ENTRY_REMOVED, {'T161', 'T162'}),
    ("M7", "model", CATALOG_FALLBACK, CATALOG_RETHROW, {'T162'}),
    ("M8", "model", PROVIDER_DEFAULT, PROVIDER_DEFAULT_WRONG, {'T163', 'T168'}),
    ("M9", "model", EFFORT_DESCRIPTION, EFFORT_DESCRIPTION_DROPPED, {'T161'}),
    ("M10", "model", RESOLVED_MODEL, INPUT_MODEL, {'T163'}),
    ("M11", "model", RESOLVED_EFFORT, NO_EFFORT,
     {'T161', 'T167', 'T168', 'T169'}),
    ("M12", "model", FIRST_FAILURE_GATE, FIRST_FAILURE_GATE_INVERTED, {'T164'}),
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
                (RAWS / f"mut437_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut437_{label}_timeout1.log").write_text(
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
        and "Total: 72" in restore_output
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
