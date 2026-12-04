# N016 本地子代理 activation 未耐久失败归因设计

## 背景

本仓的本地 activation 在结算时从孩子自己的 session suffix 捕获最终输出和 durable
stop reason。`SubagentRunResult.Capture` 目前只读取这段耐久事件；因此，如果驱动器发出了
`agent/error`，但后续没有成功提交可代表失败的 `turn/end`，结果投影无法区分这次活失败。

行为基线锁定在 `deepseek-harness` commit
`687f282e8625c6b8d11ff58211a90524be2e4317`，对应
`packages/subagent/subagent/src/activation.ts` 中的 `observeLocalFailure` /
`captureLocalResult`，以及 `packages/subagent/subagent/src/manager.ts` 中的本地结算判定。
上游以 activation 内部的 `failureAt` 保留尚未被耐久终点表示的失败。本设计落实这一局部
行为，不扩展为完整 `subagents` 服务。

## 目标

- 对每个本地 activation 观察其精确 child 的 `agent/error` 和同一 Session 的 `turn/end`。
- 只有失败之后提交的 durable `turn/end` 才能取代活失败状态。
- 在结果捕获时，将仍未被 durable 终点表示的失败投影为 `SubagentStopReason.Error`。
- 失败仍未表示时，即使 inbox 有排队输入，也允许本地 activation 自然结算；没有活失败时，
  保持现有“排队输入阻止自然结算”的行为。
- 将订阅生命周期绑定到 activation，避免启动回滚、自然结算或显式关闭后遗留监听器。

## 非目标

- 不向公开 `SubagentResult` 增加 `failureAt` 字段；它是结算实现细节。
- 不改变 SDK `session/wait` wire shape、ACP、N008 或 `SdkWaitFailureTable` 的语义。
- 不为外部 provider、冷恢复 activation 或完整上游 `subagents` API 增加行为。
- 不把 `WhenIdleAsync` 或 agent 状态本身当成失败证据。

## 行为契约

每个 activation 持有一个可空的失败 offset。收到属于精确 child 实例的 `agent/error` 时，
记录该 child Session 当时的 `Session.Seq`。该值是日志长度，即下一条事件将取得的序号，
而不是失败事件序号。

只有属于同一 Session 实例、类型为 `turn/end` 且 `event.Seq >= failureAt` 的事件，才清除
失败 offset。其他 child、其他 Session、其他事件类型以及 offset 之前的终点都不改变它。
比较使用日志事件序号与失败时记录的日志长度，因此紧随失败成功提交的 `turn/end` 可以清除
标记；若终点提交失败而没有对应耐久事件，标记保留。

结果捕获仍先按 activation suffix 选取输出和 durable terminal reason。若捕获时仍有
`failureAt`，stop reason 覆盖为 `Error`；若标记已由后续终点清除，则以现有 durable suffix
映射为准。对外结果形状保持不变。

自然结算仍要求孩子处于 Idle，并继续等待其 live descendants。若 `failureAt` 仍存在，
排队 inbox 不再阻止结算；这是锁定上游的明确行为。没有活失败时，现有 parked input 门槛
不变。失败状态被设置或清除时都唤醒结算观察器，使其重新判断 readiness。

## 设计与生命周期

采用 activation-owned tracker，不增加全局失败表或第二份 live-agent registry。tracker 只
保存失败 offset、串行化状态访问，并持有本 activation 的两个事件订阅。

事件订阅必须在 initial followup 投递前建立，避免 child 快速运行并在订阅安装前失败。
若 initial followup 失败，启动回滚释放订阅并沿用现有 handle 清理及原始异常传播。activation
关闭时，tracker 保持工作到最终 session suffix 捕获完成，然后移除订阅；不改变现有结果
捕获失败与 handle 清理失败的报告边界。

回调以 child 对象引用和 Session 对象引用过滤归属。状态读取、设置和清除需要同步保护，以
适应本仓事件回调与结算异步续体之间的并发。失败 offset 状态变化会唤醒结算观察器。

结果投影通过内部参数或同等的窄接口接收“仍有活失败”状态；不得将失败异常本身或 offset
泄露到公开 `SubagentResult`。

## 考虑过的方案

1. **只在结果捕获时检查 session suffix**：无法发现未耐久化的 `agent/error`，不能满足目标。
2. **每个 activation 私有 tracker（采用）**：状态、订阅和清理都与精确 activation 同寿命；
   不引入全局查找表。
3. **复用/扩展全局 SDK wait failure table**：该表服务于 session wait 的失败传播，生命周期
   和所有权边界不同；复用会扩大此改动范围并引入不必要的跨 activation 状态。

## 验证

增加聚焦的 Release 测试，覆盖：

- 有 `agent/error`、无后续 durable `turn/end` 时结果为 Error。
- 同一 Session 的后续 `turn/end` 达到 offset 门槛时清除活失败，并以 durable suffix 决定结果。
- 不同 child、不同 Session、非 `turn/end` 事件或过旧 `turn/end` 不清除该 activation 的失败。
- 未表示失败允许 activation 在 parked inbox 存在时结算；无活失败时 parked inbox 仍阻止结算。
- 观察器在 initial followup 前已安装；启动回滚及最终捕获后释放事件订阅。
- 现有输出、durable stop reason、handle 清理和并发关闭行为不回归。

运行定向 `Dsh.AgentLoop.Tests` Release 测试，并执行差异账检查与 `git diff --check`。
更新 N016 对应证据，整体状态继续保持 `gap`。
