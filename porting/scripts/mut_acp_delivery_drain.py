"""§1043 定向变异：异步助手投递排空三条判据各有牙齿。

M2197 不等待在途投递（删掉排空块）→ T419/T420/T421
M2198 投递排空移到 session teardown 之后 → T420（顺序）
M2199 投递排空失败改重抛（跳过 owned 会话收口）→ T420/T421

用法：python porting/scripts/mut_acp_delivery_drain.py
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
HOST = REPO / "src/Dsh.Acp/AcpBridgeHost.cs"
TEARDOWN = REPO / "src/Dsh.Acp/AcpTeardownFailures.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"
EXE = REPO / "test/Dsh.Acp.Tests/bin/Debug/net11.0/Dsh.Acp.Tests.exe"
LOGDIR = Path(os.environ.get("TEMP", r"C://Windows//Temp"))

DELIVERY_BLOCK = """        // 异步助手投递（如 image 的 attachments.read）不随 prompt 取消而中断：
        // 它可能在 prompt 已 resolve cancelled 后仍在途，必须先排空再释放 session。
        // 排空失败只记告警，不能卡住 owned 会话收口。
        if (_deliveryDrainer is not null)
        {
            try
            {
                await _deliveryDrainer().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                DeliveryDrainWarning =
                    $"{AcpTeardownFailures.DeliveryDrainFailurePrefix}: {error.Message}";
            }
        }

"""
WHENALL = "        await Task.WhenAll(disposals).ConfigureAwait(false);"
TOSS = """                DeliveryDrainWarning =
                    $"{AcpTeardownFailures.DeliveryDrainFailurePrefix}: {error.Message}";"""
ABORT = """                DeliveryDrainWarning =
                    $"{AcpTeardownFailures.DeliveryDrainFailurePrefix}: {error.Message}";
                throw new InvalidOperationException("mutant abort owned teardown: " + error.Message);  // 变异 M2199"""

PREFIX = "    public const string DeliveryDrainFailurePrefix = \"assistant delivery drain failed\";"
PREFIX_MUT = "    public const string DeliveryDrainFailurePrefix = \"mutated prefix\";  // 变异 M2199b"


def skip_delivery(text: str) -> str:
    return text.replace(DELIVERY_BLOCK, "", 1)


def move_after(text: str) -> str:
    without = text.replace(DELIVERY_BLOCK, "", 1)
    return without.replace(WHENALL, WHENALL + "\n" + DELIVERY_BLOCK.rstrip("\n") + "\n", 1)


def toss_to_throw(text: str) -> str:
    return text.replace(TOSS, ABORT, 1)


def build() -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "--no-restore", "--no-incremental"],
        cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run() -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(EXE)],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=120,
        )
        return proc.returncode, proc.stdout + proc.stderr
    except subprocess.TimeoutExpired as error:
        return -1, (error.stdout or "") + (error.stderr or "")


FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def reds(output: str) -> set[str]:
    found = set()
    for full in FAIL_RE.findall(output):
        match = re.search(r"T\d+", full)
        if match:
            found.add(match.group(0))
    return found


def read(path: Path) -> tuple[str, str]:
    raw = path.read_bytes()
    return raw.decode("utf-8"), "\r\n" if b"\r\n" in raw else "\n"


def write(path: Path, text: str, newline: str) -> None:
    path.write_bytes(text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8"))


# M2198 把排空移到 teardown 之后：T419/T421 也依赖「排空先于释放」，
# 随之一起红属同一因 collateral，判别性由 T420（顺序）单独证明。
# M2199 只在失败注入档改变语义：T421 无失败、本就不该红，expected 只含 T420。
# 用「记录告警后抛新异常」而非 `throw;`/`throw error;`（后者触发编译门禁，不算有效变异）。
MUTATIONS = [
    ("M2197", HOST, skip_delivery, {"T419", "T420", "T421"}),
    ("M2198", HOST, move_after, {"T419", "T420", "T421"}),
    ("M2199", HOST, toss_to_throw, {"T420"}),
]


def main() -> int:
    originals = {p: read(p) for p in (HOST, TEARDOWN)}
    src, _ = originals[HOST]
    if src.count(DELIVERY_BLOCK) != 1 or src.count(TOSS) != 1 or src.count(WHENALL) != 1:
        print(f"ANCHOR delivery={src.count(DELIVERY_BLOCK)} toss={src.count(TOSS)} whenall={src.count(WHENALL)}")
        return 2

    rows = []
    try:
        for label, path, transform, expected in MUTATIONS:
            src, newline = read(path)
            mutated = transform(src)
            if mutated == src:
                rows.append((label, expected, set(), "NOOP"))
                print(f"{label} NOOP")
                continue
            write(path, mutated, newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, expected, set(), "INVALID_BUILD"))
                    print(f"{label} INVALID_BUILD\n{out[-1200:]}")
                    continue
                run_code, output = run()
                (LOGDIR / f"mut1043_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(output)
                verdict = "TIMEOUT" if run_code < 0 else "RED" if actual else "FAKE_GREEN"
                rows.append((label, expected, actual, verdict))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                for p, (orig, nl) in originals.items():
                    write(p, orig, nl)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0
        and run_code == 0
        and "Total: 476, Errors: 0, Failed: 0" in output
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-1200:])
        print(output[-1200:])

    ok = baseline_ok
    for label, expected, actual, verdict in rows:
        good = verdict == "RED" and expected <= actual
        ok &= good
        print(
            f"{label}: {verdict} missed={sorted(expected - actual)} "
            f"extra={sorted(actual - expected)} {'OK' if good else 'NOT-DISCRIMINATING'}"
        )
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
