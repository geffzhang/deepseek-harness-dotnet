# N037：Host/browser `subagents/prompt` 实施计划

> 验收范围：Host 内已认证 peer 到真实 JSONL；不含浏览器网络监听器。结果及限制见[路线图 §837](../../../porting/05-roadmap.md)。错误映射通过生产 RPC 分派验证；稀有的运行时拒绝由测试适配器在入队前注入，不等同于逐项制造真实的关闭或容量竞争。

**目标：** 浏览器通过真实的一元 RPC 将用户输入投递给可继续的直接子代理；回执证明收件箱已接受消息，不代表模型已经回答。

**边界：** 锁定上游 `687f282e8625c6b8d11ff58211a90524be2e4317`。线路名是复数 **`subagents/prompt`**；请求验证错误文案使用单数 **`subagent.prompt`**。本轮不增加 UI、不开放模型工具、不实现外部 provider 的消息通道，也不改变模型发起的 `sendMessage`。

## 1. 固定 RPC 线路与可信身份

- [x] 对照上游 `packages/subagent/subagent/src/control-types.ts`、`control.ts`、`tests/control.spec.ts`，以及 `packages/api/session-controller/tests/session.client.spec.ts` 的请求样本；在 `test/Dsh.Rpc.Host.Tests` 加入经真实 descriptor、参数准入、receiver 分派的一元调用测试。先证明端点不可用。下例是方法的业务参数，不是传输信封：

  ```json
  {"requestId":"req-1","parentSessionId":"parent","childSessionId":"child","mode":"continuable","delivery":"queue","content":[{"type":"text","text":"continue"}],"clientTimeZone":"UTC"}
  ```

- [x] 沿 `src/Dsh.Rpc.Contract/RemoteMethodCatalog.cs` 查明实际 descriptor 的装载源，在该源登记方法；按 `src/Dsh.AgentLoop/LlmRemoteServiceAdapter.cs` 的显式绑定模式暴露 `subagents.remote`。不替换 `subagents` 服务。逐项测试空 ID、错误 discriminator、未知 delivery、非法时区，断言错误 envelope 和零投递。
- [x] 从宿主认证到 `src/Dsh.Rpc.Host/RemoteInvocationExecutor.cs` 跟踪调用者身份。已有 invoker 只收 descriptor、arguments、signal；若没有身份通道，增加只供需要身份的方法实现的上下文接口，保留原接口。非 owner 的 principal 必须来自可信调用上下文；owner 省略 principal。用两次并发的不同身份调用验证不串号，客户端提交 `principal` 不得改变身份。

## 2. 让用户来源经过 JSONL 往返

- [x] 在 `test/Dsh.Session.Json.Tests/MessageSourceBridgeTests.cs` 先写真实 user message 编码/解码测试：普通用户消息不变；浏览器输入保留 `kind: "user"`、`rpcId: "req-1"`、可选的规范化 `clientTimeZone` 与可信 principal。缺席字段不写为 null。
- [x] 接入 `src/Dsh.Ai/Messages.cs`、`src/Dsh.Session.Json/MessageJson.cs` 和 `MessageReader.cs`。保留现有无字段用户来源及未建模字段的往返行为；不伪装为 `AgentMessageSource`。用 `src/Dsh.Tools/ClientTimeZone.cs` 与上游用例核对 UTC、IANA 时区、空白、未知名称；只在行为一致的部分复用。

## 3. 在同一收件箱实现显式 queue/steer

- [x] 在 `test/Dsh.AgentLoop.Tests` 增加 live/cold × queue/steer 用例，覆盖正在运行的子代理上 queue 仍指向 `nextTurn`、空闲或刚恢复的子代理上 steer 仍指向 `nextStep`。对照上游 `tests/continuation.spec.ts`，用入队事件及其持久化 `inbox/splice` 断言 target、内容、来源、ID。不加 `Agent … sent a message:`；请求关联 ID 和收件箱 message ID 分别断言，不从客户端 requestId 推导重试去重。
- [x] 在 `src/Dsh.AgentLoop/SubagentMessaging.cs` 与 `SubagentMessaging.Resume.cs` 提取共用的直接子代理准入与恢复部分。模型消息保留原方向、来源、前缀和自动投递策略；宿主入口只向下投递、不复用模型身份。保持精确父实例校验、并发冷恢复一次、结构化输入关闭、图片能力校验、失败回滚。
- [x] 核对上游冷恢复容量默认 **8** 与当前生命周期的容量计数。用同一父代理的已占配额覆盖“已有 resident 接收成功、需要冷恢复被拒”；容量必须与已有 activation 的占用一致，不另建只统计 RPC 的计数器。测试 drain、父实例替换、取消与首次入队竞争；已接受消息不因后续取消被撤回。

## 4. 图片准入与稳定错误

- [x] 以 `src/Dsh.Sdk/SdkPromptContent.cs`、`SdkDirectoryImageStore.cs` 为复用入口，核对浏览器图片字段和 SDK 字段后转换。文本请求不查图片存储；混合请求先校验全批，再按输入顺序保存图片、还原文本/图片次序。拒绝客户端自造的持久引用。不把 `Dsh.Ai/AttachmentStore.cs` 的路径登记误当作图片准入，不让 AgentLoop 反向依赖 SDK。
- [x] 在 Desktop Host 装配适配器。使用文本、两张图片、文本的请求测试顺序及真实持久引用；非规范 base64 不调用存储，缺存储或批量失败均不投递；文本模型拒收图片。区分“未投递”和“已准入的附件被删除”，不承诺上游没有的附件回滚。
- [x] 按上游 `rejectPrompt` 的表逐项测试：取消 → `gateway/cancelled`；附件错误或模型不支持图片 → `subagent/attachment-invalid` 并带 reason；非直接子代理 → `subagent/unauthorized`；缺恢复状态 → `subagent/not-resumable`；drain、关闭、容量或暂不可用 → `subagent/delivery-unavailable`；其他失败 → `gateway/internal`，不外泄异常。无 live 父和非法时区在投递前分别返回 `subagent/parent-unavailable`、`subagent/invalid-time-zone`。

## 5. 跨层验收

- [x] 在 `test/Dsh.Desktop.Host.Tests` 通过生产 RPC 分派发出上述请求，不直接调用 runtime 代替端点。核对成功结果仅含 `{ "messageId": "…" }`，与实际收件箱和 JSONL 中的消息 ID 相同。验证一次 guest 图片成功、一次 owner 文本成功、非法附件和入队前取消均无用户消息。
- [x] 先跑新用例并确认 RED → GREEN，再串行运行下列 Release 项目，逐一记录实际测试数、失败、跳过：

  ```powershell
  foreach ($p in 'Dsh.Rpc.Host.Tests','Dsh.Session.Json.Tests','Dsh.Sdk.Tests','Dsh.AgentLoop.Tests','Dsh.Desktop.Host.Tests') {
      dotnet test "test\$p" -c Release --no-restore
      if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
  }
  ```

- [x] 用 `porting/scripts/diff_register.py update N037` 写入真实测试名并生成差异表，记录到 `porting/05-roadmap.md`。只有真实 RPC 到 JSONL 的验收通过才移除 host/browser prompt 缺口；外部 provider 消息通道仍为 `gap`。最后运行 `python porting\scripts\diff_register.py check` 与 `git diff --check`，不推送。
