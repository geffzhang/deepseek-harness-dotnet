r"""§641 定向变异：证明 `DshCli.RunAsync`（上游 `bin.ts` 的 C# 等价物）的判据都能红。

只改 `src/Dsh.Cli/DshCli.cs`。六个变异，每个对准一处**真逻辑**：

M1 摘了 install-anchor 却把 token 留在 argv 里 ⇒ 解析器把旗标当边界，转发判据必须红。
M2 不认 `--install-anchor=<path>` 形态 ⇒ 等号档的两条判据必须红。
M3 用法错误的退出码不透传（一律返回 0）⇒ 缺值／重复／帮助三档必须红。
M4 profile 路由丢掉内层参数 ⇒ 转发逐字判据必须红（N033 落地后旧变异失效，换成这条）。
M5 `dump-config-schema` 档的 fail-loud 去掉 ⇒ 那条边界判据必须红。
T2110（真 exe 端到端）没有被任何变异覆盖：它判的是「管道不丢字节」，
属于进程面（BOM／重定向／退出码），变异它的实现层在 Main 与 DshCli 之外 ——
按 §640 的同一条纪律，不假装能变异它。
M6 显式旗标不再覆盖环境变量 ⇒ 三条"显式优先"判据必须红。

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

TEST_FILES = [REPO / "test/Dsh.Cli.Tests/DshCliTests.cs"]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Cli\.Tests\.DshCliTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

METHOD_PATTERN = (
    r"\[(?:Fact|Theory)[^\]]*\]\s*\n(?:\s*\[[^\]]*\]\s*\n)*\s*"
    r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\("
)

TAGS = {
    "ForwardsTheDumpConfigInvocationVerbatim": "T2097",
    "ForwardsAOrdinaryDumpWithDefaultBinName": "T2098",
    "ForwardsDefaultOnlyWithoutAnyPatchOverlay": "T2099",
    "ExtractsInstallAnchorWithEqualsAndKeepsTheRestInOrder": "T2100",
    "ExtractsInstallAnchorBeforeLauncherFlags": "T2101",
    "RejectsMissingInstallAnchorValue": "T2102",
    "RejectsRepeatedInstallAnchor": "T2103",
    "ExplicitFlagWinsOverTheProcessEnvironment": "T2104",
    "EnvironmentSuppliesTheAnchorWhenTheFlagIsAbsent": "T2105",
    "FailsLoudWhenNeitherFlagNorEnvironmentGivesAnAnchor": "T2106",
    "PassesThroughTheExitCodeFromArgumentParsing": "T2107",
    "ForwardsTheProfileInvocationVerbatim": "T2108",
    "SchemaDumpIsExplicitlyNotWiredToTheCommandLine": "T2109",
    "RunsDumpConfigEndToEndThroughTheRealExecutable": "T2110",
}

# ── M1：摘了却不从 argv 里删 ────────────────────────────────────────────────
# `--install-anchor` 是 DshArgs **不认识**的旗标。留在 argv 里 ⇒ 它成为边界，
# 后面的 --profile / --dump-config 全被当成应用参数 ⇒ 整条 dump 解析翻面。
TAKE = """                value = argv[next];
                index++;
                continue;"""
TAKE_OFF = """                value = argv[next];
                index++;
                // 变异 M1：不摘掉 token（它留在 argv 里成为解析边界）。"""

# ── M2：不认等号形态 ────────────────────────────────────────────────────────
# 不写成 `if (false)`：那在本仓可能触发编译器的常量条件诊断；换个永不匹配的旗标名
# 语义等价且代码可达（§629 那族"变异体自己不合法"的规避）。
EQUALS = """            if (token.StartsWith(InstallAnchorSource.FlagName + "=", StringComparison.Ordinal))"""
EQUALS_OFF = """            if (token.StartsWith("--never-matches-anchor=", StringComparison.Ordinal))"""

