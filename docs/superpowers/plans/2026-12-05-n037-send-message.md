# N037 `sendMessage` 实施计划

**执行记录（2026-12-06）：** 本切片已验收。以下为实施步骤；实测数字和剩余差异见
[roadmap §835](../../../porting/05-roadmap.md)，最终以 [N037 的测试清单](../../../porting/differences.jsonl)
为准。部分逐场景用例合并为参数化测试，未使用草案中的占位方法名更新差异账。

> **供 agentic workers 执行：** 必须使用 `superpowers:subagent-driven-development`（推荐）或
> `superpowers:executing-plans`，按任务逐项实现。步骤使用 checkbox 跟踪。

**目标：** 在 .NET runtime 实现与锁定上游行为一致的 model-authored `sendMessage`，包含授权、
live delivery、显式 continuable child 的 cold resume、取消截止点及可诊断失败。

**架构：** `SubagentRuntime` 保持 activation/lifecycle/admission 的唯一所有权，并实现新增的窄
`ISubagentMessagingRuntime`；SessionQuery 提供独立只读 history API，供 cold path 折叠 descriptor。
续跑能力由 `CreateAgentOptions` 的可选 descriptor 显式开启，复用 `SubagentDescriptors` 与
`AgentRegistry.ResumeAsync`，不改现有 runtime/provider 接口必需成员。

**技术栈：** C#、.NET 11.0、xUnit v3、现有 `Dsh.AgentLoop` / `Dsh.SessionQuery` /
`SessionPersistence`。

## 全局约束

- 行为源固定为 `deepseek-harness` commit `687f282e8625c6b8d11ff58211a90524be2e4317`；
  实施前和验收时均检查 reference-lock。
- 验收口径是与锁定上游可观察行为等价，不以编译通过代替行为判据。
- continuation descriptor 为可选项；旧 `StartLocalAsync` 与旧 `CreateAgentOptions` 调用保持原行为。
- cancellation 只在目标 inbox 接受消息前生效；接受后返回 durable `MessageId`，不撤回已接纳消息。
- 不实现 host/browser `prompt`、external provider 消息通道、ACP、N008 或全量 SessionQuery。
- 不向 `ISubagentRuntime` 或 `ISubagentProviderRuntime` 添加必需成员；N037 保持 `gap`。
- 设计规格和本实施计划均使用中文；差异账只改 `porting/differences.jsonl` 源文件并运行脚本渲染。

---

## 文件地图

- 创建 `src/Dsh.SessionQuery/SessionHistoryReader.cs`：单 Session live-first、只读事件历史 API。
- 创建 `test/Dsh.SessionQuery.Tests/SessionHistoryReaderTests.cs`：live/cold、取消和 handle 释放判据。
- 修改 `src/Dsh.AgentLoop/AgentFactory.cs`：在 `CreateAgentOptions` 增加可选 continuable descriptor。
- 修改 `src/Dsh.AgentLoop/SubagentDescriptors.cs`：提供 descriptor 的严格 wire payload 序列化，复用现有
  `Snapshot` / `Fold` / `Parse` 语义。
- 创建 `src/Dsh.AgentLoop/SubagentMessaging.cs`：公开 messaging 接口。
- 创建 `src/Dsh.AgentLoop/SubagentError.cs`：携带稳定 `Code` 的 subagent 领域错误。
- 修改 `src/Dsh.AgentLoop/SubagentRuntime.cs`：descriptor 持久化、live delivery、授权、cold resume、
  lifecycle 接管及失败清理。
- 创建 `test/Dsh.AgentLoop.Tests/SubagentMessagingTests.cs`：`sendMessage` 行为判据；复用现有
  registry/factory fixtures，不引入真实模型服务。
- 修改 `porting/differences.jsonl` 并运行 `porting/scripts/diff_register.py render`：更新既有 N037
  缺口证据，保持 status 为 `gap`。
- 修改 `porting/05-roadmap.md`：新增 §835 的已验证范围、实测测试数和剩余 gap。

## Task 1：建立只读 Session history seam

