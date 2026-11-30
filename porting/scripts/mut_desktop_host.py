r"""§684 定向变异：桌面宿主真的把核心装起来了。

本片三条行为，各给至少一条能咬的变异：

- **插件入口**（`C397`）：`SystemPrompt` 有 `Plugin` 才装得上；`tools` 依赖它，
  于是它缺席的连锁反应是"工具全都装不上、启动一声不响地成功"。
- **配置逐格读**：只给一格时其余格走上游默认值（不是"给了配置就用配置"）。
- **宿主装配顺序**：`systemPrompt` → `tools` → `tool-fs`。

§685 又加了第二组：**启动参数与状态**（`DesktopBoot` / `DesktopStatus`）——M6–M9。
§686 加了第三组：**视图层的两支渲染**（`MainWindow.Apply`）——M10–M13。
§687 加了第四组：**桌面装上 agent-loop 六件套**——M14–M16。
§688 加了第五组：**真跑一轮并收窄出 ReadCard**——M17–M19。
§689 加了第六、七组：**多轮时间线不重放**与**五支事件的视图渲染**——M20–M23。
§690 加了第八组：**write/edit 的无损 JSON 边界与观测归属**——M24–M27。
§691 加了第九组：**沙箱升级审批链**——M28–M29（本片只登记，未重跑完整矩阵）。
§724 加了第十组：**C315 接缝真的挂进 Context**——M55：构造了但没 Provide，
T2426（接缝自身）全绿而 T2427（按工具层名字读回）红。

`test/Dsh.Architecture.Tests/UiIndependenceTests.cs` 那条护栏**不在变异表里**：它是判据本身，
"打一条判据看它会不会红"不是变异测试。它自己带了两个方向的自检——④ 负对照
（引 `Dsh.Desktop.Host` 必须**不算**违规，防规则被收窄成前缀匹配）、
⑤ 合成集合（`Dsh.Desktop.Shell` 这种陌生名字也必须被算出"带 UI"，防规则退化成只认一个名字）。
两者互为对方的"变异"。
"""

from __future__ import annotations

import re
import subprocess
import sys
import time
from dataclasses import dataclass, replace
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mut_support import (  # noqa: E402
    assert_tag_table_matches, baseline_ok as check_baseline, build_source_only,
    count_test_methods, install_output, locate_output,
)

REPO = Path(__file__).resolve().parents[2]


@dataclass(frozen=True)
class Suite:
    """一套「src 工程 → 测试工程」的配对。"""

    source_project: Path
    assembly: str
    test_project: Path
    test_output: Path
    exe: Path
    test_file: Path
    test_class: str
    tags: dict[str, str]

    @property
    def filter_class(self) -> str:
        """`-class` 要的是**全限定名**（只给短名会静默发现 0 条）。"""
        return f"{self.test_project.parent.name}.{self.test_class}"


PROMPT = Suite(
    source_project=REPO / "src/Dsh.SystemPrompt/Dsh.SystemPrompt.csproj",
    assembly="Dsh.SystemPrompt",
    test_project=REPO / "test/Dsh.SystemPrompt.Tests/Dsh.SystemPrompt.Tests.csproj",
    test_output=REPO / "test/Dsh.SystemPrompt.Tests/bin/Debug/net11.0",
    exe=REPO / "test/Dsh.SystemPrompt.Tests/bin/Debug/net11.0/Dsh.SystemPrompt.Tests.exe",
    test_file=REPO / "test/Dsh.SystemPrompt.Tests/PluginEntryTests.cs",
    test_class="PluginEntryTests",
    tags={
        "T2371TheServiceOnlyExistsAfterThePluginIsMounted": "T2371",
        "T2372ThePluginReadsConfigCellByCellAndFailsOnABadToolOrder": "T2372",
    },
)

HOST = Suite(
    source_project=REPO / "src/Dsh.Desktop.Host/Dsh.Desktop.Host.csproj",
    assembly="Dsh.Desktop.Host",
    test_project=REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj",
    test_output=REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0",
    exe=REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0/Dsh.Desktop.Host.Tests.exe",
    test_file=REPO / "test/Dsh.Desktop.Host.Tests/DesktopHostTests.cs",
    test_class="DesktopHostTests",
    tags={
        "T2368BootingRegistersTheFileToolsAndTheBackend": "T2368",
        "T2369BootWritesTheConfigWhenItIsMissing": "T2369",
        "T2370ARelativeWorkspaceIsRejected": "T2370",
    },
)

BOOT = Suite(
    source_project=REPO / "src/Dsh.Desktop.Host/Dsh.Desktop.Host.csproj",
    assembly="Dsh.Desktop.Host",
    test_project=REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj",
    test_output=REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0",
    exe=REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0/Dsh.Desktop.Host.Tests.exe",
    test_file=REPO / "test/Dsh.Desktop.Host.Tests/DesktopBootTests.cs",
    test_class="DesktopBootTests",
    tags={
        "T2373BothArgumentFormsAreAcceptedAndOmittedOnesFallBack": "T2373",
        "T2374AFailedBootBecomesAValueNotAnException": "T2374",
        "T2375TheBootCheckWritesTheRealToolTableAndExitsNonZeroOnFailure": "T2375",
        "T2376TheFailedBranchCarriesNoResidueOfTheSuccessfulOne": "T2376",
        # §693 加的自检判据此前漏进标签表；漏着会让它的 [FAIL] 被静默丢弃（§575）。
        "T2392TheToolCheckReallyRunsReadWriteAndEdit": "T2392",
    },
)

