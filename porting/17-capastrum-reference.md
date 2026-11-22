# 17 — Capastrum 作为 RPC 载具的参考档案

**记录日期**：2026-11-22
**参考仓**：`E:\GitHub\Capastrum` @ `2523369`
**用途**：本仓 `C082`／§510 反复记着「缺 RPC 载具」（`TypertRemoteService`／`RemoteStream`）。
Capastrum 是 **C# 的 MCP + ACP 实现**，MIT 许可，七个包全部 `net10.0`——
与本仓的技术栈、构建纪律、测试风格高度一致，是最贴近的可借鉴对象。

**⚠️ 它是参考，不是依赖。** 本仓的行为裁决权仍然只在上游 `deepseek-harness`
（见 `00-reference.md`）。Capastrum 提供的是**"同一件事在 C# 里怎么做才不出错"**的答案，
而不是"上游应该长什么样"。任何具体实现落地前，仍要回到上游那一段确认语义。

---

## 一、为什么它值得作为参考

| 维度 | Capastrum 的现状 | 与本仓的关系 |
|---|---|---|
| 语言/框架 | C# / `net10.0` / `LangVersion latest` | 与本仓一致（本仓 `net11.0`） |
| 构建纪律 | `TreatWarningsAsErrors`、CPM、`Deterministic` | **完全一致** |
| 测试框架 | xunit 2.9.3 + runner 4.0.1 | 本仓 xunit.v3，风格可迁 |
| 分层 | 协议契约 / 关联层 / 传输层 **三层分离** | 正是本仓缺的那条切法 |
| 依赖纪律 | `Capastrum.JsonRpc` **零外部依赖** | 与本仓「`Dsh.Infra` 零依赖」同源 |
| 许可 | MIT | 可自由借鉴实现思路 |

---

## 二、七个包的分层（这是最值得抄的结构）

```
Capastrum.JsonRpc            1346 行 / 16 文件 / 零外部依赖   ← 关联层 + 三种传输
Capastrum.Mcp.Protocol       1781 行 / 15 文件               ← 纯契约（record / enum / error code）
Capastrum.Acp.Protocol       2423 行 /  9 文件               ← 纯契约
Capastrum.Mcp                服务端
Capastrum.Mcp.Client         客户端
Capastrum.Acp                host（驱动别人的 agent）
Capastrum.Acp.Server         自己当 agent
```

**关键切法：契约与机制完全分离。**
`*.Protocol` 包里**没有一行执行逻辑**——只有 record、enum、错误码、JSON 转换器。
所有"怎么发、怎么等、怎么关"都在 `JsonRpc` 里。这样协议版本升级时，改动落在契约包，
传输层不用动。

**对本仓的直接启示**：`C082` 记的 `TypertRemoteService` 是"服务基类 + RPC 暴露"混在一起。
照 Capastrum 切，应当分成：
1. **契约层**（`RemoteStream` 的帧类型、方法名常量、错误码）——纯数据；
2. **关联层**（peer：pending 表、请求/响应配对、通知分发）；
3. **传输层**（`IJsonRpcTransport` 的实现）。

---

## 三、关联层：`JsonRpcPeer` 的五个设计要点

`src/Capastrum.JsonRpc/JsonRpcPeer.cs`（346 行）。以下五点都可直接搬到本仓：

### 1. `IJsonRpcTransport` 只有两个方法

```csharp
public interface IJsonRpcTransport : IAsyncDisposable
{
    ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken = default);
    IAsyncEnumerable<JsonRpcMessage> ReadAsync(CancellationToken cancellationToken = default);
}
```

**双向、消息级、不做分帧**。分帧是传输实现的私事（换行 / WebSocket 帧 / HTTP 请求体）。
这个宽度是对的——本仓若自建 RPC，契约就该这么窄。

### 2. `pending` 表用 `ConcurrentDictionary<JsonRpcId, TaskCompletionSource<>>`

```csharp
var id = new JsonRpcId(Interlocked.Increment(ref _nextId));
var completion = new TaskCompletionSource<JsonRpcResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
if (!_pending.TryAdd(id, completion)) throw new InvalidOperationException(...);
try { await transport.SendAsync(...); response = await completion.Task.WaitAsync(ct); }
catch { _pending.TryRemove(id, out _); throw; }
```

三个细节都重要：
- **`RunContinuationsAsynchronously`**：否则读循环的续体会在 `TrySetResult` 里同步跑完，
  把读循环卡住（本仓 §543 的「同步完成」坑是同一族）；
- **`TryAdd` 失败要抛**：id 是单调递增的，撞车说明状态坏了，不能静默覆盖；
- **取消要 `TryRemove`**：否则取消掉的请求会在表里永久留一个永远不会完成的 TCS。

### 3. 请求处理是 **fire-and-forget**，不是顺序执行

```csharp
case JsonRpcRequest request:
    _ = HandleRequestAsync(request);   // ← 不 await
    break;
```

**这是必需而不是优化**：JSON-RPC 允许对端并发发多个请求，顺序 await 会让一个慢请求
（比如一个长工具调用）堵住后面所有的响应。本仓若实现 RPC，这一点不能漏。

### 4. 处理器异常必须折成 JSON-RPC error，不能冒泡

`HandleRequestAsync` 分三层 catch：
- `OperationCanceledException` 且是销毁触发的 ⇒ 静默（正在关）；
- `JsonRpcException` ⇒ 用它的 code/message/data 回错误；
- 其它任何异常 ⇒ `InternalError` + `exception.Message`。

这对应本仓记忆里那条「认证器抛异常会泄漏成 500 ⇒ 中间件捕获折成 401」——
**同一个道理：协议层不能把内部异常的形状暴露成传输层故障**。

