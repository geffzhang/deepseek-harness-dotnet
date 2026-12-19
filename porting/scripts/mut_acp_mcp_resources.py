r"""§1086 定向变异：MCP 资源运行时／三个共享资源工具／服务端上下文注入／监督器资源请求。

判据：Dsh.Acp.Tests 607 条中的 19 条 §1086 资源判据 + 4 条监督器资源判据 + 2 条插件挂载判据：

  R1  AcpMcpResourcesTests.OmitsEveryResourceContributionWithoutServers
  R2  AcpMcpResourcesTests.KeepsSharedToolsUntilLastProviderUnloadsAndAcceptsReplacement
  R3  AcpMcpResourcesTests.RuntimePluginProvidesSectionAndWithdrawsToolsAndPromptOnUnload
  R4  AcpMcpResourcesTests.ExposesScopedServerOnlyToOwnerAndDescendantsAndFallsBackToInheritedProviders
  R5  AcpMcpResourcesTests.PublishesExplicitLiteralServerNamesAndListsOnlyCallerVisibleNames
  R6  AcpMcpResourcesTests.RejectsDuplicateRegistrationInSameScopeAndRemovesOnlyDisposedRegistration
  R7  AcpMcpResourcesTests.RoutesAllThreeOperationsWithExplicitServerAndOpaqueParameters
  R8  AcpMcpResourcesTests.KeepsBinaryBytesProgrammaticWhileProjectingTextUriAndServerAttribution
  R9  AcpMcpResourcesTests.RejectsMissingParametersAndUnavailableServersBeforeDispatch
  R10 AcpMcpResourcesTests.RetainsToolsWhileProviderRequestsFail
  R11 AcpMcpResourcesTests.RollsBackPartialSharedToolRegistration
  R12 AcpMcpResourcesTests.ServerContextRegistersIntoSharedPromptAndResources
  R13 AcpMcpResourcesTests.ScopedServerContextInstructionsAreVisibleOnlyToOwningScope
  R14 AcpMcpResourcesTests.ProjectsProtocolResourceContentsWithBase64Blob
  R15 AcpMcpResourcesTests.RequiresToolsService
  R16 AcpMcpResourcesTests.DefersResourceRegistrationUntilRuntimeAppearsAndWithdrawsCleanly
  R17 AcpMcpResourcesTests.SortsAndQuotesVisibleServerNames
  R18 AcpMcpResourcesTests.ResourceToolsAdvertiseUpstreamDescriptionsAndParameters
  S1  AcpMcpConnectionSupervisorTests.ResourceOnlyServerSkipsToolDiscoveryAndRoutesAllResourceOperations
  S2  AcpMcpConnectionSupervisorTests.ResourceRequestFailsOnTimeoutAndWhenDisconnected
  S3  AcpMcpConnectionSupervisorTests.ResourceRequestDuringHandshakeIsRejectedAsDisconnected
  S4  AcpMcpConnectionSupervisorTests.ResourceRequestPreservesCallerCancellation
  H1  AcpMcpPluginHostTests.PluginMountPublishesResourcesAndInstructionsAndWithdrawsThemOnUnload
  H2  AcpMcpPluginHostTests.StartupFailureRollsBackServerContextContributions

  M1086-A  构造函数去掉 tools 依赖检查 → 无工具服务也能构造。
  M1086-B  运行时不 Provide mcpResources 服务 → 服务端上下文找不到、注入停在等待。
  M1086-C  依赖在场时不同步贡献提示词分区 → 装载后立刻装配看不到分区。
  M1086-D  运行时分区改成插值 → 服务端名里的花括号被模板求值。
  M1086-E  运行时分区顺序归零 → 不再排在 MCP_SERVERS。
  M1086-F  首注册不挂共享工具 → 注册成功但三个工具不存在。
  M1086-G  工具注册失败不回滚提供者插入 → 留下没有工具的占用名。
  M1086-H  层清空条件失效 → 撤下最后一个提供者后工具仍在。
  M1086-I  层清空时不销毁工具 → 撤下后工具仍可调用。
  M1086-K  合并提供者忽略调用方作用域 → 作用域隔离失效。
  M1086-L  不可用服务端文案变化 → 前置拒绝不可辨认。
  M1086-M  共享工具无视作用域键总挂全局 → 兄弟与无主体也看见工具。
  M1086-N  作用域工具挂到随机新作用域 → 所有者看不到自己的工具。
  M1086-P  作用域工具撤销路径整体变空操作 → 撤销后工具与子作用域残留。
  M1086-Q  部分注册失败时不逆序回滚 → 已注册的前两个工具残留。
  M1086-R  正常撤销不注销任何工具 → 卸载后工具残留。
  M1086-S  列表工具忽略 cursor → 续页游标不透明值没有透传。
  M1086-T  模板工具忽略 cursor → 模板分页游标没有透传。
  M1086-U  列表工具改名 → 公开工具名与上游不一致。
  M1086-V  列表工具描述变化 → 声明描述与上游不一致。
  M1086-W  server 参数描述变化 → 参数声明与上游不一致。
  M1086-X  读取工具 uri 去掉 required → 参数必填声明缺失。
  M1086-Y  读取工具把 server 当 uri → 请求目标错位。
  M1086-Z  渲染结果丢服务端归属前缀 → 模型看不到结果来自哪个服务端。
  M1086-AA blob 字段名判错 → 二进制占位替换失效。
  M1086-AB 列表递归不做替换 → 嵌套 contents 里的 blob 原样泄漏。
  M1086-AC 占位字符数错算 → 二进制说明字符数不对。
  M1086-AD 空服务端列表不返回空串 → 没有提供者时仍渲染分区头。
  M1086-AE 服务端名排序反向 → 展示顺序违背稳定排序。
  M1086-AF 服务端名不加 JSON 引号转义 → 输出不是合法 JSON 名列表。
  M1086-AG 同作用域重名文案变化 → 重名拒绝不可辨认。
  M1086-AH 服务端上下文同步注册被跳过 → 资源服务在场时注册不生效。
  M1086-AI 服务端上下文资源撤销不注销 → 显式撤下后工具仍可见。
  M1086-AJ 服务端上下文提示词撤销不注销 → 显式撤下后指令仍在。
  M1086-AK 延迟注入回调不注册 mcpResources → 服务后出现时仍不补挂。
  M1086-AL 指令分区顺序归零 → mcp:<server> 不再排在 MCP_SERVERS。
  M1086-AM 指令分区改成插值 → 指令里的模板花括号被求值。
  M1086-AN 指令分区正文不读取当前连接 → 连接指令更新后仍显示旧值。
  M1086-AO 上下文句柄撤销跳过资源处置 → 回滚后提供者与工具残留。
  M1086-AP 上下文句柄撤销跳过提示词处置 → 回滚后指令分区残留。
  M1086-SA 资源请求不检查 connectedAt → 握手未完成也把请求发进半开连接。
  M1086-SB 断线文案变化 → 断线拒绝不可辨认。
  M1086-SC 超时文案变化 → 超时诊断不可辨认。
  M1086-SD 链接取消源不接调用方信号 → 预取消的调用仍被发出。
  M1086-SE 去掉取消归属过滤 → 调用方取消被误报成超时。
  M1086-SF 列表请求丢掉 cursor → 请求不再携带调用方游标。
  M1086-SG 模板请求丢掉 cursor → 模板请求不再携带游标。
  M1086-SH 读取请求丢掉 uri → 读取目标变成空 URI。
  M1086-SI blob 投影不写 base64 而写 hex → 与协议/上游表示不一致。
  M1086-SJ 文本资源投影不写 text → 文本内容丢失。
  M1086-SK 资源内容投影丢掉 _meta → 内容元数据丢失。
  M1086-SL ttl 用秒而非毫秒 → ttlMs 单位错。
  M1086-SM cacheScope 公开/私有两值对调。
  M1086-SN 分页 nextCursor 不写 → 客户端无法续页。
  M1086-SO 分页 _meta 不写 → 分页元数据丢失。
  M1086-SP 分页 resultType 不写 → 结果类型丢失。
  M1086-SQ 资源 title 不写 → 展示标题丢失。
  M1086-SR 模板 uriTemplate 写成 name → 模板 URI 错位。
  M1086-SS 注解 lastModified 不写 → 修改时间丢失。
  M1086-ST 图标 theme 不写 → 图标主题丢失。
  M1086-SU AddOptionalString 变成空操作 → 所有可选字符串字段丢失。
  M1086-HA 插件挂载用错服务端名注册上下文 → 资源工具按错名发布、指令跟错用户。
  M1086-HB 插件归属指令回调恒空 → 提示词里没有连接指令。
  M1086-HC 回滚不撤下上下文注入 → 启动失败后工具与指令残留。
  M1086-HD 挂载把空资源提供者传进注册 → 挂载直接失败、资源服务未发布。

不可观察（不列变异，注明）：
  - RequiredString／ArgsOf 的参数缺失分支：三个工具的声明已把必填属性交给
    DefineTool 校验，缺失/类型错都在进入工具体之前就被参数校验拒绝，工具体内的
    defensive 抛错没有判据路径（保留为防御，不做假变异）。
  - 运行时构造函数与上下文注册的“提示词服务缺席”延迟注入分支：ToolRuntime 构造
    要求 systemPrompt 服务先在场，因此 runtime 构造时提示词不可能缺席；保留为
    与上游 inject 同形的防御分支。
  - DisposeScopeQuietly 的异步清理异常吞噬分支：作用域释放失败只影响已撤销工具的
    内部清理，不改变外部可观察的工具表/提供者表。
  - 作用域注册在工具注册失败时的子作用域清理（不销毁已铸作用域）：失败时已注册
    工具逆序回滚、Register 继续抛出，已铸子作用域没有可观察的外部状态（Scope 无
    IsDisposed/查询面），泄漏与否不影响工具表/提供者表/提示词；原 O 已删。

用法：python porting/scripts/mut_acp_mcp_resources.py [M1086-A ...]
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

REPO = Path("E:/GitHub/deepseek-harness-dotnet")
RES = REPO / "src/Dsh.Acp/AcpMcpResources.cs"
SUP = REPO / "src/Dsh.Acp/AcpMcpConnectionSupervisor.cs"
HOST = REPO / "src/Dsh.Acp/AcpMcpPluginHost.cs"
PROJECT = REPO / "test/Dsh.Acp.Tests/Dsh.Acp.Tests.csproj"

R1 = "AcpMcpResourcesTests.OmitsEveryResourceContributionWithoutServers"
R2 = "AcpMcpResourcesTests.KeepsSharedToolsUntilLastProviderUnloadsAndAcceptsReplacement"
R3 = "AcpMcpResourcesTests.RuntimePluginProvidesSectionAndWithdrawsToolsAndPromptOnUnload"
R4 = "AcpMcpResourcesTests.ExposesScopedServerOnlyToOwnerAndDescendantsAndFallsBackToInheritedProviders"
R5 = "AcpMcpResourcesTests.PublishesExplicitLiteralServerNamesAndListsOnlyCallerVisibleNames"
R6 = "AcpMcpResourcesTests.RejectsDuplicateRegistrationInSameScopeAndRemovesOnlyDisposedRegistration"
R7 = "AcpMcpResourcesTests.RoutesAllThreeOperationsWithExplicitServerAndOpaqueParameters"
R8 = "AcpMcpResourcesTests.KeepsBinaryBytesProgrammaticWhileProjectingTextUriAndServerAttribution"
R9 = "AcpMcpResourcesTests.RejectsMissingParametersAndUnavailableServersBeforeDispatch"
R10 = "AcpMcpResourcesTests.RetainsToolsWhileProviderRequestsFail"
R11 = "AcpMcpResourcesTests.RollsBackPartialSharedToolRegistration"
R12 = "AcpMcpResourcesTests.ServerContextRegistersIntoSharedPromptAndResources"
R13 = "AcpMcpResourcesTests.ScopedServerContextInstructionsAreVisibleOnlyToOwningScope"
R14 = "AcpMcpResourcesTests.ProjectsProtocolResourceContentsWithBase64Blob"
R15 = "AcpMcpResourcesTests.RequiresToolsService"
R16 = "AcpMcpResourcesTests.DefersResourceRegistrationUntilRuntimeAppearsAndWithdrawsCleanly"
R17 = "AcpMcpResourcesTests.SortsAndQuotesVisibleServerNames"
R18 = "AcpMcpResourcesTests.ResourceToolsAdvertiseUpstreamDescriptionsAndParameters"
S1 = "AcpMcpConnectionSupervisorTests.ResourceOnlyServerSkipsToolDiscoveryAndRoutesAllResourceOperations"
S2 = "AcpMcpConnectionSupervisorTests.ResourceRequestFailsOnTimeoutAndWhenDisconnected"
S3 = "AcpMcpConnectionSupervisorTests.ResourceRequestDuringHandshakeIsRejectedAsDisconnected"
S4 = "AcpMcpConnectionSupervisorTests.ResourceRequestPreservesCallerCancellation"
H1 = "AcpMcpPluginHostTests.PluginMountPublishesResourcesAndInstructionsAndWithdrawsThemOnUnload"
H2 = "AcpMcpPluginHostTests.StartupFailureRollsBackServerContextContributions"

MUTATIONS = [
    (
        "M1086-A",
        RES,
        "        if (ctx.Get<ToolRuntime>(ToolRuntime.ServiceName, strict: false) is null)",
        "        if (ctx.Get<ToolRuntime>(ToolRuntime.ServiceName, strict: false) is not null && DateTime.UtcNow.Ticks < 0)  // 变异 M1086-A",
        {R15},
    ),
    (
        "M1086-B",
        RES,
        "        ctx.Provide(ServiceName, this);",
        "        _ = this;  // 变异 M1086-B：不提供 mcpResources 服务",
        {R3, R12, R16},
    ),
    (
        "M1086-C",
        RES,
        """        if (ctx.Get<PromptService>(PromptService.ServiceName, strict: false) is not null)
        {
            ContributeToPrompt(ctx);
        }""",
        """        if (ctx.Get<PromptService>(PromptService.ServiceName, strict: false) is not null)
        {
            _ = ctx;  // 变异 M1086-C：不贡献分区
        }""",
        {R3, R5, R12, R17, H1},
    ),
    (
        "M1086-D",
        RES,
        """                Name = SystemPromptSectionName,
                Order = prompts.GetSectionOrder("MCP_SERVERS"),
                Interpolate = false,""",
        """                Name = SystemPromptSectionName,
                Order = prompts.GetSectionOrder("MCP_SERVERS"),
                Interpolate = true,  // 变异 M1086-D""",
        {R5},
    ),
    (
        "M1086-E",
        RES,
        """                Name = SystemPromptSectionName,
                Order = prompts.GetSectionOrder("MCP_SERVERS"),""",
        """                Name = SystemPromptSectionName,
                Order = 0,  // 变异 M1086-E""",
        {R12},
    ),
    (
        "M1086-F",
        RES,
        "                var first = layer.Servers.IsEmpty;",
        "                var first = false;  // 变异 M1086-F：首注册不挂工具",
        {R2, R7},
    ),
    (
        "M1086-G",
        RES,
        """                    catch (Exception)
                    {
                        // 工具注册失败必须把这一次提供者插入一并回滚，否则层里留下
                        // 一个没有工具可供调用的提供者。
                        remove();
                        throw;
                    }""",
        """                    catch (Exception)
                    {
                        _ = remove;  // 变异 M1086-G：不回滚提供者插入
                        throw;
                    }""",
        {R11},
    ),
    (
        "M1086-H",
        RES,
        """                    remove();
                    if (layer.Servers.IsEmpty)
                    {""",
        """                    remove();
                    if (layer.Servers.IsEmpty && DateTime.UtcNow.Ticks < 0)  // 变异 M1086-H
                    {""",
        {R2, R12},
    ),
    (
        "M1086-I",
        RES,
        "                        disposeTools?.Invoke();",
        "                        _ = disposeTools;  // 变异 M1086-I：不销毁工具",
        {R2, R12},
    ),
    (
        "M1086-K",
        RES,
        "        var merged = _layers.Merge(exec.Agent, layer => layer.Servers);",
        "        var merged = _layers.Merge(null, layer => layer.Servers);  // 变异 M1086-K",
        {R4},
    ),
    (
        "M1086-L",
        RES,
        '                $"MCP resource server \\"{server}\\" is unavailable in this agent\'s scope");',
        '                $"MCP resource server \\"{server}\\" is missing");  // 变异 M1086-L',
        {R9},
    ),
    (
        "M1086-M",
        RES,
        "        if (scope is not null)",
        "        if (scope is not null && DateTime.UtcNow.Ticks < 0)  // 变异 M1086-M",
        {R4},
    ),
    (
        "M1086-N",
        RES,
        "            owned = Scope.Mint(_ctx, scope);",
        "            owned = Scope.Mint(_ctx, new object());  // 变异 M1086-N",
        {R4},
    ),
    (
        "M1086-P",
        RES,
        """        return () =>
        {
            disposeTools();
            DisposeScopeQuietly(ownedScope);
        };""",
        """        return () =>
        {
            _ = disposeTools;  // 变异 M1086-P：撤销不注销工具也不释放子作用域
            _ = ownedScope;
        };""",
        {R4},
    ),
    (
        "M1086-Q",
        RES,
        "            for (var index = disposers.Count - 1; index >= 0; index--)",
        "            for (var index = disposers.Count - 1; index >= disposers.Count; index--)  // 变异 M1086-Q",
        {R11},
    ),
    (
        "M1086-R",
        RES,
        """        return () =>
        {
            foreach (var dispose in disposers)
            {
                dispose();
            }
        };""",
        """        return () =>
        {
            _ = disposers;  // 变异 M1086-R：撤销不注销任何工具
        };""",
        {R2},
    ),
    (
        "M1086-S",
        RES,
        '                    new AcpMcpResourceRequest.ListResources(OptionalString(map, "cursor")),',
        "                    new AcpMcpResourceRequest.ListResources(null),  // 变异 M1086-S",
        {R7, S1},
    ),
    (
        "M1086-T",
        RES,
        '                    new AcpMcpResourceRequest.ListResourceTemplates(OptionalString(map, "cursor")),',
        "                    new AcpMcpResourceRequest.ListResourceTemplates(null),  // 变异 M1086-T",
        {R7, S1},
    ),
    (
        "M1086-U",
        RES,
        '            Name = "list_mcp_resources",',
        '            Name = "list_mcp_resources_x",  // 变异 M1086-U',
        {R2, R18},
    ),
    (
        "M1086-V",
        RES,
        '            Description = "List resources available from an MCP server.",',
        '            Description = "List resources.",  // 变异 M1086-V',
        {R18},
    ),
    (
        "M1086-W",
        RES,
        '            ["description"] = "Configured MCP server name.",',
        '            ["description"] = "Server.",  // 变异 M1086-W',
        {R18},
    ),
    (
        "M1086-X",
        RES,
        """                ["uri"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "string",
                    ["required"] = true,
                    ["description"] = "Resource URI to read.",
                },""",
        """                ["uri"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["type"] = "string",
                    ["description"] = "Resource URI to read.",
                },""",
        {R18},
    ),
    (
        "M1086-Y",
        RES,
        '                    new AcpMcpResourceRequest.ReadResource(RequiredString(map, "uri")),',
        '                    new AcpMcpResourceRequest.ReadResource(RequiredString(map, "server")),  // 变异 M1086-Y',
        {R7, S1},
    ),
    (
        "M1086-Z",
        RES,
        '        return $"MCP server: {server}\\n{rendered}";',
        "        return rendered;  // 变异 M1086-Z：丢归属前缀",
        {R8, S1, H1},
    ),
    (
        "M1086-AA",
        RES,
        '                    copy[key] = key == "blob" && item is string blob',
        '                    copy[key] = key == "blob_x" && item is string blob  // 变异 M1086-AA',
        {R8},
    ),
    (
        "M1086-AB",
        RES,
        "                    copy.Add(ReplaceBlobs(item));",
        "                    copy.Add(item);  // 变异 M1086-AB",
        {R8},
    ),
    (
        "M1086-AC",
        RES,
        '                        ? $"[binary resource: {blob.Length} base64 characters; available to programmatic callers]"',
        '                        ? $"[binary resource: {blob.Length + 1} base64 characters; available to programmatic callers]"  // 变异 M1086-AC',
        {R8},
    ),
    (
        "M1086-AD",
        RES,
        """        if (names.Count == 0)
        {
            return string.Empty;
        }""",
        """        if (names.Count == 0 && DateTime.UtcNow.Ticks < 0)  // 变异 M1086-AD
        {
            return string.Empty;
        }""",
        {R1, R4, R5, R12},
    ),
    (
        "M1086-AE",
        RES,
        "            .OrderBy(name => name, StringComparer.Ordinal)",
        "            .OrderByDescending(name => name, StringComparer.Ordinal)  // 变异 M1086-AE",
        {R17},
    ),
    (
        "M1086-AF",
        RES,
        '        "\\"" + JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() + "\\"";',
        "        value;  // 变异 M1086-AF：不加引号转义",
        {R5, R17},
    ),
    (
        "M1086-AG",
        RES,
        '                $"MCP resource server \\"{name}\\" is already registered in this scope"));',
        '                "duplicate server"));  // 变异 M1086-AG',
        {R6},
    ),
    (
        "M1086-AH",
        RES,
        """            var remove = runtime.Register(server, resources, ctx);
            disposeResources = () =>
            {
                remove();
                return ValueTask.CompletedTask;
            };""",
        """            _ = runtime;  // 变异 M1086-AH：跳过同步注册
            disposeResources = () => ValueTask.CompletedTask;""",
        {R12, H1},
    ),
    (
        "M1086-AI",
        RES,
        """            disposeResources = () =>
            {
                remove();
                return ValueTask.CompletedTask;
            };""",
        """            disposeResources = () =>
            {
                _ = remove;  // 变异 M1086-AI：显式撤销不注销
                return ValueTask.CompletedTask;
            };""",
        {R12},
    ),
    (
        "M1086-AJ",
        RES,
        "            disposePrompt = () => section.DisposeAsync();",
        "            disposePrompt = () => ValueTask.CompletedTask;  // 变异 M1086-AJ",
        {R12},
    ),
    (
        "M1086-AK",
        RES,
        """                    if (inner.Get<AcpMcpResourceRuntime>(AcpMcpResourceRuntime.ServiceName, strict: false) is { } late)
                    {
                        late.Register(server, resources, inner);
                    }""",
        """                    if (inner.Get<AcpMcpResourceRuntime>(AcpMcpResourceRuntime.ServiceName, strict: false) is { } late)
                    {
                        _ = late;  // 变异 M1086-AK：延迟注入不补挂
                    }""",
        {R16},
    ),
    (
        "M1086-AL",
        RES,
        """                    Name = $"mcp:{server}",
                    Order = prompts.GetSectionOrder("MCP_SERVERS"),""",
        """                    Name = $"mcp:{server}",
                    Order = 0,  // 变异 M1086-AL""",
        {R12},
    ),
    (
        "M1086-AM",
        RES,
        """                    Name = $"mcp:{server}",
                    Order = prompts.GetSectionOrder("MCP_SERVERS"),
                    Interpolate = false,""",
        """                    Name = $"mcp:{server}",
                    Order = prompts.GetSectionOrder("MCP_SERVERS"),
                    Interpolate = true,  // 变异 M1086-AM""",
        {R12},
    ),
    (
        "M1086-AN",
        RES,
        """                    Text = PromptText.Dynamic(_ => instructions()),
                },
                ctx);""",
        """                    Text = PromptText.Dynamic(_ => "stale"),  // 变异 M1086-AN
                },
                ctx);""",
        {R12, H1},
    ),
    (
        "M1086-AO",
        RES,
        "        await Resources().ConfigureAwait(false);",
        "        _ = Resources;  // 变异 M1086-AO：撤销跳过资源处置",
        {R12, H2},
    ),
    (
        "M1086-AP",
        RES,
        "        await SystemPrompt().ConfigureAwait(false);",
        "        _ = SystemPrompt;  // 变异 M1086-AP：撤销跳过提示词处置",
        {R12, H2},
    ),
    (
        "M1086-SA",
        SUP,
        "            connection = !_disposed && _connectedAt is not null ? _current?.Connection : null;",
        "            connection = !_disposed ? _current?.Connection : null;  // 变异 M1086-SA",
        {S3},
    ),
    (
        "M1086-SB",
        SUP,
        '            throw new InvalidOperationException($"{_label}: server is disconnected");',
        '            throw new InvalidOperationException($"{_label}: disconnected");  // 变异 M1086-SB',
        {S2, S3},
    ),
    (
        "M1086-SC",
        SUP,
        '                $"{_label}: resource request timed out after {_config.ToolCallTimeoutMs}ms");',
        '                $"{_label}: resource request timed out");  // 变异 M1086-SC',
        {S2},
    ),
    (
        "M1086-SD",
        SUP,
        "        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(exec.Signal.Token);",
        "        using var timeoutCts = new CancellationTokenSource();  // 变异 M1086-SD",
        {S4},
    ),
    (
        "M1086-SE",
        SUP,
        "        catch (OperationCanceledException) when (!exec.Signal.IsAborted)",
        "        catch (OperationCanceledException)  // 变异 M1086-SE",
        {S4},
    ),
    (
        "M1086-SF",
        SUP,
        "                        new ListResourcesRequestParams { Cursor = list.Cursor },",
        '                        new ListResourcesRequestParams { Cursor = list.Cursor is null ? null : null },  // 变异 M1086-SF',
        {S1},
    ),
    (
        "M1086-SG",
        SUP,
        "                        new ListResourceTemplatesRequestParams { Cursor = templates.Cursor },",
        '                        new ListResourceTemplatesRequestParams { Cursor = templates.Cursor is null ? null : null },  // 变异 M1086-SG',
        {S1},
    ),
    (
        "M1086-SH",
        SUP,
        "                        new ReadResourceRequestParams { Uri = read.Uri },",
        '                        new ReadResourceRequestParams { Uri = read.Uri is null ? "" : "" },  // 变异 M1086-SH',
        {S1, S2},
    ),
    (
        "M1086-SI",
        SUP,
        '                json["blob"] = Convert.ToBase64String(blob.Blob.Span);',
        '                json["blob"] = Convert.ToHexString(blob.Blob.Span);  // 变异 M1086-SI',
        {R14},
    ),
    (
        "M1086-SJ",
        SUP,
        """            case TextResourceContents text:
                AddOptionalString(json, "text", text.Text);
                break;""",
        """            case TextResourceContents text:
                _ = text;  // 变异 M1086-SJ：不写文本
                break;""",
        {R14, S1, H1},
    ),
    (
        "M1086-SK",
        SUP,
        """        if (contents.Meta is not null)
        {
            json["_meta"] = JsonNodes.From(contents.Meta);
        }""",
        """        if (contents.Meta is not null)
        {
            _ = contents;  // 变异 M1086-SK：内容元数据不写
        }""",
        {R14, S1},
    ),
    (
        "M1086-SL",
        SUP,
        '            json["ttlMs"] = (long)ttl.TotalMilliseconds;',
        '            json["ttlMs"] = (long)ttl.TotalSeconds;  // 变异 M1086-SL',
        {S1},
    ),
    (
        "M1086-SM",
        SUP,
        '            json["cacheScope"] = scope == CacheScope.Public ? "public" : "private";',
        '            json["cacheScope"] = scope == CacheScope.Public ? "private" : "public";  // 变异 M1086-SM',
        {S1},
    ),
    (
        "M1086-SN",
        SUP,
        '            json["nextCursor"] = nextCursor;',
        '            _ = nextCursor;  // 变异 M1086-SN：不写续页游标',
        {S1},
    ),
    (
        "M1086-SO",
        SUP,
        '            json["_meta"] = JsonNodes.From(meta);',
        '            _ = meta;  // 变异 M1086-SO：分页元数据不写',
        {S1},
    ),
    (
        "M1086-SP",
        SUP,
        '            json["resultType"] = resultType;',
        '            _ = resultType;  // 变异 M1086-SP：结果类型不写',
        {S1},
    ),
    (
        "M1086-SQ",
        SUP,
        '        AddOptionalString(json, "title", resource.Title);',
        '        _ = resource;  // 变异 M1086-SQ：资源标题不写',
        {S1},
    ),
    (
        "M1086-SR",
        SUP,
        '        AddOptionalString(json, "uriTemplate", template.UriTemplate);',
        '        AddOptionalString(json, "uriTemplate", template.Name);  // 变异 M1086-SR',
        {S1},
    ),
    (
        "M1086-SS",
        SUP,
        "        if (annotations.LastModified is { } lastModified)",
        "        if (annotations.LastModified is { } lastModified && DateTime.UtcNow.Ticks < 0)  // 变异 M1086-SS",
        {S1},
    ),
    (
        "M1086-ST",
        SUP,
        '        AddOptionalString(json, "theme", icon.Theme);',
        '        _ = icon;  // 变异 M1086-ST：图标主题不写',
        {S1},
    ),
    (
        "M1086-SU",
        SUP,
        """        if (value is not null)
        {
            json[name] = value;
        }""",
        """        _ = (json, name, value);  // 变异 M1086-SU：可选字符串不写""",
        {S1},
    ),
    (
        "M1086-HA",
        HOST,
        """            contextHandles = AcpMcpServerContext.Register(
                agentCtx,
                config.ServerName,""",
        """            contextHandles = AcpMcpServerContext.Register(
                agentCtx,
                config.ServerName + "-wrong",  // 变异 M1086-HA""",
        {H1},
    ),
    (
        "M1086-HB",
        HOST,
        "                () => connection.Instructions);",
        "                () => string.Empty);  // 变异 M1086-HB",
        {H1},
    ),
    (
        "M1086-HC",
        HOST,
        """        if (contextHandles is not null)
        {
            await contextHandles.DisposeAsync().ConfigureAwait(false);
        }""",
        """        _ = contextHandles;  // 变异 M1086-HC：回滚不撤上下文注入""",
        {H2},
    ),
    (
        "M1086-HD",
        HOST,
        "                connection.Resources,",
        "                null!,  // 变异 M1086-HD",
        {H1},
    ),
]