UI = Suite(
    source_project=REPO / "src/Dsh.Desktop/Dsh.Desktop.csproj",
    assembly="Dsh.Desktop",
    test_project=REPO / "test/Dsh.Desktop.Tests/Dsh.Desktop.Tests.csproj",
    test_output=REPO / "test/Dsh.Desktop.Tests/bin/Debug/net11.0",
    exe=REPO / "test/Dsh.Desktop.Tests/bin/Debug/net11.0/Dsh.Desktop.Tests.exe",
    test_file=REPO / "test/Dsh.Desktop.Tests/MainWindowTests.cs",
    test_class="MainWindowTests",
    tags={
        "T2377TheSuccessfulBranchShowsTheWorkspaceAndEveryToolName": "T2377",
        "T2378TheFailedBranchShowsOnlyTheReasonAndLeavesNoResidue": "T2378",
    },
)

LOOP = Suite(
    source_project=REPO / "src/Dsh.Desktop.Host/Dsh.Desktop.Host.csproj",
    assembly="Dsh.Desktop.Host",
    test_project=REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj",
    test_output=REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0",
    exe=REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0/Dsh.Desktop.Host.Tests.exe",
    test_file=REPO / "test/Dsh.Desktop.Host.Tests/DesktopAgentLoopTests.cs",
    test_class="DesktopAgentLoopTests",
    tags={
        "T2379AllSixInjectedServicesArePresentAfterBoot": "T2379",
        "T2380TheHostBootsWithoutAModelButTheFactoryIsStillThere": "T2380",
        "T2381AnInjectedAdapterIsRegisteredOnTheRealLlmRuntime": "T2381",
        "T2427TheWorkingDirectorySeamIsMountedUnderItsOwnNameAfterBoot": "T2427",
        "T2439TheDesktopMountsTheWorkingDirectoryTool": "T2439",
        "T2445TheDesktopMountsTheSessionLookupProvider": "T2445",
        "T2461TheDesktopMountsTheLlmRemoteAdapterUnderItsOwnName": "T2461",
        "T2494TheDesktopMountsTheForwardedEventBroker": "T2494",
        "T2545TheDesktopMountsTheSdkImageStore": "T2545",
        "T2546TheDesktopRegistersTheRealAgentFactory": "T2546",
    },
)

TURN = Suite(
    source_project=REPO / "src/Dsh.Desktop.Host/Dsh.Desktop.Host.csproj",
    assembly="Dsh.Desktop.Host",
    test_project=REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj",
    test_output=REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0",
    exe=REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0/Dsh.Desktop.Host.Tests.exe",
    test_file=REPO / "test/Dsh.Desktop.Host.Tests/DesktopTurnRunnerTests.cs",
    test_class="DesktopTurnRunnerTests",
    tags={
        "T2382OneTurnStreamsTextCallsReadAndNarrowsTheResultCard": "T2382",
        # 同文件里的两条新判据：本 suite 的变异打不到它们，但标签表必须覆盖文件里所有方法
        # （否则 `assert_tag_table_matches` 会指出"[FAIL] 会被静默丢掉"）。
        "T2386ARealWriteRoundTripsThroughTheLosslessJsonBoundary": "T2386",
        "T2387ARealEditRoundTripsThroughTheLosslessJsonBoundary": "T2387",
    },
)

SESSION_SUITE = Suite(
    source_project=REPO / "src/Dsh.Desktop.Host/Dsh.Desktop.Host.csproj",
    assembly="Dsh.Desktop.Host",
    test_project=REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj",
    test_output=REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0",
    exe=REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0/Dsh.Desktop.Host.Tests.exe",
    test_file=REPO / "test/Dsh.Desktop.Host.Tests/DesktopSessionTests.cs",
    test_class="DesktopSessionTests",
    tags={"T2383TwoTurnsAccumulateWithoutReplayingTheFirstOne": "T2383"},
)

TIMELINE = Suite(
    source_project=REPO / "src/Dsh.Desktop/Dsh.Desktop.csproj",
    assembly="Dsh.Desktop",
    test_project=REPO / "test/Dsh.Desktop.Tests/Dsh.Desktop.Tests.csproj",
    test_output=REPO / "test/Dsh.Desktop.Tests/bin/Debug/net11.0",
    exe=REPO / "test/Dsh.Desktop.Tests/bin/Debug/net11.0/Dsh.Desktop.Tests.exe",
    test_file=REPO / "test/Dsh.Desktop.Tests/MainWindowTimelineTests.cs",
    test_class="MainWindowTimelineTests",
    tags={
        "T2384TheFiveEventKindsRenderAsReadableRows": "T2384",
        "T2385AFailedBootHidesTheTimelineAndTheSendControls": "T2385",
        # §692 加的待决卡片判据同样漏在标签表外，补上才不会静默丢 [FAIL]。
        "T2391ThePendingApprovalShowsItsObjectReasonAndOutcome": "T2391",
    },
)


