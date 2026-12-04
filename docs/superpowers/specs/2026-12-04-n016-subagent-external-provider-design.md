# N016 Subagent External Provider 生命周期设计

## 状态

设计已由用户批准，待规格审阅。本文仅定义一个可注册 external provider 的 activation
生命周期；不代表完整上游 `SubagentRuntime` 方法表已移植。

## 背景与行为基线

行为源是 `deepseek-harness`，锁定 commit
`687f282e8625c6b8d11ff58211a90524be2e4317`。本仓采用 TypeScript → C# 的行为等价重写，
目标框架为 .NET 11.0，并持续与锁定上游同步。

当前 [SubagentRuntime.cs](../../../src/Dsh.AgentLoop/SubagentRuntime.cs) 只创建本地 child
Agent：activation 持有精确 `AgentHandle`，捕获 Session suffix 作为结果，并在自然结算或
显式关闭时释放句柄。`SubagentLifecycle` 与 [SubagentWaiter.cs](../../../src/Dsh.AgentLoop/SubagentWaiter.cs)
已追踪本地后代 materialization、lineage、settlement 与 wait。provider registry 和 external
run 尚不存在。已完成的本地 `failureAt` 单独登记为 N036；该行为不是本设计的实现范围。

上游行为主要由以下锁定文件与测试裁决：

- `packages/subagent/subagent/src/index.ts`：`SubagentRuntime` provider 注册和服务入口。
- `packages/subagent/subagent/src/manager.ts`：external start、resident ownership、wait/drain、
  结果结算与清理。
- `packages/subagent/subagent/src/catalog.ts`：external child 的 durable membership。
- `packages/subagent/subagent/src/lifecycle.ts`：activation start/end 观察事件。
- `packages/subagent/subagent/src/types.ts`：`SubagentProvider`、`SubagentRun`、
  `SubagentActivation` 与 start request 契约。
- `packages/subagent/subagent/tests/external-activation.spec.ts`、
  `external-lifecycle.spec.ts`、`run-settlement.spec.ts`：行为验收。

## 目标

- 允许宿主按名称注册 external provider，并以 provider 启动一次非本地执行。
- 将 external run 纳入与本地 activation 共用的身份、父级 lineage、wait、interrupt、drain、
  result 和 dispose 生命周期；不得伪造 `IAgent` 或 `Session`。
- 保持启动取消、发布、结果可见与资源清理的先后次序符合上游。
- 覆盖 parent/caller 两种 delivery：parent delivery 记录 external catalog membership 并在
  结算时发送 notice；caller delivery 只返回结果。
- 把上游 external activation 的可观察行为锁进 C# 测试，保留差异台账中未解决的其他 gap。

## 非目标

- 不实现具体 ACP、子进程或其他生产 provider；provider 是可替换 seam，测试使用 fake。
- 不在本切片移植 `sendMessage`、`prompt`、`listChildren`、`listDescendants` 等独立 API。
- 不把 external run 注册为 AgentRegistry entry，也不构造合成 Agent/Session。
- 不把 SDK handler 的 server-owned session 表、`shutdown` 所有权或 ACP/N008 纳入本设计。
- 不改变本地 activation 已有的 `StartLocalAsync`、结果投影与 `failureAt` 语义。

## API 与所有权

保持现有 `ISubagentRuntime` 合约不变，避免给既有实现者增加必需成员。新增独立的
provider/activation 契约，由 `SubagentRuntime` 实现并在同一 Context service 下提供：

- `ISubagentProvider` 至少声明唯一 `Name`、start-time `Capabilities`，并实现 external
  `StartAsync`。
- Provider registration 为 effect-scoped；同一运行时重复名称显式失败。卸载 provider 只
  阻止新启动，不撤销已接受的 run。
- `SubagentStartRequest` 保留上游外部执行所需输入：精确 live parent、prompt、cwd、label、
  可选 Agent 选项、output schema、depth limit 与能力约束。Runtime 在调用 provider 前执行
  能力和输入校验，并解析最终 cwd。
- Provider 返回 `SubagentRun`：稳定 ID、`Task<SubagentResult>` 和幂等 `DisposeAsync`。
  ownership 在返回成功后转移给 Runtime；provider 不接收 AgentHandle，也不拥有本地 Session。
- 既有 `SubagentActivation` receipt 扩展为可代表本地或 external activation，向调用方提供
  child ID、终态 Result 与精确且幂等的 Dispose。
- 新增的 provider/activation API 是 additive surface；实现前检查公共 API 兼容性，不以
  扩展现有 `ISubagentRuntime` 必需成员作为捷径。

## 生命周期与数据流

### 启动及发布

1. Runtime 校验 provider 存在且支持请求的能力，校验 parent 是注册表中的同一活 Agent，
   并拒绝无效请求。
2. 建立 parent materialization/ownership hold，解析 cwd，向 provider 发起 start。
3. provider start signal 受 caller cancellation 与 parent drain 约束，覆盖启动直到发布。
   若 start 失败，provider 必须先清理尚未发布的部分资源再拒绝；Runtime 保留原始失败。
4. Provider 返回 run 后，Runtime 验证 child ID 不与本地 Session 或其他 resident external
   run 冲突。若取消、parent 身份失效、drain 或 ID 检查阻止发布，Runtime dispose 已返回
   的 run，再以原始准入失败拒绝，不留下 catalog/event。
5. 对通过检查的 run，Runtime 在共享生命周期中登记其身份、精确父级 lineage 和资源句柄，
   再发布 start 观察事件。`delivery=parent` 在发布期间追加一次 durable external catalog
   membership（上游 `subagent/catalog` version 2，含 child identity、external mode、label
   与创建时间）；`delivery=caller` 不追加。
