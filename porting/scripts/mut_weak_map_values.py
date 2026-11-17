"""§454 定向变异：弱键强值表（util/values 的 WeakMapWithValues）。

只改 src/Dsh.Infra/WeakMapWithValues.cs，只跑 Dsh.Infra.Tests.exe。
M1 打「同一个值短路」（去掉就不重排、但仍只一条？见实测）、M2 打「替换时清旧值」
M3 打 delete 清值、M4 打 delete 的 false 分支、M5 打 clear 的换表、M6 打 Values 活引用。

⚠️ 本片脚本与 §450–§453 共用 Dsh.Infra.Tests 工程，必须串行。
⚠️ 本片不做进变异表的分支：util/values 的 partial-json.ts（666 行、未移植）、
index.ts 的其余纯函数（无直接判据）。

用法：python porting/scripts/mut_weak_map_values.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "weakmap": REPO / "src/Dsh.Infra/WeakMapWithValues.cs",
}
PROJECT = REPO / "test/Dsh.Infra.Tests/Dsh.Infra.Tests.csproj"
EXE = REPO / "test/Dsh.Infra.Tests/bin/Debug/net11.0/Dsh.Infra.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T273": "WeakMapWithValuesTests.LooksUpWeakKeysWhileIteratingStronglyRetainedValuesInInsertionOrder",
    "T274": "WeakMapWithValuesTests.KeepsAnIdenticalAssociationAndReplacesItsPriorRetainedValue",
    "T275": "WeakMapWithValuesTests.DeletesOneAssociationAndClearsEveryLookupAndRetainedValue",
}
BY_FULL = {"Dsh.Infra.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Infra\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

UNSTABLE: set[str] = set()

# ⚠️ 「同一个值短路」这一门**不可观测**：C# 的 `HashSet<T>.Add` 对已在集合里的
# 元素是**空操作**，而 `Remove` 之后再加同一条在只有一条时迭代结果仍相同 ⇒
# 短路与不短路产出的可观察状态一致。按 §198 删掉该条变异并记账。
# （上游那条 `keeps an identical association` 判据在 JS 里是必要的，
# 因为 JS 的 `Set.delete`+`Set.add` 会**把元素挪到末尾**；C# 的 HashSet 不会。）

# ── 替换时清旧值 ───────────────────────────────────────────────────────────
REMOVE_PREVIOUS = "            _valueSet.Remove(previous!);\n"
# 不删旧值 ⇒ T274 的「集合里只剩 replacement」红。
REMOVE_PREVIOUS_OFF = "            // 旧值不清\n"

# ── delete 清值 ────────────────────────────────────────────────────────────
DELETE_VALUE = "        _valueSet.Remove((TValue)valueBoxed!);\n"
# 只删键、不删值 ⇒ T275 的 `["second"]` 红。
DELETE_VALUE_OFF = "        // 值不清\n"

# ── delete 的 false 分支 ──────────────────────────────────────────────────
DELETE_MISS = (
    "        if (!_keys.TryGetValue(key, out var valueBoxed))\n"
    "        {\n"
    "            return false;\n"
    "        }\n"
)
# 不知道就返回 true ⇒ T275 的 `Assert.False(values.Delete(new object()))` 红。
DELETE_MISS_OFF = (
    "        if (!_keys.TryGetValue(key, out var valueBoxed))\n"
    "        {\n"
    "            return true;\n"
    "        }\n"
)

# ── clear 的换表 ──────────────────────────────────────────────────────────
CLEAR_REPLACE = "        _keys = new ConditionalWeakTable<TKey, object?>();\n"
# 不换表 ⇒ 旧的键关联还在 ⇒ T275 的 `Get(secondKey)` 仍非 null。
CLEAR_REPLACE_OFF = "        // 键表不换\n"

# ── Values 活引用 ─────────────────────────────────────────────────────────
VALUES_LIVE = "    public IReadOnlySet<TValue> Values => _valueSet;\n"
# 返回快照 ⇒ 后续 set 不在 `Values` 里出现（T273 红）。
VALUES_LIVE_OFF = "    public IReadOnlySet<TValue> Values => new HashSet<TValue>(_valueSet);\n"

# (label, file_key, anchor, replacement, expected)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # 替换不清旧值：T274 红。
    ("M2", "weakmap", REMOVE_PREVIOUS, REMOVE_PREVIOUS_OFF, {"T274"}),
    # delete 不清值：T275 红。
    ("M3", "weakmap", DELETE_VALUE, DELETE_VALUE_OFF, {"T275"}),
    # delete 的 false 分支：T275 红。
    ("M4", "weakmap", DELETE_MISS, DELETE_MISS_OFF, {"T275"}),
    # clear 不换表：T275 红。
    ("M5", "weakmap", CLEAR_REPLACE, CLEAR_REPLACE_OFF, {"T275"}),
    # Values 返回快照：T273 红。
    ("M6", "weakmap", VALUES_LIVE, VALUES_LIVE_OFF, {"T273"}),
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
                (RAWS / f"mut454_{label}.log").write_text(output, encoding="utf-8")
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
        and "Total: 81" in restore_output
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
