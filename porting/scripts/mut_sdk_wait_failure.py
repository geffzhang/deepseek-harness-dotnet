r"""§638 定向变异：证明 `session/wait` 失败表三格各自的判据都能红。

只改 `src/Dsh.Sdk/`：`SdkWaitFailureTable.cs`（写入／清除两格）与 `SdkInitializeHandler.cs`（读取格）。

六个变异，每个对准一处**真逻辑**——不是换注释、不是必然成立的性质：

M1 写入不加归属判定（按 sessionId 无差别收下）⇒ 「未被拥有」那条必须红。
M2 `atOffset` 取成"失败事件的序号"（减 1）⇒ 「终点发布期间浮现」那条必须红。
M3 清除格整个删掉（永不清理）⇒ 「已被终点表示」与「恢复」两条必须红。
M4 `wait` 不读失败表（回到 §637 的退化形态）⇒ 三条读取判据必须红。
M5 读取做成"取走即清"⇒ 「恢复」那条必须红（第二次 wait 观察不到那一步）。
M6 `Attach` 不幂等（每次造目录都新建一张表）⇒ 「一个上下文只有一张表」必须红。

用法：python porting/scripts/mut_sdk_wait_failure.py [--check|--only M1]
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

# 两个文件都要改：写入／清除在表里，读取在 handler 里。
SOURCES = {
    "ft": REPO / "src/Dsh.Sdk/SdkWaitFailureTable.cs",
    "ih": REPO / "src/Dsh.Sdk/SdkInitializeHandler.cs",
}
SOURCE_PROJECT = REPO / "src/Dsh.Sdk/Dsh.Sdk.csproj"
EXE = REPO / "test/Dsh.Sdk.Tests/bin/Debug/net11.0/Dsh.Sdk.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Sdk.Tests/bin/Debug/net11.0"

# ⚠️ 判据条数**从用例文件数出来**，不手抄（§578 的教训：手抄的数与实际的数不一致 ⇒ 基线恒假）。
TEST_FILES = [REPO / "test/Dsh.Sdk.Tests/SdkWaitFailureTests.cs"]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Sdk\.Tests\.SdkWaitFailureTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ⚠️ 不能用 `mut_support` 的缺省 pattern：它会把夹具里的 `IAgent` 成员
# （`Cancel`／`Send`／`WhenIdleAsync`…）也当成测试方法，于是标签表被要求覆盖它们。
# 这里只认 `[Fact]` 紧跟着的那个方法——与 `count_test_methods` 数的是同一批（7 条）。
METHOD_PATTERN = r"\[Fact[^\]]*\]\s*\n\s*public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\("

# 一方法一标签（`assert_tag_table_matches` 启动时逐条核对，对不上就拒绝开跑）。
TAGS = {
    "ALiveFailureWithNoDurableTerminalIsThrownByWait": "T2066",
    "WaitRethrowsTheOriginalObjectRatherThanAWrappedOne": "T2067",
    "AnErrorRepresentedByItsOwnTurnEndIsNotReThrown": "T2068",
    "AFailureEmittedDuringTerminalPublicationIsRetained": "T2069",
    "ASuccessfulTurnAfterTheThrowClearsTheFailure": "T2070",
    "AnAgentTheDirectoryDoesNotOwnCannotFailTheRootWait": "T2071",
    "TheProductionDirectoryAttachesExactlyOneFailureTablePerContext": "T2072",
}

# ── M1：归属判定 ────────────────────────────────────────────────────────────
# 上游 `if (record?.handle.agent !== agent) return` 的等价物。删掉它，
# 表会按 sessionId 无差别收下任何代理的失败 —— 包括未被本服务拥有的后代代理。
OWNERSHIP = """            if (!ReferenceEquals(OwnerOf(agent.Session.Id), agent))
            {
                return;
            }"""
OWNERSHIP_OFF = """            // 变异 M1：去掉归属判定（按 sessionId 无差别收下）。"""

