# N016 Subagent External Provider 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [x]`) syntax for tracking.

**Goal:** 在锁定上游语义下，为本地 subagent runtime 增加可注册 external provider，并使 external activation 进入完整的结果、取消、通知、wait 和 drain 生命周期。

**Architecture:** 新增独立的 provider contract 与 provider registry，不扩展现有 `ISubagentRuntime` 必需成员。把本地 Agent handle 和 external run 作为不同 execution resource 纳入同一份 lifecycle ancestry/materialization/settlement 状态；external run 不伪造 `IAgent` 或 `Session`。provider 成功返回后由 runtime 接管精确 run 的生命周期，并按 parent/caller delivery 执行对应的 durable catalog 与 settlement notice。

**Tech Stack:** C# / .NET 11.0、`Dsh.AgentLoop`、`Dsh.Cordis`、xUnit v3、现有 Session event/projection 类型。

## Global Constraints

- 行为源：`deepseek-harness` commit `687f282e8625c6b8d11ff58211a90524be2e4317`。
- 目标框架：`.NET 11.0`。
- 采用 TypeScript → C# 的行为等价重写，并持续与锁定上游同步。
- 不得为 external run 合成 `IAgent` 或 `Session`。
- 保持现有 `ISubagentRuntime` 接口不变；新增公开 API 必须是 additive，并在发布前审查公共 API 兼容性。
- N016 在本切片后仍为 `gap`；本地 `failureAt` 保持独立登记在 N036。
- 不实现具体 ACP、子进程 provider、消息投递 API 或 catalog 查询 API。
- 所有实施计划与差异说明使用中文；`02-differences.md` 的渲染区域只能通过 `porting/scripts/diff_register.py` 更新。

---

## 文件与边界

- `src/Dsh.AgentLoop/SubagentProvider.cs`：新增 provider、能力、start request、external run、delivery 和 provider registry；只定义 seam，不包含 provider 实现。
- `src/Dsh.AgentLoop/SubagentRuntime.cs`：接入 provider 注册与 external start；复用 `SubagentActivation` receipt；按资源类型分派自然结算、取消和精确 dispose。
- `src/Dsh.AgentLoop/SubagentLifecycle.cs`：把 parent lineage、materialization、resident 与 settlement 状态扩展为同时追踪本地和 external activation；保持单一权威状态和版本化唤醒。
- `src/Dsh.AgentLoop/SubagentWaiter.cs`：wait snapshot 同时观察在世本地 descendants 与 external runs，并保留 parked-only 子代理语义。
- `src/Dsh.AgentLoop/SubagentSettlementMessage.cs`：复用既有结果到 parent notice 的投影；仅在测试揭示上游差异且确有需要时修改。
- `src/Dsh.AgentLoop/SubagentLifecycleEvents.cs`：新增配对的 start/end payload 和受控生命周期事件发布器，避免在 provider/runtime 中复制事件分发细节。
- `src/Dsh.AgentLoop/SubagentCatalog.cs`：新增 external catalog v2 事件构造器；直接使用父 Session 的现有 append 入口。
- `test/Dsh.AgentLoop.Tests/SubagentProviderTests.cs`：provider 注册、能力、并发与请求投影判据。
- `test/Dsh.AgentLoop.Tests/SubagentExternalActivationTests.cs`：fake provider/run 及 external activation 的结果、取消、通知和清理判据。
- `test/Dsh.AgentLoop.Tests/SubagentLifecycleTests.cs`、`SubagentWaiterTests.cs`：扩展 external resident、wait/drain、parent detach 与 sibling isolation 判据。
- `porting/differences.jsonl`：修订 N016 当前状态叙述并保持 `gap`；经登记脚本生成 `porting/02-differences.md`。
- `porting/05-roadmap.md`：新增本切片记录，注明实现、定向测试数字、已知差异和仍未移植的上游方法。

## 实施任务

### Task 1：建立 provider 契约和 effect-scoped 注册

**Files:**
- Create: `src/Dsh.AgentLoop/SubagentProvider.cs`
- Modify: `src/Dsh.AgentLoop/SubagentRuntime.cs`
- Test: `test/Dsh.AgentLoop.Tests/SubagentProviderTests.cs`

