"""B3.9h 第二片（run_code 桥的 run() 前六步）的变异：6 条，每条必须让指定判据变红。

用法：python porting/scripts/mut_run_code_bridge.py [--check]

纪律（与 `mut_escalation_adapter.py` 同）：变异必须能编译；只跑一个类且断言 `Total > 0`；
还原后**强制重建**。⚠️ 变异只能落在 `ToolRuntime.cs` 里那一段，别去改测试。
"""

import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SRC = REPO / "src" / "Dsh.Tools" / "ToolRuntime.cs"
TEST_DIR = REPO / "test" / "Dsh.Tools.Tests"
PROJECT = TEST_DIR / "Dsh.Tools.Tests.csproj"
EXE = TEST_DIR / "bin" / "Debug" / "net11.0" / "Dsh.Tools.Tests.exe"
KLASS = "Dsh.Tools.Tests.RunCodeBridgeTests"

MUTATIONS = [
    (
        "B1",
        "把预算两条挪回升级参数之前（B3.9g 那一版的顺序）",
        """        // ③ 升级参数配对：**先于预算**（上游 run() 的第一句）。
        var sandboxPermissions = ArgText(args, "sandbox_permissions");
        var justification = ArgText(args, "justification");
        EscalationRules.ValidateArguments(sandboxPermissions, justification);

        // ④ 预算两条：先"这个运行时没有预算选项"，再"你给的预算不合法"——两件事两句话。
        if (args.ContainsKey("timeoutMs"))
        {
            if (runtime.Timeout is null)
            {
                throw new InvalidOperationException("timeoutMs is not available for this PTC runtime");
            }

            if (!IsPositiveFinite(args["timeoutMs"]))
            {
                throw new InvalidOperationException("invalid timeoutMs: expected a positive finite number");
            }
        }
""",
        """        if (args.ContainsKey("timeoutMs"))
        {
            if (runtime.Timeout is null)
            {
                throw new InvalidOperationException("timeoutMs is not available for this PTC runtime");
            }

            if (!IsPositiveFinite(args["timeoutMs"]))
            {
                throw new InvalidOperationException("invalid timeoutMs: expected a positive finite number");
            }
        }

        var sandboxPermissions = ArgText(args, "sandbox_permissions");
        var justification = ArgText(args, "justification");
        EscalationRules.ValidateArguments(sandboxPermissions, justification);
""",
        "RejectsEscalationArgumentsBeforeTheBudget",
    ),
    (
        "B2",
        "`地板缺失`那句丢掉后半截（与`你写错了`混成一句）",
        """                throw new InvalidOperationException("sandbox_permissions is not available for this PTC runtime");""",
        """                throw new InvalidOperationException("sandbox_permissions is not available");""",
        "RejectsAnEscalationOnARuntimeWithoutAStandingPolicy",
    ),
    (
        "B3",
        "读策略时不传代理（永远按无代理那一支解析）",
        """        var standingPolicy = runtime.SandboxMode is null ? null : ResolveSandboxPolicy(execution.Agent);""",
        """        var standingPolicy = runtime.SandboxMode is null ? null : ResolveSandboxPolicy(null);""",
        "KeepsTheStandingPolicyRootWhenTheEscalationIsApproved",
    ),
    (
        "B4",
        "无代理时也去要工作目录（丢掉`只在有代理时`那个条件）",
        """        var cwd = execution.Agent is { } agent ? await ResolveWorkingDirectory(agent, execution).ConfigureAwait(false) : null;""",
        """        var cwd = await ResolveWorkingDirectory(execution.Agent ?? new object(), execution).ConfigureAwait(false);""",
        "ResolvesThePolicyForAnAgentlessProgram",
    ),
    (
        "B5",
        "升级时不接审批通道（永远按`没有审批服务`失败关闭）",
        """                    Approver = SeamEscalationApprover.Peek(_ctx),""",
        """                    Approver = null,""",
        "KeepsTheStandingPolicyRootWhenTheEscalationIsApproved",
    ),
    (
        "B6",
        "派发前不再检查取消（**预计打不红**：外层管线已经拒掉取消的调用，双闸门）",
        """        CallSignal(execution).ThrowIfAborted();

        _ = policy;""",
        """        _ = policy;""",
        "StopsBeforeDispatchWhenTheCallIsAlreadyCancelled",
    ),
]


def shell(command, timeout=400):
    return subprocess.run(command, cwd=str(REPO), shell=True, capture_output=True,
                          text=True, encoding="utf-8", errors="replace", timeout=timeout)


def build():
    result = shell(f'dotnet build "{PROJECT}" --nologo')
    if result.returncode != 0:
        tail = "\n".join(result.stdout.strip().splitlines()[-5:])
        print(f"    ‼️ 构建失败：\n{tail}")
        return False
    return True


def run_class():
    out = shell(f'"{EXE}" -class {KLASS}', timeout=240).stdout
    total = failed = 0
    for line in out.splitlines():
        if "Total: " in line and "Failed: " in line:
            parts = line.split(",")
            total = int(parts[0].split("Total:")[1].strip())
            failed = int(parts[2].split("Failed:")[1].strip())
    return total, failed, [line.strip() for line in out.splitlines() if "[FAIL]" in line]


def main():
    original = SRC.read_text(encoding="utf-8")
    if "--check" in sys.argv:
        for row in MUTATIONS:
            print(f"  {row[0]}: 命中 {original.count(row[2])} 次")
        return 0 if all(original.count(row[2]) == 1 for row in MUTATIONS) else 3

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
            if number == "B6" and failed == 0:
                verdict = "NO-TEETH(双闸门，已记账)"
            elif total == 0:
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
        if not build():
            print("‼️ 还原后的重建失败")
            return 5

    print("\n===== 变异表 =====")
    for number, verdict in verdicts:
        print(f"{number}: {verdict}")
    reds = sum(1 for _, v in verdicts if v.startswith("RED"))
    greens = [number for number, verdict in verdicts if verdict in ("GREEN", "NO-TEETH(双闸门，已记账)")]
    print(f"\n红 {reds} / 绿 {len(greens)} / 共 {len(verdicts)}")
    if greens:
        print(f"没牙齿的：{greens}（GREEN 的必须在 §215 的缺口表里写清为什么）")
    # B6 是已记账的"双闸门"：外层管线先拒掉取消的调用，内层那句今天没有观察面。
    return 0 if reds >= len(MUTATIONS) - 1 and greens in ([], ["B6"]) else 4


if __name__ == "__main__":
    sys.exit(main())
