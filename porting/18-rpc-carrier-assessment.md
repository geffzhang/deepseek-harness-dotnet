# 18 — RPC 载具设计评估（基于上游 typert + Capastrum 对照）

**评估日期**：2026-11-22
**触发**：用户指出 `E:\GitHub\Capastrum` 可作 SDK/ACP 参考。核过之后，本评估回答一个具体问题：
**本仓缺的那层 RPC 载具（`C082`／§510 反复记着）到底该长什么样，Capastrum 能借多少。**

**⚠️ 本文件的结论是"设计与借法"，不是"开工计划"。** 任何落地前仍要回上游逐段确认语义，
Capastrum 只提供"C# 里怎么做才不出错"的答案。

---

## 一、先纠正一个前提：上游的载具**不是** JSON-RPC

这是本次评估最重要的发现，也直接决定了 Capastrum 能借多少。

| | 上游 `typert` + `api/gateway` | Capastrum `JsonRpc` |
|---|---|---|
| 协议基础 | **自定义帧协议**（`{type: 'open' \| 'item' \| 'end' \| 'cancel'}`） | **JSON-RPC 2.0** 严格遵循 |
| 传输 | **单条 WebSocket 多路复用**（`/api/remote.mux`） | 换行 / WebSocket / HTTP 三选一，**每条消息独立** |
| 一等多流 | **原生**（`streamId` 在同一 socket 里复用） | **没有**（它是请求/响应） |
| 反向调用 | **有**（`waterfall` 帧：Host 反向请求 Client） | **有**（peer 双向，但只有单次请求/响应） |
| 方法发现 | **装饰器标记 + Gateway 反射**（`@Remote` / `remoteMethods()`） | 无（调用方手写方法名） |
| 协议版本协商 | 无（帧格式即协议） | 无 |

**实测证据（本次核过的，不是推断）**：在 `packages/api/gateway/src/` 与 `packages/typert/protocol/src/` 里 grep `"jsonrpc"` / `jsonrpc:` —— **零命中**。
而 `api/gateway/src/index.ts` 的文件头第一句就写明了分工：
> *Unary transport and response envelopes belong to Connection; live Remote streams use the Gateway-owned WebSocket mux.*

**一元传输归 Connection，流归 Gateway 的 WebSocket mux。** 这是三层结构的原始依据。

**结论：Capastrum 的协议层不能照搬。** 上游要的是"一条连接上跑很多条流"，而 Capastrum
的 `JsonRpcPeer` 是"一条连接上跑很多个单次请求"。**两者解决的不是同一个问题。**

**但它的并发机制可以借**（第三节），因为"多条未完成请求共用一条读循环"这个内核是一样的。

---

## 二、上游载具的实际形态（读出来的，不是猜的）

### 2.1 三个包的分工

```
typert/protocol  1873 行  ← 装饰器标记 + 描述符 + 错误 + principal
api/gateway      2982 行  ← 载具本体（mux server + 流协议 + 访问控制）
  ├ index.ts          1732  ← 一元 RPC 端点 + Remote 方法分发
  ├ stream-server.ts   468  ← 多路复用服务（WS 连接管理 + 流表）
  ├ stream-protocol.ts 381  ← 帧类型 + 解析 + 投影
  ├ access.ts          172  ← 资源访问控制
  └ remote-error-codes.ts 39 ← 稳定错误码
```

**⚠️ 这个切法与 Capastrum 的三层切法不同**：上游不是"契约 / 关联 / 传输"，
而是"标记 / 载具 / 帧 / 访问"——因为它的重点是**同一个 socket 上的逻辑多流**，
而不是"请求-响应配对"。

### 2.2 帧形态（`stream-protocol.ts`）

**上行（Client → Host）** 四种：
```ts
{ type: 'open',   streamId, endpoint, payload }
{ type: 'item',   streamId, value }        // 一次上行的值
{ type: 'end',    streamId }               // 上行半关闭
{ type: 'cancel', streamId }
```

**下行（Host → Client）** 三种：
```ts
{ type: 'next',   streamId, ... }          // 一帧
{ type: 'end',    streamId }
{ type: 'error',  streamId, error }        // RemoteStreamFailure
```

**⚠️ 这是异步迭代器在线上的一一映射。** 上行的 `item`/`end` 对应生成器的输入，
下行的 `next`/`end`/`error` 对应它的产出。**Capastrum 完全没有这个形态**——
它只有 `result`（单次）与 `error`。这是本次评估里最不可替代的一块。

### 2.3 多路复用的四个关键决策

从 `stream-server.ts` 读出来的，每条都值得记：

**① 一条 socket 一张流表**
```ts
private readonly streams = new Map<string, ActiveStream>()
```
`streamId` 是 Client 生成的字符串。**流表的键在连接内唯一，跨连接不共享。**

**② 已完成流的迟到帧被丢弃，不是错误**
上游注释：*"item, end, and cancel for a stream this connection no longer owns are dropped:
a finished stream leaves the table while the Client's in-flight frames are still arriving."*