**Interfaces:**
- Produces: `ISubagentProvider`、`SubagentCapabilities`、`SubagentStartRequest`、`ResolvedSubagentStartRequest`、`SubagentRun`、`ISubagentProviderRuntime` 和由 `SubagentRuntime` 持有的内部 `SubagentProviderRegistry`。
- `ISubagentProvider` 提供 `string Name`、`SubagentCapabilities Capabilities`、`bool InheritsParentContext` 和 `Task<SubagentRun> StartAsync(ResolvedSubagentStartRequest request)`。
- `SubagentCapabilities` 定义三个默认 `false` 的选项：`SupportsAgentOptions`、`SupportsOutputSchema`、`SupportsDepthLimit`；请求携带相应非空选项时，provider 未声明支持则在 start 前拒绝。Prompt、cwd 和 label 属于基础 start contract，不使用 capability 绕过。
- `SubagentRun` 提供 `SessionId Id`、`Task<SubagentResult> Result` 和 `ValueTask DisposeAsync()`。
- `SubagentStartRequest` 至少携带精确 `IAgent Parent`、`IReadOnlyList<ContentBlock> Prompt`、可选 `Cwd`、`Label`、`AgentOptions`、`JsonObject OutputSchema`、`MaxDepth` 与 delivery；resolved request 将 `Cwd` 收窄为必填绝对路径。
- `ISubagentProviderRuntime` 增加 `IEffectHandle RegisterProvider(ISubagentProvider provider)` 与 `Task<SubagentActivation> StartExternalAsync(...)`；`SubagentRuntime` 继续通过既有 `subagents/runtime` Context service 提供。内部 registry 由该 runtime 独占并按名称查找。注册以 context effect 生命周期管理；注销只阻止未来启动，不撤销已接受 run。

- [x] **Step 1：先写注册与能力边界判据**

在 `SubagentProviderTests.cs` 添加这些 xUnit 判据：

```csharp
[Fact]
public async Task DuplicateProviderNameFailsWithoutReplacingTheFirstProvider()
{
    var ctx = new Context();
    var runtime = new SubagentRuntime(ctx);
    var first = new FakeSubagentProvider("remote");
    var second = new FakeSubagentProvider("remote");
    var registration = runtime.RegisterProvider(first);

    Assert.Throws<InvalidOperationException>(() => runtime.RegisterProvider(second));
    Assert.Same(first, runtime.FindProvider("remote"));
    await registration.DisposeAsync();
    await ctx.Fiber.DisposeAsync();
}

[Fact]
public async Task DisposingRegistrationPreventsSubsequentProviderLookup()
{
    var ctx = new Context();
    var runtime = new SubagentRuntime(ctx);
    var provider = new FakeSubagentProvider("remote");
    var registration = runtime.RegisterProvider(provider);

    Assert.Same(provider, runtime.FindProvider("remote"));
    await registration.DisposeAsync();
    Assert.Null(runtime.FindProvider("remote"));
    Assert.Equal(0, provider.StartCount);
    await ctx.Fiber.DisposeAsync();
}
```

`FakeSubagentProvider` 先作为测试内最小实现，只实现接口要求的属性与抛错的 `StartAsync`，并记录 `StartCount`；它不得引入生产代码依赖。测试通过内部只读查找验证 registry 状态，生产调用方只依赖 `ISubagentProviderRuntime`。

- [x] **Step 2：运行新测试确认缺少类型/注册行为**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentProviderTests"`

Expected: FAIL，因为 provider contract 和 registry 尚未实现；不要为了获得红灯而制造无关编译错误。

- [x] **Step 3：实现契约和 effect-scoped registry**

在新文件中定义上列接口/记录，并实现由 `SubagentRuntime` 持有的内部 `SubagentProviderRegistry`：provider runtime 使用现有 `subagents/runtime` Context service，不另行注册第二个 service。注册时校验 provider/name 非空并拒绝重复 key；通过绑定 Context 的 `Context.Effect` 返回精确注册 disposer；注销只在字典仍指向同一 provider 时移除，防止旧 disposer 删除后续注册。Capabilities 是一次 start 的准入约束，在 Task 3 按请求校验，不能因 provider 注册本身提供某项 capability 就默认为其他能力可用。

新增公开接口的精确成员：

