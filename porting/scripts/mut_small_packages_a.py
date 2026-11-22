r"""§553 定向变异：匿名用户 id ＋ 惰性加载（两个小包）。

只改 src/Dsh.Tools/AnonymousUserId.cs 与 LazyLoad.cs，只跑 Dsh.Tools.Tests.exe 的目标类。

M1 不按 home 分键（全部共享一个 memo 键）、M2 不 trim 持久值、M3 不校验 UUID 形状、
M4 排他创建失败后不重读赢家、M5 只读 home 时不返回 id、M6 缓存失败（改成 Lazy 语义）、
M7 成功之后仍重复加载。

用法：python porting/scripts/mut_small_packages_a.py [--check|--only M1]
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
    "anon": REPO / "src/Dsh.Tools/AnonymousUserId.cs",
    "lazy": REPO / "src/Dsh.Tools/LazyLoad.cs",
}
PROJECT = REPO / "test/Dsh.Tools.Tests/Dsh.Tools.Tests.csproj"
EXE = REPO / "test/Dsh.Tools.Tests/bin/Debug/net11.0/Dsh.Tools.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C:/Users/geffz/AppData/Local/Temp"))

ANON_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.AnonymousUserIdTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]", re.M)
LAZY_RE = re.compile(
    r"^\s+(Dsh\.Tools\.Tests\.LazyLoadTests\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]", re.M)
TAGS = {
    "CreatesPersistsAndReturnsABareUuidLineOnFirstUse": "T1187",
    "CreatesTheHomeDirectoryWhenMissing": "T1188",
    "ReturnsThePersistedIdOnSubsequentCallsToleratingSurroundingWhitespace": "T1189",
    "OverwritesACorruptFileWithAFreshId": "T1190",
    "AdoptsAConcurrentWinner": "T1191",
    "ReturnsAUsableIdWhenTheHomeCannotContainFiles": "T1192",
    "MemoizesPerResolvedHomeForTheProcessLifetime": "T1193",
    "KeepsDistinctHomesOnDistinctIds": "T1194",
    "ReadsTheProcessEnvironmentByDefault": "T1195",
    "CachesTheSuccessfulValueAndReturnsTheSameInstance": "T1196",
    "DoesNotCacheAFailedLoad": "T1197",
}

MEMO_KEY = "            Memo[file] = id;"
MEMO_KEY_OFF = '            Memo["shared"] = id;'
MEMO_SET = "            Memo[file] = id;"
MEMO_SET_OFF = '            Memo["shared"] = id;'
TRIM = "        var value = text.Trim();"
TRIM_OFF = "        var value = text;"
UUID_SHAPE = """        return UuidPattern().IsMatch(value) ? value : null;"""
UUID_SHAPE_OFF = """        return value.Length > 0 ? value : null;"""
WINNER = """                    id = ReadPersisted(file);
                    if (id is null)"""
WINNER_OFF = """                    id = created;
                    if (id is null)"""
READONLY = """                        id = created;
                    }
                }
            }"""
READONLY_OFF = """                        throw;
                    }
                }
            }"""
CACHE_FAILURE = """            Attempts += 1;
            // 失败时 `_value` 保持 null ⇒ 下次还会再试。这是本类唯一的"不缓存"点。
            var loaded = _load();"""
CACHE_FAILURE_OFF = """            Attempts += 1;
            // 模拟 `Lazy<T>`：第一次失败之后每次都抛同一个异常（不再调用加载器）。
            if (CachedFailure is { } cachedFailure) throw cachedFailure;
            T loaded;
            try
            {
                loaded = _load();
            }
            catch (Exception error)
            {
                CachedFailure = error;
                throw;
            }"""
CACHE_FIELD = """    private T? _value;"""
CACHE_FIELD_OFF = """    private T? _value;

    /// <summary>被缓存的失败（变异体专用：模拟 `Lazy<T>` 的异常缓存）。</summary>
    private static Exception? CachedFailure;"""

NO_CACHE = """            lock (_gate)
            {
                if (_value is not null) return _value;
            }"""
NO_CACHE_OFF = """            lock (_gate)
            {
                _ = _value;
            }"""

MUTATIONS = [
    ("M1", "anon", MEMO_KEY, MEMO_KEY_OFF, {"T1193"}),
    ("M2", "anon", TRIM, TRIM_OFF, {"T1189", "T1191"}),
    ("M3", "anon", UUID_SHAPE, UUID_SHAPE_OFF, {"T1190"}),
    ("M4", "anon", WINNER, WINNER_OFF, {"T1190", "T1191"}),
    ("M5", "anon", READONLY, READONLY_OFF, {"T1190", "T1192"}),
    ("M6", "lazy", CACHE_FAILURE, ((CACHE_FAILURE, CACHE_FAILURE_OFF), (CACHE_FIELD, CACHE_FIELD_OFF)), {"T1196", "T1197"}),
    ("M7", "lazy", NO_CACHE, NO_CACHE_OFF, {"T1196", "T1197"}),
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
            [str(EXE), "-class", "Dsh.Tools.Tests.AnonymousUserIdTests", "-class", "Dsh.Tools.Tests.LazyLoadTests"],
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
    for regex in (ANON_RE, LAZY_RE):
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
        if isinstance(replacement, tuple):
            for pair_old, _ in replacement:
                hit = originals[key].count(pair_old)
                if hit != 1:
                    print(f"ANCHOR {label}: pair expected 1 hit, got {hit}")
                    problems += 1
            continue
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
            if isinstance(replacement, tuple):
                # 多段变异：((段原, 段新), (段原2, 段新2), ...)
                mutated = originals[key]
                for pair_old, pair_new in replacement:
                    mutated = mutated.replace(pair_old, pair_new, 1)
            else:
                mutated = originals[key].replace(anchor, replacement, 1)
            write(SOURCES[key], mutated)
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-800:]}")
                    continue
                outs = [run_all() for _ in range(2)]
                (RAWS / f"mut553_{label}.log").write_text(outs[0][1], encoding="utf-8")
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
        and all("Total: 11" in text_out and "Failed: 0" in text_out for _, text_out in restore_outs)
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
