# 19 — Gateway 一元端点清单 ＋ 流分发路径（两张表）

**产出日期**：2026-11-22
**目的**：补齐 `18-rpc-carrier-assessment.md` 第七节列的"两个未完成项"中的第一个——
读完 `packages/api/gateway/src/index.ts`（1732 行），产出两张表，作为"要不要动工、怎么切"的依据。

**读法**：`index.ts` 全文扫过；核心路径（`invoke`／`stream`／`dispatchRpc`／`openWireStream`／
`prepareInvocation`／`cancellableStream`／`UplinkDecoder`／`remote-error-codes`）逐段细读。

---

## 表一：一元端点清单

### 1.1 对外契约面（`TypertGateway` 接口，只有 5 个成员）

| 成员 | 性质 | 说明 |
|---|---|---|
| `wireStream.open(...)` | **流载具适配器** | 载具唯一入口。签名 `(endpoint, payload, uplink, peer, signal) → Promise<AsyncIterable>` |
| `wireStream.failure(error)` | **流载具适配器** | 把异常折成 `{code, message, details}` |
| `hasLiveClient()` | 查询 | 是否有活跃 owner Client 事件流（唯一能应答 waterfall 的那种） |
| `registerRemoteEvents(source, host)` | 注册 | 注册应用选定的事件源，返回 disposer |
| `invoke(request)` | **一元出口** | 含 `namespace`／`method`／`args`／`peer`／`signal`；**不含载具假设**（注释原文："without assuming a carrier or response envelope"） |
| `stream(request)` | **流出口** | 同上，但返回 `AsyncIterable<unknown>` |

**⚠️ 关键：`invoke` 与 `stream` 是同一层的两个出口，都"不含载具假设"。**
载具的接入点是 `wireStream`——这是一个**可替换适配器**，注释明确写
*"Carrier adapter shared by WebSocket and in-process transports"*。

### 1.2 Gateway 自有的两个特殊端点（不走 Service 反射）

| 端点常量 | 值 | 走哪条出口 | 用途 |
|---|---|---|---|
| `REMOTE_EVENT_RESULT_ENDPOINT` | `$events/result` | **一元**（`dispatchRpc` 里特判） | Client 回传一次 waterfall 的三态结果 |
| `REMOTE_EVENT_STREAM_ENDPOINT` | `$events` | **流**（`openWireStream` 里特判） | Host→Client 的转发事件流（ready/emit/waterfall/cancel） |

**⚠️ 这两个端点在 `dispatchRpc`／`openWireStream` 的最前面被特判**，`claimsEndpoint()`
也会认它们。其余所有端点都走通用的 Service 反射路径。

### 1.3 一元调用的完整准入流水（`prepareInvocation`，10 步）

一元与流**共用**这一条流水，顺序不可换：

| # | 步骤 | 失败时的错误码 | 为什么在这个位置 |
|---|---|---|---|
| 1 | `endpointOf(namespace, method)` | — | 规范化成 `<ns>/<method>` |
| 2 | `assertPeerLive(peer)` | `gateway/peer-disposed` | 已死的 Peer 不该触发任何工作 |
| 3 | `resolveDescriptor(...)` | `gateway/definition-unavailable`／`ambiguous-endpoint` | 严格定义优先；**定义被撤回后禁止 SRC 回退** |
| 4 | `assertExactArguments(...)` | `gateway/arguments-invalid` | 精确键集（多一个少一个都拒） |
| 5 | `validateArguments(...)` | `gateway/arguments-invalid` | 按 descriptor 校验 |
| 6 | **访问控制**（非 owner 才走） | `remote-access/denied`／`gateway/lookup-failed` | **注释原文：`Access precedes lookup resolution, so a refused call activates nothing`** |
| 7 | `resolveReceiverContext(...)` | `gateway/context-not-found`／`context-unavailable`／`context-failed` | 解析出承载 Service 的 Context |
| 8 | `validateBinding(...)` | `gateway/binding-invalid`／`provider-mismatch` | 校验绑定的 namespace 一致 |
| 9 | 参数逐个 `resolveParameter(...)` | `gateway/lookup-not-found`／`input-invalid` | lookup 参数在此解析（**在访问控制之后**） |
| 10 | 构造 `GatewayInvocation` + 取方法 | `gateway/method-unavailable`／`signature-invalid` | 方法必须可调用 |