# ── M2：atOffset 的取法 ────────────────────────────────────────────────────
# 上游取 `agent.session.seq`（日志长度）。取成"失败事件自身的序号"（少 1）是
# 最容易犯的那个错：正常错误回合看起来仍然对（终点序号 >= 更小的阈值 ⇒ 照样清），
# 只有「终点发布期间浮现」那格会从"保留"翻成"被清"。
#
# ⚠️ 用 `Math.Max(0, …)` 而不是裸减 1：日志长度为 0 时裸减会造出负偏移，
#    `SessionLogOffset` 的构造器会抛 —— 那会让**每一条**判据都红（"整个函数不可用"
#    的影响面），而不是本变异想钉的那一格。这是 §628 那条「变异体本身可能不合法」的同款。
OFFSET = """            var failure = new SdkWaitFailure(error, agent.Session.Seq);"""
OFFSET_OFF = """            // 变异 M2：把 atOffset 取成"失败事件的序号"。
            var failure = new SdkWaitFailure(
                error, new SessionLogOffset(Math.Max(0, agent.Session.Seq.Value - 1)));"""

# ── M3：清除格 ──────────────────────────────────────────────────────────────
# 「永不清理」的可编译等价物：把认的事件类型写错（`turn/end` → `turn/start`）。
#
# ⚠️ 不写成 `if (true) { return; }`：那会让后面的清除代码变成**不可达**，
#    而本仓 `TreatWarningsAsErrors` 把 CS0162 当错误 ⇒ 整个变异体 BUILD-FAIL。
#    那不是判据问题，是变异体自己不合法（§629 记的同一族）。
#    改成认错类型之后：`turn/end` 到达时不匹配 ⇒ 永不清除，而代码仍然可达、可编译。
CLEAR = """        if (!string.Equals(@event.Type, SessionEventTypes.TurnEnd, StringComparison.Ordinal))
        {
            return;
        }"""
CLEAR_OFF = """        // 变异 M3：认错事件类型 ⇒ 永不清理（代码仍可达，不触发 CS0162）。
        if (!string.Equals(@event.Type, SessionEventTypes.TurnStart, StringComparison.Ordinal))
        {
            return;
        }"""

# ── M4：读取格 ──────────────────────────────────────────────────────────────
# `wait` 返回前那一句 `if (rec.failure !== undefined) throw rec.failure.error`
# 整个删掉 ⇒ 回到 §637 的退化形态（静默返回 `{}`）。
READ = """                if (_sessions.PendingFailure(sessionId) is { } failure)
                {
                    throw failure;
                }"""
READ_OFF = """                // 变异 M4：不读失败表（回到 §637 的退化形态）。"""

# ── M5：清除条件里的"够新"那一半 ───────────────────────────────────────────
# `event.seq >= atOffset` 是"这条终点是失败之后提交的"这个判断。去掉它 ⇒
# 任何 `turn/end` 都清任何失败。M2 打的是**记录下来那个数**，M5 打的是**比较那一半**：
# 两者是同一个条件的两个半边，各自单独就能让「终点发布期间浮现」那格翻面。
FRESHNESS = """                if (_failures.TryGetValue(session.Id.ToString(), out var failure)
                    && @event.Seq.Value >= failure.AtOffset.Value)"""
FRESHNESS_OFF = """                // 变异 M5：去掉"够新"判断（任何 turn/end 都清）。
                if (_failures.TryGetValue(session.Id.ToString(), out var failure))"""

# ── M6：Attach 幂等 ─────────────────────────────────────────────────────────
# 复用分支改成返回一张**新的空表**（不重新 Provide、不重新订阅）：
# 第二个及之后的目录于是各读一张"永远收不到事件"的表 ——
# 一次失败写进第一张、`wait` 从第二张读 ⇒ 又变成静默丢失。
# ⚠️ 不写成"再 Provide 一次"：那可能在重名时抛，让**所有**判据一起红，
#    于是读到的不是"幂等性"这件事，而是"整个挂载可用性"。
ATTACH = """        if (ctx.Get<SdkWaitFailureTable>(ServiceName, strict: false) is { } attached)
        {
            return attached;
        }"""
