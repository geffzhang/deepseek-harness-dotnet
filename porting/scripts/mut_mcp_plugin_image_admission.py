r"""§1094 变异：宿主侧 MCP 图片准入服务派生与工具执行身份路由解析。

判据：Dsh.Acp.Tests 623 条中本刀新增/触及的判据（含 §1093 共享媒体类型解析的既有判据）。
按用户口径只实跑本脚本必要子集，其余既有脚本未跑单列。
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
SRC_ACP = REPO / "src/Dsh.Acp"
LOGDIR = Path(os.environ.get("TEMP", "C:/Windows/Temp"))
ARTIFACTS = os.environ.get("DSH_MUT_ARTIFACTS")

TARGETS = {
    "acp": (
        REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj",
        "Dsh.Acp.Tests",
        623,
    ),
}


def exe_of(target: str) -> Path:
    _, name, _ = TARGETS[target]
    base = Path(ARTIFACTS) / f"bin/{name}/debug" if ARTIFACTS else REPO / f"test/{name}/bin/Debug/net11.0"
    return base / f"{name}.exe"


def t(target: str, name: str, method: str) -> str:
    return f"{name}.{method}"


PLUGIN = "AcpMcpPluginHostTests"
WIRING = "AcpAttachmentWiringTests"

MUTATIONS = [
    (
        "M1094-A",
        "acp",
        SRC_ACP / "AcpHostImageAdmission.cs",
        """        var provider = routed is not null ? routed.Provider : agent.Options.Provider;
        var model = routed is not null ? routed.Model : agent.Options.Model;""",
        """        var provider = routed is not null ? agent.Options.Provider : agent.Options.Provider;
        var model = routed is not null ? agent.Options.Model : agent.Options.Model;""",
        {
            t("acp", PLUGIN, "HostWiredPluginAdmitsImageThroughMountedStoreAndSessionRequestHeaderRoute"),
            t("acp", PLUGIN, "HostWiredPluginReportsModelWithoutImageInputAndDoesNotPersist"),
        },
    ),
    (
        "M1094-B",
        "acp",
        SRC_ACP / "AcpHostImageAdmission.cs",
        """        if (execution.Agent is not IAgent agent)
        {
            return null;
        }""",
        """        if (execution.Agent is not IAgent agent)
        {
            return new AcpAdmissionRoute("prov", "vision");
        }""",
        {t("acp", PLUGIN, "HostWiredPluginDiagnosesNonAgentExecutionRoute")},
    ),
    (
        "M1094-C",
        "acp",
        SRC_ACP / "AcpHostImageAdmission.cs",
        "        var mounted = store is { IsMounted: true };",
        "        var mounted = store is not null;",
        {t("acp", PLUGIN, "HostWiredPluginTreatsPlaceholderAttachmentStoreAsNotMounted")},
    ),
    (
        "M1094-D",
        "acp",
        SRC_ACP / "AcpHostImageAdmission.cs",
        "            LlmMounted: llm is not null,",
        "            LlmMounted: true,",
        {t("acp", PLUGIN, "HostWiredPluginDiagnosesImageWhenLlmServiceIsAbsent")},
    ),
    (
        "M1094-E",
        "acp",
        SRC_ACP / "AcpMcpPluginHost.cs",
        """        if (effectiveOptions.ImageAdmission is null)
        {
            // §1094：上游 resolveImageAdmission 在工具执行时读 ctx.get('attachments')／ctx.get('llm')；
            // 本仓在挂载端点从 agent 作用域解析一次真服务快照（作用域继承宿主服务），显式选项优先。
            effectiveOptions = effectiveOptions with
            {
                ImageAdmission = AcpHostImageAdmission.FromServices(
                    agentCtx.Get<AttachmentStore>(AttachmentStore.ServiceName, strict: false),
                    agentCtx.Get<LlmRuntime>(LlmRuntime.ServiceName, strict: false)),
            };
        }""",
        """        if (effectiveOptions.ImageAdmission is null && false)
        {
            effectiveOptions = effectiveOptions with
            {
                ImageAdmission = AcpHostImageAdmission.FromServices(
                    agentCtx.Get<AttachmentStore>(AttachmentStore.ServiceName, strict: false),
                    agentCtx.Get<LlmRuntime>(LlmRuntime.ServiceName, strict: false)),
            };
        }""",
        {
            t("acp", PLUGIN, "HostWiredPluginAdmitsImageThroughMountedStoreAndSessionRequestHeaderRoute"),
            t("acp", PLUGIN, "HostWiredPluginFallsBackToAgentOptionsRouteWhenNoRequestHeaderIsLogged"),
            t("acp", PLUGIN, "HostWiredPluginDiagnosesImageWhenLlmServiceIsAbsent"),
            t("acp", PLUGIN, "HostWiredPluginReportsModelWithoutImageInputAndDoesNotPersist"),
            t("acp", PLUGIN, "HostWiredPluginDiagnosesNonAgentExecutionRoute"),
        },
    ),
    (
        "M1094-F",
        "acp",
        SRC_ACP / "AcpMcpPluginHost.cs",
        """        var effectiveOptions = options ?? new AcpMcpPluginOptions();
        if (effectiveOptions.ImageAdmission is null)
        {""",
        """        var effectiveOptions = options ?? new AcpMcpPluginOptions();
        if (effectiveOptions.ImageAdmission is not null || true)
        {""",
        {
            t("acp", PLUGIN, "ExplicitImageAdmissionWinsOverHostDerivedServices"),
            t("acp", PLUGIN, "PluginPropagatesImageAdmissionToSyncedTools"),
        },
    ),
    (
        "M1094-G",
        "acp",
        SRC_ACP / "AcpHostImageAdmission.cs",
        """        var provider = routed is not null ? routed.Provider : agent.Options.Provider;
        var model = routed is not null ? routed.Model : agent.Options.Model;""",
        """        var provider = routed is not null ? routed.Provider : agent.Options.Provider;
        var model = routed is not null ? routed.Model : string.Empty;""",
        {t("acp", PLUGIN, "HostWiredPluginFallsBackToAgentOptionsRouteWhenNoRequestHeaderIsLogged")},
    ),
    (
        "M1094-H",
        "acp",
        SRC_ACP / "AcpHostImageAdmission.cs",
        '        "image/png" => ImageMediaType.Png,',
        '        "image/png" => ImageMediaType.Jpeg,',
        {
            t("acp", WIRING, "ProcessHostDerivesImageCapabilityAndPromptAdmissionFromMountedStore"),
            t("acp", PLUGIN, "HostWiredPluginAdmitsImageThroughMountedStoreAndSessionRequestHeaderRoute"),
            t("acp", PLUGIN, "HostWiredPluginFallsBackToAgentOptionsRouteWhenNoRequestHeaderIsLogged"),
        },
    ),
]

FAIL_RE = re.compile(r"^\s+([Dsh][A-Za-z0-9_.]+)(?:\([^)]*\))? \[FAIL\]", re.M)


def build(target: str) -> tuple[int, str]:
    project, _, _ = TARGETS[target]
    cmd = ["dotnet", "build", str(project), "--nologo", "--no-restore"]
    if not os.environ.get("DSH_MUT_INCREMENTAL"):
        cmd.append("--no-incremental")
    if ARTIFACTS:
        cmd += ["--artifacts-path", ARTIFACTS]
    proc = subprocess.run(
        cmd, cwd=str(REPO), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    return proc.returncode, proc.stdout + proc.stderr


def run(target: str) -> tuple[int, str]:
    try:
        proc = subprocess.run(
            [str(exe_of(target))], cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=180,
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return 0, proc.stdout + proc.stderr


def reds(target: str, output: str) -> set[str]:
    _, name, _ = TARGETS[target]
    prefix = f"{name}."
    result = set()
    for full in FAIL_RE.findall(output):
        found = full[len(prefix):] if full.startswith(prefix) else full
        result.add(found)
    return result


def read(path: Path) -> tuple[str, str]:
    with path.open("r", encoding="utf-8", newline="") as handle:
        text = handle.read()
    return text, "\r\n" if "\r\n" in text else "\n"


def write(path: Path, text: str, newline: str) -> None:
    with path.open("w", encoding="utf-8", newline="") as handle:
        handle.write(text.replace("\r\n", "\n").replace("\n", newline))


def main() -> int:
    originals = {p: read(p) for p in {entry[2] for entry in MUTATIONS}}
    for label, _, src, anchor, replacement, _ in MUTATIONS:
        if originals[src][0].count(anchor) != 1 or anchor == replacement:
            print(f"ANCHOR {label}: hits={originals[src][0].count(anchor)} noop={anchor == replacement}")
            return 2

    only = {arg for arg in sys.argv[1:] if arg.startswith("M")}
    rows = []
    try:
        for label, target, path, anchor, replacement, expected in MUTATIONS:
            if only and label not in only:
                continue
            original, newline = originals[path]
            write(path, original.replace(anchor, replacement, 1), newline)
            try:
                code, out = build(target)
                if code != 0:
                    rows.append((label, target, expected, set(), "BUILD-FAIL"))
                    print(f"{label} BUILD-FAIL\n{out[-1200:]}")
                    continue
                run_code, output = run(target)
                (LOGDIR / f"mut1094_{label}.log").write_text(output, encoding="utf-8")
                actual = reds(target, output)
                rows.append((label, target, expected, actual, "TIMEOUT" if run_code == -1 else "RED" if actual else "GREEN"))
                print(f"{label} actual={sorted(actual)} expected={sorted(expected)}")
            finally:
                write(path, original, newline)
    finally:
        for path, (original, newline) in originals.items():
            write(path, original, newline)

    restore_ok = True
    touched_targets = sorted({entry[1] for entry in MUTATIONS})
    for target in touched_targets:
        restore_code, restore_out = build(target)
        run_code, output = run(target) if restore_code == 0 else (1, "")
        _, name, total = TARGETS[target]
        baseline_ok = (
            restore_code == 0
            and run_code == 0
            and not reds(target, output)
            and f"Total: {total}," in output
        )
        print(f"RESTORE {target} build={restore_code} run={run_code} baseline_ok={baseline_ok}")
        if not baseline_ok:
            print(restore_out[-800:])
            print(output[-800:])
        restore_ok &= baseline_ok

    ok = restore_ok
    for label, _, expected, actual, verdict in rows:
        good = verdict == "RED" and expected == actual
        ok &= good
        print(f"{label}: {verdict} missed={sorted(expected-actual)} extra={sorted(actual-expected)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print(f"{'ALL DISCRIMINATING' if ok else 'NEEDS WORK'} restore_ok={restore_ok}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