DESKTOP_TOOL_TAGS = {
    "T2382OneTurnStreamsTextCallsReadAndNarrowsTheResultCard": "T2382",
    "T2386ARealWriteRoundTripsThroughTheLosslessJsonBoundary": "T2386",
    "T2387ARealEditRoundTripsThroughTheLosslessJsonBoundary": "T2387",
}


def desktop_tool_suite(source_project: Path, assembly: str) -> Suite:
    """同一份桌面回合判据，换一个被变异的 src 工程。"""
    return Suite(
        source_project=source_project,
        assembly=assembly,
        test_project=REPO / "test/Dsh.Desktop.Host.Tests/Dsh.Desktop.Host.Tests.csproj",
        test_output=REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0",
        exe=REPO / "test/Dsh.Desktop.Host.Tests/bin/Debug/net11.0/Dsh.Desktop.Host.Tests.exe",
        test_file=REPO / "test/Dsh.Desktop.Host.Tests/DesktopTurnRunnerTests.cs",
        test_class="DesktopTurnRunnerTests",
        tags=dict(DESKTOP_TOOL_TAGS),
    )

WEDIT = desktop_tool_suite(REPO / "src/Dsh.Tools.Fs/Dsh.Tools.Fs.csproj", "Dsh.Tools.Fs")
# M24 与 M25 打的是两个不同源文件，必须有各自的 originals 缓存键。
EDITDEF = desktop_tool_suite(REPO / "src/Dsh.Tools.Fs/Dsh.Tools.Fs.csproj", "Dsh.Tools.Fs")
SCHED = desktop_tool_suite(REPO / "src/Dsh.AgentLoop/Dsh.AgentLoop.csproj", "Dsh.AgentLoop")
VALID = desktop_tool_suite(REPO / "src/Dsh.Tools/Dsh.Tools.csproj", "Dsh.Tools")

APPROVAL = replace(
    desktop_tool_suite(REPO / "src/Dsh.Tools.Fs/Dsh.Tools.Fs.csproj", "Dsh.Tools.Fs"),
    test_file=REPO / "test/Dsh.Tools.Fs.Tests/FsSandboxControllerTests.cs",
    test_project=REPO / "test/Dsh.Tools.Fs.Tests/Dsh.Tools.Fs.Tests.csproj",
    test_output=REPO / "test/Dsh.Tools.Fs.Tests/bin/Debug/net11.0",
    exe=REPO / "test/Dsh.Tools.Fs.Tests/bin/Debug/net11.0/Dsh.Tools.Fs.Tests.exe",
    test_class="FsSandboxControllerTests",
    tags={
        # 同文件里的既有判据也必须在表里，否则 [FAIL] 会被静默丢弃。
        "T2328ABareBackendAdvertisesNoEscalationAndResolvesNoPolicy": "T2328",
        "T2329AConfiningBackendAdvertisesTheThreeTargetsAndStampsTheStandingPolicy": "T2329",
        "T2330AConfiningBackendWithoutAPolicyServiceFailsLoudly": "T2330",
        "T2331ADenialIsRewrittenToTheSharedMarkerKeepingItsCode": "T2331",
        "T2332AnyOtherErrorPassesThroughAsTheSameObject": "T2332",
        "T2335AnApprovedEscalationOnlyOverridesTheMode": "T2335",
        "T2336ARejectedEscalationFailsBeforeAnyExecution": "T2332",
        "T2337RepeatingTheCurrentModeDoesNotAskAnyone": "T2337",
        "T2338TheApprovalBridgePassesEveryFieldThrough": "T2334",
    })

SUITES = {
    "prompt": PROMPT, "host": HOST, "boot": BOOT, "ui": UI,
    "loop": LOOP, "turn": TURN, "session": SESSION_SUITE, "timeline": TIMELINE,
    "wedit": WEDIT, "editdef": EDITDEF, "sched": SCHED, "valid": VALID,
    "approval": APPROVAL,
}

PROMPT_SOURCE = REPO / "src/Dsh.SystemPrompt/SystemPrompt.cs"
HOST_SOURCE = REPO / "src/Dsh.Desktop.Host/DesktopHost.cs"
BOOT_SOURCE = REPO / "src/Dsh.Desktop.Host/DesktopBoot.cs"
TURN_SOURCE = REPO / "src/Dsh.Desktop.Host/DesktopTurnRunner.cs"
SESSION_SOURCE = REPO / "src/Dsh.Desktop.Host/DesktopSession.cs"
WSOURCE = REPO / "src/Dsh.Tools.Fs/FsWriteToolDefinition.cs"
ESOURCE = REPO / "src/Dsh.Tools.Fs/FsEditToolDefinition.cs"
SANDBOX_SOURCE = REPO / "src/Dsh.Tools.Fs/FsSandboxController.cs"
SCHED_SOURCE = REPO / "src/Dsh.AgentLoop/ToolCallScheduler.cs"
VALID_SOURCE = REPO / "src/Dsh.Tools/JsonSchemaValueValidation.cs"
UI_SOURCE = REPO / "src/Dsh.Desktop/MainWindow.axaml.cs"