```csharp
public interface ISubagentProviderRuntime
{
    IEffectHandle RegisterProvider(ISubagentProvider provider);

    Task<SubagentActivation> StartExternalAsync(
        Context ownerCtx,
        string providerName,
        SubagentStartRequest request,
        SubagentDelivery delivery,
        CancellationToken cancellationToken);
}
```

内部 registry 的 effect/disposer 实现遵循 `Context.Effect`/`Effect.Disposer` 现有约定；不得另建 provider service 或改变 Cordis effect 生命周期。公共 API 变更按 additive API surface 审查，不能给现有 `ISubagentRuntime` 增加 required member。

- [x] **Step 4：运行注册判据**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentProviderTests"`

Expected: 新增 provider 注册判据通过，`0` failed。

- [x] **Step 5：运行既有注册表/生命周期判据**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~AgentRegistryTests|FullyQualifiedName~SubagentLifecycleTests"`

Expected: 既有 AgentRegistry 与 lifecycle 判据通过。

### Task 2：将 external activation 纳入共享 lifecycle

**Files:**
- Modify: `src/Dsh.AgentLoop/SubagentLifecycle.cs`
- Modify: `src/Dsh.AgentLoop/AgentRegistry.cs`
- Modify: `test/Dsh.AgentLoop.Tests/SubagentLifecycleTests.cs`

**Interfaces:**
- Consumes: `SessionId`、精确 live `IAgent` parent 和 Task-based external run identity。
- Produces: `AgentRegistry.PublishExternal(SessionId childId, IAgent parent)` 返回的 `ExternalResident` lease，以及 `CaptureDescendants(IAgent parent)` 中的 `ExternalDescendants`。
- external startup 复用现有 `BeginMaterialization(IAgent? parent)`；Snapshot 中本地 child 仍用 `IAgent`，external child 以独立 resident record 表达；不将 external identity 转为 `IAgent`。

- [x] **Step 1：添加 lifecycle 的 external red 判据**

在 `SubagentLifecycleTests.cs` 增加判据：发布 external resident 后，parent snapshot 包含该 identity；释放 resident lease 后 snapshot 不再包含；同一 ID 的重复发布显式失败且不覆盖首个 resident。

```csharp
[Fact]
public async Task ExternalResidentIsVisibleUntilItsLeaseIsReleased()
{
    var ctx = new Context();
    var registry = new AgentRegistry(ctx);
    var parent = new TestAgent("parent");
    var detachParent = registry.Enter(parent, owner: null);
    var lifecycle = registry.SubagentLifecycle;
    var resident = registry.PublishExternal(new SessionId("remote-child"), parent);

    try
    {
        Assert.Contains(
            lifecycle.CaptureDescendants(parent).ExternalDescendants,
            item => item.Id == new SessionId("remote-child"));
        Assert.Throws<InvalidOperationException>(
            () => registry.PublishExternal(new SessionId("remote-child"), parent));
        resident.Dispose();
        Assert.Empty(lifecycle.CaptureDescendants(parent).ExternalDescendants);
    }
    finally
    {
        detachParent();
        await ctx.Fiber.DisposeAsync();
    }
}
```

重复发布判据在首个 resident 仍存活时执行；该测试使用实际 `SubagentLifecycle`/`AgentRegistry`，禁止通过测试伪造 external run 为 Agent。

- [x] **Step 2：运行 lifecycle 新判据确认失败**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentLifecycleTests"`

Expected: FAIL，因 lifecycle 尚无 external materialization/resident 状态。

- [x] **Step 3：以 identity-based records 扩展单一状态源**

在 `AgentRegistry.PublishExternal` 中先持有 `_storeGate` 验证 parent exact identity 仍登记、child ID 不与本地 Agent 冲突，再按既有 store→lifecycle 锁序调用 `SubagentLifecycle.PublishExternal`。后者新增以 `SessionId` 为 key 的 external resident 集合，拒绝重复 external ID、捕获 ancestry 并 `Signal()`；返回的 `ExternalResident.Dispose()` 幂等移除 identity、完成 `Settled` signal 并触发 lineage pruning。Snapshot 先取 `AgentRegistry.List()`，再在同一个 version 校验下返回本地 Agents、external residents、pending materializations 与 settlements；不要另建可独立写入的第二套 runtime registry。

对于上游 external run 没有 Agent 的语义，lineage 只存 parent Agent 引用链；external resident 自身以 `SessionId` 独立存在。`PruneAncestry` 必须将仍被 external resident/materialization/settlement 引用的 ancestors 保留至最后一个引用释放。

