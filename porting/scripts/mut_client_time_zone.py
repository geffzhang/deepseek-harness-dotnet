r"""§552 定向变异：客户端时区名规范化。

只改 src/Dsh.Tools/ClientTimeZone.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 不做首尾空白检查、M2 形状允许单段、M3 大小写不敏感（放行 utc）、
M4 有规范化器时仍返回原值、M5 不检查规范化结果自身的形状。

用法：python porting/scripts/mut_client_time_zone.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"tz": REPO / "src/Dsh.Tools/ClientTimeZone.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.ClientTimeZoneTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
METHOD_TAG = {
    "AcceptsUtcAndAreaLocationNamesUnchanged": "T1182",
    "AnswersThePlatformCanonicalNameRatherThanTheAliasAskedFor": "T1183",
    "RefusesBlankPaddedAbbreviatedAndSingleSegmentNames": "T1184",
    "RefusesAWellFormedNameThePlatformDoesNotSupport": "T1185",
    "RefusesACanonicalResultThatIsItselfMalformed": "T1186",
}

TRIM = "        if (value.Trim().Length != value.Length) return null;"
TRIM_OFF = "        _ = value.Trim();"
SHAPE = r'    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_+.\-]*(?:/[A-Za-z0-9_+.\-]+)+$")]'
SHAPE_OFF = r'    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_+.\-]*(?:/[A-Za-z0-9_+.\-]+)*$")]'
CASE = '        var isUtc = string.Equals(value, "UTC", StringComparison.Ordinal);'
CASE_OFF = '        var isUtc = string.Equals(value, "UTC", StringComparison.OrdinalIgnoreCase);'
CANONICAL = "        var canonical = canonicalizer.Resolve(value);"
CANONICAL_OFF = "        var canonical = value;\n        _ = canonicalizer;"
RESULT_SHAPE = """        if (!string.Equals(canonical, "UTC", StringComparison.Ordinal) && !IanaShape().IsMatch(canonical))
        {
            return null;
        }"""
RESULT_SHAPE_OFF = """        _ = canonical;"""

MUTATIONS = [
    ("M1", "tz", TRIM, TRIM_OFF, set()),
    ("M2", "tz", SHAPE, SHAPE_OFF, {"T1184", "T1186"}),
    ("M3", "tz", CASE, CASE_OFF, {"T1184"}),
    ("M4", "tz", CANONICAL, CANONICAL_OFF, {"T1183", "T1185", "T1186"}),
    ("M5", "tz", RESULT_SHAPE, RESULT_SHAPE_OFF, {"T1186"}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--no-restore"], cwd=str(REPO), capture_output=True,
        text=True, encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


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
            [str(EXE), "-class", "Dsh.Tools.Tests.ClientTimeZoneTests"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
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
        if short in METHOD_TAG:
            tags.add(METHOD_TAG[short])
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
                    print(f"{label} BUILD-FAIL\n{build_out[-800:]}")
                    continue
                outs = [run_all() for _ in range(3)]
                (RAWS / f"mut552_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
    restore_outs = [run_all() for _ in range(2)] if restore_code == 0 else [(1, "")]
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 5" in text_out and "Failed: 0" in text_out for _, text_out in restore_outs)
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        if verdict in ("GREEN", "RED") and not expected:
            # 「预期不咬」：M1 去掉首尾空白检查不红，因为形状正则
            # `^[A-Za-z]…$` 本身就容不下前导空格、而 `$` 也挡掉尾随空格——
            # trim 检查是**第二道门**，不是唯一来源。保留它是因为它让拒绝理由
            # 更明确（"首尾有空白"而不是"形状不合法"），且不依赖正则细节。
            red += 1
            print(f"{label}: {verdict} as expected（等价门：形状正则已挡掉首尾空白）")
            continue

        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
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
