r"""§643 定向变异：证明 CLI 的启动失败诊断**接线**判据都能红。

只改 `src/Dsh.Cli/DshCli.cs`。四条变异，每个对准一处**真逻辑**：

M1 接线认错异常类型（StartupError 不被接住、原样冒出）⇒ 接线判据必须红。
M2 诊断打完之后退出码不交 1（交 0）⇒ 「process.exit(1)」必须红。
M3 诊断的终端去处不接缝（打到真 stderr，判据的捕获面收不到）⇒ 接线判据必须红。
M4 接线把**其它**异常也吞掉（catch Exception）⇒ 「其它异常冒出」必须红。

⚠️ 诊断本体的排版判据在 `Dsh.Boot.AppBoot.Tests/StartupReportingTests.cs`（C231
已逐条判过），本脚本不重复。⚠️ T2110（真 exe 端到端）没有被任何变异覆盖：
它判的是「管道不丢字节」，属于进程面，变异它的实现层在 Main 与 DshCli 之外 ——
按 §640 的纪律，不假装能变异它。

用法：python porting/scripts/mut_dsh_cli.py [--check|--only M1]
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

SOURCES = {"cli": REPO / "src/Dsh.Cli/DshCli.cs"}
SOURCE_PROJECT = REPO / "src/Dsh.Cli/Dsh.Cli.csproj"
EXE = REPO / "test/Dsh.Cli.Tests/bin/Debug/net11.0/Dsh.Cli.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Cli.Tests/bin/Debug/net11.0"

TEST_FILES = [REPO / "test/Dsh.Cli.Tests/StartupFailureWiringTests.cs"]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Cli\.Tests\.StartupFailureWiringTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

METHOD_PATTERN = (
    r"\[(?:Fact|Theory)[^\]]*\]\s*\n(?:\s*\[[^\]]*\]\s*\n)*\s*"
    r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\("
)

TAGS = {
    "ASurfacedStartupErrorGoesThroughTheDiagnosticsAndExitsOne": "T2111",
    "OtherErrorsBubbleUpUntouched": "T2112",
}

# ── M1：认错异常类型 ────────────────────────────────────────────────────────
# 上游 `if (!(error instanceof StartupError)) throw error` 的接缝面：
# catch 只认 StartupError。改成别的类型 ⇒ StartupError 原样冒出。
# ⚠️ 不写成 `catch { return 0; }`：后面的诊断调用会不可达（CS0162，警告即错误）
# —— 换可达的等价物（§629 同族）。
CATCH_TYPE = """                catch (StartupError error)
                {"""
CATCH_TYPE_OFF = """                catch (OperationCanceledException error)
                {"""

# ── M2：退出码不交 1 ────────────────────────────────────────────────────────
# 上游 process.exit(1)。交 0 之后启动失败看起来像成功 —— 用户以为 profile
# 起来了，实际上一行都没跑。
EXIT_ONE = """                        seams?.DiagnosticsWrite).ConfigureAwait(false);
                    return 1;"""
EXIT_ONE_OFF = """                        seams?.DiagnosticsWrite).ConfigureAwait(false);
                    // 变异 M2：退出码交 0（启动失败看起来像成功）。
                    return 0;"""

# ── M3：诊断的终端去处不接缝 ────────────────────────────────────────────────
# 判据的捕获面就是这根线；改成 null 后报告打到真 stderr，
# 判据看到的终端是空的 —— "进了诊断"这件事在观测面上消失。
WRITE_SEAM = """                        seams?.DiagnosticsWrite).ConfigureAwait(false);"""
WRITE_SEAM_OFF = """                        null).ConfigureAwait(false);"""

# ── M4：其它异常也被吞 ──────────────────────────────────────────────────────
# 上游 `if (!(error instanceof StartupError)) throw error`：把"程序真的坏了"
# 翻译成"一份像用例错误的诊断"，会让崩溃看起来可诊断、可继续。
CATCH_ALL = """                catch (StartupError error)
                {"""
CATCH_ALL_OFF = """                catch (Exception error)
                {"""

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "cli", CATCH_TYPE, CATCH_TYPE_OFF, {"T2111"}),
    ("M2", "cli", EXIT_ONE, EXIT_ONE_OFF, {"T2111"}),
    ("M3", "cli", WRITE_SEAM, WRITE_SEAM_OFF, {"T2111"}),
    ("M4", "cli", CATCH_ALL, CATCH_ALL_OFF, {"T2112"}),
]


def build() -> tuple[int, str]:
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Cli"), TEST_OUTPUT)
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
            [str(EXE), "-class", "Dsh.Cli.Tests.StartupFailureWiringTests"],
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
