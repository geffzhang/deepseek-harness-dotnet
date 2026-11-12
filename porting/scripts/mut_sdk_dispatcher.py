"""§390 定向变异：证明 SDK 方法分发器的 5 条判据各自能红。

与前四份同套纪律：锚点唯一 / `--no-incremental` / `finally` 按原始字节还原 /
显式 LF 读写 / 跑整个测试工程（22 条）/ `[FAIL]` 未映射全名计入 `extra`。

⚠️ 变异目标是 `src/Dsh.Sdk.Protocol/SdkRequestDispatcher.cs`（本片新增的分发骨架），
不是帧层 `JsonRpcLineTransport.cs`。

用法：python porting/scripts/mut_sdk_dispatcher.py
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SRC = REPO / "src/Dsh.Sdk.Protocol/SdkRequestDispatcher.cs"
PROJECT = REPO / "test/Dsh.Sdk.Protocol.Tests/Dsh.Sdk.Protocol.Tests.csproj"
EXE = REPO / "test/Dsh.Sdk.Protocol.Tests/bin/Debug/net11.0/Dsh.Sdk.Protocol.Tests.exe"

TESTS = {
    "T18": "SdkRequestDispatcherTests.RoutesAllSevenWireMethodsToTheirOwnHandlerInOrder",
    "T19": "SdkRequestDispatcherTests.RejectsEmptyAndNonStringResumeSessionIdsBeforeAnyHandler",
    "T20": "SdkRequestDispatcherTests.WaitRejectsNonStringSessionIdsButAdmitsAnEmptyOne",
    "T21": "SdkRequestDispatcherTests.WorkingDirectoryGetAndSetValidateDifferentParams",
    "T22": "SdkRequestDispatcherTests.UnknownMethodsAreRejectedWithoutTouchingAnyHandler",
}
BY_FULL = {"Dsh.Sdk.Protocol.Tests." + name: tid for tid, name in TESTS.items()}
FAIL_RE = re.compile(r"^\s+(Dsh\.Sdk\.Protocol\.Tests\.[A-Za-z0-9_.]+) \[FAIL\]", re.M)

RESUME_ANCHOR = (
    '                    RequiredNonEmpty(args, "sessionId", '
    '"session/resume requires a non-empty sessionId string"));'
)
WAIT_ANCHOR = (
    '                    RequiredString(args, "sessionId", '
    '"session/wait requires a sessionId string"));'
)
GET_ANCHOR = (
    '            case "session/working-directory/get":\n'
    "                return _handlers.GetWorkingDirectoryAsync(\n"
    '                    RequiredNonEmpty(args, "sessionId", '
    '"working-directory requests require a non-empty sessionId"));'
)

MUTATIONS: list[tuple[str, str, str, set[str]]] = [
    (
        # 错一个 method 字面量 ⇒ 七个路由整体错位。
        "M1",
        '            case "session/prompt":',
        '            case "session/promptX":',
        {"T18"},
    ),
    (
        # resume 丢掉「非空」校验。
        "M2",
        RESUME_ANCHOR,
        '                    RequiredString(args, "sessionId", '
        '"session/resume requires a non-empty sessionId string"));',
        {"T19"},
    ),
    (
        # 同一格的另一方向：校验消息字面量改掉。
        "M3",
        '"session/resume requires a non-empty sessionId string"));',
        '"session/resume needs a sessionId"));',
        {"T19"},
    ),
    (
        # wait 反向加上「非空」校验（上游只判 typeof）。
        "M4",
        WAIT_ANCHOR,
        '                    RequiredNonEmpty(args, "sessionId", '
        '"session/wait requires a sessionId string"));',
        {"T20"},
    ),
    (
        # working-directory set 缺 path 时静默兜底、不再拒绝。
        # ⚠️ 首版直接把 path 恒置空会同时红 T18（路由串 `set|main|/tmp` 也错位），
        # 是稳定 collateral ⇒ 按 §198 收窄落点：只在 args 里没有 path 时兜底，
        # 有 path 时仍读真实值，T18 逐位路由就保持绿。
        "M5",
        '                var path = RequiredString(args, "path", '
        '"working-directory set requires a path string");',
        '                var path = args["path"] is null\n'
        '                    ? string.Empty\n'
        '                    : RequiredString(args, "path", '
        '"working-directory set requires a path string");',
        {"T21"},
    ),
    (
        # working-directory get 丢掉 sessionId 非空校验（整段锚定，避开 set 的同款调用）。
        "M6",
        GET_ANCHOR,
        '            case "session/working-directory/get":\n'
        "                return _handlers.GetWorkingDirectoryAsync(\n"
        '                    RequiredString(args, "sessionId", '
        '"working-directory requests require a non-empty sessionId"));',
        {"T21"},
    ),
    (
        # 未知方法消息字面量改掉。
        "M7",
        '                    "unknown DeepSeek Harness SDK runtime method: " + method);',
        '                    "unknown SDK method: " + method);',
        {"T22"},
    ),
    (
        # 互补方向：未知方法不再拒绝，反而路由到 shutdown。
        "M8",
        '            default:\n'
        '                throw new InvalidOperationException(\n'
        '                    "unknown DeepSeek Harness SDK runtime method: " + method);',
        '            default:\n'
        '                return _handlers.ShutdownAsync();',
        {"T22"},
    ),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-incremental"],
        cwd=str(REPO),
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)],
            cwd=str(REPO),
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=60,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return proc.returncode, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {BY_FULL.get(full, full) for full in FAIL_RE.findall(output)}


def read_src() -> str:
    with SRC.open("r", encoding="utf-8", newline="") as handle:
        return handle.read()


def write_src(text: str) -> None:
    with SRC.open("w", encoding="utf-8", newline="\n") as handle:
        handle.write(text)


def main() -> int:
    original = read_src()

    problems = 0
    for label, anchor, replacement, _ in MUTATIONS:
        count = original.count(anchor)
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
    try:
        for label, anchor, replacement, expected in MUTATIONS:
            write_src(original.replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                actual = reds(output)
                verdict = "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} expected={sorted(expected)} actual={sorted(actual)}")
            finally:
                write_src(original)
    finally:
        write_src(original)

    restore_code, restore_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and "Failed: 0" in restore_output
        and "Total: 22" in restore_output
    )
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(restore_out[-1000:])
        print(restore_output[-1000:])

    print("\n=== VERDICT TABLE ===")
    all_discriminating = True
    red = green = other = 0
    for label, expected, actual, verdict in rows:
        missed = sorted(expected - actual)
        extra = sorted(actual - expected)
        ok = verdict == "RED" and not missed and not extra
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
