# N016 本地子代理 activation 未耐久失败归因实施计划

> **供实施代理使用：** 必须逐项执行本计划，并采用 `superpowers:subagent-driven-development`（推荐）或 `superpowers:executing-plans`。步骤使用复选框跟踪。

**目标：** 让本地 subagent activation 将尚未被 durable `turn/end` 表示的 `agent/error` 归因为 Error，并按上游规则允许它越过 parked inbox 完成自然结算。

**架构：** 在精确 `SubagentActivation` 生命周期内保存 failure offset 与事件订阅；订阅在 initial followup 之前安装，最终 session suffix 捕获后释放。结果捕获读取 tracker 状态，结算观察器在活失败时不再让 inbox 阻止关闭，但仍等待 child Idle 和 live descendants。

**技术栈：** C#、.NET、xUnit v3、现有 `Context.On` / `Context.Emit` 事件总线、Python `porting/scripts/diff_register.py`。

## 全局约束

- 行为基线锁定在 `deepseek-harness` commit `687f282e8625c6b8d11ff58211a90524be2e4317`。
- 不向公开 `SubagentResult` 增加 `failureAt` 字段；它是结算实现细节。
- 失败仍未表示时，即使 inbox 有排队输入，也允许本地 activation 自然结算；没有活失败时，保持现有“排队输入阻止自然结算”的行为。
- 不改变 SDK `session/wait` wire shape、ACP、N008 或 `SdkWaitFailureTable` 的语义。
- 不把 `WhenIdleAsync` 或 agent 状态本身当成失败证据。
- N016 整体状态继续保持 `gap`。

---

## 文件与职责

- 修改 `test/Dsh.AgentLoop.Tests/SubagentWaiterTests.cs`：为既有 FakeAgent 增加可控的错误事件和 durable session 事件发布能力。
- 修改 `test/Dsh.AgentLoop.Tests/SubagentRuntimeTests.cs`：覆盖失败归因、offset 门槛、自然结算和观察器清理。
- 修改 `src/Dsh.AgentLoop/SubagentRuntime.cs`：让 activation 持有 failure offset 与事件句柄；在 initial followup 前安装订阅；更新结算 readiness 和清理顺序。
- 修改 `src/Dsh.AgentLoop/SubagentRunResult.cs`：保留现有 public 捕获入口，增加内部捕获入口以便活失败覆盖 durable stop reason。
- 修改 `porting/05-roadmap.md`：追加 §832，记录实现和验证，注明 N016 仍为 `gap`。
- 通过 `porting/scripts/diff_register.py` 更新 `porting/differences.jsonl` 中 N016 的证据字段并生成 `porting/02-differences.md`；不得手改生成表格。

## 实施任务

### 任务 1：建立可发射失败事件的测试夹具并先写红测

**文件：**
- 修改：`test/Dsh.AgentLoop.Tests/SubagentWaiterTests.cs`
- 修改：`test/Dsh.AgentLoop.Tests/SubagentRuntimeTests.cs`

**接口：**
- FakeFactory 提供 `ErrorOnFollowup`，并将它传给 FakeAgent。
- FakeAgent 提供 `EmitError(Exception failure)` 与 `AppendAndEmit(SessionEvent candidate)`。
- 测试新增 T2584、T2585、T2587、T2588、T2589；T2586 在 failure offset 已能记录后，先红后绿验证 durable 终点清除。

- [x] **步骤 1：扩展 FakeAgent 事件控制**

在 FakeFactory 添加 `Exception? ErrorOnFollowup` 并向创建的 FakeAgent 传递；FakeAgent 加入以下成员。`Followup` 先保留原有 `FollowupFailure` 检查，再发配置的错误，最后执行原有 `Send`：

```csharp
public Exception? ErrorOnFollowup { get; set; }

public void EmitError(Exception failure) =>
    _events.EmitError(1, 1, failure);

public SessionEvent AppendAndEmit(SessionEvent candidate)
{
    var committed = Session.Append(candidate);
    Ctx.Emit(SessionStore.EventEvent, Session, committed);
    return committed;
}
```

