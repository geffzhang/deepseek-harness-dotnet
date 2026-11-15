namespace Dsh.Acp.Tests;

/// <summary>
/// ACP <c>mcpServers</c> 声明 → <c>dsh-mcp-client</c> 配置的校验与规范化
/// （上游 <c>packages/acp/acp/tests/mcp.spec.ts</c>；<c>Dsh.Acp</c> 第二格）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：</b> §430 尾提示按四个依赖包逐片推进；只读探针量到
/// <c>packages/acp/acp/src</c> 里<strong>并没有</strong> <c>attachment.ts</c>，
/// 四个名字是上游包（<c>dsh-attachment</c>／<c>dsh-mcp-client</c>／
/// <c>dsh-token-meter</c>／<c>dsh-subagent</c>）。其中 <c>mcp.ts</c> 的判据夹具
/// <c>captureContext()</c> 用 <c>vi.fn</c> 捕获 <c>ctx.plugin(_, config)</c>，
/// <b>不打开任何 MCP 传输</b> ⇒ 这一格不需要协议 SDK，是继 <c>codec.ts</c> 之后
/// 第二个可独立的声明面。用户随后给出官方 C# SDK
/// <c>ModelContextProtocol</c> 2.4.0 线索，明确选择「登记线索、本片不引包」：
/// 该 SDK 是传输层，不是上游 cordis 插件的等价物，本片不动 CPM、不新增形状差异号。
/// </para>
/// <para>
/// <b>⚠️ 判据单位是观察点，不是 <c>it</c> 条数：</b> 上游 4 条 <c>it</c> ＋
/// 一条 4 档 <c>it.each</c>。本片按独立后果拆成 5 条：名称规范化＋两种 transport
/// 逐位保持／env 四档／header＋URL／原型碰撞键／schema 索引错误。
/// </para>
/// <para>
/// <b>⚠️ 独立 oracle ≠ 逐位相等：</b> T1 的两个 <c>serverName</c> 除了照抄上游正则，
/// 还钉住由 Python/JS 侧独立算出的 NFKD＋SHA256 字面量
/// （<c>Fancy_server_fc5fd8aa</c>／<c>server_e84c538e</c>）——
/// 把 digest 换成常量或错用 MD5 都会红，光判正则红不了。
/// </para>
/// <para>
/// <b>⚠️ 否定断言必配成功路径正对照：</b> T2 四档逐档各跑一次合法 env 的成功挂载，
/// T3／T5 也都补了同一世界下的成功路径；否则「整条挂载被废掉」也全绿。
/// T5 还钉住上游「先 resolve 全部声明、再逐个 plugin」的顺序：
/// 第二条畸形时第一条也绝不能被挂载。
/// </para>
/// <para>
/// <b>⚠️ 形状差（写明等价物、改钉等价后果、不新增号）：</b>
/// 上游 <c>Object.create(null)</c> 是为让 <c>__proto__</c> 作为普通键存活，
/// 本仓 <c>Dictionary&lt;string,string&gt;</c> 天然如此 ⇒ T4 改钉「键与值逐字读回、
/// 数量逐位、合法名原样保留」；上游 <c>McpClient.Config</c> 是 zod schema，
/// 本仓收成两态封闭记录 ＋ 最小 schema 门 ⇒ T5 只钉「args 非数组 → 带索引的
/// invalid」，不把上游默认值表抄成 oracle。
/// ⚠️ 临时探针实测：本仓 <c>InvariantGlobalization=true</c> 下
/// <c>String.Normalize(FormKD)</c> 对非 ASCII 退化为恒等；上游判据的名字全是 ASCII，
/// NFKD 对它们无影响 ⇒ 只钉 ASCII 后果，不冒充未判分支等价。
/// </para>
/// </remarks>
public sealed class AcpMcpTests
{
    /// <summary>
    /// 一比一 <c>mcp.spec.ts:18-53</c>：stdio 与 HTTP 两档逐位保持，
    /// 人类可读名被规范化成稳定 <c>serverName</c>。
    /// </summary>
    [Fact]
    public async Task NormalizesHumanServerNamesAndPreservesBothStandardTransports()
    {
        var configs = new List<AcpMcpClientConfig>();
        var executable = Environment.ProcessPath!;
        var cwd = Directory.GetCurrentDirectory();

        await AcpMcp.MountAcpMcpServersAsync(
            Capture(configs),
            [
                new AcpMcpStdioServer(
                    "Fancy server!", executable, new[] { "server.js" }, [new AcpMcpEntry("TOKEN", "secret")]),
                new AcpMcpHttpServer(
                    "!!!", "https://example.test/mcp", [new AcpMcpEntry("Authorization", "Bearer token")]),
            ],
            cwd);

        Assert.Equal(2, configs.Count);

        var stdio = Assert.IsType<AcpMcpStdioConfig>(configs[0]);
        Assert.Equal("stdio", stdio.Transport);
        Assert.Equal(executable, stdio.Command);
        Assert.Equal("server.js", Assert.Single(stdio.Args));
        Assert.Equal("secret", stdio.Env["TOKEN"]);
        Assert.Single(stdio.Env);
        Assert.Equal(cwd, stdio.Cwd);
        Assert.True(stdio.FailOnStartupError);
        Assert.Matches("^Fancy_server_[0-9a-f]{8}$", stdio.ServerName);
        Assert.Equal("Fancy_server_fc5fd8aa", stdio.ServerName);

        var http = Assert.IsType<AcpMcpHttpConfig>(configs[1]);
        Assert.Equal("streamable-http", http.Transport);
        Assert.Equal("https://example.test/mcp", http.Url);
        Assert.Equal("Bearer token", http.Headers["Authorization"]);
        Assert.Single(http.Headers);
        Assert.True(http.FailOnStartupError);
        Assert.Matches("^server_[0-9a-f]{8}$", http.ServerName);
        Assert.Equal("server_e84c538e", http.ServerName);

        // 两个不同名字必须落在两个不同的命名空间（脱钩，不是逐位抄输出）。
        Assert.NotEqual(stdio.ServerName, http.ServerName);
    }

