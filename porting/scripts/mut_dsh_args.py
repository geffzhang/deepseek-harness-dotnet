r"""§640 定向变异：证明 `DshArgs`（上游 `parseDshArgs` 的 C# 等价物）的判据都能红。

只改 `src/Dsh.Cli/DshArgs.cs`。六个变异，每个对准一处**真逻辑**：

M1 边界少吞一个 token（`index + 1`）⇒ 四条「逐字到达应用」的判据必须红。
M2 重复选择 profile 不拒 ⇒ 「select a profile only once」必须红。
M3 `-h`/`--help` 无条件打帮助（不看有没有 profile）⇒ 边界与帮助两条必须红。
M4 三个 dump 旗标不判互斥 ⇒ 互斥、非法简写、自相矛盾三条必须红。
M5 Desktop profile 不拒 ⇒ Desktop 保留档与两条拒绝判据必须红。
M6 `--patch=` 空值不判 ⇒ 三条「非法输入」判据必须红。

⚠️ **有一条变异被刻意放弃，理由写在这里**：`--` 的终止语义。
本仓与上游的判据对它都只做**对称比较**（`parse([profile,'--',X])` == `parse(['--profile',profile,'--',X])`），
所以把 `--` 改成「当普通 token」或「包含自己」都不会让任何判据变红 ——
那不是判据弱，是这一格在上游同样**没有被单侧钉住**。按 §356 不假装能变异它，也不为此新增判据
（新增会得到一条「本仓自创、上游没有」的断言）。

用法：python porting/scripts/mut_dsh_args.py [--check|--only M1]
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

SOURCES = {"args": REPO / "src/Dsh.Cli/DshArgs.cs"}
SOURCE_PROJECT = REPO / "src/Dsh.Cli/Dsh.Cli.csproj"
EXE = REPO / "test/Dsh.Cli.Tests/bin/Debug/net11.0/Dsh.Cli.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Cli.Tests/bin/Debug/net11.0"

# ⚠️ 判据条数**从用例文件数出来**，不手抄（§578：手抄的数与实际的数不一致 ⇒ 基线恒假）。
TEST_FILES = [REPO / "test/Dsh.Cli.Tests/DshArgsTests.cs"]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Cli\.Tests\.DshArgsTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

# ⚠️ `[Theory]` 与 `public` 之间夹着若干 `[InlineData(...)]`，pattern 必须跨过它们。
#    只认 `[Fact]` 会让 16 个方法里 9 个 Theory 全被漏掉 ⇒ 那些方法红也判不出来。
METHOD_PATTERN = (
    r"\[(?:Fact|Theory)[^\]]*\]\s*\n(?:\s*\[[^\]]*\]\s*\n)*\s*"
    r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\("
)

TAGS = {
    "RoutesProfileBootsAndShorthandHandingTheRestToTheApp": "T2081",
    "EndsTheLauncherFlagsAtTheFirstTokenItDoesNotOwn": "T2082",
    "ExpandsEveryProfileNameWithoutLookingItUp": "T2083",
    "ALeadingPluginTokenFailsLoud": "T2084",
    "RejectsInvalidShorthand": "T2085",
    "PrintsTheLauncherVersionForShorthand": "T2086",
    "RejectsRepeatedProfileSelection": "T2087",
    "ForwardsLateProfileOptionsToTheApplication": "T2088",
    "KeepsDesktopBootAndInspectionReserved": "T2089",
    "RoutesProfileAndWebConfigDumps": "T2090",
    "RoutesSchemaDumpsWithOrderedOverlaysAndExplicitInitialization": "T2091",
    "RejectsCompetingDumpFlags": "T2092",
    "RejectsInvalidSchemaDumpInputs": "T2093",
    "RejectsMissingProfileRemovedFlagsAndContradictoryInputs": "T2094",
    "KeepsItsOwnHelpForAnInvocationWithNoAppToHandItTo": "T2095",
    "PrintsTheVersionForABareVersionFlag": "T2096",
}

# ── M1：边界少吞一个 token ──────────────────────────────────────────────────
# 上游语义是「第一个不认识的 token **本身**也开始属于应用」。
# 从 `index + 1` 开始会把它吃掉 —— 于是 `--profile tui --resume abc` 的 args 变成 `['abc']`。
BOUNDARY = """            if (!TryConsume(expanded, ref index, result, token, version))
            {
                // ⚠️ 边界：从**这个 token 本身**开始全归应用。
                //    判据里 `--resume b --patch late.yml` 的 `--patch late.yml` 正是这样进来的。
                AppendRest(result.Args, expanded, index);
                return result;
            }"""
BOUNDARY_OFF = """            if (!TryConsume(expanded, ref index, result, token, version))
            {
                // 变异 M1：吃掉边界那一个 token。
                AppendRest(result.Args, expanded, index + 1);
                return result;
            }"""

# ── M2：重复选择 profile ────────────────────────────────────────────────────
# 上游 `selectProfile` 在 `previous !== undefined` 时抛 `select a profile only once`。
# 去掉它 ⇒ 后一个静默覆盖前一个，客户端不知道自己的 `--profile` 被丢了。
ASSIGN = """    private static string AssignProfile(string? previous, string value)
    {
        if (previous is not null)
        {
            throw UsageError("error: select a profile only once");
        }

        return value;
    }"""
ASSIGN_OFF = """    private static string AssignProfile(string? previous, string value)
    {
        // 变异 M2：重复选择不拒（后者覆盖前者）。
        return value;
    }"""

# ── M3：帮助的触发条件 ──────────────────────────────────────────────────────
# 上游把「有没有 profile」放在「args 里有没有 -h」**之前**判：
# 有 profile 时 `-h` 属于**被启动的应用**（`dsh --profile web -h` 打的是 web 的帮助）。
# 把这个顺序反过来 ⇒ launcher 会抢走应用的 -h。
HELP = """        if (scan.Profile is null)
        {
            if (scan.Args.Any(static argument => argument is "-h" or "--help"))
            {
                WriteLauncherHelp();
                throw new AppExitRequestedException(ExitSuccess);
            }

            throw UsageError("error: --profile <name> is required");
        }"""
HELP_OFF = """        // 变异 M3：先看 help，再看有没有 profile（顺序反了）。
        if (scan.Args.Any(static argument => argument is "-h" or "--help"))
        {
            WriteLauncherHelp();
            throw new AppExitRequestedException(ExitSuccess);
        }

        if (scan.Profile is null)
        {
            throw UsageError("error: --profile <name> is required");
        }"""

# ── M4：三个 dump 旗标互斥 ──────────────────────────────────────────────────
# 上游 `dumps.length > 1` 直接报互斥。去掉后同时给两个旗标会静默走其中一档，
# 而「打出来的树」与用户以为的那条命令不一致 —— 正是上游注释要防的误导。
EXCLUSIVE = """        if (dumps > 1)
        {
            throw UsageError(
                "error: --dump-config, --dump-default-config, and --dump-config-schema are mutually exclusive");
        }"""
EXCLUSIVE_OFF = """        // 变异 M4：不判互斥（按第一个命中的旗标走）。"""