- [x] **Step 4：运行 lifecycle 与本地 regression 判据**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentLifecycleTests|FullyQualifiedName~SubagentWaiterTests|FullyQualifiedName~SubagentRuntimeTests"`

Expected: 新增 external lifecycle 判据和原有本地 activation/wait 判据全部通过。

### Task 3：接入 provider start 与 external receipt

**Files:**
- Modify: `src/Dsh.AgentLoop/SubagentRuntime.cs`
- Modify: `src/Dsh.AgentLoop/SubagentProvider.cs`
- Create: `test/Dsh.AgentLoop.Tests/SubagentExternalActivationTests.cs`

**Interfaces:**
- Consumes: runtime 内部 `SubagentProviderRegistry.FindProvider(string)`、共享 lifecycle materialization API。
- Produces: `ISubagentProviderRuntime.StartExternalAsync(Context ownerCtx, string providerName, SubagentStartRequest request, SubagentDelivery delivery, CancellationToken cancellationToken)`；返回既有 `SubagentActivation`，其 `ChildId`、`Result`、`DisposeAsync` 对本地和 external resource 都有效。
- 新增 provider-facing `ResolvedSubagentStartRequest` 包含已解析绝对 cwd 和本次启动的 `CancellationToken`。

- [x] **Step 1：用 fake provider 写启动边界测试**

新增 deterministic fake provider，具有 gated start、可记录 resolved request、可独立完成 result、可 gate Dispose。先写以下失败判据：

```csharp
[Fact]
public async Task StartRejectsMissingProviderBeforeCallingAnyProvider()
{
    var (ctx, registry, _) = SubagentWaiterTests.CreateRegistry();
    var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
    var runtime = new SubagentRuntime(ctx);
    var request = new SubagentStartRequest
    {
        Parent = parent.Agent,
        Prompt = [new TextBlock("work")],
        Label = "external work",
    };

    await Assert.ThrowsAsync<InvalidOperationException>(
        () => runtime.StartExternalAsync(ctx, "missing", request, SubagentDelivery.Caller, default));
    await parent.Dispose();
    await ctx.Fiber.DisposeAsync();
}

[Fact]
public async Task PublishedActivationIsDetachedFromCallerCancellation()
{
    var fixture = await ExternalActivationFixture.CreateAsync();
    var activation = await fixture.StartAsync(SubagentDelivery.Caller);

    fixture.CancelCaller();

    Assert.False(fixture.ProviderRun.CancellationToken.IsCancellationRequested);
    Assert.False(activation.Result.IsCompleted);
    fixture.ProviderRun.Complete(new SubagentResult([], SubagentStopReason.Completed));
    await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));
    await activation.DisposeAsync();
    await fixture.DisposeAsync();
}
```

- [x] **Step 2：运行启动判据确认缺少实现**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentExternalActivationTests"`

Expected: FAIL，直到 external runtime API 和 fixture 所依赖的 types 落地。

- [x] **Step 3：接入注册查询、准入、cwd 解析与 provider start**

`SubagentRuntime` 通过构造时的 context provider registry 查询 provider。先校验 exact parent、capabilities、prompt/options，再登记 lifecycle materialization 并启动 provider。使用仓内 `WorkingDirectoryService`/现有 agent directory seam 读取父代理有效目录；相对 cwd 以父 cwd 为基准，绝对 cwd 原样保留。调用 provider 前创建 runtime-owned `CancellationTokenSource`，将其 token 放入 resolved request。

Caller cancellation 与 parent drain 的准入关联持续到 activation 完成发布；provider 返回 run 后、登记 resident/event/catalog 前必须复检两者。只有发布完整成功后才解除 caller cancellation 的关联；此后 caller 取消等待不触发 run cancellation。Activation Dispose、authorized interrupt 和 parent drain 使用 runtime-owned cancellation token。

- [x] **Step 4：验证发布前取消、失败回滚与身份冲突**

添加并运行以下场景：provider 等待启动时 caller cancellation 必须触发 provider token；provider 未完成 partial-resource cleanup 前 start task 不得结束；被取消的启动不得留 resident/catalog/event；provider 返回的 ID 若与 `AgentRegistry.Get(id)` 或其他 resident external run 冲突，必须 dispose 新 run 后显式失败且不扰动已存在 activation。