**⚠️ 这是必需的容忍**：网络在途的帧无法撤回，"流刚结束、item 刚好到"是常态而不是故障。
只有**重复 `open`** 才是协议违规、才关 socket（`1008 invalid Remote stream request`）。

**③ 上行有界 inbox（流控）**
```ts
const inbox = new UplinkInbox(this.streamInboxBytes, message.endpoint, error => abort.abort(error))
```
`UplinkInbox` 实现 `AsyncIterable` + `AsyncIterator`，按**字节数**计账，超限即 abort。
**创建时机在 opener 解析之前**——这样 Client 在 `open` 之后立刻发的 item 会先在 inbox 里等，
不会丢（注释原文：*"so items the Client sends right after open wait in the inbox instead of being lost"*）。

**④ 活动判定不只看 Pong**
上游注释明确：Pong、收到任何帧、以及"下行写入在本地发送缓冲里排过队然后完成"三者都算对端活跃；
**立刻完成的写入不算**（它证明不了对端还活着）。这是为"拥塞链路上 Pong 被数据挤在后面"
准备的——**比常见的"只看 Pong"要准确得多**。

**⚠️ 载具是双向两套**：`api/gateway/src/client/` 下有 `stream-client.ts`（mux 客户端）、
`remote-stream.ts`、`journal-stream.ts`、`snapshot-stream.ts` —— Host 侧与 Client 侧各一套。
本评估只细读了 Host 侧（`stream-server.ts`），**Client 侧的 468 行未读**，
这是工量估算里的第二个未完成项。

### 2.4 反向调用（`waterfall`）——上游有，Capastrum 的 peer 也有但语义不同

上游的 `RemoteEventInvocationFrame` 让 **Host 反向请求 Client** 执行一个 waterfall 处理器，
Client 通过 `$events/result` 的一元 RPC 回三态：
```ts
outcome: { kind: 'next' } | { kind: 'result', value? } | { kind: 'rejected', error }
```

**注意 `next`**：那是 waterfall 的中间值（Cordis 的 `next()` 链），
**不是**"流的下一个 item"。这个区分很细，落错会把两套语义混在一起。

---

## 三、Capastrum 能借的部分（按可借程度排序）

### 3.1 直接可借（机制层，与协议无关）

| # | 机制 | 为什么可借 | 落点 |
|---|---|---|---|
| 1 | `pending` 表用 `ConcurrentDictionary<Id, TCS>` + `RunContinuationsAsynchronously` | 否则读循环的续体在 `TrySetResult` 里同步跑完、把读循环卡住（**本仓 §543 是同一族坑**） | mux connection 的未完成流表 |
| 2 | `TryAdd` 失败必须抛 | id 单调递增，撞车说明状态坏了 | 同上 |
| 3 | 取消路径要 `TryRemove` | 否则留一个永不完成的 TCS | 同上 |
| 4 | 请求处理 **fire-and-forget**，不顺序 await | 顺序 await 会让一个慢流堵住同一 socket 上所有其他流 | `receive()` 的分发 |
| 5 | **read loop 失败要让所有 pending 立刻失败** | 否则每个 `WaitAsync` 永远等下去（最易漏的一格） | `run()` 的收尾 |
| 6 | 处理器异常折成协议错误，不冒泡 | 内部异常形状不该暴露成传输故障（同本仓"认证器抛异常泄漏成 500"） | 流的 error 帧 |
| 7 | 桩传输：**两个 `Channel` 交叉对拼** | 40 行就能驱动整条载具判据，不碰真实 socket | 所有载具判据 |

### 3.2 可借形式但需改造

| # | Capastrum 的做法 | 改造点 |
|---|---|---|
| 8 | `IJsonRpcTransport` 只有 `SendAsync` + `ReadAsync` 两个方法 | **宽度借，语义不借**：上游帧是 `open/item/end/cancel` 四型，不是 `request/response/notification`。但"传输只做消息收发、分帧是传输的私事"这条原则成立 |
| 9 | `JsonRpcId` 用 `struct` + `IsNumber => _string is null` 把不变式做进类型 | `streamId` 若要支持数字/字符串双形态可照做；但上游的 `streamId` 是**纯字符串**（`isRemoteEventId` 只判非空字符串）⇒ **本仓不需要双形态** |
| 10 | `NewlineJsonTransport` 的写锁 / `maxMessageBytes` / `ownsStreams` | 写锁与消息上限**必须借**（上行有界 inbox 是同一诉求的另一种表达）；`ownsStreams` 的"借用 vs 拥有"区分借 |

### 3.3 明确不借

