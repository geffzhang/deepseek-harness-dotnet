r"""§646 定向变异：证明 repeat-tool-reminder 的判据都能红。

只改 `src/Dsh.Guard.RepeatToolReminder/RepeatToolReminder.cs`。五条变异：

M1 空 thresholds 不再 fail-loud（静默回退）⇒ config 判据必须红。
M2 exclude 忽略（通配符谓词失效）⇒ 透明性判据必须红。
M3 链永不推进（计数恒 1）⇒ 分级/透明/键序/fold 一族必须红（共同前提被打掉的真影响面）。
M4 fold 丢掉 block 支的 additionalContexts ⇒ fold 判据必须红。
M5 pre-step 不删链（用户插话重置失效）⇒ 重置判据必须红。

⚠️ 诊断本体的真 agent-loop 集成判据（接线层）按 roadmap §645 缩进留给下一片；
    本脚本的判据走事件层（手工驱动两条瀑布），见判据文件的类文档。

用法：python porting/scripts/mut_repeat_tool_reminder.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mut_support import (  # noqa: E402
    assert_tag_table_matches,
    baseline_ok as check_baseline,
    build_source_only,
    count_test_methods,
    install_output,
    locate_output,
)

REPO = Path(__file__).resolve().parents[2]

SOURCES = {"guard": REPO / "src/Dsh.Guard.RepeatToolReminder/RepeatToolReminder.cs"}
SOURCE_PROJECT = REPO / "src/Dsh.Guard.RepeatToolReminder/Dsh.Guard.RepeatToolReminder.csproj"
EXE = REPO / "test/Dsh.Guard.RepeatToolReminder.Tests/bin/Debug/net11.0/Dsh.Guard.RepeatToolReminder.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Guard.RepeatToolReminder.Tests/bin/Debug/net11.0"

TEST_FILES = [
    REPO / "test/Dsh.Guard.RepeatToolReminder.Tests/RepeatToolReminderTests.cs",
    REPO / "test/Dsh.Guard.RepeatToolReminder.Tests/RepeatToolReminderIntegrationTests.cs",
]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Guard\.RepeatToolReminder\.Tests\.RepeatToolReminder(?:Integration)?Tests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

METHOD_PATTERN = (
    r"\[(?:Fact|Theory)[^\]]*\]\s*\n(?:\s*\[[^\]]*\]\s*\n)*\s*"
    r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\("
)

TAGS = {
    "TheHostResolvesTheDeclarationFromAnExplicitlyRegisteredTable": "T2113",
    "RemindsGentlyAtTheFirstDefaultThresholdAndInDetailAtTheSecond": "T2114",
    "ACustomFirstThresholdKeepsTheGentleThenDetailedEscalation": "T2115",
    "ADifferentTrackedCallResetsTheChain": "T2116",
    "UntrackedCallsAreTransparentNeitherCountingNorResetting": "T2117",
    "ChainsAreKeptPerAgent": "T2118",
    "ACallWithoutAnAgentDoesNotParticipate": "T2119",
    "ArgumentObjectsThatDifferOnlyInKeyOrderCanonicalizeIdentically": "T2120",
    "PreviewCapsTheQuotedArgumentsButNotTheChainKey": "T2121",
    "FoldsTheReminderOntoABlockedDownstream": "T2122",
    "PreStepResetsTheChainOnAUserInterjection": "T2123",
    "PreStepLeavesTheChainAloneWhenNoUserMessageArrived": "T2124",
    "AnEmptyThresholdListFailsLoudAtLoad": "T2125",
    "AThresholdBelowTwoFailsLoudAtLoad": "T2126",
    "DuplicateThresholdsFailLoudAtLoad": "T2127",
    "APreviewCapBelowOneFailsLoudAtLoad": "T2128",
    "ANonPluginConfigTypeFailsLoudAtLoad": "T2129",
    "ARealAgentLoopInjectsTheReminderIntoTheNextRequest": "T2130",
    "TheReminderCarriesItsOwnSourceSoItNeverLooksLikeAUserPrompt": "T2131",
}

# ── M1：空 thresholds 静默回退 ──────────────────────────────────────────────
# 上游契约：misconfiguration fails loud。静默回退会让"配置写错"装出一个
# 永远不响的空壳——用户以为有防护，实际上一条提醒都不会发。
EMPTY = """        if (values.Count == 0)
        {
            throw new ArgumentException($"{PluginName}: `thresholds` must not be empty");
        }"""
EMPTY_OFF = """        if (values.Count == 0)
        {
            // 变异 M1：静默回退（不再 fail-loud）。
            return [];
        }"""

# ── M2：exclude 忽略 ────────────────────────────────────────────────────────
# exclude 是"透明的调用"——既不计数也不重置。谓词失效 ⇒ 该被排除的调用
# 会进链，链被它打断（count 归 1），真正的循环反而不响了。
EXCLUDE = """        return !exclude.Any(pattern => pattern.IsMatch(toolName));"""
EXCLUDE_OFF = """        // 变异 M2：exclude 失效（所有被跟踪名都进链）。
        return true;"""

# ── M3：链永不推进 ──────────────────────────────────────────────────────────
# 计数是整条观察链的共同前提。打掉它，凡是断言"到阈值会响"的判据全红——
# 那是真实影响面，不是观察面过宽（§628/§629 的判别法）。
ADVANCE = """        chain.Count = chain.Key == key ? chain.Count + 1 : 1;"""
ADVANCE_OFF = """        // 变异 M3：链永不推进（计数恒 1）。
        chain.Count = 1;"""

# ── M4：block 支的 fold 丢上下文 ────────────────────────────────────────────
# 上游注释：a blocked call still gets the nudge。丢掉之后"反复砸一个被拒
# 调用"的循环恰好收不到打破它的提醒。
FOLD_BLOCK = """            PostToolDecision.Block block => block with
            {
                AdditionalContexts = Prepend(reminder, block.AdditionalContexts),
            },"""
FOLD_BLOCK_OFF = """            PostToolDecision.Block block => block,"""

# ── M5：pre-step 不删链 ─────────────────────────────────────────────────────
# 用户插话改变上下文；跨过它的重复不是循环。重置失效 ⇒ 跨插话的重复
# 被误判成循环，提醒在错误的时机出现。
RESET = """            chains.Remove(payload.Agent);"""
RESET_OFF = """            // 变异 M5：重置失效（插话不再删链）。
            _ = payload;"""

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "guard", EMPTY, EMPTY_OFF, {"T2125"}),
    ("M2", "guard", EXCLUDE, EXCLUDE_OFF, {"T2117"}),
    # ⚠️ M3 打红一大族（7 条）是「计数」这个共同前提被破坏后的真实影响面；
    #    用 stub 的 config 校验三条（T2125-T2129）不受影响 ⇒ 观察面分层正常。
    # ⚠️ T2113（宿主注册）也断言第三次温和——它与分级判据共用「链推进」这个前提，
    #    打掉前提它必然红：真实影响面，照实写全。
    ("M3", "guard", ADVANCE, ADVANCE_OFF,
     {"T2113", "T2114", "T2115", "T2117", "T2120", "T2121", "T2122", "T2124",
      "T2130", "T2131"}),
    ("M4", "guard", FOLD_BLOCK, FOLD_BLOCK_OFF, {"T2122"}),
    ("M5", "guard", RESET, RESET_OFF, {"T2123"}),
]


def build() -> tuple[int, str]:
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Guard.RepeatToolReminder"), TEST_OUTPUT)
    except (FileNotFoundError, RuntimeError) as error:
        return 1, f"{output}\nINSTALL FAILED: {error}"
    return 0, output


def wait_writable(path: Path, attempts: int = 40) -> None:
    for _ in range(attempts):
        try:
            with path.open("ab"):
                pass
            return
        except PermissionError:
            time.sleep(0.25)
    raise TimeoutError(f"{path} stayed locked")


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=60,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    if proc.returncode != 0 and "Total:" not in (proc.stdout + proc.stderr):
        return -2, proc.stdout + proc.stderr + f"\nCRASH rc={proc.returncode}\n"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    tags: set[str] = set()
    for method in FAIL_RE.findall(output):
        short = method.rsplit(".", 1)[-1]
        if short in TAGS:
            tags.add(TAGS[short])
    return tags


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    payload = raw.encode("utf-8")
    last: Exception | None = None
    for attempt in range(12):
        try:
            path.write_bytes(payload)
            return
        except PermissionError as error:
            last = error
            time.sleep(0.25 * (attempt + 1))
    raise last if last is not None else RuntimeError("write failed")


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = assert_tag_table_matches(TAGS, TEST_FILES, method_pattern=METHOD_PATTERN)
    if problems:
        for problem in problems:
            print("TAGS:", problem)
        return 2

    only = None
    if len(sys.argv) > 2 and sys.argv[1] == "--only":
        only = sys.argv[2]
    check = "--check" in sys.argv

    anchor_problems = 0
    for label, key, anchor, _replacement, _expected in MUTATIONS:
        if only is not None and label != only:
            continue
        count = originals[key].count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
            anchor_problems += 1
    if anchor_problems:
        print(f"ANCHOR CHECK problems={anchor_problems}")
        return 2
    if check:
        print("ANCHOR CHECK ok")
        return 0

    build_code, build_out = build()
    if build_code != 0:
        print(f"BASELINE BUILD-FAIL\n{build_out[-2000:]}")
        return 3
    base_code, base_out = run_all()
    base_ok, base_problems = check_baseline([base_out], EXPECTED_TEST_COUNT, label="baseline")
    for problem in base_problems:
        print(f"BASELINE {problem}")
    if base_code != 0 or not base_ok:
        print(f"BASELINE FAILED rc={base_code} expected={EXPECTED_TEST_COUNT}")
        print(base_out[-2000:])
        return 3
    print(f"BASELINE ok expected={EXPECTED_TEST_COUNT}")

    total_failures = 0
    for label, key, anchor, replacement, expected in MUTATIONS:
        if only is not None and label != only:
            continue

        path = SOURCES[key]
        mutated = originals[key].replace(anchor, replacement)
        assert mutated != originals[key], f"{label}: replacement was a no-op"

        print(f"-- {label} --")
        try:
            wait_writable(path)
            write(path, mutated)

            rc, output = build()
            if rc != 0:
                print(f"{label}: BUILD FAILED (rc={rc})")
                print(output[-4000:])
                total_failures += 1
                continue

            rc, output = run_all()
            if rc != 0:
                print(f"{label}: RUN FAILED (rc={rc})")
                print(output[-4000:])
                total_failures += 1
                continue

            observed = reds(output)
            verdict = "ok" if observed == expected else "MISMATCH"
            print(f"{label}: red={sorted(observed)} expected={sorted(expected)} {verdict}")
            if observed != expected:
                missing = expected - observed
                extra = observed - expected
                if missing:
                    print(f"  missing (判据没抓住这个变异): {sorted(missing)}")
                if extra:
                    print(f"  extra (影响面比预期大): {sorted(extra)}")
                print(output[-4000:])
                total_failures += 1
        finally:
            wait_writable(path)
            write(path, originals[key])

    rc, output = build()
    if rc != 0:
        print("RESTORE BUILD FAILED")
        print(output[-4000:])
        return 4

    print(f"MUTATION DONE problems={total_failures}")
    return 0 if total_failures == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