**文件：**
- 创建：`src/Dsh.SessionQuery/SessionHistoryReader.cs`
- 创建：`test/Dsh.SessionQuery.Tests/SessionHistoryReaderTests.cs`
- 参考：`src/Dsh.SessionQuery/SessionObservationReader.cs`
- 参考：`src/Dsh.Session.Persistence/SessionHandles.cs`

**接口：**
- 产出 `SessionHistorySnapshot(SessionHeader Header, SessionLogOffset InheritedEventCount,
  SessionObservationSource Source, IReadOnlyList<SessionEvent> Events)`。
- 产出 `SessionHistoryReader.ReadAsync(SessionId sessionId,
  CancellationToken cancellationToken = default)`。
- 服务名使用 `sessionQuery.historyReader`，Plugin 注入 `SessionStore` 和 `SessionPersistence`。

- [x] **步骤 1：先写 cold-read 与 live-read 失败测试**

在测试中安装现有 `SessionStore` / JSONL persistence，用同一 session id 分别验证 live 优先和
持久化读取。关键断言：

```csharp
Assert.Equal(SessionObservationSource.Live, live.Source);
Assert.Equal(liveSession.SnapshotEvents(), live.Events);
Assert.Equal(SessionObservationSource.Persisted, cold.Source);
Assert.Equal(inheritedEventCount, cold.InheritedEventCount);
Assert.Equal(expectedEvents, cold.Events);
```

同时断言 live hit 不打开 persistence；cold path 通过 `SessionAccess.Read` 打开，不取得写所有权。
先运行：

```powershell
dotnet test test\Dsh.SessionQuery.Tests\Dsh.SessionQuery.Tests.csproj -c Release --filter FullyQualifiedName~SessionHistoryReaderTests
```

预期：新测试因 `SessionHistoryReader` / snapshot 尚不存在而失败。

- [x] **步骤 2：实现独立 history reader，不扩展 observation snapshot**

Live hit 返回该 session 的 ordered `SnapshotEvents()`。Live miss 时通过
`SessionPersistence.OpenAsync(sessionId, SessionAccess.Read, cancellationToken)` 读取完整事件和
inherited offset；关闭 handle 后再次检查 `SessionStore`，若期间出现 live session，返回 live 结果。
取消令牌传给 open/read，并在读取结束后检查；异常和取消路径均关闭 handle。关闭同时失败时沿用
`SessionObservationReader` 的聚合错误策略，不能吞掉 read error。

- [x] **步骤 3：补齐取消和 handle 生命周期测试**

覆盖 open/read 被取消、read 失败、close 失败，以及 cold read 期间 session 变为 live。每条路径都
断言句柄关闭一次；取消保留 `OperationCanceledException`，不能变成空事件历史。

- [x] **步骤 4：运行 history reader 定向测试**

重跑 Task 1 的 `dotnet test` 命令。预期：所有 `SessionHistoryReaderTests` 通过，失败和跳过为 0。

- [x] **步骤 5：提交独立可测变更**

```powershell
git add src/Dsh.SessionQuery/SessionHistoryReader.cs test/Dsh.SessionQuery.Tests/SessionHistoryReaderTests.cs
git commit -m "feat: add read-only session history query"
```

## Task 2：增加显式 continuable descriptor 持久化

**文件：**
- 修改：`src/Dsh.AgentLoop/AgentFactory.cs`
- 修改：`src/Dsh.AgentLoop/SubagentDescriptors.cs`
- 修改：`src/Dsh.AgentLoop/SubagentRuntime.cs`
- 修改：`test/Dsh.AgentLoop.Tests/SubagentRuntimeTests.cs`
- 参考：`test/Dsh.AgentLoop.Tests/SubagentDescriptorTests.cs`

**接口：**
- `CreateAgentOptions` 增加 `public SubagentDescriptor? ContinuationDescriptor { get; init; }`；
  不新增或修改 `StartLocalAsync` 参数。
- `SubagentDescriptors` 增加 `JsonObject ToPayload(SubagentDescriptor descriptor)`，输出 `Parse`
  当前认可的 camelCase v3 JSON 字段，字段缺席语义与现有解析器一致。