# M1：插件入口不造服务（等于"有 Plugin 但这个 Plugin 什么都不做"）——T2371/T2372。
MOUNT_OFF = """            _ = new SystemPrompt(ctx, ConfigOf(config));
            return Effect.None.Instance;"""
MOUNT_OFF_OFF = """            // 变异 M1：装上了，但没提供服务。
            _ = config;
            return Effect.None.Instance;"""

# M2：身份句那格的默认值翻成 false —— 这正是"给了配置就整份替换"的语义。
#     只给 personaSuffix 的部署会**悄悄丢掉**身份句——T2372。
IDENTITY_DEFAULT = """            IncludeHarnessIdentity = Bool(config, "includeHarnessIdentity", fallback: true),"""
IDENTITY_DEFAULT_OFF = """            // 变异 M2：没写那一格就当它是关。
            IncludeHarnessIdentity = Bool(config, "includeHarnessIdentity", fallback: false),"""

# M3：toolOrder 一律当"没配"——配置校验形同不存在，`toolOrder: []` 不再在装载时失败——T2372。
TOOL_ORDER = """            ToolOrder = config.TryGetValue("toolOrder", out var order)
                ? order as IReadOnlyList<string>
                : null,"""
TOOL_ORDER_OFF = """            // 变异 M3：忽略 toolOrder。
            ToolOrder = null,"""

# M4：宿主不挂 systemPrompt —— `tools` 的 fiber 永远停在 PENDING。
MOUNT_PROMPT = """        _ = await ctx.Plugin(PromptService.Plugin).AwaitAsync().ConfigureAwait(false);"""
MOUNT_PROMPT_OFF = """        // 变异 M4：不挂 systemPrompt（`tools` 会因此永远等下去）。"""

# M5：宿主不挂 tool-fs —— 宿主起得来、一个工具都没有。
MOUNT_FS_TOOLS = """        _ = await ctx.Plugin(FsTools.Plugin).AwaitAsync().ConfigureAwait(false);"""
MOUNT_FS_TOOLS_OFF = """        // 变异 M5：不挂 tool-fs。"""

# M6：`--name=value` 那支不再认（只认空格分隔）——T2373。
EQUALS_FORM = """            var prefix = name + "=";
            if (arg.StartsWith(prefix, StringComparison.Ordinal))
            {
                return arg[prefix.Length..];
            }"""
EQUALS_FORM_OFF = """            // 变异 M6：不认 `--name=value`。"""

# M7：失败不再变成值，直接抛给调用方——T2374。
CATCH_TO_VALUE = """            return DesktopStatus.Failed($"{error.GetType().Name}: {error.Message}");"""
CATCH_TO_VALUE_OFF = """            // 变异 M7：把失败抛给调用方（等于"双击没反应"）。
            throw;"""

# M8：自检永远报成功——T2375。
CHECK_CODE = """        return status.HasError ? 1 : 0;"""
CHECK_CODE_OFF = """        // 变异 M8：退出码永远是 0。
        return 0;"""

# M9：失败态还留着工作区——T2376。
FAILED_FACTORY = """    public static DesktopStatus Failed(string error) => new(string.Empty, [], error);"""
FAILED_FACTORY_OFF = """    // 变异 M9：失败态留一个占位工作区。
    public static DesktopStatus Failed(string error) => new("unknown", [], error);"""

# M10：失败时不再藏工作区那一行（只藏原因 ＝ 残影）——T2378。
HIDE_ROWS = """        WorkspaceText.IsVisible = !status.HasError;
        ToolsText.IsVisible = !status.HasError;"""
HIDE_ROWS_OFF = """        // 变异 M10：另外两行不藏。
        WorkspaceText.IsVisible = true;
        ToolsText.IsVisible = true;"""

# M11：失败时文本不清空（藏着但带残字）——T2378。
CLEAR_TEXT = """        WorkspaceText.Text = status.HasError ? string.Empty : $"工作区：{status.Workspace}";"""
CLEAR_TEXT_OFF = """        // 变异 M11：失败时留着工作区那行文本。
        WorkspaceText.Text = $"工作区：{status.Workspace}";"""

# M12：标题永远像成功——T2378。
HEADLINE = """        Headline.Text = status.HasError ? "dsh desktop — 核心没装起来" : "dsh desktop";"""
HEADLINE_OFF = """        // 变异 M12：标题永远像成功。
        Headline.Text = "dsh desktop";"""

