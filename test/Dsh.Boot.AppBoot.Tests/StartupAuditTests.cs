namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Loader;

/// <summary>
/// <see cref="StartupAudit"/> 与 <see cref="ActivationText"/>（上游 <c>app-boot.spec.ts</c> 的
/// <c>describe('auditStartupEntries')</c>：9 条 <c>it</c> ＋ 2 条 <c>it.each</c>（2 行）＋
/// 1 条 <c>it.each</c>（8 个必需 id），共 20 次执行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>判据钉在"用户看到的那几行字"与"抛不抛"上</b>，而不是钉在中间结构上：这一层唯一的产物
/// 就是一段给人读的诊断和一次"该不该拦启动"的决定。
/// </para>
/// <para>
/// <b>比对之前先剥掉栈帧</b>（<see cref="WithoutFrames"/>）。栈是运行时生成的：C# 在异常穿过
/// <c>await</c> 之后**一定**会补上栈（上游的 <c>delete error.stack</c> 在这里造不出来），
/// 每帧还带测试方法名与临时路径。而栈的**格式规则**（有栈时是不是 <c>类型名: 消息</c> 打头、
/// 没栈时是不是只剩消息、换行是不是归一成 <c>\n</c>）由三条字面量判据单独钉住：
/// <see cref="DescribeWithoutAStackKeepsOnlyTheMessage"/>、
/// <see cref="DescribePrefixedWithTheTypeNameOnceAnErrorCarriesAStack"/>、
/// <see cref="DescribeWithStacksFalseUsesTheHeadOnly"/>。
/// </para>
/// </remarks>
[Collection("FailLoudAndStartupAudit")]
public sealed class StartupAuditTests
{
    private const string Bin = "dsh-test-bin";

    private static FakeAuditEntry Failed(string id, Exception error, string module = "./plugin.mjs") =>
        new() { Id = id, Module = module, State = 3, Failure = error };

    private static FakeAuditEntry Pending(string id, string module, params string[] declared)
    {
        var entry = new FakeAuditEntry { Id = id, Module = module, State = 0 };
        foreach (var name in declared)
        {
            entry.InjectMap[name] = new object();
        }

        return entry;
    }

    // ---------------------------------------------------------------- 1

    [Fact]
    public async Task IgnoresActiveDisabledAndAbsentRequiredEntries()
    {
        var warn = new List<string>();
        await StartupAudit.AuditAsync(new FakeAuditSource(), Bin, warn.Add);
        Assert.Empty(warn);

        // 八个必需 id 全都 Active：一条都不该报。
        var active = StartupAudit.RequiredStartupEntryIds
            .Select(id => new FakeAuditEntry { Id = id, Module = "./required.mjs", State = 2 })
            .ToArray();
        await StartupAudit.AuditAsync(new FakeAuditSource(active), Bin, warn.Add);
        Assert.Empty(warn);

        // 全都禁用：**禁用的一律跳过**，哪怕它的 fiber 是失败状态。
        var disabled = StartupAudit.RequiredStartupEntryIds
            .Select(id => new FakeAuditEntry
            {
                Id = id,
                Module = "./required.mjs",
                State = 3,
                Failure = new InvalidOperationException("disabled failure"),
                DisabledOf = () => true,
            })
            .ToArray();
        await StartupAudit.AuditAsync(new FakeAuditSource(disabled), Bin, warn.Add);
        Assert.Empty(warn);
    }

    // ---------------------------------------------------------------- 2

