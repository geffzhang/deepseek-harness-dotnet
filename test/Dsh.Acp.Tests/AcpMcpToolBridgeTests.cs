namespace Dsh.Acp.Tests;

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Tools;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PromptService = Dsh.SystemPrompt.SystemPrompt;
using SystemPromptConfig = Dsh.SystemPrompt.SystemPromptConfig;

/// <summary>
/// §1083 判据：MCP 工具桥——工具定义适配（<see cref="AcpMcpToolBridge.CreateMcpToolDefinition"/>）
/// 与两阶段注册进 <see cref="ToolRuntime"/>（<see cref="AcpMcpToolBridge.SyncToolsAsync"/>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>判据走真 SDK 内存传输 ＋ 真 <see cref="ToolRuntime"/>。</b> 工具表、调用参数与错误都由
/// 进程内 <c>McpServer</c> 经真 JSON-RPC 提供；注册、输出校验、投影与后置策略由真注册表执行，
/// 不用替身冒充这两层的语义。
/// </para>
/// <para>
/// <b>与上游的对应（不新增差异号）：</b>上游 <c>mcp-client.spec.ts</c> 的 <c>syncTools</c>／
/// tool execution 段与 <c>tool-definition.spec.ts</c> 的<b>等价后果</b>在本文件逐条落地。
/// 官方 C# SDK 2.5.0 不暴露 <c>Tool.execution.taskSupport</c>（反序列化丢弃），所以
/// "任务式执行必须被拒"改由直接调用 <see cref="AcpMcpToolBridge.CreateMcpToolDefinition"/>
/// 的判据钉住。§1087 之前图像准入恒走"未挂载附件存储"的拒绝分支；§1087 起经
/// <see cref="AcpMcpImageAdmissionServices"/> 接缝覆盖存储／路由／模型能力／取消／写失败全链，
/// 未注入接缝时仍走"未挂载附件存储"的降级文本（真实附件后端 <c>C068</c> 仍是 gap）。
/// </para>
/// </remarks>
public sealed class AcpMcpToolBridgeTests
{
    // ── syncTools ─────────────────────────────────────────────────────────────

    /// <summary>工具按服务端限定的公开名注册；原始名不占注册表。</summary>
    [Fact]
    public async Task SyncToolsRegistersToolsUnderServerQualifiedPublicNames()
    {
        await using var server = new BridgeServer
        {
            Tools =
            [
                MakeTool("greet", "Say hello"),
                MakeTool("add", "Add numbers"),
            ],
        };
        await using var connection = await ConnectAsync(server);
        var (ctx, runtime) = CreateRuntime();

        var disposers = await AcpMcpToolBridge.SyncToolsAsync(
            connection, runtime, ctx, Options("srv"));

        Assert.True(disposers.Count == 2, $"expected 2 disposers, got {disposers.Count}");
        Assert.NotNull(runtime.Get("mcp__srv__greet"));
        Assert.NotNull(runtime.Get("mcp__srv__add"));
        Assert.Null(runtime.Get("greet"));
        Assert.Null(runtime.Get("add"));
        Assert.Equal("Say hello", runtime.Get("mcp__srv__greet")!.Schema.Description);
        Assert.Equal("Add numbers", runtime.Get("mcp__srv__add")!.Schema.Description);
    }

    /// <summary>两个服务端可以并排发布同一个原始名（公开名带服务端命名空间）。</summary>
    [Fact]
    public async Task SyncToolsLetsTwoServersPublishSameRawNameSideBySide()
    {
        await using var githubServer = new BridgeServer { Tools = [MakeTool("search")] };
        await using var webServer = new BridgeServer { Tools = [MakeTool("search")] };
        await using var github = await ConnectAsync(githubServer);
        await using var web = await ConnectAsync(webServer);
        var (ctx, runtime) = CreateRuntime();

        _ = await AcpMcpToolBridge.SyncToolsAsync(
            github, runtime, ctx, Options("github"));
        _ = await AcpMcpToolBridge.SyncToolsAsync(
            web, runtime, ctx, Options("web"));

        Assert.NotNull(runtime.Get("mcp__github__search"));
        Assert.NotNull(runtime.Get("mcp__web__search"));
    }

    /// <summary>MCP 工具与同名原生工具共存；直呼原始名命中原生工具。</summary>
    [Fact]
    public async Task SyncToolsCoexistsWithNativeToolOfSameRawName()
    {
        await using var server = new BridgeServer
        {
            Tools = [MakeTool("search")],
            CallHandler = (_, _) => ValueTask.FromResult(TextResult("remote")),
        };
        await using var connection = await ConnectAsync(server);
        var (ctx, runtime) = CreateRuntime();
        _ = runtime.Register(NativeTool("search", "native"), ctx);

        _ = await AcpMcpToolBridge.SyncToolsAsync(connection, runtime, ctx, Options("srv"));

        Assert.NotNull(runtime.Get("search"));
        Assert.NotNull(runtime.Get("mcp__srv__search"));
        var native = await ExecuteAsync(runtime, "search");
        AssertSuccessText(native, "native");
        var remote = await ExecuteAsync(runtime, "mcp__srv__search");
        AssertSuccessText(remote, "remote");
    }

    /// <summary>工具表里同一公开名出现两次 ⇒ 整次同步拒绝，且一个工具也不注册。</summary>
    [Fact]
    public async Task SyncToolsRejectsToolListWithDuplicateRawName()
    {
        await using var server = new BridgeServer
        {
            Tools = [MakeTool("dup"), MakeTool("dup")],
        };
        await using var connection = await ConnectAsync(server);
        var (ctx, runtime) = CreateRuntime();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => AcpMcpToolBridge.SyncToolsAsync(connection, runtime, ctx, Options("srv")));