# M13：工具那一行丢掉个数——T2377。
TOOL_COUNT = """            : $"工具（{status.Tools.Count}）：{string.Join(" · ", status.Tools)}";"""
TOOL_COUNT_OFF = """            // 变异 M13：不显示个数。
            : $"工具：{string.Join(" · ", status.Tools)}";"""

# M14/M15：六件套少装一件——`AgentLoop.Plugin` 的 fiber 静默停在 PENDING，
# 宿主随后**显式读一次工厂**才把它抓出来。三条判据都要 boot，所以一起红（§628 共同依赖）。
MOUNT_SESSIONS = """        _ = await ctx.Plugin(SessionStore.Plugin).AwaitAsync().ConfigureAwait(false);"""
MOUNT_SESSIONS_OFF = """        // 变异 M14：不装 sessions（`agentLoop` 会停在 PENDING）。"""
MOUNT_AGENTS = """        _ = await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync().ConfigureAwait(false);"""
MOUNT_AGENTS_OFF = """        // 变异 M15：不装 agents。"""
REGISTER_ADAPTER = """            _ = llm.RegisterAdapter([registration.Provider], registration.Adapter);"""
REGISTER_ADAPTER_OFF = """            // 变异 M16：不注册适配器（注入缝形同虚设）。
            _ = registration;"""

# M17：把落盘参数原文直接交给 `PresentResult` —— `DefineTool` 的 `Validate(args)` 会软退化成 null。
PARSED_ARGS = """            : JsonNodes.From(JsonNode.Parse(call.Arguments));"""
PARSED_ARGS_OFF = """            // 变异 M17：不解析参数。
            : call.Arguments;"""

# M18：卡片一律当失败——`PresentResult` 第一格就把 null 返回。
ERROR_FLAG = """            new ToolResult([], result.Error is not null, result.Meta));"""
ERROR_FLAG_OFF = """            // 变异 M18：一律标成失败。
            new ToolResult([], true, result.Meta));"""

# M19：不发回合结束事件。
COMPLETED = """                    Append(new DesktopTurnEvent.Completed());"""
COMPLETED_OFF = """                    // 变异 M19：不发完成事件。"""

# M20：第二轮把整份事件并进时间线（Appending 旧事件） ⇒ T2383。
FRESH_ONLY = """        var fresh = _runner.Events().Skip(before).ToArray();"""
FRESH_ONLY_OFF = """        // 变异 M20：把整份事件再并一遍（第一轮会显示两次）。
        var fresh = _runner.Events().ToArray();"""

# M21：每段增量各占一行（模型换分块策略，界面文案就变了） ⇒ T2384。
MERGE_DELTA = """                    pending.Append(delta.Text);"""
MERGE_DELTA_OFF = """                    // 变异 M21：不合并增量。
                    Flush();
                    AddRow($"模型：{delta.Text}", "stream");"""

# M22：成功态也藏起时间线 ⇒ T2385 的正对照红。
SHOW_TIMELINE = """        Timeline.IsVisible = !status.HasError;"""
SHOW_TIMELINE_OFF = """        // 变异 M22：时间线永远不显示。
        Timeline.IsVisible = false;"""

# M23：没有会话也给发送按钮 ⇒ T2385。
SEND_GATE = """        var canSend = !status.HasError && _session is not null;"""
SEND_GATE_OFF = """        // 变异 M23：不管有没有会话都给按钮。
        var canSend = !status.HasError;"""

# M24/M25：write/edit 的 Execute 把 C# 记录原样交回 ⇒ INVALID_TOOL_OUTPUT。
WRITE_JSON = """                return ToJson(result);"""
WRITE_JSON_OFF = """                // 变异 M24：回到 C# 记录（撞无损 JSON 边界）。
                return result;"""
EDIT_JSON_OFF = """                // 变异 M25：回到 C# 记录。
                return result;"""

# M26：调度器不把会话身份交给工具执行 ⇒ 先读后写那条观测链断掉。
OBSERVATION_OWNER = """                    AgentSession: _session)))"""
OBSERVATION_OWNER_OFF = """                    // 变异 M26：观测归属为空。
                    AgentSession: null)))"""

# M27：required 字段不认显式 null 分支 ⇒ write 创建时 before=null 被误判为"没给"。
NULL_BRANCH = """                                        && NullBranchProbe.AdmitsNull(childSchema)));"""
NULL_BRANCH_OFF = """                                        && false));"""

# M28：升级分支不接审批（回到 C394 的旧失败）⇒ T2331。
APPROVE_CALL = """        var approved = await EscalationRules.ApproveAsync(request, approval).ConfigureAwait(false);"""
APPROVE_CALL_OFF = """        // 变异 M28：升级分支不接审批。
        var approved = standing!.Mode;"""

# M29：有效模式被写死 ⇒ 重复当前模式也要问人 ⇒ T2333。
EFFECTIVE_MODE = """            EffectiveMode = standing!.Mode,"""
EFFECTIVE_MODE_OFF = """            // 变异 M29：有效模式写死，重复检查失效。
            EffectiveMode = SandboxMode.ReadOnly,"""