- [x] **步骤 1：写默认缺省与 opt-in 的失败测试**

默认 `CreateAgentOptions` 创建的 child 不得出现 descriptor event；显式 descriptor 创建后，child
Session 必须包含准确的 `subagent/descriptor` 事件，且 descriptor 在 initial `user/message` 前。
用已有 `SubagentWaiterTests.CreateRegistry()` fixture 检查事件序列。至少断言：

```csharp
Assert.DoesNotContain(events, IsSubagentDescriptor);
Assert.Equal("continuable", payload["mode"]!.GetValue<string>());
Assert.Equal("spawn", payload["provider"]!.GetValue<string>());
Assert.True(descriptor.Seq < firstUserMessage.Seq);
```

另测 `ToPayload` 结果经 `SubagentDescriptors.Parse` 可读回，且缺省字段没有被写成伪造值。
运行：

```powershell
dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter FullyQualifiedName~SubagentRuntimeTests
```

预期：descriptor 缺省/持久化新判据失败。

- [x] **步骤 2：实现 wire payload 与 opt-in event**

`ToPayload` 使用显式 JSON key 对应现有解析 schema，不直接依赖默认 enum/name 序列化设置。
`StartLocalAsync` 在 `CreateAsync` 返回 child handle 后、initial `Followup` 和 lifecycle publish 前，
仅对 `ContinuationDescriptor != null` 调用 `Snapshot` 并追加 descriptor event。空值路径不追加事件，
所有既有调用无需改动。

- [x] **步骤 3：锁定创建回滚与 event 顺序**

用已有 `FollowupFailure` fixture 验证 descriptor 已在初始投递前写入；initial followup 失败时仍释放
handle，并原样传播原始异常。再断言没有 descriptor 的老调用行为不变。

- [x] **步骤 4：运行 descriptor/runtime 定向测试并提交**

运行上述测试命令，预期定向测试通过、失败和跳过为 0。提交：

```powershell
git add src/Dsh.AgentLoop/AgentFactory.cs src/Dsh.AgentLoop/SubagentDescriptors.cs src/Dsh.AgentLoop/SubagentRuntime.cs test/Dsh.AgentLoop.Tests/SubagentRuntimeTests.cs
git commit -m "feat: persist opt-in subagent continuation descriptors"
```

## Task 3：实现 typed errors 与 live direct delivery

**文件：**
- 创建：`src/Dsh.AgentLoop/SubagentMessaging.cs`
- 创建：`src/Dsh.AgentLoop/SubagentError.cs`
- 修改：`src/Dsh.AgentLoop/SubagentRuntime.cs`
- 创建：`test/Dsh.AgentLoop.Tests/SubagentMessagingTests.cs`
- 参考：`src/Dsh.AgentLoop/AgentContract.cs`、`src/Dsh.Ai/Messages.cs`
- 参照判据：上游 `packages/subagent/subagent/tests/continuation.spec.ts` 的
  `continuable adjacent-Agent delivery`

**接口：**

```csharp
public interface ISubagentMessagingRuntime
{
    Task<MessageId> SendMessageAsync(
        IAgent sender,
        SessionId targetSessionId,
        IReadOnlyList<ContentBlock> content,
        CancellationToken cancellationToken = default);
}

public sealed class SubagentError : Exception
{
    public SubagentError(string message, string code, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    public string Code { get; }
}
```

`SubagentRuntime` 实现此接口并通过单独的 `subagents.messagingRuntime` service key 暴露；不改
`ISubagentRuntime` / `ISubagentProviderRuntime` 的调用契约。

- [x] **步骤 1：写 live authorization 与投递失败测试**

覆盖 stale/replaced sender、非 direct child、非 resident child、live direct child 投递、child 到 live
parent relay、parent unavailable、draining/closing 和取消。验证 stale sender 在解析 target 前拒绝；
非 resident child 越权上行使用上游 `UNAUTHORIZED`；external resident 拒绝后续输入使用 `NOT_CONTINUABLE`。

最小成功断言：