- [x] **Step 5：确认返回后 receipt 持有精确 run**

新增判据验证两次并发 `DisposeAsync()` 返回同一任务/结果、只调用 provider run Dispose 一次；Result 以 provider 返回值为权威，不读取伪造 Session suffix；Dispose cleanup gate 未放开前 Result 不可见。

验证 provider 返回的 `Diagnostic` UTF-8 编码长度不超过 4096 bytes；超限以 `InvalidDataException` 使 Result 显式失败，不截断、不静默替换。日志只写受控事件/异常类型，不输出 provider 原始 payload、tool input、文件内容、环境值或凭据。

- [x] **Step 6：运行 provider/start 定向集**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentProviderTests|FullyQualifiedName~SubagentExternalActivationTests|FullyQualifiedName~SubagentRuntimeTests"`

Expected: provider 注册、external start 与本地 runtime 判据通过，`0` failed。

### Task 4：加入 external catalog 与配对 lifecycle events

**Files:**
- Create: `src/Dsh.AgentLoop/SubagentCatalog.cs`
- Create: `src/Dsh.AgentLoop/SubagentLifecycleEvents.cs`
- Modify: `src/Dsh.AgentLoop/SubagentRuntime.cs`
- Modify: `test/Dsh.AgentLoop.Tests/SubagentExternalActivationTests.cs`

**Interfaces:**
- Produces: `SubagentCatalog.EstablishExternal(Session parent, SessionId childId, string label, long createdAt)`，追加上游 catalog v2 payload。
- Produces: `SubagentRunInfo` / `SubagentRunEndInfo` 和 `subagent/start`、`subagent/end` 的事件名。
- Event payload 的 `runId`、provider、child ID、`local=false`；end 增加 stop reason 和有值时的最终输出。

- [x] **Step 1：写 parent/caller delivery 的持久副作用判据**

给 fake provider activation 增加以下 assertions：

```csharp
Assert.Single(parent.Session.Events.OfType<UnknownSessionEvent>()
    .Where(e => e.EventType == "subagent/catalog"));
Assert.Equal(2, lifecycleEvents.Count); // start 与 end 各一条
Assert.Equal("subagent/start", lifecycleEvents[0].Name);
Assert.Equal("subagent/end", lifecycleEvents[1].Name);
```

`delivery=caller` 断言 catalog 事件与 parent inbox settlement message 均为零；`delivery=parent` 断言 catalog 仅写一次，完成后 parent inbox 收到一条包含 closing text、structured result 与 diagnostic 的 settlement notice。Wait 时不得用尚未完成的 run 触发 end event。

- [x] **Step 2：运行新增 delivery 判据确认失败**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentExternalActivationTests"`

Expected: 至少一条 delivery 判据失败，明确定位缺少 catalog 或 lifecycle event。

- [x] **Step 3：追加上游 external catalog v2**

用 `Session.Append(new UnknownSessionEvent("subagent/catalog", payload))` 记录 `{ version: 2, childId, childCreatedAt, mode: "external", label? }`。`childCreatedAt` 使用 `TimeProvider.System.GetUtcNow().ToUnixTimeMilliseconds()`，与上游毫秒 epoch 值同形；在同一 activation publication 中只取值一次并复用，不能因 retry 重新生成。

- [x] **Step 4：实现一次性、隔离监听器失败的 lifecycle event 发布**

新增 run ID（UUID 表示）并在 external activation resident publication 时发 start；在结果和资源清理完成后发 end。每条 listener 独立调用；listener 同步 throw 或返回 faulted Task 按上游 containment 记录日志，不得改变 run result、阻止其他 listeners 或破坏 dispose。事件携带 exact parent carrier，使现有 scope filter 可见且不向无关 parent 泄漏。

- [x] **Step 5：实现 parent settlement notice 顺序**

复用 `SubagentSettlementMessage.CreateSettlementMessage`。`delivery=parent` 顺序固定为取得 terminal result → 完成 run cleanup → 持久化/通知 end → 将 settlement notice 投入 parent inbox → 对调用方完成 Result；`delivery=caller` 不执行 catalog 和 parent inbox 副作用。若上游测试证明 end 与 notice 顺序相反，以锁定上游源码/测试为准并同步修订此处断言与 N016 差异说明。