# M55：接缝构造了但不挂进 Context —— T2426 只测类本身照样绿，
# 工具层按 `workingDirectory.seam` 取回时空手，T2427 红。
SEAM_PROVIDE = """        _ = ctx.Provide(AgentWorkingDirectorySeam.ServiceName, workingDirectorySeam);"""
SEAM_PROVIDE_OFF = """        // 变异 M55：构造了但没 Provide（工具层按名字取不到）。
        _ = workingDirectorySeam;"""

# M56：桌面不挂 tool-working-directory —— 服务与接缝都在，但模型看不到这个工具。
MOUNT_WD_TOOL = """        _ = await ctx.Plugin(WorkingDirectoryTools.Plugin).AwaitAsync().ConfigureAwait(false);"""
MOUNT_WD_TOOL_OFF = """        // 变异 M56：不挂 working_directory 工具。"""

# M60：不装生产 lookup 注册表——provider 插件静默停在 PENDING，真宿主按名字读不到。
INSTALL_LOOKUPS = """        _ = LookupRegistry.Install(ctx);"""
INSTALL_LOOKUPS_OFF = """        // 变异 M60：不装生产 lookup 注册表。"""

# M77：桌面不挂 llm.remote 适配器——真 LlmRuntime 还在，但远端按独立名字读不到。
MOUNT_LLM_REMOTE = """        _ = ctx.Provide(LlmRemoteServiceAdapter.ServiceName, new LlmRemoteServiceAdapter(llm));"""
MOUNT_LLM_REMOTE_OFF = """        // 变异 M77：不挂 llm 远端适配器。"""

MOUNT_EVENTS = """        var remoteEvents = new RemoteEventBroker();
        _ = ctx.Provide(RemoteEventBridge.ServiceName, remoteEvents);
        _ = RemoteEventBridge.Install(
            ctx,
            remoteEvents,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));"""
MOUNT_EVENTS_OFF = """        // 变异 M93：不挂转发事件代理。"""

MUTATIONS = [
    ("M1", "prompt", PROMPT_SOURCE, MOUNT_OFF, MOUNT_OFF_OFF, {"T2371", "T2372"}),
    ("M2", "prompt", PROMPT_SOURCE, IDENTITY_DEFAULT, IDENTITY_DEFAULT_OFF, {"T2372"}),
    ("M3", "prompt", PROMPT_SOURCE, TOOL_ORDER, TOOL_ORDER_OFF, {"T2372"}),
    ("M4", "host", HOST_SOURCE, MOUNT_PROMPT, MOUNT_PROMPT_OFF, {"T2368", "T2369"}),
    ("M5", "host", HOST_SOURCE, MOUNT_FS_TOOLS, MOUNT_FS_TOOLS_OFF, {"T2368"}),
    ("M6", "boot", BOOT_SOURCE, EQUALS_FORM, EQUALS_FORM_OFF, {"T2373"}),
    # M7 打红两条：`Check` 建在 `Run` 上——`Run` 一旦抛，自检的失败分支也跟着抛，
    # 那一行断言（`Assert.Equal(1, failed)`）就永远走不到。共同依赖，照实写全（§628）。
    ("M7", "boot", BOOT_SOURCE, CATCH_TO_VALUE, CATCH_TO_VALUE_OFF, {"T2374", "T2375"}),
    ("M8", "boot", BOOT_SOURCE, CHECK_CODE, CHECK_CODE_OFF, {"T2375"}),
    # M9 打红两条：T2376 直接判 `Failed` 的三个字段，T2374 判的是 `Run` 走失败分支后的形态
    # ——两者**共用同一个工厂**。照实写全，不假装影响面只有一条（§628）。
    ("M9", "boot", BOOT_SOURCE, FAILED_FACTORY, FAILED_FACTORY_OFF, {"T2374", "T2376"}),
    ("M10", "ui", UI_SOURCE, HIDE_ROWS, HIDE_ROWS_OFF, {"T2378"}),
    ("M11", "ui", UI_SOURCE, CLEAR_TEXT, CLEAR_TEXT_OFF, {"T2378"}),
    ("M12", "ui", UI_SOURCE, HEADLINE, HEADLINE_OFF, {"T2378"}),
    ("M13", "ui", UI_SOURCE, TOOL_COUNT, TOOL_COUNT_OFF, {"T2377"}),
    ("M14", "loop", HOST_SOURCE, MOUNT_SESSIONS, MOUNT_SESSIONS_OFF, {"T2379", "T2380", "T2381"}),
    ("M15", "loop", HOST_SOURCE, MOUNT_AGENTS, MOUNT_AGENTS_OFF, {"T2379", "T2380", "T2381"}),
    ("M16", "loop", HOST_SOURCE, REGISTER_ADAPTER, REGISTER_ADAPTER_OFF, {"T2381"}),
    # M17/M18 打的是**所有回合共用**的参数解析／错误标记：T2386/T2387 也走这条 runner，
    # 所以三条一起红。照实写全（§628 共同依赖）。
    ("M17", "turn", TURN_SOURCE, PARSED_ARGS, PARSED_ARGS_OFF, {"T2382", "T2386", "T2387"}),
    ("M18", "turn", TURN_SOURCE, ERROR_FLAG, ERROR_FLAG_OFF, {"T2382", "T2386", "T2387"}),
    ("M19", "turn", TURN_SOURCE, COMPLETED, COMPLETED_OFF, {"T2382"}),
    ("M20", "session", SESSION_SOURCE, FRESH_ONLY, FRESH_ONLY_OFF, {"T2383"}),
    ("M21", "timeline", UI_SOURCE, MERGE_DELTA, MERGE_DELTA_OFF, {"T2384"}),
    ("M22", "timeline", UI_SOURCE, SHOW_TIMELINE, SHOW_TIMELINE_OFF, {"T2385"}),
    ("M23", "timeline", UI_SOURCE, SEND_GATE, SEND_GATE_OFF, {"T2385"}),
    ("M24", "wedit", WSOURCE, WRITE_JSON, WRITE_JSON_OFF, {"T2386"}),
    ("M25", "editdef", ESOURCE, WRITE_JSON, EDIT_JSON_OFF, {"T2387"}),
    ("M26", "sched", SCHED_SOURCE, OBSERVATION_OWNER, OBSERVATION_OWNER_OFF, {"T2387"}),
    ("M27", "valid", VALID_SOURCE, NULL_BRANCH, NULL_BRANCH_OFF, {"T2386"}),
    ("M28", "approval", SANDBOX_SOURCE, APPROVE_CALL, APPROVE_CALL_OFF, {"T2335"}),
    ("M29", "approval", SANDBOX_SOURCE, EFFECTIVE_MODE, EFFECTIVE_MODE_OFF, {"T2337"}),
    ("M55", "loop", HOST_SOURCE, SEAM_PROVIDE, SEAM_PROVIDE_OFF, {"T2427"}),
    ("M56", "loop", HOST_SOURCE, MOUNT_WD_TOOL, MOUNT_WD_TOOL_OFF, {"T2439"}),
    ("M60", "loop", HOST_SOURCE, INSTALL_LOOKUPS, INSTALL_LOOKUPS_OFF, {"T2445"}),
    ("M77", "loop", HOST_SOURCE, MOUNT_LLM_REMOTE, MOUNT_LLM_REMOTE_OFF, {"T2461"}),
    ("M93", "loop", HOST_SOURCE, MOUNT_EVENTS, MOUNT_EVENTS_OFF, {"T2494"}),
]


