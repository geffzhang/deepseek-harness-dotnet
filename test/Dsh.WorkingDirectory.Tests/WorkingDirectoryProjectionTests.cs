namespace Dsh.WorkingDirectory.Tests;

using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Projection;

/// <summary>
/// <c>workingDirectory</c> 投影半边的六格观察点。
/// </summary>
/// <remarks>
/// <para>
/// <b>期望值全部硬编码，不引用生产常量。</b> 上游字面量写成什么样就抄什么样
/// （<c>index.ts:86-88</c> 的 <c>init/apply/wire</c>、<c>:122-124</c> 的 <c>get</c>、
/// <c>:78</c> 的拒绝文案）。引用 <c>WorkingDirectoryService.RelativeDefaultMessage</c>
/// 这类常量会把"常量拼错了"从红单变成绿单（§403 沉淀⑤）。
/// </para>
/// <para>
/// <b>每条否定档都配一条成功档正对照。</b> 只判"键不在／值是 null／没抛"时，
/// "整个插件没装载"也全绿；所以每条都同时钉住另一档确实给出了期望值。
/// </para>
/// </remarks>
public sealed class WorkingDirectoryProjectionTests
{
    [Fact]
    public async Task HeaderInitializesTheWireViewWhileGetSuppliesTheDeploymentFallback()
    {
        var stack = await Harness.MountAsync("/deployment/fallback");
        var withOrigin = stack.Create("sess-with-origin", "/origin/project");
        var withoutOrigin = stack.Create("sess-without-origin");

        // 上游 :70 的两档：`snapshot(withoutOrigin).values.workingDirectory` 是 null,
        // `snapshot(f.agent.session).values.workingDirectory` 是会话头里的 cwd。
        Assert.Equal("/origin/project", stack.Wire(withOrigin));
        Assert.Null(stack.Wire(withoutOrigin));

        // 上游 :122-124：`get` 才把部署默认叠上去。单元状态没被部署默认污染，
        // 这两行方向相反就是这一格的牙齿。
        Assert.Equal("/origin/project", stack.Service.Get(withOrigin));
        Assert.Equal("/deployment/fallback", stack.Service.Get(withoutOrigin));

        // 会话头是**原始**项目目录，两条路都不改写它。
        Assert.Equal("/origin/project", withOrigin.Header.Cwd);
        Assert.Null(withoutOrigin.Header.Cwd);
    }

    [Fact]
    public async Task ReplayRestoresTheLastCommittedDirectoryWithoutRewritingTheHeader()
    {
        var stack = await Harness.MountAsync("/deployment/fallback");
        var live = stack.Create("sess-live", "/origin/project");

        // 成功档正对照：变更前是会话头那个值，不是部署默认。
        Assert.Equal("/origin/project", stack.Service.Get(live));

        // 先提交一条无关事件，让"截掉变更事件"的正对照仍是一段非空、序号连续的前缀。
        _ = live.Append(new UnknownSessionEvent("vendor/custom-event", "before"));
        _ = live.Append(new WorkingDirectoryChangeEvent("/origin/project/child"));
        Assert.Equal("/origin/project/child", stack.Service.Get(live));

        // 上游 :64-67 与 :78-83：用已提交事件的快照另起一个会话（"没有 Agent"），
        // 重放出来的状态必须是最后那条耐久变更，头里仍是原始项目目录。
        var seed = live.SnapshotEvents();
        Assert.Equal(2, seed.Count);
        var restored = stack.Replay("sess-restored", seed, "/origin/project");

        Assert.Equal("/origin/project/child", stack.Service.Get(restored));
        Assert.Equal("/origin/project/child", stack.Wire(restored));
        Assert.Equal("/origin/project", restored.Header.Cwd);

        // 反向正对照：同一段日志截到变更事件之前，重放就回到会话头。
        var prefix = seed.Take(1).ToList();
        var untouched = stack.Replay("sess-prefix", prefix, "/origin/project");
        Assert.Equal("/origin/project", stack.Service.Get(untouched));
        Assert.Equal("/origin/project", stack.Wire(untouched));
    }

    [Fact]
    public async Task OnlyACommittedDirectoryChangeMovesTheWireView()
    {
        var stack = await Harness.MountAsync("/deployment/fallback");
        var session = stack.Create("sess-live-wire", "/origin/project");

        var seen = new List<string>();
        _ = stack.Projections.OnChanged((_, key, value, seq) =>
            seen.Add(key + ":" + (value is null ? "<null>" : Harness.Text(value)) + ":" + seq.Value));

        Assert.Equal("/origin/project", stack.Wire(session));

        _ = session.Append(new WorkingDirectoryChangeEvent("/origin/project/child"));

        Assert.Equal("/origin/project/child", stack.Service.Get(session));
        Assert.Equal("/origin/project/child", stack.Wire(session));
        Assert.Equal("/origin/project", session.Header.Cwd);
        Assert.Equal(["workingDirectory:/origin/project/child:0"], seen);

        // 不关心的事件必须返回**同一个状态引用**：多造一份 JsonValue 会让每个无关事件
        // 都凭空广播一条 workingDirectory 变更通知（ProjectionUnit 契约）。
        _ = session.Append(new UnknownSessionEvent("vendor/custom-event", "unrelated"));

        Assert.Equal("/origin/project/child", stack.Service.Get(session));
        Assert.Equal("/origin/project/child", stack.Wire(session));
        Assert.Equal(["workingDirectory:/origin/project/child:0"], seen);
    }

