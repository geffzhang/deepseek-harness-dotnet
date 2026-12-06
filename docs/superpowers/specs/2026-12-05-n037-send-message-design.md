# N037 `sendMessage` 设计

## 状态

架构、行为、错误与验证设计已分节获用户批准。本文定义锁定上游的 model-authored
`sendMessage` 切片，不代表 N037 或完整上游 `SubagentRuntime` 方法表已完成。

## 背景与行为基线

行为源为 `deepseek-harness` commit
`687f282e8625c6b8d11ff58211a90524be2e4317`，目标为 .NET 11.0，验收标准是可观察行为与锁定
上游一致。移植采用行为等价重写，不要求源代码结构逐一对应。

N037 的 §834 已实现 direct/recursive subagent catalog 查询。当前 `SubagentRuntime` 已负责
本地 activation 生命周期和 external provider 编排；`SubagentDescriptors` 已有纯快照、折叠和
解析能力；`AgentRegistry.ResumeAsync` 已提供 Agent 恢复入口。SessionQuery 的 observation
读取 projection，但不向调用方暴露完整事件历史，因此冷恢复 `sendMessage` 需要窄职责的只读
历史读取接缝。

锁定上游的主要依据：

- `packages/subagent/subagent/src/manager.ts`：发送方/目标授权、live admission、cold resume、
  消息来源、取消截止点与资源清理。
- `packages/subagent/subagent/src/continuation-messages.ts`：Agent message 与 relay source
  的消息形状。
- `packages/subagent/subagent/src/error.ts` 与 `control.ts`：领域错误及其对外语义。
- `packages/subagent/subagent/tests/continuation.spec.ts`：相邻 Agent 消息投递、冷恢复、关闭竞争、
  取消及错误判据。
- `packages/subagent/subagent/src/index.ts`：公开 `sendMessage` 契约。

## 目标

- 为 model-authored child agent 提供与锁定上游一致的 `sendMessage`。
- 支持当前 live activation 投递；目标未 resident 时，仅允许符合显式 continuable descriptor
  的子代理 cold resume 后再投递。
- 验证发送方身份、direct parent/child 关系及生命周期状态，拒绝越权或不可恢复目标。
- 保持现有 API 调用兼容：新增 continuation metadata 为可选项，既有调用不自动变成 continuable。
- 以测试和差异账验证行为，而不把编译通过作为等价性验收。

## 非目标与范围拆分

- 不实现 host/browser `prompt`、人工 steering API 或新增 UI 控制面。
- 不实现 external provider 消息通道；external resident 不具备本切片的 cold-resume 能力。
- 不实现 ACP、N008、全量 SessionQuery、通用 Session 搜索或事件检索。
- 不改变现有 `ISubagentRuntime` 或 `ISubagentProviderRuntime` 必需成员，避免破坏现有实现者。
- 不更改上游锁定版本或将 catalog 查询已完成误记为 N037 全部完成；N037 继续保持 `gap`。

## 架构与服务边界

### Messaging runtime

- `SubagentRuntime` 继续唯一拥有 activation、lifecycle、admission 和清理状态。
- 新增独立、窄职责的 `ISubagentMessagingRuntime`，承载 `sendMessage`；不向现有 runtime/provider
  接口添加必需成员。
- `SubagentRuntime` 编排发送流程，复用 `SubagentDescriptors.Fold`、现有 Agent inbox/admission
  操作及 `AgentRegistry.ResumeAsync`，不另建第二份 activation 或 catalog 状态。
- 子代理创建入口接受可选 continuation descriptor。只有显式声明为 continuable 的本地 child
  才允许 cold resume；缺省/旧调用不因此获得恢复能力。external provider child 仍不可续跑。

调用方通过 `SubagentRuntime.MessagingServiceName` 解析 `ISubagentMessagingRuntime`。需要续跑时，
在 `CreateAgentOptions.ContinuationDescriptor` 上显式设置 `Mode: SubagentDescriptorMode.Continuable`，
并提供 `Provider` 和 `Label`。`OneShot` 不会因为写入了描述符而获得续跑权限。结构化结果任务可用
`WithStructuredOutput(schema)` 启用提交工具；调用方只在目标收件箱接受消息后才会拿到消息 ID。

### 只读 Session history

- 增加单 Session、只读的完整有序事件历史接缝，供 messaging runtime 从 session 起点折叠
  descriptor 和验证 lineage；不扩展 observation 返回类型以携带完整事件，也不引入通用查询 API。
- live Session 优先使用当前事件快照；非 live Session 使用 SessionPersistence 的只读句柄读取历史。
- 将 `InheritedEventCount` 等必要边界信息与事件历史一并提供，使 fold 只应用该 Session 自身事件、
  排除 fork inherited prefix。
- 冷读句柄在成功、失败和取消路径均释放；读取失败显式传播或映射为有 code 的恢复错误，不能伪装
  成 descriptor 缺失或空历史。

## 可观察行为

### 授权

- 发送方必须是 `AgentRegistry` 中完全相同的 live Agent instance；过期/替换的 sender 拒绝。
- parent 向 child 发送时，child 必须是其 direct child；不得通过任意 descendant ID 越级投递。
- child 向 parent 发送时，sender 必须是 runtime 管理的 resident continuable child，且目标必须是
  其直接 parent。host-owned child、external child 或仅有相同 parent 元数据的 Agent 不获得该权限。