def fail_re(suite: Suite) -> re.Pattern[str]:
    return re.compile(
        r"^\s+(Dsh\.[A-Za-z0-9_.]*\." + suite.test_class + r"\.[A-Za-z0-9_]+)(?:\(.*\))? \[FAIL\]",
        re.M)


def wait_writable(path: Path, attempts: int = 40) -> None:
    for _ in range(attempts):
        try:
            with path.open("ab"):
                pass
            return
        except PermissionError:
            time.sleep(0.25)
    raise TimeoutError(path)


def write(path: Path, text: str) -> None:
    path.write_text(text, encoding="utf-8", newline="")


def build(suite: Suite) -> tuple[int, str]:
    ok, output = build_source_only(REPO, suite.source_project)
    if not ok:
        return 1, output
    try:
        install_output(locate_output(REPO, suite.source_project, suite.assembly), suite.test_output)
    except (FileNotFoundError, RuntimeError) as error:
        return 1, f"{output}\nINSTALL FAILED: {error}"
    return 0, output


def rebuild_tests(suite: Suite) -> tuple[int, str]:
    proc = subprocess.run(
        ["dotnet", "build", str(suite.test_project), "-v", "q", "--nologo"],
        cwd=str(REPO), capture_output=True, text=True, encoding="utf-8", errors="replace")
    if proc.returncode != 0:
        return 1, proc.stdout + proc.stderr
    return 0, proc.stdout


def run_all(suite: Suite) -> tuple[int, str]:
    try:
        # **按类过滤**：不滤的话 `PluginEntryTests` 那套会连整个工程 105 条一起跑，
        # 而基线比的是"这个文件里有几条"——两者对不上时 `baseline_ok` 会报
        # "ran 105 but the test file has 2"，那是口径不一致，不是失败。
        proc = subprocess.run(
            [str(suite.exe), "-class", suite.filter_class],
            cwd=str(REPO), capture_output=True, text=True,
            encoding="utf-8", errors="replace", timeout=180)
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    merged = proc.stdout + proc.stderr
    if proc.returncode != 0 and "Total:" not in merged and "总计" not in merged:
        return -2, merged + f"\nCRASH rc={proc.returncode}\n"
    return 0, merged


def reds(suite: Suite, output: str) -> set[str]:
    pattern = fail_re(suite)
    return {suite.tags[m.rsplit(".", 1)[-1]] for m in pattern.findall(output)
            if m.rsplit(".", 1)[-1] in suite.tags}