**第 6 与第 9 的顺序是本流水最重要的一条**：访问控制**先于** lookup 解析。
理由写在上游注释里——被拒绝的调用**不该激活任何资源**（lookup 可能触达外部）。

### 1.4 一元/流的唯一判决点

```ts
// invokePrepared（第 412 行）
if (prepared.descriptor.mode !== undefined)  throw 'stream Remote methods must be opened through the stream carrier'
// openStream（第 446 行）
if (prepared.descriptor.mode === undefined)  throw 'unary Remote methods cannot be opened through the stream carrier'
```

**⚠️ 判决依据是 `descriptor.mode`，不是端点名、不是调用哪个方法。**
两条错误码都是 `gateway/signature-invalid`，但消息互斥——这是"用错出口"的明确诊断。

### 1.5 错误码全集（21 个，`remote-error-codes.ts` ＋ types）

| 分组 | 错误码 |
|---|---|
| **端点/定义**（4） | `gateway/ambiguous-endpoint`、`gateway/definition-unavailable`、`gateway/provider-mismatch`、`gateway/protocol` |
| **参数/签名**（4） | `gateway/arguments-invalid`、`gateway/input-invalid`、`gateway/signature-invalid`、`gateway/result-invalid` |
| **Context/Service**（4） | `gateway/context-failed`、`gateway/context-not-found`、`gateway/context-unavailable`、`gateway/service-unavailable` |
| **方法/绑定**（2） | `gateway/method-unavailable`、`gateway/binding-invalid` |
| **Peer/交互**（3） | `gateway/peer-disposed`、`gateway/interactions-forbidden`、`gateway/invocation-unavailable` |
| **Lookup**（3） | `gateway/lookup-failed`、`gateway/lookup-not-found`、`gateway/lookup-unavailable` |
| **流/上行**（2） | `gateway/uplink-overflow`、`gateway/cancelled` |

**⚠️ `gateway/cancelled` 不在 `remote-error-codes.ts` 的声明表里**——它来自
`remote-error.ts`（`RemoteError<'gateway/cancelled'>`），是"取消"这个通用语义，
不属于 Gateway 基础设施失败。这个分层值得记：**基础设施失败 vs 通用取消，两套词汇**。

### 1.6 一元结果的编码

```ts
encodeRpcResult(value, prepared.descriptor.result)
```
注释：*"A void or explicitly absent business result carries no `value` field; JSON has no
`undefined`, and the envelope's optional slot is the one representation of absence."*

**⚠️ `void` 与"显式缺席"都不带 `value` 字段**——用一个可选的槽位表达两种"无"。
这与本仓 `C004`（`undefined`/`null`/字段缺失 三态）是同一个问题的另一处体现。

---

## 表二：流分发路径

### 2.1 载具的完整契约（`TypertGatewayWireStream`，只有 2 个成员）

```ts
readonly open: (
  endpoint: string,
  payload: unknown,
  uplink: AsyncIterable<unknown>,   // Client→Host 的项
  peer: PeerScope,                  // 必填，永不默认
  signal: AbortSignal,              // 逻辑流取消
) => Promise<AsyncIterable<unknown>>

readonly failure: (error: unknown) => { code: string; message: string; details: object }
```

**⚠️ 就这两个。** 载具不知道方法名、不知道参数形状、不知道流里是什么——
它只做"(端点, 载荷, 上行, 对端, 信号) → 值序列"。

**这直接回答"该切几层"**：载具是可替换的，所以**至少两层**（Gateway 业务 ↔ 载具）。
是否需要第三层（传输）取决于载具内部要不要再拆（上游的 mux 把"连接管理"与"流表"放一起，
Capastrum 把它们分开）。

### 2.2 分发的四条路径（`openWireStream` + `openStream`）