# ── M3：退出码不透传 ────────────────────────────────────────────────────────
# DshArgs 已经把文本写完并抛 AppExitRequestedException；这里必须原样把 Code 交出去。
# 一律返回 0 会让所有用法错误看起来都成功了。
EXIT_CODE = """        catch (AppExitRequestedException exit)
        {
            return exit.Code;
        }"""
EXIT_CODE_OFF = """        catch (AppExitRequestedException)
        {
            // 变异 M3：吞掉退出码（一律成功）。
            return 0;
        }"""

# ── M4／M5：两档的 fail-loud ────────────────────────────────────────────────
# 这两条挡的是"静默退化"：`dsh --dump-config-schema` 若去启动 profile，
# 用户会以为自己拿到了 schema；`dsh --profile web` 若返回 0，
# CLI 就成了"什么都不做却报告成功"的产品。
# ── M4：路由丢掉内层参数 ────────────────────────────────────────────────────
# N033 落地后 profile 档真的接通了，原来的"静默成功"变异随之失效 ——
# 换成"转发时丢掉应用参数"：`dsh rescue task words` 启动的应用收不到自己的参数。
PROFILE_LOUD = """        Args = profile.Args,"""
PROFILE_LOUD_OFF = """        // 变异 M4：路由丢掉内层参数。
        Args = [],"""

SCHEMA_LOUD = """            case DshInvocation.DumpConfigSchemaInvocation:
                throw new NotSupportedException(
                    "dsh --dump-config-schema is not implemented: no package-table to plugin-source "
                    + "resolver in this repository (C229, N034)");"""
SCHEMA_LOUD_OFF = """            case DshInvocation.DumpConfigSchemaInvocation:
                // 变异 M5：静默成功（不再 fail-loud）。
                return 0;"""

# ── M6：显式旗标不再压过环境 ────────────────────────────────────────────────
# C193 选②的契约就是"宿主显式传入优先"。改成恒读环境后，调用方传的旗标被丢，
# 而界面上没有任何提示 —— 插件会从另一份安装解析。
# ⚠️ 锚点必须限定在 dump 档：profile 档（N033 落地后）也有一行同形的 Resolve。
PRIORITY = """            case DshInvocation.DumpConfigInvocation dump:
            {
                var anchor = InstallAnchorSource.Resolve(anchorValue, options.Environment);"""
PRIORITY_OFF = """            case DshInvocation.DumpConfigInvocation dump:
            {
                // 变异 M6：忽略显式旗标，只读环境。
                var anchor = InstallAnchorSource.Resolve(null, options.Environment);"""

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # ⚠️ M1/M6 会多红 T2110（真 exe 端到端）：那条判据观察的就是这份实现，
    # 变异让 dump 档翻面 ⇒ exe 的退出码/stdout 必然变 —— 真实影响面，照实写全。
    ("M1", "cli", TAKE, TAKE_OFF, {"T2097", "T2101", "T2104", "T2108", "T2110"}),
    ("M2", "cli", EQUALS, EQUALS_OFF, {"T2100", "T2103"}),
    ("M3", "cli", EXIT_CODE, EXIT_CODE_OFF, {"T2102", "T2103", "T2107"}),
    ("M4", "cli", PROFILE_LOUD, PROFILE_LOUD_OFF, {"T2108"}),
    ("M5", "cli", SCHEMA_LOUD, SCHEMA_LOUD_OFF, {"T2109"}),
    # ⚠️ M6 会多红 T2100：那条判据也显式给了旗标，旗标被忽略后
    #    InstallAnchorSource 拿不到值 ⇒ 抛异常。那是真实影响面，照实写全。
    ("M6", "cli", PRIORITY, PRIORITY_OFF, {"T2097", "T2100", "T2101", "T2104", "T2110"}),
]


def build() -> tuple[int, str]:
    """构建被变异的工程，并把产物装进测试输出目录。"""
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
            [str(EXE), "-class", "Dsh.Cli.Tests.DshCliTests"],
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

    rc, output = build()
    if rc != 0:
        print("RESTORE BUILD FAILED")
        print(output[-4000:])
        return 4

    print(f"MUTATION DONE problems={total_failures}")
    return 0 if total_failures == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
