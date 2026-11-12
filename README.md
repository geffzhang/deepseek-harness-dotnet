# DeepSeek Harness .NET

把 [`deepseek-harness`](https://github.com/deepseek-ai/deepseek-harness)（`dsh`，TypeScript / Node.js）**行为等价地**重写为 C# / .NET 10，落位在**本仓**（`E:\GitHub\deepseek-harness-dotnet`，自建 `Dsh.slnx`）。Agent 外壳由 [`Microsoft Agent Framework`](https://github.com/microsoft/agent-framework) 承担（基线 `Microsoft.Agents.AI` **1.28.0**，与 openclaw.net 一致）；[`openclaw.net`](https://github.com/clawdotnet/openclaw.net)、[`SharpClawCode`](https://github.com/clawdotnet/SharpClawCode)、[`Thalos.NET`](https://github.com/MarcelRoozekrans/Thalos.NET)、`aihappey-agents`、[`Cordis.NET`](https://github.com/gentt1024/Cordis.NET) 是**实现参考**，一律不进依赖图。

> 当前状态：**B0–B4 实施中**（B4.24 架构护栏 `T007` ＋ `T008` 已交付，护栏 **2 / 6**；B3 收完 `Dsh.Session.Projection`（上游 `registry.spec.ts` **29 个 `it` 全部落地**）、`Dsh.AgentLoop` 的 `inbox` ＋ `runtime-context`（上游 `inbox.spec.ts` **7 个 `it`** 与两处投影的 **9 个 `it`** 全部落地）、**`Dsh.SystemPrompt` 整块**（上游 `system-prompt` 三个 spec 的 **79 个 `it` 全部落地**：渲染四件套与两张位置表、`assemble`、五个注册方法、`toolOrder` 校验与排序、`complete` 分区还原、`refreshContext`、作用域遮蔽与**装配瀑布的按作用域路由**），**`packages/core/agent` 的前三片**（`consumed-work` / `dispatch` / `model-selection`，上游 **18 个 `it` 全部落地**：回合交代的折叠、按作用域路由的事件分发、切模型通知与它的落盘往返））、**归档准入**（`archive-admission`，上游 **3 个 `it` 全部落地**：跑着就报 `turn` 族、归档时按用户原因取消且不留排队输入）以及 **`AgentRegistry` 的发起者作用域**（`agent-initiator`，上游 **12 个 `it` 全部落地**：`AsyncLocalStorage` → `AsyncLocal<T>`，`with`/`without` 的归属、嵌套还原、跨边界隔离、排空与重入摘除；其中 3 条按"改方向"处理，因为可覆写的 `then` / `Symbol.species` / 跨 realm Promise 在 C# 都没有对应物。**注册表本体的 14 条留到下一片**））以及 **`AgentRegistry` 的注册表本体**（`agent.spec.ts` 剩下的 **14 个 `it` 全部落地**：条目表的插入/公告/撤下/回滚、运行时所有权与 `roots()`、工厂槽与 `create`/`resume` 的接缝、取消契约；其中 3 条换了判法——typert 的两条查找器、`symbols.original` 折回、编译期类型相等在本仓都没有对应物 ⇒ 改判「同一条活条目查询的三个相位」「登记的就是那一个实例」「`IAgent.Cancel` 的元数据」））以及 **`agent-loop/index.ts` 的工厂外壳**（第 1–340 行减去留给 `prepare`/`create` 的那 50 行：`AbortController`/`AbortSignal` 一对自有类型——`CancellationToken` 放不下"原因"而每条判据比的都是**那个实例**，于是原因存 `object` 且**先写原因再 `Cancel()`**；两个可中止等待（`Task.WhenAny` **之后 `await` 赢家**，因为 `WhenAny` 不替你取结果）；`FactoryOwnership` 的三类工作分开收（拆除动作**调用**／启动工作**等**／公开续体**等但失败不算**）；启动器身份覆盖与准入校验（互斥先于重复、空串 resume 等于没写）；`turnBoundary` 投影单元（纯宿主、无关事件返回**同一引用**、`StateVersion = 2` 是已发出去的号）。**42 条变异 42 红**，其中最值得记的一条绿是第一版判据在"回收续体还没跑"时读到 0 ——**那个 0 是真值、不构成判据**）以及 **`static Config` 的 schemastery 面**（上游 `index.ts` 344–356 行落成 `AgentLoopConfigSchema`：声明 `Node` ＋ 解析入口 `Parse`；缺省 10 写两遍＝双闸门、空串 resume 被 schema **接受**（不对称的另一半，准入规则接后果）、缺席键不进结果字典；**C265**：schema 收得下 2^53−1、`int` 装不下 ⇒ 解析入口显式拒而不是静默截断，C263 的另一半；**12 条变异 12 红**）以及 **配置启动失败的上报**（上游 `reportConfiguredStartupFailure` ＋ `agent-loop/config-start-failed` 事件声明：事件名是常量、载荷是记录（没有声明合并 ⇒ 拼错一个字母两边都不报错，判据钉字面量）；派发自己写循环、逐条隔离监听器失败（`threw`/`rejected` 两条文案不同）；所有权闸门在最前面，拆解期间一条日志都不留；`error: unknown` → `object?` 且 `null` 渲染成 `undefined`；**12 条变异 12 红**）、`util/timeout` 的共享超时算术（`TimeoutReason` / `clampTimeout` / `deadline` / `timeoutOf`；`MAX_TIMER_DELAY_MS` 恰等于 `int.MaxValue` ⇒ 预算参数一律 `long`，`C290`）、**`sandbox/sandbox-policy` 的执行策略面**（上游 spec **17 个 `it` 块 / 19 次执行全部落地**；**装配层第一次被真插件走通**——`Plugin` 的 `inject` 声明 ＋ `Provide` ＋ `ctx.Inject`，并在这里量出 `AwaitAsync` **不等子 fiber**（`C294`））、**`interaction/user-approval` 的审批接缝**（`ApprovalService` 的 `RequestAsync` / `SetPolicy` / `DecideAsync` ＋ `OverrideOf` / `EffectivePolicy` ＋ `approval:policy` 上下文贡献，上游 `tests/approval.spec.ts` **32 个 `it` 全部 1:1 落地**——`ApprovalService.request` **20** ＋ `approval policy` **12**，另补 7 条自有；**20 条变异 20 红**）、**`tools` 的 `ToolRuntime` 注册表半边**（B3.9a：上游 `packages/core/tools/src/index.ts` 1,993 行里约 700 行的注册表——层的归属与遮蔽、`restrict()` 的五种拒绝与沿链交集、`get` / `schemas` / `executionMode`、PTC 折叠判别；上游 `scoped.spec.ts` 的 registration／`restrict()`／inherited 三组 **12 条**、`execution-mode.spec.ts` **6 条**、`tools.spec.ts` **6 条**全部 1:1，另补 4 条自有；**17 条变异 17 红**。⚠️ 这一片量出了 cordis 服务是**按访问上下文换 `this.ctx` 的代理**（单实例的 CLR 上没有对应物 ⇒ 四个写入口收**必填** `caller`，漏传会静默落进全局层，`C303`）。以及 **`guard/timeout-policy` 的协作式工具超时**（B3.9c：上游 `src/index.ts` **81 行** / spec **12 个 `it`**，12 条全部 1:1 ＋ 自有 1 条；环绕点 `tools/execute`，`TOOL_TIMEOUT` 这个码属于这一层而不是注册表；**12 条变异 12 红**。⚠️ 两件量出来的事：本仓的死线**自己就装着调用方信号**（所以注册表那层 `FuseSignals` 在"经由本插件"这条路上不可观测 ⇒ 另装一个换上无关信号的包装器才判得动）；ESM 的默认导出陷阱在本仓**构造不出来**（插件是声明对象，`C036`）⇒ 那两条改判「依赖表在不在」）。以及 **`tools` 的 `ToolRuntime` 执行管线六段**（B3.9b：`pre-execute` → 审批 `ask` → 守卫 → `dispatch`（环绕 ＋ 工具体）→ `post-execute` → 收尾 → `tools/result` 六段折成 `prepare → dispatch → finalize → finish` 四步；上游 `scoped.spec.ts` 的 `scoped execution dispatch` **13 条里 9 条**与 `tools.spec.ts` 执行段 **6 条**全部 1:1，另补 4 条自有；**15 条变异 15 红**。⚠️ 这一片量出两件本仓特有的事：两个“决定”**不能是联合**（要穿过 `object?` 边界，`C307`）、**联合不能作泛型约束**（`CS0701`，`C308`）；以及取消的结算上游写了**两遍**，判据必须钉“`post-execute` 看见了什么”而不是最终结论）。以及 **`ptc-runtime` 的服务定义面**（B3.9e：上游 `packages/ptc-runtime/ptc-runtime`——`src/types.ts` **169 行** ＋ `src/index.ts` **165 行**，spec `reserved.spec.ts` **4 个 `it`** ＋ `service.spec.ts` **5 个 `it`**，**9 个 `it` 全部 1:1** ＋ 自有 5 条 ＝ **14 条**；落成 `src/Dsh.Ptc.Runtime` 三个文件 **638 行**。**它落的是"服务定义"，不是 provider**——上游的实现分散在 `ptc-runtime-node`（6,253 行）与实验性的 `ptc-runtime-python`（10,335 行）里，两者都没移植；今天这一层存在的意义是 `ptc.ts`（792 行）的 schema 生成与派发桥能对着**一个类型**写。**五处判断**：八个失败分类**是枚举不是联合**（八格都没有载荷，而超时／取消／底座死掉互不包含，每格要求调用方换一个下一步）；`PtcRunSpec` **组合而非继承**（`C302`）；`TimeoutMs` 用 `Optional<double?>` 表达**三态**（省略／显式 null／数字，`C004`）；新增上游没有的 `ToWire`／`TryParse` **拼法表**（`ptc.ts` 把 `kind` 渲染进给模型看的那句话），解析严格——认不出就抛；`SandboxEnforcement` 这个两值联合落在 L4 的 `Dsh.Session`（**词表跟着消费者走**），语义边界写明"**这是自报，不是证明**"。⚠️ 这一片把覆盖账的两种说法分开了：按去重判据名 **14 / 14**，但**"唯一因"只有 12 个**——T7「服务没注册」一个因打红 5 条，而判据 6／7 判的是 **provider 侧**行为，本仓一个 provider 都没有 ⇒ 今天是**形状钉子**，不计入"有自己那个因"的账。**14 条变异 14 红 / 0 绿 / 0 编译失败 / 0 挂住**。一处新差异 `C313`（**gap**：`PtcRunRequest.SandboxPolicy` 是 `object?`——服务定义包在 L4、策略记录在 L5，同层又不许横向边）。以及 **`session/checkpoint-policy` 的语义耐久检查点**（B3.9d：上游 `packages/session/session-checkpoint-policy/src/index.ts` **83 行** / spec **260 行 / 11 个 `it`**（request boundary 4、tool and step boundaries 5、lifecycle 2）。三条监听器只有一个动作——`await ctx.sessions.flush(session)`，真正的设计问题是**在哪一刻等**，以及**等不到的时候谁不许被调用**：模型请求边界上，下游流的**拉取**被推迟到请求前缀落盘之后（拒绝 ⇒ 适配器一次都不被请求）；顶层工具派发边界上，落盘之后**必须重读一次信号**（取消可能正好落在这一等里，不看一眼就派发，会让一次已放弃的调用照样跑出副作用）；步骤边界上把上一步提交的那批落盘。落成 `src/Dsh.Session.CheckpointPolicy`（`CheckpointPolicy.cs` 280 行）＋ `test/Dsh.Session.CheckpointPolicy.Tests`（**14 条**）。**上游 11 个 `it` 全部 1:1**，第 11 条改判——ESM 的默认导出陷阱在本仓**构造不出来**（插件是声明对象，`C036`/`C050`），改成「声明里写着什么 ＋ 声明真的在拦人」；⚠️ 这里的正对照与上一片不同：本片构造函数只取 `sessions`，所以「直接 new 会抛」**不是**正对照，能证明"没激活"的只有 `FiberState.Pending` ＋「监听器确实没挂上」两条一起。自有 3 条各钉一个上游没断过的口子（包裹层把 chunk 吞掉——上游 `drain()` 全丢掉、`agent === undefined` 那半、`exec.agent` 不是会话主体 `C312`）。**15 条变异 15 红**（去重后打到 13 条判据）。⚠️ **第一轮两处 GREEN 都是信息**：①「把 `next()` 提到 `await flush` 之前」是**哑变异**——`next()` 只取回一个生成器对象，函数体要到第一次 `MoveNextAsync` 才跑，于是「构造」这个时刻在 JS 与本仓**都不可观测**，上游那句 *delay construction of the downstream model stream* 实际约束的是**拉取**（改成「先收进缓冲再检查点」才红）；②「检查点后不复查信号」被注册表 `DispatchBodyAsync` 的同款闸门兜底 ⇒ 判据要补「**内层包装器一次都没被叫**」才分得出两者（代码与上游 1:1 不动）。**上游 2 条 e2e 未收**（`crash-recovery.e2e.ts` 要 agent loop 本体 ＋ `SIGKILL` 编排，且上游在 Windows 上本来就 `skipIf`），如实挂账）。本仓含 `src/`（**41 个工程 / 371 个 `.cs` / 95,983 行**）、`test/`（**48 个工程 / 404 个 `.cs` / 101,929 行**）、`porting/`（五本账）与 `corpus/`（差分语料目录）。实测 **5,488 通过 / 5 跳过 / 0 失败（5,493）**（5 条跳过全部是环境相关的符号链接用例）。

## 一源七参考

| 参照物 | 角色 | 锁定的 commit | 冲突时谁说了算 |
|---|---|---|---|
| `deepseek-harness` | **行为源**：协议、事件、持久化格式、顺序与错误语义 | `687f282e` | **dsh 说了算** |
| `openclaw.net` | **实现参考 A**：C# 惯用法、工程基线属性组合、可借的部件形状 | `108eb8c3` | 只在"这段 C# 该怎么组织"上说了算 |
| `agent-framework/dotnet` | **实现参考 B / Agent 底座**：`AIAgent` 契约、`AgentSession`、流式契约、装饰链 | `a8e284c`（**当时以包 1.23.0 为准**） | 只在"Agent 外壳长什么样"上说了算 |
| `SharpClawCode` | **实现参考 C**：同品类同语言同版本已成型的写法与已踩的坑 | `4ee795ef` | **不算**——只作旁证，不作依据 |
| `Thalos.NET` | **实现参考 D**：**架构护栏与契约测试怎么写**（分层/反射规则变成会红的测试） | `89d4bffa` | 只在"怎么验证"上说了算 |
| `aihappey-agents` | **实现参考 E**：线路级回放落点、agent 投影方向、凭据隔离 | `4263d835` | 只在"验证落在哪一层"上说了算 |
| `Cordis.NET` | **实现参考 F**：**同一份上游 cordis 的第二个 C# 移植**（**锁在同一个 upstream commit `687f282e`**）——第二译本、C# 适配线索、"跑上游原测试"的门禁思路 | `177ddd5d` | **不算**——只作线索，没有裁决权（`N014`） |

一句话：**行为只照 dsh；写法与验证方式从七个参考里挑，由本项目自己的工程基线定稿。**

> 六个 C# 参考互相打架时，不需要判断"谁赢"，只需判断"哪个更贴合本项目基线"——这是参考制与分工制的根本差别：**参考制下没有权威，只有候选。**

**七个参考各提供"不重叠的那一份"：**

| 参考 | 唯一能提供的 | 明确不提供 |
|---|---|---|
| A `openclaw.net` | 同构的工程基线（AOT + 源生成 + CPM）怎么配 | 行为、版本（它的 MAF 是 1.10.0） |
| B MAF | `AIAgent` / `AgentSession` 的真实契约 | 回合语义 |
| C `SharpClawCode` | **1.23 线的 API 形状历史证据**（本仓基线已升 1.28.0） + 七处已踩的坑 | 工程基线（C# 13 / 无 AOT / xunit 2.9.3） |
| D `Thalos.NET` | **让架构约束不靠自觉**（ArchUnitNET + Roslyn 扫描 + 契约测试基类） | 行为、依赖生态（ZeroAlloc 全家）、TFM |
| E `aihappey-agents` | **回放该落在 HTTP/线路层**；一个方向刚好相反的校准样本 | 行为、**可运行性（不能独立构建）**、TFM（`net11.0` rc） |
| F `Cordis.NET` | **同一段 cordis 语义在 C# 里的第二种译法**；"这段在 C# 里会撞什么"的适配日志；**把上游 TS 原测试拉下来跑**的门禁思路 | 行为裁决权；`app-boot`/`profile-boot`/`apps/cli`（**它不覆盖**）；`Cordis.Composition` ≠ 本仓 `ProfileContext` |

- 与 OpenClaw.NET 的**三个语义冲突已随落位变更退役**（会话模型、插件模型、配置映射），五个取舍仍在 → `porting/06-target-reference.md`
- 与 MAF 的**六条决策 D1–D6** 与六条差异 → `porting/07-agent-runtime-maf.md`
- 与 SharpClawCode 的**七处"看起来能复用、其实不能"** → `porting/08-peer-implementation-sharpclaw.md`
- 与 Thalos.NET 的**七处不能借** + 会话权威第三种解法 → `porting/09-reference-thalos.md`
- 与 aihappey-agents 的**五处不能借** + 两级回放 → `porting/10-reference-aihappey.md`
- 与 Cordis.NET 的**三借三不借** + 引入形态决策（读本 / 生产依赖 / 测试侧对拍） → `porting/12-reference-cordisnet.md`

> **四个必须知道的判断**
>
> 1. **MAF 基线与 openclaw.net 对齐。** 上一版跟宿主的 **1.10.0**，落位自建后改为 **1.23.0**（与 `SharpClawCode` 同版本）；**2026-11-09 用户显式决策升到 1.28.0**，与 `openclaw.net/Directory.Packages.props:45` 一致，`Microsoft.Extensions.AI.Abstractions` 同步 10.10.1 → 10.11.0（1.28.0 nuspec 要求）。代价：`SharpClawCode` 不再是同版本活证据，1.28.0 的签名判断须交叉验证（1.28.0 包内 XML → `openclaw.net` 同版本调用点 → 仓库 `main`）。
> 2. **基线唯一，升级需显式决策**（`N007` / `N009`）。参考里出现过 1.10.0（A）/ 1.23.0（C）/ 1.25.0（D、E）三个 MAF 版本；本仓 2026-11-09 起取 **1.28.0**，理由是同组织双仓共用外壳基线，不是「别人升了」的自动跟进。升级即换基线：改 CPM 一处 + 传递依赖对齐 + 重跑 B3.5 验收表 + 记一行包版本变更，不写条件编译垫片。
> 3. **六个 C# 参考都不进依赖图。** 不引项目、不引包、不共用 DTO。`Dsh.slnx` 里出现任何 `OpenClaw.*` / `SharpClaw.*` / `Thalos.*` / `AgentHappey.*` / `Cordis.NET.*` / `Cordis.` 引用即为违规（`04-layers-and-seams.md` 自查项）。
> 4. **D、E、F 提供的是"怎么验证"，不是"验证什么"。** 它们加进来让 6 条纪律从"文档约束"变成"会红的测试"（架构分层、反射收敛、事件映射完备、独立性扫描、存储契约、线路级回放），**但没有提供任何一条行为决策**。若哪天它们开始影响"dsh 应该输出什么"，就是参考制失控的信号。

> **六个 C# 参考都是读本，不是依赖。** 它们不引项目、不引包、不共用 DTO，`Dsh.slnx` 里出现任何一个即为违规。
>
> 其中 `SharpClawCode` 最危险：它与我们同品类、同语言、几乎同量级（63,370 行 vs 脊柱 65,606 行），因此最容易诱发"直接拿来用"。但它的目标是"够用的编码 Agent"，我们的是"可被逐字节验证的协议实现"——它的每一处务实简化，在我们的验收标准下都是一条差异。**而且它与我们的工程基线冲突**（C# 13 / 无 AOT 声明 / xunit 2.9.3）。
>
> `Thalos.NET` 与 `aihappey-agents` 的危险方向相反：它们会让你**以为验证方式可以随便换**。前者的 `ZeroAlloc` 全家与 `net8.0;net10.0`、后者的 `net11.0` rc 与 provider 词汇内部模型，都不能进本仓。
>
> `Cordis.NET` 的危险方向又是一种：**它锁在与我们同一个 upstream commit 上**，看起来像"同题的答案"，而且 `Cordis.NET.Core` 已经在 nuget.org 上发布（`0.2.1-alpha.1`），技术上可以直接引。但它**不覆盖** `app-boot`/`profile-boot`/`apps/cli`（本仓 B4 整批都在它射程外），而 `Dsh.Cordis` 已被本仓 **20 个工程、74 个 `.cs` 文件**引用——换内核等于推倒已完成的批次。更要紧的是：引依赖会把期望值的来源从"上游 TS"换成"另一个人的翻译"，**"行为等价于 dsh"就被偷换成"行为等价于 Cordis.NET"**。⇒ 登记为只作读本；将来唯一可接受的形态是**测试侧对拍**（`N014`）。

## 为什么是"行为等价重写"

行为源 646,340 行 TS/TSX、356 个包、62 种会话事件类型、4 段格式迁移链，且处于 developer preview、明说会有破坏性变更。逐文件翻译与 AI 逐段翻译都会把成本推到最后 20% 的边界行为上（流式顺序、截断语义、恢复分叉点、BOM、Map 迭代顺序）。

本项目把"等价"变成**可自动验证的东西**，而不是一句口号：

| 证据 | 载体 |
|---|---|
| 测试移植 | 上游 319 个测试文件逐条对照（`porting/01-baseline.md`） |
| 差分语料 | 上游自带的 712 个 golden `.jsonl` + 13 条计划语料（`corpus/`） |
| 线路形状 | 6 类协议面的字段名/顺序/默认值（`porting/01-baseline.md` 第 3 节） |
| 差异登记 | **64 条**已编号差异，五要素齐全（`porting/differences.jsonl`） |

## 目录

```
porting/
├── 00-reference.md                一源七参考 + 规模指纹 + 决策漂移记录 + 同步策略
├── 01-baseline.md                 行为基线账（四类证据的施工图）
├── 02-differences.md              差异登记账（由 differences.jsonl 渲染）
├── differences.jsonl              差异机器可读源（340 条）
├── 03-acceptance.md               验收账（体检报告模板 + 七参考对照审计 + 未闭合风险）
├── 04-layers-and-seams.md         分层、12 个接缝、Cordis→C# 映射、架构护栏
├── 05-roadmap.md                  批次表（含 B3.5）、对照锚点、技术选型、工作量估算
├── 06-target-reference.md         实现参考 A（OpenClaw.NET）：可借的形状、三个退役冲突、五个取舍
├── 07-agent-runtime-maf.md        Agent 底座 MAF（1.23 线记录；本仓 1.28.0）：两层职责、决策 D1–D6
├── 08-peer-implementation-sharpclaw.md  参考 C：可借的十种形状、不可借的七处
├── 09-reference-thalos.md         参考 D：架构护栏、契约测试、错误码纪律、会话权威第三解
├── 10-reference-aihappey.md       参考 E：HTTP 边界回放、投影方向、凭据隔离
├── 12-reference-cordisnet.md      参考 F：cordis 内核的第二译本、C# 适配线索、引入形态决策
├── reference-lock.json            行为源指纹
├── reference-lock.openclaw.json   参考 A 指纹
├── reference-lock.agentframework.json  参考 B 指纹
├── reference-lock.sharpclaw.json  参考 C 指纹
├── reference-lock.thalos.json     参考 D 指纹
├── reference-lock.aihappey.json   参考 E 指纹
├── reference-lock.cordisnet.json 参考 F 指纹
└── scripts/count-scale.py         规模指纹复算
corpus/                            差分语料（13 条已规划，0 条已录）
```

## 先读哪份

1. **要判断这个项目值不值得做** → `porting/05-roadmap.md` 第 0、1 节（路径选择与范围三档）
2. **要知道代码往哪写** → `porting/05-roadmap.md` 第 3 节（`Dsh.slnx` 布局）+ `porting/04-layers-and-seams.md`
3. **要知道 Agent 怎么挂到 MAF 上** → `porting/07-agent-runtime-maf.md`
4. **要知道七个参考各借什么、不借什么** → `porting/06-…` 第二节、`08-…` 第四节、`09-…` 第四节、`10-…` 第四节、`12-…` 第四、六节
5. **要接手写代码** → `porting/04-layers-and-seams.md`（分层与接缝）、`porting/05-roadmap.md` 第 2 节（批次退出判据 + 对照锚点）
6. **要验收** → `porting/03-acceptance.md`
7. **要知道哪些地方"看起来一样其实不一样"** → `porting/02-differences.md`
8. **要知道架构纪律怎么变成红灯** → `porting/09-reference-thalos.md` 第三节

## 动工前必做

```bash
# 1. 七个参照物是否漂移（只有第一个是停工门槛，其余六个只影响"借的形状/验证方式是否还成立"）
python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/deepseek-harness" --dest porting/reference-lock.json
python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/openclaw.net" --dest porting/reference-lock.openclaw.json
python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/agent-framework" --dest porting/reference-lock.agentframework.json
python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/SharpClawCode" --dest porting/reference-lock.sharpclaw.json
python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/Thalos.NET" --dest porting/reference-lock.thalos.json
python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/aihappey-agents" --dest porting/reference-lock.aihappey.json
python <skill>/scripts/reference_lock.py check \
  --repo "E:/GitHub/Cordis.NET" --dest porting/reference-lock.cordisnet.json

# 2. 差异台账是否合规
python <skill>/scripts/diff_register.py lint --dir porting

# 3. 规模指纹是否仍与账本一致
python porting/scripts/count-scale.py --repo "E:/GitHub/deepseek-harness"

# 4. 参考制的执法检查 —— T 批之后由 tests/Dsh.Architecture.Tests 接替（T006–T008）
#    在架构测试就位之前，先手工跑这两条
grep -r "OpenClaw\.\|SharpClaw\.\|Thalos\.\|AgentHappey\|Cordis\." Dsh.slnx src/*/*.csproj   # 应为空
grep -rl "Microsoft.Agents.AI" src/                                               # 只应命中 Dsh.Agent.Maf
```

## 关键数字（一句话版）

- 脊柱（B0–B5）+ 测试基建 = **65,606 行**，占行为源全仓 **10.2%** —— 这是本项目的实际范围
- UI（React + Electron）**168,434 行不移植**（本仓不做 UI，这是范围声明）
- 落位方式：本仓自建 `Dsh.slnx`，**41 个 `src` 项目全部自己写**（`src/` **371** 个 `.cs` / **95,983** 行；`test/` 48 个工程 / **404** 个 `.cs` / **101,929** 行）
- 工具链：**`net11.0` / C# 15**（SDK **`11.0.100`**，2026-11-10 正式发布 / STS；2026-11-12 由 RC3 `11.0.100-rc.3.26522.148` 升上来，见 §384）。`global.json` 单点锁定 GA（`rollForward: latestPatch` + `allowPrerelease: false`，不再吃预发布）；`Directory.Build.props` 的 `TargetFramework` / `LangVersion` 一条没改。SDK 装在用户级 `DOTNET_ROOT`，构建前把它加进 `PATH` 后 `dotnet --version` 应报 `11.0.100`（用 `dotnet --list-sdks` 确认）；旧文档写的 `~/.dotnet` 里只有 RC3，不再使用
- 测试：全仓 **5,488 通过 / 5 跳过 / 0 失败（总计 5,493）**，**44 个测试工程**（逐工程有汇总行的那些；`test/` 下另外 4 个 `Dsh.TestSupport.*` 辅助工程只提供夹具、不跑用例，合起来是 48 个），逐工程数字见 `porting/11-test-baseline.md` 第 78 次。本片（§207 的 `ptc-runtime`）**新增一个测试工程** `Dsh.Ptc.Runtime.Tests`（**14 / 0**，上游 `packages/ptc-runtime/ptc-runtime` 的 **9 个 `it` 全部 1:1** ＋ 自有 5 条），其余 43 格逐位一致，**14 条变异 14 红 / 0 绿 / 0 编译失败 / 0 挂住**。⚠️ 这一轮撞 90 秒上限的是**五个**（`AgentLoop` / `Boot.Host` / `Cli` / `Llm` / `Loader`，比上一轮多两个——`AgentLoop` 与 `Cli` 平时是 0 秒与 1 秒），单独重跑取得 **179 / 70**，另三个走降级链 **31 / 96 / 78**，逐位等于基线；降级链里 `Llm` 的 `AdapterStreamTests` 与 `Loader` 的 `IsolationTests` 又一次**只有逐方法**才拿到数。细节见 `05-roadmap.md` §207
- T 批**自建**场景框架 + 回放 + 归一化，**12–18 人日**（不是复用红利，是从零写）
- MAF 外壳单列 **B3.5**，**8–12 人日**（接线成本）
- 自建 `DshToolExecutor`（审批/策略/审计）并入 B3，B3 升至 **28–36 人日**
- 同族对照 **不改变估算**（省的是试错次数，不是工时）
- 等效工作量估算 **144–198 人日**（不是排期承诺，是"做到等价需要多少工作"的估算；自建落位比嵌宿主多 20–27 人日）
- 参考 D/E 带来的**验证强度升级**另计 **+6–10 人日**（架构测试项目、契约测试基类、线路级回放夹具），**未计入**上面那个区间——它是"验得更严"的成本，不是"范围变大"的成本

## 许可证

七份参照物均为 MIT（`aihappey-agents` 的许可见其上游 `LICENSE`）。本项目为行为兼容重写，不复制上游源码，但协议、事件名与持久化格式源自 `dsh`，工程基线属性组合参考 `openclaw.net`，Agent 外壳契约来自 MAF，架构护栏与契约测试形式参考 `Thalos.NET`，线路回放落点参考 `aihappey-agents`，cordis 内核的第二译本与 C# 适配线索参考 `Cordis.NET`，须保留 MIT 声明与来源说明（见 `porting/03-acceptance.md` 未闭合风险）。六个 C# 参考项目只作设计参考，不复制其代码。