- [x] **Step 6：运行通知和既有消息投影测试**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentExternalActivationTests|FullyQualifiedName~SubagentSettlementMessageTests|FullyQualifiedName~SubagentDescriptorTests"`

Expected: parent/caller delivery、notice shape、catalog payload 和既有 settlement/descriptors 判据全部通过。

### Task 5：完成 external wait、interrupt 与 drain

**Files:**
- Modify: `src/Dsh.AgentLoop/SubagentProvider.cs`
- Modify: `src/Dsh.AgentLoop/SubagentLifecycle.cs`
- Modify: `src/Dsh.AgentLoop/AgentRegistry.cs`
- Modify: `src/Dsh.AgentLoop/SubagentWaiter.cs`
- Modify: `src/Dsh.AgentLoop/SubagentRuntime.cs`
- Modify: `test/Dsh.AgentLoop.Tests/SubagentExternalActivationTests.cs`
- Modify: `test/Dsh.AgentLoop.Tests/SubagentLifecycleTests.cs`
- Modify: `test/Dsh.AgentLoop.Tests/SubagentWaiterTests.cs`

**Interfaces:**
- Produces: `SubagentInterruptAuthority`（user parent ID 或 exact live ancestor Agent）与 `SubagentRuntime.Interrupt(SessionId childId, SubagentInterruptAuthority authority)`。
- `SubagentWaiter.WaitForChildrenAsync(IAgent parent)` 对外签名不变，内部等待 external run settlement+cleanup。
- `AgentRegistry` 现有 parent drain 入口通过 `SubagentLifecycle` 可见的 external residents 执行取消和 join；不得新增彼此独立的 drain registry。

- [x] **Step 1：写 wait 和 cleanup join 判据**

external run Result 尚未完成时启动 `WaitForChildrenAsync(parent)`；断言该任务保持 pending。只完成 run result 但将 provider Dispose gate 保持关闭时，wait 仍 pending；放开 cleanup gate 后 wait 返回 `true`。Parked-only 语义不适用于 external run：已发布 external execution 直到结算/cleanup 都是正在管理的工作。

- [x] **Step 2：写 interrupt 授权与重复调用判据**

断言 direct parent ID 与 exact live ancestor 可 interrupt；错误 parent ID、无关 Agent、stale ancestor 必须拒绝且不 cancel provider token。重复合法 interrupt 不重复触发 cancel/dispose；interrupt 只请求取消，不提前完成 Result 或移除 resident，直到 run 收敛。

- [x] **Step 3：实现 external waiter 与 authorized interrupt**

Wait snapshot 同时等待本地 `WhenIdleAsync` 与 external settlement signals；任一完成/注册变化都重新抓 snapshot。Interrupt 在 lifecycle gate 下确认 child ID、parent ancestry 和 resident identity，随后在 gate 外取消 activation CTS，避免 provider callback 重入锁。

- [x] **Step 4：写 parent drain 与并发启动竞争判据**

启动一个 gated external materialization，随后 drain 对应 parent；release start gate 后必须拒绝发布并 dispose 新 run。已有 external child 必须在 drain 返回前取消并完成 cleanup。第二个无关 parent 的 external run 保持未取消并继续 resident。重复 drain 为幂等。

- [x] **Step 5：实现 subtree drain 和发布前复检**

Drain 先对指定 exact parent 建立 admission cutoff，再取消其 descendants 的 external runtime tokens，等待已 admission 的 materialization 经过发布或 rollback，并 child-first 等待其资源 cleanup。Provider start 之后、catalog/start event 之前再次检查 cutoff 与 exact parent registry identity；失败路径 dispose run、移除临时 resident、释放 hold，且不发事件或写 catalog。

- [x] **Step 6：验证本地与 external descendants 混合时无早退**

同一 parent 下同时创建一个 active 本地 child 与一个 external run：wait 需 join 两者；任一结束都不得让 wait 在另一项 cleanup 前返回。Drain 需等完整子树，包括本地 child 的 owned descendants 与 external run。按另一个 parent drain 时不得触及该混合树。

- [x] **Step 7：运行 lifecycle 集成定向测试**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentExternalActivationTests|FullyQualifiedName~SubagentLifecycleTests|FullyQualifiedName~SubagentWaiterTests|FullyQualifiedName~SubagentRuntimeTests"`