    [Fact]
    public async Task RejectsARelativeOrNonStringDeploymentDefaultAtLoad()
    {
        var relative = await Harness.BareAsync();
        var relativeError = await Assert.ThrowsAsync<InvalidOperationException>(
            () => relative.Ctx.Plugin(
                WorkingDirectoryService.Plugin,
                Harness.ConfigOf("relative/project")).AwaitAsync());
        Assert.Equal("working-directory: defaultDirectory must be absolute", relativeError.Message);

        // 装载失败不能留下半装的服务，也不能把单元偷偷注册进注册表。
        Assert.Null(relative.Ctx.Get<WorkingDirectoryService>(
            WorkingDirectoryService.ServiceName, strict: false));
        var session = Assert.IsType<SessionStore>(
            relative.Ctx.Get<SessionStore>(SessionStore.ServiceName)).Create(id: new SessionId("sess-after-bad-load"));
        Assert.False(relative.Projections.Snapshot(session).Values.ContainsKey("workingDirectory"));

        // 显式 null 不是"键缺席"：上游 Config 是 z.string()，不是 z.string().optional() 加 nullable。
        var nonString = await Harness.BareAsync();
        var nonStringError = await Assert.ThrowsAsync<InvalidOperationException>(
            () => nonString.Ctx.Plugin(
                WorkingDirectoryService.Plugin,
                Harness.ConfigOf(null)).AwaitAsync());
        Assert.Equal("working-directory: defaultDirectory must be a string", nonStringError.Message);

        // 成功档正对照：合法的绝对默认既装载成功、也真的注册了那个键。
        var good = await Harness.MountAsync("/deployment/fallback");
        Assert.Equal("/deployment/fallback", good.Service.DefaultDirectory);
        Assert.Null(good.Wire(good.Create("sess-after-good-load")));
        Assert.True(good.Projections.Snapshot(good.Create("sess-second")).Values.ContainsKey("workingDirectory"));
    }

    [Fact]
    public async Task DisposingThePluginRemovesTheWireKeyAndTheService()
    {
        var stack = await Harness.MountAsync("/deployment/fallback");
        var session = stack.Create("sess-hmr", "/origin/project");

        // 在场档：`caller: ctx` 那次注册与 Provide 都活着。
        Assert.NotNull(stack.Ctx.Get<WorkingDirectoryService>(
            WorkingDirectoryService.ServiceName, strict: false));
        Assert.Equal("/origin/project", stack.Wire(session));
        Assert.Equal("/origin/project", stack.Service.Get(session));

        await stack.Fiber.DisposeAsync();

        // 卸载档：服务撤掉、wire 键从快照里消失（客户端读到"这个能力不存在"），
        // 直接握着旧引用去 get 也只落回部署默认（上游 stateOf → undefined → defaultDirectory）。
        Assert.Null(stack.Ctx.Get<WorkingDirectoryService>(
            WorkingDirectoryService.ServiceName, strict: false));
        Assert.False(stack.Projections.Snapshot(session).Values.ContainsKey("workingDirectory"));
        Assert.Equal("/deployment/fallback", stack.Service.Get(session));
    }

    [Fact]
    public async Task PersistedRowsMustBeAbsoluteBeforeTheyBecomeWireValues()
    {
        var stack = await Harness.MountAsync("/deployment/fallback");

        // 磁盘上写坏的三档：相对路径、空串、非字符串。ViewCheckpoint 必须跳过它们，
        // 而不是把相对目录当成"客户端视图"发出去。
        Assert.False(View(stack, JsonValue.Create("relative/row")).ContainsKey("workingDirectory"));
        Assert.False(View(stack, JsonValue.Create("")).ContainsKey("workingDirectory"));
        Assert.False(View(stack, JsonValue.Create(7)).ContainsKey("workingDirectory"));

        // 成功档正对照：同一条通道上的合法绝对行逐字出现在视图里；null 行是合法的"没记录"。
        Assert.Equal("/persisted/absolute", Harness.Text(View(stack, JsonValue.Create("/persisted/absolute"))));
        var empty = View(stack, null);
        Assert.True(empty.ContainsKey("workingDirectory"));
        Assert.Null(Harness.Text(empty));
    }

    /// <summary>把一行伪造的检查点喂给生产入口 <c>ViewCheckpoint</c>。</summary>
    /// <param name="stack">装好的服务。</param>
    /// <param name="value">行里的状态值。</param>
    /// <returns>这一行能不能成为客户端视图。</returns>
    private static IReadOnlyDictionary<string, JsonNode?> View(
        Harness.Stack stack,
        JsonNode? value)
    {
        var checkpoint = new ProjectionCheckpoint(
            new Dictionary<string, ProjectionCheckpointRow>(StringComparer.Ordinal)
            {
                // 版本号写死 1：换版本时"行老了"会走另一条跳过路径，就不是在判形状了。
                ["workingDirectory"] = new ProjectionCheckpointRow(1, -1, value),
            });

        return stack.Projections.ViewCheckpoint(checkpoint);
    }
}