- cold resume 前验证持久化 descriptor 的 parent session 与当前 live parent 一致；恢复完成后再次
  验证 parent 仍是同一个 live instance，避免恢复期间 parent 被移除或替换。

### Live 与 cold delivery

- live target 根据其 activation 状态走上游 admission/steer/followup 路径：运行中的目标按最近
  step 边界接收消息；idle 目标开始新的 turn。
- 接受消息后返回其 durable message ID；保留上游的 content block、source 和 relay attribution
  形状。child 发给 parent 的 relay source 标识 child session，并带上游规定的文本前缀。
- target 不在内存时，仅在其历史证明它属于该 direct parent 且显式标记为 continuable 时执行
  cold resume。恢复后仍通过同一 admission 路径投递；不创建 external provider activation。
- 若子会话在自己的描述符之前独立选择了 agent preset，而当前运行时没有可恢复的 preset 投影，
  返回 `NOT_RESUMABLE`，不使用默认组合替代。
- 取消只在消息被目标 inbox 接受之前生效。接受后取消调用方等待不得撤回已接纳的消息。

### 失败与资源所有权

- 授权、parent 可用性、drain/closing 和不可恢复状态均显式失败；缺少 history/persistence/
  resume 能力不返回成功形状或空结果。
- cold materialization 后的 admission/append 失败由 runtime 释放它创建的 activation。
- 清理故障须记录诊断，但不能覆盖原始投递/admission 错误。
- lifecycle 与 ownership 仍只由 `SubagentRuntime` 管理；Session history reader 不拥有 Agent，
  不创建 activation，也不更改持久化事件。

## 错误语义

采用可检查稳定 `Code` 的 subagent 领域错误，沿用上游 sendMessage 实际使用的语义：

| Code | 适用情形 |
|---|---|
| `UNAUTHORIZED` | sender 不再是准确 live instance、目标非 direct child，或 child 不是 resident continuable child |
| `PARENT_UNAVAILABLE` | child 到 parent 投递时 parent 已不可用，或 parent inbox 拒绝 admission |
| `DRAINING` | parent/相关子树正 drain，操作未被 admission |
| `ACTIVATION_CLOSING` | 目标 activation 正在关闭，消息未被接受 |
| `NOT_RESUMABLE` | 历史不可用、continuation descriptor 缺失/无效，或目标不满足冷恢复条件 |
| `NOT_CONTINUABLE` | 已知的 external resident 不接受后续输入；本地 one-shot 不获得续跑权限 |
| `INPUT_CLOSED` | 接收方已开始提交或已提交结构化结果，不再接受输入 |
| `MODEL_DOES_NOT_SUPPORT_IMAGES` | 直接子代理的固定模型明确不支持图片输入 |

锁定上游区分非 resident child 越权上行 (`UNAUTHORIZED`)、不可恢复的冷历史 (`NOT_RESUMABLE`) 与
external resident 拒绝 follow-up (`activation.ts` 的 `requireLocalActivation` 返回 `NOT_CONTINUABLE`)。调用方取消保持可识别的
cancellation 结果，不得映射为上述错误。错误 message 与 cause 在上游有稳定判据的路径上也应
由测试锁定；其他底层 persistence 异常保留诊断链。

## 验收判据

以锁定 `continuation.spec.ts` 的相邻 Agent 投递、continuation 和 lifecycle/error 判据为行为基线，
至少覆盖：

1. stale/replaced sender、错误 parent、非 direct child、host-owned child 与 external child 的拒绝码。
2. live child/parent 的 direct delivery、运行中与 idle 两种状态、返回 message ID 和 source attribution。
3. 冷历史折叠、inherited prefix 排除、parent 校验、显式 continuable opt-in、恢复后 parent recheck；
   one-shot、缺 descriptor、损坏历史及不支持恢复均不能误投递。
4. admission 被拒绝、drain/closing 与父代理失效的对应 code；取消在 inbox 接受前/后的精确截止行为。
5. cold resume 创建的资源在投递失败时释放；清理异常不替代原始错误。
6. live 与 cold history 路径、SessionPersistence read handle 在成功/失败/取消时均正确释放。
7. AgentLoop 与 SessionQuery 的目标 Release 测试通过；reference-lock 无漂移，差异账 lint 与
   `git diff --check` 通过。

测试优先迁移上游 `continuation.spec.ts` 中相邻 Agent delivery、cold resume 与错误语义判据，
使用现有 AgentLoop fake 和真实 SessionPersistence 验证关键冷路径；不依赖 API key、外部 provider
或真实模型服务。

## 差异账与里程碑

- 实施时由 `porting/scripts/diff_register.py` 更新机器可读差异源，并由脚本生成
  `porting/02-differences.md`；不得手工编辑渲染表。
- N037 继续为 `gap`。完成本切片后，roadmap §835 只记录 `sendMessage` 的范围、目标测试实测数、
  差异账检查结果及仍未移植的 host/browser `prompt` 与 provider 外部消息通道。
- 不因本切片扩大 N016、N036、ACP 或 N008 的状态声明。
- 实施计划和 roadmap 使用中文；规格经用户审阅批准后再制定实施计划，计划确认后才开始 TDD 实现。
