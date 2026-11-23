r"""§555 定向变异：SPA 静态服务的路由判定。

只改 src/Dsh.Tools/StaticRouteResolution.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 去掉方法检查、M2 不拒绝穿越、M3 用 '/' 拼后缀（Windows 坑）、M4 index 不识别 distRoot 本身、
M5 未知扩展名猜成 html、M6 权限错误算 miss。

用法：python porting/scripts/mut_static_route.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {"sr": REPO / "src/Dsh.Tools/StaticRouteResolution.cs"}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

FAIL_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.StaticRouteResolutionTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
    re.M,
)
TAGS = {
    "RejectsNonGetAndHeadWithMethodNotAllowed": "T1204",
    "AcceptsGetAndHead": "T1205",
    "RejectsTraversalAfterTheMethodCheck": "T1206",
    "RejectsAbsolutePathsOutsideTheRoot": "T1207",
    "ServesTheRootAndTheConfiguredIndexAsIndexResponses": "T1208",
    "ServesNestedFilesUnderTheRootWithoutCallingThemTraversal": "T1209",
    "MapsKnownExtensionsToTheirTypes": "T1210",
    "ShipsUnknownExtensionsAsOctetStream": "T1211",
    "TreatsAMissingFileAsA404ButNotAPermissionFailure": "T1212",
    "MatchesExtensionsCaseInsensitively": "T1213",
    "MimeForHandlesPathsWithoutAnExtension": "T1214",
}

METHOD_CHECK = """        if (!string.Equals(request.Method, "GET", StringComparison.Ordinal)
            && !string.Equals(request.Method, "HEAD", StringComparison.Ordinal))
        {
            return StaticRouteDecision.MethodNotAllowed();
        }"""
METHOD_CHECK_OFF = """        _ = request.Method;"""
TRAVERSAL = """        if (!underRoot) return StaticRouteDecision.Forbidden();"""
TRAVERSAL_OFF = """        _ = underRoot;"""
SEPARATOR = "        var separator = Path.DirectorySeparatorChar;"
SEPARATOR_OFF = "        var separator = '/';"
INDEX_ROOT = """        var isIndex = string.Equals(target, root, StringComparison.Ordinal)
            || string.Equals(target, request.DistIndex, StringComparison.Ordinal);"""
INDEX_ROOT_OFF = """        var isIndex = string.Equals(target, request.DistIndex, StringComparison.Ordinal);"""
UNKNOWN_MIME = "            : OctetStreamMime;"
UNKNOWN_MIME_OFF = "            : HtmlMime;"
MISS = "        return error is FileNotFoundException or DirectoryNotFoundException;"
MISS_OFF = "        return error is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException;"

MUTATIONS = [
    ("M1", "sr", METHOD_CHECK, METHOD_CHECK_OFF, {"T1204", "T1206"}),
    ("M2", "sr", TRAVERSAL, TRAVERSAL_OFF, {"T1206", "T1207"}),
    ("M3", "sr", SEPARATOR, SEPARATOR_OFF,
     {"T1205", "T1208", "T1209", "T1210", "T1211"}),
    ("M4", "sr", INDEX_ROOT, INDEX_ROOT_OFF, {"T1208"}),
    ("M5", "sr", UNKNOWN_MIME, UNKNOWN_MIME_OFF, {"T1211", "T1214"}),
    ("M6", "sr", MISS, MISS_OFF, {"T1212"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.StaticRouteResolutionTests"],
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
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut555_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 24" in text_out and "Failed: 0" in text_out for _, text_out in restore_outs)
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
