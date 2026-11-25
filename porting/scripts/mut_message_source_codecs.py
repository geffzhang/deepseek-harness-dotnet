r"""§649 定向变异：证明插件来源注册表的判据都能红。

改三个文件（每个变异只动一处）：
- `src/Dsh.Session.Json/MessageSourceCodecs.cs`：注册表本体
- `src/Dsh.Session.Json/MessageJson.cs`：编码侧接线
- `src/Dsh.Session.Json/MessageReader.cs`：解码侧接线

M1 编码侧不查注册表 ⇒ 强类型来源落不了盘，往返判据必须红。
M2 解码侧不查注册表 ⇒ 读回成了 Opaque，往返判据必须红。
M3 同名重复注册不拒（后者静默覆盖）⇒ 重复注册判据必须红。
M4 Reset 不清 ⇒ 判据隔离失效判据必须红。

用法：python porting/scripts/mut_message_source_codecs.py [--check|--only M1]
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
    "codecs": REPO / "src/Dsh.Session.Json/MessageSourceCodecs.cs",
    "encode": REPO / "src/Dsh.Session.Json/MessageJson.cs",
    "decode": REPO / "src/Dsh.Session.Json/MessageReader.cs",
}
SOURCE_PROJECT = REPO / "src/Dsh.Session.Json/Dsh.Session.Json.csproj"
EXE = REPO / "test/Dsh.Session.Json.Tests/bin/Debug/net11.0/Dsh.Session.Json.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Session.Json.Tests/bin/Debug/net11.0"

TEST_FILES = [REPO / "test/Dsh.Session.Json.Tests/MessageSourceCodecsTests.cs"]
EXPECTED_TEST_COUNT = sum(count_test_methods(f) for f in TEST_FILES)
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Session\.Json\.Tests\.MessageSourceCodecsTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)

METHOD_PATTERN = (
    r"\[(?:Fact|Theory)[^\]]*\]\s*\n(?:\s*\[[^\]]*\]\s*\n)*\s*"
    r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\("
)

TAGS = {
    "ARegisteredSourceRoundTripsAsItsOwnStrongType": "T2132",
    "AnUnregisteredKindStillFallsBackToAnOpaqueSource": "T2133",
    "ADecoderThatDoesNotRecognizeTheShapeFallsBackToOpaque": "T2134",
    "RegisteringTheSameKindTwiceFailsLoud": "T2135",
    "ResetClearsTheRegistrations": "T2136",
    "AnUnregisteredStrongTypeStillCannotBeEncoded": "T2137",
}

# ── M1：编码侧不查注册表 ────────────────────────────────────────────────────
# 不删整个 if（那会让 registered 未赋值），只让条件恒假——代码仍可达（§629 的规避）。
ENC_HOOK = """        if (MessageSourceCodecs.TryEncode(source, out var registered))"""
ENC_HOOK_OFF = """        if (MessageSourceCodecs.TryEncode(source, out var registered) && false)"""

# ── M2：解码侧不查注册表 ────────────────────────────────────────────────────
DEC_HOOK = """        MessageSourceCodecs.TryDecode(kind, declared, form, out var registered)"""
DEC_HOOK_OFF = """        MessageSourceCodecs.TryDecode(kind, declared, form, out var registered) && false"""

# ── M3：重复注册静默覆盖 ────────────────────────────────────────────────────
# 上游 MessageSourceMap 是编译期声明合并，重复声明是编译错；本仓的显式注册
# 必须在运行期 fail-loud，否则后注册的编码器会悄悄改写别人那一份。
DUP = """        if (!Entries.TryAdd(kind, (encode, decode)))
        {
            throw new ArgumentException($"message source kind \\"{kind}\\" is already registered");
        }"""
DUP_OFF = """        // 变异 M3：同名重复注册静默覆盖。
        Entries[kind] = (encode, decode);"""

# ── M4：Reset 不清 ──────────────────────────────────────────────────────────
RESET = """    public static void Reset() => Entries.Clear();"""
RESET_OFF = """    // 变异 M4：Reset 不清（判据之间泄漏注册）。
    public static void Reset() { }"""

MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "encode", ENC_HOOK, ENC_HOOK_OFF, {"T2132"}),
    ("M2", "decode", DEC_HOOK, DEC_HOOK_OFF, {"T2132"}),
    ("M3", "codecs", DUP, DUP_OFF, {"T2135"}),
    # ⚠️ M4 会多红 T2132/T2135/T2137：Reset 不清 ⇒ 注册表在判据之间泄漏，
    #    后续判据注册同 kind 时撞名。这是真实影响面（跨判据污染），照实写全。
    ("M4", "codecs", RESET, RESET_OFF, {"T2132", "T2135", "T2136", "T2137"}),
]


def build() -> tuple[int, str]:
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Session.Json"), TEST_OUTPUT)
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
            [str(EXE), "-class", "Dsh.Session.Json.Tests.MessageSourceCodecsTests"],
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

    # 还原后必须能编译（§595）
    rc, output = build()
    if rc != 0:
        print("RESTORE BUILD FAILED")
        print(output[-4000:])
        return 4

    print(f"MUTATION DONE problems={total_failures}")
    return 0 if total_failures == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
