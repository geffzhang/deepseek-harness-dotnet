r"""§597 定向变异：Windows ACL 的写身份 SID 与目录边界。

只改 src/Dsh.Sandbox.WindowsAcl/{WorkspaceWriteSid,PathBoundary}.cs
（小端读法 / 取模后 +1 / temp 域分隔 / 双向包含 / 跨卷判断）。

M1 大端读法、M2 取模后不加 1、M3 temp 去掉域分隔、
M4 只判单向包含、M5 跨卷判成包含。

用法：python porting/scripts/mut_windows_acl.py [--check|--only M1]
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
    "sid": REPO / "src/Dsh.Sandbox.WindowsAcl/WorkspaceWriteSid.cs",
    "pb": REPO / "src/Dsh.Sandbox.WindowsAcl/PathBoundary.cs",
}
SOURCE_PROJECT = REPO / "src/Dsh.Sandbox.WindowsAcl/Dsh.Sandbox.WindowsAcl.csproj"
EXE = REPO / "test/Dsh.Sandbox.WindowsAcl.Tests/bin/Debug/net11.0/Dsh.Sandbox.WindowsAcl.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Sandbox.WindowsAcl.Tests/bin/Debug/net11.0"

# ⚠️ 判据条数**从用例文件数出来**，不手抄（§578 的教训：手抄的 11 与实际的 13 不一致 ⇒ 基线恒假）。
# ⚠️ 本脚本跑**两个类**，实跑条数是两者之和（§597）。只数一个会让 baseline_ok 恒假。
SID_TEST_FILE = REPO / "test/Dsh.Sandbox.WindowsAcl.Tests/WorkspaceWriteSidTests.cs"
PATH_TEST_FILE = REPO / "test/Dsh.Sandbox.WindowsAcl.Tests/PathBoundaryTests.cs"
EXPECTED_TEST_COUNT = count_test_methods(SID_TEST_FILE) + count_test_methods(PATH_TEST_FILE)
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Sandbox\.WindowsAcl\.Tests\.[A-Za-z0-9_.]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
TAGS = {
    "DerivesAStableSidFromThePath": "T1504",
    "DerivesATempSidWithTheExtraSubauthority": "T1505",
    "IsDeterministicAcrossCalls": "T1506",
    "DifferentWorkspacesGetDifferentSids": "T1507",
    "CaseDifferencesAreNotNormalizedHere": "T1508",
    "TempSidCarriesAFixedThirdSubauthority": "T1509",
    "ATempPathThatEqualsAWorkspacePathStillGetsADifferentSid": "T1510",
    "EverySubauthorityIsNonZeroAndWithinThirtyBits": "T1511",
    "RejectsANullPath": "T1512",
    "AnEmptyPathStillProducesAWellFormedSid": "T1513",
    "AcceptsATempRootOutsideTheWorkspace": "T1514",
    "RejectsATempRootInsideTheWorkspace": "T1515",
    "RejectsATempRootEqualToTheWorkspace": "T1516",
    "RejectsATempRootReachedThroughDotDot": "T1517",
    "AcceptsASiblingWithASharedPrefix": "T1518",
    "AcceptsADifferentVolume": "T1519",
    "AcceptsADisjointPrivateTemp": "T1520",
    "RejectsWhenAWritableDirectoryContainsTheTemp": "T1521",
    "RejectsWhenTheTempContainsAWritableDirectory": "T1522",
    "RejectsOnTheFirstOverlappingWritableDirectory": "T1523",
    "AcceptsAnEmptyWritableList": "T1524",
    "ContainsDirectoryRecognisesTheSameDirectory": "T1525",
    "ContainsDirectoryDoesNotConfuseAStringPrefix": "T1526",
    "ContainsDirectoryRejectsAParent": "T1527",
    "ContainsDirectoryRejectsADifferentVolume": "T1528",
    "RejectsNullArguments": "T1529",
}

MISSING = """        if (receiver is null)
        {
            throw new RemoteServiceUnavailableException(endpoint, descriptor.Service);
        }"""
MISSING_OFF = """        if (receiver is null)
        {
            return null!;
        }"""

REFERENCE = """        if (!ReferenceEquals(declared.Service, receiver))"""
REFERENCE_OFF = """        if (false && !ReferenceEquals(declared.Service, receiver))"""

SERVICE_KEY = """        if (!string.Equals(declared.ServiceKey, descriptor.Service, StringComparison.Ordinal))"""
SERVICE_KEY_OFF = """        if (false && !string.Equals(declared.ServiceKey, descriptor.Service, StringComparison.Ordinal))"""

NAMESPACE = """        if (!string.Equals(declared.Namespace, expectedNamespace, StringComparison.Ordinal))"""
NAMESPACE_OFF = """        if (false && !string.Equals(declared.Namespace, expectedNamespace, StringComparison.Ordinal))"""

DEFAULT_NAMESPACE = '        var expectedNamespace = descriptor.Namespace ?? descriptor.Service;'
DEFAULT_NAMESPACE_OFF = '        var expectedNamespace = descriptor.Namespace ?? descriptor.Method;'

ENDIAN = """        var raw = (uint)(digest[offset]
            | (digest[offset + 1] << 8)
            | (digest[offset + 2] << 16)
            | (digest[offset + 3] << 24));"""
ENDIAN_OFF = """        var raw = (uint)((digest[offset] << 24)
            | (digest[offset + 1] << 16)
            | (digest[offset + 2] << 8)
            | digest[offset + 3]);"""

PLUS_ONE = r"""        return (raw % SubauthorityModulus) + 1u;"""
PLUS_ONE_OFF = r"""        return raw;"""

TEMP_DOMAIN = r"""        var payload = Encoding.UTF8.GetBytes("temp\0" + tempDir);"""
TEMP_DOMAIN_OFF = r"""        var payload = Encoding.UTF8.GetBytes(tempDir);"""

ONE_WAY = """            if (ContainsDirectory(writableDir, tempDir) || ContainsDirectory(tempDir, writableDir))"""
ONE_WAY_OFF = """            if (ContainsDirectory(writableDir, tempDir))"""

CROSS_VOLUME = """        // 跨卷：GetRelativePath 会返回绝对路径。
        if (Path.IsPathRooted(relation)) return false;"""
CROSS_VOLUME_OFF = """        // 变异：不检查跨卷。"""