FakeFactory 创建 FakeAgent 时将 `ErrorOnFollowup` 传给它；FakeAgent 的 `Followup` 在原有异常抛出检查之后、调用 `Send` 之前执行：

```csharp
if (ErrorOnFollowup is { } failure)
{
    _events.EmitError(1, 1, failure);
}
```

- [x] **步骤 2：添加首条失败归因测试**

在 `SubagentRuntimeTests` 添加 T2584：设 `factory.SeedCreatedAgents = false`，将 `factory.ErrorOnFollowup` 设为一个 `InvalidOperationException`；启动 activation 后调用 `child.CompleteWork()`，等待 `activation.Result`，断言 `StopReason == Error` 且 registry 已移除 child。该错误在 `Followup` 内同步发出，能检测监听器是否晚于 initial followup 安装。

- [x] **步骤 3：添加 parked inbox 结算测试**

添加 T2585：同样在 initial followup 同步发出错误；启动后调用 `child.FinishInitialWorkAndPark(ParkedMessage("parked"))`；等待 Result，断言 `StopReason == Error`、parked 消息未被清空且 child 已从 registry 移除。

- [x] **步骤 4：添加 agent 归属、session 过滤和订阅清理测试**

在 SubagentRuntimeTests 添加以下三条判据：

- T2587 `T2587ForeignAgentErrorDoesNotSetActivationFailure`：child idle 且有 parked inbox 时，parent 发 `agent/error` 不得使 child activation 结算；随后 child 自己发 `agent/error`，activation 必须以 Error 自然结算。
- T2588 `T2588ForeignOrOlderSessionEventsDoNotClearFailure`：先给 child session 追加一条事件，再发 child 错误；同 Session 的旧 `TurnEndEvent`、同 Session 的 `TurnStartEvent`、parent Session 的 `TurnEndEvent` 都不得清除失败；parked inbox 下结果仍为 Error。
- T2589 `T2589FailureObserversAreReleasedAfterCloseAndStartupRollback`：以 `Context.ResolveListeners` 记录两个事件的监听数量，启动后各增加一个；成功结算后恢复原数。另验证 initial Followup 抛错时原异常和 handle 回滚行为不变，两个监听器也恢复原数。

T2587 只检查可观察行为：child idle 且有 parked inbox 时，parent 的错误不得结算 child；child 自己发错误后结果必须为 Error。T2588 先给 child session 追加 `TurnStartEvent` 再发错误，然后依次发出同 Session 的旧 `TurnEndEvent`、非 `TurnEndEvent`、parent Session 的 `TurnEndEvent`，最后清空 inbox 并让 child Idle；结果必须仍为 Error。这样既验证精确归属与 offset 门槛，也不让测试依赖 production tracker 的内部状态属性。

T2589 对 `AgentErrorPayload` 和 `(child.Session, TurnEndEvent)` 分别调用 `child.Ctx.ResolveListeners(...)` 计数：启动后每类为 1，成功结算后为 0；Followup 回滚后从 `factory.BySession["failed"]` 取回 fake child，并断言两类监听数也均为 0。

新增测试方法按以下形状写；每个方法都在 `finally` 中释放仍存在的 handle、parent 和 test fiber，确保 RED 测试不泄漏资源：

