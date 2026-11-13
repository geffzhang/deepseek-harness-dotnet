namespace Dsh.WorkingDirectory.Tests;

using System.Text.Json;
using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>
/// 装配夹具：上游 <c>fixture(config)</c> 的等价物，但**不启 agent loop**。
/// </summary>
/// <remarks>
/// <b>三个插件的装载顺序是判据的一部分。</b> <c>SessionStore</c> 先提供 <c>sessions</c>，
/// <c>SessionProjectionRegistry</c> 再在 <c>ctx</c> 上挂 <c>session/created</c> 与
/// <c>session/event</c> 两条监听，最后 <c>WorkingDirectoryService</c> 注册单元。
/// 少了中间那格，<c>SessionStore.Create</c> 的真重放与活驱动都走不到；
/// 少了最后一格，<c>workingDirectory</c> 这个键根本不在快照里。
/// </remarks>
internal static class Harness
{
    /// <summary>部署级后备根（上游 <c>defaultDirectory</c> 显式档）。</summary>
    public const string Fallback = "/deployment/fallback";

    /// <summary>会话头里记着的原始项目目录。</summary>
    public const string Origin = "/origin/project";

    /// <summary>一条耐久变更的目标目录。</summary>
    public const string Moved = "/origin/project/child";

    /// <summary>投影键，写死而不是引用生产常量（§403 沉淀⑤）。</summary>
    public const string WireKey = "workingDirectory";

    /// <summary>装好的一套服务。</summary>
    /// <param name="Ctx">挂载上下文。</param>
    /// <param name="Store">会话存储（真重放／真事件驱动的入口）。</param>
    /// <param name="Projections">投影注册表。</param>
    /// <param name="Service">工作目录服务。</param>
    /// <param name="Fiber">服务插件自己的 fiber（卸载判据用）。</param>
    public sealed record Stack(
        Context Ctx,
        SessionStore Store,
        SessionProjectionRegistry Projections,
        WorkingDirectoryService Service,
        Fiber Fiber)
    {
        /// <summary>造一个空会话；<paramref name="cwd"/> 非空时写进会话头。</summary>
        /// <param name="rawId">会话 id。</param>
        /// <param name="cwd">可选的原始项目目录。</param>
        /// <returns>已经公告进存储的会话。</returns>
        public Session Create(string rawId, string? cwd = null) =>
            Store.Create(
                id: new SessionId(rawId),
                options: cwd is null
                    ? null
                    : new CreateSessionOptions
                    {
                        Meta = new SessionCreationMeta { Cwd = cwd },
                    });

        /// <summary>用一段已有日志重放出一个新会话（上游 <c>ctx.sessions.create(..., { seed })</c>）。</summary>
        /// <param name="rawId">新会话 id。</param>
        /// <param name="seed">已提交的事件快照。</param>
        /// <param name="cwd">新会话头里的原始项目目录；<see langword="null"/> 表示没有。</param>
        /// <returns>重放出来的会话。</returns>
        public Session Replay(string rawId, IReadOnlyList<SessionEvent> seed, string? cwd = null) =>
            Store.Create(
                id: new SessionId(rawId),
                options: new CreateSessionOptions
                {
                    Seed = seed,
                    Meta = new SessionCreationMeta { Cwd = cwd },
                });

        /// <summary>读一次一致切口里 <c>workingDirectory</c> 的值文本。</summary>
        /// <param name="session">会话。</param>
        /// <returns>目录文本；值是 <c>null</c> 时返回 <see langword="null"/>。</returns>
        public string? Wire(Session session) => Text(Projections.Snapshot(session).Values);
    }

    /// <summary>挂三个插件并取回服务（上游 <c>await fixture(config)</c>）。</summary>
    /// <param name="defaultDirectory">部署后备目录；<see langword="null"/> 表示**不写这一项**。</param>
    /// <returns>装好的一套服务。</returns>
    public static async Task<Stack> MountAsync(string? defaultDirectory = Fallback)
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();

        var fiber = await ctx.Plugin(
            WorkingDirectoryService.Plugin,
            defaultDirectory is null ? NoConfig() : ConfigOf(defaultDirectory)).AwaitAsync();

        return new Stack(
            ctx,
            Assert.IsType<SessionStore>(ctx.Get<SessionStore>(SessionStore.ServiceName)),
            Assert.IsType<SessionProjectionRegistry>(
                ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)),
            Assert.IsType<WorkingDirectoryService>(
                ctx.Get<WorkingDirectoryService>(WorkingDirectoryService.ServiceName)),
            fiber);
    }

    /// <summary>只挂存储与投影注册表，**不**装工作目录插件。</summary>
    /// <returns>上下文与注册表。</returns>
    public static async Task<(Context Ctx, SessionProjectionRegistry Projections)> BareAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        return (ctx, Assert.IsType<SessionProjectionRegistry>(
            ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)));
    }

    /// <summary>写出来的配置字典。</summary>
    /// <param name="value">这一项的值（可以是非字符串，用来造拒绝档）。</param>
    /// <returns>配置。</returns>
    public static Dictionary<string, object?> ConfigOf(object? value) =>
        new(StringComparer.Ordinal)
        {
            [WorkingDirectoryService.DefaultDirectoryKey] = value,
        };

    /// <summary>一个键都不写的配置字典。</summary>
    /// <returns>配置。</returns>
    public static Dictionary<string, object?> NoConfig() => new(StringComparer.Ordinal);

    /// <summary>取一份视图字典里那个键的字符串值；键不存在时判据直接红。</summary>
    /// <param name="values">视图字典。</param>
    /// <returns>目录文本；值是 <c>null</c> 时返回 <see langword="null"/>。</returns>
    public static string? Text(IReadOnlyDictionary<string, JsonNode?> values)
    {
        Assert.True(values.TryGetValue(WireKey, out var node), "wire view is missing the workingDirectory key");
        return node is null ? null : Text(node);
    }

    /// <summary>把一个 JSON 节点读成字符串；形状不对时判据直接红。</summary>
    /// <param name="node">节点。</param>
    /// <returns>字符串。</returns>
    public static string Text(JsonNode? node)
    {
        Assert.NotNull(node);
        Assert.Equal(JsonValueKind.String, node!.GetValueKind());
        return node.GetValue<string>();
    }
}