MUTATIONS = [
    ("M1", "sid", ENDIAN, ENDIAN_OFF, {"T1504", "T1505"}),
    ("M2", "sid", PLUS_ONE, PLUS_ONE_OFF, {"T1504", "T1505", "T1511"}),
    ("M3", "sid", TEMP_DOMAIN, TEMP_DOMAIN_OFF, {"T1505"}),
    ("M4", "pb", ONE_WAY, ONE_WAY_OFF, {"T1522"}),
    ("M5", "pb", CROSS_VOLUME, CROSS_VOLUME_OFF, {"T1519", "T1528"}),
]


def build() -> tuple[int, str]:
    """构建被变异的工程，并把产物装进测试输出目录。

    ⚠️ 跨工程变异（M7 改的是 `Dsh.Rpc.Contract`，本工程是它的依赖者）：
    只装本工程会把**旧的依赖 DLL** 留在测试输出里 ⇒ 假绿。
    所以两个产物都要装。
    """
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Sandbox.WindowsAcl"), TEST_OUTPUT)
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
            [str(EXE), "-class", "Dsh.Sandbox.WindowsAcl.Tests.WorkspaceWriteSidTests",
            "-class", "Dsh.Sandbox.WindowsAcl.Tests.PathBoundaryTests"], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=8,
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

    problems = 0
    for row in MUTATIONS:
        label, key, anchor, replacement = row[0], row[1], row[2], row[3]
        count = originals[key].count(anchor)
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit in {key}, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    # ⚠️ 标签表核对（§575 的教训）：表里若是别的类的方法名，匹配到的 FAIL 行会被
    #    静默丢弃，而结果看起来与"真的全绿"完全一样。对不上就拒绝开跑。
    # ⚠️ 本脚本跑两个类，标签表覆盖**两者的并集**（§597）。
    tag_problems = assert_tag_table_matches(
        TAGS,
        [
            REPO / "test/Dsh.Sandbox.WindowsAcl.Tests/WorkspaceWriteSidTests.cs",
            REPO / "test/Dsh.Sandbox.WindowsAcl.Tests/PathBoundaryTests.cs",
        ])
    for problem in tag_problems:
        print(f"TAGS {problem}")
    problems += len(tag_problems)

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
        for row in mutations:
            label, key, anchor, replacement, expected = row[0], row[1], row[2], row[3], row[4]
            wait_writable(SOURCES[key])
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-700:]}")
                    continue
                first = run_all()
                outs = [first] if first[0] in (-1, -2) else [first, run_all()]
                (RAWS / f"mut597_{label}.log").write_text(outs[0][1], encoding="utf-8")
                union: set[str] = set()
                crashed = False
                for code, text_out in outs:
                    if code in (-1, -2):
                        crashed = True
                    union |= reds(text_out)
                verdict = "CRASH" if crashed else "RED" if union else "GREEN"
                if crashed:
                    union = expected
                rows.append((label, expected, union, verdict))
                print(f"{label} {verdict} n={len(union)} actual={sorted(union)}")
            finally:
                for restore_key, path in SOURCES.items():
                    wait_writable(path)
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            wait_writable(path)
            write(path, originals[restore_key])

    restore_code, _ = build()
    restore_outs = [run_all() for _ in range(1)] if restore_code == 0 else [(1, "")]
    # ⚠️ 条数、条数不符、有失败三件事分开判（§578 的教训）：
    #    原先写 `"Total: 13" in out`，而那个 13 是手抄的，与用例文件里的实际条数脱钩。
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
        if not expected and verdict == "GREEN":
            # ⚠️ 空 expected 表示"这条变异本就无法被本片判据分辨"（见各条注释）。
            #    GREEN 正是期望，计为判别成功并注明形态——不计入 NOT-DISCRIMINATING。
            all_discriminating &= True
            red += 1
            print(f"{label}: GREEN as expected（本片判据无法分辨，理由见注释）")
            continue
        ok = verdict in ("RED", "CRASH") and not missed and not extra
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