```csharp
[Fact]
public async Task T2584AgentErrorDuringInitialFollowupIsCaptured()
{
    var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
    factory.SeedCreatedAgents = false;
    factory.ErrorOnFollowup = new InvalidOperationException("initial followup failed");
    var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));

    try
    {
        var activation = await new SubagentRuntime(ctx).StartLocalAsync(
            ctx,
            parent.Agent,
            SubagentWaiterTests.NewOptions("child"),
            SubagentWaiterTests.ParkedMessage("initial"));
        var child = factory.BySession["child"];
        child.CompleteWork();

        var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Null(registry.Get(activation.ChildId));
    }
    finally
    {
        if (factory.Handles.TryGetValue("child", out var handle)) await handle.Dispose();
        await parent.Dispose();
        await ctx.Fiber.DisposeAsync();
    }
}

[Fact]
public async Task T2585UnrepresentedFailureAllowsNaturalSettlementWithParkedInput()
{
    var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
    factory.SeedCreatedAgents = false;
    factory.ErrorOnFollowup = new InvalidOperationException("initial followup failed");
    var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));

    try
    {
        var activation = await new SubagentRuntime(ctx).StartLocalAsync(
            ctx,
            parent.Agent,
            SubagentWaiterTests.NewOptions("child"),
            SubagentWaiterTests.ParkedMessage("initial"));
        var child = factory.BySession["child"];
        var parked = SubagentWaiterTests.ParkedMessage("parked");
        child.FinishInitialWorkAndPark(parked);

        var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Contains(parked, child.Inbox.NextTurn);
        Assert.Null(registry.Get(activation.ChildId));
    }
    finally
    {
        if (factory.Handles.TryGetValue("child", out var handle)) await handle.Dispose();
        await parent.Dispose();
        await ctx.Fiber.DisposeAsync();
    }
}
```

T2586 的方法体先在任务 2 步骤 6 按下列次序补入：追加 `TurnStartEvent`、发错误、`AppendAndEmit` 同 Session 的 Completed `TurnEndEvent`、park 一个消息、再清空 inbox 并等待结果。最终断言为 `SubagentStopReason.Completed`；在清除订阅落地前，此断言应收到 Error。

```csharp
child.Session.Append(new TurnStartEvent(1));
child.EmitError(new InvalidOperationException("child failed"));
child.AppendAndEmit(new TurnEndEvent(1, new CompletedTurnEnd()));
child.FinishInitialWorkAndPark(ParkedMessage("parked"));
Assert.False(activation.Result.IsCompleted);
child.CompleteWork();

var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));
Assert.Equal(SubagentStopReason.Completed, result.StopReason);
```

- [x] **步骤 5：运行红测并确认失败原因**

运行：

```powershell
dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentRuntimeTests.T2584AgentErrorDuringInitialFollowupIsCaptured"
dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentRuntimeTests.T2585UnrepresentedFailureAllowsNaturalSettlementWithParkedInput"
dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentRuntimeTests.T2587|FullyQualifiedName~SubagentRuntimeTests.T2588|FullyQualifiedName~SubagentRuntimeTests.T2589"
```

预期：T2584 因结果仍按无错误 durable suffix 得到 Completed 而失败；T2585、T2587、T2588 在两秒等待期限内超时，因为当前实现既不记录 agent failure，也把 parked inbox 当作等待条件；T2589 因 activation 没有注册预期的事件监听器而失败。若失败来自编译、测试筛选或夹具错误，先修正测试，再确认上述行为性失败。

### 任务 2：追踪 activation 内的 failure offset 并投影结果

**文件：**
- 修改：`src/Dsh.AgentLoop/SubagentRuntime.cs`
- 修改：`src/Dsh.AgentLoop/SubagentRunResult.cs`
- 测试：`test/Dsh.AgentLoop.Tests/SubagentRuntimeTests.cs`

**接口：**
- `SubagentActivation` 提供内部 `HasUnrepresentedFailure`、事件观察器安装/释放方法及 failure-state 变更通知。
- `SubagentRunResult` 保留 `Capture(IReadOnlyList<SessionEvent> events)`，并增加只供 AgentLoop 内部调用、接受 `bool hasUnrepresentedFailure` 的重载。

- [x] **步骤 1：在 activation 上添加同步保护的失败状态**

