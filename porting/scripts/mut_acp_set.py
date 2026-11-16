"""§438 定向变异：model-control.ts 的 set() 变更面与 serialize。

只改 src/Dsh.Acp/AcpModelControl.cs，只跑 Dsh.Acp.Tests.exe。
M1/M2 打值类型与缺席路由门、M3/M4 打未知 model/config id 的逐字消息、
M5/M6 打 choices 查表与 model 切换、M7/M8/M9/M10 打 effort 校验与 provider
默认恢复、M11/M12 打串行链的拒绝恢复与接收顺序。

⚠️ 与 mut_acp_model.py 共用同一生产文件，必须串行运行（不得并行）。
⚠️ 本片不做进变异表的分支：可选 signal、pinTurn/releaseTurn/install 仍未落。

用法：python porting/scripts/mut_acp_set.py [--check|--only M1]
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
    "T165": "AcpModelSetTests.RejectsNonSelectValuesAndAnAbsentRouteBeforeMutation",
    "T166": "AcpModelSetTests.RejectsUnknownModelAndConfigIdsWithoutMutating",
    "T167": "AcpModelSetTests.RejectsUnadvertisedEffortsAndAcceptsLaterValidChanges",
    "T168": "AcpModelSetTests.RestoresTheProviderOwnedReasoningDefault",
    "T169": "AcpModelSetTests.SerializesInReceiveOrderAndNeverWedgesAfterRejection",
}
BY_FULL = {"Dsh.Acp.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Acp\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

VALUE_MESSAGE = (
    "            throw new AcpModelConfigException($\"{configId} requires a select value\");\n"
)
VALUE_MESSAGE_WRONG = (
    "            throw new AcpModelConfigException(\"requires a select value\");\n"
)

ABSENT_MESSAGE = (
    "            throw new AcpModelConfigException(\"this session has no model selection\");\n"
)
ABSENT_MESSAGE_WRONG = (
    "            throw new AcpModelConfigException(\"no selection\");\n"
)

UNKNOWN_MODEL = (
    "                throw new AcpModelConfigException($\"unknown model option: {text}\");\n"
)
UNKNOWN_MODEL_WRONG = (
    "                throw new AcpModelConfigException(\"unknown model option\");\n"
)

UNKNOWN_ID = (
    "            throw new AcpModelConfigException($\"unknown session config option: {configId}\");\n"
)
UNKNOWN_ID_WRONG = (
    "            throw new AcpModelConfigException(\"unknown session config option\");\n"
)

# ⚠️ 首版只翻转 if 行触发 CS8604（反向门下 out var selected 可能为 null，
# 警告即错误）。整段锚定并显式标注，才把「查表门反向」变成可编译的后果。
CHOICES_GATE = (
    "            if (!state.Choices.TryGetValue(text, out var selected))\n"
    "            {\n"
    "                throw new AcpModelConfigException($\"unknown model option: {text}\");\n"
    "            }\n"
    "\n"
    "            await ResolveSelectionAsync(selected);\n"
    "            _selected = selected;\n"
)
CHOICES_GATE_INVERTED = (
    "            if (state.Choices.TryGetValue(text, out var selected))\n"
    "            {\n"
    "                throw new AcpModelConfigException($\"unknown model option: {text}\");\n"
    "            }\n"
    "\n"
    "            await ResolveSelectionAsync(selected!);\n"
    "            _selected = selected!;\n"
)

MODEL_COMMIT = (
    "            await ResolveSelectionAsync(selected);\n"
    "            _selected = selected;\n"
)
MODEL_COMMIT_SKIPPED = "            await ResolveSelectionAsync(selected);\n"

PROVIDER_DEFAULT = (
    "            var providerDefault = text.Length == 0 && reasoning?.DefaultEffort is null;\n"
)
PROVIDER_DEFAULT_INVERTED = (
    "            var providerDefault = text.Length == 0 && reasoning?.DefaultEffort is not null;\n"
)

EFFORT_MESSAGE = (
    "                    $\"unknown reasoning effort for {current.Provider}/{current.Model}: {text}\");\n"
)
EFFORT_MESSAGE_WRONG = (
    "                    \"unknown reasoning effort\");\n"
)

EFFORT_ASSIGN = (
    "                ReasoningEffort = providerDefault ? null : new ReasoningEffortId(text),\n"
)
EFFORT_ASSIGN_DROPPED = "                ReasoningEffort = null,\n"

# ⚠️ 首版只锚到 `Model = current.Model,` 就把尾部的对象初始化式留下了
# ⇒ BUILD-FAIL。整段锚定才能安全换成「不提交 resolved 选择」。
SELECTION_COMMIT = (
    "            _selected = await ResolveSelectionAsync(new ModelSelection\n"
    "            {\n"
    "                Provider = current.Provider,\n"
    "                Model = current.Model,\n"
    "                ReasoningEffort = providerDefault ? null : new ReasoningEffortId(text),\n"
    "            });\n"
)
SELECTION_COMMIT_SKIPPED = "            _selected = current;\n"

TAIL_RECOVERY = (
    "        _tail = result.ContinueWith(\n"
    "            _ => { },\n"
    "            CancellationToken.None,\n"
    "            TaskContinuationOptions.ExecuteSynchronously,\n"
    "            TaskScheduler.Default);\n"
)
# ⚠️ 首版换成 `_tail = result;` 在 C# 里**没有落差**：ContinueWith 对
# faulted 前驱仍会执行，队列不会楔住。改成「每个操作都不排在前一个之后」，
# 才真正打掉「按接收顺序串行」这条后果。
TAIL_NO_RECOVERY = "        _tail = Task.CompletedTask;\n"

SET_SERIALIZED = (
    "    public ValueTask<IReadOnlyList<AcpConfigOption>> SetAsync(string configId, object? value) =>\n"
    "        new(Serialize(() => SetCoreAsync(configId, value)));\n"
)
SET_UNSERIALIZED = (
    "    public ValueTask<IReadOnlyList<AcpConfigOption>> SetAsync(string configId, object? value) =>\n"
    "        new(SetCoreAsync(configId, value));\n"
)

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "model", VALUE_MESSAGE, VALUE_MESSAGE_WRONG, {'T165'}),
    ("M2", "model", ABSENT_MESSAGE, ABSENT_MESSAGE_WRONG, {'T165'}),
    ("M3", "model", UNKNOWN_MODEL, UNKNOWN_MODEL_WRONG, {'T166'}),
    ("M4", "model", UNKNOWN_ID, UNKNOWN_ID_WRONG, {'T166'}),
    # 取反查表门 / 跳过 model 提交：两个判据的正对照都经过它，真实连带两格。
    ("M5", "model", CHOICES_GATE, CHOICES_GATE_INVERTED, {'T165', 'T166', 'T169'}),
    ("M6", "model", MODEL_COMMIT, MODEL_COMMIT_SKIPPED, {'T165', 'T166', 'T169'}),
    # provider 默认档门反向 / 丢掉 effort：T167 与 T168 都依赖它。
    ("M7", "model", PROVIDER_DEFAULT, PROVIDER_DEFAULT_INVERTED, {'T167', 'T168'}),
    ("M8", "model", EFFORT_MESSAGE, EFFORT_MESSAGE_WRONG, {'T167'}),
    ("M9", "model", EFFORT_ASSIGN, EFFORT_ASSIGN_DROPPED, {'T167', 'T168', 'T169'}),
    ("M10", "model", SELECTION_COMMIT, SELECTION_COMMIT_SKIPPED, {'T167', 'T168', 'T169'}),
    ("M11", "model", TAIL_RECOVERY, TAIL_NO_RECOVERY, {'T169'}),
    ("M12", "model", SET_SERIALIZED, SET_UNSERIALIZED, {'T169'}),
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
                (RAWS / f"mut438_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut438_{label}_timeout1.log").write_text(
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
        and "Total: 54" in restore_output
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
