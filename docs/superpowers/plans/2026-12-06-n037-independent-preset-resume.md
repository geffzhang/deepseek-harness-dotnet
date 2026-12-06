# N037 独立 preset 冷恢复实施计划

> **For agentic workers:** 执行时使用 `subagent-driven-development` 或 `executing-plans`，逐项记录 RED、GREEN 与提交。未勾选项尚未实施。

**Goal:** 父代理首次向冷子代理投递消息时，恢复该子代理独立选择的最新 preset，使实际模型请求中的工具和提示词与上游一致。

**Architecture:** 会话投影回答“当前选择是什么”，首个自有 descriptor 之前的事件回答“是否独立选择”。可信的宿主注册负责“如何装配”，沿用现有 setup、失败回滚和消息接受截止点；不把配置或工具实现放进会话日志。

**Tech Stack:** .NET 11、Cordis 作用域、Session.Projection、JSONL、xUnit v3/VSTest。

**执行记录：** 已完成；数字与剩余范围见[路线图 §836](../../../porting/05-roadmap.md)。
Task 2 和 Task 3 的作用域、清理与模型输入判据合并到 `DesktopPresetResumeTests`，使用真实宿主而非测试工厂。

## 全局约束

- [批准的设计](../specs/2026-12-06-n037-independent-preset-resume-design.md)；上游锁定 `687f282e8625c6b8d11ff58211a90524be2e4317`。
- 不更改已发布的 descriptor wire shape；不新增选择事件、热切换接口、外部 provider 消息通道或浏览器入口。
- 先验证失败用例再修改生产代码；各项目 Release 测试串行运行，避免 Windows 上的共享 DLL 占用。

### Task 1：从同一份历史得到 preset 投影

**位置：** 新建 `src/Dsh.AgentLoop/AgentPresetProjectionUnit.cs`、`test/Dsh.AgentLoop.Tests/AgentPresetProjectionTests.cs`。沿用 `SubagentCatalogProjectionUnit.cs` 的插件事件读取方式，以及 `src/Dsh.Session.Projection/ProjectionUnit.cs` 的投影协议。

- [x] 添加参数化测试，分别覆盖空头、仅创建头、两次选择覆盖头、无关事件保持状态、选择事件的错误字段 `name`。同时用内存和 JSONL 恢复出的 payload 验证 `data.agentPreset`。断言最后状态而非事件数。
- [x] 运行 `dotnet test test\Dsh.AgentLoop.Tests -c Release --filter FullyQualifiedName~AgentPresetProjectionTests`；先确认缺失投影导致失败。
- [x] 实现 key `agentPreset`、版本 `1`、状态和 wire view 均为 string 或 null。`Init` 从 `header.AgentPreset` 取值，`Apply` 遇到合法选择替换状态；遇到畸形选择显式报错。通过注册的投影实现对 history reader 返回的同一快照求值，不二次打开持久化句柄。保留投影未注册与投影求值成功的区别。
- [x] 重跑定向测试，确认执行数非零、无失败后独立提交。

### Task 2：在子作用域装配可信 preset 定义

**位置：** 新建 `src/Dsh.AgentLoop/AgentPresetComposition.cs` 和 `test/Dsh.AgentLoop.Tests/AgentPresetCompositionTests.cs`；生产服务装配入口为 `src/Dsh.Desktop.Host/DesktopHost.cs`，宿主装配回归放入 `test/Dsh.Desktop.Host.Tests`。不要在消息运行时维护第二份配置表。

- [x] 编写双作用域用例：父 preset 提供 `coding_only`，目标 preset 提供 `reviewing_only` 和一段独有提示词。子会话装配后只暴露目标 preset 的工具，父保持原样；另测挂载到一半抛错时注册回收。用既有工具注册与 prompt section 机制，不用字符串列表替代真正的工具。
- [x] 运行 `dotnet test test\Dsh.AgentLoop.Tests -c Release --filter FullyQualifiedName~AgentPresetCompositionTests`，确认 RED。
- [x] 提供宿主级、可注销的具名定义注册，以及仅作用于本次子 setup 的装配入口。查找按 ordinal；历史中的名称只能选已登记定义，不得解释为路径或插件加载指令。先验证作用域能隔离父 preset 独有的工具和 prompt；若现有 scope 自动合并父注册，用实际请求的反例驱动最小隔离变更，不能仅挂载新工具。
- [x] 在 Desktop Host 注册投影和组合服务，通过同一生产注册入口安装测试定义；不内置测试用的 `coding` 或 `reviewing`。用宿主测试确认可解析服务并成功使用宿主登记的定义，而不只是断言服务非空。
- [x] 重跑上述定向测试，再单独运行 `dotnet test test\Dsh.Desktop.Host.Tests -c Release`；确认无失败后提交。

### Task 3：接入冷恢复并以真实模型输入验收

**位置：** 修改 `src/Dsh.AgentLoop/SubagentMessaging.Resume.cs` 和 `test/Dsh.AgentLoop.Tests/SubagentMessagingResumeTests.cs`。保留现有 `SessionHistoryReader` 的 live-first 与关闭语义。真实持久化测试复用 `RestoresPersistedSettingsAndAppliesOverridesOnlyToTheChildScope` 的 JSONL 配置。

- [x] 用正确的 `agentPreset` 字段替换旧夹具里的 `name`；保留缺投影时 `NOT_RESUMABLE` 的回归。加入真实 JSONL 历史：创建头 `coding`、自有选择 `coding`、descriptor、随后选择 `reviewing`。在模型适配器捕获第一次恢复请求，断言 `reviewing_only`、目标提示词和 descriptor persona 同时出现，`coding_only` 和被禁止工具均不出现。
- [x] 增加边界用例：独立选择曾与父同名，但父已换配置且原启动 provider 已卸载；只有头值、仅继承选择、仅 descriptor 后选择，都应沿用父组合。记录恢复前后选择和 descriptor 数量，证明读取不会重复写入。
- [x] 运行 `dotnet test test\Dsh.AgentLoop.Tests -c Release --filter FullyQualifiedName~SubagentMessagingResumeTests`；确认独立成功路径因旧的无条件拒绝而 RED。
- [x] 用 Task 1 和 Task 2 替换无条件拒绝：先做既有 lineage/descriptor 检查；独立标记为真才读取投影并装配最新配置，再调用现有 persona/tool-filter setup。其余路径绕过新服务。维持固定的模型选项及取消检查；任何异常沿现有回滚路径保留 cause。
- [x] 逐个注入投影不可用、定义未知、装配中途失败，断言错误码、零投递、零模型请求、无 resident child，父作用域不变。重跑上述定向测试并提交。

### Task 4：回归与验收记录

- [x] 串行运行以下命令。每个测试项目记录本次真实通过/失败/跳过数，不沿用之前的 841。

  ```powershell
  dotnet test test\Dsh.AgentLoop.Tests -c Release
  dotnet test test\Dsh.SessionQuery.Tests -c Release
  dotnet test test\Dsh.Session.Persistence.Tests -c Release
  dotnet test test\Dsh.Desktop.Host.Tests -c Release
  ```

- [x] 用 `porting/scripts/diff_register.py update N037` 更新真实测试落点和已验证范围；由脚本生成表格。更新 `porting/05-roadmap.md`。只有真实模型请求、失败清理及宿主装配全部通过才移除独立 preset 冷恢复缺口；N037 整体仍为 `gap`。
- [x] 执行 `python porting\scripts\diff_register.py check`、`git diff --check`、`git -C ..\deepseek-harness rev-parse HEAD`；要求零 hard errors、无空白错误、与锁定 SHA 完全一致。提交验收记录，不推送。
