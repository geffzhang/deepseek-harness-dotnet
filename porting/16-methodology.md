# 移植方法论：从落片过程中提炼的判决经验

> 这份文档只收**可复用的判决方式**，不收"某片做了什么"。逐片过程在 `03-acceptance.md`，测试基线在 `11-test-baseline.md`。
> 收录标准：**同类事故会再犯**，且下次遇到时能靠这一条省下一次调试。

## 一、异步守卫：`_x = RunAsync()` 形态的致命赋值顺序

### 症状

两个真实 bug（§543），都是"先调用、后赋值"：

| 代码形态 | 症状 | 为什么难查 |
|---|---|---|
| `_observation = RunObservationAsync(epoch)` | **只执行一次，之后再无任何动作** | 看起来像定时器坏了或调度器失效，不在赋值顺序上想 |
| `_cleanup = RunCleanupAsync()` | **重试永不进入**；主调用 1 次、失败回调却被调 2 次 | 重试逻辑本身是对的，只是永远走不到 |

### 机理

```csharp
// ❌ 错的：RunAsync() 可能同步跑完
_observation = RunObservationAsync(epoch);

// 若 _inspect() 返回的已经是一个完成态 Task，RunObservationAsync 会同步走到 finally：
//   1. finally 里把 _observation = null、并 Schedule(下一次)
//   2. 方法返回一个**已完成**的 Task
//   3. 然后这一行赋值才执行 ⇒ 把已完成 Task 塞回 _observation
// ⇒ 守卫永久非空，之后每次进来都以为"已有观察在飞"，整条链停摆
```

### 修法（二选一，都必须"在发起之前置位"）

```csharp
// ✅ 法一：独立 bool，在调用之前置位
lock (_gate)
{
    if (_observing) return;   // 守卫
    _observing = true;        // 先置位
}
var observation = RunObservationAsync(epoch);   // 再发起
lock (_gate) { _observation = observation; }     // 后记录（仅供 Dispose 等待）

// ✅ 法二：先挂闸门，再启动真正的工作
var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
lock (_gate) { _cleanup = gate.Task; }           // 先挂
_ = RunCleanupAsync(gate);                       // 再跑，由它 TrySetResult/TrySetException
```

### 为什么 TS 侧不容易踩到

`async` 函数**至少会先 yield 一次**（哪怕 `return` 一个已完成的值，调用方拿到的是 pending 的 Promise），所以 `_x = runAsync()` 时 `runAsync` 内部一定还没跑完。**C# 的 `async` 方法在遇到已完成 `Task` 时会同步跑到底**——这是语言差异，不是谁写错了。

### 自查清单

- [ ] 每一处 `_字段 = XxxAsync(...)`，问：`XxxAsync` 会不会同步跑完？跑完之后它对同一字段做了什么？
- [ ] 守卫（`bool`、`TaskCompletionSource`）是否在**发起之前**置位？
- [ ] `Dispose` 等待的字段，是否与守卫分开（避免"记录用"和"守卫用"混成一个字段）？

## 二、可控时钟只是近似，不是逐位等价

### 事实

| 上游 | 本仓 | 差距 |
|---|---|---|
| `vi.useFakeTimers()` + `advanceTimersByTimeAsync(n)` | `ManualTime.Advance(delta)`（同步）/ `AdvanceAsync(delta)`（按 timer 逐段步进 + 让出） | C# **没有"续体落在本轮还是下一轮"的可观测边界** |

`AdvanceAsync` 的实现要点（`test/Dsh.TestSupport/Time/ManualTime.cs`）：
1. 找到下一个到期 timer，把时间推到它，`Fire()`；
2. `await Task.Yield()` 若干次，让回调里启动的异步工作有机会排下一次；
3. 收工前**再确认一次**没有新的到期 timer 冒出来——否则会提前结束。

### 纪律

