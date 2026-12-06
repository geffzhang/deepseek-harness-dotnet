# N037：冷恢复独立选择了 preset 的子代理

参照 `deepseek-harness` 的 `687f282e8625c6b8d11ff58211a90524be2e4317`。
本切片只改变父代理通过 `sendMessage` 冷恢复本地 continuable 子代理的行为。不会新增选择 preset 的界面、热切换、外部 provider 消息通道或 host/browser `prompt`。

## 识别独立选择，与求当前值分开

从同一份只读会话快照作出两个判断：

1. 按现有流程验证发送者、直接父子关系和 continuable descriptor。跳过继承前缀；仅当子会话首个自有 descriptor **之前**出现 `agent-preset/selected`，才进入独立恢复。仅有创建头、继承事件或 descriptor 后的选择，都不能改变父级组合的继承规则。
2. 对独立恢复读取 `agentPreset` 会话投影。上游投影版本为 1：以创建头中的 `agentPreset` 或 null 初始化，按顺序应用 `agent-preset/selected` 的 `data.agentPreset`。例如创建时是 `coding`，后来选择 `reviewing`，恢复的是 `reviewing`。创建头不是投影不可用时的后备值。历史数据不是可执行的 preset 定义。

## 装配与失败语义

- 在子代理作用域从宿主可信的 preset 定义装配实际工具和提示词，再应用 descriptor 的 persona 和工具限制。不能用在父工具集上做名称过滤来模拟独立组合：子代理可能需要父代理根本没有的工具。不得向父作用域注册工具或改写父提示词。
- 冷恢复不需要原来负责启动子代理的 provider 仍然注册；模型调用仍使用 descriptor 固定的 provider/model/reasoning。恢复不追加选择事件或 descriptor。
- 保留既有 `NOT_RESUMABLE` 边界：缺少有效投影或不能装配目标配置时，不使用默认 preset，不插入消息；清理部分创建的作用域和 handle，保留原始失败原因。父实例校验、取消和收件箱接受截止点不变。

## 验收

使用真实 JSONL 历史、不同的父子工具与提示词、记录请求的模型适配器。断言首个恢复请求的工具 schema 和 system 消息，不能只断言 preset 名称：

| 历史或故障 | 可观察结果 |
|---|---|
| 创建时 `coding`，投影后来变为 `reviewing` | 子请求只见 `reviewing` 配置，并遵守 descriptor 限制；父配置不变 |
| 独立选择时与父同名，之后父组合改变、启动 provider 卸载 | 子仍使用自己的选择；不重复写选择或 descriptor |
| 仅继承前缀中有选择、仅创建头有值，或首次自有选择晚于 descriptor | 继续使用当前父组合，不误触发独立恢复 |
| 投影缺失、配置未注册或在装配中失败 | `NOT_RESUMABLE`，无模型请求、无已接收消息、无残留子代理 |

上游行为判据见 `packages/subagent/subagent/tests/continuation-presets.spec.ts`，投影定义见 `packages/preset/agent-preset-registry/src/session.ts`。现有 [sendMessage 恢复测试](../../../test/Dsh.AgentLoop.Tests/SubagentMessagingResumeTests.cs) 中模拟选择事件应使用真实字段 `agentPreset`，不应把测试数据里的 `name` 变成新的兼容协议。