6. 发布完成后 caller cancellation 与 run 脱离；后续停止由授权 interrupt、parent drain 或
   activation dispose 驱动。caller 不能因取消等待结果而意外杀死已接受工作。

### 等待、打断与排空

- `WaitForChildren` 将 external run 与本地 descendants 一样计入；返回值继续表示本次是否
  join 过工作，宿主仍据此重查 parent 的 idle/sequence。
- `Interrupt` 先验证 direct-parent 或 live-ancestor authority，然后发出该 run 的取消请求；
  它不等同于释放资源。重复 interrupt 不产生重复取消副作用。
- `DrainDescendants` 先关闭指定 parent 树下的新 materialization，再取消并 join 该树中已接受
  的 external activations，等待资源释放。其他 parent 树继续运行。发布前再次校验 admission
  和 parent identity，避免 drain/parent detach 与 provider start 竞态后泄漏未发布 run。
- 生命周期状态必须有单一权威来源；本地 Agent 与 external run 作为不同 execution resource
  挂在同一 activation ownership/ancestry 模型中，waiter 不合并两份互不协调的 resident 表。

### 结算和结果

- Provider 的 child-level 失败通过 `SubagentResult.StopReason = Error` 表达；无法映射为
  stop reason 的 infrastructure fault 显式失败，不能伪装成成功结果。
- 一旦 run 结算，Runtime 恰好 dispose 该 run 一次，并等待 cleanup。Activation receipt 的
  Result 只有在结果和必要的结算副作用完成后才可见。
- `delivery=parent` 结算时创建并投递现有
  [SubagentSettlementMessage.cs](../../../src/Dsh.AgentLoop/SubagentSettlementMessage.cs)
  所表示的 notice，保留 output、structured result 与 diagnostic；`delivery=caller` 不向
  parent inbox 投递 notice。
- Start/end lifecycle event 各发布一次，并以 run ID 配对；事件保留 provider、child ID、
  local=false，终态事件另含 stop reason 和可用的最终助手输出。Catalog membership 记录创建
  事实，activation 结束不删除该耐久成员；settlement updates 不重复写 catalog。
- Cleanup failure 通过 Dispose 显式报告，不能覆盖已捕获的 Result。若 result 本身是
  infrastructure fault，receipt Result 在 cleanup 后拒绝；错误对象和 disposal 错误不可被
  成功形状的默认结果吞掉。

## 错误与并发边界

- Provider 在 start 成功返回 run 前拥有部分启动资源，必须自行回滚 start rejection。
- Run 返回后所有权转给 Runtime；Runtime 负责 ID collision、发布失败、interrupt、自然结算与
  drain 的 exact-once cleanup。
- Caller cancellation 在发布前保持有效：Runtime 等待 provider/run cleanup 完成后再完成失败的
  start 调用。发布后 signal 解除关联，单纯取消 caller 等待不触发 run cancellation。
- Provider 可并发处理不同 activation；一个 run 的结果、取消、cleanup 或 disposal fault
  不得串扰 sibling。
- 同一 activation 的并发 Dispose 共用同一完成任务；结果状态和资源释放状态分别表达，cleanup
  异常不覆盖已捕获终态。
- Teardown 错误中不得向父 notice 或普通日志泄露 provider 的敏感原始 payload；保留可诊断的
  stop reason 和 diagnostic。Provider-authored diagnostic 最多 4096 UTF-8 bytes，且不包含
  tool input、文件内容、环境值、凭据或原始协议 payload。

## 验收判据

以锁定上游 `external-activation.spec.ts`、`external-lifecycle.spec.ts` 与
`run-settlement.spec.ts` 的行为为基准，至少覆盖：

1. Provider 注册、重复名称、缺失 provider、能力拒绝及注册卸载后的行为。
2. 精确 parent、cwd 解析、request/options 传递、provider start 并发独立性。
3. 启动期间取消：provider signal 被取消、cleanup 未完成前 start 不结束、不得发布身份或副作用。
4. 已发布后 caller cancellation 不取消 run；interrupt/dispose 则以正确 authority 取消一次。
5. Provider 返回 ID 与本地 Session 或其他 external run 冲突时释放 run 并拒绝发布。
6. parent 与 caller delivery 的 catalog、通知、start/end event 数量和持久化顺序。
7. child-level Error 结果、infrastructure rejection、structured/diagnostic 保留、结果先于/晚于
   cleanup 的各档行为。
8. 重复 Dispose、cleanup failure、结果保留、外部 run 直到 cleanup 完成前阻塞 wait/drain。
9. 指定 parent drain 只影响其 descendants；并发 materialization 被挡住；无关 sibling parent
   保持可运行。
10. 本地 activation 与 external run 并存时的 ancestry、wait/drain 收敛行为。

测试使用 deterministic fake provider，不要求 API key、ACP 服务或真实子进程。运行
`Dsh.AgentLoop.Tests` Release；wait/SDK integration 若改动则同时运行 `Dsh.Sdk.Tests` Release。
另运行 `porting/scripts/diff_register.py check` 与 `git diff --check`。

## 差异账与交付

- N016 维持 `gap`，不能因本切片而标记整体 resolved。
- 更新 N016 的 title/what/decision，使其描述当前仍未闭合的 SDK/subagent service 契约，而
  不再声称七个 handler 全部未实现；区分已落的 SDK handler、本地 activation/`failureAt`
  （N036）和仍缺的 provider/external lifecycle，N016 保持 `gap`。
- 保持 N036 独立，不把本地 `failureAt` 重复登记到 N016。
- 用 `porting/scripts/diff_register.py` 更新机器账并 render `02-differences.md`，不手改生成表。
- 实施计划与规格使用中文；实现完成后 roadmap 记录具体切片、测试数与残余 gap。
