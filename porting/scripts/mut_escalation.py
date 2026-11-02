#!/usr/bin/env python3
"""B3.9j（沙箱升级面）的变异表。

每条变异是一个 (文件, 原文, 改后, 预期打红的判据名, 理由) 五元组。纪律同前几片：
`--check` 先验原文唯一；每条变异自己必须能编译；红不了就补判据、重写变异，
或者如实记 TIMEOUT/BUILD-FAILED 而不计覆盖。

⚠️ 与上一片不同的一条：`EscalationRules.Approver` 的 null 检查**删不掉**——
删了之后 `approval.Approver.AskAsync` 就是 CS8602（warnings as errors），编译器先红。
所以这一格用"两句文案互换"来打（M13），它判的是同一件事的两半在不在位上。

用法：
    python porting/scripts/mut_escalation.py --check     # 只验原文唯一性
    python porting/scripts/mut_escalation.py             # 全跑
    python porting/scripts/mut_escalation.py M3 M7       # 只跑指定几条
"""

import argparse
import pathlib
import re
import shutil
import subprocess
import sys
import tempfile

ROOT = pathlib.Path("E:/GitHub/deepseek-harness-dotnet")
SOURCE = "src/Dsh.Sandbox.Escalation/Escalation.cs"
TESTS = "test/Dsh.Sandbox.Escalation.Tests/Dsh.Sandbox.Escalation.Tests.csproj"
EXE = "test/Dsh.Sandbox.Escalation.Tests/bin/Debug/net11.0/Dsh.Sandbox.Escalation.Tests.exe"
CLASS = "Dsh.Sandbox.Escalation.Tests"