ATTACH_OFF = """        // 变异 M6：不复用（每次造目录都拿一张新的空表）。
        if (ctx.Get<SdkWaitFailureTable>(ServiceName, strict: false) is not null)
        {
            return new SdkWaitFailureTable(ctx);
        }"""

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "ft", OWNERSHIP, OWNERSHIP_OFF, {"T2071"}),
    ("M2", "ft", OFFSET, OFFSET_OFF, {"T2069"}),
    ("M3", "ft", CLEAR, CLEAR_OFF, {"T2068", "T2070"}),
    ("M4", "ih", READ, READ_OFF, {"T2066", "T2067", "T2069", "T2070", "T2071"}),
    ("M5", "ft", FRESHNESS, FRESHNESS_OFF, {"T2069"}),
    # ⚠️ M6 的影响面**确实**很宽：第二个及之后的目录拿到死表 ⇒ 凡走
    #    `Handler(...)`／`ReadyAsync(...)` 建目录的判据都读不到失败。那不是观察面过宽，
    #    而是"每个上下文只有一张表"这个前提被打掉后的真实后果（§628／§629）。
    ("M6", "ft", ATTACH, ATTACH_OFF,
     {"T2066", "T2067", "T2069", "T2070", "T2071", "T2072"}),
]


def build() -> tuple[int, str]:
    """构建被变异的工程，并把产物装进测试输出目录。

    ⚠️ 两个工程的产物都要装（`Dsh.Sdk` 变了）。只装测试工程会把**旧的
    `Dsh.Sdk.dll`** 留在测试输出里 ⇒ 变异根本没生效而判据全绿（假绿制造机）。
    """
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Sdk"), TEST_OUTPUT)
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
            [str(EXE), "-class", "Dsh.Sdk.Tests.SdkWaitFailureTests"],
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

    # ⚠️ 先验锚点唯一（`--check` 只做这件事）。命中 0 处 ⇒ 锚点写错，不是"残留"。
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

    # ⚠️ 基线必须先绿：基线不绿时任何变异读数都不可信（§612 的教训）。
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

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, key, anchor, replacement, expected in MUTATIONS:
            if only is not None and label != only:
                continue

            path = SOURCES[key]
            wait_writable(path)
            write(path, originals[key].replace(anchor, replacement))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-700:]}")
                    continue

                code, text_out = run_all()
                if code in (-1, -2):
                    rows.append((label, expected, expected, "CRASH"))
                    print(f"{label} CRASH\n{text_out[-700:]}")
                    continue

                (RAWS / f"mut638_{label}.log").write_text(text_out, encoding="utf-8")
                observed = reds(text_out)
                verdict = "RED" if observed else "GREEN"
                rows.append((label, expected, observed, verdict))
                print(f"{label} {verdict} n={len(observed)} actual={sorted(observed)}")
            finally:
                for restore_key, restore_path in SOURCES.items():
                    wait_writable(restore_path)
                    write(restore_path, originals[restore_key])
    finally:
        for restore_key, restore_path in SOURCES.items():
            wait_writable(restore_path)
            write(restore_path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all()] if restore_code == 0 else [(1, "")]
    # ⚠️ 条数、条数不符、有失败三件事分开判（§578）：不手抄条数。
    restore_ok, restore_problems = check_baseline(
        [text_out for _, text_out in restore_outs],
        EXPECTED_TEST_COUNT,
        label="restore",
    )
    for problem in restore_problems:
        print(f"BASELINE {problem}")
    baseline_ok = restore_code == 0 and all(code == 0 for code, _ in restore_outs) and restore_ok
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok} expected={EXPECTED_TEST_COUNT}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = not missed and not extra
        if verdict == "RED":
            red += 1
        elif verdict == "GREEN":
            green += 1
        else:
            other += 1
        if not ok:
            all_discriminating = False
        suffix = "" if ok else f" missed={missed} extra={extra}"
        print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}{suffix}")

    print(
        f"\nSUMMARY red={red} green={green} other={other}"
        f" discriminating={all_discriminating} restore_ok={baseline_ok}"
    )
    return 0 if all_discriminating and baseline_ok and green == 0 and other == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