        Assert.Equal(
            "mcp-client(srv): server listed tool \"dup\" more than once — invalid tool list",
            error.Message);
        Assert.Null(runtime.Get("mcp__srv__dup"));
    }

    /// <summary>抓取阶段失败时，上一代工具仍然在册（换代替换尚未开始）。</summary>
    [Fact]
    public async Task SyncToolsKeepsPreviousGenerationWhenFetchPhaseFails()
    {
        await using var server = new BridgeServer { Tools = [MakeTool("stable")] };
        await using var connection = await ConnectAsync(server);
        var (ctx, runtime) = CreateRuntime();

        var first = await AcpMcpToolBridge.SyncToolsAsync(
            connection, runtime, ctx, Options("srv"));
        Assert.NotNull(runtime.Get("mcp__srv__stable"));

        server.ListFailure = "network down";
        _ = await Assert.ThrowsAnyAsync<Exception>(
            () => AcpMcpToolBridge.SyncToolsAsync(
                connection, runtime, ctx, Options("srv"), first));

        Assert.NotNull(runtime.Get("mcp__srv__stable"));
        Assert.Single(first);
    }

    /// <summary>外来注册占住命名空间：整代回滚（连不冲突的那条也撤），占位者原样保留并记日志。</summary>
    [Fact]
    public async Task SyncToolsRollsBackWholeGenerationWhenForeignToolSquatsOnNamespace()
    {
        await using var server = new BridgeServer
        {
            Tools = [MakeTool("free"), MakeTool("taken")],
        };
        await using var connection = await ConnectAsync(server);
        var (ctx, runtime) = CreateRuntime();
        _ = runtime.Register(NativeTool("mcp__srv__taken", "squatter"), ctx);

        var disposers = await AcpMcpToolBridge.SyncToolsAsync(
            connection, runtime, ctx, Options("srv"));

        Assert.Empty(disposers);
        Assert.Null(runtime.Get("mcp__srv__free"));
        Assert.NotNull(runtime.Get("mcp__srv__taken"));
        AssertSuccessText(
            await ExecuteAsync(runtime, "mcp__srv__taken"),
            "squatter");
        var error = Assert.Single(ctx.Logger.Errors);
        Assert.Contains(
            "mcp-client(srv): tool registration failed, no tools registered:",
            error.Message,
            StringComparison.Ordinal);
    }

    /// <summary>严格初始同步（throw）：回滚后把原始注册冲突重新抛出。</summary>
    [Fact]
    public async Task SyncToolsThrowsRegistrationConflictWhenConfiguredToThrow()
    {
        await using var server = new BridgeServer
        {
            Tools = [MakeTool("free"), MakeTool("taken")],
        };
        await using var connection = await ConnectAsync(server);
        var (ctx, runtime) = CreateRuntime();
        _ = runtime.Register(NativeTool("mcp__srv__taken", "squatter"), ctx);

        _ = await Assert.ThrowsAsync<InvalidOperationException>(
            () => AcpMcpToolBridge.SyncToolsAsync(
                connection,
                runtime,
                ctx,
                Options("srv") with { RegistrationFailure = AcpMcpRegistrationFailure.Throw }));

        Assert.Null(runtime.Get("mcp__srv__free"));
        Assert.NotNull(runtime.Get("mcp__srv__taken"));
        Assert.Single(ctx.Logger.Errors);
    }

    /// <summary>重同步先释放上一代再装下一代；旧工具下架、新工具上架。</summary>
    [Fact]
    public async Task SyncToolsDisposesPreviousGenerationBeforeResyncing()
    {
        await using var server = new BridgeServer
        {
            Tools = [MakeTool("old_tool")],
        };
        await using var connection = await ConnectAsync(server);
        var (ctx, runtime) = CreateRuntime();

        var first = await AcpMcpToolBridge.SyncToolsAsync(
            connection, runtime, ctx, Options("srv"));
        Assert.NotNull(runtime.Get("mcp__srv__old_tool"));

        server.Tools = [MakeTool("new_tool")];
        var second = await AcpMcpToolBridge.SyncToolsAsync(
            connection, runtime, ctx, Options("srv"), first);

        Assert.Null(runtime.Get("mcp__srv__old_tool"));
        Assert.NotNull(runtime.Get("mcp__srv__new_tool"));
        Assert.Single(second);
    }

    /// <summary>
    /// 分页发现（SDK 自动翻页）之后：
    /// 受支持输出 schema 要求 <c>structuredContent</c>，缺了按输出违约失败；
    /// 词表外的输出 schema 退回无约束，结构化值原样保留。
    /// </summary>
    [Fact]
    public async Task SyncToolsValidatesAdvertisedOutputSchemasAndFallsBackForUnsupportedVocabulary()
    {
        await using var server = new BridgeServer
        {
            ListHandler = parameters => parameters?.Cursor is null
                ? new ListToolsResult
                {
                    Tools =
                    [
                        MakeTool(
                            "supported",
                            outputSchemaJson:
                                "{\"type\":\"object\",\"additionalProperties\":false,"
                                + "\"properties\":{\"answer\":{\"type\":\"integer\"}},\"required\":[\"answer\"]}"),
                    ],
                    NextCursor = "page-2",
                }
                : new ListToolsResult
                {
                    Tools =
                    [
                        MakeTool(
                            "future",
                            outputSchemaJson:
                                "{\"type\":\"object\",\"patternProperties\":{\"^x-\":{\"type\":\"string\"}}}"),
                    ],
                },
            CallHandler = (parameters, _) => ValueTask.FromResult(
                parameters!.Name == "supported"
                    ? TextResult("missing structured content")
                    : new CallToolResult
                    {
                        Content = [new TextContentBlock { Text = "kept" }],
                        StructuredContent = JsonDocument.Parse("{\"x-value\":\"kept\"}").RootElement.Clone(),
                    }),
        };
        await using var connection = await ConnectAsync(server);
        var (ctx, runtime) = CreateRuntime();

        _ = await AcpMcpToolBridge.SyncToolsAsync(connection, runtime, ctx, Options("srv"));

        Assert.NotNull(runtime.Get("mcp__srv__supported"));
        Assert.NotNull(runtime.Get("mcp__srv__future"));
        Assert.Equal(2, server.ClientTransport.ToolsListRequests);

        var missing = await ExecuteAsync(runtime, "mcp__srv__supported");
        var missingFailure = FailureOf(missing);
        Assert.Equal(ToolOutcomes.InvalidOutputCode, missingFailure.Error.Info?.Code);
        Assert.Contains("value.structuredContent", missingFailure.Error.Message, StringComparison.Ordinal);

        var fallback = await ExecuteAsync(runtime, "mcp__srv__future");
        var fallbackSuccess = SuccessOf(fallback);
        AssertJsonValue(
            fallbackSuccess.Value,
            "{\"content\":[{\"type\":\"text\",\"text\":\"kept\"}],\"structuredContent\":{\"x-value\":\"kept\"}}");
    }

    /// <summary>线上发原始名、模型参数原样转发；多个文本块以换行合并成单一模型文本。</summary>
    [Fact]
    public async Task SyncToolsCallsRawNameJoinsTextBlocksAndForwardsArguments()
    {
        await using var server = new BridgeServer
        {
            Tools = [MakeTool("echo")],
            CallHandler = (_, _) => ValueTask.FromResult(new CallToolResult
            {
                Content =
                [
                    new TextContentBlock { Text = "line1" },
                    new TextContentBlock { Text = "line2" },
                ],
            }),
        };
        await using var connection = await ConnectAsync(server);
        var (ctx, runtime) = CreateRuntime();

        _ = await AcpMcpToolBridge.SyncToolsAsync(connection, runtime, ctx, Options("srv"));
        var result = await ExecuteAsync(
            runtime,
            "mcp__srv__echo",
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["msg"] = "hi" });

        AssertSuccessText(result, "line1\nline2");
        var call = Assert.Single(server.Calls);
        Assert.Equal("echo", call.Name);
        Assert.NotNull(call.Arguments);
        Assert.Equal("hi", call.Arguments!["msg"].GetString());
        AssertJsonValue(
            SuccessOf(result).Value,
            "{\"content\":[{\"type\":\"text\",\"text\":\"line1\"},{\"type\":\"text\",\"text\":\"line2\"}]}");
    }

    /// <summary>规范化后的公开名在线上仍发送原始 MCP 名。</summary>
    [Fact]
    public async Task SyncToolsSendsRawNameForNormalizedPublicName()
    {
        await using var server = new BridgeServer
        {
            Tools = [MakeTool("admin.reset")],
            CallHandler = (_, _) => ValueTask.FromResult(TextResult("reset done")),
        };
        await using var connection = await ConnectAsync(server);
        var (ctx, runtime) = CreateRuntime();

        _ = await AcpMcpToolBridge.SyncToolsAsync(connection, runtime, ctx, Options("srv"));
        var publicName = AcpMcpClient.PublicToolName("srv", "admin.reset");
        var result = await ExecuteAsync(runtime, publicName);

        AssertSuccessText(result, "reset done");
        Assert.Equal("admin.reset", Assert.Single(server.Calls).Name);
    }

    /// <summary>MCP <c>isError: true</c> 经抛出映射成失败的 <see cref="ToolExecutionResult"/>。</summary>
    [Fact]
    public async Task SyncToolsMapsMcpIsErrorToFailure()
    {
        await using var server = new BridgeServer
        {
            Tools = [MakeTool("fail")],
            CallHandler = (_, _) => ValueTask.FromResult(new CallToolResult
            {
                Content = [new TextContentBlock { Text = "something went wrong" }],
                IsError = true,
            }),
        };
        await using var connection = await ConnectAsync(server);
        var (ctx, runtime) = CreateRuntime();

        _ = await AcpMcpToolBridge.SyncToolsAsync(connection, runtime, ctx, Options("srv"));
        var result = await ExecuteAsync(runtime, "mcp__srv__fail");

        var failure = FailureOf(result);
        Assert.Equal("something went wrong", failure.Error.Message);
        Assert.Equal("Error: something went wrong", Assert.IsType<TextBlock>(Assert.Single(failure.Content)).Text);
    }

    /// <summary>音频、嵌入资源、资源链接与空结果都投影成有界诊断文本。</summary>
    [Fact]
    public async Task SyncToolsProjectsNonTextBlocksIntoDiagnostics()
    {
        await using var server = new BridgeServer
        {
            Tools =
            [
                MakeTool("audio_tool"),
                MakeTool("res_tool"),
                MakeTool("link_tool"),
                MakeTool("empty_tool"),
            ],
            CallHandler = (parameters, _) => ValueTask.FromResult(parameters!.Name switch
            {
                "audio_tool" => new CallToolResult
                {
                    Content =
                    [
                        new AudioContentBlock
                        {
                            MimeType = "audio/mp3",
                            Data = Encoding.UTF8.GetBytes("AQ=="),
                        },
                    ],
                },
                "res_tool" => new CallToolResult
                {
                    Content =
                    [
                        new EmbeddedResourceBlock
                        {
                            Resource = new TextResourceContents { Uri = "memory://document", Text = "Recorded text." },
                        },
                    ],
                },
                "link_tool" => new CallToolResult
                {
                    Content =
                    [
                        new ResourceLinkBlock { Name = "Design", Uri = "https://example.test/design" },
                    ],
                },
                _ => new CallToolResult { Content = [] },
            }),
        };
        await using var connection = await ConnectAsync(server);
        var (ctx, runtime) = CreateRuntime();

        _ = await AcpMcpToolBridge.SyncToolsAsync(connection, runtime, ctx, Options("srv"));

        AssertSuccessText(
            await ExecuteAsync(runtime, "mcp__srv__audio_tool"),
            "[audio result unsupported: audio/mp3; raw audio data remains available to programmatic callers]");
        AssertSuccessText(
            await ExecuteAsync(runtime, "mcp__srv__res_tool"),
            "[embedded resource unsupported; raw resource data remains available to programmatic callers]");
        AssertSuccessText(
            await ExecuteAsync(runtime, "mcp__srv__link_tool"),
            "Resource link: Design (https://example.test/design)");
        AssertSuccessText(
            await ExecuteAsync(runtime, "mcp__srv__empty_tool"),
            "(empty_tool returned no model-visible content)");
    }

    /// <summary>
    /// 合法图像在无附件存储时明确拒绝但仍保留规范值；畸形批次按项诊断；
    /// <c>isError</c> 带图像时失败消息走未准入诊断。
    /// </summary>
    [Fact]
    public async Task SyncToolsRefusesImagesWithoutDurableRouteAndRejectsMalformedBatch()
    {
        await using var server = new BridgeServer
        {
            Tools = [MakeTool("img"), MakeTool("badimg"), MakeTool("imgfail")],
            CallHandler = (parameters, _) => ValueTask.FromResult(parameters!.Name switch
            {
                "img" => ImageResult(("AQ==", "image/png")),
                "badimg" => ImageResult(
                    ("AQ==", "image/png"),
                    ("AQ", "image/png"),
                    ("AQ==", "image/bmp"),
                    ("AR==", "image/png")),
                _ => FailImageResult(),
            }),
        };
        await using var connection = await ConnectAsync(server);
        var (ctx, runtime) = CreateRuntime();

        _ = await AcpMcpToolBridge.SyncToolsAsync(connection, runtime, ctx, Options("srv"));

        var ok = await ExecuteAsync(runtime, "mcp__srv__img");
        var okSuccess = SuccessOf(ok);
        Assert.Equal(
            "[image unavailable: image/png; no attachment store is mounted; raw image data remains available to programmatic callers]",
            Assert.IsType<TextBlock>(Assert.Single(okSuccess.Content)).Text);
        AssertJsonValue(
            okSuccess.Value,
            "{\"content\":[{\"type\":\"image\",\"data\":\"AQ==\",\"mimeType\":\"image/png\"}]}");

        var bad = await ExecuteAsync(runtime, "mcp__srv__badimg");
        var badSuccess = SuccessOf(bad);
        Assert.True(badSuccess.Content.Count == 4, $"expected 4 content blocks, got {badSuccess.Content.Count}");
        Assert.Equal(
            "[image unavailable: image/png; another image in the same result was invalid; raw image data remains available to programmatic callers]",
            Assert.IsType<TextBlock>(badSuccess.Content[0]).Text);
        Assert.Equal(
            "[image unavailable: image/png; the image data is not canonical base64; raw image data remains available to programmatic callers]",
            Assert.IsType<TextBlock>(badSuccess.Content[1]).Text);
        Assert.Equal(
            "[image unavailable: image/bmp; the declared media type is not PNG, JPEG, WebP, or GIF; raw image data remains available to programmatic callers]",
            Assert.IsType<TextBlock>(badSuccess.Content[2]).Text);
        Assert.Equal(
            "[image unavailable: image/png; the image data is not canonical base64; raw image data remains available to programmatic callers]",
            Assert.IsType<TextBlock>(badSuccess.Content[3]).Text);

        var failed = await ExecuteAsync(runtime, "mcp__srv__imgfail");
        var failure = FailureOf(failed);
        Assert.Equal(
            "Error: [image unavailable: image/png; this result was not admitted to durable model context; raw image data remains available to programmatic callers]",
            Assert.IsType<TextBlock>(Assert.Single(failure.Content)).Text);
    }

    /// <summary>单次调用超时被强制执行：慢服务端在预算后得到失败而不是无限等待。</summary>
    [Fact]
    public async Task SyncToolsEnforcesToolCallTimeout()
    {
        await using var server = new BridgeServer
        {
            Tools = [MakeTool("slow")],
            CallHandler = async (_, cancellationToken) =>
            {
                await Task.Delay(500, cancellationToken);
                return TextResult("late");
            },
        };
        await using var connection = await ConnectAsync(server, toolCallTimeoutMs: 100);
        var (ctx, runtime) = CreateRuntime();

        _ = await AcpMcpToolBridge.SyncToolsAsync(
            connection, runtime, ctx, Options("srv", toolCallTimeoutMs: 100));
        var result = await ExecuteAsync(runtime, "mcp__srv__slow");

        var failure = FailureOf(result);
        Assert.Contains("timed out after 100ms", failure.Error.Message, StringComparison.Ordinal);
        Assert.Single(server.Calls);
    }

    // ── createMcpToolDefinition ───────────────────────────────────────────────

    /// <summary>回调收到精确的执行身份、参数与原始取消信号；结构化结果按规范值保留。</summary>
    [Fact]
    public async Task CreateMcpToolDefinitionPreservesExecutionArgumentsAndStructuredResult()
    {
        var (ctx, runtime) = CreateRuntime();
        ToolExecution? observed = null;
        _ = ctx.On(ToolEvents.Execute, args =>
        {
            observed = (ToolExecution)args[0]!;
            return ((Func<object?>)args[^1]!)();
        });

        object? callArgs = null;
        ToolExecution? callExecution = null;
        var definition = AcpMcpToolBridge.CreateMcpToolDefinition(new AcpMcpToolDefinitionOptions
        {
            Name = "native_window",
            RawName = "window",
            Description = "Read the selected window.",
            InputSchema = Schema("{\"type\":\"object\",\"properties\":{\"window\":{\"type\":\"integer\"}}}"),
            OutputSchema = Schema("{\"type\":\"object\",\"properties\":{\"window\":{\"type\":\"integer\"}},\"required\":[\"window\"]}"),
            Call = (args, execution) =>
            {
                callArgs = args;
                callExecution = execution;
                return Task.FromResult<object?>(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["content"] = new List<object?>
                    {
                        new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["type"] = "text",
                            ["text"] = "Observed window.",
                        },
                    },
                    ["structuredContent"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["window"] = 7,
                    },
                });
            },
        });
        _ = runtime.Register(definition, ctx);

        var signal = new AbortController().Signal;
        var result = await runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("window-call"),
            "native_window",
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["window"] = 7 },
            signal));

        AssertJsonValue(callArgs, "{\"window\":7}");
        Assert.NotNull(observed);
        Assert.Same(observed, callExecution);
        Assert.Same(signal, observed!.Signal);
        var success = SuccessOf(result);
        Assert.Equal("Observed window.", Assert.IsType<TextBlock>(Assert.Single(success.Content)).Text);
        AssertJsonValue(
            success.Value,
            "{\"content\":[{\"type\":\"text\",\"text\":\"Observed window.\"}],\"structuredContent\":{\"window\":7}}");
    }

    /// <summary>外部结果先过 <c>CallToolResult</c> 形状校验：非对象、非对象块、缺字段的图像块都被拒。</summary>
    [Fact]
    public async Task CreateMcpToolDefinitionRejectsInvalidExternalResults()
    {
        object?[] invalidResults =
        [
            null,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["content"] = new List<object?> { 42L },
            },
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["content"] = new List<object?>
                {
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "image" },
                },
            },
            // 与 atob 等价的形状校验：多出的 padding（AQ=）与长度 mod 4 == 1（A）都不是 base64。
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["content"] = new List<object?>
                {
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["type"] = "audio",
                        ["data"] = "AQ=",
                        ["mimeType"] = "audio/mp3",
                    },
                },
            },
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["content"] = new List<object?>
                {
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["type"] = "audio",
                        ["data"] = "A",
                        ["mimeType"] = "audio/mp3",
                    },
                },
            },
        ];

        foreach (var invalid in invalidResults)
        {
            var (ctx, runtime) = CreateRuntime();
            var definition = AcpMcpToolBridge.CreateMcpToolDefinition(new AcpMcpToolDefinitionOptions
            {
                Name = "invalid_result",
                RawName = "invalid",
                Description = "External result fixture.",
                InputSchema = Schema("{\"type\":\"object\"}"),
                Call = (_, _) => Task.FromResult(invalid),
            });
            _ = runtime.Register(definition, ctx);

            var result = await ExecuteAsync(runtime, "invalid_result");

            var failure = FailureOf(result);
            Assert.Contains(
                "Tool \"invalid\" returned an invalid MCP result:",
                failure.Error.Message,
                StringComparison.Ordinal);
            Assert.StartsWith(
                "Error: Tool \"invalid\" returned an invalid MCP result:",
                Assert.IsType<TextBlock>(Assert.Single(failure.Content)).Text,
                StringComparison.Ordinal);
        }
    }

    /// <summary>要求任务式执行的上游工具在调服务端之前就被拒。</summary>
    [Fact]
    public async Task CreateMcpToolDefinitionRejectsTaskRequiredTools()
    {
        var (ctx, runtime) = CreateRuntime();
        var calls = 0;
        var definition = AcpMcpToolBridge.CreateMcpToolDefinition(new AcpMcpToolDefinitionOptions
        {
            Name = "task-only",
            RawName = "task-only",
            Description = "Task fixture.",
            InputSchema = Schema("{\"type\":\"object\"}"),
            TaskRequired = true,
            Call = (_, _) =>
            {
                calls++;
                return Task.FromResult<object?>(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["content"] = new List<object?>(),
                });
            },
        });
        _ = runtime.Register(definition, ctx);

        var result = await ExecuteAsync(runtime, "task-only");

        var failure = FailureOf(result);
        Assert.Contains(
            "Tool \"task-only\" requires task-based execution, which this bridge does not support",
            failure.Error.Message,
            StringComparison.Ordinal);
        Assert.Equal(0, calls);
    }

    /// <summary>
    /// 后置策略替换规范值后绕过外部形状校验：渲染路径对原始／不完整块给出稳定诊断文案。
    /// </summary>
    [Fact]
    public async Task CreateMcpToolDefinitionProjectsReplacedCanonicalValues()
    {
        (object?[] Blocks, string Expected)[] cases =
        [
            (
                [42L, null, new List<object?> { "nested" }],
                "[unsupported MCP content block: expected an object]\n"
                + "[unsupported MCP content block: expected an object]\n"
                + "[unsupported MCP content block: expected an object]"
            ),
            (
                [
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["type"] = "resource_link",
                        ["name"] = "Missing URI",
                    },
                ],
                "[resource link unavailable: the MCP block is missing its name or URI]"
            ),
            (
                [new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "video" }],
                "[unsupported MCP content type: video]"
            ),
            (
                [new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "image" }],
                "[image unavailable: unknown media type; this result was not admitted to durable model context; raw image data remains available to programmatic callers]"
            ),
            (
                [new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "audio" }],
                "[audio result unsupported: unknown media type; raw audio data remains available to programmatic callers]"
            ),
            (
                [new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "text" }],
                "(replace_probe returned no model-visible content)"
            ),
        ];

        foreach (var (blocks, expected) in cases)
        {
            var (ctx, runtime) = CreateRuntime();
            var definition = AcpMcpToolBridge.CreateMcpToolDefinition(new AcpMcpToolDefinitionOptions
            {
                Name = "replace_probe",
                RawName = "replace_probe",
                Description = "Replacement fixture.",
                InputSchema = Schema("{\"type\":\"object\"}"),
                Call = (_, _) => Task.FromResult<object?>(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["content"] = new List<object?>(),
                }),
            });
            _ = runtime.Register(definition, ctx);
            _ = ctx.On(
                ToolEvents.PostExecute,
                _ => PostToolDecisions.ReplaceValue(
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["content"] = blocks }));

            var result = await ExecuteAsync(runtime, "replace_probe");

            var success = SuccessOf(result);
            Assert.Equal(expected, Assert.IsType<TextBlock>(Assert.Single(success.Content)).Text);
            if (blocks.Length == 3 && blocks[0] is long)
            {
                AssertJsonValue(success.Value, "{\"content\":[42,null,[\"nested\"]]}");
            }
        }
    }

    /// <summary>
    /// 执行期准备好的图像投影只活到策略之前：换内容、换值与拦下三种决定各自胜出，
    /// 且换值的输出重走契约渲染。
    /// </summary>
    [Fact]
    public async Task PostExecuteDecisionsWinOverPreparedImageProjection()
    {
        static AcpMcpToolDefinitionOptions ImageOptions() => new()
        {
            Name = "img",
            RawName = "img",
            Description = "Image fixture.",
            InputSchema = Schema("{\"type\":\"object\"}"),
            Call = (_, _) => Task.FromResult<object?>(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["content"] = new List<object?>
                {
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["type"] = "image",
                        ["data"] = "AQ==",
                        ["mimeType"] = "image/png",
                    },
                },
            }),
        };

        // 换内容：策略替换直接胜出。
        {
            var (ctx, runtime) = CreateRuntime();
            _ = runtime.Register(AcpMcpToolBridge.CreateMcpToolDefinition(ImageOptions()), ctx);
            _ = ctx.On(
                ToolEvents.PostExecute,
                _ => PostToolDecisions.Replace([new TextBlock("policy replacement")]));
            var result = await ExecuteAsync(runtime, "img");
            AssertSuccessText(result, "policy replacement");
        }

        // 换值：重走输出契约，准备投影已被用掉。
        {
            var (ctx, runtime) = CreateRuntime();
            _ = runtime.Register(AcpMcpToolBridge.CreateMcpToolDefinition(ImageOptions()), ctx);
            _ = ctx.On(
                ToolEvents.PostExecute,
                _ => PostToolDecisions.ReplaceValue(
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["content"] = new List<object?>
                        {
                            new Dictionary<string, object?>(StringComparer.Ordinal)
                            {
                                ["type"] = "text",
                                ["text"] = "value replacement",
                            },
                        },
                    }));
            var result = await ExecuteAsync(runtime, "img");
            AssertSuccessText(result, "value replacement");
        }

        // 拦下：失败内容由策略反馈决定。
        {
            var (ctx, runtime) = CreateRuntime();
            _ = runtime.Register(AcpMcpToolBridge.CreateMcpToolDefinition(ImageOptions()), ctx);
            _ = ctx.On(
                ToolEvents.PostExecute,
                _ => PostToolDecisions.Block([new TextBlock("blocked by policy")]));
            var result = await ExecuteAsync(runtime, "img");
            var failure = FailureOf(result);
            Assert.Equal("blocked by policy", Assert.IsType<TextBlock>(Assert.Single(failure.Content)).Text);
        }
    }

    // ── 图像准入与投影（§1087） ─────────────────────────────────────────────

    /// <summary>
    /// 经 <c>SyncToolsAsync</c> 注入宿主服务后，一批已准入图像按原位置投影成 <see cref="ImageBlock"/>
    /// 且规范值保留原样；保存入参保持解码字节与媒体类型，路由查询用的是执行身份上的精确路由。
    /// </summary>
    [Fact]
    public async Task SyncToolsProjectsAdmittedImagesInPlaceAndPreservesCanonicalValue()
    {
        await using var server = new BridgeServer
        {
            Tools = [MakeTool("shot")],
            CallHandler = (_, _) => ValueTask.FromResult(MixedImageResult()),
        };
        await using var connection = await ConnectAsync(server);
        var (ctx, runtime) = CreateRuntime();
        ToolExecution? observed = null;
        _ = ctx.On(ToolEvents.Execute, args =>
        {
            observed = (ToolExecution)args[0]!;
            return ((Func<object?>)args[^1]!)();
        });

        var firstRef = new ImageAttachmentRef(
            new AttachmentId("sha256:" + new string('a', 64)),
            ImageMediaType.Png,
            1,
            1,
            1,
            "a.png");
        var secondRef = new ImageAttachmentRef(
            new AttachmentId("sha256:" + new string('b', 64)),
            ImageMediaType.Jpeg,
            1,
            2,
            2,
            "b.jpg");
        List<IReadOnlyList<AcpSavedImage>> saveCalls = [];
        (string Provider, string Model)? query = null;
        CancellationToken? queryToken = null;
        ToolExecution? routedExecution = null;
        var services = new AcpMcpImageAdmissionServices(
            StoreMounted: true,
            SaveImages: images =>
            {
                saveCalls.Add(images);
                return ValueTask.FromResult<IReadOnlyList<ImageAttachmentRef>>([firstRef, secondRef]);
            },
            LlmMounted: true,
            ResolveRoute: execution =>
            {
                routedExecution = execution;
                return new AcpAdmissionRoute("prov", "model-x");
            },
            ResolveModelInfo: (provider, model, cancellationToken) =>
            {
                query = (provider, model);
                queryToken = cancellationToken;
                return ValueTask.FromResult<LlmModelInfo?>(ImageCapableModel());
            });

        _ = await AcpMcpToolBridge.SyncToolsAsync(
            connection, runtime, ctx, Options("srv") with { ImageAdmission = services });
        var result = await ExecuteAsync(runtime, "mcp__srv__shot");

        var success = SuccessOf(result);
        Assert.NotNull(observed);
        Assert.Same(observed, routedExecution);
        Assert.Equal(("prov", "model-x"), query);
        Assert.Equal(observed!.Signal.Token, queryToken);
        Assert.True(success.Content.Count == 5, $"expected 5 content blocks, got {success.Content.Count}");
        Assert.Equal("before", Assert.IsType<TextBlock>(success.Content[0]).Text);
        var firstImage = Assert.IsType<ImageBlock>(success.Content[1]);
        Assert.Equal(firstRef, firstImage.Attachment);
        Assert.False(firstImage.Offloaded);
        Assert.Equal("middle", Assert.IsType<TextBlock>(success.Content[2]).Text);
        var secondImage = Assert.IsType<ImageBlock>(success.Content[3]);
        Assert.Equal(secondRef, secondImage.Attachment);
        Assert.False(secondImage.Offloaded);
        Assert.Equal("after", Assert.IsType<TextBlock>(success.Content[4]).Text);

        var saved = Assert.Single(saveCalls);
        Assert.True(saved.Count == 2, $"expected 2 saved images, got {saved.Count}");
        Assert.Equal("image/png", saved[0].MediaType);
        Assert.Equal(new byte[] { 0x01 }, saved[0].Data);
        Assert.Equal("image/jpeg", saved[1].MediaType);
        Assert.Equal(new byte[] { 0x02 }, saved[1].Data);

        AssertJsonValue(
            success.Value,
            "{\"content\":["
            + "{\"type\":\"text\",\"text\":\"before\"},"
            + "{\"type\":\"image\",\"data\":\"AQ==\",\"mimeType\":\"image/png\"},"
            + "{\"type\":\"text\",\"text\":\"middle\"},"
            + "{\"type\":\"image\",\"data\":\"Ag==\",\"mimeType\":\"image/jpeg\"},"
            + "{\"type\":\"text\",\"text\":\"after\"}]}");
    }

    /// <summary>
    /// 准入链每一道拒绝门都投影对应稳定诊断文本、保留规范值，并且拒绝发生在写存储之前。
    /// </summary>
    [Fact]
    public async Task SyncToolsRefusesImagesWithStableDiagnosticsAtEachAdmissionGate()
    {
        var saves = 0;
        AcpMcpImageAdmissionServices Services(
            bool storeMounted = true,
            bool llmMounted = true,
            Func<ToolExecution, AcpAdmissionRoute?>? resolveRoute = null,
            Func<string, string, CancellationToken, ValueTask<LlmModelInfo?>>? resolveModelInfo = null) =>
            new(
                StoreMounted: storeMounted,
                SaveImages: _ =>
                {
                    saves++;
                    return ValueTask.FromResult<IReadOnlyList<ImageAttachmentRef>>([PngRef()]);
                },
                LlmMounted: llmMounted,
                ResolveRoute: resolveRoute ?? (_ => new AcpAdmissionRoute("prov", "model-x")),
                ResolveModelInfo: resolveModelInfo ?? ((_, _, _) => ValueTask.FromResult<LlmModelInfo?>(ImageCapableModel())));

        // 无服务对象（未注入接缝）与显式未挂载存储共用同一诊断。
        await AssertImageDiagnosticAsync(null, "no attachment store is mounted");
        await AssertImageDiagnosticAsync(
            Services(storeMounted: false), "no attachment store is mounted");
        Assert.Equal(0, saves);

        // 路由无法解析：执行身份给不出路由，或模型目录服务缺席。
        await AssertImageDiagnosticAsync(
            Services(resolveRoute: _ => null), "the current model route could not be resolved");
        await AssertImageDiagnosticAsync(
            Services(llmMounted: false), "the current model route could not be resolved");
        Assert.Equal(0, saves);

        // 目录查询抛错与「查不到声明」不同：前者不可验证，后者明确不含图片输入。
        await AssertImageDiagnosticAsync(
            Services(resolveModelInfo: (_, _, _) => throw new IOException("catalog offline")),
            "the current model route could not be verified");
        await AssertImageDiagnosticAsync(
            Services(resolveModelInfo: (_, _, _) => ValueTask.FromResult<LlmModelInfo?>(null)),
            "model \"model-x\" does not declare image input");
        await AssertImageDiagnosticAsync(
            Services(resolveModelInfo: (_, _, _) => ValueTask.FromResult<LlmModelInfo?>(TextOnlyModel())),
            "model \"model-x\" does not declare image input");
        await AssertImageDiagnosticAsync(
            Services(resolveModelInfo: (_, _, _) => ValueTask.FromResult<LlmModelInfo?>(UnknownModalityModel())),
            "model \"model-x\" does not declare image input");
        Assert.Equal(0, saves);
    }

    /// <summary>模型路由查询期间到来取消：写存储前检查到已中止，整批图投影成取消诊断。</summary>
    [Fact]
    public async Task SyncToolsReportsCancellationBeforeImageStorage()
    {
        var controller = new AbortController();
        var saves = 0;
        var services = new AcpMcpImageAdmissionServices(
            StoreMounted: true,
            SaveImages: _ =>
            {
                saves++;
                return ValueTask.FromResult<IReadOnlyList<ImageAttachmentRef>>([PngRef()]);
            },
            LlmMounted: true,
            ResolveRoute: _ => new AcpAdmissionRoute("prov", "model-x"),
            ResolveModelInfo: (_, _, _) =>
            {
                controller.Abort(new OperationCanceledException("canceled while verifying route"));
                return ValueTask.FromResult<LlmModelInfo?>(ImageCapableModel());
            });
        var definition = ImageDefinition(services);
        var execution = new ToolExecution(
            new ToolCallId("call-1"),
            new ToolCallId("call-1"),
            "img",
            new Dictionary<string, object?>(StringComparer.Ordinal),
            controller.Signal);

        // 直接走工具定义（不经 ToolRuntime 取消结局改写）才能看见投影层对已中止信号的诊断。
        var value = await definition.Execute(null, new ToolRunContext(execution));

        Assert.Equal(0, saves);
        ToolExecutionResult result = new ToolExecutionResult.Success(
            value,
            [new TextBlock(
                "lead\n[image unavailable: image/png; this result was not admitted to durable model context; raw image data remains available to programmatic callers]")]);
        var projected = definition.ProjectContent!(execution, result);

        Assert.NotNull(projected);
        Assert.True(projected!.Count == 2, $"expected 2 content blocks, got {projected.Count}");
        Assert.Equal("lead", Assert.IsType<TextBlock>(projected[0]).Text);
        Assert.Equal(
            "[image unavailable: image/png; the tool call was canceled before image storage; raw image data remains available to programmatic callers]",
            Assert.IsType<TextBlock>(projected[1]).Text);
        AssertJsonValue(
            value,
            "{\"content\":[{\"type\":\"text\",\"text\":\"lead\"},"
            + "{\"type\":\"image\",\"data\":\"AQ==\",\"mimeType\":\"image/png\"}]}");
    }

    /// <summary>
    /// 写存储失败按结构化 code 分流：九个 image-admission code 报「image admission rejected」，
    /// 存储耐久故障（含非准入附件码与普通异常）报固定「durable image storage rejected」。
    /// </summary>
    [Fact]
    public async Task SyncToolsClassifiesImageStorageFailures()
    {
        AcpMcpImageAdmissionServices Services(Func<IReadOnlyList<AcpSavedImage>, ValueTask<IReadOnlyList<ImageAttachmentRef>>> saveImages) =>
            new(
                StoreMounted: true,
                SaveImages: saveImages,
                LlmMounted: true,
                ResolveRoute: _ => new AcpAdmissionRoute("prov", "model-x"),
                ResolveModelInfo: (_, _, _) => ValueTask.FromResult<LlmModelInfo?>(ImageCapableModel()));

        await AssertImageDiagnosticAsync(
            Services(_ => throw new AcpAttachmentException("image is too large", "IMAGE_TOO_LARGE")),
            "image admission rejected the result: image is too large");
        await AssertImageDiagnosticAsync(
            Services(_ => throw new AcpAttachmentException("write failed", "ATTACHMENT_WRITE_FAILED")),
            "durable image storage rejected the result");
        await AssertImageDiagnosticAsync(
            Services(_ => throw new IOException("disk full")),
            "durable image storage rejected the result");
    }

    /// <summary>存储拒绝整批时，批次内每张图都得到同一条诊断而不是只处理第一张。</summary>
    [Fact]
    public async Task SyncToolsProjectsDiagnosticForEveryImageWhenStorageRejectsBatch()
    {
        var services = new AcpMcpImageAdmissionServices(
            StoreMounted: true,
            SaveImages: _ => throw new AcpAttachmentException("too many images", "TOO_MANY_IMAGES"),
            LlmMounted: true,
            ResolveRoute: _ => new AcpAdmissionRoute("prov", "model-x"),
            ResolveModelInfo: (_, _, _) => ValueTask.FromResult<LlmModelInfo?>(ImageCapableModel()));
        var (ctx, runtime) = CreateRuntime();
        var definition = AcpMcpToolBridge.CreateMcpToolDefinition(new AcpMcpToolDefinitionOptions
        {
            Name = "pair",
            RawName = "pair",
            Description = "Two-image fixture.",
            InputSchema = Schema("{\"type\":\"object\"}"),
            ImageAdmission = services,
            Call = (_, _) => Task.FromResult<object?>(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["content"] = new List<object?>
                {
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["type"] = "image",
                        ["data"] = "AQ==",
                        ["mimeType"] = "image/png",
                    },
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["type"] = "image",
                        ["data"] = "Ag==",
                        ["mimeType"] = "image/png",
                    },
                },
            }),
        });
        _ = runtime.Register(definition, ctx);

        var result = await ExecuteAsync(runtime, "pair");

        var success = SuccessOf(result);
        Assert.True(success.Content.Count == 2, $"expected 2 content blocks, got {success.Content.Count}");
        foreach (var block in success.Content)
        {
            Assert.Equal(
                "[image unavailable: image/png; image admission rejected the result: too many images; raw image data remains available to programmatic callers]",
                Assert.IsType<TextBlock>(block).Text);
        }
    }

    // ── 夹具 ──────────────────────────────────────────────────────────────────

    private static ToolDefinition ImageDefinition(AcpMcpImageAdmissionServices? admission) =>
        AcpMcpToolBridge.CreateMcpToolDefinition(new AcpMcpToolDefinitionOptions
        {
            Name = "img",
            RawName = "img",
            Description = "Image fixture.",
            InputSchema = Schema("{\"type\":\"object\"}"),
            ImageAdmission = admission,
            Call = (_, _) => Task.FromResult<object?>(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["content"] = new List<object?>
                {
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["type"] = "text",
                        ["text"] = "lead",
                    },
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["type"] = "image",
                        ["data"] = "AQ==",
                        ["mimeType"] = "image/png",
                    },
                },
            }),
        });

    private static async Task AssertImageDiagnosticAsync(
        AcpMcpImageAdmissionServices? admission,
        string reason)
    {
        var (ctx, runtime) = CreateRuntime();
        _ = runtime.Register(ImageDefinition(admission), ctx);

        var result = await ExecuteAsync(runtime, "img");

        var success = SuccessOf(result);
        Assert.True(success.Content.Count == 2, $"expected 2 content blocks, got {success.Content.Count}");
        Assert.Equal("lead", Assert.IsType<TextBlock>(success.Content[0]).Text);
        Assert.Equal(
            $"[image unavailable: image/png; {reason}; raw image data remains available to programmatic callers]",
            Assert.IsType<TextBlock>(success.Content[1]).Text);
        AssertJsonValue(
            success.Value,
            "{\"content\":[{\"type\":\"text\",\"text\":\"lead\"},"
            + "{\"type\":\"image\",\"data\":\"AQ==\",\"mimeType\":\"image/png\"}]}");
    }

    private static ImageAttachmentRef PngRef() =>
        new(new AttachmentId("sha256:" + new string('a', 64)), ImageMediaType.Png, 1, 1, 1, "a.png");

    private static LlmModelInfo ImageCapableModel() => new()
    {
        Provider = "prov",
        Id = "model-x",
        Name = "Model X",
        InputModalities = [ModelModality.Text, ModelModality.Image],
    };

    private static LlmModelInfo TextOnlyModel() => new()
    {
        Provider = "prov",
        Id = "model-x",
        Name = "Model X",
        InputModalities = [ModelModality.Text],
    };

    private static LlmModelInfo UnknownModalityModel() => new()
    {
        Provider = "prov",
        Id = "model-x",
        Name = "Model X",
        InputModalities = null,
    };

    private static CallToolResult MixedImageResult() => new()
    {
        Content =
        [
            new TextContentBlock { Text = "before" },
            new ImageContentBlock { Data = Encoding.UTF8.GetBytes("AQ=="), MimeType = "image/png" },
            new TextContentBlock { Text = "middle" },
            new ImageContentBlock { Data = Encoding.UTF8.GetBytes("Ag=="), MimeType = "image/jpeg" },
            new TextContentBlock { Text = "after" },
        ],
    };

    private static AcpMcpToolBridgeOptions Options(string serverName, int toolCallTimeoutMs = 60_000) =>
        new() { ServerName = serverName, ToolCallTimeoutMs = toolCallTimeoutMs };

    private static (Context Ctx, ToolRuntime Tools) CreateRuntime()
    {
        var ctx = new Context();
        _ = new PromptService(ctx, new SystemPromptConfig());
        var tools = new ToolRuntime(ctx, new ToolRuntimeConfig());
        return (ctx, tools);
    }

    private static AcpMcpStdioConfig StdioConfig(int toolCallTimeoutMs = 60_000) =>
        new(
            "srv",
            Environment.ProcessPath!,
            [],
            new Dictionary<string, string>(StringComparer.Ordinal),
            Path.GetTempPath(),
            FailOnStartupError: true)
        {
            ToolCallTimeoutMs = toolCallTimeoutMs,
        };

    private static Task<AcpMcpConnection> ConnectAsync(BridgeServer server, int toolCallTimeoutMs = 60_000) =>
        AcpMcpClient.ConnectAsync(
            StdioConfig(toolCallTimeoutMs),
            _ => new MemoryClientTransport(server.ClientTransport));

    private static Task<ToolExecutionResult> ExecuteAsync(
        ToolRuntime runtime,
        string name,
        object? arguments = null,
        AbortSignal? signal = null)
        => runtime.ExecuteAsync(new ToolExecutionInput(
            new ToolCallId("call-1"),
            name,
            arguments ?? new Dictionary<string, object?>(StringComparer.Ordinal),
            signal ?? new AbortController().Signal));

    private static Tool MakeTool(string name, string? description = null, string? outputSchemaJson = null)
    {
        var tool = new Tool
        {
            Name = name,
            Description = description,
            InputSchema = JsonDocument.Parse("{\"type\":\"object\"}").RootElement.Clone(),
        };
        if (outputSchemaJson is not null)
        {
            tool.OutputSchema = JsonDocument.Parse(outputSchemaJson).RootElement.Clone();
        }

        return tool;
    }

    private static IReadOnlyDictionary<string, object?> Schema(string json) =>
        (IReadOnlyDictionary<string, object?>)JsonNodes.From(JsonNode.Parse(json))!;

    private static ToolDefinition NativeTool(string name, string text) =>
        new(
            new ToolSchema(
                name,
                "Native",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = JsonSchemaTypes.Object }),
            new ToolOutputDefinition(
                JsonSchemaGuard.AssertSupportedJsonSchema(
                    new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = JsonSchemaTypes.String }),
                (_, value) => [new TextBlock((string)value!)]),
            (_, _) => Task.FromResult<object?>(text));

    private static CallToolResult TextResult(string text) =>
        new() { Content = [new TextContentBlock { Text = text }] };

    private static CallToolResult ImageResult(params (string Data, string MimeType)[] images)
    {
        var content = new List<ModelContextProtocol.Protocol.ContentBlock>(images.Length);
        foreach (var (data, mimeType) in images)
        {
            content.Add(new ImageContentBlock
            {
                Data = Encoding.UTF8.GetBytes(data),
                MimeType = mimeType,
            });
        }

        return new CallToolResult { Content = content };
    }

    private static CallToolResult FailImageResult()
    {
        var result = ImageResult(("AQ==", "image/png"));
        result.IsError = true;
        return result;
    }

    private static ToolExecutionResult.Success SuccessOf(ToolExecutionResult result)
    {
        if (result is ToolExecutionResult.Success success)
        {
            return success;
        }

        var detail = result is ToolExecutionResult.Failure failure ? failure.Error.Message : "unknown result";
        Assert.Fail($"expected success, got failure: {detail}");
        throw new InvalidOperationException();
    }

    private static ToolExecutionResult.Failure FailureOf(ToolExecutionResult result)
    {
        if (result is ToolExecutionResult.Failure failure)
        {
            return failure;
        }

        Assert.Fail("expected failure, got success");
        throw new InvalidOperationException();
    }

    private static void AssertSuccessText(ToolExecutionResult result, string expected)
    {
        var success = SuccessOf(result);
        Assert.Equal(expected, Assert.IsType<TextBlock>(Assert.Single(success.Content)).Text);
    }

    private static void AssertJsonValue(object? value, string expectedJson)
    {
        var actualNode = JsonNodes.To(value);
        var expectedNode = JsonNode.Parse(expectedJson);
        Assert.True(
            JsonNode.DeepEquals(expectedNode, actualNode),
            $"expected {expectedJson}, got {JsonNodes.Text(actualNode)}");
    }

    /// <summary>测试用 MCP 服务端：可变的工具表、列表／调用处理器，并记录收到的 <c>tools/call</c>。</summary>
    private sealed class BridgeServer : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _running;
        private readonly Lock _gate = new();

        public BridgeServer()
        {
            (ClientTransport, var serverTransport) = MemoryTransport.CreatePair();
            var handlers = new McpServerHandlers
            {
                ListToolsHandler = (context, _) => ValueTask.FromResult(HandleList(context.Params)),
                CallToolHandler = (context, cancellationToken) =>
                    HandleCallAsync(context.Params, cancellationToken),
            };
            var options = new McpServerOptions
            {
                ServerInfo = new Implementation { Name = "fixture", Version = "1.0.0" },
                Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
                Handlers = handlers,
            };
            _running = McpServer.Create(serverTransport, options).RunAsync(_cts.Token);
        }

        public MemoryTransport ClientTransport { get; }

        public List<Tool> Tools { get; set; } = [];

        public string? ListFailure { get; set; }

        public Func<ListToolsRequestParams?, ListToolsResult>? ListHandler { get; set; }

        public Func<CallToolRequestParams, CancellationToken, ValueTask<CallToolResult>>? CallHandler { get; set; }

        public List<(string Name, Dictionary<string, JsonElement>? Arguments)> Calls { get; } = [];

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try
            {
                await _running.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 取消／传输关闭都算正常收尾。
            }

            _cts.Dispose();
        }

        private ListToolsResult HandleList(ListToolsRequestParams? parameters)
        {
            if (ListFailure is { } failure)
            {
                throw new InvalidOperationException(failure);
            }

            return ListHandler is { } handler
                ? handler(parameters)
                : new ListToolsResult { Tools = [.. Tools] };
        }

        private async ValueTask<CallToolResult> HandleCallAsync(
            CallToolRequestParams parameters,
            CancellationToken cancellationToken)
        {
            var arguments = parameters.Arguments is { } map
                ? new Dictionary<string, JsonElement>(map, StringComparer.Ordinal)
                : null;
            lock (_gate)
            {
                Calls.Add((parameters.Name, arguments));
            }

            if (CallHandler is { } handler)
            {
                return await handler(parameters, cancellationToken).ConfigureAwait(false);
            }

            return TextResult("ok");
        }
    }

    /// <summary>一对进程内传输：各有一个收件通道，发送即写进对端。</summary>
    private sealed class MemoryTransport : ITransport
    {
        private readonly Channel<JsonRpcMessage> _incoming =
            Channel.CreateUnbounded<JsonRpcMessage>();
        private MemoryTransport? _peer;

        public string SessionId => "memory";

        public ChannelReader<JsonRpcMessage> MessageReader => _incoming.Reader;

        /// <summary>本传输上发出的 <c>tools/list</c> 请求数（翻页判据的观测点）。</summary>
        public int ToolsListRequests { get; private set; }

        public static (MemoryTransport Client, MemoryTransport Server) CreatePair()
        {
            var client = new MemoryTransport();
            var server = new MemoryTransport();
            client._peer = server;
            server._peer = client;
            return (client, server);
        }

        public Task SendMessageAsync(
            JsonRpcMessage message,
            CancellationToken cancellationToken = default)
        {
            if (message is JsonRpcRequest request && request.Method == "tools/list")
            {
                ToolsListRequests++;
            }

            message.JsonRpc = "2.0";
            return _peer!._incoming.Writer.WriteAsync(message, cancellationToken).AsTask();
        }

        public ValueTask DisposeAsync()
        {
            _incoming.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>把预先连好的内存传输交给 <c>McpClient</c> 的接缝。</summary>
    private sealed class MemoryClientTransport(MemoryTransport transport) : IClientTransport
    {
        public string Name => "memory";

        public Task<ITransport> ConnectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ITransport>(transport);
    }
}