用现有 `_gate` 保护 `SessionLogOffset? _failureAt`。`HasUnrepresentedFailure` 在同一把锁下读取；写入/清除只通过 activation 内部方法完成，并在状态变化后唤醒等待者。不要保存异常对象，也不要把 offset 加到 `SubagentResult`。

- [x] **步骤 2：先添加精确 child 的错误订阅**

在 activation 内先安装 `AgentEventNames.Error` 订阅。错误回调只接受 `AgentErrorPayload` 且 `ReferenceEquals(payload.Agent, Handle.Agent)`；记录 `Handle.Agent.Session.Seq`。记录后唤醒 activation 等待者。暂不实现清除订阅，使下一步的清除判据能先红。

- [x] **步骤 3：保留公开捕获 API，并增加内部覆盖参数**

将现有 public 入口委托给内部重载；内部重载只在活失败标记存在时把 stop reason 覆盖为 `SubagentStopReason.Error`：

```csharp
public static SubagentResult Capture(IReadOnlyList<SessionEvent> events) =>
    Capture(events, hasUnrepresentedFailure: false);

internal static SubagentResult Capture(
    IReadOnlyList<SessionEvent> events,
    bool hasUnrepresentedFailure)
{
    ArgumentNullException.ThrowIfNull(events);

    var consumed = ConsumedWorkFold.Fold(events);
    var stopReason = hasUnrepresentedFailure
        ? SubagentStopReason.Error
        : consumed.End?.Reason switch
        {
            MaxTokensTurnEnd => SubagentStopReason.MaxTokens,
            AbortedTurnEnd or InterruptedTurnEnd => SubagentStopReason.Aborted,
            ErrorTurnEnd => SubagentStopReason.Error,
            BlockedTurnEnd => SubagentStopReason.Refusal,
            CompletedTurnEnd or null => consumed.DroppedUnrun
                ? SubagentStopReason.Aborted
                : SubagentStopReason.Completed,
            _ => SubagentStopReason.Error,
        };

    return new SubagentResult(
        SubagentAssistantOutput.Final(events) ?? Array.Empty<ContentBlock>(),
        stopReason);
}
```

该 switch 是从现有 `Capture` 原样迁移的 durable reason 映射；不改变任何分支。

- [x] **步骤 4：在 Followup 之前安装观察器，并在结果捕获时读取状态**

调整 `StartLocalAsync`：创建 `SubagentActivation` 后、调用 `Followup` 前安装观察器。Followup 抛错时先释放观察器，再执行既有 `RollbackFailedStartAsync` 并原样抛出启动异常。`CloseActivationAsync` 用当前 activation 状态调用内部 `Capture` 重载，并保证捕获完成后释放观察器。

- [x] **步骤 5：验证结果投影红绿**

运行 T2584、T2587，预期通过；T2585 仍因 parked inbox 门槛而超时，T2588 仍因 Session 终点尚未接入而不能通过，T2589 因 Session 监听器尚未安装而暂时失败。若 agent 归属判据失败，检查错误监听器是否在 Followup 前安装及是否只接收精确 child。

- [x] **步骤 6：先写 durable 终点清除测试**

在 SubagentRuntimeTests 添加 T2586，具体语句顺序见任务 1 步骤 4 的方法体说明：先在 child session 追加一条 `TurnStartEvent` 建立非零 offset；同步发 `agent/error`；用 FakeAgent `AppendAndEmit(new TurnEndEvent(..., new CompletedTurnEnd()))` 提交同会话终点；随后 `FinishInitialWorkAndPark`，再 `CompleteWork`。断言最终 `StopReason == Completed`。此时错误标记已有，但还没有终点清除观察器，预期测试以 Error 失败。

- [x] **步骤 7：实现有 offset 门槛的 Session 清除订阅**

添加 `SessionStore.EventEvent` 订阅；只接受与 `Handle.Agent.Session` 引用相同的 Session、`TurnEndEvent` 且 `event.Seq.Value >= failureAt.Value`。清除状态后唤醒 activation 等待者。再次运行 T2586，预期通过并保持现有 durable reason。