Expected: external/local wait、interrupt、drain、cleanup gate 和所有既有 T25xx/T258x 判据通过，`0` failed。

### Task 6：创建 N037 独立台账记录、roadmap 并完成验收

**Files:**
- Create: `N037` entry in `porting/differences.jsonl`
- Generated: `porting/02-differences.md`（只经登记工具生成）
- Modify: `porting/05-roadmap.md`
- Check: `docs/superpowers/specs/2026-12-04-n016-subagent-external-provider-design.md`

- [x] **Step 1：保持既有 SDK 与本地 failureAt 差异边界**

不改 N016：当前 SDK handler 源码仍有 fail-loud 缺口，不能把它们写成已完成；N036 保持独立且 `resolved`，不重复登记本地 `failureAt`。先通过 `diff_register.py` 确认 N037 不存在，再为本片新增独立 N037 条目，状态为 `gap`，明确已实现的 provider/lifecycle 范围和未移植的上游方法。

- [x] **Step 2：通过登记脚本 render 并检查 N016/N036/N037 边界**

Run: `python porting\scripts\diff_register.py check`

Expected: ledger 条目无硬错误；N016 保留 SDK handler gap；N036 仍为独立 resolved 项目；N037 单独记录 external provider/lifecycle residual gap。

Run: `python porting\scripts\diff_register.py render`

Expected: `porting/02-differences.md` 生成表与 JSONL 一致；不得手改生成表。

- [x] **Step 3：更新 roadmap 记录准确的行为证据**

新增一个中文 § 条目，写明 provider contract/registration、external start/cancel/result/dispose、delivery/catalog/event、wait/drain 的实际落点，列出本次 Release 测试总数/通过数/失败数，以及不在范围内的剩余 gap。N016 的 SDK gap、N036 的本地 failureAt 与 N037 的 external lifecycle gap 各自保持独立。不要将未运行的全量解决方案测试或 ACP 测试写成通过。

- [x] **Step 4：运行所有受影响的 Release 测试**

Run: `dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release`

Expected: `0` failed；报告实际 executed/passed/skipped 数量。

若实现触及 `Dsh.Sdk` integration，则运行：

Run: `dotnet test test\Dsh.Sdk.Tests\Dsh.Sdk.Tests.csproj -c Release`

Expected: `0` failed；报告实际 executed/passed/skipped 数量。

- [x] **Step 5：运行差异账与 whitespace 验证**

Run: `python porting\scripts\diff_register.py check`

Expected: `0` hard errors。

Run: `git diff --check`

Expected: exit code `0`。

- [x] **Step 6：核对最终验收范围**

逐项对照本计划的验收判据：provider registration、capability denial、startup cancellation、published cancellation detachment、ID conflict rollback、catalog/event cardinality、result-vs-cleanup order、parent/caller notice、wait join、interrupt authority、drain cutoff、sibling isolation、mixed local/external descendants。缺证据的判据不得在 roadmap 标成完成。

- [x] **Step 7：提交实施**

只暂存本计划涉及的源码、测试、差异账生成文件与 roadmap；不暂存无关工作区变化。

```powershell
git add -- src\Dsh.AgentLoop test\Dsh.AgentLoop.Tests porting\differences.jsonl porting\02-differences.md porting\05-roadmap.md
git diff --cached --check
git commit -m "feat: add subagent external provider lifecycle" -m "Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```

提交前必须确认上面列出的测试和差异账检查均已在当前工作树实际通过；提交完成后仅检查 `git status --short --branch` 与提交号。

## 规格覆盖自审

- Provider registry、capability、request、run ownership：Task 1、Task 3。
- 共用 lineage/materialization/settlement 与不合成 Agent：Task 2、Task 5。
- Start cancellation、identity collision、exact-once cleanup：Task 3。
- Parent/caller delivery、catalog v2、配对事件、settlement notice：Task 4。
- wait、authorized interrupt、drain、sibling isolation：Task 5。
- Infrastructure/cleanup 失败显式传播与结果不被覆盖：Task 3、Task 4、Task 5。
- N016 gap、N036 独立、中文 roadmap 和量化验收：Task 6。
- 范围界定：不实现具体 provider、prompt/sendMessage 与 catalog 查询；写入 N037 余项。