### 5. read loop 失败要让所有 pending 立刻失败

```csharp
catch (Exception exception)
{
    _readLoopFailure = exception;
    FailPending(exception);      // 每个 TCS 都 SetException
}
```

**这是最容易漏的一格**：读循环死了之后，`pending` 里的每个 `WaitAsync` 都会永远等下去
（除非调用方自己超时）。Capastrum 显式把失败传播给全部等待者，并且记住
`_readLoopFailure` 让后续 `InvokeAsync` 立刻抛而不是挂死。

---

## 四、`JsonRpcId`：一个 struct 装两种形态

```csharp
public readonly struct JsonRpcId : IEquatable<JsonRpcId>
{
    private readonly long _number;
    private readonly string? _string;
    public bool IsNumber => _string is null;
}
```

**判别式用一个字段是否为 null，而不是一个 enum + 两个字段。**
好处：不可能构造出「既是数字又是字符串」或「都不是」的非法态——这是把不变式做进类型里。

`IsNumber => _string is null` 意味着**数字 id 的 `_string` 恒为 null**，
所以判别式只有一个真值来源。

**对本仓的启示**：若 `RemoteStream` 的帧 id 也要支持两种形态，照这个做，
不要用 `(bool isNumber, long number, string? str)` 三字段。

---

## 五、传输层三个实现，各自的不变式

| 实现 | 行数 | 关键不变式 |
|---|---|---|
| `NewlineJsonTransport` | 200 | `PipeReader` 分帧、**写锁** `SemaphoreSlim(1,1)`、消息上限 `maxMessageBytes` |
| `WebSocketJsonTransport` | 140 | 文本帧、单写者 |
| `HttpJsonTransport` | 117 | 请求/响应成对、`ConfigureRequest` 钩子加头 |

**`NewlineJsonTransport` 的三个细节值得抄**：
1. **写锁**：多个 `InvokeAsync` 并发时会同时写同一个流，不加锁会交错出半条消息；
2. **`maxMessageBytes`（默认 4 MB）**：不设上限的话对端一条巨型消息就能把内存吃掉；
3. **`ownsStreams` 开关**：决定 `Dispose` 要不要关调用方传进来的流——
   这是"我借用"与"我拥有"的显式区分。

---

## 六、测试方法：桩传输是 40 行的事

`tests/Capastrum.JsonRpc.Tests/InMemoryJsonRpcTransport.cs`：

```csharp
public static (InMemoryJsonRpcTransport Client, InMemoryJsonRpcTransport Server) CreatePair()
{
    var clientIncoming = Channel.CreateUnbounded<JsonRpcMessage>();
    var serverIncoming = Channel.CreateUnbounded<JsonRpcMessage>();
    var client = new InMemoryJsonRpcTransport(clientIncoming, serverIncoming.Writer);
    var server = new InMemoryJsonRpcTransport(serverIncoming, clientIncoming.Writer);
    return (client, server);
}
```

**两个 `Channel` 交叉接起来就是一对 peer。** 这个技巧让整条关联层的判据不需要任何
真实传输——不启进程、不开端口、不碰文件系统。与 §555 用桩驱动 `ITerminalProcessAllocator`
是同一手法。

测试工程规模参考（共 2680 行）：`JsonRpc` 703 行 / `Mcp` 609 / `Acp` 577 /
`Acp.Server` 332 / `Mcp.Client` 243 / `Conformance` 216。
其中 `Conformance.Tests` 是端到端链（ACP host → agent → MCP client → MCP server）。

---

## 七、对本仓的具体落点（按优先级）

### 立即可用（不引入依赖，只借思路）

1. **`IJsonRpcTransport` 那两方法的宽度** —— 若实现 `RemoteStream` 的传输，契约按这个宽度设计。
2. **`pending` 表的三个细节**（`RunContinuationsAsynchronously`、`TryAdd` 抛、取消 `TryRemove`）。
3. **read loop 失败要向全部 pending 传播。**
4. **桩传输用两个 Channel 对拼** —— 直接可用在将来的 RPC 判据里。

### 需要与上游对齐后再动

5. **三层切法**（契约 / 关联 / 传输）是否照搬 —— 要先确认上游 `TypertRemoteService`
   的实际分层，Capastrum 是"同一问题的另一种解"，不是上游的答案。
6. **`JsonRpcId` 的双形态** —— 上游的 `RemoteStream` id 是否也支持数字/字符串两种，
   要回上游确认。

### 明确不做

7. **不引用 Capastrum 的包**。本仓 `C001` 起就有"零新增外部包依赖"的纪律，
   而且它的 MCP/ACP 契约与本仓要移植的东西不是同一套协议。
   **它是参考实现，不是依赖项。**

---

## 八、复核方式

```sh
cd E:/GitHub/Capastrum
git log --oneline -1                    # 应为 2523369
wc -l src/Capastrum.JsonRpc/*.cs        # 837（不含 Transports/）
dotnet build Capastrum.sln -c Release   # 零警告（TreatWarningsAsErrors 强制）
dotnet test Capastrum.sln -c Release    # 全部通过
```

若 `2523369` 之后的版本改变了上述结构（尤其 `JsonRpcPeer` 的并发模型），
本档案的第三节需要重核。

**本档案写入当日已实测**：`dotnet build src/Capastrum.JsonRpc/Capastrum.JsonRpc.csproj -c Release`
→ **0 警告 0 错误**（13 秒）。它的 `global.json` 是 `10.0.401` + `rollForward: latestFeature`，
所以本机 SDK 版本不匹配时也能编译——这条值得本仓注意（本仓是 `allowPrerelease: false` 严格模式）。