    /// <summary>
    /// 一比一 <c>mcp.spec.ts:55-65</c> 的 4 档 <c>it.each</c>：
    /// 重复名／空名／name 含 NUL／value 含 NUL 逐档拒绝，每档各配成功正对照。
    /// </summary>
    [Fact]
    public async Task RejectsInvalidEnvironmentEntriesInEveryDocumentedShape()
    {
        (AcpMcpEntry[] Env, string Message)[] cases =
        [
            ([new AcpMcpEntry("A", "1"), new AcpMcpEntry("A", "2")], "duplicate name"),
            ([new AcpMcpEntry("", "1")], "invalid environment entry"),
            ([new AcpMcpEntry("A\0", "1")], "invalid environment entry"),
            ([new AcpMcpEntry("A", "1\0")], "invalid environment entry"),
        ];

        var executable = Environment.ProcessPath!;
        var cwd = Directory.GetCurrentDirectory();
        foreach (var (env, message) in cases)
        {
            var rejected = new List<AcpMcpClientConfig>();
            var error = await Assert.ThrowsAsync<AcpMcpConfigException>(
                () => AcpMcp.MountAcpMcpServersAsync(
                    Capture(rejected),
                    [new AcpMcpStdioServer("fixture", executable, Array.Empty<string>(), env)],
                    cwd).AsTask());
            Assert.Contains(message, error.Message);
            Assert.Empty(rejected);

            // 正对照：同一夹具换成合法 env 真能挂载，且值逐字保留。
            var accepted = new List<AcpMcpClientConfig>();
            await AcpMcp.MountAcpMcpServersAsync(
                Capture(accepted),
                [new AcpMcpStdioServer(
                    "fixture", executable, Array.Empty<string>(), [new AcpMcpEntry("A", "1")])],
                cwd);
            var stdio = Assert.IsType<AcpMcpStdioConfig>(Assert.Single(accepted));
            Assert.Equal("1", stdio.Env["A"]);
        }
    }

    /// <summary>
    /// 一比一 <c>mcp.spec.ts:67-78</c>：header 名大小写不敏感判重、
    /// 非 HTTP(S) URL 拒绝；配合法 header＋URL 的成功正对照。
    /// </summary>
    [Fact]
    public async Task RejectsCaseInsensitiveDuplicateHeadersAndNonHttpUrls()
    {
        var cwd = Directory.GetCurrentDirectory();
        var duplicate = new List<AcpMcpClientConfig>();
        var duplicateError = await Assert.ThrowsAsync<AcpMcpConfigException>(
            () => AcpMcp.MountAcpMcpServersAsync(
                Capture(duplicate),
                [new AcpMcpHttpServer(
                    "web", "https://example.test/mcp",
                    [new AcpMcpEntry("X-Key", "one"), new AcpMcpEntry("x-key", "two")])],
                cwd).AsTask());
        Assert.Contains("duplicate name", duplicateError.Message);
        Assert.Empty(duplicate);

        var malformed = new List<AcpMcpClientConfig>();
        var urlError = await Assert.ThrowsAsync<AcpMcpConfigException>(
            () => AcpMcp.MountAcpMcpServersAsync(
                Capture(malformed),
                [new AcpMcpHttpServer("web", "not a URL", Array.Empty<AcpMcpEntry>())],
                cwd).AsTask());
        Assert.Contains("absolute HTTP", urlError.Message);
        Assert.Empty(malformed);

        // 正对照：合法头与 URL 真能挂载，键保留原始大小写。
        var accepted = new List<AcpMcpClientConfig>();
        await AcpMcp.MountAcpMcpServersAsync(
            Capture(accepted),
            [new AcpMcpHttpServer(
                "web", "https://example.test/mcp", [new AcpMcpEntry("X-Key", "one")])],
            cwd);
        var http = Assert.IsType<AcpMcpHttpConfig>(Assert.Single(accepted));
        Assert.Equal("one", http.Headers["X-Key"]);
        Assert.Single(http.Headers);
    }