| 路径 | 触发条件 | 行为 |
|---|---|---|
| **A. 事件流特判** | `endpoint === '$events'` | **先 `releaseUplink(uplink)`** 再返回事件流 |
| **B. 普通流** | `descriptor.mode === 'stream'` | `openStream` → `cancellableStream(源)` |
| **C. 一元误入流** | `descriptor.mode === undefined` | `gateway/signature-invalid`（明确诊断） |
| **D. 非迭代器返回** | 方法返回值不可迭代 | `gateway/result-invalid`（field: `result`） |

**⚠️ 路径 A 的 `releaseUplink` 是关键**：Gateway 自有的事件流**不读上行**，
所以要在最前面释放上行迭代器——否则 Client 发来的项会在有界 inbox 里堆积到溢出
（注释原文：*"releasing it now keeps its items out of the bounded inbox"*）。

### 2.3 流的生命周期（`cancellableStream`，1301–1337 行）

```
建立：从源取 asyncIterator（优先）或 syncIterator
      signal.addEventListener('abort', onAbort, {once:true})
循环：每轮先查 signal.aborted → throw streamAbortFailure
      Promise.race([iterator.next(), aborted])   ← 取消能打断卡在 next 上的流
      next.done → return；否则 yield next.value
收尾（finally）：
      ① removeEventListener('abort')
      ② await invocation.close()      ← 先关上行的
      ③ await iterator.return?.()      ← 再退还方法自己的迭代器
```

**⚠️ 收尾顺序（②在③之前）有明确理由**（注释原文）：
*"The uplink closes first so a method blocked on `uplink.next()` unwinds before its iterator
is asked to return."* —— 反过来的话，一个卡在等上行的方法会收到 `return()` 却还在等输入，
收不干净。

**⚠️ `Promise.race` 的写法有一个细节**（注释原文：*"Reusing a pending cancellation promise
retains every completed race"*）：
```ts
const aborted = new Promise<never>((_resolve, reject) => { rejectAbort = reject })
void aborted.catch(() => undefined)   // ← 防止 next() 同步抛时留下未处理的 rejection
```
每次都新建一个 promise，但 `rejectAbort` 只记最后一个；`void ...catch` 是为了
"next() 在 race 订阅之前就同步 abort 并抛"的那个窗口不产生 unhandled rejection。

### 2.4 上行（`UplinkDecoder`）

| 方面 | 行为 |
|---|---|
| 身份 | 同时实现 `AsyncIterable` + `AsyncIterator`（`[Symbol.asyncIterator]() { return this }`） |
| 待读集合 | `Set<PromiseWithResolvers<IteratorResult>>` —— **让 abort 能唤醒所有待读**，不止最后一个 |
| codec 失败 | `this.abort(failure)` **把整条逻辑流打断**，然后抛（错误码 `gateway/input-invalid`，field `uplink`） |
| 半关闭 | Client 发 `end` ⇒ `this.closed = true`，后续 `next()` 返回 `UPLINK_DONE` |
| 取消后 | **每次读都报取消**（"closed or not"）—— 取消是粘性的 |
| 顶层 `undefined` | 无 codec 时当作"该项本身就是 undefined"，不当缺失 |

**⚠️ `interrupted` 用 `Set` 而不是单个 `rejectAbort`**（对比上面 `cancellableStream` 用的单个）：
下行只可能有一个 `next()` 在飞，上行可以有多个消费者并发读。**同一个类内部两处按语义选不同结构**，
这一点很容易抄错。

### 2.5 三条删除/清理路径

| 时机 | 动作 |
|---|---|
| 流正常结束（`next.done`） | `finish()` → `closed = true`，唤醒所有待读为 `DONE` |
| 流被取消 / 出错 | `stop(reason)` → `abort.abort(reason)` + `inbox.fail(reason)`（在 mux 侧） |
| socket 关闭 | mux 遍历流表，逐条 `stop(new Error('Remote stream socket closed'))`，再 `await` 全部 `done` |

---

## 三、这两张表改变了什么判断

对照 `18-rpc-carrier-assessment.md` 的七条结论，读完之后需要修正两处：

### 修正一：切几层——**两层足够，第三层是载具的内部选择**

