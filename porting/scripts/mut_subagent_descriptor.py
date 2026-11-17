"""§449 定向变异：子代理描述符（subagent/src/descriptor.ts 的三个函数）。

只改 src/Dsh.AgentLoop/SubagentDescriptors.cs，只跑 Dsh.AgentLoop.Tests.exe。
M1 打「版本不符 ⇒ null」的分流、M2 打 version 类型校验、M3 打 mode 字面量、
M4 打未知字段拒绝、M5 打 one-shot 的 label 可缺席、M6 打 continuable 的 label 必填、
M7 打 toolFilter 两侧必须给一侧、M8 打 fold 只看第一条、M9 打 snapshot 的脱钩深拷贝。

⚠️ 本片脚本跑 Dsh.AgentLoop.Tests 工程（与 §447 共用），必须串行。
⚠️ 本片不做进变异表的分支：subagent 服务本体、catalog.ts、structured.ts。

用法：python porting/scripts/mut_subagent_descriptor.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "descriptor": REPO / "src/Dsh.AgentLoop/SubagentDescriptors.cs",
}
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T219": "SubagentDescriptorTests.OmitsAbsentFieldsRecoversACompletePayloadAndRejectsUnsupportedVersions",
    "T220": "SubagentDescriptorTests.RejectsAMalformedPayloadWithTheExactMessage",
    "T221": "SubagentDescriptorTests.FoldsOnlyTheFirstDescriptorEvent",
}
BY_FULL = {"Dsh.AgentLoop.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.AgentLoop\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

# ── 版本不符 ⇒ null（不是抛）───────────────────────────────────────────────
VERSION_SPLIT = (
    "        if (versionNumber != Version)\n"
    "        {\n"
    "            return null;\n"
    "        }\n"
)
# 版本不符也当异常 ⇒ T219 那条「version 4 ⇒ null」红。
VERSION_SPLIT_OFF = (
    "        if (versionNumber != Version)\n"
    "        {\n"
    "            throw new SubagentDescriptorException(\n"
    "                \"persisted subagent descriptor version is not supported\");\n"
    "        }\n"
)

# ── version 类型校验 ────────────────────────────────────────────────────────
VERSION_TYPE = (
    "        if (version is not JsonValue versionValue || !versionValue.TryGetValue<double>(out var versionNumber))\n"
    "        {\n"
    "            throw new SubagentDescriptorException(\n"
    "                \"persisted subagent descriptor version must be a number\");\n"
    "        }\n"
)
# 只判 null ⇒ 字符串版本漏过。
VERSION_TYPE_OFF = (
    "        if (version is null)\n"
    "        {\n"
    "            throw new SubagentDescriptorException(\n"
    "                \"persisted subagent descriptor version must be a number\");\n"
    "        }\n"
    "        var versionNumber = version?.GetValue<double>() ?? 0;\n"
)

# ── mode 字面量 ─────────────────────────────────────────────────────────────
MODE_LITERAL = (
    "        if (mode is JsonValue modeValue && modeValue.TryGetValue<string>(out var modeText))\n"
    "        {\n"
    "            if (string.Equals(modeText, \"one-shot\", StringComparison.Ordinal))\n"
    "            {\n"
    "                return SubagentDescriptorMode.OneShot;\n"
    "            }\n"
    "\n"
    "            if (string.Equals(modeText, \"continuable\", StringComparison.Ordinal))\n"
    "            {\n"
    "                return SubagentDescriptorMode.Continuable;\n"
    "            }\n"
    "        }\n"
)
# 任意字符串都当 one-shot ⇒ mode 校验那两档红。
MODE_LITERAL_OFF = (
    "        if (mode is JsonValue modeValue && modeValue.TryGetValue<string>(out var modeText))\n"
    "        {\n"
    "            if (string.Equals(modeText, \"one-shot\", StringComparison.Ordinal))\n"
    "            {\n"
    "                return SubagentDescriptorMode.OneShot;\n"
    "            }\n"
    "\n"
    "            return SubagentDescriptorMode.Continuable;\n"
    "        }\n"
)

# ── 未知字段拒绝 ────────────────────────────────────────────────────────────
KNOWN_KEYS = (
    "        foreach (var pair in record)\n"
    "        {\n"
    "            if (!keys.Contains(pair.Key))\n"
    "            {\n"
    "                throw new SubagentDescriptorException(\n"
    "                    $\"persisted subagent descriptor {path} has unknown field \\\"{pair.Key}\\\"\");\n"
    "            }\n"
    "        }\n"
)
# 不拒未知字段 ⇒ T220 的 extra 那档红。
KNOWN_KEYS_OFF = (
    "        foreach (var pair in record)\n"
    "        {\n"
    "            if (!keys.Contains(pair.Key) && pair.Key.Length == 0)\n"
    "            {\n"
    "                throw new SubagentDescriptorException(\n"
    "                    $\"persisted subagent descriptor {path} has unknown field \\\"{pair.Key}\\\"\");\n"
    "            }\n"
    "        }\n"
)

# ── continuable 的 label 必填 ───────────────────────────────────────────────
LABEL_REQUIRED = (
    "        var label = record[\"label\"];\n"
    "        if (label is not JsonValue labelValue || !labelValue.TryGetValue<string>(out var labelText))\n"
    "        {\n"
    "            throw new SubagentDescriptorException(\n"
    "                \"persisted subagent descriptor label must be a string\");\n"
    "        }\n"
)
# label 可缺席 ⇒ T220 那条红。
LABEL_REQUIRED_OFF = (
    "        var label = record[\"label\"];\n"
    "        var labelText = label is JsonValue lv && lv.TryGetValue<string>(out var lt) ? lt : string.Empty;\n"
)

# ── toolFilter 两侧必须给一侧 ───────────────────────────────────────────────
FILTER_SIDE = (
    "        if (allow is null && deny is null)\n"
    "        {\n"
    "            throw new SubagentDescriptorException(\n"
    "                \"persisted subagent descriptor toolFilter must declare allow and/or deny\");\n"
    "        }\n"
)
# 两侧都缺席也放行 ⇒ T220 的 `toolFilter:{}` 那档红。
FILTER_SIDE_OFF = (
    "        if (allow is null && deny is null && false)\n"
    "        {\n"
    "            throw new SubagentDescriptorException(\n"
    "                \"persisted subagent descriptor toolFilter must declare allow and/or deny\");\n"
    "        }\n"
)

# ── fold 只看第一条 ─────────────────────────────────────────────────────────
FIRST_ONLY = (
    "                payload = unknown.Data as JsonNode;\n"
    "                break;\n"
)
# 不 break ⇒ 取最后一条，T221 红。
FIRST_ONLY_OFF = (
    "                payload = unknown.Data as JsonNode;\n"
)

# ── snapshot 的脱钩深拷贝 ──────────────────────────────────────────────────
SNAPSHOT_FILTER = (
    "            ToolFilter = input.ToolFilter is null\n"
    "                ? null\n"
    "                : new ToolRestriction(input.ToolFilter.Allow, input.ToolFilter.Deny),\n"
)
# 直接共享引用 ⇒ T219 的 Assert.NotSame 红。
SNAPSHOT_FILTER_OFF = "            ToolFilter = input.ToolFilter,\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # 版本分流：T219 的 version 4 ⇒ null 红。
    ("M1", "descriptor", VERSION_SPLIT, VERSION_SPLIT_OFF, {"T219"}),
    # version 类型：T220 的字符串版本红。
    ("M2", "descriptor", VERSION_TYPE, VERSION_TYPE_OFF, {"T220"}),
    # mode 字面量：T220 的 invalid mode 红。
    ("M3", "descriptor", MODE_LITERAL, MODE_LITERAL_OFF, {"T220"}),
    # 未知字段：T220 的 extra 红。
    ("M4", "descriptor", KNOWN_KEYS, KNOWN_KEYS_OFF, {"T220"}),
    # label 必填：T220 的 continuable 缺 label 红。
    ("M5", "descriptor", LABEL_REQUIRED, LABEL_REQUIRED_OFF, {"T220"}),
    # toolFilter 两侧：T220 的 `{}` 红。
    ("M6", "descriptor", FILTER_SIDE, FILTER_SIDE_OFF, {"T220"}),
    # fold 只看第一条：T221 红。
    ("M7", "descriptor", FIRST_ONLY, FIRST_ONLY_OFF, {"T221"}),
    # snapshot 脱钩：T219 的 NotSame 红。
    ("M8", "descriptor", SNAPSHOT_FILTER, SNAPSHOT_FILTER_OFF, {"T219"}),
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
            encoding="utf-8", errors="replace", timeout=180,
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
                (RAWS / f"mut449_{label}.log").write_text(output, encoding="utf-8")
                run_code_2, output_2 = run_all()
                if run_code == -1 or run_code_2 == -1:
                    (RAWS / f"mut449_{label}_timeout1.log").write_text(
                        output + "\n=== SECOND RUN ===\n" + output_2, encoding="utf-8")
                    run_code, output = run_all()
                    run_code_2, output_2 = run_all()
                # ⚠️ 取两次运行的**交集**：本工程有已登记的偶发红
                # （AgentInitiatorTests 那条），交集能把它滤掉。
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
        and "Total: 555" in restore_output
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
