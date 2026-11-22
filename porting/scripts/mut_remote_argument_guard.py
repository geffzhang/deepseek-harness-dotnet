r"""§567 定向变异：参数准入（assertExactArguments ＋ validateArguments）。

只改 src/Dsh.Rpc.Contract/RemoteArgumentGuard.cs，只跑参数准入那个类。

M1 不拦多余字段、M2 不拦缺失必填、M3 lookup 也按"可缺"放行、
M4 只报第一类问题（缺或多二选一）、M5 按 args 顺序而非 descriptor 顺序返回、
M6 把 lookup 塞进 JSON 校验。

用法：python porting/scripts/mut_remote_argument_guard.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mut_support import build_source_only, install_output, locate_output  # noqa: E402

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"a": REPO / "src/Dsh.Rpc.Contract/RemoteArgumentGuard.cs"}
SOURCE_PROJECT = REPO / "src/Dsh.Rpc.Contract/Dsh.Rpc.Contract.csproj"
EXE = REPO / "test/Dsh.Rpc.Tests/bin/Debug/net11.0/Dsh.Rpc.Tests.exe"
TEST_OUTPUT = REPO / "test/Dsh.Rpc.Tests/bin/Debug/net11.0"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Rpc\.Tests\.RemoteArgumentGuardTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
TAGS = {
    "AcceptsAnExactMatch": "T1259",
    "RejectsAnExtraField": "T1260",
    "RejectsAMissingRequiredJsonField": "T1261",
    "AllowsAMissingFieldDeclaredAcceptsUndefined": "T1262",
    "NeverAllowsAMissingLookupId": "T1263",
    "AllowsAMissingLookupIdWhenItIsAlsoDeclaredAcceptsUndefined": "T1264",
    "ReportsBothProblemsInOneMessage": "T1265",
    "ValidatesInDescriptorOrderNotArgumentOrder": "T1266",
    "OmitsAbsentParametersFromTheValidatedList": "T1267",
    "SkipsLookupParametersWhenValidatingValues": "T1268",
    "KeepsJsonValuesUntouched": "T1269",
    "RejectsAnUndefinedJsonValue": "T1270",
}

EXTRA = """            if (!expected.Contains(key)) extra.Add(key);"""
EXTRA_OFF = """            _ = expected;"""

MISSING = """            if (parameter.AcceptsUndefined) continue;
            if (!args.ContainsKey(parameter.WireName)) missing.Add(parameter.WireName);"""
MISSING_OFF = """            if (parameter.AcceptsUndefined) continue;
            // 变异：不检查缺失。"""

LOOKUP = """            if (parameter.Source == RemoteParameterSource.Lookup)
            {
                if (!args.ContainsKey(parameter.WireName)) missing.Add(parameter.WireName);
                continue;
            }"""
LOOKUP_OFF = """            if (parameter.Source == RemoteParameterSource.Lookup)
            {
                // 变异：lookup 也按可缺放行。
                continue;
            }"""

CLAUSES = """        var clauses = new List<string>(2);
        if (missing.Count > 0) clauses.Add($"missing {Join(missing)}");
        if (extra.Count > 0) clauses.Add($"unexpected {Join(extra)}");"""
CLAUSES_OFF = """        var clauses = new List<string>(2);
        if (missing.Count > 0) clauses.Add($"missing {Join(missing)}");
        // 变异：只报第一类，多余字段被吞掉。"""

ORDER = """        foreach (var parameter in descriptor.Parameters)
        {
            if (parameter.Source == RemoteParameterSource.Lookup) continue;
            if (!args.TryGetValue(parameter.WireName, out var value)) continue;"""
ORDER_OFF = """        foreach (var pair in args)
        {
            var parameter = descriptor.Parameters.FirstOrDefault(p => p.WireName == pair.Key);
            if (parameter is null) continue;
            if (parameter.Source == RemoteParameterSource.Lookup) continue;
            var value = pair.Value;"""

SKIP_LOOKUP = """            if (parameter.Source == RemoteParameterSource.Lookup) continue;
            if (!args.TryGetValue(parameter.WireName, out var value)) continue;"""
SKIP_LOOKUP_OFF = """            if (!args.TryGetValue(parameter.WireName, out var value)) continue;"""

MUTATIONS = [
    ("M1", "a", EXTRA, EXTRA_OFF, {"T1260", "T1265"}),
    ("M2", "a", MISSING, MISSING_OFF, {"T1261", "T1265"}),
    ("M3", "a", LOOKUP, LOOKUP_OFF, {"T1263", "T1264"}),
    ("M4", "a", CLAUSES, CLAUSES_OFF, {"T1260", "T1265"}),
    ("M5", "a", ORDER, ORDER_OFF, {"T1266"}),
    ("M6", "a", SKIP_LOOKUP, SKIP_LOOKUP_OFF, {"T1268"}),
]


def build() -> tuple[int, str]:
    ok, output = build_source_only(REPO, SOURCE_PROJECT)
    if not ok:
        return 1, output
    try:
        install_output(locate_output(REPO, SOURCE_PROJECT, "Dsh.Rpc.Contract"), TEST_OUTPUT)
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
            [str(EXE), "-class", "Dsh.Rpc.Tests.RemoteArgumentGuardTests"],
            cwd=str(REPO), capture_output=True, text=True,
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
                (RAWS / f"mut567_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
    baseline_ok = (
        restore_code == 0
        and all(code == 0 for code, _ in restore_outs)
        and all("Total: 12" in text_out and "Failed: 0" in text_out for _, text_out in restore_outs)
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
