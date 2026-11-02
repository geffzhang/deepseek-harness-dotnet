"""B3.9h 第一片（审批接缝适配器）的变异：5 条，每条必须让指定的判据变红。

用法：python porting/scripts/mut_escalation_adapter.py [--check]

纪律（与 `mut_escalation.py` 同）：
- 变异必须**能编译**，所以先 `--check` 确认片段唯一；
- 每条变异**只跑一个类**（`-class <完整类名>`，不是命名空间），并且断言 `Total: > 0`
  ——`Total: 0` 是"一条都没选"，不是"全绿"（§212 的假绿）；
- 还原之后 `touch` 一遍并**重新构建**（"还原不重建"已经骗过一次，§211）。

⚠️ 期望只写"哪个判据必须红"，不写"红几条"：一个因会打红几条判据是正常现象，
    但**至少要打红它点名的那一条**。
"""

import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SRC = REPO / "src" / "Dsh.Tools" / "EscalationApprovalAdapter.cs"
TEST_DIR = REPO / "test" / "Dsh.Tools.Tests"
PROJECT = TEST_DIR / "Dsh.Tools.Tests.csproj"
EXE = TEST_DIR / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe"
KLASS = "Dsh.Tools.Tests.EscalationApprovalAdapterTests"

# (编号, 说明, 原文片段, 替换片段, 必须变红的判据方法名)
MUTATIONS = [
    (
        "M1",
        "把本地化理由当审计理由递下去（`displayReason.en` 顶替 `reason`）",
        "seam.RequestToolApprovalAsync(ask.Agent, ask.ToolName, ask.CallId, ask.Reason, ask.Signal)",
        "seam.RequestToolApprovalAsync(ask.Agent, ask.ToolName, ask.CallId, ask.DisplayReason.En, ask.Signal)",
        "DropsTheLocalizedDisplayReasonAtTheAdapterBoundary",
    ),
    (
        "M2",
        "丢掉调用 id（审批记录与这次工具调用接不上）",
        "seam.RequestToolApprovalAsync(ask.Agent, ask.ToolName, ask.CallId, ask.Reason, ask.Signal)",
        "seam.RequestToolApprovalAsync(ask.Agent, ask.ToolName, null, ask.Reason, ask.Signal)",
        "ForwardsTheCallIdentityAndTheAuditReasonVerbatim",
    ),
    (
        "M3",
        "丢掉信号（取消到不了这次提问）",
        "seam.RequestToolApprovalAsync(ask.Agent, ask.ToolName, ask.CallId, ask.Reason, ask.Signal)",
        "seam.RequestToolApprovalAsync(ask.Agent, ask.ToolName, ask.CallId, ask.Reason, null)",
        "ForwardsTheCallIdentityAndTheAuditReasonVerbatim",
    ),
    (
        "M4",
        "没装审批服务时也给一个通道（把 `: null` 换成空壳）——升级面于是拿到一个"
        "永远问不出所以然的 approver，而它自己的失败关闭判据看不出区别",
        "            ? new SeamEscalationApprover(seam)\n            : null;",
        "            ? new SeamEscalationApprover(seam)\n            : new SeamEscalationApprover(null!);",
        "PeekReturnsNullWhenNoApprovalServiceIsMounted",
    ),
    (
        "M5",
        "`Peek` 查错了名字（升级提问与工具审批走不到同一条通道）",
        "ctx.Get<IToolApprovalSeam>(ToolRuntime.ApprovalServiceName, strict: false)",
        'ctx.Get<IToolApprovalSeam>("approval-service", strict: false)',
        "PeekFindsTheMountedSeamAndRoutesThroughIt",
    ),
]

DOTNET_ENV = ""


def shell(command, timeout=300):
    return subprocess.run(command, cwd=str(REPO), shell=True, capture_output=True,
                          text=True, encoding="utf-8", errors="replace", timeout=timeout)


def check_unique():
    text = SRC.read_text(encoding="utf-8")
    bad = [row[0] for row in MUTATIONS if text.count(row[2]) != 1]
    for row in MUTATIONS:
        print(f"  {row[0]}: 命中 {text.count(row[2])} 次")
    return not bad


def build():
    result = shell(f'dotnet build "{PROJECT}" --nologo')
    if result.returncode != 0:
        tail = "\n".join(result.stdout.strip().splitlines()[-6:])
        print(f"    ‼️ 构建失败：\n{tail}")
        return False
    return True


def run_class():
    result = shell(f'"{EXE}" -class {KLASS}', timeout=240)
    out = result.stdout
    total = 0
    failed = 0
    for line in out.splitlines():
        if "Total: " in line and "Failed: " in line:
            parts = line.split(",")
            total = int(parts[0].split("Total:")[1].strip())
            failed = int(parts[2].split("Failed:")[1].strip())
    red = [line.strip() for line in out.splitlines() if "[FAIL]" in line]
    return total, failed, red


def main():
    if "--check" in sys.argv:
        return 0 if check_unique() else 3

    pristine = Path(tempfile.gettempdir()) / "mut-adapter-pristine.cs"
    shutil.copy2(SRC, pristine)
    original = SRC.read_text(encoding="utf-8")
    verdicts = []
    try:
        for number, what, old, new, expected in MUTATIONS:
            if original.count(old) != 1:
                print(f"{number}: 片段命中 {original.count(old)} 次 ⇒ 作废")
                verdicts.append((number, "BAD-PATTERN"))
                continue
            SRC.write_text(original.replace(old, new), encoding="utf-8")
            if not build():
                verdicts.append((number, "BUILD-FAIL"))
                SRC.write_text(original, encoding="utf-8")
                continue
            total, failed, red = run_class()
            hit = any(expected in line for line in red)
            if total == 0:
                verdict = "ABORTED(total=0)"
            elif failed == 0:
                verdict = "GREEN"
            elif hit:
                verdict = f"RED({failed})"
            else:
                verdict = f"WRONG-TARGET({failed}: {red[:3]})"
            print(f"{number}: {what}\n    ⇒ {verdict}", flush=True)
            verdicts.append((number, verdict))
            SRC.write_text(original, encoding="utf-8")
    finally:
        SRC.write_text(original, encoding="utf-8")
        # 还原要重建：`git status` 看不出新文件被改过，而且"还原不重建"会拿旧产物报数。
        if not build():
            print("‼️ 还原后的重建失败，先修再往下")
            return 5

    print("\n===== 变异表 =====")
    for number, verdict in verdicts:
        print(f"{number}: {verdict}")
    reds = sum(1 for _, v in verdicts if v.startswith("RED"))
    print(f"\n红 {reds} / 绿 {sum(1 for _, v in verdicts if v == 'GREEN')} / "
          f"其它 {len(verdicts) - reds - sum(1 for _, v in verdicts if v == 'GREEN')}")
    return 0 if reds == len(MUTATIONS) else 4


if __name__ == "__main__":
    sys.exit(main())