MUTATIONS = [
    # ── 严格更宽的阶梯 ────────────────────────────────────────────────────
    (
        "M1",
        SOURCE,
        "        SandboxMode.ReadOnly => [SandboxMode.WorkspaceWrite, SandboxMode.DangerFullAccess],",
        "        SandboxMode.ReadOnly => [SandboxMode.DangerFullAccess],",
        "ReadOnlyEscalatesToEitherWiderModeWhileWorkspaceWriteOnlyReachesFullAccess",
        "只读少了一级 ⇒ 从只读升不到工作区可写",
    ),
    (
        "M2",
        SOURCE,
        "        SandboxMode.WorkspaceWrite => [SandboxMode.DangerFullAccess],",
        "        SandboxMode.WorkspaceWrite => [SandboxMode.DangerFullAccess, SandboxMode.ReadOnly],",
        "ANarrowerOrUnsupportedTargetFailsClosedWithoutAsking",
        "阶梯不严（工作区可写可以\"升\"到只读）⇒ 更窄的目标被放行，判据挂在\"没有问过\"上",
    ),
    (
        "M3",
        SOURCE,
        "        _ => null,",
        "        _ => [],",
        "ReadOnlyEscalatesToEitherWiderModeWhileWorkspaceWriteOnlyReachesFullAccess",
        "阶梯到顶返回空列表而不是 null ⇒ \"到顶\"与\"这一步不给目标\"同形",
    ),
    # ── 目标词表 ──────────────────────────────────────────────────────────
    (
        "M4",
        SOURCE,
        "        SandboxMode.WorkspaceWrite,\n        SandboxMode.DangerFullAccess,\n    ];",
        "        SandboxMode.ReadOnly,\n        SandboxMode.WorkspaceWrite,\n"
        "        SandboxMode.DangerFullAccess,\n    ];",
        "TheTargetEnumIsTheClosedSetEverySessionCouldEscalateTo",
        "把只读也当成升级目标（B3.9g 的原缺陷）",
    ),
    # ── 配对校验 ──────────────────────────────────────────────────────────
    (
        "M5",
        SOURCE,
        "        if (sandboxPermissions is not null && justification is null)\n"
        "        {\n"
        '            throw new InvalidOperationException(\n'
        '                "invalid escalation: sandbox_permissions requires a justification");\n'
        "        }\n\n",
        "",
        "RejectsOneFieldWithoutTheOtherAndABlankJustification",
        "少了\"要模式必须给理由\"那一支",
    ),
    (
        "M6",
        SOURCE,
        "        if (justification is not null && sandboxPermissions is null)\n"
        "        {\n"
        '            throw new InvalidOperationException(\n'
        '                "invalid escalation: justification is only valid together with sandbox_permissions");\n'
        "        }\n\n",
        "",
        "RejectsOneFieldWithoutTheOtherAndABlankJustification",
        "少了\"孤零零的理由\"那一支",
    ),
    (
        "M7",
        SOURCE,
        "if (justification is not null && JsText.Trim(justification).Length == 0)",
        "if (justification is not null && justification.Trim().Length == 0)",
        "TreatsOnlyABomJustificationAsBlank",
        "空白判定换成 .NET 的 Trim ⇒ 只有 BOM 的理由成了\"非空\"",
    ),
    # ── 三段文案 ──────────────────────────────────────────────────────────
    (
        "M8",
        SOURCE,
        '        $"[sandbox: file access denied under {SandboxModes.ToWire(mode)} mode]";',
        '        $"[sandbox: file access denied under {mode} mode]";',
        "TheDenialMarkerNamesTheMode",
        "拒绝标记用枚举名而不是落盘拼法（read-only 会渲染成 ReadOnly）",
    ),
    (
        "M9",
        SOURCE,
        '        + " the approval prompt asks the user]";',
        '        + "]";',
        "TheHintMarkerNamesTheFamilySubject",
        "提示行少了末尾那句\"审批会问用户\"",
    ),
    (
        "M10",
        SOURCE,
        '        "The narrowest wider sandbox mode for a one-shot retry of the exact " + subject\n'
        '        + " the sandbox just denied; the retry asks the user for approval.";',
        '        "The narrowest wider sandbox mode for a one-shot retry of the exact action"\n'
        '        + " the sandbox just denied; the retry asks the user for approval.";',
        "ThePermissionsDescriptionNamesTheFamilySubject",
        "参数描述不接动作名词（写死 action）",
    ),
    # ── 审批编排的顺序 ────────────────────────────────────────────────────
    (
        "M11",
        SOURCE,
        "        if (string.Equals(requested, effective, StringComparison.Ordinal))\n"
        "        {\n"
        "            return request.EffectiveMode;\n"
        "        }\n\n",
        "",
        "RepeatingTheEffectiveModeSucceedsWithoutAskingForApproval",
        "重复当前模式不再早退 ⇒ 它落进\"不严格更宽\"，连通道都不需要的那次也抛了",
    ),
    (
        "M12",
        SOURCE,
        "        if (!SandboxModes.TryParse(requested, out var target) || wider is null"
        " || !wider.Contains(target))",
        "        if (!SandboxModes.TryParse(requested, out var target) || wider is null)",
        "ANarrowerOrUnsupportedTargetFailsClosedWithoutAsking",
        "严格更宽的守卫去掉 ⇒ 更窄的目标也走审批，判据挂在\"没有问过\"上",
    ),
    (
        "M13",
        SOURCE,
        '                $"sandbox escalation to \\"{requested}\\" requires approval,"\n'
        '                + " but no approval service is composed");\n'
        "        }\n\n"
        "        if (approval.Agent is null)\n"
        "        {\n"
        "            throw new InvalidOperationException(\n"
        '                $"sandbox escalation to \\"{requested}\\" requires approval,"\n'
        '                + " but the call has no agent to route it through");',
        '                $"sandbox escalation to \\"{requested}\\" requires approval,"\n'
        '                + " but the call has no agent to route it through");\n'
        "        }\n\n"
        "        if (approval.Agent is null)\n"
        "        {\n"
        "            throw new InvalidOperationException(\n"
        '                $"sandbox escalation to \\"{requested}\\" requires approval,"\n'
        '                + " but no approval service is composed");',
        "AMissingApprovalServiceAndAnAgentlessCallEachFailClosedWithDistinctText",
        "两句失败文案互换（删掉 null 检查是 CS8602，编译器先红）",
    ),
    (
        "M14",
        SOURCE,
        '            Reason = $"escalate sandbox to {requested}: {request.Justification}",',
        '            Reason = $"escalate sandbox: {request.Justification}",',
        "GrantsTheRequestedModeAskingThroughTheApproverWithTheAuditReason",
        "审计理由里丢了目标模式（授权的身份就不完整）",
    ),
    (
        "M15",
        SOURCE,
        '                Zh = $"允许本次操作使用 {requested} 权限：{request.Justification}",',
        '                Zh = $"允许本次操作使用 {requested} 权限: {request.Justification}",',
        "GrantsTheRequestedModeAskingThroughTheApproverWithTheAuditReason",
        "中文那句的全角冒号换成半角",
    ),
    (
        "M16",
        SOURCE,
        "            Signal = approval.Signal,",
        "            Signal = null,",
        "ForwardsTheCallSignalOnlyWhenTheToolHasOne",
        "不转发取消信号 ⇒ 调用被撤时挂着的审批撤不掉",
    ),
    (
        "M17",
        SOURCE,
        "            ApprovalOutcome.Rejected => throw new InvalidOperationException(\n"
        '                $"the user rejected escalating this {request.Subject} to \\"{requested}\\";"\n'
        '                + " it stays denied, so stop and explain instead of working around it"),',
        "            ApprovalOutcome.Rejected => target,",
        "MapsEachNonGrantOutcomeToItsDistinctVerbatimText",
        "被拒当成放行",
    ),
    (
        "M18",
        SOURCE,
        "            _ => throw new InvalidOperationException(\n"
        '                $"unknown approval outcome: {(int)outcome} is not part of the closed vocabulary"),',
        "            _ => target,",
        "AnOutcomeOutsideTheClosedVocabularyTripsTheExhaustivenessGuard",
        "词表之外的结局落回放行（上游的 assertNever 被拆掉）",
    ),
    (
        "M19",
        SOURCE,
        "            ApprovalOutcome.AllowedOnce => target,",
        "            ApprovalOutcome.AllowedOnce => request.EffectiveMode,",
        "GrantsTheRequestedModeAskingThroughTheApproverWithTheAuditReason",
        "批准后返回的是有效模式而不是请求的模式（等于没升）",
    ),
    (
        "M20",
        SOURCE,
        "        var effective = SandboxModes.ToWire(request.EffectiveMode);",
        "        var effective = SandboxModes.All.Contains(request.EffectiveMode)\n"
        "            ? SandboxModes.ToWire(request.EffectiveMode)\n"
        "            : request.EffectiveMode.ToString();",
        "RefusesAnOutOfRangeEffectiveModeInsteadOfInventingAWireSpelling",
        "词表外的有效模式用一个数字顶替落盘拼法",
    ),
    (
        "M21",
        SOURCE,
        "        if (sandboxPermissions is not null && justification is null)",
        "        if (sandboxPermissions is not null)",
        "AcceptsNeitherFieldOrBothWithANonEmptyJustification",
        "把\"缺理由\"写成\"有模式\" ⇒ 配对齐全的那一对也被拒"
        "（这是接受侧的对照，M5／M6 都只打在拒绝侧、碰不到它）",
    ),
]