FAIL_RE = re.compile(r"失败\s+Dsh\.Acp\.Tests\.([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)")


def replace_once(text: str, old: str, new: str) -> str:
    if text.count(old) != 1:
        raise SystemExit(f"anchor count {text.count(old)} for {old[:100]!r}")
    return text.replace(old, new, 1)


def build() -> tuple[int, str]:
    result = subprocess.run(
        ["dotnet", "build", str(PROJECT), "--nologo", "-m:1",
         "-nodeReuse:false", "-v", "quiet"],
        cwd=REPO, capture_output=True, text=True, encoding="utf-8", errors="replace",
        timeout=600, env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"},
    )
    return result.returncode, result.stdout + result.stderr


def run() -> tuple[int, str]:
    try:
        result = subprocess.run(
            ["dotnet", "test", str(PROJECT), "--no-build", "--nologo",
             "-m:1", "-nodeReuse:false", "-v", "minimal"],
            cwd=REPO, capture_output=True, text=True, encoding="utf-8", errors="replace",
            timeout=180, env={**os.environ, "MSBUILDDISABLENODEREUSE": "1"},
        )
    except subprocess.TimeoutExpired:
        return -1, "TIMEOUT"
    return result.returncode, result.stdout + result.stderr


def red_cases(output: str) -> set[str]:
    found: set[str] = set()
    for line in output.splitlines():
        if "失败 " not in line and "[FAIL]" not in line:
            continue
        match = FAIL_RE.search(line)
        if match:
            cls, method = match.groups()
            found.add(f"{cls}.{method}")
    return found