1. **判据只钉可观察语义，不钉精确调用次数。**
   - ✅ 「断开期间不并发查询」「推进之后确实又查了一次」
   - ❌ 「恰好第 2 次」「99ms 时仍为 1 次、100ms 时变为 2 次」
2. **摆动且无法收敛的断言，如实移除并注明由哪几条等价覆盖。**
   §543 移除了上游 12 条中的 1 条（`DiscardsAnAsynchronousObservation...`）：它要求"99ms 不清理、再 1ms 恰好清理"，6 跑 2 红；其语义由 `Invalidate` 档与双窗口档等价覆盖。**留 flaky 比少一条更糟。**
3. **绝不靠"重跑绿了就算过"或放宽成 `>=` 掩盖。** 前者掩盖了不稳定，后者掩盖了语义。
4. **另一种解法：加可观测信号，让判据不再猜时序。**
   §542 把固定 `Task.Delay(30)` 换成实现上的 `IsWaiting` 属性 + 轮询等待——这是从"猜"改成"观测"，不是放宽。

### 时间相关的另一个坑

`setTimeout(delay)` 与 .NET `ITimer` 都有原生上限（约 `int.MaxValue` 毫秒）。超了会**静默截断**。
- **必须夹断**延迟参数：`Math.Min(delay.TotalMilliseconds, int.MaxValue)`
- **但计算"还剩多久"的 `due` 要用未夹断的原值**：夹断只影响这一次等待的长度，到点后还早会重新调度，总时长仍然正确。
- 若把 `due` 也夹断，`cleanupRetryMs = 3e9` 会变成"立刻重试"——判据专门钉这一档。

## 三、编译失败时会跑旧二进制 ⇒ 假绿

### 事故形态

改了源码，`dotnet build` 因为一个 `error CS` 失败，但直接跑 `test/.../Xxx.Tests.exe` 仍然输出**一片绿**——因为 exe 是上一次成功构建的产物。

§543 发生过两次：一次是变异脚本的变异体编译失败（`BUILD-FAIL` 被正确捕获），一次是我手工验证时把源码改坏后误以为"13 条全绿说明修好了"。

### 纪律

凡看到「改了代码却全绿 / 全红但错误信息像旧的」，先确认：

```
dotnet build <proj> --no-restore 2>&1 | grep -E "error CS|已成功生成"
```

- `error CS` 非空 ⇒ **构建失败，判据结果无效**；
- 必须看到「已成功生成」才信判据。

变异脚本里的对应做法：`build_code != 0` ⇒ 记 `BUILD-FAIL` 并**不收窄 expected**（不能把"没跑成"当成"判据没咬住"）。

## 四、其他已固化的判决方式（索引）

以下几条在 `03-acceptance.md` 的逐片叙述里反复出现，此处只留索引：

| 主题 | 一句话判决 | 出处 |
|---|---|---|
| 判重注释时效 | 「零引用」是落片那一刻的快照，不是禁止复用的约束；注释写「⚠️ 判重（§N 落片时）」，被复用时补「后续：已被 §M 复用」 | §540 |
| 同语义多处实现 | 上游自己会有多份独立实现（如 `[stderr]` 段渲染六处）；C# 必须收敛成**一份核心 + 薄包装**，不照搬上游文件结构 | §540 |
| 语料 vs 判据 | 判据比**结构**，语料比**字节**；既有判据全绿也可能漏掉行为差（`C376` 就是这么发现的） | §541 |
| 形状差异 | 改钉**等价后果**、不新增差异号；写清"上游 X → 本仓 Y"，并说明为何不等价 | §198 起一直沿用的口径 |
| 变异预期不咬 | `expected` 为空集表示"这条变异本就无法被本片判据分辨"，GREEN 正是期望，不计入判别统计 | §542 |
| 变异以崩溃形式出现 | `returncode != 0` 且无 `Total:` 行 ⇒ CRASH，计判别成功并注明形态 | §539 |

## 五、变异脚本的构建提速：17 倍，且不制造假绿