第十八节我写"三层：Contract / Mux / Transport"，依据是 Capastrum 的切法。
读完 `wireStream` 的契约（只有 `open` + `failure`）之后，正确的判断是：

- **第一层必须独立**：帧类型 + 错误码 + `streamId` 校验（纯数据，零依赖）；
- **第二层是 Gateway 业务**（`invoke` / `stream` / 准入流水 / 访问控制）—— 它**不依赖载具**；
- **载具层是可替换的**（`wireStream` 的两个成员），所以 WebSocket mux 与"进程内直连"
  可以并列实现。**它内部要不要再拆，取决于它自己有多复杂**，不该被外部 schema 决定。

**⇒ 结论修正为：先落"契约 + 业务"两层，载具层留一个两方法的接口，实现按需拆。**
这比一开始就切三层更稳，因为载具的内部结构现在我们还没读完（`stream-server.ts` 468 行读了核心，
`client/stream-client.ts` 仍未读）。

### 修正二：`index.ts` 的"一元 vs 流"比例——**一元是主体，流是特例**

读之前我以为两者规模相当。实际是：

- 准入流水（10 步）**两条出口共用**，只有最后一步分叉；
- 一元侧独占的代码是 `encodeRpcResult` / `encodeRuntimeResult` / `rpcFailure`；
- 流侧独占的代码是 `cancellableStream` / `UplinkDecoder` / `GatewayInvocation` 的上行部分；
- **事件流（`$events`）反而占了最大的一块**（`openRemoteEvents` / `broadcastRemoteEvent` /
  `startRemoteEvent` / `deliverRemoteEvent` / `receiveRemoteEventResult` / `settleRemoteEvent` /
  `cancelRemoteEvent` / `finishRemoteEvent` / `closeRemoteEvents` / `RemoteEventQueue`，**实测 13 个方法
合计 255 行 + `RemoteEventQueue` 39 行 ≈ 294 行，占全文 17%**）。

**⇒ 若按业务价值排序，落位顺序应当是：① 准入流水 + 一元 → ② 流（上行+下行）→ ③ 转发事件（waterfall）**。
第 ③ 块（Host 反向请求 Client）是最复杂的，也是最晚才需要的——它是 human-in-the-loop 与
前端交互的基础，不在"跑通一次 RPC"的关键路径上。

---

## 四、仍未读的部分（如实记账）

| 项 | 规模 | 影响 |
|---|---|---|
| `client/stream-client.ts` 等 Client 侧 | 未计 | 载具是双向两套，**Client 侧判据的形态未知** |
| `packages/api/gateway/src/access.ts` | 172 行 | 访问控制的决策模型（`decide()` 的入参出参）只看了调用点 |
| `packages/typert/registry` | 968 行 | `descriptor` 从哪来（严格定义的注册表） |
| `packages/typert/generator` | 8529 行 | **编译期代码生成**——本仓若走运行期反射会与上游有结构性差异（须登记 `C` 编号） |

**⚠️ 上面第四项（generator 8529 行）是最大的未知。** 上游的 `descriptor` 是**编译期生成**的，
`resolveDescriptor` 里那条 "strict definition was withdrawn and SRC fallback is forbidden"
说明"严格定义"与"SRC 标记"是两套来源。本仓如果没有代码生成器，就只剩 SRC 标记那条路——
而那条路的上限（能表达什么、不能表达什么）**必须先摸清**，否则会做出一个"看起来能跑、
但类型契约残缺"的载具。

---

## 五、结论（更新第十八节）

1. **切两层，不是三层**：契约层 + 业务层必须分；载具层给一个两方法接口，内部结构按需再拆。
2. **落位顺序**：准入流水 + 一元 → 流 → 转发事件。第 ③ 块最复杂且最晚需要。
3. **`descriptor` 的来源是真正的门槛**，不是载具本身。载具（`wireStream`）只有两个方法，
   反而是整条链上最薄的一层。
4. **评估仍未完成**：`generator` 8529 行的"能不能用运行期反射替代"是本仓落位前必须回答的
   最后一个问题。**建议下一步读 `typert/registry`（968 行）+ `generator` 的产出形态**，
   而不是继续读载具。
