r"""§639 定向变异：证明 `shutdown` 真拆卸那一格的判据都能红。

只改 `src/Dsh.Sdk/`：`SdkDisposers.cs`（排空本身）、`SdkInitializeHandler.cs`（失败分派）、
`SdkEventBridge.cs`（桥有没有登记）。

六个变异，每个对准一处**真逻辑**：

M1 排空改成正序 ⇒ 「倒序」那条必须红（正序与倒序在"都拆了"上无差别，只有顺序能分辨）。
M2 一条失败就 `break` ⇒ 「一条失败不中断其余」必须红。
M3 只清列表、不销毁句柄 ⇒ 「真的摘掉」那一族（Count／静默／不再记失败／顺序）必须红。
M4 不读排空失败（永远返回 `{}`）⇒ 三条失败分派判据必须红。
M5 单条失败也包成聚合 ⇒ 「单条抛本身」与「once 合并」两条必须红。
M6 事件桥不登记进待排空集合 ⇒ Count 与「shutdown 后不再发通知」必须红。

用法：python porting/scripts/mut_sdk_shutdown_teardown.py [--check|--only M1]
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

SOURCES = {
    "sd": REPO / "src/Dsh.Sdk/SdkDisposers.cs",
    "ih": REPO / "src/Dsh.Sdk/SdkInitializeHandler.cs",
    "ev": REPO / "src/Dsh.Sdk/SdkEventBridge.cs",
}
SOURCE_PROJECT = REPO / "src/Dsh.Sdk/Dsh.Sdk.csproj"
EXE = REPO / "test/Dsh.Sdk.Tests/bin/Debug/net11.0/Dsh.Sdk.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Sdk.Tests/bin/Debug/net11.0"

# ⚠️ 判据条数**从用例文件数出来**，不手抄（§578：手抄的数与实际的数不一致 ⇒ 基线恒假）。
TEST_FILES = [REPO / "test/Dsh.Sdk.Tests/SdkShutdownTeardownTests.cs"]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Sdk\.Tests\.SdkShutdownTeardownTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ⚠️ 不用 `mut_support` 的缺省 pattern：它会把夹具里的 `IAgent` 成员也当成测试方法
# （§638 踩过同款）。这里只认 `[Fact]` 紧跟的那个方法。
METHOD_PATTERN = r"\[Fact[^\]]*\]\s*\n\s*public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\("

TAGS = {
    "ShutdownDrainsEverySubscriptionThisLayerMounted": "T2073",
    "ShutdownSilencesTheNotificationBridges": "T2074",
    "ShutdownStopsTheFailureTableFromRecording": "T2075",
    "DrainRunsInReverseRegistrationOrder": "T2076",
    "OneFailingDisposerDoesNotStopTheRest": "T2077",
    "ASingleTeardownFailureSurfacesAsItself": "T2078",
    "MultipleTeardownFailuresAreAggregated": "T2079",
    "TeardownRunsOnceEvenWhenShutdownIsCalledTwice": "T2080",
}

# ── M1：排空顺序 ────────────────────────────────────────────────────────────
# 上游 `while (...) { this.disposers.pop()?.() }` —— pop 取尾部。改成正序后
# 每条仍然被拆，只有**顺序**变了；因此只有顺序判据能分辨这一处。
ORDER = """        for (var index = snapshot.Length - 1; index >= 0; index--)"""
ORDER_OFF = """        // 变异 M1：正序排空（上游是 pop，倒序）。
        for (var index = 0; index < snapshot.Length; index++)"""

# ── M2：一条失败不中断其余 ──────────────────────────────────────────────────
# 上游在 `while` 里逐条 `try/catch`。改成 `break` 后：第一条失败之后剩下的订阅
# 永远留在总线上——而 shutdown 已经返回，再没有路径能碰到它们。
INTERRUPT = """            catch (Exception error)
            {
                // ⚠️ 不 rethrow、不 break：剩下的订阅若不被摘掉，shutdown 之后
                //    再没有任何路径能碰到它们。
                failures.Add(error);
            }"""
INTERRUPT_OFF = """            catch (Exception)
            {
                // 变异 M2：第一条失败就跳出（剩下的订阅留在总线上）。
                break;
            }"""

# ── M3：只清列表、不销毁句柄 ────────────────────────────────────────────────
# 这是本片最容易写出来的**假实现**：`_handles.Clear()` 看起来就是"排空了"。
# 后果是 Count 变 0、但订阅一条没摘 ⇒ 通知照发、失败照记。
# ⚠️ 用 `_ = snapshot;` 而不是把它删干净：否则 `snapshot` 会变成"赋值后未使用"，
#    在本仓 `TreatWarningsAsErrors` 下可能触发 CS0219（§629 那族"变异体自己不合法"）。
DESTROY = """        // 倒序：上游 `pop()` 取尾部。
        for (var index = snapshot.Length - 1; index >= 0; index--)
        {
            try
            {
                await snapshot[index].DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                // ⚠️ 不 rethrow、不 break：剩下的订阅若不被摘掉，shutdown 之后
                //    再没有任何路径能碰到它们。
                failures.Add(error);
            }
        }

        return failures;"""
DESTROY_OFF = """        // 变异 M3：只清列表、不销毁句柄（订阅仍然活着）。
        _ = snapshot;

        return failures;"""

# ── M4：不读排空失败 ────────────────────────────────────────────────────────
# 回到 §612-§637 的退化形态：排空照做，但失败一条都不上报 ⇒ 客户端看到 `{}`
# 以为一切正常，而拆不掉的东西还挂在总线上。
DISPATCH = """        var failures = await _sessions.ReleaseAsync().ConfigureAwait(false);

        // 上游 `:330-332`：恰好一个就抛它本身（保留原始类型与栈），多个才聚合。
        if (failures.Count == 1)
        {
            throw failures[0];
        }

        if (failures.Count > 1)
        {
            throw new AggregateException("SDK server teardown failed", failures);
        }

        return new JsonObject();"""
DISPATCH_OFF = """        // 变异 M4：不读排空失败（永远返回 {}）。
        _ = await _sessions.ReleaseAsync().ConfigureAwait(false);

        return new JsonObject();"""

# ── M5：单条也包聚合 ────────────────────────────────────────────────────────
# 上游 `if (failures.length === 1) throw failures[0]` 保留原始对象。包成聚合后
# wire 上是 "SDK server teardown failed (…)"，客户端分不清一条与多条。
SINGLE = """        if (failures.Count == 1)
        {
            throw failures[0];
        }"""
SINGLE_OFF = """        if (failures.Count == 1)
        {
            // 变异 M5：单条也包成聚合（上游抛它本身）。
            throw new AggregateException("SDK server teardown failed", failures);
        }"""

# ── M6：事件桥不登记 ────────────────────────────────────────────────────────
# 挂了但不 `Track` ⇒ 排空时拆不到它。Count 少一条，且 shutdown 之后
# `session/event` 仍会写出通知（这条是端到端判据能分辨的那一格）。
# ⚠️ 必须整段替换：`Track(ctx.On(...))` 比 `ctx.On(...)` 多一个右括号，
#    只改开头会让变异体语法错误（BUILD-FAIL，不是判据问题）。
EVENT_BRIDGE = """        return SdkDisposers.Attach(ctx).Track(ctx.On(SessionStore.EventEvent, args =>
        {
            // `session/flush` / `session/disposed` 只带 {Session}，插件事件也可能
            // 用别的载体；认不出的形状按上游「没有意见」静默跳过，绝不误发一条通知。
            if (args.Length < 2
                || args[0] is not SessionEntity session
                || args[1] is not SessionEvent @event)
            {
                return null;
            }

            var envelope = JsonNode.Parse(
                SessionEventJson.Encode(@event).ToString())!.AsObject();

            sink.Notify(NotificationMethod, new JsonObject
            {
                ["sessionId"] = session.Id.ToString(),
                ["event"] = envelope,
            });
            return null;
        }));"""
EVENT_BRIDGE_OFF = """        // 变异 M6：挂了但不登记进待排空集合。
        return ctx.On(SessionStore.EventEvent, args =>
        {
            // `session/flush` / `session/disposed` 只带 {Session}，插件事件也可能
            // 用别的载体；认不出的形状按上游「没有意见」静默跳过，绝不误发一条通知。
            if (args.Length < 2
                || args[0] is not SessionEntity session
                || args[1] is not SessionEvent @event)
            {
                return null;
            }

            var envelope = JsonNode.Parse(
                SessionEventJson.Encode(@event).ToString())!.AsObject();

            sink.Notify(NotificationMethod, new JsonObject
            {
                ["sessionId"] = session.Id.ToString(),
                ["event"] = envelope,
            });
            return null;
        });"""

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "sd", ORDER, ORDER_OFF, {"T2076", "T2077"}),
    ("M2", "sd", INTERRUPT, INTERRUPT_OFF, {"T2077"}),
    # ⚠️ M3 的影响面**确实**很宽：整个排空退化成"只清列表" ⇒ 凡是判"真的摘掉了"
    #    的判据都红。那不是观察面过宽，是"排空可用"这个前提被打掉后的真实后果
    #    （§628／§629 同族）。而用 stub 的三条（T2078-T2080）不受影响 —— 它们
    #    判的是失败分派，与排空机制解耦。
    ("M3", "sd", DESTROY, DESTROY_OFF, {"T2073", "T2074", "T2075", "T2076", "T2077"}),
    ("M4", "ih", DISPATCH, DISPATCH_OFF, {"T2078", "T2079", "T2080"}),
    ("M5", "ih", SINGLE, SINGLE_OFF, {"T2078", "T2080"}),
    ("M6", "ev", EVENT_BRIDGE, EVENT_BRIDGE_OFF, {"T2073", "T2074"}),
]


def build() -> tuple[int, str]:
    """构建被变异的工程，并把产物装进测试输出目录。

    ⚠️ 必须真的把新 `Dsh.Sdk.dll` 装过去。只 build 不 install 会让测试跑在
    旧二进制上 ⇒ 每条变异 GREEN（假绿制造机，见 `mut_support` 的文档）。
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
            [str(EXE), "-class", "Dsh.Sdk.Tests.SdkShutdownTeardownTests"],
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

    total_failures = 0
    for label, key, anchor, replacement, expected in MUTATIONS:
        if only is not None and label != only:
            continue

        path = SOURCES[key]
        mutated = originals[key].replace(anchor, replacement)
        assert mutated != originals[key], f"{label}: replacement was a no-op"

        print(f"── {label} ──")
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

    # 还原后必须能编译（§595：变异的还原要验能编译，"空"只证明与 git 一致）。
    rc, output = build()
    if rc != 0:
        print("RESTORE BUILD FAILED")
        print(output[-4000:])
        return 4

    print(f"MUTATION DONE problems={total_failures}")
    return 0 if total_failures == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