```csharp
var id = await messaging.SendMessageAsync(parent.Agent, childId, content);
Assert.Contains(child.Inbox.NextStep, message => message.Id == id);
Assert.IsType<AgentMessageSource>(delivered.Source);
```

对 idle target 断言 message 进入 `NextTurn`；对 running target 断言进入 `NextStep`。child→parent
断言 relay sender id 与前缀 `Agent {childId} sent a message: `；external child 不得进入该投递/
cold-resume 路径。取消测试分别锁住接受前拒绝和接受后不撤回。运行：

```powershell
dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter FullyQualifiedName~SubagentMessagingTests
```

预期：新接口/typed error 不存在或行为错误，新增判据失败。

- [x] **步骤 2：实现稳定领域错误**

`SubagentError` 保存 `Code` 和可选 `InnerException`。除授权、关闭和恢复错误外，对齐锁定上游
`requireLocalActivation`、`deliver` 和 `assertImageCapable` 的 `NOT_CONTINUABLE`、`INPUT_CLOSED`
与 `MODEL_DOES_NOT_SUPPORT_IMAGES`；用真实结构化提交流程和模型元数据验证，不用测试专用开关。
用户取消保持 `OperationCanceledException`，不转换成领域错误。

- [x] **步骤 3：实现 live sender/lineage 校验与投递**

在 message 创建和 admission 前确认 `AgentRegistry.Get(sender.Id)` 与 sender 是同一实例；parent→child
仅准 direct child，child→parent 仅准 runtime 管理的 resident continuable child 和直接 parent。
按 sender 构造 `AgentMessageSource`；child→parent 构造 relay form 并在 content 前追加上游文本前缀。
检查 token 后选择 admission：running target 走 `Steer`，idle target 走 `Followup`；同步 inbox 接受后
不再观察取消，返回刚创建消息的 `MessageId`。

- [x] **步骤 4：补齐并发关闭与可用性映射**

在 inbox 接受边界复核 `DRAINING`、`ACTIVATION_CLOSING` 和 direct parent live identity。
child→parent 的 parent 不存在/被替换或 `Steer` 拒绝映射为 `PARENT_UNAVAILABLE`，保留拒绝异常为
inner cause。服务注册测试验证接口只在 runtime service 已装配时可解析。

- [x] **步骤 5：运行定向测试并提交**

运行 Task 3 的测试命令，预期通过且测试总数非零、失败和跳过为 0。提交：

```powershell
git add src/Dsh.AgentLoop/SubagentMessaging.cs src/Dsh.AgentLoop/SubagentError.cs src/Dsh.AgentLoop/SubagentRuntime.cs test/Dsh.AgentLoop.Tests/SubagentMessagingTests.cs
git commit -m "feat: deliver messages between live subagents"
```

## Task 4：实现 cold resume 与接受截止点清理

**文件：**
- 修改：`src/Dsh.AgentLoop/SubagentRuntime.cs`
- 修改：`test/Dsh.AgentLoop.Tests/SubagentMessagingTests.cs`
- 依赖：Task 1 的 `SessionHistoryReader`，Task 2 的显式 descriptor event，Task 3 的 messaging contract。

- [x] **步骤 1：写冷恢复和拒绝判据**

构造持久化 child history、关闭 live handle，再由 direct live parent 发消息。continuable descriptor /
parent lineage 合法时必须调用 `AgentRegistry.ResumeAsync` 并将 message 投递到恢复后的 Agent；
descriptor 缺失、one-shot、未知/损坏 descriptor、parent 不匹配均拒绝，且不调用 ResumeAsync。
断言取消在 history read/resume/admission 之前传播。

- [x] **步骤 2：实现 descriptor 与 lineage 冷校验**

使用 `SessionHistoryReader.ReadAsync` 获取 header、inherited count 和事件。只 fold
`Seq >= InheritedEventCount` 的 child 自有事件；descriptor 必须由 `SubagentDescriptors.Fold` 解析为
continuable，并验证持久化 parent id 等于当前 parent id。缺失或不支持的 continuation state 映射为
`NOT_RESUMABLE`，历史读取/恢复的非取消异常保留为 cause；取消原样传播。

