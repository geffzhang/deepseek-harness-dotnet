r"""§556 定向变异：反馈条目规范化 ＋ MimeFor 直接覆盖。

只改 FeedbackRecordShape.cs 与 StaticRouteResolution.cs，只跑对应判据类。

M1 空文本存空串（而不是省略键）、M2 分类空串也存、M3 两者都空时抛异常、
M4 命令空白不拒绝、M5 拒绝文本缺 usage、M6 MimeFor 大小写敏感。

用法：python porting/scripts/mut_feedback_shape.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "fb": REPO / "src/Dsh.Tools/FeedbackRecordShape.cs",
    "sr": REPO / "src/Dsh.Tools/StaticRouteResolution.cs",
}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FB_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.FeedbackRecordShapeTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]", re.M)
SR_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.StaticRouteResolutionTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]", re.M)
TAGS = {
    "TrimsSurroundingWhitespaceFromTheText": "T1213",
    "OmitsTheTextFieldWhenTheTextIsBlankRatherThanStoringAnEmptyString": "T1214",
    "OmitsTheCategoryFieldWhenNoCategoryWasSupplied": "T1215",
    "KeepsAnEntryThatHasNeitherTextNorCategory": "T1216",
    "KeepsACategoryOnlyEntry": "T1217",
    "RejectsABlankCommandInput": "T1218",
    "AcceptsANonBlankCommandInput": "T1219",
    "NullCommandInputIsRejected": "T1220",
    "PublishesTheFixedCategoryOrder": "T1221",
    "MatchesExtensionsCaseInsensitively": "T1222",
    "MimeForHandlesPathsWithoutAnExtension": "T1223",
}

TEXT_OMIT = '        if (trimmed.Length > 0) payload["text"] = trimmed;'
TEXT_OMIT_OFF = '        payload["text"] = trimmed;'
CATEGORY_OMIT = '        if (!string.IsNullOrEmpty(category)) payload["category"] = category;'
CATEGORY_OMIT_OFF = '        payload["category"] = category ?? string.Empty;'
NEITHER = """        return payload;"""
NEITHER_OFF = """        if (payload.Count == 0) throw new InvalidOperationException("feedback must carry text or category");
        return payload;"""
COMMAND_CHECK = "        rawInput is not null && rawInput.Trim().Length > 0;"
COMMAND_CHECK_OFF = "        rawInput is not null;"
REFUSAL_TEXT = '        IsRecordableCommandInput(rawInput) ? null : $"Feedback text is required. {Usage}";'
REFUSAL_TEXT_OFF = '        IsRecordableCommandInput(rawInput) ? null : "invalid";'
MIME_CASE = 'MimeByExtension = new(StringComparer.OrdinalIgnoreCase)'
MIME_CASE_OFF = 'MimeByExtension = new(StringComparer.Ordinal)'

MUTATIONS = [
    ("M1", "fb", TEXT_OMIT, TEXT_OMIT_OFF, {"T1214", "T1216", "T1217"}),
    ("M2", "fb", CATEGORY_OMIT, CATEGORY_OMIT_OFF, {"T1215", "T1216"}),
    ("M3", "fb", NEITHER, NEITHER_OFF, {"T1214", "T1216"}),
    ("M4", "fb", COMMAND_CHECK, COMMAND_CHECK_OFF, {"T1218"}),
    ("M5", "fb", REFUSAL_TEXT, REFUSAL_TEXT_OFF, {"T1218"}),
    ("M6", "sr", MIME_CASE, MIME_CASE_OFF, {"T1222"}),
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


def run_all(key: str) -> tuple[int, str]:
    klass = ("Dsh.Tools.Tests.StaticRouteResolutionTests" if key == "sr"
             else "Dsh.Tools.Tests.FeedbackRecordShapeTests")
    try:
        proc = subprocess.run(
            [str(EXE), "-class", klass],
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
    for regex in (FB_RE, SR_RE):
        for method in regex.findall(output):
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
                outs = [run_all(key) for _ in range(2)]
                (RAWS / f"mut556_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
    restore_outs = ([run_all("fb") for _ in range(1)] + [run_all("sr") for _ in range(1)]
                    if restore_code == 0 else [(1, "")])
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Failed: 0" in text_out for _, text_out in restore_outs)
    )
    print(f"RESTORE build={restore_code} baseline_ok={baseline_ok}")

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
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