    [Fact]
    public async Task WarnsOnceForImportApplyAndDependencyFailures()
    {
        var warn = new List<string>();
        var original = new InvalidOperationException("todo apply failure");

        await StartupAudit.AuditAsync(
            new FakeAuditSource(
                new FakeAuditEntry { Id = "missing-tool", Module = "./missing.mjs" },
                Failed("tool-todo", original, "@deepseek-ai/dsh-tool-todo"),
                new FakeAuditEntry
                {
                    Id = "waiting-tool",
                    Module = "./waiting.mjs",
                    State = 0,
                    InjectMap = { ["ready"] = new object(), ["missing"] = new object() },
                    Services = { "ready" },
                }),
            Bin,
            warn.Add);

        Assert.Equal(
            string.Join(
                '\n',
                $"{Bin}: warning: 3 entries did not activate",
                "missing-tool (./missing.mjs): failed to import",
                "tool-todo (@deepseek-ai/dsh-tool-todo): InvalidOperationException: todo apply failure",
                "waiting-tool (./waiting.mjs): pending (waiting for service: missing)",
                ""),
            WithoutFrames(Assert.Single(warn)));
    }

    // ---------------------------------------------------------------- 3

    [Theory]
    [InlineData("tool-todo", false)]
    [InlineData("webserver", true)]
    public async Task ReportsAThrowingDisabledExpression(string id, bool required)
    {
        var warn = new List<string>();
        var error = new InvalidOperationException("disabled evaluation failed");
        var source = new FakeAuditSource(new FakeAuditEntry
        {
            Id = id,
            Module = "./plugin.mjs",
            DisabledOf = () => throw error,
        });

        if (required)
        {
            var thrown = await Assert.ThrowsAsync<StartupError>(() => StartupAudit.AuditAsync(source, Bin, warn.Add));
            Assert.Contains(
                $"  {id} (required)\n    Package: ./plugin.mjs\n    disabled expression failed: InvalidOperationException: disabled evaluation failed",
                WithoutFrames(thrown.Message),
                StringComparison.Ordinal);
            Assert.Empty(warn);
        }
        else
        {
            await StartupAudit.AuditAsync(source, Bin, warn.Add);
            Assert.Equal(
                $"{Bin}: warning: 1 entry did not activate\n{id} (./plugin.mjs): disabled expression failed: InvalidOperationException: disabled evaluation failed\n",
                WithoutFrames(Assert.Single(warn)));
        }
    }

    // ---------------------------------------------------------------- 4

    [Fact]
    public async Task PreservesNestedActivationCauses()
    {
        var warn = new List<string>();
        var original = new InvalidOperationException("tool discovery failed");
        var transport = new InvalidOperationException("transport closed");
        var cause = new InvalidOperationException("server rejected discovery");
        var aggregate = new ActivationAggregateException("connection failed", [cause, original, transport]);
        var wrapper = new InvalidOperationException("plugin activation failed", aggregate);

        await StartupAudit.AuditAsync(new FakeAuditSource(Failed("wrapped-plugin", wrapper, "./wrapped.mjs")), Bin, warn.Add);

        // 顺序：本身 → cause 链 → 聚合成员。
        Assert.Equal(
            string.Join(
                '\n',
                $"{Bin}: warning: 1 entry did not activate",
                string.Join(
                    '\n',
                    "wrapped-plugin (./wrapped.mjs): InvalidOperationException: plugin activation failed",
                    "connection failed",
                    "server rejected discovery",
                    "tool discovery failed",
                    "transport closed"),
                ""),
            WithoutFrames(Assert.Single(warn)));
    }

    // ---------------------------------------------------------------- 5