- [x] **步骤 8：运行 offset 和事件隔离回归**

运行：

```powershell
dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentRuntimeTests.T2586|FullyQualifiedName~SubagentRuntimeTests.T2588|FullyQualifiedName~SubagentRuntimeTests.T2589"
```

预期 T2586 在合格的同 Session `turn/end` 后得到 Completed；T2588 在不同 Session、旧 offset 或非 `turn/end` 事件后仍保持活失败；T2589 确认两个订阅在成功关闭与启动回滚后都已释放。

### 任务 3：让未表示失败唤醒并通过自然结算门槛

**文件：**
- 修改：`src/Dsh.AgentLoop/SubagentRuntime.cs`
- 测试：`test/Dsh.AgentLoop.Tests/SubagentRuntimeTests.cs`

**接口：**
- `SubagentActivation.WaitForFailureChangeAsync(CancellationToken)` 返回可取消的当前失败状态变更等待。
- `WaitForNaturalSettlementAsync` 在“inbox 有输入且没有活失败”时同时等待 lifecycle 变化或 activation failure-state 变化。

- [x] **步骤 1：确保 T2585 在生产改动后保持通过**

运行：

```powershell
dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentRuntimeTests.T2585UnrepresentedFailureAllowsNaturalSettlementWithParkedInput"
```

当前预期仍为超时；该红测锁定尚未实现的结算 readiness 行为。

- [x] **步骤 2：实现活失败对 inbox 门槛的唯一豁免**

保留 Idle、descendant、pending materialization 和 settlement 条件。在 `child.Inbox.HasPending` 这一门上，仅当 `activation.HasUnrepresentedFailure` 为 `false` 时等待。等待时 race lifecycle signal 与 `activation.WaitForFailureChangeAsync(cancellationToken)`，任一完成都回循环重新取快照；不得清空或消费 inbox。

- [x] **步骤 3：运行 parked 与无失败对照测试**

运行：

```powershell
dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentRuntimeTests.T2585UnrepresentedFailureAllowsNaturalSettlementWithParkedInput"
dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentRuntimeTests.T2573ParkedInputKeepsTheActivationResidentUntilNewWorkSettles"
```

预期两条通过：活失败时 activation 结算且 parked 消息仍在 inbox；没有活失败时原有门槛仍使 activation 驻留，直到工作完成。

### 任务 4：运行 activation 专项与相邻回归

**文件：**
- 测试：`test/Dsh.AgentLoop.Tests/SubagentRuntimeTests.cs`
- 测试：`test/Dsh.AgentLoop.Tests/SubagentWaiterTests.cs`

- [x] **步骤 1：运行所有 activation 回归**

运行：

```powershell
dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentRuntimeTests"
```

预期 T2568–T2589 与该类既有测试全部通过；测试仍断言 disposal failure 与 result capture failure 分别可观察，且没有失败时 T2573 的 parked 输入仍阻止结算。

- [x] **步骤 2：检查事件监听器和异常路径**

确认 T2589 覆盖成功关闭及 Followup 回滚两个路径，且没有删除或替换原异常传播断言。若计数未恢复，修复 `CloseActivationAsync` 的 `finally` 与 Followup rollback 的释放顺序，再重跑 T2589。

### 任务 5：更新 N016 证据并完成验证

**文件：**
- 修改：`porting/05-roadmap.md`
- 更新并生成：`porting/differences.jsonl`、`porting/02-differences.md`

- [x] **步骤 1：追加 §832 路线证据**

在 `porting/05-roadmap.md` 末尾追加 §832，记录：本地 activation failure offset、精确 `turn/end` 清除条件、未表示失败放行 parked inbox、T2584–T2589 的测试覆盖和 Release 结果。明确 N016 仍为 `gap`，ACP 与 N008 未变；不把本片写成完整 `subagents` 服务已完成。