| # | 不借的东西 | 理由 |
|---|---|---|
| 11 | **JSON-RPC 2.0 信封**（`jsonrpc: "2.0"`、`id`、`method`、`params`） | 上游帧里没有这些字段。套上去会多一层无用的语义 |
| 12 | **三种传输（换行 / HTTP）** | 上游只走 WebSocket（`/api/remote.mux`），HTTP 只用于一元 RPC（`$events/result`） |
| 13 | **MCP / ACP 的协议契约**（`Mcp.Protocol` / `Acp.Protocol`） | 与本仓要移植的协议完全无关 |
| 14 | **`JsonRpcPeer` 的整体结构** | 它的核心是"请求-响应配对"；上游的核心是"一条 socket 上多条生命周期不同的流"。**直接照搬会把流塞进请求-响应的模子里** |

---

## 四、建议的落位形状（若将来实现）

**⚠️ 以下只是形状建议，不是开工计划。真正动工前要先确认上游 `index.ts` 的 1732 行
里有多少是"一元 RPC"、多少是"流分发"，那个比例决定切法。**

```
Dsh.Rpc.Contract     纯契约：帧类型（上行四 + 下行三）、错误码、streamId 校验
                     （对应上游 stream-protocol.ts 的 381 行）
Dsh.Rpc.Mux          多路复用：连接管理、流表、有界 inbox
                     （对应上游 stream-server.ts 的 468 行）
Dsh.Rpc.Transport    WebSocket 实现（本仓可能只需这一个）
```

**三条切分依据**：
1. **契约零依赖**——帧类型只是 record，不该依赖任何传输库（照 `Dsh.Infra` 的纪律）；
2. **mux 不碰 WebSocket**——`stream-server.ts` 里其实混了 socket 管理与流表，
   分开才能用桩驱动（Capastrum 的 `InMemoryJsonRpcTransport` 证明这可行）；
3. **传输只有一层薄壳**——它的职责就是帧↔字节，不该有业务判断。

---

## 五、判据组织建议（这是评估里最实用的部分）

按上游 `stream-protocol.ts` / `stream-server.ts` 的行为，**判据可分五组**，全部可用桩驱动：

| 组 | 要钉的事 | 对应上游注释 |
|---|---|---|
| A. 帧解析 | 四型上行的合法/非法形状；**未知 type 必须抛** | `parseRemoteStreamClientMessage` |
| B. 流表 | `open` 建流、`item/end/cancel` 定位流、**迟到帧丢弃**、**重复 `open` 关 socket** | `receive()` 的 switch |
| C. 流控 | 上行 inbox 按字节上限、超限 abort、**创建在 opener 之前** | `UplinkInbox` + `openStream` |
| D. 生命周期 | 流结束移出表、socket 关闭时所有流 stop、错误折成 `error` 帧 | `run()` 的收尾 |
| E. 活动判定 | Pong / 收到帧 / **排队后完成的写** 三者算活跃；**立刻完成的写不算** | `run()` 的注释 |

**E 组最容易漏**，而且它没有任何"看起来该有的测试"——上游用一段注释解释了这个判断，
说明它踩过。判据要能构造"写入立刻完成"与"写入排队后完成"两种情形（用可控的
`Channel` 或桩 socket）。

---

## 六、成本与风险

| 风险 | 说明 |
|---|---|
| **上游 index.ts 1732 行未细读** | 本评估读了 `stream-protocol.ts` 全部与 `stream-server.ts` 的核心，但 `index.ts` 只看了结构。**真正的工时估算需要读它** |
| **`TY` 编译器依赖** | 上游 `typert/generator` 8529 行是**编译期代码生成**（装饰器 → 描述符）。Capastrum 用的是手写 `JsonSerializerContext`，**两者不是同一路线**。本仓若走"运行期反射"而非"编译期生成"，会与上游有结构性差异（需登记 `C` 编号） |
| **本仓零新增外部包** | WebSocket 服务端在本仓要么用 `System.Net.WebSockets`（BCL 自带）、要么自建。**不能用 Capastrum 的包** |
| **MAF 边界** | 载具若引入新工程，必须遵守"MAF 只被 `Dsh.Agent.Maf` 引用"这条硬约束 |

---

## 七、结论

1. **Capastrum 不能当协议模板**——上游不是 JSON-RPC，而是自定义帧协议上的逻辑多流。
   这是本次评估最重要的纠正，避免了一次"照错答案做题"。
2. **Capastrum 的并内核可以借**——7 条机制（`pending` 表三细节、fire-and-forget、
   读循环失败传播、异常折协议错误、Channel 对拼桩）与协议无关，直接可用。
3. **上游真正难的部分 Capastrum 没有**——异步迭代器的三态在线上的映射
   （`item`/`end` 上行 ↔ `next`/`end`/`error` 下行）、上行有界 inbox、迟到帧容忍。
   这三块必须回上游读，没有捷径。
4. **评估本身有两个未完成项**：① `index.ts` 1732 行没细读（它的"一元 vs 流"比例决定切两层还是三层）；
   ② `client/stream-client.ts` 等 Client 侧实现未读。**在开工之前，这两项都必须先做完。**

**建议的下一步**（若继续这条线）：读 `api/gateway/src/index.ts`，产出"一元 RPC 端点清单 +
流分发路径"两张表，再决定要不要动工。**不建议现在写代码。**