    [Fact]
    public async Task DescribesNestedNonErrorPendingAndUnexpectedFailures()
    {
        var warn = new List<string>();
        var deepest = new InvalidOperationException("deep failure without stack");
        var wrapped = new InvalidOperationException("wrapped stackless", deepest);
        var wrappedValue = new InvalidOperationException("wrapped value", new FormatException("plain cause"));

        await StartupAudit.AuditAsync(
            new FakeAuditSource(
                Failed("deep-stackless", wrapped, "./deep-stackless.mjs"),
                Failed("plain-cause", wrappedValue, "./plain-cause.mjs"),
                Pending("multiple-dependencies", "./multiple-dependencies.mjs", "first", "second"),
                Pending("unknown-dependency", "./unknown-dependency.mjs"),
                new FakeAuditEntry { Id = "unexpected-state", Module = "./unexpected-state.mjs", State = 1 }),
            Bin,
            warn.Add);

        Assert.Equal(
            string.Join(
                '\n',
                $"{Bin}: warning: 5 entries did not activate",
                // 本身带栈（被 await 抛过）⇒ 有类型名前缀；cause 没被抛过 ⇒ 只剩消息。
                "deep-stackless (./deep-stackless.mjs): InvalidOperationException: wrapped stackless\ndeep failure without stack",
                "plain-cause (./plain-cause.mjs): InvalidOperationException: wrapped value\nplain cause",
                "multiple-dependencies (./multiple-dependencies.mjs): pending (waiting for services: first, second)",
                "unknown-dependency (./unknown-dependency.mjs): pending (waiting for services: unknown)",
                "unexpected-state (./unexpected-state.mjs): fiber state 1",
                ""),
            WithoutFrames(Assert.Single(warn)));
    }

    // ---------------------------------------------------------------- 6

    [Theory]
    [InlineData("agent-loop")]
    [InlineData("webserver")]
    [InlineData("web-runtime")]
    [InlineData("modules")]
    [InlineData("connection")]
    [InlineData("headless-runner")]
    [InlineData("acp")]
    [InlineData("sdk-jsonrpc-server")]
    public async Task CombinesRequiredAndOptionalFailuresWithoutASeparateWarning(string id)
    {
        var warn = new List<string>();
        var requiredError = new InvalidOperationException("address already in use");
        var optionalError = new InvalidOperationException("todo unavailable");

        var thrown = await Assert.ThrowsAsync<StartupError>(() => StartupAudit.AuditAsync(
            new FakeAuditSource(
                Failed(id, requiredError, "./required.mjs"),
                Failed("tool-todo", optionalError, "@deepseek-ai/dsh-tool-todo")),
            Bin,
            warn.Add));

        var message = WithoutFrames(thrown.Message);
        Assert.Contains($"{Bin}: startup failed: 1 required plugin did not activate", message, StringComparison.Ordinal);
        Assert.Contains($"  {id} (required)\n    Package: ./required.mjs", message, StringComparison.Ordinal);
        Assert.Contains("  tool-todo\n    Package: @deepseek-ai/dsh-tool-todo", message, StringComparison.Ordinal);

        // 失败值收成一条 cause 链，顺序就是失败顺序。
        var cause = Assert.IsAssignableFrom<AggregateException>(thrown.InnerException);
        Assert.Equal([requiredError, optionalError], cause.InnerExceptions);
        Assert.Empty(warn);

        // 元数据与诊断是两份东西：两条都在 entries 里，标了 required 的只有那一个。
        Assert.Equal(2, thrown.Entries.Count);
        Assert.True(thrown.Entries[0].Required);
        Assert.False(thrown.Entries[1].Required);
        Assert.Equal<int?>(3, thrown.Entries[0].FiberState);
    }

    // ---------------------------------------------------------------- 7