def read(path: Path) -> tuple[str, str]:
    raw = path.read_bytes()
    newline = "\r\n" if b"\r\n" in raw else "\n"
    return raw.decode("utf-8").replace("\r\n", "\n"), newline


def write(path: Path, text: str, newline: str) -> None:
    payload = text.replace("\r\n", "\n").replace("\n", newline).encode("utf-8")
    tmp = path.with_name(path.name + ".muttmp")
    tmp.write_bytes(payload)
    os.replace(tmp, path)


def main() -> int:
    originals = {path: read(path) for path in {m[1] for m in MUTATIONS}}
    only = {arg for arg in sys.argv[1:] if arg.startswith("M1086")}
    rows = []
    try:
        for label, path, old, new, expected in MUTATIONS:
            if only and label not in only:
                continue
            base, newline = originals[path]
            write(path, replace_once(base, old, new), newline)
            try:
                code, out = build()
                if code != 0:
                    rows.append((label, "INVALID_BUILD", set(), expected, expected))
                    print(f"{label} INVALID_BUILD\n{out[-1200:]}")
                    continue
                run_code, output = run()
                actual = red_cases(output)
                verdict = "TIMEOUT" if run_code < 0 else "RED" if actual else "FAKE_GREEN"
                missed = expected - actual
                rows.append((label, verdict, actual, expected, missed))
                print(f"{label} {verdict} actual={sorted(actual)} missed={sorted(missed)}")
            finally:
                write(path, base, newline)
    finally:
        for path, (base, newline) in originals.items():
            write(path, base, newline)

    code, out = build()
    run_code, output = run() if code == 0 else (1, "")
    baseline_ok = (
        code == 0 and run_code == 0
        and "已通过!" in output
        and "失败:     0" in output
        and re.search(r"总计:\s*607", output) is not None
    )
    print(f"RESTORE build={code} run={run_code} baseline_ok={baseline_ok}")
    if not baseline_ok:
        print(out[-800:])
        print(output[-800:])

    ok = baseline_ok
    for label, verdict, actual, expected, missed in rows:
        good = verdict == "RED" and not missed
        ok &= good
        print(f"{label}: {verdict} missed={sorted(missed)} {'OK' if good else 'NOT-DISCRIMINATING'}")
    print("ALL DISCRIMINATING" if ok else "NEEDS WORK")
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