### 问题

`§564` 的全套变异（7 条）跑了 **12 分 29 秒**。拆解下来，时间不在编译：

| 环节 | 单次耗时 |
|---|---|
| `dotnet build <测试工程>`（改代码后） | **22–26 秒** |
| `dotnet build <被变异的 src 工程>` | **1.3 秒** |
| 跑测试（`-class` 限定） | **1.5 秒** |

差距来源不是编译本身（MSBuild 的 Target 全是毫秒级），而是
**`dotnet build <测试工程>` 要评估整条依赖链**（本仓 103 个工程）。
而变异改的是 `src/` 里的**一个**工程，测试工程的接口没变、不需要重编。

### ⚠️ 一条被否决的方案（别重试）

`dotnet build <test-project> -p:BuildProjectReferences=false` 看起来能省 60%
（9.9s → 3.9s），但它是**假绿制造机**：它跳过依赖工程的构建，测试于是链接到**旧的** DLL。

**实测证据**：给 `RemoteStreamTable` 加一个 `ProbeMark` 属性后，用这个开关编译一个
引用它的测试，报 `CS1061: RemoteStreamTable 未包含 ProbeMark 的定义`——新成员根本看不见。

后果：变异改了源码、测试却跑旧二进制 ⇒ **每条变异都 GREEN**，
而脚本会把它记成"判据不够"。这与本文第三节"编译失败时跑旧二进制 ⇒ 假绿"是同一族，
只是形态更隐蔽——**它连构建都不失败，一路报"成功"**。

### 采用的方案：只建被变异的工程，再把产物装进测试输出

`porting/scripts/mut_support.py` 提供三个函数：

- `build_source_only(repo, source_project)` —— `dotnet build <src 工程>`（1.3 秒）；
- `locate_output(repo, source_project, assembly)` —— 找产物 `.dll`；
- `install_output(source_dll, test_output_dir)` —— 复制过去，并**核对字节数**。

**三条防线，缺一条就会退化成假绿**：

1. **绝不跳过构建**，只缩小构建范围；
2. **构建必须成功才算数**（返回码非 0 ⇒ `BUILD-FAIL`，且不收窄 `expected`）；
3. **产物必须真的换上了**——`copy2` 在文件被占用时可能静默失败（Windows 上尤其），
   所以复制后核对 `st_size`，不一致直接抛。

### 第二刀：超时与重试

快速路径把构建从 22 秒压到 1.3 秒后，**最大项变成了超时等待**：
`M4`/`M6`/`M7` 这三条变异会让 `DisposeAsync` 永远等完成信号，
每轮 `timeout=120 × 2 次 = 245 秒`。

两处调整：

- **超时 120 → 8 秒**。正常跑测 0.7 秒，8 秒有 11 倍余量，足以区分「慢」与「死锁」；
- **超时后不再重试**。挂起是**确定性**的判别结果（死锁不会"下次就好"），
  再等一次只是把 8 秒变成 16 秒。崩溃/超时都不重试。

### 效果与验证

| 版本 | 耗时 | 判定 |
|---|---|---|
| 原始 | 12 分 29 秒 | `RED=7 GREEN=0 OTHER=0` |
| 只改快速路径 + 超时 20s | 2 分 21 秒 | 同上，逐位一致 |
| **再 + 超时 8s + 不重试** | **44 秒** | **同上，逐位一致** |

**17 倍提速，判定结果逐位相同。** 交叉验证：那三条 CRASH 在 120 秒超时下也是同样判定，
说明它们确实死锁、不是慢。

### 自查清单

- 看到变异脚本"全绿"且耗时很短 ⇒ 先确认 `install_output` 真的换了产物（加一个临时属性做探针）；
- 新写的变异脚本一律用 `mut_support`，不要图省事传 `-p:BuildProjectReferences=false`；
- 超时值不超过正常跑测耗时的 20 倍——超过说明该查"为什么挂"而不是"再等等"。
