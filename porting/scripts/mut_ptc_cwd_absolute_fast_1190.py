r"""§1190 加速版变异：cwd 绝对性对齐 Node path.isAbsolute（增量编译 + 受影响类过滤）。

按 §1188 固化纪律，仅 RESTORE 跑全量 Dsh.Tools.Tests.exe 兜底。
"""

from __future__ import annotations

from mut_fast_template import REPO, DEFAULT_FLAKY, run_mutations

NODE = REPO / "src/Dsh.Tools/NodePtcRuntime.cs"
PERSISTENT = REPO / "src/Dsh.Tools/PtcPersistentRuntime.cs"
LAUNCH = REPO / "src/Dsh.Tools/PtcLaunch.cs"

CLASSES = [
    "Dsh.Tools.Tests.NodePtcRuntimeTests",
    "Dsh.Tools.Tests.PtcPersistentRuntimeTests",
    "Dsh.Tools.Tests.PtcLaunchTests",
    "Dsh.Tools.Tests.PtcHostExecutionTests",
    "Dsh.Tools.Tests.PtcHostFailureTests",
    "Dsh.Tools.Tests.PtcHostLaunchTests",
    "Dsh.Tools.Tests.PtcHostProcessLauncherTests",
    "Dsh.Tools.Tests.PtcNativeOutputTests",
    "Dsh.Tools.Tests.PtcOsProcessTests",
    "Dsh.Tools.Tests.PtcPersistentDisposeOrderTests",
    "Dsh.Tools.Tests.PtcPersistentKernelHostTests",
    "Dsh.Tools.Tests.PtcPersistentPolicyAdmissionTests",
    "Dsh.Tools.Tests.PtcRealNodePersistentTests",
    "Dsh.Tools.Tests.PtcRealNodeProgramTests",
    "Dsh.Tools.Tests.PtcRealNodeProtocolTests",
    "Dsh.Tools.Tests.PtcVendoredAssetSeamTests",
]

NODE_RESOLVE = "NodePtcRuntimeTests.T3018ResolveValidatesCwdWithNodeIsAbsoluteSemantics"
NODE_RUN = "NodePtcRuntimeTests.T3020RunRejectsDriveRelativeCwdAndAcceptsRootRelative"
PERSISTENT_RESOLVE = "PtcPersistentRuntimeTests.T3019PersistentResolveValidatesCwdWithNodeIsAbsoluteSemantics"
PERSISTENT_RUN = "PtcPersistentRuntimeTests.T3021PersistentRunRejectsDriveRelativeCwdAndAcceptsRootRelative"

# A–D: 四处 cwd 校验各自退回 Path.IsPathFullyQualified；E: 放行 Windows drive-relative。
MUTATIONS = [
    (
        "M1190-A",
        NODE,
        "        if (!PtcLaunch.IsAbsoluteRemotePath(cwd))",
        "        if (!Path.IsPathFullyQualified(cwd))",
        {NODE_RESOLVE},
    ),
    (
        "M1190-B",
        NODE,
        "            if (!PtcLaunch.IsAbsoluteRemotePath(spec.Cwd) ||",
        "            if (!Path.IsPathFullyQualified(spec.Cwd) ||",
        {NODE_RUN},
    ),
    (
        "M1190-C",
        PERSISTENT,
        "        if (!PtcLaunch.IsAbsoluteRemotePath(cwd))",
        "        if (!Path.IsPathFullyQualified(cwd))",
        {PERSISTENT_RESOLVE},
    ),
    (
        "M1190-D",
        PERSISTENT,
        "        if (spec.Request.SandboxPolicy is not { } policy || !PtcLaunch.IsAbsoluteRemotePath(spec.Cwd) ||",
        "        if (spec.Request.SandboxPolicy is not { } policy || !Path.IsPathFullyQualified(spec.Cwd) ||",
        {PERSISTENT_RUN},
    ),
    (
        "M1190-E",
        LAUNCH,
        """        if (!Path.IsPathRooted(path)) return false;
        return !(path.Length >= 2 && path[1] == ':' &&
                 (path.Length == 2 || path[2] is not ('\\\\' or '/')));""",
        """        if (!Path.IsPathRooted(path)) return false;
        return true;""",
        {NODE_RESOLVE, NODE_RUN, PERSISTENT_RESOLVE, PERSISTENT_RUN},
    ),
]

raise SystemExit(run_mutations(
    log_prefix="mut1190fast",
    mutations=MUTATIONS,
    classes=CLASSES,
    collateral={
        # E 放行 drive-relative 后 §1187 的 bootstrapPath 守卫同时失效（同因）。
        "M1190-E": {
            "PtcLaunchTests.T3007RejectsDriveRelativeBootstrapPaths",
            "PtcLaunchTests.T3009ValidateConfigRejectsDriveRelativeLaunch",
        },
    },
    flaky=DEFAULT_FLAKY,
))
