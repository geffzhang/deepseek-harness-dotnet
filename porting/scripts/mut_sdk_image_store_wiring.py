"""§747 定向变异：SDK 图片存储的服务解析与桌面挂载各有牙齿。

M119 SdkServer 不读 Context 服务 / M120 桌面不挂图片存储。

用法：python porting/scripts/mut_sdk_image_store_wiring.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SERVER = REPO / "src/Dsh.Sdk/SdkServer.cs"
HOST = REPO / "src/Dsh.Desktop.Host/DesktopHost.cs"
SDK_PROJECT = REPO / "test/Dsh.Sdk.Tests/Dsh.Sdk.Tests.csproj"
HOST_PROJECT = REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj"
SDK_EXE = REPO / "test/Dsh.Sdk.Tests/bin/Debug/net11.0/Dsh.Sdk.Tests.exe"
HOST_EXE = REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0/Dsh.Desktop.Host.Tests.exe"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

TESTS = {
    "T2543": "Dsh.Sdk.Tests.SdkServerImageStoreWiringTests.T2543ResolveImageStorePrefersTheExplicitArgument",
    "T2544": "Dsh.Sdk.Tests.SdkServerImageStoreWiringTests.T2544AnEmptyContextHasNoImageStore",
    "T2545": "Dsh.Desktop.Host.Tests.DesktopAgentLoopTests.T2545TheDesktopMountsTheSdkImageStore",
}
BY_FULL = {name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+) \[FAIL\]", re.M)

RESOLVE = "        return explicitStore ?? ctx.Get<ISdkImageStore>(SdkDirectoryImageStore.ServiceName, strict: false);"
RESOLVE_OFF = "        return explicitStore;  // 变异 M119：不读 Context 服务"
MOUNT = """        _ = ctx.Provide(
            SdkDirectoryImageStore.ServiceName,
            new SdkDirectoryImageStore(Path.Combine(workspace, ".sdk", "images")));"""
MOUNT_OFF = """        // 变异 M120：桌面不挂 SDK 图片存储"""

MUTATIONS: list[tuple[str, Path, Path, Path, str, str, set[str]]] = [
    ("M119", SERVER, SDK_PROJECT, SDK_EXE, RESOLVE, RESOLVE_OFF, {"T2543"}),
    ("M120", HOST, HOST_PROJECT, HOST_EXE, MOUNT, MOUNT_OFF, {"T2545"}),
]


def build(project: Path) -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(project), "--nologo", "--no-restore", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run(exe: Path) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(exe)], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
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
    originals = {path: read(path) for _, path, _, _, _, _, _ in MUTATIONS}
    problems = 0
    for label, path, _, _, anchor, replacement, _ in MUTATIONS:
        text, _ = originals[path]
        if text.count(anchor) != 1:
            print(f"ANCHOR {label}: expected 1 hit, got {text.count(anchor)}")
            problems += 1
        if anchor == replacement:
            print(f"NO-OP {label}")
            problems += 1
    if problems:
        return 2

    rows: list[tuple[str, set[str], set[str], str]] = []
    try:
        for label, path, project, exe, anchor, replacement, expected in MUTATIONS:
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                build_code, build_out = build(project)
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1000:]}")
                    continue
                run_code, output = run(exe)
                (RAWS / f"mut747_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_ok = True
    for project, exe, total in [
        (SDK_PROJECT, SDK_EXE, 128),
        (HOST_PROJECT, HOST_EXE, 29),
    ]:
        code, out = build(project)
        run_code, output = run(exe) if code == 0 else (1, "")
        ok = code == 0 and run_code == 0 and not reds(output) and re.search(rf"Total:\s*{total}\b", output)
        restore_ok &= bool(ok)
        print(f"RESTORE {exe.name}: build={code} run={run_code} ok={ok}")
        if not ok:
            print(out[-800:])
            print(output[-800:])

    print("\n=== VERDICT TABLE ===")
    all_ok = restore_ok
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
        all_ok &= ok
        print(f"{label}: {verdict} missed={missed} extra={extra} {'OK' if ok else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if all_ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if all_ok else 1


if __name__ == "__main__":
    sys.exit(main())
