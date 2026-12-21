namespace Dsh.Acp.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Sdk.Protocol;

/// <summary>
/// 四格简单 handler 经 JSON-RPC 的可观察行为（上游 <c>bridge.spec.ts:76/98/104/128</c>）。
/// </summary>
public sealed class AcpBridgeHandlersTests
{
    // 并发 prompt/close 可能在两帧写出前拿到同一 Frames.Count；id 必须独立递增。
    private static int _nextRequestId;

    [Fact]
    public async Task T225APromptForAClosedSessionIsRejected()
    {
        var (dispatcher, output, _) = Make();
        var cwd = Path.GetTempPath();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = cwd, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "closed" }),
        });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal($"unknown session: {sessionId}", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T226APromptWithoutABlockArrayIsRejected()
    {
        var (dispatcher, output, _) = Make();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/prompt",
            new JsonObject { ["sessionId"] = sessionId, ["prompt"] = "hello" });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("session/prompt requires a prompt array", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T227AnAdmittedPromptFailsLoudInsteadOfFakingAStopReason()
    {
        var (dispatcher, output, _) = Make();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
        });

        Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
        Assert.Null(response["result"]);
    }

    [Fact]
    public async Task T228CancelForAnUnknownSessionIsANoOpNotification()
    {
        var (dispatcher, output, _) = Make();

        await dispatcher.HandleLineAsync("""
            {"jsonrpc":"2.0","method":"session/cancel","params":{"sessionId":"missing"}}
            """);

        Assert.Empty(output.Frames);
    }

    [Fact]
    public async Task T229InitializeIgnoresTheRequestedVersion()
    {
        var (dispatcher, output, _) = Make();

        var response = await SendAsync(dispatcher, output, "initialize",
            new JsonObject
            {
                ["protocolVersion"] = 0,
                ["clientCapabilities"] = new JsonObject { ["_meta"] = new JsonObject { ["terminal_output"] = true } },
            });

        var result = response["result"]!.AsObject();
        Assert.Equal(1, result["protocolVersion"]!.GetValue<int>());
        Assert.Equal("deepseek-harness-acp", result["agentInfo"]!["name"]!.GetValue<string>());
        Assert.Equal("0.0.1", result["agentInfo"]!["version"]!.GetValue<string>());
        Assert.True(result["agentCapabilities"]!["mcpCapabilities"]!["http"]!.GetValue<bool>());
        Assert.False(result["agentCapabilities"]!["promptCapabilities"]!["image"]!.GetValue<bool>());
        Assert.Empty(result["authMethods"]!.AsArray());
    }

    [Fact]
    public async Task T230ImageCapabilityComesFromTheHostNotTheClient()
    {
        var (dispatcher, output, _) = Make(imagePromptEnabled: true);

        var response = await SendAsync(dispatcher, output, "initialize",
            new JsonObject { ["protocolVersion"] = 1, ["clientCapabilities"] = new JsonObject() });

        var prompt = response["result"]!["agentCapabilities"]!["promptCapabilities"]!;
        Assert.True(prompt["image"]!.GetValue<bool>());
        Assert.False(prompt["audio"]!.GetValue<bool>());
        Assert.False(prompt["embeddedContext"]!.GetValue<bool>());
    }

    [Fact]
    public async Task T231ClientSuppliedAgentIdentityIsNotEchoed()
    {
        var (dispatcher, output, _) = Make();

        var response = await SendAsync(dispatcher, output, "initialize", new JsonObject
        {
            ["protocolVersion"] = 999,
            ["agentInfo"] = new JsonObject { ["name"] = "spoofed", ["version"] = "9.9.9" },
            ["agentCapabilities"] = new JsonObject { ["promptCapabilities"] = new JsonObject { ["image"] = true } },
        });

        Assert.Equal(1, response["result"]!["protocolVersion"]!.GetValue<int>());
        Assert.Equal("deepseek-harness-acp", response["result"]!["agentInfo"]!["name"]!.GetValue<string>());
        Assert.False(response["result"]!["agentCapabilities"]!["promptCapabilities"]!["image"]!.GetValue<bool>());
    }

    [Fact]
    public async Task T232SessionCapabilityMarkersAreEmptyObjects()
    {
        var (dispatcher, output, _) = Make();

        var response = await SendAsync(dispatcher, output, "initialize", new JsonObject());

        var session = response["result"]!["agentCapabilities"]!["sessionCapabilities"]!;
        Assert.Empty(session["close"]!.AsObject());
        Assert.Empty(session["list"]!.AsObject());
        Assert.Empty(session["resume"]!.AsObject());
    }

    [Fact]
    public async Task T237ResumingAnActiveSessionIsRejected()
    {
        var (dispatcher, output, _) = Make();
        var cwd = Path.GetTempPath();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = cwd, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/resume",
            new JsonObject { ["sessionId"] = sessionId, ["cwd"] = cwd });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal($"session is already active: {sessionId}", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T238AResumableHeaderFailsLoudInsteadOfFakingConfigOptions()
    {
        var (dispatcher, output, _) = Make();
        var cwd = Path.GetTempPath();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = cwd, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });

        var response = await SendAsync(dispatcher, output, "session/resume",
            new JsonObject { ["sessionId"] = sessionId, ["cwd"] = cwd });

        Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
        Assert.Null(response["result"]);
    }

    [Fact]
    public async Task T239AResumeWithAMismatchedCwdIsRejected()
    {
        var (dispatcher, output, _) = Make();
        var cwd = Path.GetTempPath();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = cwd, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });
        var other = Path.Combine(cwd, "other");

        var response = await SendAsync(dispatcher, output, "session/resume",
            new JsonObject { ["sessionId"] = sessionId, ["cwd"] = other });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal($"session cwd does not match: {other}", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T240AnUnknownResumeIdIsNotResumable()
    {
        var (dispatcher, output, _) = Make();

        var response = await SendAsync(dispatcher, output, "session/resume",
            new JsonObject { ["sessionId"] = "missing", ["cwd"] = Path.GetTempPath() });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("session is not resumable: missing", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T241AConfigChangeForAnUnknownSessionIsRejected()
    {
        var (dispatcher, output, _) = Make();

        var response = await SendAsync(dispatcher, output, "session/set_config_option",
            new JsonObject { ["sessionId"] = "missing", ["configId"] = "model", ["value"] = "x" });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("unknown session: missing", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T242ANonStringConfigValueIsRejected()
    {
        var (dispatcher, output, _) = Make();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/set_config_option",
            new JsonObject { ["sessionId"] = sessionId, ["configId"] = "model", ["value"] = 7 });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("value requires a string", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T243AnUnknownConfigIdIsRejected()
    {
        var (dispatcher, output, _) = Make();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/set_config_option",
            new JsonObject { ["sessionId"] = sessionId, ["configId"] = "private_option", ["value"] = "x" });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("unknown session config option: private_option", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T244AnAdmittedConfigChangeFailsLoud()
    {
        var (dispatcher, output, _) = Make();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/set_config_option",
            new JsonObject { ["sessionId"] = sessionId, ["configId"] = "model", ["value"] = "advertised" });

        Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
        Assert.Null(response["result"]);
    }

    [Fact]
    public void T259ModelOptionProjectsGroupsAndValues()
    {
        var option = new AcpModelConfigOption(
            """
            ["mock","plain"]
            """,
            [
                new AcpConfigOptionGroup("mock", "Mock", [
                    new AcpConfigOptionValue("""
                        ["mock","plain"]
                        """, "Mock Plain"),
                    new AcpConfigOptionValue("""
                        ["mock","deep"]
                        """, "Mock Deep", "larger"),
                ]),
            ]);

        var wire = AcpConfigOptionWire.ToJsonArray([option]);
        var item = Assert.Single(wire)!.AsObject();

        Assert.Equal("model", item["id"]!.GetValue<string>());
        Assert.Equal("select", item["type"]!.GetValue<string>());
        Assert.Equal("""["mock","plain"]""", item["currentValue"]!.GetValue<string>());
        var group = Assert.Single(item["options"]!.AsArray())!.AsObject();
        Assert.Equal("mock", group["group"]!.GetValue<string>());
        var values = group["options"]!.AsArray();
        Assert.Equal(2, values.Count);
        Assert.Null(values[0]!["description"]);
        Assert.Equal("larger", values[1]!["description"]!.GetValue<string>());
    }

    [Fact]
    public void T260ReasoningOptionProjectsFlatValues()
    {
        var option = new AcpReasoningConfigOption(
            "",
            [new AcpConfigOptionValue("low", "Low"), new AcpConfigOptionValue("high", "High")]);

        var wire = AcpConfigOptionWire.ToJsonArray([option]);
        var item = Assert.Single(wire)!.AsObject();

        Assert.Equal("reasoning_effort", item["id"]!.GetValue<string>());
        Assert.Equal("thought_level", item["category"]!.GetValue<string>());
        Assert.Equal("", item["currentValue"]!.GetValue<string>());
        var values = item["options"]!.AsArray();
        Assert.Equal("low", values[0]!["value"]!.GetValue<string>());
        Assert.Equal("High", values[1]!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task T261SessionNewCarriesFactoryConfigOptions()
    {
        var (dispatcher, output, _) = Make(configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>(
        [
            new AcpReasoningConfigOption("", [new AcpConfigOptionValue("low", "Low")]),
        ]));

        var response = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var item = Assert.Single(response["result"]!["configOptions"]!.AsArray())!.AsObject();
        Assert.Equal("reasoning_effort", item["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task T262SessionNewWithoutACatalogHasNoAdvertisedOptions()
    {
        var (dispatcher, output, _) = Make();

        var response = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        Assert.Empty(response["result"]!["configOptions"]!.AsArray());
    }

    [Fact]
    public async Task T355ANonConfigSelectionFailureIsInternalAndKeepsTheRoute()
    {
        var control = NewControl(Route("high"), failResolve: true);
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            modelControlFactory: _ => control);
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var set = await SendAsync(dispatcher, output, "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "reasoning_effort",
            ["value"] = "low",
        });

        Assert.Equal(-32603, set["error"]!["code"]!.GetValue<int>());
        Assert.Equal("high", control.Snapshot()!.ReasoningEffort!.Value.Value);
    }

    [Fact]
    public async Task T357AFailedSelectionLeavesTheSerializerUsable()
    {
        var controls = new Dictionary<string, AcpModelControl>(StringComparer.Ordinal);
        var fail = true;
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            modelControlFactory: id => controls.TryGetValue(id, out var known)
                ? known
                : controls[id] = NewControl(Route("high"), failResolve: fail));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "reasoning_effort",
            ["value"] = "low",
        });
        fail = false;
        controls["sess_000001"] = NewControl(Route("high"));

        var retry = await SendAsync(dispatcher, output, "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "reasoning_effort",
            ["value"] = "low",
        });

        Assert.NotNull(retry["result"]);
    }

    [Fact]
    public async Task T358NonConfigFactoryFailuresStayInternalErrors()
    {
        var fail = true;
        var (dispatcher, output, _) = Make(configOptionsFactory: _ =>
            fail
                ? throw new IOException("catalog resolution failed")
                : Task.FromResult<IReadOnlyList<AcpConfigOption>>([]));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        Assert.Equal(-32603, created["error"]!["code"]!.GetValue<int>());

        fail = false;
        var persisted = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var persistedId = persisted["result"]!["sessionId"]!.GetValue<string>();
        await SendAsync(dispatcher, output, "session/close",
            new JsonObject { ["sessionId"] = persistedId });
        fail = true;
        var resume = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = persistedId,
            ["cwd"] = Path.GetTempPath(),
        });

        Assert.Equal(-32603, resume["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task T361AnEquivalentRestartListsThePersistedSession()
    {
        var root = Path.Combine(Path.GetTempPath(), "dsh-acp-restart-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(root, "sessions.jsonl");
        try
        {
            var first = Make(
                configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
                store: new AcpFileSessionStore(file));
            await SendAsync(first.Dispatcher, first.Output, "session/new",
                new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
            await SendAsync(first.Dispatcher, first.Output, "session/close",
                new JsonObject { ["sessionId"] = "sess_000001" });

            var second = Make(store: new AcpFileSessionStore(file));
            var list = await SendAsync(second.Dispatcher, second.Output, "session/list", new JsonObject());

            Assert.Equal("sess_000001", list["result"]!["sessions"]![0]!["sessionId"]!.GetValue<string>());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task T362AnEquivalentRestartCanResumeAndPrompt()
    {
        var root = Path.Combine(Path.GetTempPath(), "dsh-acp-restart-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(root, "sessions.jsonl");
        try
        {
            var executor = new AcpPromptExecutor(
                (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")));
            var first = Make(
                configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
                promptExecutor: executor,
                store: new AcpFileSessionStore(file));
            await SendAsync(first.Dispatcher, first.Output, "session/new",
                new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
            await SendAsync(first.Dispatcher, first.Output, "session/prompt", PromptFor("sess_000001"));
            await SendAsync(first.Dispatcher, first.Output, "session/close",
                new JsonObject { ["sessionId"] = "sess_000001" });

            var second = Make(
                configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
                promptExecutor: executor,
                store: new AcpFileSessionStore(file));
            var resumed = await SendAsync(second.Dispatcher, second.Output, "session/resume", new JsonObject
            {
                ["sessionId"] = "sess_000001",
                ["cwd"] = Path.GetTempPath(),
            });
            var prompt = await SendAsync(second.Dispatcher, second.Output, "session/prompt",
                PromptFor("sess_000001"));

            Assert.NotNull(resumed["result"]);
            Assert.Equal("end_turn", prompt["result"]!["stopReason"]!.GetValue<string>());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task T363CloseWritesAResumableHeaderToFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "dsh-acp-restart-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(root, "sessions.jsonl");
        try
        {
            var first = Make(
                configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
                store: new AcpFileSessionStore(file));
            await SendAsync(first.Dispatcher, first.Output, "session/new",
                new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
            await SendAsync(first.Dispatcher, first.Output, "session/close",
                new JsonObject { ["sessionId"] = "sess_000001" });

            var text = await File.ReadAllTextAsync(file);

            Assert.Contains("sess_000001", text);
            Assert.Contains(Path.GetTempPath().Replace("\\", "\\\\"), text);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task T364ABridgeWithoutAStoreDoesNotSeeThePersistedSession()
    {
        var root = Path.Combine(Path.GetTempPath(), "dsh-acp-restart-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(root, "sessions.jsonl");
        try
        {
            var first = Make(
                configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
                store: new AcpFileSessionStore(file));
            await SendAsync(first.Dispatcher, first.Output, "session/new",
                new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
            await SendAsync(first.Dispatcher, first.Output, "session/close",
                new JsonObject { ["sessionId"] = "sess_000001" });

            var fresh = Make();
            var list = await SendAsync(fresh.Dispatcher, fresh.Output, "session/list", new JsonObject());

            Assert.Empty(list["result"]!["sessions"]!.AsArray());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task T373APrivateConfigIdIsRejectedWithoutMovingTheRoute()
    {
        var control = NewControl(Route("high"));
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            modelControlFactory: _ => control);
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var set = await SendAsync(dispatcher, output, "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "private_option",
            ["value"] = "anything",
        });

        Assert.Equal(-32602, set["error"]!["code"]!.GetValue<int>());
        Assert.Equal("unknown session config option: private_option",
            set["error"]!["message"]!.GetValue<string>());
        Assert.Equal("high", control.Snapshot()!.ReasoningEffort!.Value.Value);
    }

    [Fact]
    public async Task T374AnUnadvertisedModelIsRejectedWithoutMovingTheRoute()
    {
        var control = NewControl(Route("high"));
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            modelControlFactory: _ => control);
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var set = await SendAsync(dispatcher, output, "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "model",
            ["value"] = "not-advertised",
        });

        Assert.Equal(-32602, set["error"]!["code"]!.GetValue<int>());
        Assert.Equal("unknown model option: not-advertised",
            set["error"]!["message"]!.GetValue<string>());
        Assert.Equal("mock", control.Snapshot()!.Model);
        Assert.Equal("high", control.Snapshot()!.ReasoningEffort!.Value.Value);
    }

    [Fact]
    public async Task T375AnUnknownEffortIsRejectedWithoutMovingTheRoute()
    {
        var control = NewControl(Route("high"));
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            modelControlFactory: _ => control);
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var set = await SendAsync(dispatcher, output, "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "reasoning_effort",
            ["value"] = "nope",
        });

        Assert.Equal(-32602, set["error"]!["code"]!.GetValue<int>());
        Assert.Equal("unknown reasoning effort for mock/mock: nope",
            set["error"]!["message"]!.GetValue<string>());
        Assert.Equal("high", control.Snapshot()!.ReasoningEffort!.Value.Value);
    }

    [Fact]
    public async Task T376RejectedChoicesLeaveTheNextPromptUsable()
    {
        var control = NewControl(Route("high"));
        var executor = new AcpPromptExecutor(
            (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")));
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            modelControlFactory: _ => control,
            promptExecutor: executor);
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        foreach (var (configId, value) in new[]
        {
            ("reasoning_effort", "nope"),
            ("model", "not-advertised"),
            ("private_option", "anything"),
        })
        {
            await SendAsync(dispatcher, output, "session/set_config_option", new JsonObject
            {
                ["sessionId"] = "sess_000001",
                ["configId"] = configId,
                ["value"] = value,
            });
        }

        var prompt = await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));

        Assert.Equal("end_turn", prompt["result"]!["stopReason"]!.GetValue<string>());
        Assert.Equal("mock", control.Snapshot()!.Model);
        Assert.Equal("high", control.Snapshot()!.ReasoningEffort!.Value.Value);
    }

    [Fact]
    public async Task T377ConcurrentConfigChangesLandInReceiveOrder()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var control = NewControl(Route("high"), blockFirstResolve: gate.Task);
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            modelControlFactory: _ => control);
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var first = SendRawAsync(dispatcher, "r2", "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "reasoning_effort",
            ["value"] = "low",
        });
        var second = SendRawAsync(dispatcher, "r3", "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "reasoning_effort",
            ["value"] = "high",
        });
        gate.SetResult();
        await Task.WhenAll(first, second);

        var firstResult = JsonNode.Parse(output.Frames.Single(
            frame => JsonNode.Parse(frame)!["id"]!.GetValue<string>() == "r2"))!["result"]!;
        var secondResult = JsonNode.Parse(output.Frames.Single(
            frame => JsonNode.Parse(frame)!["id"]!.GetValue<string>() == "r3"))!["result"]!;
        Assert.Equal("low", firstResult["configOptions"]![1]!["currentValue"]!.GetValue<string>());
        Assert.Equal("high", secondResult["configOptions"]![1]!["currentValue"]!.GetValue<string>());
        Assert.Equal("high", control.Snapshot()!.ReasoningEffort!.Value.Value);
    }

    [Fact]
    public async Task T378ARejectedChangeDoesNotWedgeTheBridgeQueue()
    {
        var control = NewControl(Route("high"));
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            modelControlFactory: _ => control);
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var rejected = SendRawAsync(dispatcher, "r2", "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "reasoning_effort",
            ["value"] = "nope",
        });
        var next = SendRawAsync(dispatcher, "r3", "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "reasoning_effort",
            ["value"] = "low",
        });
        await Task.WhenAll(rejected, next);

        Assert.Equal(-32602, JsonNode.Parse(output.Frames[1])!["error"]!["code"]!.GetValue<int>());
        Assert.Equal("low", control.Snapshot()!.ReasoningEffort!.Value.Value);
    }

    [Fact]
    public async Task T379TheNextPromptSeesTheSerializedSelection()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var control = NewControl(Route("high"), blockFirstResolve: gate.Task);
        var executor = new AcpPromptExecutor(
            (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")));
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            modelControlFactory: _ => control,
            promptExecutor: executor);
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var first = SendRawAsync(dispatcher, "r2", "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "reasoning_effort",
            ["value"] = "low",
        });
        var second = SendRawAsync(dispatcher, "r3", "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "reasoning_effort",
            ["value"] = "high",
        });
        gate.SetResult();
        await Task.WhenAll(first, second);
        var prompt = await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));

        Assert.Equal("end_turn", prompt["result"]!["stopReason"]!.GetValue<string>());
        Assert.Equal("high", control.Snapshot()!.ReasoningEffort!.Value.Value);
    }

    [Fact]
    public async Task T380DifferentSessionsDoNotShareTheConfigQueue()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var controls = new Dictionary<string, AcpModelControl>(StringComparer.Ordinal);
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            modelControlFactory: id =>
            {
                var control = NewControl(
                    Route("high"),
                    blockFirstResolve: id == "sess_000001" ? gate.Task : null);
                controls[id] = control;
                return control;
            });
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var blocked = SendRawAsync(dispatcher, "r3", "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "reasoning_effort",
            ["value"] = "low",
        });
        var free = SendRawAsync(dispatcher, "r4", "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000002",
            ["configId"] = "reasoning_effort",
            ["value"] = "low",
        });
        var completed = await Task.WhenAny(free, Task.Delay(500));

        Assert.Same(free, completed);
        Assert.Equal("low", controls["sess_000002"].Snapshot()!.ReasoningEffort!.Value.Value);
        gate.SetResult();
        await blocked;
    }

    [Fact]
    public async Task T381ImageAdmissionAndRoutingShareOnePromptSelection()
    {
        var validationStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseValidation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolved = new List<string>();
        var control = NewControl(Route("high"), includePlainModel: true);
        var executor = new AcpPromptExecutor(
            (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")));
        var services = new AcpAdmissionServices(
            true,
            (images, _) =>
            {
                var refs = new List<ImageAttachmentRef>(images.Count);
                for (var i = 0; i < images.Count; i++)
                {
                    refs.Add(new ImageAttachmentRef(
                        new AttachmentId("sha256:" + i),
                        ToMediaType(images[i].MediaType),
                        images[i].Data.LongLength,
                        1,
                        1));
                }
                return new ValueTask<IReadOnlyList<ImageAttachmentRef>>(refs);
            },
            true,
            async (provider, model, _) =>
            {
                resolved.Add(provider + "/" + model);
                if (model == "mock")
                {
                    validationStarted.TrySetResult();
                    await releaseValidation.Task.ConfigureAwait(false);
                }
                return new LlmModelInfo
                {
                    Provider = provider,
                    Id = model,
                    Name = model,
                    InputModalities = model == "mock"
                        ? [ModelModality.Text, ModelModality.Image]
                        : [ModelModality.Text],
                };
            });
        var (dispatcher, output, _) = Make(
            imagePromptEnabled: true,
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            modelControlFactory: _ => control,
            promptExecutor: executor,
            admissionServices: services);
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var prompt = SendAsync(dispatcher, output, "session/prompt", ImagePromptFor("sess_000001", "AQ=="));
        var started = await Task.WhenAny(validationStarted.Task, Task.Delay(500));
        Assert.Same(validationStarted.Task, started);
        var changed = await SendAsync(dispatcher, output, "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "model",
            ["value"] = "[\"mock\",\"plain\"]",
        });
        Assert.True(changed["result"] is not null, changed.ToJsonString());
        releaseValidation.SetResult();
        var first = await prompt;
        Assert.Equal("end_turn", first["result"]!["stopReason"]!.GetValue<string>());
        Assert.Equal(["mock/mock"], resolved);

        var second = await SendAsync(dispatcher, output, "session/prompt",
            ImagePromptFor("sess_000001", "Ag=="));
        Assert.True(second["error"] is not null && second["error"]!["code"]!.GetValue<int>() == -32602,
            second.ToJsonString() + " resolved=" + string.Join(",", resolved));
        Assert.Contains("does not declare image input", second["error"]!["message"]!.GetValue<string>());
        Assert.Equal(["mock/mock", "mock/plain"], resolved);
    }

    [Fact]
    public async Task T385SessionNewMountsTheDeclaredStdioServer()
    {
        var configs = new List<AcpMcpClientConfig>();
        var (dispatcher, output, _) = Make(
            mcpMounter: (_, servers, cwd) => AcpMcp.MountAcpMcpServersAsync(
                config => { configs.Add(config); return default; }, servers, cwd));

        var created = await SendAsync(dispatcher, output, "session/new", new JsonObject
        {
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(new JsonObject
            {
                ["name"] = "Fancy server!",
                ["command"] = Environment.ProcessPath,
                ["args"] = new JsonArray(JsonValue.Create("server.js")),
                ["env"] = new JsonArray(new JsonObject
                {
                    ["name"] = "TOKEN",
                    ["value"] = "secret",
                }),
            }),
        });

        Assert.NotNull(created["result"]);
        var config = Assert.IsType<AcpMcpStdioConfig>(Assert.Single(configs));
        Assert.Equal("Fancy_server_fc5fd8aa", config.ServerName);
        Assert.Equal(Environment.ProcessPath, config.Command);
        Assert.Equal("server.js", Assert.Single(config.Args));
        Assert.Equal("secret", config.Env["TOKEN"]);
        Assert.Equal(Path.GetTempPath(), config.Cwd);
    }

    [Fact]
    public async Task T386SessionResumeMountsTheDeclaredServer()
    {
        var configs = new List<AcpMcpClientConfig>();
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            mcpMounter: (_, servers, cwd) => AcpMcp.MountAcpMcpServersAsync(
                config => { configs.Add(config); return default; }, servers, cwd));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });

        var resumed = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(new JsonObject
            {
                ["name"] = "fixture",
                ["command"] = Environment.ProcessPath,
                ["args"] = new JsonArray(),
            }),
        });

        Assert.NotNull(resumed["result"]);
        Assert.Equal("fixture", Assert.Single(configs).ServerName);
    }

    [Fact]
    public async Task T387AnInvalidMcpDeclarationRollsBackNew()
    {
        var mounted = 0;
        var (dispatcher, output, _) = Make(
            mcpMounter: (_, servers, cwd) =>
            {
                mounted++;
                return AcpMcp.MountAcpMcpServersAsync(_ => default, servers, cwd);
            });

        var created = await SendAsync(dispatcher, output, "session/new", new JsonObject
        {
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(new JsonObject
            {
                ["name"] = "fixture",
                ["command"] = "server.js",
                ["args"] = new JsonArray(),
            }),
        });
        var list = await SendAsync(dispatcher, output, "session/list", new JsonObject());

        Assert.Equal(-32602, created["error"]!["code"]!.GetValue<int>());
        Assert.Contains("command must be an absolute path", created["error"]!["message"]!.GetValue<string>());
        Assert.Empty(list["result"]!["sessions"]!.AsArray());
        var prompt = await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));
        Assert.Equal(-32602, prompt["error"]!["code"]!.GetValue<int>());
        Assert.Equal(1, mounted);
    }

    [Fact]
    public async Task T388DuplicateNormalizedNamesRejectBeforeAnyMount()
    {
        var mounted = 0;
        var (dispatcher, output, _) = Make(
            mcpMounter: (_, servers, cwd) =>
            {
                mounted++;
                return AcpMcp.MountAcpMcpServersAsync(_ => default, servers, cwd);
            });

        var created = await SendAsync(dispatcher, output, "session/new", new JsonObject
        {
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(
                new JsonObject { ["name"] = "Fancy server!", ["command"] = Environment.ProcessPath, ["args"] = new JsonArray() },
                new JsonObject { ["name"] = "Fancy server!", ["command"] = Environment.ProcessPath, ["args"] = new JsonArray() }),
        });

        Assert.Equal(-32602, created["error"]!["code"]!.GetValue<int>());
        Assert.Contains("duplicate normalized name", created["error"]!["message"]!.GetValue<string>());
        Assert.Equal(1, mounted);
    }

    [Fact]
    public async Task T389SessionNewMountsHttpServerWithHeaders()
    {
        var configs = new List<AcpMcpClientConfig>();
        var (dispatcher, output, _) = Make(mcpMounter: CaptureMounter(configs));

        var created = await SendAsync(dispatcher, output, "session/new", new JsonObject
        {
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(new JsonObject
            {
                ["type"] = "http",
                ["name"] = "web",
                ["url"] = "https://example.test/mcp",
                ["headers"] = new JsonArray(
                    new JsonObject { ["name"] = "Authorization", ["value"] = "Bearer token" },
                    new JsonObject { ["name"] = "X-Token", ["value"] = "secret" }),
            }),
        });

        Assert.NotNull(created["result"]);
        var config = Assert.IsType<AcpMcpHttpConfig>(Assert.Single(configs));
        Assert.Equal("web", config.ServerName);
        Assert.Equal("https://example.test/mcp", config.Url);
        Assert.Equal("Bearer token", config.Headers["Authorization"]);
        Assert.Equal("secret", config.Headers["X-Token"]);
        Assert.Equal(2, config.Headers.Count);
    }

    [Fact]
    public async Task T390SessionResumeMountsHttpServerWithHeaders()
    {
        var configs = new List<AcpMcpClientConfig>();
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            mcpMounter: CaptureMounter(configs));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });

        var resumed = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(new JsonObject
            {
                ["type"] = "http",
                ["name"] = "web",
                ["url"] = "https://example.test/mcp",
                ["headers"] = new JsonArray(new JsonObject
                {
                    ["name"] = "Authorization",
                    ["value"] = "Bearer token",
                }),
            }),
        });

        Assert.NotNull(resumed["result"]);
        Assert.Equal("Bearer token", Assert.IsType<AcpMcpHttpConfig>(Assert.Single(configs)).Headers["Authorization"]);
    }

    [Fact]
    public async Task T391AnUnsupportedTransportIsRejectedWithoutMounting()
    {
        var mounted = 0;
        var (dispatcher, output, _) = Make(
            mcpMounter: (_, servers, cwd) =>
            {
                mounted++;
                return AcpMcp.MountAcpMcpServersAsync(_ => default, servers, cwd);
            });

        var created = await SendAsync(dispatcher, output, "session/new", new JsonObject
        {
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(new JsonObject
            {
                ["type"] = "sse",
                ["name"] = "legacy",
                ["url"] = "https://example.test/sse",
            }),
        });

        Assert.Equal(-32602, created["error"]!["code"]!.GetValue<int>());
        Assert.Contains("transport sse is not supported", created["error"]!["message"]!.GetValue<string>());
        Assert.Equal(1, mounted);
    }

    [Fact]
    public async Task T392AnInvalidHeaderEntryIsRejected()
    {
        var (dispatcher, output, _) = Make(mcpMounter: CaptureMounter([]));

        var created = await SendAsync(dispatcher, output, "session/new", new JsonObject
        {
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(new JsonObject
            {
                ["type"] = "http",
                ["name"] = "web",
                ["url"] = "https://example.test/mcp",
                ["headers"] = new JsonArray(new JsonObject
                {
                    ["name"] = "Authorization",
                    ["value"] = 42,
                }),
            }),
        });

        Assert.Equal(-32602, created["error"]!["code"]!.GetValue<int>());
        Assert.Contains("string name and value", created["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T393AllInvalidMcpDeclarationsRejectAndRollBack()
    {
        var pluginCalls = 0;
        var (dispatcher, output, _) = Make(
            mcpMounter: (_, servers, cwd) => AcpMcp.MountAcpMcpServersAsync(
                _ => { pluginCalls++; return default; }, servers, cwd));
        var executable = Environment.ProcessPath!;
        JsonObject Stdio(string name, string command, JsonArray? env = null) => new()
        {
            ["name"] = name,
            ["command"] = command,
            ["args"] = new JsonArray(),
            ["env"] = env ?? new JsonArray(),
        };
        var invalidLists = new JsonArray[]
        {
            new(Stdio("fixture", executable), Stdio("fixture", executable)),
            new(Stdio("   ", executable)),
            new(Stdio("fixture", "node")),
            new(Stdio("fixture", executable, new JsonArray(new JsonObject
            {
                ["name"] = "BAD=NAME", ["value"] = "x",
            }))),
            new(new JsonObject
            {
                ["type"] = "http", ["name"] = "web", ["url"] = "file:///tmp/mcp", ["headers"] = new JsonArray(),
            }),
            new(new JsonObject
            {
                ["type"] = "http", ["name"] = "web", ["url"] = "https://example.test/mcp",
                ["headers"] = new JsonArray(new JsonObject { ["name"] = "bad header", ["value"] = "x" }),
            }),
            new(new JsonObject
            {
                ["type"] = "sse", ["name"] = "legacy", ["url"] = "https://example.test/sse", ["headers"] = new JsonArray(),
            }),
            new(new JsonObject
            {
                ["type"] = "acp", ["name"] = "nested", ["serverId"] = "server-1",
            }),
        };

        for (var index = 0; index < invalidLists.Length; index++)
        {
            var created = await SendAsync(dispatcher, output, "session/new", new JsonObject
            {
                ["cwd"] = Path.GetTempPath(),
                ["mcpServers"] = invalidLists[index],
            });
            Assert.Equal(-32602, created["error"]!["code"]!.GetValue<int>());
            Assert.Contains("mcpServers", created["error"]!["message"]!.GetValue<string>());
            var prompt = await SendAsync(dispatcher, output, "session/prompt",
                PromptFor($"sess_{index + 1:D6}"));
            Assert.Equal(-32602, prompt["error"]!["code"]!.GetValue<int>());
        }

        Assert.Equal(0, pluginCalls);
    }

    [Fact]
    public async Task T394AValidDeclarationStillWorksAfterInvalidOnes()
    {
        var configs = new List<AcpMcpClientConfig>();
        var (dispatcher, output, _) = Make(mcpMounter: CaptureMounter(configs));
        await SendAsync(dispatcher, output, "session/new", new JsonObject
        {
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(new JsonObject
            {
                ["name"] = "bad", ["command"] = "relative.js", ["args"] = new JsonArray(),
            }),
        });

        var created = await SendAsync(dispatcher, output, "session/new", new JsonObject
        {
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(new JsonObject
            {
                ["name"] = "fixture", ["command"] = Environment.ProcessPath!, ["args"] = new JsonArray(),
            }),
        });

        Assert.NotNull(created["result"]);
        Assert.Equal("fixture", Assert.Single(configs).ServerName);
    }

    [Fact]
    public async Task T395AnInvalidResumeDeclarationLeavesTheSessionResumable()
    {
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            mcpMounter: CaptureMounter([]));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });

        var bad = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(new JsonObject
            {
                ["name"] = "bad", ["command"] = "relative.js", ["args"] = new JsonArray(),
            }),
        });
        var good = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(),
        });

        Assert.Equal(-32602, bad["error"]!["code"]!.GetValue<int>());
        Assert.NotNull(good["result"]);
    }

    [Fact]
    public async Task T396InvalidDeclarationsDoNotPublishAnAgent()
    {
        var published = 0;
        var (dispatcher, output, _) = Make(
            mcpMounter: (_, servers, cwd) =>
            {
                published++;
                return AcpMcp.MountAcpMcpServersAsync(_ => default, servers, cwd);
            });

        await SendAsync(dispatcher, output, "session/new", new JsonObject
        {
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(new JsonObject
            {
                ["name"] = "fixture", ["command"] = "relative.js", ["args"] = new JsonArray(),
            }),
        });

        Assert.Equal(1, published);
    }

    [Fact]
    public async Task T397AnAbsentTargetAdvertisesNoConfigOptions()
    {
        var (dispatcher, output, _) = Make();

        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        Assert.NotNull(created["result"]);
        Assert.Empty(created["result"]!["configOptions"]!.AsArray());
    }

    [Fact]
    public async Task T398AnAbsentTargetStillRunsAPrompt()
    {
        var executor = new AcpPromptExecutor(
            (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")));
        var (dispatcher, output, _) = Make(promptExecutor: executor);
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var prompt = await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));

        Assert.Equal("end_turn", prompt["result"]!["stopReason"]!.GetValue<string>());
    }

    [Fact]
    public async Task T399AnAbsentTargetCannotSetAConfigOption()
    {
        var (dispatcher, output, _) = Make();
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var set = await SendAsync(dispatcher, output, "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "model",
            ["value"] = "anything",
        });

        Assert.Equal(-32603, set["error"]!["code"]!.GetValue<int>());
        Assert.Equal("session/set_config_option execution is not implemented",
            set["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T400AnAbsentTargetDoesNotWedgeRepeatedPrompts()
    {
        var seen = 0;
        var executor = new AcpPromptExecutor((_, _, _) =>
        {
            seen++;
            return Task.FromResult(new AcpPromptResult("end_turn"));
        });
        var (dispatcher, output, _) = Make(promptExecutor: executor);
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));
        await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));

        Assert.Equal(2, seen);
    }

    [Fact]
    public async Task T401PersonaHeadsThePromptWithTheSelectedModel()
    {
        List<string>? blocks = null;
        var executor = new AcpPromptExecutor((_, prompt, _) =>
        {
            blocks = prompt.Select(node => node!["text"]!.GetValue<string>()).ToList();
            return Task.FromResult(new AcpPromptResult("end_turn"));
        });
        var control = NewControl(Route("high"));
        var (dispatcher, output, _) = Make(
            modelControlFactory: _ => control,
            promptExecutor: executor,
            personaRenderer: selection => $"Automation persona for {selection.Model}.");
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));

        Assert.NotNull(blocks);
        Assert.Equal("Automation persona for mock.", blocks[0]);
        Assert.Equal("go", blocks[1]);
    }

    [Fact]
    public async Task T402AnAbsentSelectionGetsNoPersonaBlock()
    {
        List<string>? blocks = null;
        var executor = new AcpPromptExecutor((_, prompt, _) =>
        {
            blocks = prompt.Select(node => node!["text"]!.GetValue<string>()).ToList();
            return Task.FromResult(new AcpPromptResult("end_turn"));
        });
        var (dispatcher, output, _) = Make(
            promptExecutor: executor,
            personaRenderer: _ => "should not appear");
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));

        Assert.NotNull(blocks);
        Assert.Equal(["go"], blocks);
    }

    [Fact]
    public async Task T403PersonaUsesThePromptSelectionNotAMidTurnChange()
    {
        var seen = new List<string>();
        var control = NewControl(Route("high"), includePlainModel: true);
        var executor = new AcpPromptExecutor(async (_, prompt, _) =>
        {
            seen.Add(prompt[0]!["text"]!.GetValue<string>());
            if (seen.Count == 1)
            {
                await control.SetAsync("model", "[\"mock\",\"plain\"]").ConfigureAwait(false);
            }
            return new AcpPromptResult("end_turn");
        });
        var (dispatcher, output, _) = Make(
            modelControlFactory: _ => control,
            promptExecutor: executor,
            personaRenderer: selection => $"Automation persona for {selection.Model}.");
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));
        await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));

        Assert.Equal(
            ["Automation persona for mock.", "Automation persona for plain."],
            seen);
    }

    [Fact]
    public async Task T404ANullPersonaDoesNotInjectAnEmptyBlock()
    {
        List<string>? blocks = null;
        var executor = new AcpPromptExecutor((_, prompt, _) =>
        {
            blocks = prompt.Select(node => node!["text"]!.GetValue<string>()).ToList();
            return Task.FromResult(new AcpPromptResult("end_turn"));
        });
        var control = NewControl(Route("high"));
        var (dispatcher, output, _) = Make(
            modelControlFactory: _ => control,
            promptExecutor: executor,
            personaRenderer: _ => null);
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));

        Assert.NotNull(blocks);
        Assert.Equal(["go"], blocks);
    }

    [Fact]
    public async Task T405ANewSessionRequiresAnAbsolutePrimaryWorkspace()
    {
        var (dispatcher, output, _) = Make();

        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = "relative", ["mcpServers"] = new JsonArray() });

        Assert.Equal(-32602, created["error"]!["code"]!.GetValue<int>());
        Assert.Contains("absolute path", created["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T406ANewSessionRejectsAdditionalDirectories()
    {
        var (dispatcher, output, _) = Make();

        var created = await SendAsync(dispatcher, output, "session/new", new JsonObject
        {
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(),
            ["additionalDirectories"] = new JsonArray(JsonValue.Create(Path.GetTempPath())),
        });

        Assert.Equal(-32602, created["error"]!["code"]!.GetValue<int>());
        Assert.Contains("additionalDirectories is not supported",
            created["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T407AnEmptyAdditionalDirectoryListIsAccepted()
    {
        var (dispatcher, output, _) = Make();

        var created = await SendAsync(dispatcher, output, "session/new", new JsonObject
        {
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(),
            ["additionalDirectories"] = new JsonArray(),
        });

        Assert.NotNull(created["result"]);
    }

    [Fact]
    public async Task T408AResumeRejectsAdditionalDirectories()
    {
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });

        var resumed = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(),
            ["additionalDirectories"] = new JsonArray(JsonValue.Create(Path.GetTempPath())),
        });

        Assert.Equal(-32602, resumed["error"]!["code"]!.GetValue<int>());
        Assert.Contains("additionalDirectories is not supported",
            resumed["error"]!["message"]!.GetValue<string>());
    }

    private static AcpModelControl NewControl(
        ModelSelection? initial = null,
        bool failResolve = false,
        int failOnResolveCall = 0,
        Task? blockFirstResolve = null,
        bool includePlainModel = false)
    {
        var calls = 0;
        var extraModel = failResolve || failOnResolveCall > 0 || includePlainModel;
        return new AcpModelControl(
            new AcpModelCatalog(
                () => [new LlmProviderInfo("mock", "Mock")],
                _ => new ValueTask<IReadOnlyList<LlmModelInfo>>(extraModel
                    ? [
                        new LlmModelInfo { Provider = "mock", Id = "mock", Name = "Mock" },
                        new LlmModelInfo { Provider = "mock", Id = "plain", Name = "Mock Plain" },
                    ]
                    : [
                        new LlmModelInfo { Provider = "mock", Id = "mock", Name = "Mock" },
                    ]),
                async (selection, _) =>
                {
                    var call = ++calls;
                    if (failResolve || call == failOnResolveCall)
                    {
                        throw new IOException("catalog resolution failed");
                    }
                    if (call == 1 && blockFirstResolve is not null)
                    {
                        await blockFirstResolve.ConfigureAwait(false);
                    }
                    return new LlmCallConfig
                    {
                        Provider = selection.Provider,
                        Model = selection.Model,
                        ReasoningEffort = selection.ReasoningEffort,
                    };
                },
                (provider, model, _) => new ValueTask<LlmResolvedModelInfo>(new LlmResolvedModelInfo
                {
                    Provider = provider,
                    Id = model,
                    Name = model,
                    Reasoning = new LlmModelReasoningInfo(
                    [
                        new LlmReasoningEffortInfo(new ReasoningEffortId("low"), "Low"),
                        new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High"),
                    ], null),
                })),
            initial);
    }

    [Fact]
    public async Task T263AValidSetReturnsSerializedConfigOptions()
    {
        var controls = new Dictionary<string, AcpModelControl>(StringComparer.Ordinal);
        var (dispatcher, output, _) = Make(modelControlFactory: id =>
            controls.TryGetValue(id, out var control) ? control : controls[id] = NewControl(Route("high")));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/set_config_option",
            new JsonObject { ["sessionId"] = sessionId, ["configId"] = "reasoning_effort", ["value"] = "low" });

        var options = response["result"]!["configOptions"]!.AsArray();
        var reasoning = options.Single(item => item!["id"]!.GetValue<string>() == "reasoning_effort")!.AsObject();
        Assert.Equal("low", reasoning["currentValue"]!.GetValue<string>());
        Assert.Equal("low", controls[sessionId].Snapshot()!.ReasoningEffort!.Value.Value);
    }

    [Fact]
    public async Task T264AnUnadvertisedModelChoiceIsInvalidParams()
    {
        var (dispatcher, output, _) = Make(modelControlFactory: _ => NewControl(Route()));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/set_config_option",
            new JsonObject { ["sessionId"] = sessionId, ["configId"] = "model", ["value"] = "not-advertised" });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("unknown model option: not-advertised", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T265AnUnknownEffortIsInvalidParams()
    {
        var (dispatcher, output, _) = Make(modelControlFactory: _ => NewControl(Route()));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/set_config_option",
            new JsonObject { ["sessionId"] = sessionId, ["configId"] = "reasoning_effort", ["value"] = "nope" });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("unknown reasoning effort for mock/mock: nope", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T266ModelControlsArePerSession()
    {
        var controls = new Dictionary<string, AcpModelControl>(StringComparer.Ordinal);
        var (dispatcher, output, _) = Make(modelControlFactory: id =>
            controls.TryGetValue(id, out var control) ? control : controls[id] = NewControl(Route("high")));
        var first = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var second = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var firstId = first["result"]!["sessionId"]!.GetValue<string>();
        var secondId = second["result"]!["sessionId"]!.GetValue<string>();
        controls[firstId] = NewControl(Route("high"));
        controls[secondId] = NewControl(Route("high"));

        await SendAsync(dispatcher, output, "session/set_config_option",
            new JsonObject { ["sessionId"] = firstId, ["configId"] = "reasoning_effort", ["value"] = "low" });

        Assert.Equal("low", controls[firstId].Snapshot()!.ReasoningEffort!.Value.Value);
        Assert.Equal("high", controls[secondId].Snapshot()!.ReasoningEffort!.Value.Value);
    }

    private static ModelSelection Route(string? effort = null) => new()
    {
        Provider = "mock",
        Model = "mock",
        ReasoningEffort = effort is null ? null : new ReasoningEffortId(effort),
    };

    [Fact]
    public async Task T267ResumeCarriesFactoryConfigOptions()
    {
        var (dispatcher, output, _) = Make(configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>(
        [
            new AcpReasoningConfigOption("", [new AcpConfigOptionValue("low", "Low")]),
        ]));
        var cwd = Path.GetTempPath();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = cwd, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });

        var response = await SendAsync(dispatcher, output, "session/resume",
            new JsonObject { ["sessionId"] = sessionId, ["cwd"] = cwd });

        var item = Assert.Single(response["result"]!["configOptions"]!.AsArray())!.AsObject();
        Assert.Equal("reasoning_effort", item["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task T268ResumeWithoutAFactoryStillFailsLoud()
    {
        var (dispatcher, output, _) = Make();
        var cwd = Path.GetTempPath();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = cwd, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });

        var response = await SendAsync(dispatcher, output, "session/resume",
            new JsonObject { ["sessionId"] = sessionId, ["cwd"] = cwd });

        Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
        Assert.Null(response["result"]);
    }

    [Fact]
    public async Task T269AnActiveSessionStillCannotResumeWhenAFactoryExists()
    {
        var (dispatcher, output, _) = Make(configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]));
        var cwd = Path.GetTempPath();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = cwd, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/resume",
            new JsonObject { ["sessionId"] = sessionId, ["cwd"] = cwd });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal($"session is already active: {sessionId}", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T270AResumeCwdMismatchStillRejectsWithAFactory()
    {
        var (dispatcher, output, _) = Make(configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]));
        var cwd = Path.GetTempPath();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = cwd, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });

        var response = await SendAsync(dispatcher, output, "session/resume",
            new JsonObject { ["sessionId"] = sessionId, ["cwd"] = Path.Combine(cwd, "other") });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task T275APromptExecutorSuppliesTheStopReason()
    {
        JsonArray? seen = null;
        var (dispatcher, output, _) = Make(promptExecutor: (_, prompt, _) =>
        {
            seen = prompt;
            return Task.FromResult(new AcpPromptResult("end_turn"));
        });
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
        });

        Assert.Equal("end_turn", response["result"]!["stopReason"]!.GetValue<string>());
        Assert.Equal("text", Assert.Single(seen!)!["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task T276APromptWithoutAnExecutorStillFailsLoud()
    {
        var (dispatcher, output, _) = Make();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
        });

        Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
        Assert.Null(response["result"]);
    }

    [Fact]
    public async Task T277AnUnknownSessionDoesNotReachTheExecutor()
    {
        var called = false;
        var (dispatcher, output, _) = Make(promptExecutor: (_, _, _) =>
        {
            called = true;
            return Task.FromResult(new AcpPromptResult("end_turn"));
        });

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = "sess_missing",
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
        });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.False(called);
    }

    [Fact]
    public async Task T278AnExecutorWithoutAStopReasonFailsLoud()
    {
        var (dispatcher, output, _) = Make(promptExecutor: (_, _, _) =>
            Task.FromResult(new AcpPromptResult("")));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
        });

        Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
        Assert.Null(response["result"]);
    }

    [Fact]
    public async Task T279AssistantTextEmitsAnAgentMessageChunk()
    {
        (string SessionId, JsonObject Update)? seen = null;
        var (dispatcher, output, _) = Make(
            promptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn", "hello there")),
            sessionUpdateSink: (sessionId, update) => seen = (sessionId, update));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "say hello" }),
        });

        Assert.NotNull(seen);
        Assert.Equal(sessionId, seen!.Value.SessionId);
        Assert.Equal("agent_message_chunk", seen.Value.Update["sessionUpdate"]!.GetValue<string>());
        Assert.Equal("hello there", seen.Value.Update["content"]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task T280AnExecutorWithoutTextEmitsNoSessionUpdate()
    {
        var count = 0;
        var (dispatcher, output, _) = Make(
            promptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")),
            sessionUpdateSink: (_, _) => count++);
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
        });

        Assert.Equal(0, count);
    }

    [Fact]
    public async Task T281AnAgentMessageChunkCarriesAStringMessageId()
    {
        JsonObject? update = null;
        var (dispatcher, output, _) = Make(
            promptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn", "hello")),
            sessionUpdateSink: (_, value) => update = value);
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
        });

        Assert.False(string.IsNullOrEmpty(update!["messageId"]!.GetValue<string>()));
        Assert.Equal("text", update["content"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task T282ThePromptResponseDoesNotLeakAssistantText()
    {
        var (dispatcher, output, _) = Make(promptExecutor: (_, _, _) =>
            Task.FromResult(new AcpPromptResult("end_turn", "secret answer")));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
        });

        Assert.Equal("end_turn", response["result"]!["stopReason"]!.GetValue<string>());
        Assert.Null(response["result"]!["content"]);
        Assert.Null(response["result"]!["messageId"]);
    }

    [Fact]
    public async Task T283UsageFactsEmitAUsageUpdateAfterTheMessage()
    {
        var updates = new List<JsonObject>();
        var (dispatcher, output, _) = Make(
            promptExecutor: (_, _, _) => Task.FromResult(
                new AcpPromptResult("end_turn", "hello", 42, 8192)),
            sessionUpdateSink: (_, update) => updates.Add(update));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
        });

        Assert.Equal(2, updates.Count);
        Assert.Equal("agent_message_chunk", updates[0]["sessionUpdate"]!.GetValue<string>());
        var usage = updates[1];
        Assert.Equal("usage_update", usage["sessionUpdate"]!.GetValue<string>());
        Assert.Equal(42, usage["used"]!.GetValue<int>());
        Assert.Equal(8192, usage["size"]!.GetValue<int>());
    }

    [Fact]
    public async Task T284NoUsageFactsEmitsNoUsageUpdate()
    {
        var updates = new List<JsonObject>();
        var (dispatcher, output, _) = Make(
            promptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn", "hello")),
            sessionUpdateSink: (_, update) => updates.Add(update));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
        });

        Assert.DoesNotContain(updates, update => update["sessionUpdate"]!.GetValue<string>() == "usage_update");
    }

    [Fact]
    public async Task T285AOneSidedUsageFactDoesNotAdvertiseUsage()
    {
        var updates = new List<JsonObject>();
        var (dispatcher, output, _) = Make(
            promptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn", "hello", 42)),
            sessionUpdateSink: (_, update) => updates.Add(update));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
        });

        Assert.Single(updates);
    }

    [Fact]
    public async Task T286UsageFactsDoNotLeakIntoThePromptResponse()
    {
        var (dispatcher, output, _) = Make(promptExecutor: (_, _, _) =>
            Task.FromResult(new AcpPromptResult("end_turn", "hello", 42, 8192)));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hello" }),
        });

        Assert.Equal("end_turn", response["result"]!["stopReason"]!.GetValue<string>());
        Assert.Null(response["result"]!["used"]);
        Assert.Null(response["result"]!["size"]);
    }

    [Fact]
    public async Task T287CancelStopsTheActivePrompt()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (dispatcher, output, _) = Make(promptExecutor: async (_, _, token) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new AcpPromptResult("cancelled");
            }
            return new AcpPromptResult("end_turn");
        });
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        var promptTask = SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hang" }),
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await SendNotificationAsync(dispatcher, "session/cancel", new JsonObject { ["sessionId"] = sessionId });

        var response = await promptTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("cancelled", response["result"]!["stopReason"]!.GetValue<string>());
    }

    [Fact]
    public async Task T2592CancelOfActivePromptDoesNotDelegateAutonomousWork()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelledSessions = new List<string>();
        var (dispatcher, output, _) = Make(
            promptExecutor: async (_, _, token) =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return new AcpPromptResult("cancelled");
                }

                return new AcpPromptResult("end_turn");
            },
            cancelAutonomousWork: cancelledSessions.Add);
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        var promptTask = SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hang" }),
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await SendNotificationAsync(
            dispatcher, "session/cancel", new JsonObject { ["sessionId"] = sessionId });

        var response = await promptTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("cancelled", response["result"]!["stopReason"]!.GetValue<string>());
        Assert.Empty(cancelledSessions);
    }

    [Fact]
    public async Task T288CancellingAnUnknownSessionIsANoOp()
    {
        var cancelledSessions = new List<string>();
        var (dispatcher, output, _) = Make(cancelAutonomousWork: cancelledSessions.Add);

        await SendNotificationAsync(dispatcher, "session/cancel", new JsonObject { ["sessionId"] = "sess_missing" });

        Assert.Empty(cancelledSessions);
        Assert.Empty(output.Frames);
    }

    [Fact]
    public async Task T2591CancelWithoutAnActivePromptDelegatesToAutonomousWork()
    {
        var cancelledSessions = new List<string>();
        var (dispatcher, output, _) = Make(cancelAutonomousWork: cancelledSessions.Add);
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        var frameCount = output.Frames.Count;

        await SendNotificationAsync(
            dispatcher, "session/cancel", new JsonObject { ["sessionId"] = sessionId });

        Assert.Equal(sessionId, Assert.Single(cancelledSessions));
        Assert.Equal(frameCount, output.Frames.Count);
    }

    [Fact]
    public void T2594RegisterRejectsANullAutonomousCancellationCallback()
    {
        var table = new AcpHandlerTable();
        var registry = new AcpSessionRegistry();

        Assert.Throws<ArgumentNullException>(() =>
            AcpBridgeHandlers.Register(table, registry, (Action<string>)null!));
    }

    [Fact]
    public async Task T289CancelOnlyTargetsTheNamedSession()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executor = new AcpPromptExecutor(async (sessionId, _, token) =>
        {
            if (sessionId.EndsWith("000001", StringComparison.Ordinal)) firstStarted.TrySetResult();
            else secondStarted.TrySetResult();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new AcpPromptResult("cancelled");
            }
            return new AcpPromptResult("end_turn");
        });
        var (dispatcher, output, _) = Make(promptExecutor: executor);
        var created1 = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var created2 = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var firstId = created1["result"]!["sessionId"]!.GetValue<string>();
        var secondId = created2["result"]!["sessionId"]!.GetValue<string>();
        var parameters = new JsonObject { ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "hang" }) };
        var firstPrompt = SendAsync(dispatcher, output, "session/prompt",
            new JsonObject { ["sessionId"] = firstId, ["prompt"] = parameters["prompt"]!.DeepClone() });
        var secondPrompt = SendAsync(dispatcher, output, "session/prompt",
            new JsonObject { ["sessionId"] = secondId, ["prompt"] = parameters["prompt"]!.DeepClone() });
        await Task.WhenAll(firstStarted.Task, secondStarted.Task).WaitAsync(TimeSpan.FromSeconds(2));

        await SendNotificationAsync(dispatcher, "session/cancel", new JsonObject { ["sessionId"] = firstId });
        await Task.Delay(50);
        Assert.False(secondPrompt.IsCompleted);
        await SendNotificationAsync(dispatcher, "session/cancel", new JsonObject { ["sessionId"] = secondId });

        var first = await firstPrompt.WaitAsync(TimeSpan.FromSeconds(5));
        var second = await secondPrompt.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("cancelled", first["result"]!["stopReason"]!.GetValue<string>());
        Assert.Equal("cancelled", second["result"]!["stopReason"]!.GetValue<string>());
    }

    [Fact]
    public void T2590TryCancelReportsWhetherPromptWasActive()
    {
        var cancellations = new AcpPromptCancellation();
        var token = cancellations.Start("sess_000001", CancellationToken.None);

        Assert.True(cancellations.TryCancel("sess_000001"));
        Assert.True(token.IsCancellationRequested);

        cancellations.Finish("sess_000001");
        Assert.False(cancellations.TryCancel("sess_000001"));
    }

    [Fact]
    public async Task T290CancellationLinksTheRequestTokenAndFinishesCleanly()
    {
        using var requestSource = new CancellationTokenSource();
        var cancellations = new AcpPromptCancellation();
        var token = cancellations.Start("sess_000001", requestSource.Token);

        Assert.True(cancellations.IsActive("sess_000001"));
        requestSource.Cancel();
        Assert.True(token.IsCancellationRequested);

        cancellations.Finish("sess_000001");
        Assert.False(cancellations.IsActive("sess_000001"));
        cancellations.Cancel("sess_000001");
    }

    [Fact]
    public async Task T291ConcurrentClosesShareOneFlush()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var flushes = 0;
        var (dispatcher, output, _) = Make(closeFlusher: async _ =>
        {
            Interlocked.Increment(ref flushes);
            started.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        });
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var first = SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var second = SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });
        await Task.Delay(50);
        Assert.Equal(1, flushes);

        release.TrySetResult();
        var firstResponse = await first.WaitAsync(TimeSpan.FromSeconds(5));
        var secondResponse = await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(firstResponse["result"]!.AsObject());
        Assert.Empty(secondResponse["result"]!.AsObject());
    }

    [Fact]
    public async Task T292PromptDuringCloseIsRejected()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (dispatcher, output, _) = Make(closeFlusher: async _ =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        });
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        var close = SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var prompt = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "too late" }),
        });

        Assert.Equal(-32602, prompt["error"]!["code"]!.GetValue<int>());
        Assert.Equal($"session is closing: {sessionId}", prompt["error"]!["message"]!.GetValue<string>());
        release.TrySetResult();
        await close.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task T293ACloseDrainFailureStillPersistsTheSession()
    {
        var (dispatcher, output, _) = Make(closeFlusher: _ =>
            Task.FromException(new IOException("boom")));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var close = await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });
        var list = await SendAsync(dispatcher, output, "session/list", new JsonObject());

        Assert.Equal(-32603, close["error"]!["code"]!.GetValue<int>());
        Assert.Equal("session close failed: boom", close["error"]!["message"]!.GetValue<string>());
        Assert.Contains(list["result"]!["sessions"]!.AsArray(),
            item => item!["sessionId"]!.GetValue<string>() == sessionId);
    }

    [Fact]
    public async Task T294ClosingAnUnknownSessionDoesNotFlush()
    {
        var flushes = 0;
        var (dispatcher, output, _) = Make(closeFlusher: _ =>
        {
            flushes++;
            return Task.CompletedTask;
        });

        var response = await SendAsync(dispatcher, output, "session/close",
            new JsonObject { ["sessionId"] = "sess_missing" });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("unknown session: sess_missing",
            response["error"]!["message"]!.GetValue<string>());
        Assert.Equal(0, flushes);
    }

    [Fact]
    public async Task T295RealPathMakesAnAliasFilterMatch()
    {
        var canonical = Path.GetTempPath();
        var alias = Path.Combine(Path.GetPathRoot(canonical)!, "alias-work");
        var (dispatcher, output, _) = Make(realPath: path =>
            string.Equals(path, alias, StringComparison.Ordinal) ? canonical : Path.GetFullPath(path));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = canonical, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });

        var list = await SendAsync(dispatcher, output, "session/list", new JsonObject { ["cwd"] = alias });

        Assert.Contains(list["result"]!["sessions"]!.AsArray(),
            item => item!["sessionId"]!.GetValue<string>() == sessionId);
    }

    [Fact]
    public async Task T296RealPathDoesNotRewriteTheReturnedCwd()
    {
        var canonical = Path.GetTempPath();
        var alias = Path.Combine(Path.GetPathRoot(canonical)!, "alias-work");
        var (dispatcher, output, _) = Make(realPath: path =>
            string.Equals(path, alias, StringComparison.Ordinal) ? canonical : Path.GetFullPath(path));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = canonical, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });

        var list = await SendAsync(dispatcher, output, "session/list", new JsonObject { ["cwd"] = alias });
        var item = Assert.Single(list["result"]!["sessions"]!.AsArray())!.AsObject();

        Assert.Equal(canonical, item["cwd"]!.GetValue<string>());
    }

    [Fact]
    public async Task T297ARelativeCwdIsRejectedBeforeRealPath()
    {
        var called = 0;
        var (dispatcher, output, _) = Make(realPath: path =>
        {
            called++;
            return Path.GetFullPath(path);
        });

        var response = await SendAsync(dispatcher, output, "session/list", new JsonObject { ["cwd"] = "relative" });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal(0, called);
    }

    [Fact]
    public async Task T298ARealPathFailureFallsBackToLexicalEquality()
    {
        var canonical = Path.GetTempPath();
        var (dispatcher, output, _) = Make(realPath: _ => throw new IOException("no realpath"));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = canonical, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });

        var list = await SendAsync(dispatcher, output, "session/list",
            new JsonObject { ["cwd"] = canonical });

        Assert.Contains(list["result"]!["sessions"]!.AsArray(),
            item => item!["sessionId"]!.GetValue<string>() == sessionId);
    }

    [Fact]
    public async Task T299RealPathMakesAnAliasResumeAuthoritative()
    {
        var canonical = Path.GetTempPath();
        var alias = Path.Combine(Path.GetPathRoot(canonical)!, "alias-resume");
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            realPath: path => string.Equals(path, alias, StringComparison.Ordinal) ? canonical : Path.GetFullPath(path));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = canonical, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });

        var resumed = await SendAsync(dispatcher, output, "session/resume",
            new JsonObject { ["sessionId"] = sessionId, ["cwd"] = alias });

        Assert.Empty(resumed["error"]?.AsObject() ?? new JsonObject());
        Assert.NotNull(resumed["result"]);
    }

    [Fact]
    public async Task T300AWithoutInjectedRealPathTheAliasCannotResume()
    {
        var canonical = Path.GetTempPath();
        var alias = Path.Combine(Path.GetPathRoot(canonical)!, "alias-resume-without");
        var (dispatcher, output, _) = Make(configOptionsFactory: _ =>
            Task.FromResult<IReadOnlyList<AcpConfigOption>>([]));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = canonical, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });

        var resumed = await SendAsync(dispatcher, output, "session/resume",
            new JsonObject { ["sessionId"] = sessionId, ["cwd"] = alias });

        Assert.Equal(-32602, resumed["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task T301AnActiveSessionIsRejectedBeforeRealPath()
    {
        var called = 0;
        var canonical = Path.GetTempPath();
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            realPath: path =>
            {
                called++;
                return Path.GetFullPath(path);
            });
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = canonical, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        var resumed = await SendAsync(dispatcher, output, "session/resume",
            new JsonObject { ["sessionId"] = sessionId, ["cwd"] = canonical });

        Assert.Equal(-32602, resumed["error"]!["code"]!.GetValue<int>());
        Assert.Equal($"session is already active: {sessionId}", resumed["error"]!["message"]!.GetValue<string>());
        Assert.Equal(0, called);
    }

    [Fact]
    public async Task T302ResumeRealPathFailureFallsBackToLexicalEquality()
    {
        var canonical = Path.GetTempPath();
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            realPath: _ => throw new IOException("no realpath"));
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = canonical, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });

        var resumed = await SendAsync(dispatcher, output, "session/resume",
            new JsonObject { ["sessionId"] = sessionId, ["cwd"] = canonical });

        Assert.NotNull(resumed["result"]);
    }

    [Fact]
    public async Task T311AMidTurnConfigChangeOnlyAffectsTheFollowingTurn()
    {
        var controls = new Dictionary<string, AcpModelControl>(StringComparer.Ordinal);
        var seen = new List<string>();
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (dispatcher, output, _) = Make(
            modelControlFactory: id => controls.TryGetValue(id, out var control)
                ? control
                : controls[id] = NewControl(Route("high")),
            promptExecutor: async (sessionId, _, _) =>
            {
                var effort = controls[sessionId].Selection.Current!.ReasoningEffort!.Value.Value;
                seen.Add(effort);
                if (seen.Count == 1)
                {
                    firstEntered.TrySetResult();
                    await releaseFirst.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
                return new AcpPromptResult("end_turn");
            });
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        var firstPrompt = SendAsync(dispatcher, output, "session/prompt", PromptFor(sessionId));
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await SendAsync(dispatcher, output, "session/set_config_option", new JsonObject
        {
            ["sessionId"] = sessionId,
            ["configId"] = "reasoning_effort",
            ["value"] = "low",
        });
        Assert.Equal("high", controls[sessionId].Selection.Current!.ReasoningEffort!.Value.Value);
        releaseFirst.TrySetResult();
        await firstPrompt.WaitAsync(TimeSpan.FromSeconds(5));
        await SendAsync(dispatcher, output, "session/prompt", PromptFor(sessionId));

        Assert.Equal(["high", "low"], seen);
    }

    [Fact]
    public async Task T312APromptWithoutAModelControlNeedsNoTurnPin()
    {
        var seen = 0;
        var (dispatcher, output, _) = Make(promptExecutor: (_, _, _) =>
        {
            seen++;
            return Task.FromResult(new AcpPromptResult("end_turn"));
        });
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        await SendAsync(dispatcher, output, "session/prompt", PromptFor(sessionId));

        Assert.Equal(1, seen);
    }

    [Fact]
    public async Task T313AFailedPromptReleasesTheTurnPin()
    {
        var controls = new Dictionary<string, AcpModelControl>(StringComparer.Ordinal);
        var seen = new List<string>();
        var failed = false;
        var (dispatcher, output, _) = Make(
            modelControlFactory: id => controls.TryGetValue(id, out var control)
                ? control
                : controls[id] = NewControl(Route("high")),
            promptExecutor: (sessionId, _, _) =>
            {
                var effort = controls[sessionId].Selection.Current!.ReasoningEffort!.Value.Value;
                seen.Add(effort);
                if (!failed)
                {
                    failed = true;
                    return Task.FromException<AcpPromptResult>(new IOException("boom"));
                }
                return Task.FromResult(new AcpPromptResult("end_turn"));
            });
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));
        await SendAsync(dispatcher, output, "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "reasoning_effort",
            ["value"] = "low",
        });
        await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));

        Assert.Equal(["high", "low"], seen);
    }

    [Fact]
    public async Task T314TurnPinsArePerSession()
    {
        var controls = new Dictionary<string, AcpModelControl>(StringComparer.Ordinal);
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        var (dispatcher, output, _) = Make(
            modelControlFactory: id => controls.TryGetValue(id, out var control)
                ? control
                : controls[id] = NewControl(Route("high")),
            promptExecutor: (sessionId, _, _) =>
            {
                seen[sessionId] = controls[sessionId].Selection.Current!.ReasoningEffort!.Value.Value;
                return Task.FromResult(new AcpPromptResult("end_turn"));
            });
        foreach (var _ in Enumerable.Range(0, 2))
        {
            await SendAsync(dispatcher, output, "session/new",
                new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        }

        await SendAsync(dispatcher, output, "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000002",
            ["configId"] = "reasoning_effort",
            ["value"] = "low",
        });
        await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));
        await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000002"));

        Assert.Equal("high", seen["sess_000001"]);
        Assert.Equal("low", seen["sess_000002"]);
    }

    [Fact]
    public async Task T315CloseCancelsAnActivePromptBeforeReturning()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var promptSettled = false;
        var (dispatcher, output, _) = Make(promptExecutor: async (_, _, token) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new AcpPromptResult("cancelled");
            }
            return new AcpPromptResult("end_turn");
        });
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var promptTask = SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var closeTask = SendAsync(dispatcher, output, "session/close",
            new JsonObject { ["sessionId"] = "sess_000001" });
        Assert.False(closeTask.IsCompleted);

        var prompt = await promptTask.WaitAsync(TimeSpan.FromSeconds(5));
        promptSettled = true;
        var close = await closeTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(promptSettled);
        Assert.Equal("cancelled", prompt["result"]!["stopReason"]!.GetValue<string>());
        Assert.Empty(close["result"]!.AsObject());
    }

    [Fact]
    public async Task T316AClosedPromptSessionIsResumableWhenCloseReturns()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            promptExecutor: async (_, _, token) =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return new AcpPromptResult("cancelled");
                }
                return new AcpPromptResult("end_turn");
            });
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var promptTask = SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });
        await promptTask.WaitAsync(TimeSpan.FromSeconds(5));
        var list = await SendAsync(dispatcher, output, "session/list", new JsonObject());
        var resumed = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
        });

        Assert.Contains(list["result"]!["sessions"]!.AsArray(),
            item => item!["sessionId"]!.GetValue<string>() == "sess_000001");
        Assert.NotNull(resumed["result"]);
    }

    [Fact]
    public async Task T317ClosingAnIdleSessionDoesNotNeedAPromptDrain()
    {
        var (dispatcher, output, _) = Make();
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var close = await SendAsync(dispatcher, output, "session/close",
            new JsonObject { ["sessionId"] = "sess_000001" }).WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Empty(close["result"]!.AsObject());
    }

    [Fact]
    public async Task T318CloseOnlyCancelsTheNamedSessionsPrompt()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (dispatcher, output, _) = Make(promptExecutor: async (_, _, token) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new AcpPromptResult("cancelled");
            }
            return new AcpPromptResult("end_turn");
        });
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var promptTask = SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000002" });
        await Task.Delay(50);
        Assert.False(promptTask.IsCompleted);
        await SendNotificationAsync(dispatcher, "session/cancel", new JsonObject { ["sessionId"] = "sess_000001" });

        var prompt = await promptTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("cancelled", prompt["result"]!["stopReason"]!.GetValue<string>());
    }

    [Fact]
    public async Task T319AdjacentTextBlocksReachTheExecutorAsOneText()
    {
        JsonArray? seen = null;
        var (dispatcher, output, _) = Make(promptExecutor: (_, prompt, _) =>
        {
            seen = prompt;
            return Task.FromResult(new AcpPromptResult("end_turn"));
        });
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["prompt"] = new JsonArray(
                new JsonObject { ["type"] = "text", ["text"] = "first" },
                new JsonObject { ["type"] = "text", ["text"] = " second" }),
        });

        var block = Assert.Single(seen!)!.AsObject();
        Assert.Equal("text", block["type"]!.GetValue<string>());
        Assert.Equal("first second", block["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task T320AResourceLinkIsRenderedIntoTheTextBlock()
    {
        JsonArray? seen = null;
        var (dispatcher, output, _) = Make(promptExecutor: (_, prompt, _) =>
        {
            seen = prompt;
            return Task.FromResult(new AcpPromptResult("end_turn"));
        });
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["prompt"] = new JsonArray(new JsonObject
            {
                ["type"] = "resource_link",
                ["name"] = "notes",
                ["uri"] = "file:///notes.txt",
            }),
        });

        var text = Assert.Single(seen!)!["text"]!.GetValue<string>();
        Assert.Equal("\n[resource_link name=\"notes\" uri=\"file:///notes.txt\"]\n", text);
    }

    [Fact]
    public async Task T321AWhitespaceOnlyPromptIsRejectedBeforeTheExecutor()
    {
        var called = false;
        var (dispatcher, output, _) = Make(promptExecutor: (_, _, _) =>
        {
            called = true;
            return Task.FromResult(new AcpPromptResult("end_turn"));
        });
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "   " }),
        });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("empty prompt", response["error"]!["message"]!.GetValue<string>());
        Assert.False(called);
    }

    [Fact]
    public async Task T322AnAudioBlockIsRejectedBeforeTheExecutor()
    {
        var called = false;
        var (dispatcher, output, _) = Make(promptExecutor: (_, _, _) =>
        {
            called = true;
            return Task.FromResult(new AcpPromptResult("end_turn"));
        });
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["prompt"] = new JsonArray(new JsonObject
            {
                ["type"] = "audio",
                ["data"] = "AQ==",
                ["mimeType"] = "audio/wav",
            }),
        });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("audio prompt content is not supported", response["error"]!["message"]!.GetValue<string>());
        Assert.False(called);
    }

    [Fact]
    public async Task T323MixedImagePromptKeepsWireOrderAndHidesRawBytes()
    {
        JsonArray? seen = null;
        var resolved = new List<string>();
        var services = ImageServices(true, resolved);
        var (dispatcher, output, _) = Make(
            imagePromptEnabled: true,
            modelControlFactory: _ => NewControl(Route()),
            admissionServices: services,
            promptExecutor: (_, prompt, _) =>
            {
                seen = prompt;
                return Task.FromResult(new AcpPromptResult("end_turn"));
            });
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["prompt"] = new JsonArray(
                new JsonObject { ["type"] = "text", ["text"] = "before" },
                new JsonObject { ["type"] = "image", ["data"] = "AQ==", ["mimeType"] = "image/png" },
                new JsonObject { ["type"] = "text", ["text"] = "between" },
                new JsonObject { ["type"] = "image", ["data"] = "Ag==", ["mimeType"] = "image/jpeg" },
                new JsonObject { ["type"] = "text", ["text"] = "after" }),
        });

        var observed = seen!;
        Assert.Equal("end_turn", response["result"]!["stopReason"]!.GetValue<string>());
        Assert.Equal(["text", "image", "text", "image", "text"],
            observed.Select(node => node!["type"]!.GetValue<string>()));
        Assert.Equal("before", observed[0]!["text"]!.GetValue<string>());
        Assert.Equal("image/png", observed[1]!["mediaType"]!.GetValue<string>());
        Assert.Equal("image/jpeg", observed[3]!["mediaType"]!.GetValue<string>());
        Assert.DoesNotContain("AQ==", observed.ToJsonString());
        Assert.Equal(["mock/mock"], resolved);
    }

    [Fact]
    public async Task T324AnImagePromptRequiresADeclaredImageRoute()
    {
        var (dispatcher, output, _) = Make(
            imagePromptEnabled: true,
            modelControlFactory: _ => NewControl(Route()),
            admissionServices: ImageServices(false, []),
            promptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["prompt"] = new JsonArray(new JsonObject
            {
                ["type"] = "image",
                ["data"] = "AQ==",
                ["mimeType"] = "image/png",
            }),
        });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Contains("does not declare image input", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T325AnUnadvertisedImageIsRejectedBeforePersistence()
    {
        var called = false;
        var (dispatcher, output, _) = Make(
            imagePromptEnabled: false,
            admissionServices: ImageServices(true, []),
            promptExecutor: (_, _, _) =>
            {
                called = true;
                return Task.FromResult(new AcpPromptResult("end_turn"));
            });
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["prompt"] = new JsonArray(new JsonObject
            {
                ["type"] = "image",
                ["data"] = "AQ==",
                ["mimeType"] = "image/png",
            }),
        });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal(
            "inline image prompts were not advertised by this connection",
            response["error"]!["message"]!.GetValue<string>());
        Assert.False(called);
    }

    [Fact]
    public async Task T326AnImagePromptWithoutServicesFailsLoud()
    {
        var (dispatcher, output, _) = Make(
            imagePromptEnabled: true,
            promptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["prompt"] = new JsonArray(new JsonObject
            {
                ["type"] = "image",
                ["data"] = "AQ==",
                ["mimeType"] = "image/png",
            }),
        });

        Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
        Assert.Contains("cannot persist images", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T327AMalformedImageBatchIsRejectedBeforeAnySaveAndFreesTheSlot()
    {
        var saves = 0;
        var services = ImageServices(true, [], (_, _) =>
        {
            saves++;
            return new ValueTask<IReadOnlyList<ImageAttachmentRef>>([]);
        });
        var (dispatcher, output, _) = Make(
            imagePromptEnabled: true,
            admissionServices: services,
            promptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var bad = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["prompt"] = new JsonArray(
                new JsonObject { ["type"] = "image", ["data"] = "AQ==", ["mimeType"] = "image/png" },
                new JsonObject { ["type"] = "image", ["data"] = "not base64", ["mimeType"] = "image/png" }),
        });
        var retry = await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));

        Assert.Equal(-32602, bad["error"]!["code"]!.GetValue<int>());
        Assert.Contains("canonical base64", bad["error"]!["message"]!.GetValue<string>());
        Assert.Equal(0, saves);
        Assert.Equal("end_turn", retry["result"]!["stopReason"]!.GetValue<string>());
    }

    [Fact]
    public async Task T328ADurableImageWriteFailureIsAnInternalPromptFailure()
    {
        var services = ImageServices(true, [], (_, _) =>
            ValueTask.FromException<IReadOnlyList<ImageAttachmentRef>>(new IOException("disk failed")));
        var (dispatcher, output, _) = Make(
            imagePromptEnabled: true,
            modelControlFactory: _ => NewControl(Route()),
            admissionServices: services,
            promptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["prompt"] = new JsonArray(new JsonObject
            {
                ["type"] = "image",
                ["data"] = "AQ==",
                ["mimeType"] = "image/png",
            }),
        });

        Assert.Equal(-32603, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("unable to persist the prompt image batch", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T329ACodedAttachmentPolicyFailureStaysInvalidParams()
    {
        var services = ImageServices(true, [], (_, _) =>
            ValueTask.FromException<IReadOnlyList<ImageAttachmentRef>>(
                new AcpAttachmentException("image too large", "IMAGE_TOO_LARGE")));
        var (dispatcher, output, _) = Make(
            imagePromptEnabled: true,
            modelControlFactory: _ => NewControl(Route()),
            admissionServices: services,
            promptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var response = await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["prompt"] = new JsonArray(new JsonObject
            {
                ["type"] = "image",
                ["data"] = "AQ==",
                ["mimeType"] = "image/png",
            }),
        });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("image too large", response["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T330AFailedImagePromptLeavesNoActivePrompt()
    {
        var services = ImageServices(true, [], (_, _) =>
            ValueTask.FromException<IReadOnlyList<ImageAttachmentRef>>(new IOException("disk failed")));
        var (dispatcher, output, _) = Make(
            imagePromptEnabled: true,
            modelControlFactory: _ => NewControl(Route()),
            admissionServices: services,
            promptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/prompt", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["prompt"] = new JsonArray(new JsonObject
            {
                ["type"] = "image",
                ["data"] = "AQ==",
                ["mimeType"] = "image/png",
            }),
        });

        await SendNotificationAsync(dispatcher, "session/cancel",
            new JsonObject { ["sessionId"] = "sess_000001" });
        var close = await SendAsync(dispatcher, output, "session/close",
            new JsonObject { ["sessionId"] = "sess_000001" }).WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Empty(close["result"]!.AsObject());
    }

    [Fact]
    public async Task T331ConcurrentResumeReservesThePersistedId()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var armed = false;
        var calls = 0;
        var (dispatcher, output, registry) = Make(configOptionsFactory: async _ =>
        {
            if (armed && Interlocked.Increment(ref calls) == 1)
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            return [];
        });
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });
        armed = true;

        var first = SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var second = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
        });
        var list = await SendAsync(dispatcher, output, "session/list", new JsonObject());

        Assert.Equal(-32602, second["error"]!["code"]!.GetValue<int>());
        Assert.Equal("session is already active: sess_000001", second["error"]!["message"]!.GetValue<string>());
        Assert.Empty(list["result"]!["sessions"]!.AsArray());
        release.TrySetResult();
        var resumed = await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(resumed["result"]);
        Assert.True(registry.Contains("sess_000001"));
    }

    [Fact]
    public async Task T332AFailedResumeRollsBackTheReservation()
    {
        var armed = false;
        var calls = 0;
        var (dispatcher, output, registry) = Make(configOptionsFactory: _ =>
        {
            if (armed && Interlocked.Increment(ref calls) == 1)
            {
                throw new IOException("catalog failed");
            }
            return Task.FromResult<IReadOnlyList<AcpConfigOption>>([]);
        });
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });
        armed = true;

        var failed = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
        });
        var retry = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
        });

        Assert.True(failed["error"] is not null, failed.ToJsonString());
        Assert.Equal(-32603, failed["error"]!["code"]!.GetValue<int>());
        Assert.True(retry["result"] is not null, retry.ToJsonString());
        Assert.True(registry.Contains("sess_000001"));
    }

    [Fact]
    public async Task T333AResumingSessionIsAbsentFromTheList()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var armed = false;
        var (dispatcher, output, _) = Make(configOptionsFactory: async _ =>
        {
            if (armed)
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            return [];
        });
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });
        armed = true;
        var resume = SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var list = await SendAsync(dispatcher, output, "session/list", new JsonObject());
        Assert.Empty(list["result"]!["sessions"]!.AsArray());
        release.TrySetResult();
        await resume.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task T334AResumeReleasesThePersistedEntryOnSuccess()
    {
        var (dispatcher, output, _) = Make(configOptionsFactory: _ =>
            Task.FromResult<IReadOnlyList<AcpConfigOption>>([]));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });

        await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
        });
        var list = await SendAsync(dispatcher, output, "session/list", new JsonObject());

        Assert.Empty(list["result"]!["sessions"]!.AsArray());
    }

    [Fact]
    public async Task T335AGloballyLivePersistedSessionIsAbsentFromList()
    {
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            isLiveElsewhere: id => id == "sess_000001");
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });

        var list = await SendAsync(dispatcher, output, "session/list", new JsonObject());

        Assert.Empty(list["result"]!["sessions"]!.AsArray());
    }

    [Fact]
    public async Task T336AGloballyLiveSessionCannotResumeThroughThisBridge()
    {
        var calls = 0;
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult<IReadOnlyList<AcpConfigOption>>([]);
            },
            isLiveElsewhere: id => id == "sess_000001");
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });
        var before = calls;

        var resume = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
        });

        Assert.Equal(-32602, resume["error"]!["code"]!.GetValue<int>());
        Assert.Equal("session is already active: sess_000001", resume["error"]!["message"]!.GetValue<string>());
        Assert.Equal(before, calls);
    }

    [Fact]
    public async Task T337AnUnrelatedLiveProbeDoesNotHideThisSession()
    {
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            isLiveElsewhere: id => id == "sess_missing");
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });

        var list = await SendAsync(dispatcher, output, "session/list", new JsonObject());
        var resume = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
        });

        Assert.Single(list["result"]!["sessions"]!.AsArray());
        Assert.NotNull(resume["result"]);
    }

    [Fact]
    public async Task T338ExternalLiveProbeDoesNotBlockNewSessions()
    {
        var (dispatcher, output, _) = Make(
            promptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")),
            isLiveElsewhere: _ => true);

        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var prompt = await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));

        Assert.NotNull(created["result"]);
        Assert.Equal("end_turn", prompt["result"]!["stopReason"]!.GetValue<string>());
    }

    [Fact]
    public async Task T339DuplicateMcpNamesAreRejectedBeforeResumeFactory()
    {
        var calls = 0;
        var (dispatcher, output, _) = Make(configOptionsFactory: _ =>
        {
            calls++;
            return Task.FromResult<IReadOnlyList<AcpConfigOption>>([]);
        });
        await ReadyPersistedSession(dispatcher, output);
        var before = calls;

        var resume = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(
                new JsonObject { ["name"] = "same", ["command"] = "C:/tool.exe" },
                new JsonObject { ["name"] = "same", ["command"] = "C:/tool.exe" }),
        });

        Assert.Equal(-32602, resume["error"]!["code"]!.GetValue<int>());
        Assert.Equal("mcpServers contains duplicate normalized name: same", resume["error"]!["message"]!.GetValue<string>());
        Assert.Equal(before, calls);
    }

    [Fact]
    public async Task T340McpNamesCollapseToTheSameSlugAreDuplicates()
    {
        var (dispatcher, output, _) = Make(configOptionsFactory: _ =>
            Task.FromResult<IReadOnlyList<AcpConfigOption>>([]));
        await ReadyPersistedSession(dispatcher, output);

        var resume = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(
                new JsonObject { ["name"] = "A B", ["command"] = "C:/tool.exe" },
                new JsonObject { ["name"] = "A/B", ["command"] = "C:/tool.exe" }),
        });

        Assert.Equal(-32602, resume["error"]!["code"]!.GetValue<int>());
        Assert.Equal("mcpServers contains duplicate normalized name: A_B", resume["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T341DistinctMcpNamesPassTheResumeGate()
    {
        var (dispatcher, output, _) = Make(configOptionsFactory: _ =>
            Task.FromResult<IReadOnlyList<AcpConfigOption>>([]));
        await ReadyPersistedSession(dispatcher, output);

        var resume = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(
                new JsonObject { ["name"] = "alpha", ["command"] = "C:/tool.exe" },
                new JsonObject { ["name"] = "beta", ["command"] = "C:/tool.exe" }),
        });

        Assert.NotNull(resume["result"]);
    }

    [Fact]
    public async Task T342AnInvalidMcpNameIsRejectedBeforeResumeFactory()
    {
        var calls = 0;
        var (dispatcher, output, _) = Make(configOptionsFactory: _ =>
        {
            calls++;
            return Task.FromResult<IReadOnlyList<AcpConfigOption>>([]);
        });
        await ReadyPersistedSession(dispatcher, output);
        var before = calls;

        var resume = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
            ["mcpServers"] = new JsonArray(new JsonObject
            {
                ["name"] = "   ",
                ["command"] = "C:/tool.exe",
            }),
        });

        Assert.Equal(-32602, resume["error"]!["code"]!.GetValue<int>());
        Assert.Equal("mcpServers contains an invalid server name", resume["error"]!["message"]!.GetValue<string>());
        Assert.Equal(before, calls);
    }

    [Fact]
    public async Task T343FailedNewRollsBackTheBridgeRecord()
    {
        var fail = true;
        var (dispatcher, output, registry) = Make(configOptionsFactory: _ =>
            fail
                ? throw new IOException("catalog failed")
                : Task.FromResult<IReadOnlyList<AcpConfigOption>>([]));

        var failed = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var list = await SendAsync(dispatcher, output, "session/list", new JsonObject());

        Assert.Equal(-32603, failed["error"]!["code"]!.GetValue<int>());
        Assert.False(registry.Contains("sess_000001"));
        Assert.Empty(list["result"]!["sessions"]!.AsArray());
        fail = false;
        var retry = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        Assert.NotNull(retry["result"]);
    }

    [Fact]
    public async Task T344AFailedResumeKeepsTheSessionResumable()
    {
        var armed = false;
        var calls = 0;
        var (dispatcher, output, _) = Make(configOptionsFactory: _ =>
        {
            if (armed && Interlocked.Increment(ref calls) == 1)
            {
                throw new IOException("catalog failed");
            }
            return Task.FromResult<IReadOnlyList<AcpConfigOption>>([]);
        });
        await ReadyPersistedSession(dispatcher, output);
        armed = true;

        var failed = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
        });
        var list = await SendAsync(dispatcher, output, "session/list", new JsonObject());
        var retry = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
        });

        Assert.Equal(-32603, failed["error"]!["code"]!.GetValue<int>());
        Assert.Single(list["result"]!["sessions"]!.AsArray());
        Assert.NotNull(retry["result"]);
    }

    [Fact]
    public async Task T345ASuccessfulResumeActivatesThePersistedSession()
    {
        var (dispatcher, output, registry) = Make(configOptionsFactory: _ =>
            Task.FromResult<IReadOnlyList<AcpConfigOption>>([]));
        await ReadyPersistedSession(dispatcher, output);

        await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
        });
        var prompt = await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));

        Assert.True(registry.Contains("sess_000001"));
        Assert.Equal(-32603, prompt["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task T346NewRollbackDoesNotTouchExistingPersistedSessions()
    {
        var fail = false;
        var (dispatcher, output, _) = Make(configOptionsFactory: _ =>
            fail
                ? throw new IOException("catalog failed")
                : Task.FromResult<IReadOnlyList<AcpConfigOption>>([]));
        await ReadyPersistedSession(dispatcher, output);
        fail = true;

        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var list = await SendAsync(dispatcher, output, "session/list", new JsonObject());

        Assert.Single(list["result"]!["sessions"]!.AsArray());
    }

    [Fact]
    public async Task T347ResumeRestoresAnExplicitReasoningEffort()
    {
        var controls = new Dictionary<string, AcpModelControl>(StringComparer.Ordinal);
        var (dispatcher, output, _) = Make(
            configOptionsFactory: id => (controls.TryGetValue(id, out var known)
                ? known
                : controls[id] = NewControl(Route("high"))).OptionsAsync().AsTask(),
            modelControlFactory: id => controls.TryGetValue(id, out var known)
                ? known
                : controls[id] = NewControl(Route("high")));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "reasoning_effort",
            ["value"] = "low",
        });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });
        controls["sess_000001"] = NewControl(Route("high"));

        var resumed = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
        });

        var reason = resumed["result"]!["configOptions"]!.AsArray()
            .Single(item => item!["id"]!.GetValue<string>() == "reasoning_effort")!.AsObject();
        Assert.Equal("low", reason["currentValue"]!.GetValue<string>());
    }

    [Fact]
    public async Task T348ResumeWithoutASavedSelectionKeepsTheDeploymentDefault()
    {
        var controls = new Dictionary<string, AcpModelControl>(StringComparer.Ordinal);
        var (dispatcher, output, _) = Make(
            configOptionsFactory: id => (controls.TryGetValue(id, out var known)
                ? known
                : controls[id] = NewControl(Route("high"))).OptionsAsync().AsTask(),
            modelControlFactory: id => controls.TryGetValue(id, out var known)
                ? known
                : controls[id] = NewControl(Route("high")));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });
        controls["sess_000001"] = NewControl(Route("high"));

        var resumed = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
        });

        var reason = resumed["result"]!["configOptions"]!.AsArray()
            .Single(item => item!["id"]!.GetValue<string>() == "reasoning_effort")!.AsObject();
        Assert.Equal("high", reason["currentValue"]!.GetValue<string>());
    }

    [Fact]
    public async Task T349ARestoredSelectionOverridesAFreshController()
    {
        var controls = new Dictionary<string, AcpModelControl>(StringComparer.Ordinal);
        var (dispatcher, output, _) = Make(
            configOptionsFactory: id => (controls.TryGetValue(id, out var known)
                ? known
                : controls[id] = NewControl(Route("high"))).OptionsAsync().AsTask(),
            modelControlFactory: id => controls.TryGetValue(id, out var known)
                ? known
                : controls[id] = NewControl(Route("high")));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "reasoning_effort",
            ["value"] = "low",
        });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });
        var fresh = NewControl(Route("high"));
        controls["sess_000001"] = fresh;

        await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
        });

        Assert.Equal("low", fresh.Snapshot()!.ReasoningEffort!.Value.Value);
    }

    [Fact]
    public async Task T350SavedSelectionsArePerSession()
    {
        var controls = new Dictionary<string, AcpModelControl>(StringComparer.Ordinal);
        var (dispatcher, output, _) = Make(
            configOptionsFactory: id => (controls.TryGetValue(id, out var known)
                ? known
                : controls[id] = NewControl(Route("high"))).OptionsAsync().AsTask(),
            modelControlFactory: id => controls.TryGetValue(id, out var known)
                ? known
                : controls[id] = NewControl(Route("high")));
        foreach (var _ in Enumerable.Range(0, 2))
        {
            await SendAsync(dispatcher, output, "session/new",
                new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        }
        await SendAsync(dispatcher, output, "session/set_config_option", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["configId"] = "reasoning_effort",
            ["value"] = "low",
        });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000002" });
        controls["sess_000001"] = NewControl(Route("high"));
        controls["sess_000002"] = NewControl(Route("high"));

        var first = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000001",
            ["cwd"] = Path.GetTempPath(),
        });
        var second = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "sess_000002",
            ["cwd"] = Path.GetTempPath(),
        });

        var firstReason = first["result"]!["configOptions"]!.AsArray()
            .Single(item => item!["id"]!.GetValue<string>() == "reasoning_effort")!.AsObject();
        var secondReason = second["result"]!["configOptions"]!.AsArray()
            .Single(item => item!["id"]!.GetValue<string>() == "reasoning_effort")!.AsObject();
        Assert.Equal("low", firstReason["currentValue"]!.GetValue<string>());
        Assert.Equal("high", secondReason["currentValue"]!.GetValue<string>());
    }

    [Fact]
    public async Task T351ListFiltersNonResumableHeaders()
    {
        var cwd = Path.GetTempPath();
        var (dispatcher, output, registry) = Make(configOptionsFactory: _ =>
            Task.FromResult<IReadOnlyList<AcpConfigOption>>([]));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = cwd, ["mcpServers"] = new JsonArray() });
        registry.AddPersistedHeader(new AcpPersistedHeader("sess_000001", cwd, 9));
        registry.AddPersistedHeader(new AcpPersistedHeader("subagent", cwd, 8, Origin: "subagent"));
        registry.AddPersistedHeader(new AcpPersistedHeader("fork", cwd, 7, ParentSession: "parent"));
        registry.AddPersistedHeader(new AcpPersistedHeader("no-cwd", null, 6));
        registry.AddPersistedHeader(new AcpPersistedHeader("relative", "relative", 5));
        registry.AddPersistedHeader(new AcpPersistedHeader("valid-b", cwd, 3));
        registry.AddPersistedHeader(new AcpPersistedHeader("valid-a", cwd, 3));

        var list = await SendAsync(dispatcher, output, "session/list", new JsonObject { ["cwd"] = cwd });

        var all = await SendAsync(dispatcher, output, "session/list", new JsonObject());

        Assert.Equal(["valid-a", "valid-b"], list["result"]!["sessions"]!.AsArray()
            .Select(item => item!["sessionId"]!.GetValue<string>()));
        Assert.Equal(["valid-a", "valid-b"], all["result"]!["sessions"]!.AsArray()
            .Select(item => item!["sessionId"]!.GetValue<string>()));
    }

    [Fact]
    public async Task T352AListRequestRequiresAnAbsoluteWorkspace()
    {
        var (dispatcher, output, _) = Make();

        var list = await SendAsync(dispatcher, output, "session/list",
            new JsonObject { ["cwd"] = "relative" });

        Assert.Equal(-32602, list["error"]!["code"]!.GetValue<int>());
        Assert.Contains("absolute path", list["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T353AResumeOfAHeaderWithoutCwdReportsCwdMismatch()
    {
        var cwd = Path.GetTempPath();
        var (dispatcher, output, registry) = Make(configOptionsFactory: _ =>
            Task.FromResult<IReadOnlyList<AcpConfigOption>>([]));
        registry.AddPersistedHeader(new AcpPersistedHeader("no-cwd", null, 6));

        var resume = await SendAsync(dispatcher, output, "session/resume", new JsonObject
        {
            ["sessionId"] = "no-cwd",
            ["cwd"] = cwd,
        });

        Assert.Equal(-32602, resume["error"]!["code"]!.GetValue<int>());
        Assert.Equal($"session cwd does not match: {cwd}", resume["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task T354ListExcludesHeadersOutsideTheRequestedWorkspace()
    {
        var cwd = Path.GetTempPath();
        var other = Path.Combine(cwd, "other");
        var (dispatcher, output, registry) = Make();
        registry.AddPersistedHeader(new AcpPersistedHeader("here", cwd, 4));
        registry.AddPersistedHeader(new AcpPersistedHeader("there", other, 3));

        var list = await SendAsync(dispatcher, output, "session/list", new JsonObject { ["cwd"] = cwd });

        Assert.Equal(["here"], list["result"]!["sessions"]!.AsArray()
            .Select(item => item!["sessionId"]!.GetValue<string>()));
    }

    private static async Task ReadyPersistedSession(AcpJsonRpcDispatcher dispatcher, RecordingOutput output)
    {
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = "sess_000001" });
    }

    [Fact]
    public async Task T400APromptRejectsSecondSameSessionBeforeAdmittingMalformedContent()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var (dispatcher, output, _) = Make(promptExecutor: async (_, _, token) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                started.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
            }
            return new AcpPromptResult("end_turn");
        });
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        var first = SendRawAsync(dispatcher, "single-flight-first", "session/prompt", PromptFor(sessionId));

        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await SendRawAsync(dispatcher, "single-flight-second", "session/prompt", PromptFor(sessionId));
            var second = JsonNode.Parse(output.Frames[^1])!.AsObject();
            Assert.Equal(-32602, second["error"]?["code"]?.GetValue<int>());
            Assert.Equal("a prompt is already in flight for this session",
                second["error"]?["message"]?.GetValue<string>());

            await SendRawAsync(dispatcher, "single-flight-malformed", "session/prompt",
                new JsonObject { ["sessionId"] = sessionId, ["prompt"] = "not-an-array" });
            var malformed = JsonNode.Parse(output.Frames[^1])!.AsObject();
            Assert.Equal(-32602, malformed["error"]?["code"]?.GetValue<int>());
            Assert.Equal("a prompt is already in flight for this session",
                malformed["error"]?["message"]?.GetValue<string>());
            Assert.False(first.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }

        await first.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task T401PromptsInDifferentSessionsRunConcurrently()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstSessionId = string.Empty;
        var secondSessionId = string.Empty;
        var (dispatcher, output, _) = Make(promptExecutor: async (sessionId, _, _) =>
        {
            if (sessionId == firstSessionId) firstStarted.TrySetResult();
            if (sessionId == secondSessionId) secondStarted.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            return new AcpPromptResult("end_turn");
        });
        var firstCreated = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var secondCreated = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        firstSessionId = firstCreated["result"]!["sessionId"]!.GetValue<string>();
        secondSessionId = secondCreated["result"]!["sessionId"]!.GetValue<string>();
        var first = SendRawAsync(dispatcher, "parallel-first", "session/prompt", PromptFor(firstSessionId));
        var second = SendRawAsync(dispatcher, "parallel-second", "session/prompt", PromptFor(secondSessionId));

        try
        {
            await Task.WhenAll(firstStarted.Task, secondStarted.Task).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(first.IsCompleted);
            Assert.False(second.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }

        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task T402FailedPromptReleasesItsSingleFlightSlot()
    {
        var calls = 0;
        var (dispatcher, output, _) = Make(promptExecutor: (_, _, _) =>
            Interlocked.Increment(ref calls) == 1
                ? Task.FromException<AcpPromptResult>(new IOException("boom"))
                : Task.FromResult(new AcpPromptResult("end_turn")));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var failed = await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));
        Assert.Equal(-32603, failed["error"]!["code"]!.GetValue<int>());

        var retry = await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));
        Assert.Equal("end_turn", retry["result"]!["stopReason"]!.GetValue<string>());
    }

    [Fact]
    public async Task T403CancelDuringImageAdmissionTargetsThePrompt()
    {
        var admissionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var autonomousCalls = 0;
        var services = ImageServices(true, [], async (_, token) =>
        {
            admissionStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
            return Array.Empty<ImageAttachmentRef>();
        });
        var control = NewControl(Route("high"), includePlainModel: true);
        var (dispatcher, output, _) = Make(
            imagePromptEnabled: true,
            modelControlFactory: _ => control,
            promptExecutor: (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")),
            admissionServices: services,
            cancelAutonomousWork: _ => Interlocked.Increment(ref autonomousCalls));
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var prompt = SendRawAsync(dispatcher, "admission-prompt", "session/prompt",
            ImagePromptFor("sess_000001", "AQ=="));
        await admissionStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await SendNotificationAsync(dispatcher, "session/cancel",
            new JsonObject { ["sessionId"] = "sess_000001" });
        await prompt.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, autonomousCalls);
        var retry = await SendAsync(dispatcher, output, "session/prompt", PromptFor("sess_000001"));
        Assert.Equal("end_turn", retry["result"]!["stopReason"]!.GetValue<string>());
    }

    [Fact]
    public async Task T404ResumeRetainsAnOccupiedSlotAfterCloseDrainTimeout()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            promptExecutor: async (_, _, _) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    started.TrySetResult();
                    await release.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                }
                return new AcpPromptResult("end_turn");
            });
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();
        var first = SendRawAsync(dispatcher, "surviving-prompt", "session/prompt", PromptFor(sessionId));

        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await SendRawAsync(dispatcher, "close-after-timeout", "session/close",
                new JsonObject { ["sessionId"] = sessionId }).WaitAsync(TimeSpan.FromSeconds(8));
            await SendRawAsync(dispatcher, "resume-after-timeout", "session/resume",
                new JsonObject { ["sessionId"] = sessionId, ["cwd"] = Path.GetTempPath() });
            await SendRawAsync(dispatcher, "overlapping-after-resume", "session/prompt", PromptFor(sessionId));
            var rejected = JsonNode.Parse(output.Frames[^1])!.AsObject();
            Assert.Equal(-32602, rejected["error"]?["code"]?.GetValue<int>());
            Assert.Equal("a prompt is already in flight for this session",
                rejected["error"]?["message"]?.GetValue<string>());
        }
        finally
        {
            release.TrySetResult();
        }

        await first.WaitAsync(TimeSpan.FromSeconds(5));
        var retry = await SendAsync(dispatcher, output, "session/prompt", PromptFor(sessionId));
        Assert.Equal("end_turn", retry["result"]!["stopReason"]!.GetValue<string>());
    }

    /// <summary>
    /// §1111：上游 <c>multi-session.spec.ts:43</c>「cancels one session without affecting another」。
    /// T289 只证明已发起的 B 在 A 取消后仍未被主动取消，但它最后也取消 B，
    /// 掩盖了「A 的取消把 B 的在途 prompt 一并取消」这一串扰；这里把 B 的取消
    /// 令牌与 end_turn 结果都钉住。
    /// </summary>
    [Fact]
    public async Task T405CancellingOneSessionLeavesTheOtherInFlightPromptUntouched()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executor = new AcpPromptExecutor(async (sessionId, _, token) =>
        {
            var isFirst = sessionId.EndsWith("000001", StringComparison.Ordinal);
            using var registration = token.Register(() =>
            {
                if (isFirst) firstCancelled.TrySetResult();
                else secondCancelled.TrySetResult();
            });
            if (isFirst) firstStarted.TrySetResult();
            else secondStarted.TrySetResult();

            if (isFirst)
            {
                await firstCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                return new AcpPromptResult("cancelled");
            }

            // B 只有在显式放行时才 end_turn；若 A 的取消串扰到 B 的令牌则报 cancelled。
            var winner = await Task.WhenAny(releaseSecond.Task, secondCancelled.Task)
                .WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            return new AcpPromptResult(winner == secondCancelled.Task ? "cancelled" : "end_turn");
        });
        var (dispatcher, output, _) = Make(promptExecutor: executor);
        var created1 = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var created2 = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var firstId = created1["result"]!["sessionId"]!.GetValue<string>();
        var secondId = created2["result"]!["sessionId"]!.GetValue<string>();
        var firstPrompt = SendAsync(dispatcher, output, "session/prompt", PromptFor(firstId));
        var secondPrompt = SendAsync(dispatcher, output, "session/prompt", PromptFor(secondId));

        try
        {
            await Task.WhenAll(firstStarted.Task, secondStarted.Task).WaitAsync(TimeSpan.FromSeconds(5));
            await SendNotificationAsync(dispatcher, "session/cancel", new JsonObject { ["sessionId"] = firstId });

            var first = await firstPrompt.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("cancelled", first["result"]!["stopReason"]!.GetValue<string>());
            Assert.False(secondPrompt.IsCompleted, "A 的取消不得结算 B 的在途 prompt");
            Assert.False(secondCancelled.Task.IsCompleted, "A 的取消不得传播到 B 的取消令牌");
        }
        finally
        {
            releaseSecond.TrySetResult();
        }

        var second = await secondPrompt.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("end_turn", second["result"]!["stopReason"]!.GetValue<string>());
    }

    /// <summary>
    /// §1111：上游 <c>multi-session.spec.ts:58</c>「enforces one in-flight prompt independently
    /// for each session」。T400 只钉单会话门、T401 只钉跨会话并发；这里交叉验证
    /// A 的取消不会释放 B 的单飞槽，且两个会话取消后都能重新发起 prompt。
    /// </summary>
    [Fact]
    public async Task T406EachSessionOwnsItsSingleFlightGateUnderCrossSessionCancellation()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var (dispatcher, output, _) = Make(promptExecutor: async (sessionId, _, token) =>
        {
            var isFirst = sessionId.EndsWith("000001", StringComparison.Ordinal);
            if (Interlocked.Increment(ref calls) <= 2)
            {
                if (isFirst) firstStarted.TrySetResult();
                else secondStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
            }
            return new AcpPromptResult("end_turn");
        });
        var created1 = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var created2 = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var firstId = created1["result"]!["sessionId"]!.GetValue<string>();
        var secondId = created2["result"]!["sessionId"]!.GetValue<string>();
        var firstPrompt = SendAsync(dispatcher, output, "session/prompt", PromptFor(firstId));
        var secondPrompt = SendAsync(dispatcher, output, "session/prompt", PromptFor(secondId));
        await Task.WhenAll(firstStarted.Task, secondStarted.Task).WaitAsync(TimeSpan.FromSeconds(5));

        foreach (var id in new[] { firstId, secondId })
        {
            var rejected = await SendAsync(dispatcher, output, "session/prompt", PromptFor(id));
            Assert.Equal(-32602, rejected["error"]?["code"]?.GetValue<int>());
            Assert.Equal("a prompt is already in flight for this session",
                rejected["error"]?["message"]?.GetValue<string>());
        }

        await SendNotificationAsync(dispatcher, "session/cancel", new JsonObject { ["sessionId"] = firstId });
        var first = await firstPrompt.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("cancelled", first["result"]!["stopReason"]!.GetValue<string>());
        Assert.False(secondPrompt.IsCompleted, "A 取消不得结算 B");

        // B 的槽仍被占用：A 的取消不能顺手释放 B 的单飞门。
        var stillRejected = await SendAsync(dispatcher, output, "session/prompt", PromptFor(secondId));
        Assert.Equal(-32602, stillRejected["error"]?["code"]?.GetValue<int>());

        await SendNotificationAsync(dispatcher, "session/cancel", new JsonObject { ["sessionId"] = secondId });
        var second = await secondPrompt.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("cancelled", second["result"]!["stopReason"]!.GetValue<string>());

        Assert.Equal("end_turn", (await SendAsync(dispatcher, output, "session/prompt", PromptFor(firstId)))
            ["result"]!["stopReason"]!.GetValue<string>());
        Assert.Equal("end_turn", (await SendAsync(dispatcher, output, "session/prompt", PromptFor(secondId)))
            ["result"]!["stopReason"]!.GetValue<string>());
    }

    /// <summary>
    /// §1112：上游 <c>multi-session.spec.ts:25</c>「demultiplexes concurrent answers by session id」。
    /// 两个会话并发 prompt，各自的 assistant 文本与 usage 必须按本次会话 id 派发到
    /// session/update sink，不能串台。T279/T401 只覆盖单会话文本与并发在跑，未交叉验证归属。
    /// </summary>
    [Fact]
    public async Task T407ConcurrentAnswersAreDemultiplexedBySessionId()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var updates = new List<(string SessionId, string Kind, string? Text)>();
        var gate = new object();
        var (dispatcher, output, _) = Make(
            promptExecutor: async (sessionId, _, _) =>
            {
                var isFirst = sessionId.EndsWith("000001", StringComparison.Ordinal);
                if (isFirst) firstStarted.TrySetResult();
                else secondStarted.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                return isFirst
                    ? new AcpPromptResult("end_turn", "answer-A", 10, 100)
                    : new AcpPromptResult("end_turn", "answer-B", 20, 200);
            },
            sessionUpdateSink: (sessionId, update) =>
            {
                var kind = update["sessionUpdate"]!.GetValue<string>();
                var text = kind == "agent_message_chunk"
                    ? update["content"]!["text"]!.GetValue<string>()
                    : null;
                lock (gate) updates.Add((sessionId, kind, text));
            });
        var created1 = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var created2 = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        var firstId = created1["result"]!["sessionId"]!.GetValue<string>();
        var secondId = created2["result"]!["sessionId"]!.GetValue<string>();
        var firstPrompt = SendAsync(dispatcher, output, "session/prompt", PromptFor(firstId));
        var secondPrompt = SendAsync(dispatcher, output, "session/prompt", PromptFor(secondId));
        await Task.WhenAll(firstStarted.Task, secondStarted.Task).WaitAsync(TimeSpan.FromSeconds(5));
        release.TrySetResult();

        Assert.Equal("end_turn", (await firstPrompt.WaitAsync(TimeSpan.FromSeconds(5)))["result"]!["stopReason"]!.GetValue<string>());
        Assert.Equal("end_turn", (await secondPrompt.WaitAsync(TimeSpan.FromSeconds(5)))["result"]!["stopReason"]!.GetValue<string>());

        var firstMessage = Assert.Single(updates, u => u.SessionId == firstId && u.Kind == "agent_message_chunk");
        var secondMessage = Assert.Single(updates, u => u.SessionId == secondId && u.Kind == "agent_message_chunk");
        Assert.Equal("answer-A", firstMessage.Text);
        Assert.Equal("answer-B", secondMessage.Text);
        Assert.DoesNotContain(updates, u => u.SessionId == firstId && u.Text == "answer-B");
        Assert.DoesNotContain(updates, u => u.SessionId == secondId && u.Text == "answer-A");
        Assert.Single(updates, u => u.SessionId == firstId && u.Kind == "usage_update");
        Assert.Single(updates, u => u.SessionId == secondId && u.Kind == "usage_update");
    }

    private static AcpAdmissionServices ImageServices(
        bool vision,
        List<string> resolved,
        Func<IReadOnlyList<AcpSavedImage>, CancellationToken, ValueTask<IReadOnlyList<ImageAttachmentRef>>>? save = null) => new(
        true,
        save ?? ((images, _) =>
        {
            var refs = new List<ImageAttachmentRef>(images.Count);
            for (var i = 0; i < images.Count; i++)
            {
                refs.Add(new ImageAttachmentRef(
                    new AttachmentId("sha256:" + i),
                    ToMediaType(images[i].MediaType),
                    images[i].Data.LongLength,
                    1,
                    1));
            }
            return new ValueTask<IReadOnlyList<ImageAttachmentRef>>(refs);
        }),
        true,
        (provider, model, _) =>
        {
            resolved.Add(provider + "/" + model);
            return new ValueTask<LlmModelInfo?>(new LlmModelInfo
            {
                Provider = provider,
                Id = model,
                Name = model,
                InputModalities = vision ? [ModelModality.Text, ModelModality.Image] : [ModelModality.Text],
            });
        });

    private static ImageMediaType ToMediaType(string value) => value switch
    {
        "image/png" => ImageMediaType.Png,
        "image/jpeg" => ImageMediaType.Jpeg,
        "image/webp" => ImageMediaType.Webp,
        "image/gif" => ImageMediaType.Gif,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "unsupported media type"),
    };

    private static JsonObject PromptFor(string sessionId) => new()
    {
        ["sessionId"] = sessionId,
        ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "go" }),
    };

    private static JsonObject ImagePromptFor(string sessionId, string data) => new()
    {
        ["sessionId"] = sessionId,
        ["prompt"] = new JsonArray(new JsonObject
        {
            ["type"] = "image",
            ["data"] = data,
            ["mimeType"] = "image/png",
        }),
    };

    private static Task SendNotificationAsync(
        AcpJsonRpcDispatcher dispatcher,
        string method,
        JsonObject parameters) =>
        dispatcher.HandleLineAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
            ["params"] = parameters,
        }.ToJsonString());

    private sealed class RecordingOutput : IJsonRpcOutput
    {
        private readonly List<string> _frames = [];
        private readonly object _gate = new();

        public IReadOnlyList<string> Frames
        {
            get
            {
                lock (_gate) return _frames.ToArray();
            }
        }

        public void Write(string chunk, Action<Exception?>? callback = null)
        {
            lock (_gate) _frames.Add(chunk);
        }
    }

    /// <summary>
    /// §1095：<c>session/set_config_option</c> 请求的取消原样交给控制器的
    /// <c>set(configId, value, signal)</c>（上游 <c>setSessionConfigOption</c> 的
    /// <c>record.setConfig(params.configId, params.value, signal)</c>）。
    /// </summary>
    [Fact]
    public async Task SessionSetConfigOptionForwardsTheRequestTokenToTheControl()
    {
        var callTokens = new List<CancellationToken>();
        var infoTokens = new List<CancellationToken>();
        var control = new AcpModelControl(
            new AcpModelCatalog(
                () => [new LlmProviderInfo("mock", "Mock")],
                _ => new ValueTask<IReadOnlyList<LlmModelInfo>>(
                    [new LlmModelInfo { Provider = "mock", Id = "mock", Name = "Mock" }]),
                (selection, cancellationToken) =>
                {
                    callTokens.Add(cancellationToken);
                    return new ValueTask<LlmCallConfig>(new LlmCallConfig
                    {
                        Provider = selection.Provider,
                        Model = selection.Model,
                        ReasoningEffort = selection.ReasoningEffort,
                    });
                },
                (provider, model, cancellationToken) =>
                {
                    infoTokens.Add(cancellationToken);
                    return new ValueTask<LlmResolvedModelInfo>(new LlmResolvedModelInfo
                    {
                        Provider = provider,
                        Id = model,
                        Name = model,
                        Reasoning = new LlmModelReasoningInfo(
                            [
                                new LlmReasoningEffortInfo(new ReasoningEffortId("low"), "Low"),
                                new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High"),
                            ], null),
                    });
                }),
            Route("high"));
        var (dispatcher, output, _) = Make(
            configOptionsFactory: _ => Task.FromResult<IReadOnlyList<AcpConfigOption>>([]),
            modelControlFactory: _ => control);
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        using var cts = new CancellationTokenSource();

        await dispatcher.HandleLineAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = "token-set-config",
            ["method"] = "session/set_config_option",
            ["params"] = new JsonObject
            {
                ["sessionId"] = "sess_000001",
                ["configId"] = "reasoning_effort",
                ["value"] = "low",
            },
        }.ToJsonString(), cts.Token);

        Assert.NotEmpty(callTokens);
        Assert.All(callTokens, token => Assert.Equal(cts.Token, token));
        Assert.NotEmpty(infoTokens);
        Assert.All(infoTokens, token => Assert.Equal(cts.Token, token));
        Assert.Equal("low", control.Snapshot()!.ReasoningEffort!.Value.Value);
    }

    /// <summary>
    /// §1095：未提供 agent 恢复工厂的薄入口 <c>session/resume</c> 走
    /// <c>control.OptionsAsync(signal)</c> 分支时，请求取消同样原样透传。
    /// </summary>
    [Fact]
    public async Task SessionResumeFallbackForwardsTheRequestTokenToControlOptions()
    {
        var callTokens = new List<CancellationToken>();
        var infoTokens = new List<CancellationToken>();
        var control = TokenCatalogControl(Route("high"), callTokens, infoTokens);
        var (dispatcher, output, _) = Make(modelControlFactory: _ => control);
        await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });
        await SendAsync(dispatcher, output, "session/close",
            new JsonObject { ["sessionId"] = "sess_000001" });
        using var cts = new CancellationTokenSource();

        await dispatcher.HandleLineAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = "token-resume",
            ["method"] = "session/resume",
            ["params"] = new JsonObject
            {
                ["sessionId"] = "sess_000001",
                ["cwd"] = Path.GetTempPath(),
                ["mcpServers"] = new JsonArray(),
            },
        }.ToJsonString(), cts.Token);

        Assert.NotEmpty(callTokens);
        Assert.All(callTokens, token => Assert.Equal(cts.Token, token));
        Assert.NotEmpty(infoTokens);
        Assert.All(infoTokens, token => Assert.Equal(cts.Token, token));
    }

    private static AcpModelControl TokenCatalogControl(
        ModelSelection selection,
        List<CancellationToken> callTokens,
        List<CancellationToken> infoTokens) =>
        new(
            new AcpModelCatalog(
                () => [new LlmProviderInfo("mock", "Mock")],
                _ => new ValueTask<IReadOnlyList<LlmModelInfo>>(
                    [new LlmModelInfo { Provider = "mock", Id = "mock", Name = "Mock" }]),
                (chosen, cancellationToken) =>
                {
                    callTokens.Add(cancellationToken);
                    return new ValueTask<LlmCallConfig>(new LlmCallConfig
                    {
                        Provider = chosen.Provider,
                        Model = chosen.Model,
                        ReasoningEffort = chosen.ReasoningEffort,
                    });
                },
                (provider, model, cancellationToken) =>
                {
                    infoTokens.Add(cancellationToken);
                    return new ValueTask<LlmResolvedModelInfo>(new LlmResolvedModelInfo
                    {
                        Provider = provider,
                        Id = model,
                        Name = model,
                        Reasoning = new LlmModelReasoningInfo(
                            [
                                new LlmReasoningEffortInfo(new ReasoningEffortId("low"), "Low"),
                                new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High"),
                            ], null),
                    });
                }),
            selection);

    private static (AcpJsonRpcDispatcher Dispatcher, RecordingOutput Output, AcpSessionRegistry Registry) Make(
        bool imagePromptEnabled = false,
        Func<string, Task<IReadOnlyList<AcpConfigOption>>>? configOptionsFactory = null,
        Func<string, AcpModelControl>? modelControlFactory = null,
        AcpPromptExecutor? promptExecutor = null,
        Action<string, JsonObject>? sessionUpdateSink = null,
        Func<string, Task>? closeFlusher = null,
        Func<string, string>? realPath = null,
        AcpAdmissionServices? admissionServices = null,
        Func<string, bool>? isLiveElsewhere = null,
        AcpFileSessionStore? store = null,
        Func<string, IReadOnlyList<AcpMcpServer>, string, ValueTask>? mcpMounter = null,
        Func<ModelSelection, string?>? personaRenderer = null,
        Action<string>? cancelAutonomousWork = null)
    {
        var registry = new AcpSessionRegistry(store);
        var table = new AcpHandlerTable();
        if (cancelAutonomousWork is null)
        {
            AcpBridgeHandlers.Register(
                table,
                registry,
                imagePromptEnabled,
                configOptionsFactory,
                modelControlFactory,
                promptExecutor,
                sessionUpdateSink,
                closeFlusher,
                realPath,
                admissionServices,
                isLiveElsewhere,
                mcpMounter,
                personaRenderer);
        }
        else
        {
            AcpBridgeHandlers.Register(
                table,
                registry,
                cancelAutonomousWork,
                imagePromptEnabled,
                configOptionsFactory,
                modelControlFactory,
                promptExecutor,
                sessionUpdateSink,
                closeFlusher,
                realPath,
                admissionServices,
                isLiveElsewhere,
                mcpMounter,
                personaRenderer);
        }
        var output = new RecordingOutput();
        return (new AcpJsonRpcDispatcher(table, output), output, registry);
    }

    private static async Task<JsonObject> SendAsync(
        AcpJsonRpcDispatcher dispatcher,
        RecordingOutput output,
        string method,
        JsonObject parameters)
    {
        var id = "r" + Interlocked.Increment(ref _nextRequestId);
        await dispatcher.HandleLineAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        }.ToJsonString());
        // prompt 与 close 可并发写帧，不能用“最后一帧”冒充本次响应。
        return JsonNode.Parse(output.Frames.Last(frame =>
        {
            var response = JsonNode.Parse(frame);
            return response?["id"] is JsonValue value
                && value.GetValueKind() == System.Text.Json.JsonValueKind.String
                && string.Equals(value.GetValue<string>(), id, StringComparison.Ordinal);
        }))!.AsObject();
    }

    private static Func<string, IReadOnlyList<AcpMcpServer>, string, ValueTask> CaptureMounter(
        List<AcpMcpClientConfig> configs) => (_, servers, cwd) =>
        AcpMcp.MountAcpMcpServersAsync(
            config => { configs.Add(config); return default; }, servers, cwd);

    private static Task SendRawAsync(
        AcpJsonRpcDispatcher dispatcher,
        string id,
        string method,
        JsonObject parameters) => dispatcher.HandleLineAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        }.ToJsonString());

    [Fact]
    public async Task T221SessionNewReturnsAnIdForAnAbsoluteWorkspace()
    {
        var (dispatcher, output, registry) = Make();

        var response = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = Path.GetTempPath(), ["mcpServers"] = new JsonArray() });

        var sessionId = response["result"]!["sessionId"]!.GetValue<string>();
        Assert.True(registry.Contains(sessionId));
    }

    [Fact]
    public async Task T222ListAndCloseFlowThroughTheWire()
    {
        var (dispatcher, output, _) = Make();
        var cwd = Path.GetTempPath();
        var created = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = cwd, ["mcpServers"] = new JsonArray() });
        var sessionId = created["result"]!["sessionId"]!.GetValue<string>();

        await SendAsync(dispatcher, output, "session/close", new JsonObject { ["sessionId"] = sessionId });

        var listed = await SendAsync(dispatcher, output, "session/list", new JsonObject());
        var sessions = listed["result"]!["sessions"]!.AsArray();
        var item = Assert.Single(sessions)!.AsObject();
        Assert.Equal(sessionId, item["sessionId"]!.GetValue<string>());
        Assert.Null(listed["result"]!["nextCursor"]);
    }

    [Fact]
    public async Task T223ARelativeWorkspaceIsInvalidParamsOnTheWire()
    {
        var (dispatcher, output, _) = Make();

        var response = await SendAsync(dispatcher, output, "session/new",
            new JsonObject { ["cwd"] = "relative", ["mcpServers"] = new JsonArray() });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task T224ClosingWithoutSessionIdIsInvalidParams()
    {
        var (dispatcher, output, _) = Make();

        var response = await SendAsync(dispatcher, output, "session/close", new JsonObject());

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
        Assert.Equal("sessionId requires a string",
            response["error"]!["message"]!.GetValue<string>());
    }


}