- [x] **步骤 3：实现恢复、重新授权与生命周期接管**

从 descriptor 恢复 `ResumeAgentOptions` 所需的 Agent provider/model/reasoning/persona/tool scope，
传入 `ResumeSessionId` 与 exact `ParentAgent` 调用 `AgentRegistry.ResumeAsync`。恢复完成后重新验证
parent 的 registry identity；仅在通过后建立本地 activation tracking、failure observers 和自然
settlement watcher，再走 Task 3 的同一个 inbox admission。

- [x] **步骤 4：验证失败回滚和取消竞态**

令恢复后的 target admission 失败，断言 runtime dispose 恢复 handle、registry 不残留 child，
并将 admission 原始错误抛给调用方；若 dispose 同时失败，warning/error log 记录 cleanup failure，
但异常仍是原始 admission failure。分别验证取消发生在 inbox acceptance 前会阻止投递，接受后取消
不会撤回已排入的消息。

- [x] **步骤 5：运行 cold-path 定向测试并提交**

运行：

```powershell
dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter FullyQualifiedName~SubagentMessagingTests
dotnet test test\Dsh.SessionQuery.Tests\Dsh.SessionQuery.Tests.csproj -c Release --filter FullyQualifiedName~SessionHistoryReaderTests
```

预期两个命令都通过、失败和跳过为 0。提交：

```powershell
git add src/Dsh.AgentLoop/SubagentRuntime.cs test/Dsh.AgentLoop.Tests/SubagentMessagingTests.cs
git commit -m "feat: resume continuable subagents for messaging"
```

## Task 5：端到端验收、差异账与 roadmap

**文件：**
- 修改：`porting/differences.jsonl`（只通过 `diff_register.py`）
- 修改：`porting/05-roadmap.md`（新增 §835）
- 参考：`porting/02-differences.md`（生成结果，不手工编辑）

- [x] **步骤 1：对照锁定上游判据清点覆盖**

逐项核对规格的授权、live/cold、来源形状、取消截止、恢复回滚、清理错误与 history handle 释放，
并确认每项至少有一条 C# 测试。明确保留 `prompt` 与 provider 外部通道为 gap。

- [x] **步骤 2：更新既有 N037 ledger entry**

`diff_register.py update` 对字段整体替换。先读取当前 N037 entry，再把本次新增测试名追加到既有
`test` 列表，不能丢掉当前 external lifecycle/catalog 判据。保留 `status: gap`。新增测试名固定为：
`SessionHistoryReaderTests.LiveSessionIsReadWithoutOpeningPersistence`、
`SessionHistoryReaderTests.ColdSessionReadsCompleteEventsThroughReadOnlyHandle`、
`SessionHistoryReaderTests.ReadFailureClosesHandleAndPreservesFailure`、
`SessionHistoryReaderTests.CancellationClosesReadHandle`、
`SubagentMessagingTests.RejectsStaleSenderBeforeResolvingTarget`、
`SubagentMessagingTests.ParentToLiveIdleChildUsesNextTurnAndReturnsMessageId`、
`SubagentMessagingTests.ParentToLiveRunningChildUsesNextStep`、
`SubagentMessagingTests.ChildToParentUsesRelayAttributionAndPrefix`、
`SubagentMessagingTests.RejectsNonResidentChildWithUnauthorized`、
`SubagentMessagingTests.ExternalChildCannotBeColdResumedOrMessaged`、
`SubagentMessagingTests.ColdResumesOnlyAnExplicitContinuableDirectChild`、
`SubagentMessagingTests.RejectsMissingOrMismatchedDescriptorWithoutResume`、
`SubagentMessagingTests.ParentReplacementDuringResumePreventsAdmission`、
`SubagentMessagingTests.CancellationBeforeAcceptancePreventsDelivery`、
`SubagentMessagingTests.CancellationAfterAcceptanceDoesNotRetractMessage`、
`SubagentMessagingTests.AdmissionFailureDisposesResumedHandleAndPreservesOriginalError`。
更新后运行：