    [Fact]
    public async Task OmitsAnErrorCauseWhenRequiredPluginsAreOnlyWaitingForServices()
    {
        var thrown = await Assert.ThrowsAsync<StartupError>(() => StartupAudit.AuditAsync(
            new FakeAuditSource(Pending("connection", "./connection.mjs", "webStartup")),
            Bin,
            _ => { }));

        Assert.Null(thrown.InnerException);
        Assert.Contains("Plugins waiting for services (1):", thrown.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Failed plugins", thrown.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- 8

    [Fact]
    public void KeepsDiagnosticMetadataOutOfOrdinaryInspection()
    {
        var entries = new[]
        {
            new StartupEntryDiagnostic(
                "connection",
                "./connection.mjs",
                Required: true,
                FiberState: 0,
                StartupOutcome.Pending(["webStartup"])),
        };

        var error = new StartupError("waiting for webStartup", entries);

        // `Entries` 是普通属性，而 `Exception.ToString()` 只打印类型、消息与栈 ⇒
        // "普通检查里看不到"这条在 C# 是**自动成立**的。判据钉在这里，而不是写成恒真。
        Assert.Same(entries, error.Entries);
        var text = error.ToString();
        Assert.Contains("waiting for webStartup", text, StringComparison.Ordinal);
        Assert.DoesNotContain("connection.mjs", text, StringComparison.Ordinal);

        // 反过来：诊断真的用得到那一页。
        Assert.Equal("connection", error.Entries[0].Id);
        Assert.Equal<int?>(0, error.Entries[0].FiberState);
        Assert.Equal(["webStartup"], error.Entries[0].Outcome.Missing);
    }

    // ---------------------------------------------------------------- 9

    [Fact]
    public async Task RetainsNestedAndSharedErrorsInAFatalDiagnosticWithoutDuplicatingThem()
    {
        var leaf = new InvalidOperationException("leaf failure");
        var aggregate = new ActivationAggregateException("activation failed", [leaf, leaf]);

        var thrown = await Assert.ThrowsAsync<StartupError>(() => StartupAudit.AuditAsync(
            new FakeAuditSource(Failed("webserver", aggregate, "./plugin.mjs")),
            Bin,
            _ => { }));

        var message = WithoutFrames(thrown.Message);
        Assert.Contains("AggregateException: activation failed", message, StringComparison.Ordinal);
        // 同一个异常既是 cause 又是成员：只许出现一次。
        Assert.Equal(1, Count(message, "leaf failure"));
        var cause = Assert.IsAssignableFrom<AggregateException>(thrown.InnerException);
        Assert.Same(aggregate, Assert.Single(cause.InnerExceptions));
    }

    // ---------------------------------------------------------------- 10

    [Fact]
    public async Task GroupsOriginalFailureStacksAndPendingServicesInOneStartupDiagnostic()
    {
        var original = new InvalidOperationException("listen EADDRINUSE: address already in use 127.0.0.1:3080");
        var thrown = await Assert.ThrowsAsync<StartupError>(() => StartupAudit.AuditAsync(
            new FakeAuditSource(
                // 可选的那一条**故意排在最前面**：必需的一律排到前面去这件事才判得到。
                Pending("unknown", "./unknown.mjs"),
                Pending("web-runtime", "./web.mjs", "webServer"),
                Failed("webserver", original, "@deepseek-ai/dsh-host-webserver"),
                Pending("connection", "./connection.mjs", "webStartup")),
            Bin,
            _ => { }));

        Assert.Equal(
            string.Join(
                '\n',
                $"{Bin}: startup failed: 3 required plugins did not activate",
                "",
                "Failed plugins (1):",
                "  webserver (required)",
                "    Package: @deepseek-ai/dsh-host-webserver",
                "    InvalidOperationException: listen EADDRINUSE: address already in use 127.0.0.1:3080",
                "",
                "Plugins waiting for services (3):",
                "  Plugin                  Missing services",
                "  web-runtime (required)  webServer",
                "  connection (required)   webStartup",
                "  unknown                 unknown"),
            WithoutFrames(thrown.Message));
    }

    // ---------------------------------------------------------------- 11

    [Fact]
    public async Task RejectsARequiredEntryPendingOnAnInjectedService()
    {
        var thrown = await Assert.ThrowsAsync<StartupError>(() => StartupAudit.AuditAsync(
            new FakeAuditSource(Pending("headless-runner", "@deepseek-ai/dsh-headless", "headlessStartup")),
            Bin,
            _ => { }));

        Assert.Contains("headless-runner (required)  headlessStartup", thrown.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- 12

    [Fact]
    public async Task TreatsADisposedFiberAsInactive()
    {
        // 销毁过的 fiber 还挂在行上：上游把它与"根本没有 fiber"分开处置——
        // 有 fiber 时那句是 `fiber state 4`，没有时才是 `failed to import`。
        var importError = new InvalidOperationException("module vanished");
        var warn = new List<string>();

        await StartupAudit.AuditAsync(
            new FakeAuditSource(
                new FakeAuditEntry { Id = "gone", Module = "./gone.mjs", State = 4, ImportFailure = importError },
                new FakeAuditEntry { Id = "later", Module = "./later.mjs", State = 4 }),
            Bin,
            warn.Add);

        Assert.Equal(
            string.Join(
                '\n',
                $"{Bin}: warning: 2 entries did not activate",
                "gone (./gone.mjs): failed to import: InvalidOperationException: module vanished",
                "later (./later.mjs): fiber state 4",
                ""),
            WithoutFrames(Assert.Single(warn)));
    }

    [Fact]
    public async Task SkipsTheImportProbeWhenTheCallerAsksItTo()
    {
        // `importNow: false`：不重新解析，于是那一行只报 `failed to import`，不带任何错误。
        var warn = new List<string>();
        await StartupAudit.AuditAsync(
            new FakeAuditSource(new FakeAuditEntry { Id = "gone", Module = "./gone.mjs" }),
            Bin,
            warn.Add);

        Assert.Equal($"{Bin}: warning: 1 entry did not activate\ngone (./gone.mjs): failed to import\n", Assert.Single(warn));

        // 同一棵树，换 `InactiveAsync` 直接看（唯一能看到 `importNow` 的入口）：
        var skipped = await StartupAudit.InactiveAsync(
            new FakeAuditSource(new FakeAuditEntry
            {
                Id = "gone",
                Module = "./gone.mjs",
                ImportFailure = new InvalidOperationException("boom"),
            }),
            importNow: false);

        Assert.Null(Assert.Single(skipped).Outcome.Phase);
        Assert.Equal("failed to import", Assert.Single(skipped).Outcome.Error);
    }

    [Fact]
    public async Task RejectsTheBootstrapIncludeEvenWhenItsIdIsNotInTheGlobalList()
    {
        // 承载根配置的那个 Include 不在八条 id 里，但它**必须**起来：
        // 根配置读不出来是致命错误，不能算"一个可选插件没起来"。
        var bootstrap = new FakeAuditEntry { Id = "cordis:include", Module = "./cordis.yml", State = 3 };
        bootstrap.Failure = new InvalidOperationException("root config unreadable");

        var thrown = await Assert.ThrowsAsync<StartupError>(() => StartupAudit.AuditAsync(
            new FakeAuditSource(bootstrap),
            Bin,
            _ => { },
            bootstrapInclude: bootstrap));

        Assert.Contains("  cordis:include (required)\n    Package: ./cordis.yml", WithoutFrames(thrown.Message), StringComparison.Ordinal);

        // 不给它当 bootstrapInclude 时，同一个失败只是一条告警——**这是那条接缝唯一的判据**。
        var warn = new List<string>();
        await StartupAudit.AuditAsync(
            new FakeAuditSource(new FakeAuditEntry
            {
                Id = "cordis:include",
                Module = "./cordis.yml",
                State = 3,
                Failure = new InvalidOperationException("root config unreadable"),
            }),
            Bin,
            warn.Add);
        Assert.Single(warn);
    }

    // ------------------------------------------- 渲染规则（自有判据，字面量）

    [Fact]
    public void DescribeWithoutAStackKeepsOnlyTheMessage()
    {
        // 没抛过、也没穿过 await 的异常没有栈：上游的 `stack ?? message` 在这一支只剩消息。
        Assert.Equal("boom", ActivationText.Describe(new InvalidOperationException("boom")));
    }

    [Fact]
    public void DescribeWithStacksFalseUsesTheHeadOnly()
    {
        // 上游 `String(value)`；C# 的对应物是 `类型名: 消息`（重载那条走这一支）。
        Assert.Equal(
            "InvalidOperationException: boom",
            ActivationText.Describe(new InvalidOperationException("boom"), stacks: false));
    }

    [Fact]
    public void DescribePrefixedWithTheTypeNameOnceAnErrorCarriesAStack()
    {
        var thrown = Record(new InvalidOperationException("boom"));

        // 有栈的那一路：`类型名: 消息` ＋ 换行 ＋ 栈（换行归一成 \n）。前缀是契约，栈本身是输入。
        Assert.Equal(
            $"InvalidOperationException: boom\n{thrown.StackTrace!.Replace("\r\n", "\n", StringComparison.Ordinal)}",
            ActivationText.Describe(thrown));
    }

    [Fact]
    public void DescribeRendersANonExceptionValueWithoutQuotes()
    {
        // `String(value)` 不加引号，而 FailLoudDiagnostic（util.inspect）给字符串加单引号——
        // 两个渲染器对同一份输入输出不同，两个都是照上游抄的。
        Assert.Equal("42", ActivationText.Describe(42));
        Assert.Equal("plain cause", ActivationText.Describe("plain cause"));
        Assert.Equal("null", ActivationText.Describe(null));
        Assert.Equal("true", ActivationText.Describe(true));
        Assert.Equal("false", ActivationText.Describe(false));
    }

    [Fact]
    public void ReloadTextDropsTheStack()
    {
        var thrown = Record(new InvalidOperationException("boom"));
        var failure = new InactiveEntry(
            new FakeAuditEntry { Id = "a", Module = "./a.mjs" },
            StartupOutcome.Failed(thrown));

        var text = ActivationText.Reload(failure);
        Assert.Equal("a (./a.mjs): InvalidOperationException: boom", text);
        Assert.DoesNotContain("at ", text, StringComparison.Ordinal);
    }

    [Fact]
    public void PendingListsServicesAndSaysUnknownWhenThereAreNone()
    {
        var entry = new FakeAuditEntry { Id = "a", Module = "./a.mjs" };
        Assert.Equal(
            "a (./a.mjs): pending (waiting for service: only)",
            ActivationText.Inactive(entry, StartupOutcome.Pending(["only"])));
        Assert.Equal(
            "a (./a.mjs): pending (waiting for services: one, two)",
            ActivationText.Inactive(entry, StartupOutcome.Pending(["one", "two"])));
        Assert.Equal(
            "a (./a.mjs): pending (waiting for services: unknown)",
            ActivationText.Inactive(entry, StartupOutcome.Pending([])));
    }

    [Fact]
    public void AggregatesItsOwnMessageInsteadOfAppendingTheMembers()
    {
        // BCL 的带消息构造会把每个内层消息括号追加进 Message；这一层不许让它污染诊断。
        var leaf = new InvalidOperationException("leaf failure");
        Assert.Equal(
            "activation failed (leaf failure) (leaf failure)",
            new AggregateException("activation failed", leaf, leaf).Message);
        Assert.Equal("activation failed", new ActivationAggregateException("activation failed", [leaf, leaf]).Message);
    }

    /// <summary>剥掉栈帧：只留消息行，比对才不被运行时噪音与临时路径带走。</summary>
    private static string WithoutFrames(string text) =>
        string.Join(
            '\n',
            text.Split('\n').Where(line =>
            {
                var trimmed = line.Trim();
                return !trimmed.StartsWith("at ", StringComparison.Ordinal)
                    && !trimmed.StartsWith("--- End of ", StringComparison.Ordinal);
            }));

    /// <summary>抓一个真的抛过、因而带栈的异常，同时不改写栈。</summary>
    private static Exception Record(Exception exception)
    {
        try
        {
            throw exception;
        }
        catch (Exception caught)
        {
            return caught;
        }
    }

    private static int Count(string haystack, string needle)
    {
        var count = 0;
        for (var at = haystack.IndexOf(needle, StringComparison.Ordinal); at >= 0;
             at = haystack.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
