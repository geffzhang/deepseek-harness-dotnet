"""§727 定向变异：session lookup 的生产注册表、provider 与准入流水各自有牙齿。

M61 wire 名漂移 / M62 活会话解析成 null / M63 不摘掉 wire 字段 /
M64 允许重复注册 / M65 configure 可重复。

用法：python porting/scripts/mut_session_lookup.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
PROVIDER = REPO / "src/Dsh.AgentLoop/SessionLookupProvider.cs"
REGISTRY = REPO / "src/Dsh.Rpc.Host/LookupRegistry.cs"
RESOLVER = REPO / "src/Dsh.Rpc.Host/RemoteLookupResolver.cs"
PROJECT = REPO / "test/Dsh.AgentLoop.Tests/Dsh.AgentLoop.Tests.csproj"
EXE = REPO / "test/Dsh.AgentLoop.Tests/bin/Debug/net11.0/Dsh.AgentLoop.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

PREFIX = "Dsh.AgentLoop.Tests.SessionLookupTests."
TESTS = {
    "T2440": PREFIX + "T2440TheRegisteredLookupResolvesALiveSessionById",
    "T2441": PREFIX + "T2441AWireIdentityOfTheWrongShapeFailsLoudly",
    "T2442": PREFIX + "T2442TheRegistryRefusesDuplicateKeysAndDeclarationDrift",
    "T2443": PREFIX + "T2443ConfigureReplacesOnlyTheResolveAndCannotBeRepeated",
    "T2444": PREFIX + "T2444TheAdmissionPipelineSwapsTheLookupWireFieldForTheLiveSession",
}
BY_FULL = {name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.AgentLoop\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

WIRE = '    public const string WireName = "sessionId";'
WIRE_OFF = '    public const string WireName = "session";  // 变异 M61'
RESOLVE = "        return Task.FromResult<object?>(sessions.Get(new SessionId(text)));"
RESOLVE_OFF = "        return Task.FromResult<object?>(sessions.Get(new SessionId(\"mut-missing\")));  // 变异 M62"
REMOVE_WIRE = """            if (!string.Equals(parameter.Name, parameter.WireName, StringComparison.Ordinal))
            {
                resolved.Remove(parameter.WireName);
            }
"""
REMOVE_WIRE_OFF = """            // 变异 M63：不摘掉 wire 字段。
"""
DUPLICATE = """            if (_providers.ContainsKey(key))
            {
                throw new InvalidOperationException($"typert: lookup \\"{key}\\" is already registered");
            }
"""
DUPLICATE_OFF = """            // 变异 M64：允许重复注册。
"""
CONFIGURE = """            if (!_overrides.TryAdd(key, resolver))
            {
                throw new InvalidOperationException(
                    $"typert: lookup \\"{key}\\" resolver is already configured");
            }
"""
CONFIGURE_OFF = """            _overrides[key] = resolver;  // 变异 M65
"""

# (label, path, anchor, replacement, expected)
MUTATIONS: list[tuple[str, Path, str, str, set[str]]] = [
    ("M61", PROVIDER, WIRE, WIRE_OFF, {"T2440", "T2443", "T2444"}),
    ("M62", PROVIDER, RESOLVE, RESOLVE_OFF, {"T2440", "T2444"}),
    ("M63", RESOLVER, REMOVE_WIRE, REMOVE_WIRE_OFF, {"T2444"}),
    ("M64", REGISTRY, DUPLICATE, DUPLICATE_OFF, {"T2442"}),
    ("M65", REGISTRY, CONFIGURE, CONFIGURE_OFF, {"T2443"}),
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
            encoding="utf-8", errors="replace", timeout=180,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(output)}


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def adapt(text: str, newline: str) -> str:
    return text.replace("\r\n", "\n").replace("\n", newline)


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(adapt(text, newline))


def main() -> int:
    loaded = {path: read(path) for path in (PROVIDER, REGISTRY, RESOLVER)}
    originals = {path: loaded[path][0] for path in loaded}
    newlines = {path: loaded[path][1] for path in loaded}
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
                originals[path].replace(
                    adapt(anchor, newlines[path]), adapt(replacement, newlines[path]), 1),
                newlines[path],
            )
            touched.add(path)
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1500:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut727_{label}.log").write_text(output, encoding="utf-8")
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
        and re.search(r"(?:Total:|总计:)\s*580\b", restore_output) is not None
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
