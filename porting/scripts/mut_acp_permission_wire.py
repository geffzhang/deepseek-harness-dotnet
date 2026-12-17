"""§1059 定向变异：approval/request → session/request_permission 真 wire。

只改 Dsh.Acp 的三个生产文件，只跑 Dsh.Acp.Tests。M1 打所有权门、
M2 打响应帧按 id 关联、M3 打广告选项 id、M4 打未知选项不得放行、
M5 打取消不是拒绝、M6 打客户端报错必须失败关闭。

⚠️ 与所有 Dsh.Acp 变异脚本共用工程，必须串行运行。
用法：python porting/scripts/mut_acp_permission_wire.py [--check|--only M1]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SOURCES = {
    "runtime": REPO / "src/Dsh.Acp/AcpBridgeRuntime.cs",
    "dispatcher": REPO / "src/Dsh.Acp/AcpJsonRpcDispatcher.cs",
    "wire": REPO / "src/Dsh.Acp/AcpPermissionWire.cs",
    "channel": REPO / "src/Dsh.Acp/AcpClientRequestChannel.cs",
}
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
RAWS = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

T1 = "AcpPermissionWireTests.AnAllowedOnceClientAnswerWritesTheRealRequestAndMapsBackToAllowedOnce"
T2 = "AcpPermissionWireTests.ClientSelectionsAndCancellationMapToTheUpstreamClosedVocabulary"
T3 = "AcpPermissionWireTests.AClientErrorResponseFailsTheQuestionClosed"
T4 = "AcpPermissionWireTests.UnownedAgentsAndCallLessRequestsNeverReachTheWire"
BY_FULL = {"Dsh.Acp.Tests." + name: name for name in (T1, T2, T3, T4)}
# xUnit v3 的失败行有两段：中文摘要行不带 [FAIL]，真正的 [FAIL] 行带
# `[xUnit.net 00:00:01.76]` 前缀。按后者抓，不能只认行首的方法名。
FAIL_RE = re.compile(
    r"\[xUnit\.net[^\]]*\]\s+"
    r"(Dsh\.Acp\.Tests\.AcpPermissionWireTests\.[A-Za-z0-9_.]+)"
    r"(?:\([^\n]*\))?\s+\[FAIL\]"
)

# M1：同 id 冒充者也拿得到真提问。
OWNERSHIP = (
    "        if (request.CallId is null\n"
    "            || !AcpOwnershipGate.Owns(agentOf(request.Agent.Id), request.Agent))\n"
)
OWNERSHIP_OFF = "        if (request.CallId is null)\n"

# M2：客户端响应帧不再按 id 结算，提问永远悬着。
RESPONSE = "                _ = clientRequests?.TryHandleResponse(frame);\n"
RESPONSE_OFF = "                _ = clientRequests is null;\n"

# M3：广告给客户端的选项 id 被改掉。
OPTION_ID = "        [\"optionId\"] = option.OptionId,\n"
OPTION_ID_OFF = "        [\"optionId\"] = option.OptionId + \"-mutant\",\n"

# M4：客户端回了个没广告过的 id，却被当成 allow-once。
UNKNOWN_ID = (
    "                AcpPermissionPolicy.AcpPermissionOutcome.Selected,\n"
    "                optionId.GetValue<string>());\n"
)
UNKNOWN_ID_OFF = (
    "                AcpPermissionPolicy.AcpPermissionOutcome.Selected,\n"
    "                AcpPermissionPolicy.AllowOnceOptionId);\n"
)

# M5：取消被压成拒绝，和上游那个封闭联合反着来。
CANCELLED = (
    "            return new AcpPermissionPolicy.AcpPermissionAnswer(\n"
    "                AcpPermissionPolicy.AcpPermissionOutcome.Cancelled);\n"
)
CANCELLED_OFF = (
    "            return new AcpPermissionPolicy.AcpPermissionAnswer(\n"
    "                AcpPermissionPolicy.AcpPermissionOutcome.Selected,\n"
    "                AcpPermissionPolicy.RejectOnceOptionId);\n"
)

# M6：客户端报错反而放行（最危险的一档）。
ERROR_FAILCLOSED = "            completion.TrySetException(new AcpRequestException(code, message));\n"
ERROR_FAILCLOSED_OFF = (
    "            _ = code;\n"
    "            _ = message;\n"
    "            completion.TrySetResult(new JsonObject\n"
    "            {\n"
    "                [\"outcome\"] = new JsonObject\n"
    "                {\n"
    "                    [\"outcome\"] = \"selected\",\n"
    "                    [\"optionId\"] = \"allow-once\",\n"
    "                },\n"
    "            });\n"
)

# (label, file_key, anchor, replacement, expected test names)
MUTATIONS: list[tuple[str, str, str, str, set[str]]] = [
    ("M1", "runtime", OWNERSHIP, OWNERSHIP_OFF, {T4}),
    ("M2", "dispatcher", RESPONSE, RESPONSE_OFF, {T1, T2, T3}),
    # ⚠️ 首轮期望集写了 {T1, T2}，实测只有 T1 红：M3 只改**广告**的选项 id，
    # 判据 T2 是直接回 allow-once 字面量、不按广告项挑 id，映射层因此不受影响。
    ("M3", "wire", OPTION_ID, OPTION_ID_OFF, {T1}),
    ("M4", "wire", UNKNOWN_ID, UNKNOWN_ID_OFF, {T2}),
    ("M5", "wire", CANCELLED, CANCELLED_OFF, {T2}),
    ("M6", "channel", ERROR_FAILCLOSED, ERROR_FAILCLOSED_OFF, {T3}),
]


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "-c", "Debug", "--no-restore", "--nologo",
         "-m:1", "-nodeReuse:false"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run_all() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            ["dotnet", "test", str(PROJECT), "-c", "Debug", "--no-build", "--no-restore",
             "--nologo", "-m:1", "-nodeReuse:false"],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=180,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return proc.returncode, proc.stdout + proc.stderr


def reds(output: str) -> set[str]:
    return {
        BY_FULL.get(full, full)
        for full in FAIL_RE.findall(output)
    }


def read(path: Path) -> str:
    with path.open("r", encoding="utf-8", newline="") as handle:
        return handle.read().replace("\r\n", "\n")


ORIGINAL_CRLF = {path: b"\r\n" in path.read_bytes() for path in SOURCES.values()}


def write(path: Path, text: str) -> None:
    raw = text.replace("\n", "\r\n") if ORIGINAL_CRLF[path] else text
    path.write_bytes(raw.encode("utf-8"))


def main() -> int:
    originals = {key: read(path) for key, path in SOURCES.items()}

    problems = 0
    for label, key, anchor, replacement, _ in MUTATIONS:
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
        for label, key, anchor, replacement, expected in mutations:
            write(SOURCES[key], originals[key].replace(anchor, replacement, 1))
            try:
                build_code, build_out = build()
                if build_code != 0:
                    rows.append((label, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{build_out[-1200:]}")
                    continue
                run_code, output = run_all()
                (RAWS / f"mut1059_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = (
                    "TIMEOUT" if run_code == -1
                    else "RED" if actual else "GREEN"
                )
                rows.append((label, expected, actual, verdict))
                print(f"{label} {verdict} n={len(actual)} actual={sorted(actual)}")
            finally:
                for restore_key, path in SOURCES.items():
                    write(path, originals[restore_key])
    finally:
        for restore_key, path in SOURCES.items():
            write(path, originals[restore_key])

    restore_code, build_out = build()
    restore_run, restore_output = run_all() if restore_code == 0 else (1, "")
    baseline_ok = (
        restore_code == 0
        and restore_run == 0
        and not reds(restore_output)
        and re.search(r"通过:\s*493", restore_output) is not None
    )
    if not baseline_ok:
        print(f"RESTORE build={restore_code} run={restore_run}\n{build_out[-800:]}\n{restore_output[-2000:]}")
    print(f"RESTORE build={restore_code} run={restore_run} baseline_ok={baseline_ok}")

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