    /// <summary>
    /// 一比一 <c>mcp.spec.ts:80-102</c>：<c>__proto__</c> 在 env／headers 里都是普通键，
    /// 且两个合法服务名原样保留（不被规范化函数改写）。
    /// </summary>
    [Fact]
    public async Task KeepsPrototypeCollidingNamesAsOrdinaryDictionaryKeys()
    {
        var configs = new List<AcpMcpClientConfig>();
        await AcpMcp.MountAcpMcpServersAsync(
            Capture(configs),
            [
                new AcpMcpStdioServer(
                    "stdio", Environment.ProcessPath!, Array.Empty<string>(),
                    [new AcpMcpEntry("__proto__", "environment-value")]),
                new AcpMcpHttpServer(
                    "http", "https://example.test/mcp",
                    [new AcpMcpEntry("__proto__", "header-value")]),
            ],
            Directory.GetCurrentDirectory());

        Assert.Equal(2, configs.Count);
        var stdio = Assert.IsType<AcpMcpStdioConfig>(configs[0]);
        Assert.Equal("stdio", stdio.ServerName);
        Assert.True(stdio.Env.ContainsKey("__proto__"));
        Assert.Equal("environment-value", stdio.Env["__proto__"]);
        Assert.Single(stdio.Env);

        var http = Assert.IsType<AcpMcpHttpConfig>(configs[1]);
        Assert.Equal("http", http.ServerName);
        Assert.True(http.Headers.ContainsKey("__proto__"));
        Assert.Equal("header-value", http.Headers["__proto__"]);
        Assert.Single(http.Headers);
    }

    /// <summary>
    /// 一比一 <c>mcp.spec.ts:104-115</c>：schema 失败被包装成带索引的声明错误；
    /// 并钉住「先解析全部声明、再逐个挂载」的顺序后果。
    /// </summary>
    [Fact]
    public async Task MapsProviderSchemaFailuresIntoIndexedDeclarationErrors()
    {
        var executable = Environment.ProcessPath!;
        var cwd = Directory.GetCurrentDirectory();

        var first = new List<AcpMcpClientConfig>();
        var firstError = await Assert.ThrowsAsync<AcpMcpConfigException>(
            () => AcpMcp.MountAcpMcpServersAsync(
                Capture(first),
                [new AcpMcpStdioServer(
                    "fixture", executable, "not-an-array", Array.Empty<AcpMcpEntry>())],
                cwd).AsTask());
        Assert.Contains("mcpServers[0] is invalid", firstError.Message);
        Assert.Empty(first);

        // 位置也是判据：第二条畸形 ⇒ 索引为 1，且第一条绝不能先被挂载。
        var second = new List<AcpMcpClientConfig>();
        var secondError = await Assert.ThrowsAsync<AcpMcpConfigException>(
            () => AcpMcp.MountAcpMcpServersAsync(
                Capture(second),
                [
                    new AcpMcpStdioServer("first", executable, Array.Empty<string>(), []),
                    new AcpMcpStdioServer("second", executable, "not-an-array", []),
                ],
                cwd).AsTask());
        Assert.Contains("mcpServers[1] is invalid", secondError.Message);
        Assert.Empty(second);

        // 正对照：args 是字符串数组时两个声明都真挂载。
        var accepted = new List<AcpMcpClientConfig>();
        await AcpMcp.MountAcpMcpServersAsync(
            Capture(accepted),
            [
                new AcpMcpStdioServer("first", executable, Array.Empty<string>(), []),
                new AcpMcpStdioServer("second", executable, new[] { "x" }, []),
            ],
            cwd);
        Assert.Equal(2, accepted.Count);
        Assert.Equal("x", Assert.Single(Assert.IsType<AcpMcpStdioConfig>(accepted[1]).Args));
    }

    /// <summary>上游 <c>captureContext()</c> 的等价物：捕获配置而不打开传输。</summary>
    private static Func<AcpMcpClientConfig, ValueTask> Capture(List<AcpMcpClientConfig> into) =>
        config =>
        {
            into.Add(config);
            return ValueTask.CompletedTask;
        };
}