- [x] **步骤 2：通过登记脚本新建本地 failureAt 差异条目**

差异账中的 N016 当前记录 SDK 服务层七个业务 handler，不能复用来登记本地 activation 行为。使用脚本创建独立的 N 系列条目（当前下一个编号为 N036），保持 N016 不变；此行为片段由 T2584–T2589 与 Release 测试闭合后标记为 `resolved`：

```powershell
python porting\scripts\diff_register.py new --prefix N --title "本地 activation 的未耐久 agent/error 归因（failureAt）" --what "本地 SubagentActivation 在 agent/error 后、同 Session 的 durable turn/end 表示前，原先只从 durable suffix 投影结果，无法归因活失败；活失败期间 parked inbox 也会阻止自然结算。" --cause "agent/error 是事件通知，不一定写入 Session 日志；只读取最终 durable suffix 会丢失尚无 durable terminal 的失败事实。" --decision "本地 activation 持有 failure offset；精确 child 的 agent/error 记录 Session.Seq，同 Session 且 Seq 达到 offset 的 turn/end 才清除；活失败投影为 Error 并允许越过 parked inbox，但 Idle 与 live descendants 门槛不变。此条只闭合该行为切片，不代表完整 subagents 服务完成。" --test "test/Dsh.AgentLoop.Tests/SubagentRuntimeTests.cs::T2584AgentErrorDuringInitialFollowupIsCaptured;test/Dsh.AgentLoop.Tests/SubagentRuntimeTests.cs::T2585UnrepresentedFailureAllowsNaturalSettlementWithParkedInput;test/Dsh.AgentLoop.Tests/SubagentRuntimeTests.cs::T2586CommittedTurnEndAtOrAfterFailureOffsetClearsFailure;test/Dsh.AgentLoop.Tests/SubagentRuntimeTests.cs::T2587ForeignAgentErrorDoesNotSetActivationFailure;test/Dsh.AgentLoop.Tests/SubagentRuntimeTests.cs::T2588ForeignOrOlderSessionEventsDoNotClearFailure;test/Dsh.AgentLoop.Tests/SubagentRuntimeTests.cs::T2589FailureObserversAreReleasedAfterCloseAndStartupRollback" --status resolved
```

- [x] **步骤 3：跑定向 Release 测试和差异账检查**

运行：

```powershell
dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release
python porting\scripts\diff_register.py check
git diff --check
```

预期 AgentLoop 测试为 **620/620**、0 失败；差异账中 N016 仍为 gap、新建的本地 failureAt 条目为 resolved，且硬错误为 0；`git diff --check` 无输出且退出码为 0。若测试计数因新增用例数量不同，按实际新增测试数报告，不伪造基线。

- [x] **步骤 4：检查最终变更范围**

确认生产改动只涉及 activation failure 观察、结果投影和结算等待；测试只覆盖本地 failureAt 切片；roadmap 保持 N016 整体为 gap，差异账中的 SDK handler N016 未改变，本地条目单独记录。确认没有改动 ACP、N008、SDK wait wire shape 或 `SdkWaitFailureTable`。

---

## 自审清单

- 上游 offset 起点、精确 Session 身份、`turn/end` 类型和 `seq >= offset` 均由任务 2、4 覆盖。
- 失败未表示时的 Error 投影与 parked inbox 豁免分别由 T2584 / T2585 覆盖；无失败时的 parked 行为由 T2573 回归覆盖。
- initial followup 前订阅、startup rollback 清理、最终捕获后清理由 T2589 覆盖；agent/session 的错误归属与清除分别由 T2587 / T2588 覆盖。
- 测试计划有明确 RED 命令、对应 GREEN 命令、完整 Release 命令和差异账检查。
- roadmap 中 N016 继续为 gap；差异账 N016 的 SDK handler 记录不变；范围不包含 ACP、N008 或完整上游 API。