def main() -> int:
    only = None
    if "--only" in sys.argv:
        only = sys.argv[sys.argv.index("--only") + 1]

    originals = {}
    for key, path in (("prompt", PROMPT_SOURCE), ("host", HOST_SOURCE),
                      ("boot", BOOT_SOURCE), ("ui", UI_SOURCE),
                      ("loop", HOST_SOURCE), ("turn", TURN_SOURCE),
                      ("session", SESSION_SOURCE), ("timeline", UI_SOURCE),
                      ("wedit", WSOURCE), ("editdef", ESOURCE),
                      ("sched", SCHED_SOURCE), ("valid", VALID_SOURCE),
                      ("approval", SANDBOX_SOURCE)):
        originals[key] = path.read_text(encoding="utf-8")

    # 标签表与测试文件必须一一对应：抄来的 TAGS 会静默把 [FAIL] 丢掉（§575）。
    for suite in SUITES.values():
        problems = assert_tag_table_matches(suite.tags, suite.test_file)
        if problems:
            print("TAG TABLE", suite.test_class, problems)
            return 2

    if "--check" in sys.argv:
        bad = 0
        for label, key, _path, anchor, _replacement, _expected in MUTATIONS:
            if only and label != only:
                continue
            count = originals[key].count(anchor)
            if count != 1:
                print(f"ANCHOR {label}: got {count}")
                bad += 1
        print("ANCHOR CHECK ok" if not bad else f"problems={bad}")
        return 0 if not bad else 2

    # 基线：两个套件都得绿，且条数来自事实来源（测试文件），不是手抄的常量。
    for name, suite in SUITES.items():
        rc, out = rebuild_tests(suite)
        if rc != 0:
            print(f"BASELINE BUILD-FAIL {name}\n" + out[-2000:])
            return 3
        rc, out = run_all(suite)
        ok, issues = check_baseline([out], count_test_methods(suite.test_file), label=f"baseline {name}")
        for issue in issues:
            print("BASELINE", issue)
        if rc != 0 or not ok:
            print(f"BASELINE FAILED {name} rc={rc}")
            return 3
        print(f"BASELINE ok {name}")

    failures = 0
    touched: set[str] = set()
    try:
        for label, key, path, anchor, replacement, expected in MUTATIONS:
            if only and label != only:
                continue
            suite = SUITES[key]
            mutated = originals[key].replace(anchor, replacement)
            assert mutated != originals[key]
            print(f"-- {label} --")
            touched.add(key)
            try:
                wait_writable(path)
                write(path, mutated)
                rc, out = build(suite)
                if rc != 0:
                    print(f"{label}: BUILD FAILED\n{out[-3000:]}")
                    failures += 1
                    continue
                rc, out = run_all(suite)
                if rc != 0:
                    print(f"{label}: RUN FAILED\n{out[-3000:]}")
                    failures += 1
                    continue
                observed = reds(suite, out)
                verdict = "ok" if observed == expected else "MISMATCH"
                print(f"{label}: red={sorted(observed)} expected={sorted(expected)} {verdict}")
                if observed != expected:
                    print(f"  missing={sorted(expected - observed)} extra={sorted(observed - expected)}")
                    print(out[-3000:])
                    failures += 1
            finally:
                wait_writable(path)
                write(path, originals[key])
                # ⚠️ **源码恢复不等于测试输出恢复。** `build()` 把变异后的 src 产物装进
                #    测试输出目录；只把源码写回去，下一条变异（甚至不同的 src 工程）
                #    仍会链接到上一条的 DLL。§690 实测：M26 改了 Dsh.AgentLoop 之后，
                #    M27 只改 Dsh.Tools，却因为装着 M26 的 DLL 而多红一条——
                #    那是**假红**，与"编译失败跑旧二进制"同一族。
                rc, out = build(suite)
                if rc != 0:
                    print(f"{label}: RESTORE BUILD FAILED\n{out[-2000:]}")
                    failures += 1
    finally:
        # 被强杀时 finally 也会跑（但 SIGKILL 不会）：跑前请先 `git status` 对一遍。
        for key in touched:
            write(path_of(key), originals[key])

    # 收尾重编：恢复后的二进制必须与源码一致，否则下一个人跑的是变异体。
    for name, suite in SUITES.items():
        rc, out = rebuild_tests(suite)
        if rc != 0:
            print(f"RESTORE BUILD FAILED {name}\n" + out[-2000:])
            return 4
    print(f"MUTATION DONE problems={failures}")
    return 0 if failures == 0 else 1


def path_of(key: str) -> Path:
    return {"prompt": PROMPT_SOURCE, "host": HOST_SOURCE,
            "boot": BOOT_SOURCE, "ui": UI_SOURCE, "loop": HOST_SOURCE,
            "turn": TURN_SOURCE, "session": SESSION_SOURCE, "timeline": UI_SOURCE,
            "wedit": WSOURCE, "editdef": ESOURCE,
            "sched": SCHED_SOURCE, "valid": VALID_SOURCE, "approval": SANDBOX_SOURCE}[key]


if __name__ == "__main__":
    sys.exit(main())