# ── M5：Desktop profile 保留档 ──────────────────────────────────────────────
# 上游 `rejectElectronProfile` 在启动与三条 dump 路径上都拒（大小写折叠）。
# 去掉后 `dsh desktop` 会真的去启动那个归 Electron 独占的 profile。
DESKTOP = """    private static void RejectDesktopProfile(string profile)
    {
        if (profile.ToLowerInvariant() == "desktop")
        {
            throw UsageError("error: profile \\"desktop\\" is managed exclusively by the Electron application");
        }
    }"""
DESKTOP_OFF = """    private static void RejectDesktopProfile(string profile)
    {
        // 变异 M5：不拒 Desktop（大小写折叠那一层也不再需要）。
        _ = profile;
    }"""

# ── M6：`--patch=` 的空值 ──────────────────────────────────────────────────
# 上游 `patches.includes('')` ⇒ `error: --patch needs a path`。
# 去掉后空串会一路进到 profile 装载 —— 症状是"报了一个与真因无关的错"。
EMPTY_PATCH = """        if (scan.Patches.Contains(string.Empty, StringComparer.Ordinal))
        {
            throw UsageError("error: --patch needs a path");
        }"""
EMPTY_PATCH_OFF = """        // 变异 M6：不判空 patch 路径。"""

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    # ⚠️ M1／M3 的影响面**确实**很宽，照实写全（§628／§629 的判别法）：
    #     边界（M1）与 help 的触发顺序（M3）都是「args 里到底有什么」这一件事的**共同前提**，
    #     打掉它们，凡是断言 args 内容的判据都会翻 —— 那不是观察面过宽，
    #     而是一个被 10 条判据共享的前提被破坏后的真实后果。
    #     M2／M4／M5／M6 各自只动一处独立判定，影响面就窄。
    ("M1", "args", BOUNDARY, BOUNDARY_OFF,
     {"T2082", "T2084", "T2085", "T2086", "T2088", "T2091", "T2093", "T2094", "T2095"}),
    ("M2", "args", ASSIGN, ASSIGN_OFF, {"T2087"}),
    ("M3", "args", HELP, HELP_OFF, {"T2082", "T2083", "T2093", "T2094", "T2095"}),
    # ⚠️ M4／M5／M6 都会打红同一个 Theory（`RejectsInvalidShorthand`）——
    #    那三条判据各自从一个**不同的入口**验同一句拒绝，所以同一处变异打红多条是对的。
    ("M4", "args", EXCLUSIVE, EXCLUSIVE_OFF, {"T2085", "T2092", "T2094"}),
    ("M5", "args", DESKTOP, DESKTOP_OFF, {"T2085", "T2089", "T2093"}),
    ("M6", "args", EMPTY_PATCH, EMPTY_PATCH_OFF, {"T2085", "T2093", "T2094"}),
]


def build() -> tuple[int, str]:
    """构建被变异的工程，并把产物装进测试输出目录。

    ⚠️ 只 build 不 install 会让测试跑在旧 `Dsh.Cli.dll` 上 ⇒ 每条变异 GREEN（假绿制造机）。
    """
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
            [str(EXE), "-class", "Dsh.Cli.Tests.DshArgsTests"],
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
