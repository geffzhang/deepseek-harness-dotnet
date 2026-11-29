"""§725 定向变异：working-directory 消息来源的写侧与读侧各自有牙齿。

三条变异都不碰业务代码，只碰线格式桥：
  M1  写侧删掉来源臂 ⇒ 通知在 Session.append 编码时 fail-loud（T1/T2）。
  M2  读侧删掉来源臂 ⇒ 读回落 Opaque，判别丢失且畸形 form 不再被拒（T2/T3）。
  M3  读侧收下 form 但不拒 ⇒ 只有那条负向判据红（T3）。

用法：python porting/scripts/mut_working_directory_source.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
WRITE = REPO / "src/Dsh.Session.Json/MessageJson.cs"
READ = REPO / "src/Dsh.Session.Json/MessageReader.cs"
PROJECT = REPO / "test/Dsh.Session.Json.Tests/Dsh.Session.Json.Tests.csproj"
EXE = REPO / "test/Dsh.Session.Json.Tests/bin/Debug/net11.0/Dsh.Session.Json.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

PREFIX = "Dsh.Session.Json.Tests.WorkingDirectorySourceTests."
TESTS = {
    "T1": PREFIX + "EncodesOnlyTheKindWithNoForm",
    "T2": PREFIX + "DecodesAndRoundTripsByteForByte",
    "T3": PREFIX + "RejectsAFormOnThatKind",
    "T4": PREFIX + "NoticeFactoryUsesThatSource",
}
BY_FULL = {name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Session\.Json\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

ENCODE = """        WorkingDirectoryMessageSource => SessionJson.Object(
            ("kind", new SessionJsonString(source.Kind))),
"""
ENCODE_OFF = """        // 变异 M1：写侧不认工作目录来源。
"""
DECODE = """            WorkingDirectoryMessageSource.KindValue => form is null
                ? WorkingDirectoryMessageSource.Instance
                : throw new SessionFormatException(
                    $"{subject} working-directory message source cannot carry a form"),
"""
DECODE_OFF = """            // 变异 M2：读侧不建模，回落 Opaque。
"""
DECODE_ANY = """            WorkingDirectoryMessageSource.KindValue => WorkingDirectoryMessageSource.Instance,
"""

# (label, path, anchor, replacement, expected)
MUTATIONS: list[tuple[str, Path, str, str, set[str]]] = [
    ("M1", WRITE, ENCODE, ENCODE_OFF, {"T1", "T2", "T4"}),
    ("M2", READ, DECODE, DECODE_OFF, {"T2", "T3"}),
    ("M3", READ, DECODE, DECODE_ANY, {"T3"}),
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
            encoding="utf-8", errors="replace", timeout=120,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(output)}


def read(path: Path) -> tuple[str, str]:
    """保留原文件的行尾：锚点是 LF 字面量，比对与写回前都要按文件行尾适配。"""
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def adapt(text: str, newline: str) -> str:
    # 先把可能存在的 CRLF 归一成 LF，再按目标行尾展开——否则 CRLF 会被写成 CRCRLF。
    return text.replace("\r\n", "\n").replace("\n", newline)


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(adapt(text, newline))


def main() -> int:
    paths = (WRITE, READ)
    loaded = {path: read(path) for path in paths}
    originals = {path: loaded[path][0] for path in paths}
    newlines = {path: loaded[path][1] for path in paths}
    problems = 0
    for label, path, anchor, replacement, _ in MUTATIONS:
        count = originals[path].count(adapt(anchor, newlines[path]))
        if count != 1:
            print(f"ANCHOR {label}: expected 1 hit, got {count}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        print(f"ANCHOR CHECK problems={problems}")
        return 2

    rows: list[tuple[str, set[str], set[str], str]] = []
    touched: set[Path] = set()
    try:
        for label, path, anchor, replacement, expected in MUTATIONS:
            write(
                path,
                originals[path].replace(adapt(anchor, newlines[path]), adapt(replacement, newlines[path]), 1),
                newlines[path],
            )
            touched.add(path)
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut725_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}")
            finally:
                write(path, originals[path], newlines[path])
    finally:
        for path in touched:
            write(path, originals[path], newlines[path])

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"(?:Total:|总计:)\s*250\b", restore_output) is not None
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-1000:])
        print(restore_output[-1000:])

    print("\n=== VERDICT TABLE ===")
    all_ok = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_ok &= ok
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
        f"{'ALL DISCRIMINATING' if all_ok else 'NEEDS WORK'} "
        f"problems={problems} restore_ok={baseline_ok}"
    )
    return 0 if all_ok and baseline_ok and problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