```powershell
python porting\scripts\diff_register.py list
python -c "import json,subprocess,sys; p=r'porting\differences.jsonl'; rows=[json.loads(line) for line in open(p,encoding='utf-8')]; entry=next(row for row in rows if row['id']=='N037'); added=['SessionHistoryReaderTests.LiveSessionIsReadWithoutOpeningPersistence','SessionHistoryReaderTests.ColdSessionReadsCompleteEventsThroughReadOnlyHandle','SessionHistoryReaderTests.ReadFailureClosesHandleAndPreservesFailure','SessionHistoryReaderTests.CancellationClosesReadHandle','SubagentMessagingTests.RejectsStaleSenderBeforeResolvingTarget','SubagentMessagingTests.ParentToLiveIdleChildUsesNextTurnAndReturnsMessageId','SubagentMessagingTests.ParentToLiveRunningChildUsesNextStep','SubagentMessagingTests.ChildToParentUsesRelayAttributionAndPrefix','SubagentMessagingTests.RejectsNonResidentChildWithUnauthorized','SubagentMessagingTests.ExternalChildCannotBeColdResumedOrMessaged','SubagentMessagingTests.ColdResumesOnlyAnExplicitContinuableDirectChild','SubagentMessagingTests.RejectsMissingOrMismatchedDescriptorWithoutResume','SubagentMessagingTests.ParentReplacementDuringResumePreventsAdmission','SubagentMessagingTests.CancellationBeforeAcceptancePreventsDelivery','SubagentMessagingTests.CancellationAfterAcceptanceDoesNotRetractMessage','SubagentMessagingTests.AdmissionFailureDisposesResumedHandleAndPreservesOriginalError']; tests=list(dict.fromkeys(entry['test'].split(';')+added)); subprocess.run([sys.executable,r'porting\scripts\diff_register.py','update','N037','--what','已实现 live/cold catalog 查询及锁定上游 model-authored sendMessage；host/browser prompt 与 provider 外部消息通道仍未覆盖。','--decision','sendMessage 已按锁定上游完成并通过对应判据；N037 仍为 gap，prompt 与 provider 外部消息通道未移植','--test',';'.join(tests)],check=True)"
python porting\scripts\diff_register.py render
python porting\scripts\diff_register.py check
```

预期 `render` 成功，check 显示 0 hard errors；`porting/02-differences.md` 仅由脚本生成。

- [x] **步骤 3：新增中文 roadmap §835**

记录 sendMessage 行为范围、每个目标测试项目的实测通过/失败/跳过/总数、reference-lock 与 ledger
检查结果，明确剩余 `prompt` / provider 外部消息能力及 N037 状态仍是 `gap`。不更新 N016、N036、
ACP、N008 或全量 SessionQuery 完成状态。

- [x] **步骤 4：运行最终 Release 验收**

先运行 reference lock：

```powershell
python C:\Users\geffz\.copilot\skills\cross-lang-porting\scripts\reference_lock.py check --repo ..\deepseek-harness --dest porting\reference-lock.json
```

再运行目标 suites：

```powershell
dotnet test test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release
dotnet test test\Dsh.SessionQuery.Tests\Dsh.SessionQuery.Tests.csproj -c Release
python porting\scripts\diff_register.py check
git diff --check
```

预期 reference-lock 无漂移；两组测试均非零测试数、0 失败、0 跳过；ledger 0 hard errors；
`git diff --check` 无输出且退出码为 0。将实际数字写入 §835，不沿用旧测试数字。

- [x] **步骤 5：提交验收记录**

```powershell
git add porting/differences.jsonl porting/02-differences.md porting/05-roadmap.md
git commit -m "docs: record N037 sendMessage acceptance"
```

## 执行边界

- 不在计划批准前开始实现；执行时按任务使用 TDD，先观察新测试失败，再实现最小改动并复测。
- 每个 task 的提交只包含该 task 文件，不 amend 既有提交。
- 最终报告引用真实 Release 输出中的测试数，不推断全量 71 工程、ACP 或 AOT 已验证。