def apply(source: str, old: str, new: str) -> str:
    if source.count(old) != 1:
        raise SystemExit(f"原文出现 {source.count(old)} 次，不是 1 次：{old[:60]!r}")
    return source.replace(old, new, 1)


def check() -> int:
    bad = 0
    for mid, path, old, new, expected, why in MUTATIONS:
        source = (ROOT / path).read_text(encoding="utf-8")
        count = source.count(old)
        mark = "OK " if count == 1 else "NG "
        if count != 1:
            bad += 1
        print(f"{mark}{mid} 原文出现 {count} 次  打 {expected}")
    print()
    print(f"{len(MUTATIONS)} 条，{bad} 条原文不唯一")
    return 1 if bad else 0


def build() -> bool:
    proc = subprocess.run(
        ["dotnet", "build", TESTS, "-v", "q", "--nologo"],
        cwd=ROOT,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=300,
    )
    if proc.returncode != 0:
        print((proc.stdout + proc.stderr)[-1500:])
    return proc.returncode == 0


def run_class() -> tuple[int, int, list[str], int, str]:
    """跑整份工程（**不带 `-class`**）。

    ⚠️ 第一版这里写的是 `-class Dsh.Sandbox.Escalation.Tests` —— 那是**命名空间**，不是类名，
    于是 xunit 一条用例都不选、汇总行报 `Total: 0`，而 `failed == 0` 就被判成 GREEN：
    **20 条变异 20 绿**。假绿的形状就摆在脸上（"全绿"本身不可能），只是要先想到去看汇总行。
    现在把整份跑（18 条、0.25 秒，比挑类还快），并把 `Total: 0` 直接判成"跑法坏了"。
    """
    proc = subprocess.run(
        [EXE],
        cwd=ROOT,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=300,
    )
    out = proc.stdout + proc.stderr
    names: list[str] = []
    for line in out.splitlines():
        line = line.strip()
        if "[FAIL]" in line:
            names.append(line.split("[FAIL]")[0].strip())

    # ⚠️ 汇总行必须用正则整行取，**不能**按逗号切成字段再找 `startswith("Total:")`：
    # 第一段是 `Dsh.Sandbox.Escalation.Tests  Total: 18`，它以工程名开头，
    # 于是 `total` 永远是 0、`failed` 反而正常。症状是"红得对、但报整数错"——
    # §211 记的那次「整份无汇总行」就是这个解析器 bug，不是测试进程的问题（§212 查明）。
    summary = re.search(
        r"Total: +(?P<total>[0-9]+), +Errors: +(?P<errors>[0-9]+), +Failed: +(?P<failed>[0-9]+),",
        out)
    if summary:
        total = int(summary.group("total"))
        failed = int(summary.group("failed"))
    else:
        total = failed = 0
    return total, failed, names, proc.returncode, out


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--check", action="store_true")
    parser.add_argument("only", nargs="*")
    args = parser.parse_args()
    if args.check:
        return check()

    selected = [m for m in MUTATIONS if not args.only or m[0] in args.only]
    red = green = broken = hung = 0
    hits: dict[str, list[str]] = {}
    apply_leftover: list[str] = []
    for mid, path, old, new, expected, why in selected:
        target = ROOT / path
        pristine = target.read_text(encoding="utf-8")
        backup = pathlib.Path(tempfile.mkstemp(suffix=".cs")[1])
        shutil.copyfile(target, backup)
        try:
            target.write_text(apply(pristine, old, new), encoding="utf-8", newline="\n")
            if not build():
                broken += 1
                print(f"{mid}: BUILD-FAILED  ({why})")
                continue
            try:
                total, failed, names, code, raw = run_class()
            except subprocess.TimeoutExpired:
                hung += 1
                print(f"{mid}: TIMEOUT  ({why})")
                continue
            if total == 0:
                # 跑法坏了（挑不到用例 / 进程崩了 / 无汇总行）。整轮没有意义，立即停。
                print(f"{mid}: ABORTED 退出码 {code}，无汇总行  ({why})")
                print(raw[-1500:])
                return 2
            hit = any(expected in name.split(".")[-1] for name in names)
            if failed > 0 and hit:
                red += 1
                for name in names:
                    hits.setdefault(name.split(".")[-1], []).append(mid)
                print(f"{mid}: RED {failed}/{total}  打中 {expected}")
            elif failed == 0:
                green += 1
                print(f"{mid}: GREEN 一条都没红  ({why})")
            else:
                green += 1
                print(f"{mid}: RED 但不是预期那条 {names}  预期 {expected}")
        finally:
            shutil.copyfile(backup, target)
            try:
                backup.unlink()
            except PermissionError:
                apply_leftover.append(str(backup))

    print()
    print(f"变异 {len(selected)} 条：红 {red} / 绿（未覆盖）{green} / 编译失败 {broken} / 挂住 {hung}")
    print(f"按去重判据名：{len(hits)} 条判据被打到")
    for name in sorted(hits):
        print(f"  {name}: {','.join(hits[name])}")
    if apply_leftover:
        print(f"⚠️ 有临时备份没删掉：{apply_leftover}")
    return 0 if green == 0 and broken == 0 and hung == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
