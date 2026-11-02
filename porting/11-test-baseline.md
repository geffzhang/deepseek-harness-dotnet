# 测试基线（逐工程）

由 `for p in test/*/*.csproj; do dotnet test "$p" --no-build` 逐工程串行实测得到。
**口径**：只认每个工程自己的 `已通过!` / `失败!` 汇总行；合计 = 各工程 `通过` 相加。
**glob 必须用 `test/*/*.csproj`**（`*.Tests.csproj` 会漏 `Dsh.TestSupport.SessionSnapshot`，§85）。
**为什么逐工程记**：只看合计发现不了"某个工程少了若干条"（2026-10-25 在这上面绕过两轮）。
⚠️ **`Dsh.Llm.Tests` 会报残缺汇总**：§129 批量跑报 **77**、§130 报 **81**、§138 报 **83**，单独重跑都是 **96**。条数与下表不符就单独重跑该工程。§130 那次还把 `Dsh.Session.Tests` 卡到 15 分钟超时（同一个挂起家族，单独跑 264 ms 全绿）。§138 那次更直接：批量跑里这个工程跑了 **37 分钟**（单核 100%，`CPU 1738s / 墙钟 2200s`），掐掉进程后它才吐出一行「83 通过、197 ms」——**残缺汇总的"持续时间"也一起残缺**，看到 197 ms 就别信那个数。单独重跑 9 秒 96 通过。**这一条仍未查明根因**，只知道症状稳定在"批量跑"这一侧。
⚠️ **同一族还有 `Dsh.Session.Tests`**：§130 卡过一次，§140 又卡了一次（批量串行里 10 分钟没有汇总行，掐掉后单独跑 312 通过 / 255 ms），§145 报 **289 / 904 秒**（单独 312 / 11 秒）。两个工程都按"批量跑出怪数就单独重跑"处理，别在批量输出上找根因。**这个家族不出事的轮次也是随机的**：§145 那一轮 `Llm` 与 `Loader` 都正常给了全数，只有 `Session` 塌了；§146 反过来——`Session` 正常，`Loader` 报 71 / 904 秒。**§153 又多一个成员**：`Dsh.Boot.Cmdline.Tests` 串行里跑满 **901 秒**（无汇总行），单独重跑 **26 通过 / 4 秒**，连跑三遍都稳。所以判据只能是「单独重跑对不对得上」，不能是「它在不在名单上」——名单是人记的，家族不是。**§156 的最新成员是 `Dsh.Boot.Host.Tests`**（整套连跑 15 次里 4 次主机不退出，串行化后 12 次里 1 次；见下面第 34 次那一段）。

| 通过 | 跳过 | 工程 |
|---:|---:|---|
| 179 | 0 | `Dsh.AgentLoop.Tests`。§195：`AbortRacesTests` 10 → **13**（`ThrowIfAborted` 与 `Any` 三格，取消原语上移 L1 之后补的判据）。§185，B3.4i：**配置启动失败的上报 ＋ `agent-loop/config-start-failed`**——上游 `reportConfiguredStartupFailure`（424–447，24 行）与 `interface Events` 里那条事件声明（239–250，12 行）落成 `AgentLoopStartup.cs`（161 行），判据 `AgentLoopStartupTests` **13 条**（**+13**）。四处设计决定：事件名是常量、载荷是记录（`C266`，拼错一个字母两边都不报错 ⇒ 判据钉字面量）；派发自己写循环（`ResolveListeners` 快照 + 逐条隔离，`threw`/`rejected` 两条文案不同）；所有权闸门在最前面（拆解期间一条日志都不留，判据带正对照）；`error: unknown` → `object?` 且 `null` 渲染成 `undefined`（`C267`）。**一次判据先红、实现没错**：上游用 `errorChain`（`boom`）而不是 `String(error)`（`Error: boom`），第一版五条判据按后者写。**12 条变异 12 红 / 0 绿 / 0 编译失败**；M5 第一版 BUILD-FAILED（CS1524，整块换掉）、M8 第一轮 TIMEOUT（残留 testhost）。§184，B3.4h：**`static Config` 的 schemastery 面**——上游 `index.ts` **344–356 行**（13 行）落成 `AgentLoopConfigSchema.cs`（声明 `Node` ＋ 解析入口 `Parse`），判据 `AgentLoopConfigSchemaTests` **16 条 `[Fact]`**（**+16**）。四处设计决定：公共入口不新造（`SchemaNode.Validate` 已是 standard-schema 入口）；缺省 10 写两遍＝双闸门（schema `.Default` 与 record 初始化器，M3/M12 各打一边）；空串 resume 原样进结构体（schema 故意没有 `min(1)`，`AnEmptyResumeIdIsAcceptedByTheSchema` 判接受这半边）；缺席键不进结果字典（resolver 对缺席可选键不给条目 ⇒ 一律 `TryGetValue`，第一次跑 9 条红全在 `KeyNotFoundException`）。一处换判法：resolver 错误消息带 JSON 路径前缀（`$.agents[0].sessionId …`），六个消息断言改 `Contains` 切片。**12 条变异 12 红 / 0 绿 / 0 编译失败**（M1/M10 第一轮 TIMEOUT 是残留 testhost，`taskkill` 后单跑全红）。`C265`（accepted：schema 收得下 2^53−1、`int` 装不下 ⇒ `ReadInt` 显式拒 `exceeds int32 range`，C263 的另一半，判据分"schema 层接受"对照与"Parse 拒"守卫两半）；`C264` 收窄（gap 只剩"装载层还没调用 `Parse`"）。§183，B3.4g：`agent-loop/index.ts` 的**工厂外壳**——第 1–340 行减去 210–259（`StoredSession` / `PreparedAgent` 与那条 `declare module` 留给 `prepare`/`create`），约 **290 行**：`INACTIVE_STATES`、`turnBoundaryProjectionSchema` ＋ 它的单元、`throwCollectedFailures`、`FactoryOwnership`、`raceAbort` / `raceAbortCall`、`assertAgentOptions`、启动器身份三件、`Config`、`validateConfiguredAgents`。**55 次执行** = 44 条 `[Fact]` ＋ 3 条 `[Theory]`（2 ＋ 2 ＋ 7 行）＝ `AbortRacesTests` 10 ＋ `AgentLoopAdmissionTests` 12 ＋ `FactoryOwnershipTests` 13 ＋ `TurnBoundaryProjectionTests` 20。**六处设计决定**：`CancellationToken` 放不下原因 ⇒ 自建 `AbortController`/`AbortSignal`（原因存 `object`，**先写原因再 `Cancel()`**，`M12` 红 5 条）；取消不算拆解失败（方向更宽，`C262`）；`FactoryOwnership` 三类工作分开收（`Track` 调用／`TrackStartup` 等／`TrackWrapper` 等但失败不算）；**撤销按条目身份删**（C# 的两个 `Func<Task>` 按目标+方法相等，`List.Remove` 会把两份并成一份）；`turnBoundary` 纯宿主投影（无关事件返回**同一引用**，`StateVersion = 2` 是已发出去的号）；schema 的**键缺席 ≠ 键是 null** ＋ **两种数字背书**（`2.0` 只能走 double 那一支）。上游对照面 `config-session-id.spec.ts` **541 行 / 16 个 `it` / 17 次执行**，本片只吃"构造之前"那三条（第 2 条 `sessionId: ''` 是 `static Config` 的 zod `min(1)`，落下一片）。**42 条变异 42 红 / 0 绿 / 0 编译失败**：**M18 第一版绿**——判据在"续体还没跑"那一刻读到 0，**那个 0 是真值、不构成判据** ⇒ 补确定的落地点（先 `await` 那条已失败的任务，再 50 ms 窗口）；**M41 的牙齿只在一格上**（`2.0` 这种小数写法）⇒ 补 `TheStateSchemaAcceptsAnIntegralNumberWrittenWithAFraction` 并把预期收窄；M19/M20 第一版编译不过（CS0168 / CS0414）；M6/M24/M29 第一轮 TIMEOUT（挂住的家族，单独重跑全红）。§182，B3.4f 第二片：**注册表本体**——上游 `packages/core/agent/tests/agent.spec.ts` 剩下的 **14 个 `it`**（`describe('AgentRegistry')` 9 ＋ `describe('AgentRegistry factory seam')` 4 ＋ `describe('explicit cancellation contract')` 1），**14 / 14 落地**＝ `AgentRegistryTests` **14 条**。三条换了判法：第 1 条整条建立在 `ctx.inject(['typert'])` 上（本仓没有 typert 协议，`C081`／`C119` 同一族的第二处）⇒ 改判「同一条活条目查询的三个相位」；工厂接缝第 4 条建立在 `symbols.original`（本仓没有 traced proxy，`C260`）⇒ 改判「登记的就是那一个实例、槽里没有幽灵」；取消契约那条是编译期类型相等 ⇒ 落成 `IAgent.Cancel` 的**元数据**判据（参数个数、首参类型、次参可选）。另补两处上游只写在注释里的事：「未公告的插入不发销毁」与 `register`／`setFactory` 的 effect 归属（`C261`，上游靠 cordis 的 `this.ctx` 重绑，本仓显式收 `caller`，**取错不报错** ⇒ 两条判据都走真插件 fiber）。**19 条变异 18 红 / 1 绿**：绿的是 **M1（诊断变异，预期绿）**——上游那条 `stale/idempotent detach cannot remove a replacement` 的撤下闭包是**单发**的，第三次调用到不了 `DetachEntered` ⇒ 把条目身份判定换成「按 id 删」照样全绿，**那半句名字没有判据在管它**（上游自己也标了 `v8 ignore next`）；M11 少红一条是**预判写宽了**（同步抛的监听器在 `Emit` 下照样让创建失败）；M19 必须同改接口与唯一实现者，只改一边是 BUILD-FAILED。§181，B3.4f 第一片：`packages/core/agent` 的**发起者作用域**——源在 `index.ts` 的 `AgentRegistry` 里（initiator 那半），上游 `agent-initiator.spec.ts` **265 行 / 12 个 `it`**，**12 / 12 落地**＝ `AgentInitiatorTests` **12 条**，另外在 `StopsNewBoundaries…` 里补了一句上游没判过的"排空中读仍然可用"。**3 条按"改方向"处理**：可覆写的 `then`、`Symbol.species`、跨 realm Promise 在 C# 都没有对应物（`Task` 没有虚的观察者入口、没有物种构造、没有 realm）⇒ 各自改判成"排空等的是任务结算"、"已结算的边界放且只放一次"、"归属跟着执行上下文流过线程池"。机制映射：`AsyncLocalStorage.run` → 保存旧值 ＋ 设新值 ＋ **同步段 `finally` 还原**（留到任务完成就晚了）；`disable()` 没有对应物 ⇒ 三态机 ＋ 读路径守门（`C255`）；只跟踪 `Task`，`ValueTask` 边界不排空（`C256`）；`internal/status` 的"祖先卸载提前关闭"不移植（`C257`）。**11 条变异 9 红 / 2 绿**：2 条绿各写明理由（M9 幂等守卫当前没有双放路径、M11 另一个清理条目兜底），M1–M8 ＋ M10 全红；第一版 M7 是哑的（改条件后仍落到 `else`，§173 M4 复发一次），换成"已结算就提前 `return`"后**只红 1 条**——已结算那条路只有一条用例在判。§180，B3.4e：`packages/core/agent/src/archive-admission.ts` **38 行** / `tests/archive-admission.spec.ts` **92 行 / 3 个 `it`**，**3 / 3 落地**，另补 2 条自有 = **5 条**。上游那三条经注册表铺场景，本仓改成直接喂一个查询委托（`InstallTurnArchiveAdmission` 收的就是 `Func<SessionId, IAgent?>`）——这一片因此能从注册表里先切出来。补的两条判上游判不到的两件事："状态快照在读 `next()` 之前"（上游三条里没有内层提供方会改状态 ⇒ M1 只红这一条）与"问的时候不按停止键"（把两个监听器合成一个能让上游三条全绿）。**11 条变异全红 / 0 绿 / 0 编译失败**。`C254`：`SessionActivity` 与两条 `workspace/*` 事件名落在 L4 `Dsh.Session`（本仓还没有 `Dsh.Workspace`，放进 L5 会让将来的 Workspace 注册表反向依赖 L5；`Kind` 是开放字符串，因为它不进日志、没有线格式契约）。§179，B3.4d：`packages/core/agent` 的前三片——`consumed-work.ts` **109 行 / 11 个 `it`**、`dispatch.ts` **176 行 / `describe('agentEvents()')` 3 个**、`model-selection.ts` **132 行 / 4 个 `it`**；**18 个上游 `it` 全部落地**，其中"注入的主体赢"那条按"改方向而不是改判据"换成了"两个代理各铸一个作用域、互相不该听见"（§177 M15 同族：这一支在本仓不可观测）；另补 5 条自有 ＝ `ConsumedWorkTests` 12 ＋ `AgentEventsTests` 3 ＋ `ModelSelectionTests` 8 = **23 条**。26 条变异（`Dsh.AgentLoop` 24 ＋ `Dsh.Session.Json` 2）**全红 / 0 绿 / 0 编译失败**。⚠️ 本片补上的真缺口：`ModelSelectionMessageSource` 原本没进 `MessageJson.EncodeSource` / `MessageReader.ReadSource` 两个 `switch` —— 切模型那句通知**在真的要落盘那一刻**才抛 `NotSupportedException`，切片内 14 条用例全绿、整仓 0 警告（`C252`）。§174，B3.3 把 `runtime-context` 的两处投影收进同一个工程：**12 ＋ 8 = 20 条**——`SystemPromptProjectionTests` 12（上游 `system-prompt-projection.spec.ts` 8 个 `it` ＋ 自有 4）与 `RuntimeContextProjectionTests` 8（上游 `runtime-context.spec.ts` 1 个 `it` ＋ 自有 7）。上游那 9 个 `it` 全部落地；23 条变异 **22 红 / 1 绿并明写不可观测**（M22 先订阅再恢复）。§173，B3.2：上游 `agent-loop/src/inbox.ts` **244 行 / `inbox.spec.ts` 278 行 / 7 个 `it`**；**15 个方法 / 18 次执行**——14 条 `[Fact]` ＋ 1 条 4 行的 `[Theory]`（坐标守卫那四支）。上游 7 个 `it` 全部落地，另补 8 条自有：`claim` 的三位、两条列表的扫描顺序、空操作不落事件、坐标守卫其余四支、「丢弃先于插入」、`inserted` 与调用方脱钩、一个监听器抛错不拖累别人、wire schema 的规范化。33 条变异 **32 红 / 1 绿并明写不可观测**（M4 与第四个合取项重复）） |
| 96 | 0 | `Dsh.Ai.ChatClient.Tests` |
| 221 | 0 | `Dsh.Ai.DeepSeek.Tests` |
| 54 | 0 | `Dsh.Ai.Retry.Tests` |
| 231 | 0 | `Dsh.Ai.Tests` |
| 39 | 0 | `Dsh.Approval.Tests`（§202，B3.8c：`packages/interaction/user-approval` 的审批接缝——`ApprovalService` 的 `RequestAsync` / `SetPolicy` / `DecideAsync` ＋ `OverrideOf` / `EffectivePolicy` / `StaticSetApprovalPolicy` ＋ `approval:policy` 上下文贡献。上游 `tests/approval.spec.ts` 的 **32 个 `it` 全部 1:1 落地**（`describe('ApprovalService.request')` **20** ＋ `describe('approval policy …')` **12**），另补 **7 条自有** ＝ `ApprovalRequestTests` **23** ＋ `ApprovalPolicyTests` **16**。⚠️ **§200/§201 一路记的"21 ＋ 11"是错的**：总数 32 没错，分项错了一格——`grep -c` 拿总数、再用减法推另一半，两个错抵消。教训：**分项要按 `describe` 分组各数一遍**（`awk '/^describe\(/{n=$0} /^\s*it(\.skipIf|\.each|)?\(/{c[n]++} END{…}'`）。**7 条自有各钉哪个分支**：裸值结局（JS `waterfall` 收裸值）／`Task<object?>` 解箱（Post Promise 自动穿透）／`(ApprovalOutcome)7` 归一（"类型正确、词表之外"的合法 C# 值）／切换通知两个方向／同值不写日志／提示词服务后挂时的延迟注入（`C294` 反方向）／"信号已中止"排在 `never` 之前。**夹具**：`Session` 是封闭类型 ⇒ 假会话造不出来，`StoreMountedAsync` 走 `SessionStore.Create`（只有经存储的会话才挂发布钩子）；"append 在提交点之前失败"用重入守卫造并判"日志里没有半边"（`C299`）。**20 条变异 20 红 / 0 绿 / 0 编译失败 / 0 挂住**；两条故意不写（`SetResult` 改不动、`MessageJson` 删支是"编不出来"不是"判住了"），M7 的 expected 从猜的 4 条改成实测 2 条） |
| 34 | 0 | `Dsh.Architecture.Tests`（§209，B3.9f **+2**：`ToolSeamVisibilityTests`——`ToolRuntime` 上的 `internal` 方法**恰好**是那六个、且 `StagedStep`/`ToolStage` 不是公开面。这次是**读元数据**（`IsAssembly`/`IsNotPublic`），因为把 `internal` 改成 `public` 之后编译、16 条 staged 判据、18 条变异全都不会红 ⇒ 只能由一条专门问"这道边对谁开"的护栏守。2026-11-01：引入参考 G ⇒ `BannedPrefixes` 6 → 8、`EveryBanHasATeeth…` 加两行 **+2**；§169，B4.24：架构护栏 `T007` ＋ `T008`；§190，B3.7 补 `UnionShapeTests` **3 条**（联合形状：该是联合的清单 / 三件齐 / 不该是联合的清单，判元数据不判源码文本）⇒ **18 个方法 / 32 次执行**——14 条 `[Fact]` ＋ 4 条 `[Theory]`，行数 6 / 5 / 4 / 3。**上游没有对照物**：这是本仓自己的架构红线，期望值来自 `04-layers-and-seams.md` 第六节与 `Directory.Packages.props` 的依赖纪律（"参考 D 的依赖生态一个都不引" ⇒ 不引 ArchUnitNET，改用 BCL 自带的 `System.Reflection.Metadata`）。⚠️ 这一族的判据代码就住在测试工程里 ⇒ **变异改的是判据自己**，15 条全红；其中 `MentionsOutsideAReferenceElementAreNotViolations` **任何单一变异都弄不红**（元素名过滤与 `StartsWith` 是两道独立守卫），是护栏不计入覆盖账） |
| 32 | 2 | `Dsh.AtomicWrite.Tests`（§144：`packages/util/atomic-write` 的 `writeFileAtomic` ＋ `withFileLock`；上游 28 条 `it` / 36 次执行 → 8 ＋ 23 次，另补 5 条自有。跳过 2 条：符号链接创建权限、Windows 上真探针判不了「进程真退出」） |
| 399 | 2 | `Dsh.Boot.AppBoot.Tests`（⚠️ 这一格此前**没跟着刷新**：写着 387，而第 49 次实测已是 **401 / 0**（387 正好差 §168 那 14 条）；第 50 次 2 条链接用例跳了 ⇒ **399 / 2**。§168：`startup-diagnostics` 后半 `reportStartupFailure` 本体 **14 条**（13 条 `[Fact]` ＋ 1 条禁并行）——`logs/` 的 `0o700`、文件的 `0o600`、`flag: 'wx'`、写失败整份回落、`writeStderr` 完成握手；§141：`app-boot` 的 profile 文件层；上游 `profile.spec.ts` 的 6 次执行 ＋ 18 条自有。§143：兼容性判定 35 条——`PluginCompatibilityTests` 27 ＋ `ProfileCompatibilityTests` 8。§145：豁免写侧 7 条——上游 4 条 `it` ＋ 3 条自有。§146：装载层 16 次执行——上游 `loadProfile` 12 ＋ `removeLinkProjections` 3，另拆一条；那一度跳过的链接投影判据在 §150 起改走 junction，真跑且通过。§147：包表层 11 次执行——上游属 `profile.ts` 的 5 次对 4 次 ＋ `describe('loadProfile')` 的 `it.each` 搬「包表」那半 5 次 ＋ 2 条自有。§149：`ProfileContext` 五层叠放 15 次执行——9 条 `[Fact]` ＋ 1 条 `[Theory]` 的 6 行 `[InlineData]`，上游 1 条顶层 `it` 拆六句 ＋ 4 条自有。§150：`installFailLoud` 15 次执行 ＋ 链接目标解析 2 条。§151：兼容性准入层 39 次执行——26 条 `[Fact]` ＋ 1 条 `[Theory]` 的 13 行 `[InlineData]`（上游 `describe('manifest resolution')` 13 次里对上 12 次，另补自有）。§152：启动审计 29 次执行——上游 `describe('auditStartupEntries')` 的 20 次全部对上，另补 9 次自有。§153：根 include 那一行 18 次执行——6 条形状判据 ＋ 2 条 `[Theory]`（4 ＋ 3 行，装饰器的四支委派）＋ 5 条真装配；上游 `mountRootInclude` **零直接用例**（在 `app-boot/tests/` 下 grep 零命中，只被 `boot()` 间接走到），18 条全是按函数分支补的。§161：正则可移植性 **27 次执行**——3 条 `[Theory]`（3 ＋ 3 ＋ 2 行）＋ 8 条 `[Fact]`；上游 `config-schema/pattern.ts` 62 行**零用例**（`config-schema.spec.ts` 601 行与 `dump-config-schema.expected.e2e.ts` 420 行里 `pattern` 一次都没出现），期望值全部按算法反推。§162：JSON Schema 投影 **67 次执行**——两个自建前置件（`JsonMap` 8 条、`JsonSchemaMatch` 14 条）＋ `SchemaProjector` 45 条；上游 `schemastery-json-schema.spec.ts` 564 行 / 47 个 `it`，其中 **7 个在本仓无法表达**（`C224`：本地化 description / badges / role 参数 / `extra('default',…)` / JS undefined / 抛非 Error 的 getter / 残缺原生节点），逐条在判据文件类备注里列了落点。**跳过 2 条是环境相关的**（文件链接／目录链接建不出来就 `Assert.Skip`），第 38 次那轮它们没跳）。§163：JSON Schema **文档拼装** 20 条——`ConfigSchemaDocument`（`$defs` 键序、`entry` 与 `patch` 的规则表、`complete` 三条件、诊断重排）。§164：`walkInclude` **31 次执行**——14 个方法（**9 条 `[Fact]` ＋ 5 条 `[Theory]`**，行数 3 / 2 / 8 / 6 / 3），上游落在这两个校验器与 `walkInclude` 上的 26 次执行对上 24 次；另补三条自有（与启动路径**逐字段对照**、已成形配置对象、`initial: null` 与"缺席"分开）；两次明确不做（目录链接环 / `interception.dispose()`，`C227`）。上游这一层**没有自己的 `describe`**，`config-schema.spec.ts` 里只有 4 个 `it` 直接调 `buildConfigSchemaDocument`，其余判据散在 `collectConfigSchemas` 那 40 多个 `it` 里 ⇒ 本片用手搭的条目重现「由文档决定」的那部分§165：收集器的 `walk` ＋ `indexTargets` **18 次执行**——15 条 `[Fact]` ＋ 1 条 `[Theory]` 的 3 行；上游 `describe('collectConfigSchemas')` 39 个 `it` 块里这一片吃 15 个（另有一条只取它由收集层决定的那一半），**9 个块在本仓不可表达**（`C227` ③ 的名义类型行、`C224` 的原生 schema 钩子、跨副本载体、无拦截、`insert` 是强类型列表），逐条写在判据文件类备注里。⚠️ 其中 `UsesTheLastRootTreeIdAndKeepsIncludeLocalIdsOutOfTheIndex` 里那条 `Assert.False(config: true)` **任何变异都弄不红**（include 子行的 `config` 不是行列表，`indexTargets` 那段够不到它），它是留给将来改动的护栏，不计入「每条判据都被约束」的账。§166：`generateConfigSchema` **5 次执行**（上游 2 个 `it`，第一条拆四条）。⚠️ 其中 `LeavesTheSuppliedLayersUntouched` 是**护栏**：本仓补丁器用 `row with { Config = merged }` 换对象，删掉任何一行都不会让它红（16 条变异里没有一条打得到它），不计入「每条判据都被约束」的账。§167：`util.inspect` 子集 **8 次执行**（8 条 `[Fact]`）——上游 `startup-diagnostics.ts` 那条用例断言 20 个子串，本仓能打的 15 条全断上，5 条打不出来（`[Getter]` / symbol 键 / 数组 `[length]` / `[stack]`+`[message]` 再打一遍 / 栈里的夹具函数名，`C230`）。⚠️ 折行阈值那一格没有判据（没有断言读行数），所以也没有变异。 |
| 26 | 0 | `Dsh.Boot.Cmdline.Tests`（§135：`packages/boot/cmdline` 三个自由函数的等价物 ＋ 两条接缝） |
| 31 | 0 | `Dsh.Boot.Host.Tests`（§156：上游 `app-boot/tests/` 的 `describe('boot')` **17 个 `it` 声明 / 26 次执行**（14 条普通 `it` ＋ 三条 `it.each`：3 ＋ 7 ＋ 2）；本仓对上 **21 次**，另补 10 条自有 = 31。`Dsh.Boot.Host` 这个工程的第一批用例，理由与五条差额见 `05-roadmap.md` §156。⚠️ 第 81 次查明"整份跑停在 `Starting:`"不是超时而是竞态，现场与归档见 §213／`C320`；这一格今后用 `degrade_retry.py` 量（逐类重试 ⇒ 4 ＋ 9 ＋ 4 ＋ 4 ＋ 10）） |
| 444 | 0 | `Dsh.Cmdline.Tests`（442 条上游实跑语料，每条一行理论用例 ＋ 2 条跨语料用例） |
| 70 | 0 | `Dsh.Cli.Tests`（§137：`apps/cli` 的 `process-shutdown`；上游 9 条 `it` → 10 条 ＋ 5 条自有。§148：`profile-boot` 不碰运行时的那五件，上游 `profile-initialization.spec.ts` **20 次执行** ＋ 6 条自有 = 26 条。§157：`ComposeProfile` **8** 条（五个分支 ＋ 收尾）＋ `AppReadyLatch` **6** 条（五个可观测时刻 ＋ 空表提交）；这两个函数上游**没有 spec**，判据按分支补。§160：`runProfile` **15 次执行**——11 条 `[Fact]` ＋ 2 条 `[Theory]` 各 2 行；上游 `runProfile` 110 行同样**没有 spec**，整条路径只在 `bin.ts` 里被真进程间接走到） |
| 95 | 0 | `Dsh.Config.Tests`（§138 `ConfigDump` 9 条；§139 `PatchDocument` 14 条；§140 `C179` 8 条；§141 `JsonConfig` 5 条；§143 `JsonConfig.Dump(null)` 1 条） |
| 55 | 0 | `Dsh.Cordis.Tests`（§155：`ProcessRequest.Environment` 的可空值 = 删除，一条真进程判据） |
| 51 | 0 | `Dsh.Cosmokit.Tests` |
| 13 | 0 | `Dsh.Guard.TimeoutPolicy.Tests`（§205，B3.9c：**协作式工具调用的超时执行者**——上游 `packages/guard/timeout-policy`（`src/index.ts` 81 行 / spec 244 行 / **12 个 `it`**，六组：delegation 3、signal restoration 1、TOOL_TIMEOUT replacement 4、contract 1、disposal 1、real-load-path 2）。新建 `src/Dsh.Guard.TimeoutPolicy`（`TimeoutPolicy.cs`，含注释 153 行），**上游 12 个 `it` 全部 1:1** ＋ **自有 1 条** ＝ **13 条**。上游第 11／12 条测的是 ESM 的默认导出陷阱（`{ default: module }` 让加载器丢掉 `name` / `inject`）——本仓的插件是声明对象（`C036`：没有 default 与具名导出之分），那个陷阱**构造不出来**；能构造、也确实是同一件事的是「依赖表在不在」：少了 `tools` 那一格，插件会在没有注册表的进程里激活、然后从构造函数里抛。正对照是同一只 ctx 上直接构造**会**抛 ⇒ 那次"没抛"只可能是 fiber 根本没激活（判到 `FiberState.Pending`）。**自有那一条钉的是上游写了注释却没判过的事**：`timeoutOf` 按码限定，于是外层另一条包装器的死线先响时不能被读成自己的超时（结论必须停在注册表的 `ABORTED` 上）。**12 条变异 12 红 / 0 绿 / 0 编译失败 / 0 挂住**，`expected-hit` 逐条对上（T2 的预期从 4 条改成 6 条：`Boots…` 与 `RemovesItsExecuteListener…` 同样在读"工具体看到的是哪条信号"）；两条打在 `Dsh.Tools` 上（§204 挂账的 `FuseSignals` 与 `DispatchBodyAsync` 的 `finally`，见下面 `Dsh.Tools.Tests` 那格）。**两条新发现**：① **本仓的死线自己就装着调用方信号**（`Timeouts.Deadline` 把上游融合进合成信号）⇒ 注册表那层 `FuseSignals` 在"经由本插件"这条路上**不可观测**，要判它必须装一个换上**与调用方无关**的信号的自定义包装器（`ACallerAbortStillReachesTheBody…`，装在 `Dsh.Tools.Tests` 里）；② `guard/timeout-policy` 与 `core/tools` 的分工边界第一次被钉住——注册表只负责"派发期间换掉 `exec.signal`、跑完再融合回来"，`TOOL_TIMEOUT` 这个码**属于这一层**。一处辅助改动：`ManualTime` 从 `Dsh.Infra.Tests` 的私有嵌套类搬到 `Dsh.TestSupport.Time`（上游同一个 `vi.useFakeTimers()` 被 `util/timeout` 与 `guard/timeout-policy` 两处判据共用，本仓的等价接缝是构造参数）。 |
| 25 | 1 | `Dsh.HomePaths.Tests`（§136：`packages/util/home-paths`；§150 起那条符号链接用例**在本机真的跑起来了**，不再跳过——但它是**环境相关**的：第 39 次这轮又跳了，于是 `通过` 少 1、`跳过` 多 1；**第 46 次、第 49 次没跳**（26 / 0）；**第 50 次又跳了**（25 / 1）） |
| 96 | 0 | `Dsh.Http.Proxy.Tests`（§154：`packages/util/http-proxy/src/policy.ts` **343 行 / 10 个函数**；上游 `policy.spec.ts` 的 31 个 `it`（含 `.each` 语料共 **56 次执行**）全部对上，另加 `matcher-parity.spec.ts` 那 9 行绕过语料并成一条 `[Theory]`。**`install.ts` 的函数不全在本工程**：§155 接上 `PolicyWebProxy`（`proxyRouteFor` / `createPolicyDispatcher`）与 `ChildEnvironment`（`proxyEnvironmentForChild` / `clearedProxyEnv`）＋24 次执行；§158 补上进程级安装那一层 ＋10 次执行——`DefaultProxyTests` 5 条（`HttpClient.DefaultProxy` 的五条实测语义，`C208` 的落点就是靠它们定的）＋ `ProcessProxyInstallTests` 5 条） |
| 24 | 0 | `Dsh.Infra.Tests`（§197，B3.8a：`packages/util/timeout` 的共享超时算术——`TimeoutReason` / `clampTimeout` / `deadline` / `timeoutOf` 四样，上游 spec 新半边 **21 个 `it`** 里 **20 个 1:1 落地**（`clampTimeout(NaN)` 与 `clampTimeout(Infinity)` 在本仓的 `long` 上不可表达，同 `C288`）＋ 4 条自有。**23 个方法 / 24 次执行**：`TimeoutReason` 1、`clampTimeout` 5＋1 条 `[Theory]` 2 行、`deadline` 10、`timeoutOf` 3、嵌套死线 1、自有 4（同一原因类型／不交回上游信号本身／`<=0` 路径处置不取消上游／`TimeoutOf` 的薄壳走一遍）。§205 把夹具 `ManualTime` 搬到 `Dsh.TestSupport.Time`（两处判据共用），这一格**条数没动**（24 / 0）。⚠️ 这一格的关键发现是 **`MAX_TIMER_DELAY_MS` 恰好等于 `int.MaxValue`** ⇒ 用 `int` 做预算参数时上界守卫是死代码，改成 `long` 之后 `MAX+1` 重新可构造（`C290`）。`IdleTimeoutException` 并入 `TimeoutReason`（上游一个类型两个用户）。判据全靠手写的 `ManualTime` 拨表，**没有一条靠真实时间**） |
| 18 | 0 | `Dsh.LaunchEnvironment.Tests`（§159：`packages/util/launch-environment/src/index.ts` **137 行 / 4 个函数**；上游 spec 的 **15 次执行**（`launchedThroughSsh` 的 6 ＋ 2 行两张 `it.each`、`createLaunchEnvironmentSnapshot` 5 条、`launchEnvironmentOf` 2 条）全部对上，另补 3 条自有：名字折叠的两支、同层两次整份替换、服务键字面量） |
| 96 | 0 | `Dsh.Llm.Tests`（批量跑曾报 77 / 81 / 83 / 93 / **76** / **95**，单独重跑都是 96。第 81 次：整份跑 52 ⇒ `degrade_retry.py` 逐类 20 ＋ 17 ＋ 18 ＋ 3 ＋ 17 ＋ 21 = 96，其中 `DirectoryAndDiscoveryTests` 类级 3 次都挂、逐方法 16 个才相加成 18） |
| 78 | 0 | `Dsh.Loader.Tests`（§144 那次批量跑报 **70** 并挂住 681 秒，单独重跑 72 / 9 秒；§174 那次（第 52 次）**挂住 901 秒报 77**，单独重跑 78 / 279 ms。第 81 次：整份跑 75 ⇒ `degrade_retry.py` 七个类 5 ＋ 9 ＋ 8 ＋ 16 ＋ 9 ＋ 17 ＋ 14 = 78，一次过。§152：`ActivationAuditTests` 4 条真树判据——审计那一面的接缝转发。§156：＋2 条——`GivesTheSameProjectionForTheSameEntryEveryTime`（`C216` 的投影同一性，**真树**才红）与 `Loader_WhenItsContextIsDisposed_ShouldNoLongerBeInTheServiceTable`） |
| 14 | 0 | `Dsh.Ptc.Runtime.Tests`（§207，B3.9e：**PTC 执行能力的服务定义**——上游 `packages/ptc-runtime/ptc-runtime`（`src/types.ts` **169 行** ＋ `src/index.ts` **165 行**；spec `reserved.spec.ts` **57 行 / 4 个 `it`** ＋ `service.spec.ts` **93 行 / 5 个 `it`**，两个 `describe`）。新建 `src/Dsh.Ptc.Runtime` 三个文件 **638 行**（`PtcTypes.cs` 325 / `PtcRuntime.cs` 174 / `PortableIdentifiers.cs` 139），**上游 9 个 `it` 全部 1:1** ＋ **自有 5 条** ＝ **14 条**。**它不发 provider**（上游两个在 `ptc-runtime-node` 6,253 行与 `ptc-runtime-python` 10,335 行里，都还没移植）⇒ 夹具是最小子类 `StubRuntime`，与上游同样做法。**5 条自有各钉一片上游没断过的东西**：① `DunderMemberDoesNotAcceptATrailingNewline`（`\A…\z` vs `$`）；② `DoesNotReserveTheHostLanguageKeywords`（上游注释写了"并集 = 目标语言"，却没判过"宿主关键字不在里面"）；③ `DefaultsTheCapabilitiesUpstreamNeverAsserts`（上游 5 条只判了 5 个默认值里的 3 个）；④ `FailureKindsRoundTripTheirWireSpellings`（本仓新增 `ToWire`／`TryParse`，上游是字面量联合、没有运行期拼法表）；⑤ `RejectsAFailureKindOutsideTheVocabulary`（"类型正确、词表之外"的合法 C# 值，JS 里不存在）。**14 条变异 14 红 / 0 绿 / 0 编译失败 / 0 挂住**；按去重判据名 **14 / 14**，但**唯一因只有 12 个**（T7"服务没注册"一个因打红 5 条；判据 6／7 判的是 provider 侧行为 ⇒ 今天是形状钉子）。⚠️ 四个排除集合与上游逐字一致是**量过**的：naive 正则会多抓 2 个（73 vs **71**）——本仓也是 71、双向差集为空） |
| 20 | 0 | `Dsh.Sandbox.Policy.Tests`（§199，B3.8b：`packages/sandbox/sandbox-policy` 的策略面——`Config`（`SANDBOX_MODES` 三值 ＋ `workspaceRoot`）／`resolve`／`overrideOf`／`setSandboxMode`／`render`／`resolveWorkspaceRoot`，落成 `SandboxPolicyConfig.cs` / `SandboxPolicyService.cs` / `SandboxPolicyPrompt.cs` / `SandboxModeProjection.cs` / `SandboxExecutionPolicy.cs`。上游 `tests/policy.spec.ts`（**251 行**）的 **17 个 `it` 块 / 19 次执行**全部 1:1 落地（`describe('SandboxPolicyService')` **10**、`describe('sandbox:policy request context')` **4 块 6 次**（含一条 `it.each` 三值）、`describe('the sandbox/mode session kit')` **3**），另补 **1 条**自有。**18 个方法 / 20 次执行**：`SandboxPolicyServiceTests` 10、`SandboxPolicyContextTests` 5（4 条 `[Fact]` ＋ 1 条 3 行 `[Theory]` = **7 次**）、`SandboxModeKitTests` 3、自有 `EscapesArgumentsLikeJsonStringify` 1。⚠️ **§198 记的"183 行 / 15 个 `it`"是漏数的口径**：`grep -c "  it("` 不匹配 `it.skipIf(...)` 与 `it.each(...)` 两种写法，真值是 **17 个块 / 19 次执行**（那次漏掉的正是"保留符号链接敏感的会话 cwd"那条——它在 Windows 上 `skipIf`，也就最容易被当不存在）⚠️ 这一格是**装配层第一次被真插件走通**（`Plugin` ＋ `Provide` ＋ `Inject`）：`inject: ['sessionProjections']` 让 `Plugin` 的声明与 `ctx.Get` 的名字对上了，而 `ctx.Get<PromptService>` 的"在场就同步贡献、不在场才挂延迟注入"是为 `C294` 补的——`await ctx.Plugin(...).AwaitAsync()` 在本仓**只等自己那个 fiber**，不等它 `ctx.Inject` 出来的子 fiber ⇒ 照上游写法冷构建首跑会拿到 `Actual: null`） |
| 18 | 0 | `Dsh.Sandbox.Escalation.Tests`（§212，B3.9j：**沙箱升级面**——上游 `packages/sandbox/sandbox/src/escalation.ts`（**208 行**，8 个导出符号）＋ `tests/escalation.spec.ts`（135 行）。新建 **L4** 工程 `src/Dsh.Sandbox.Escalation`（`Escalation.cs`，370 行含注释），**上游 13 声明／14 执行全部 1:1**（逐 `describe`：ladder 2、`validateEscalationArgs` 2、markers 3、`approveEscalation` 6 块 7 次）＋ **自有 4 条** ＝ **17 个方法 / 18 次执行**。三处判得更严：上游用 `toThrow(/…/)` 与 `toContain(…)` 的地方一律改**整句逐字**（三句拒绝文案、提示行、参数描述、宽窄两句、四种结局四句）。4 条自有各钉一片上游没断过的：词表外的枚举值没有更宽的模式（C# 一个转型就能造出来）／只有 BOM 的理由算空白（JS 的 `trim()` 含 U+FEFF、.NET 的 `Trim()` 不含，反方向用 U+0085 做对照）／取消信号的转发（上游 spec 一条都没读 `signal`）／词表外的有效模式不许发明落盘拼法。一条 1:1 换了构造方式：上游 `'bogus' as never` → 本仓 `(ApprovalOutcome)7`。**21 条变异 21 红 / 0 绿 / 0 编译失败 / 0 挂住**，18 个执行名全部至少被打到一次（17 个方法）。⚠️ 本片抓到两条工具链 defect：① 变异脚本传 `-class <命名空间>` ⇒ 一条用例都没选、`Total: 0` 被当成"没有失败" ⇒ **20 条变异 20 绿**（假绿）；② §211 挂账的「整份无汇总行」是**汇总行解析**的 bug（按逗号切字段、第一段带工程名 ⇒ `total` 永远 0），`mut_runwire.py` 与 `mut_escalation.py` 都改成正则整行取） |
| 71 | 0 | `Dsh.Schema.Tests` |
| 22 | 0 | `Dsh.Scope.Tests` |
| 373 | 0 | `Dsh.Semver.Tests`（§142：SemVer 子集；期望值由真 `semver@7.8.5` 算出的对照表，脚本入库） |
| 14 | 0 | `Dsh.Session.CheckpointPolicy.Tests`（§206，B3.9d：**语义耐久检查点**——上游 `packages/session/session-checkpoint-policy`（`src/index.ts` **83 行** / spec **260 行 / 11 个 `it`**，三组：request boundary 4、tool and step boundaries 5、lifecycle 2）。新建 `src/Dsh.Session.CheckpointPolicy`（`CheckpointPolicy.cs`，含注释 280 行），**上游 11 个 `it` 全部 1:1** ＋ **自有 3 条** ＝ **14 条**。上游第 11 条测 ESM 的默认导出陷阱（`C036` / `C050`）⇒ **构造不出来**，改判「声明里写着什么 ＋ 声明真的在拦人」：名字与四个服务名逐字，外加两条正对照——服务齐了判到 `FiberState.Active`，抽掉 `tools` 判到 `Pending` 且一次检查点都不发生（"依赖表在挡人，不是构造函数"：本片构造函数只取 `sessions`，所以"直接 new 会抛"在这里**不是**正对照）。**3 条自有各钉一个上游没断过的口子**：① `PassesTheDownstreamChunksThroughUnchanged`——上游那条 `drain()` 把每个 chunk 都丢掉，"包裹层把 chunk 吞了"在它 11 条里一条都不红，而这是最贵的缺陷（检查点与顺序都对，模型收到空回复）；② `ATopLevelCallWithoutAnAgentDelegatesWithoutCheckpointing`——上游条件是 `agent === undefined || parent !== undefined`，但只有 `parent` 那半有判据（第 8 条），"没有主体"这半从没被断过；③ `TreatsANonSubjectAgentAsAProgrammingError`（`C312`）。**15 条变异 15 红 / 0 绿 / 0 编译失败 / 0 挂住**，`expected-hit` 逐条对上；去重后打到 **13 条判据**（原稿 12 条只打到 10 条，收尾复查补 T13 工具边界不等检查点／T14 工具检查点拒绝被吞／T15 声明少一个服务依赖；T13 红了 4 条、T14 红了 2 条，落点不唯一的原因见 §206 第三节）。⚠️ **第一轮两处 GREEN，都是信息**：① "把 `next()` 提到 `await flush` 之前"是**哑变异**——`next()` 只取回一个生成器对象，函数体要到第一次 `MoveNextAsync` 才跑，于是"构造"这个时刻在 JS 与本仓**都不可观测**，上游注释那句 *delay construction* 实际约束的是**拉取**；改成"先 `await foreach` 收进缓冲、再检查点"后才红（T3）。② "检查点之后不复查信号"被**另一道闸门兜底**——注册表 `DispatchBodyAsync` 开头就有 `signal.IsAborted ⇒ AbortedBeforeDispatch`，删掉策略那一句结论与事件顺序**都不变**；处置是给判据补一条能分出两者的断言"**内层包装器一次都没被叫**"（T8 才红），代码与上游 1:1 不动。⚠️ **上游 2 条 e2e 未收**：`tests/crash-recovery.e2e.ts` 起子进程跑**整个 agent loop**（`ctx.agents.create` + `followup`）再 `SIGKILL`，而 agent loop 本体尚未移植；上游自己在 Windows 上也是 `describe.skipIf`。挂账写在 `05-roadmap.md` §206 第五节） |
| 54 | 0 | `Dsh.Session.Format.Catalog.Tests` |
| 69 | 0 | `Dsh.Session.Format.Tests` |
| 58 | 0 | `Dsh.Session.Format.V0ToV1.Tests` |
| 60 | 0 | `Dsh.Session.Format.V1ToV2.Tests` |
| 483 | 0 | `Dsh.Session.Format.V2ToV3.Tests` |
| 423 | 0 | `Dsh.Session.Format.V3ToV4.Tests` |
| 189 | 0 | `Dsh.Session.Json.Tests`（§202：审批线格式 **+18** —— `ApprovalEventJsonTests` **11 个方法 / 18 次执行**，两张 `[Theory]` 是"结局四值"与"策略两值"。**这一片为什么必须落在这里**：`callId` / `reason` 的"缺席"只存在于**写出去的字节**里，强类型事件上 `null` 与"键不在"是同一个对象 ⇒ 三条线格式变异（W1 无条件写键、W2 字段顺序、W3 越界结局落回 `unavailable`）只有这一层打得到）。§195：`sandbox/mode` 编解码 **+2**——委派标记按"在不在场"写、认不出的 mode/source 各抛一次）。§173：`InboxSpliceJsonTests` **6 条**——载荷键序、两个可选键缺席、三种形状的逐字节往返（含显式 `removedCount: 0`）、未知 `target`、未知 `outcome`、`inserted` 里不是消息的元素。**这一片是 `inbox` 那 18 条判据唯一读不到的地方**：那边走的全是强类型事件，`SessionEventReader` 一次都不会被调到；M32 / M33 就是它的牙齿） |
| 374 | 0 | `Dsh.Session.Persistence.Jsonl.Tests` |
| 20 | 0 | `Dsh.Session.Persistence.Tests` |
| 312 | 0 | `Dsh.Session.Tests` |
| 103 | 0 | `Dsh.SystemPrompt.Tests`（§176 ＋ §177 ＋ §178：`packages/core/system-prompt/src/index.ts` **691 行**，判据分在**三个** spec（`system-prompt.spec.ts` 812 行 / 53 个 `it`、`scoped.spec.ts` 247 行 / 14 个 `it`、`tool-order.spec.ts` 115 行 / 12 个 `it`），**79 个 `it` 全部落地**，三片 22 ＋ 60 ＋ 21 = **103**。**B3.4a**（§176，渲染层）22 条：`renderPrompt` / `renderContextSections` / `joinContextSections` / 插值器 ＋ 两张位置表，上游 12 个 `it`（13 次执行）＋ 9 条自有，22 条变异全红。**B3.4b**（§177，服务本体）60 条：`assemble` ＋ 五个注册方法 ＋ `toolOrder` 校验与排序 ＋ `complete` 还原 ＋ 瀑布接线，上游 36 个 `it`（39 次执行）＋ `tool-order.spec.ts` 12 个 `it`（15 次执行）＋ 6 条自有＝ `ToolOrderTests` 17 ＋ `SystemPromptServiceTests` 43；28 条变异第二轮全红（第一轮 5 绿：4 条补判据、1 条改打方向并明写不可观测）。**B3.4c**（§178，刷新与作用域）21 条：`refreshContext`（上游 3 个 `it` / 4 次执行）＋ `scoped.spec.ts` 全部 14 个 `it`，另补 3 条自有（`InsertsAMissingRequiredContextAfterAnEntryWithTheSameOrder` 守 `>` 与 `>=` 的一字符之差、`InsertsMissingRequiredContextsBetweenExistingEntriesByOrder`、`DoesNotMutateTheAcceptedContextListInPlace`）＝ `SystemPromptRefreshTests` 7 ＋ `SystemPromptScopeTests` 14；16 条变异全红。⚠️ B3.4c 才补上的缺口：装配瀑布原先直接 `_ctx.Waterfall(...)`，注册在某个作用域上的监听器会对**全局**装配也生效（`C249`）） |
| — | — | `Dsh.TestSupport.SessionFormatFixtures`（非测试工程，无汇总行） |
| — | — | `Dsh.TestSupport.LeaseHolder`（非测试工程：跨进程 e2e 的持锁夹具，§130） |
| — | — | `Dsh.TestSupport.ProfileInitRacer`（非测试工程：两进程同时替换同一个 profile 的竞争夹具，§148） |
| 7 | 0 | `Dsh.TestSupport.SessionSnapshot` |
| 39 | 0 | `Dsh.Session.Projection.Tests`（§170 ＋ §171 ＋ §172：`ctx.sessionProjections` 的活驱动半边、读阶梯与 generator effect 收尾；**34 条** `[Fact]` ＋ `ProjectionIdentityTests` **5 条**。上游 `registry.spec.ts` 29 个 `it` **全部对上**（B3.1i 的 22 个 ＋ B3.1j 的 6 个 ＋ B3.1i2 的 1 个），自有判据 7 条：`Object.is` 三档 5 条、快照物化/键子集、通知路径校验视图、fiber 归属、`hydrate` 不许倒退、缺号、行比锚点还老）。⚠️ 两条「注定弄不红」的判据已明写：`AdvanceCell` 的视图缓冲轮转（触发条件是「cell 落后于会话」，而活驱动保证它永远不落后）与 `CachedSnapshot` 的 `asOfSeq` 取最小（所有 cell 的水位由 `Drive` 统一步进 ⇒ 恒等）。另一条**只能弄红一次**的已查明：`KeepsAYieldedRegistrationLive…` 的牙齿挂在 `DisposableList.Clear()` 上，不挂在 `EffectHandle` 上（§172） |
| 149 | 0 | `Dsh.TestSupport.Tests` |
| 337 | 0 | `Dsh.Tools.Tests`（§223 的 **+2**：上游 1610 1:1——缺运行时下 `run_code` 的**执行**结算是 `Failure` 而不是异常穿透，整句 `dsh-tools: mode "ptc" requires a PTC runtime — … or set tools mode to "native"` ＋ `Error: ` 信封 ＋ `Info == null`，另 1 条自有正对照（装上运行时同一程序走通）。**`src` 0 改动**（行为早在 §210）。§222 的 **+2**：渲染面两条 1:1——1884 的**七支**（对象／空对象／嵌套／数组／空数组／字符串根原样／缺席）＋ 上游同一句里的 `{ logs: [] }`；1907 的四断言（前缀 `[\n  [\n    [`／`"leaf"`／结尾 `]`／长度 < 11,000）。**第八支（`return null`）写不出来**——`PtcRunResult.Value` 是 `JsonNode?`，缺席与 null 同形（`C332`）。**这一片第一次动 `Dsh.Ai`**：`JsonNodes.From`／`To` 与 `JsonValues.TrySnapshot` 三处从递归改成显式栈（递归版在 5,000 层直接栈溢出，宿主消失、无汇总行），另加 `NumberFrom` 按宽度取数（`C331` `TryGetValue<T>` 不转换）；**渲染器本身一行没动**（§211 就是显式栈，崩在它上游两层）。变异 **5 条 5 红 / 0 绿 / 0 挂住**（目标 2 条判据名，被打红的不同判据名 4 个）。§221 的 **+9**：呈现面六条 1:1、九次执行——1648 卡片四格（标题是模型写的 `description`、程序本体走 `RawInput`）／1661 只有空白的描述 ⇒ 整句 `Error: invalid description: …`／1668 四支（日志／返回值／两者／都没有 → `(run_code completed with no output)`）＋ `Assert.Null(PresentResult)`／1687 溢出预览原样成为结论内容／1703 `Error: code run failed (output-limit): …\nCaptured output:\n…` 整句／1721 派发日志两块（300 字文本 ＋ 推理块）逐字。**第一次动 `src`**（`RunCodeDefinition.cs` +14：补 `PresentCall` 那一格——面缺口第三次）。§220 的 **+4**：呈现模式四条 1:1——1972 一条 `tool/ptc-dispatch` 不派生模型消息（上游载荷刻意长得像消息）／1999 PTC 缺省下 `run_code` 在册且 `MaxParallelSubCalls == 10`／2007 一份全默认配置 ⇒ 默认 native、`Get(run_code)` 为 `null`／2016 PTC 下直呼被拒且**带着路由**（整句抄 `ptc.ts` 模板）；1991 由旧判据 `ADeploymentConfigWithANonPositiveSubCallCapIsRejectedAtConstruction` 关格、不重写。§219 的 **+4** ＋ §218 的 **+6**：§219 吃掉取消面三条（上游 1928／1952／2037）1:1 ＋ 1 条自有「包装器换上一条已中止的信号时工具体一动不动」；§218 是派发前决定的三条路——`tools/pre-execute` 的拒／抛／取消四条（上游 1193／1224／1280／1315）1:1 ＋ 绑定期声明（上游 938）＋ 1 条自有"绑定快照与工具声明不共享容器"。开工先撞的是**面缺口**：上游 `ToolExecutionInput.schema`（绑定期工具声明、永不落盘）本仓连字段都没有，1224 编译不过才发现；补落点三处并删掉 §215 那个零调用、会跳过参数快照的 `ToExecution()`。§217，B3.9h 收尾片 **+10**：把 `PtcCalls` 接进 `run_code`——`calls.run` 裹的是**整个 `run` 闭包**（升级审批、工作目录、程序本体一起被取消），9 个方法 / 10 次执行里 3 条是正对照。§216，B3.9h 第三片 **+16**：`run_code` 派发桥本体与调度（`PtcRunBridge`）。§215，B3.9h 第二片 **+8**：`run_code` 桥 `run()` 的前六步——升级参数先于预算、常驻策略、升级审批、工作目录、取消检查；两条上游文案 1:1。§214，B3.9h 第一片 **+4**：审批接缝适配器 `SeamEscalationApprover`——五个字段原样过、本地化理由在边界上被丢（`C319`）、没装审批服务时读到 `null`、装了就用装的。§212，B3.9j **+1**：`AdvertisesExactlyTheTwoEscalationTargetsWithReadOnlyAsTheFloor`——`run_code` 参数表里 `sandbox_permissions` 的 enum 恰好是**两个**更宽模式。B3.9g 那一格从 `SandboxModes.All` 投影、公告了三个（把只读地板也算成可请求目标），而这张表的判据住在 `escalation.spec.ts` 里、g 只搬了 `ptc.spec.ts` ⇒ 当时两侧都没有牙齿。§211，B3.9g **+26**：`run_code` 的**定义面＋装配面**——三段 flavor、`controlParameters`、`escalationGuidance`、`resolveFlavor`（惰性＋响亮）、输出渲染 `renderValue`、`View` 追加保留名、`WireSchemas` 两支、`SdkSchemas`、两个提示词段、两处响亮失败；§209，B3.9f **+16**：`run_code` 桥的三件 registry 侧前置——staged 调度的六个 `internal` 门面 **8** 条（含"少跑一步/多跑一步/落点错"三个方向）、`tools/ptc-dispatch-log` 瀑布 **5** 条（原内容同一份／只换日志那份／抛了回落／按外层主体路由／与 `tools/result` 分家）、cwd 三支 **3** 条。§205，B3.9c 补两条（**+2**）：这两条是 §204 明写"本片一条都不红、留给下一片"的缺口。① `ACallerAbortStillReachesTheBodyWhenTheWrapperSignalDoesNotCarryIt`——包装器换上一条**与调用方毫无关系**的信号（不转发它）时，调用方的取消仍必须到达工具体，这是 `FuseSignals` 存在的全部理由（删掉融合，工具体收到的是一条永不中止的信号）；② `AnAroundWrapperStillSeesItsOwnSignalOnTheExecutionAfterTheBodyRan`——`DispatchBodyAsync` 的 `finally` 必须把**包装器给的那条**换回去，因为包装器在 `next()` 之后还要读自己的信号（超时包装器就是靠这条判"我的计时器响过没有"）。§204，B3.9b：**`ToolRuntime` 的执行管线六段**——上游 `packages/core/tools/src/index.ts` 里约 **600 行**的管线（`pre-execute` → 审批 `ask` → 守卫 → `dispatch`（环绕 ＋ 工具体）→ `post-execute` → 收尾 → `tools/result`），落成 `ToolDecisions.cs`（204 行）／`ToolOutcomes.cs`（267 行）／`ToolEvents.cs`（32 行），`ToolRuntime.cs` 614 → **1,359 行**；`ExecuteAsync` 重写成 `prepare → dispatch → finalize → finish` 四步，对应上游 `ScheduledToolPreparation` 的四支。**+19 条** = `scoped.spec.ts` 的 `describe('scoped execution dispatch')` **13 条里 9 条** 1:1（另 4 条测 JS 的属性取值器——`get arguments() { reads += 1; throw }`、值中途漂移、读了几次——本仓 `ToolExecutionInput` 是记录，那些状态构造不出来，`C311`）＋ `tools.spec.ts` 执行段 **6 条** ＋ **自有 4 条**（包装器不调 `next` 自造结论仍按派发前结算／取消不覆盖工具自己的失败结论／`block` 只暴露它自己给的上下文／折叠调用在策略之前终止）。**15 条变异 15 红 / 0 绿 / 0 编译失败 / 0 挂住**；四处 `expected-hit` 比实测少（M1 ＋1、M2 ＋7、M8 ＋1、M10 ＋1），四处都是变异打太宽、连带切断邻接判据的正常路径 ⇒ **按事实记、不改预期去凑**。**三处硬差别**：① 两个决定**不能是联合**（要穿过 `object?` 边界，事故例不是子类，`C307`）；② **联合不能作泛型约束**（`CS0701`）且 `case T` 接不住判据手写的事例 ⇒ `MarkCanonical` 非泛型 ＋ `SettleResultAsync` 认三支（`C308`）；③ 审批接缝只收 `object`，写 `IAgent` 就是 `Dsh.Tools → Dsh.AgentLoop` 的反向边（`C309`）。**最贵的三课**：① **取消的结算上游写了两遍**（派发段末尾 ＋ 收尾段末尾），删任一处最终结论都不变 ⇒ 判据必须钉“`post-execute` 看见了什么”（M7 第一轮就是这么绿着的）；② **哑变异**——`block` 的“直传 vs 复制”对非空输入同形，改成“把工具那条也合并进来”才红；③ **判据会挂住**——M2 第一轮是 TIMEOUT：某条判据 `await started.Task` 在“工具体永不执行”时永远不完成，把整份 17 条拖成无汇总行 ⇒ 改成 `WaitAsync(10s)`，让“工具体一次都没开跑”**红**而不是挂。**一处老坑复发**：作用域键按**引用**索引，新判据第一版自己 new 了一个值相等的 `AgentKey` 替身 ⇒ 作用域监听器静默不跑（`wrapperCalls == 0`，不是红，是绿得可疑）。上一片 §203（208 条）：注册表半边——层的归属与遮蔽、`restrict()` 的五种拒绝与沿链交集、`get` / `schemas` / `executionMode`、PTC 折叠判别；`scoped.spec.ts` 12 ＋ `execution-mode.spec.ts` 6 ＋ `tools.spec.ts` 6 1:1 ＋ 自有 4，**17 条变异 17 红**；最贵的一课是 cordis 的 `Service` 是**按访问上下文换 `this.ctx` 的代理**，而本仓 `Provide` 的是单实例、CLR 没有「按访问者换属性」⇒ 四个写入口收**必填** `caller`（`C303`）；`schemas()` 的参数表必须脱钩（`C302` / `C306`）。§196，B3.6g：**`defineTool` ＋ 工具定义类型面**——上游 `schema.ts` 的 461–632 ＋ `presentation.ts` 整份（389）＋ `index.ts` 的声明段子集，落成 `DefineTool.cs` / `ToolDefinition.cs` / `Presentation.cs`（744 行含注释），判据 `DefineToolTests` **17 条**（**+17**）＝ 上游 `tools.spec.ts` 里 `defineTool` 段的 **6 个 `it`** 中 5 条 1:1 （第 6 条 `throws when timeoutMs is non-finite` 在 `int?` 上不可表达，`C288`）＋ 11 条自有。**三处设计决定**：① `ToolDefinition` **不继承** `ToolSchema`（后者是 `sealed record`，且派生物会改相等语义）⇒ 持有 `Schema` 一份（`C286`，代价写进条目：日后若有人把 `Name` 复制一份，本片判据**读不出来**）；② `ToolResultView` 的**嵌套联合必须展平**（C# 15 的联合不能把联合当事例），判别字段按一条规矩处理——**比事例类型粗就留、一一对应就去掉**：`Card` 留（两个检索共用 `search`、两个 web 共用 `web`，且写成常量属性使"字符串与事例不一致"构造不出来）、`Shape`/`Kind` 去；同一条规矩用到 `ToolCallView` 上得到相反结果（三支与 `card` 一一对应 ⇒ 一个判别字段都不留），于是本仓第一次出现"同一族两种判别方式并存"（`C287`）；③ `defineTool` 的四件事各自可红——两棵 schema 在定义时编译、`Execute` 先校验再进工具体、三个"只给人看"的回调**软校验**（重放任意历史参数不抛，只退化）、七个可选项"没给就是没有"（可空委托**就是**`Object.hasOwn` 的那个差别）。**18 条变异 18 红 / 0 绿 / 0 编译失败 / 0 挂住**，每条 `expected-hit` 非空；M13（参数不编译）红 4 条是连锁而不是覆盖 4 处；M3（文案少一词）能红是因为判据判**整句**；M17 用 `= false` 而不是删赋值（否则 `CS0649`，警告即错误）。⚠️ **一处判据自己写错**：拒绝文案按"根有名字"写成 `missing required property "arguments.path"`，真值是 `"path"`（空 path 是"匿名根"哨兵，属性名裸写）⇒ 改成"先与 `AuthorSchema.ValidateArgs` 逐条相等、再钉整句"。⚠️ **联合咬人第二次**：`Assert.IsType<T>` 要先读 `.Value`；`Nullable<联合>` 让 `Assert.Null/NotNull` 没有落点（xUnit2002）⇒ 补 `Require<T>(T?,what)`。§195，B3.6f：`PtcCalls` **+8**——上游 4 个 `it` 1:1 ＋ 自有 4 条）。§194，B3.6e 收口：**`py-types.ts` 的 Python SDK 投影**——上游 `packages/core/tools/src/py-types.ts`（**817 行**）的两个纯入口 `jsonSchemaToPy` / `renderToolsSdkPy`，上游 `tests/py-types.spec.ts`（**1,170 行**）的 **53 个 `it`**（`jsonSchemaToPy` 5 ＋ `renderToolsSdkPy` 48）**全部 1:1 落地**，没有一条"按不成立处置" ⇒ `PyTypesTests` 11 → **54**（**+43**），另加 `NfkcTests` **8** ＋ `JsCaseTests` **5**（**+13**），本片净增 **+56**。**三条语言差异，一条也不是"报错"，而是静默发出错的代码**：① **`InvariantGlobalization` 让 `string.Normalize` 变成空操作**（本仓 `C015`/`C016` 的决定）——`"\uFB01eld"`（连字 `ﬁ` 开头）被当成"NFKC 稳定"，于是 `ﬁeld: str` 当合法 TypedDict 字段发出、而 CPython 编译成 `field`（`C281`，自带 3,728 单码位 ＋ 1,237 多码位展开 ＋ 693 合成对，Hangul 走算术）；② **JS 的 `toUpperCase` 是全量映射、.NET 只有简单映射** ⇒ `ﬁ` → `FI` 在 BCL 里不存在，`"ﬁnd"` 的类名基 `FInd` 会变成 `find`（`C282`，1,171 单字符 ＋ 102 多字符表；顺带闭合旧差异 `U+019B`）；③ **两处 Θ(depth²)**（`RenderType` 的联合拼接、`JsonSchemaGuard` 的诊断路径）落成 `union TypeText`（3 支）＋ 显式栈 `Materialize` 与惰性 `SchemaPath`（`C283`），`UnionsToday` 8 → **9**。⚠️ ②③ 的失败形态是**宿主消失**（本片实测 3.8 秒 → 跑不完），不是变红 ⇒ "跑不完"要当红看。**三张生成表同一姿态**：从上游判据跑的那个引擎（Node 22.22.2 / Unicode 17.0）逐码位枚举，生成器入库（`gen_xid_tables.mjs` / `gen_nfkc_tables.mjs` / `gen_case_tables.mjs`），表是产物。⚠️ **一处只被"离它很远"的判据抓住的 bug**：NFKC 合成对按**合成结果序**发出、二分却按 (first, second) 找 ⇒ 症状是"某个组合记号不合"，由「接缝归一」那条判据抓住（`EmitsTablesInAscendingOrder` 后来补上）。⚠️ **一处"判据错、实现对"**：`EscapesQuotesAndBackslashesInDescriptions` 的期望值我数成了四个引号（正确是三个），改成构造写法消掉手误。B3.6e 前半：XID 谓词层 **+22**（`XidPropertiesTests`）、`py-types` 渲染层 **+11**（`PyTypesTests`）；§193，B3.6d：**`ts-types.ts` 的 TS SDK 投影**——上游 `packages/core/tools/src/ts-types.ts`（334 行）的两个纯入口 `jsonSchemaToTs` / `renderToolsSdk`，判据 `TsTypesTests` **17 条**（**+17**）＝ 上游 `tests/ts-types.spec.ts` 的 **13 个 `it`** 全部 1:1 ＋ 4 条自有。**三处设计决定**：① `DocumentPart`（`string | TypeDocument`）是 `union`，而 `SchemaRenderFrame` **仍然**是可变记录（同一帧跨 `Start` / `Children` 两相位共享聚合状态）——同一张判据的两面**第一次同处一个文件**，`UnionsToday` 7 → **8**；② 键名判定逐字符扫描而不是正则（.NET 的 `$` 还匹配末尾换行之前的位置 ⇒ 照抄 `/^[A-Za-z_$][A-Za-z0-9_$]*$/` 会把带末尾换行的名字裸写成非法 TS，`C278`）；③ 排序必须稳定（`OrderBy`；`List<T>.Sort` 在 ≤16 个元素时**恰好**不显形，`C280`）。另把 `const` / `enum` 的标量渲染收进 `JsonSchemaGuard.RenderJsonScalar`——与 §191 的违规文案共用一份，不让"数字写成什么文本"有两个答案。**29 条变异 28 红 / 1 预期编译失败 / 0 绿 / 0 挂住**：预期编译失败的是 **M29**（往 `DocumentPart` 里加一支而两处 `switch` 表达式没有对应臂 ⇒ `CS8509` ×2）；**M15 第一轮抓出一条判据空洞**——`DeclaresEvery…` 当时对参数面只有 `text.IndexOf("bash: {") > 0`，而 **bash 的输出本身就是对象** ⇒ 输出 map 里也有这两个词，于是"参数渲染不取 `.Raw`"在这条断言下看不见，处置是**补判据**（加一条只可能由 `ToolArgsMap` 产出的整行断言）；**M13 是唯一一格赌算法的变异**（`OrderBy` → `List.Sort`），这次赢了，但"20 条一定翻车"仍是对实现细节的假设。§192，B3.6c：**`schema.ts` 的编译层**——上游 `packages/core/tools/src/schema.ts`（632 行）的编译器（词表 / `authorError` / `copyAnnotations` / `assertAuthorKeys` / 三个判别集 / `runSchemaCompiler` / 两个入口）＋ `ToolArgsError` / `validateArgs`，判据 `AuthorSchemaTests` **12 条**（**+12**）＝ 上游 `describe('the unified author schema DSL')` 的 **10 个 `it`** 里 6 条运行期 1:1 ＋ **4 条纯类型级按"不成立"处置**（`C275`）＋ 6 条自有。**三处设计决定**：① 三个判别集（`NodeDestination` 4 / `PropertyMapDestination` 2 / `CompileTask` 5）是 **`union`**——「一个值属于封闭的一组事例」，于是漏一支＝`CS8509`；而 §191 的帧**仍然**是可变记录（「一台状态机的一步」），`UnionsToday` 4 → **7**；② 槽里装**原始树**（`CompileHolder<Dictionary<string, object?>>`）不是句柄，句柄只在出口 `AssertSupportedJsonSchema` 包一次；③ 编译层**只翻译、判定留给守卫**（`enum` 值类型 / `const` 在不在 `enum` 里 / `oneOf` 至少两支都不在这里判），因为值校验也吃原始 schema，判两遍就会有两份判据。**一处 BCL 语义**：C# 的 `List` **按下标赋值不增长**（JS 数组会），照抄上游 `target[index] = node` 当场 `ArgumentOutOfRangeException` ⇒ 先按分支数铺满 `null`（M20 钉住）。**28 条变异 26 红 / 1 挂住 / 1 预期编译失败 / 0 绿**：挂住的是 **M8**（去掉值节点的环形检测 ⇒ 编译层不再终止，判据永远等不到结果——如实记 TIMEOUT，不当覆盖算）；预期编译失败的是 **M28**（往联合里加一支而 `switch` 没有对应臂）；**M11 第一版是"形状不对"的变异**（红 6 条合法用例、`expected-hit=[]`），改成 `&&` 后才红在伪造那条。§191，B3.6b：**`json-schema.ts` 的值校验半边**——上游 `validateJsonSchemaValue` ＋ `checkValue` / `checkScalarValue` / `valueFrame` / `diagnosticPath` / `propertyPath` / `losslessValueViolation`，判据 `JsonSchemaValueValidationTests` **18 条**（**+18**）＝ 上游 `describe('validateJsonSchemaValue')` 的 **12 个 `it`** 全部对上 ＋ 6 条自有。**四处设计决定**：① 帧是**可变记录 ＋ 两相状态机**，不是 `union`（同一帧先 `Start` 后 `Children`；而"异常往上找最近的会接的帧"要求所有帧同形、能一视同仁地弹栈）；② `catches` 判的是"这一层没有认不出的 `type`"，于是伪造节点（`{type:'tuple'}`）的异常**不被咽成**"值不合法"，而是抛带码的 `JsonSchemaUnreachableVariantError`；③ 违规文案里的值按 `JSON.stringify` 渲染（`JsText.Quote` ＋ `JsNumbers.Format`）⇒ `Dsh.Tools` 新增 `Dsh.Cosmokit` 引用（`C274`）；④ `JsonSchemaNode.TryRead` 把"在场"与"有值"拆开（`ContainsKey` ＋ `out`），因为 `additionalProperties: false` 与 `null` 是两件事。**两条补判据的由来**：`{type:'object'}` 的"lossless 对象"闸门在上游由 `{x: undefined}` 触发，而本仓那条用例反向了 ⇒ 补"记录里装不进 JSON"把它留住（否则 M10 绿）；三段违规顺序（缺必填 → 各孩子 → 多余的属性）上游没有一条用例同时触发三段 ⇒ 补 `ReportsRequiredViolationsThenChildrenThenUndeclaredProperties`（否则 M7 绿）。**27 条变异 26 红 / 1 绿 / 0 编译失败**；绿的是 **M27（预期绿）**——`SafelyIsLossless` 的 `try` 与帧的 `catch` 是**同一后果的两道闸门**，拆任一道都产出同一句违规，如实记账、不当覆盖算；M21 第一版 **BUILD-FAILED（`CS8070`）**：`Finish([])` 后面少 `break`，**变异自己得能编译**。§187，B3.6a：`packages/core/tools/src/json-schema.ts`（656 行）的**受支持子集 ＋ 两个断言入口**这半边——上游 `describe('the enforced raw JSON Schema subset')` 那 **13 个 `it`** 全部对上，另补 4 条自有（`null` 的 `oneOf` 分支带分支路径、抛在 `GetEnumerator()` 上的注解容器被当成有损载荷、拒绝文案与 `UNSUPPORTED_SCHEMA` 逐字、三个形状守卫认 JSON 字母表）＝ **17 条 `[Fact]`**。**24 条变异 24 红 / 0 绿 / 0 编译失败**。⚠️ 新工程没补 `GlobalUsings` 时首轮 **34 个 `CS0246`**（`FactAttribute` 找不到）——照 `Dsh.AgentLoop.Tests` 的约定加 `global using Xunit;`。⚠️ 一处把注释打红了的实测更正：`object?` 在运行期被 CLR **擦除**，`Dictionary<string, object>` 也匹配 `IReadOnlyDictionary<string, object?>`；真正被拒的是 `Dictionary<string, string>`（`IReadOnlyDictionary<,>` 对值参数不协变）） |
| — | — | `Dsh.TestSupport`（非测试工程，无汇总行） |

**合计**：**45** 个测试工程，**5,616 通过 / 5 跳过 / 0 失败**（总计 5,621）。**第 91 次整份重跑**（§223）：47 个 exe 里 **41 格**当场给汇总行（**5,074 通过 / 5 跳过**），**四格**撞 120 秒上限（`Boot.Host` / `Llm` / `Loader` / **`Tools`**——`Tools` **第一次**进这张名单，单跑三次都是 337 / 4–7 秒、逐类降级也逐位等于 337 ⇒ 按 §213 记**竞态**）走 `degrade_retry.py` 逐类重试补回 **31 / 96 / 78 / 337**（相加 **542**）⇒ `5,074 ＋ 542 =` **5,616**，逐格等于基线（`compare_baseline_196.py` 只报 `Dsh.Tools.Tests` 一行：335 → 337）。另一条路同数：`5,614 − 335 ＋ 337 =` **5,616**。**只动一格**：`Dsh.Tools.Tests` 335 → **337**（§223 的 **+2**）。**第 90 次整份重跑**（§222）：47 个 exe 里 **40 格**当场给汇总行（**4,955 通过 / 3 跳过**），**五格**撞 120 秒上限（`Boot.AppBoot` / `Boot.Host` / `Cordis` / `Llm` / `Loader`——第 89 次撞的是 `Boot.Host` / `Cli` / `Llm` / `Loader`，**每轮换人**；`AppBoot` **第一次**进这张名单，第 85–89 次那四格都没有它）走 `degrade_retry.py` 逐类重试补回 **399 / 31 / 55 / 96 / 78**（相加 **659**）⇒ `4,955 ＋ 659 =` **5,614**，逐格等于基线（`compare_baseline_196.py` 只报 `Dsh.Tools.Tests` 一行：333 → 335）。另一条路同数：`5,612 − 333 ＋ 335 =` **5,614**。**只动一格**：`Dsh.Tools.Tests` 333 → **335**（§222 的 **+2**）。**第 89 次整份重跑**（§221）：47 个 exe 里 41 格当场给汇总行，**四格**撞 120 秒上限（`Boot.Host` / `Cli` / `Llm` / `Loader`——第 88 次撞的是 `Boot.Cmdline` / `Boot.Host` / `Llm` / `Loader`，**每轮换人**；`Cli` **第一次**进这张名单）走 `degrade_retry.py` 逐类重试补回 **31 / 70 / 96 / 78** ⇒ `5,337 ＋ 275 =` **5,612**，逐格等于基线（`compare_baseline_196.py` 只报 `Dsh.Tools.Tests` 一行：324 → 333）。另一条路同数：`5,603 − 324 ＋ 333 =` **5,612**。**只动一格**：`Dsh.Tools.Tests` 324 → **333**（§221 的 **+9**）。**第 88 次整份重跑**（§220）：47 个 exe 里 41 格当场给汇总行，**四格**撞 120 秒上限（`Boot.Cmdline` / `Boot.Host` / `Llm` / `Loader`——第 87 次撞的是 `Boot.Host` / `Cordis` / `Llm` / `Loader`，**每轮换人**；`Boot.Cmdline` **第一次**进这张名单）走 `degrade_retry.py` 逐类重试补回 **26 / 31 / 96 / 78**（`Boot.Host` 的 `BootTreeTests` 类级三次都挂 ⇒ 降到逐方法 5 个 = **10**；`Llm` 三个类都是第 2 次才拿到数）⇒ `5,372 ＋ 26 ＋ 31 ＋ 96 ＋ 78 =` **5,603**，逐格等于基线（`compare_baseline_196.py` 只报 `Dsh.Tools.Tests` 一行：320 → 324）。另一条路同数：`5,599 − 320 ＋ 324 =` **5,603**。⚠️ **这一轮我自己把 `Dsh.Boot.Cmdline.Tests` 的基线写成了 444**——那是 **`Dsh.Cmdline.Tests`** 的数，两张表里的名字只差一个前缀（正确值是 **26** ＝ 10 ＋ 2 ＋ 9 ＋ 5）。**只动一格**：`Dsh.Tools.Tests` 320 → **324**（§220 的 **+4**）。**第 87 次整份重跑**（§219）：47 个 exe 里 41 格当场给汇总行，**四格**撞 120 秒上限（`Boot.Host` / `Cordis` / `Llm` / `Loader`——第 86 次撞的是 `AgentLoop` / `Approval` / `Llm` / `Loader`，**每轮换人**）走 `degrade_retry.py` 逐类重试补回 **31 / 55 / 96 / 78**（`Boot.Host` 是先拿到 `30`＝4＋9＋4＋**3**＋10 的**残缺数**，`BootTimingTests` 单跑三次都是 **4**）⇒ `5,339 ＋ 260 =` **5,599**，逐格等于基线。**只动一格**：`Dsh.Tools.Tests` 316 → **320**（§219 的 **+4**）。**第 86 次整份重跑**（§218）：47 个 exe 里 41 格当场给汇总行，**四格**撞 120 秒上限（`AgentLoop` / `Approval` / `Llm` / `Loader`——第 85 次撞的是 `Boot.Host` / `Llm`，**每轮换人**）走 `degrade_retry.py` 逐类重试补回 **179 / 39 / 96 / 78** ⇒ `5,203 ＋ 392 =` **5,595**，逐格等于基线。**只动一格**：`Dsh.Tools.Tests` 310 → **316**（§218 的 **+6**）。**第 85 次整份重跑**（§217）：47 个 exe（45 个测试工程 ＋ 2 个夹具 exe）里 43 格当场给汇总行，两格撞 120 秒上限（`Boot.Host` / `Llm`）走 `degrade_retry.py` 补回，逐位等于基线 **31 / 96** ⇒ `5,462 ＋ 31 ＋ 96 =` **5,589**。**这一轮还补上了上一片漏记的两处**：§216 只写了第 84 次那段文字、**没改这张表**（格子还停在 `284`、合计还停在 5,563），所以本次 `Dsh.Tools.Tests` 一格从 **284** 直接跨到 **310**（§216 的 **+16** ＋ §217 的 **+10**，已在上面的格子里分开记）。**第 83 次只动一格**：`Dsh.Tools.Tests` 276 → **284**（**+8**，§215 的桥前六步），另 44 格沿用第 81 次实测值（本轮同样没有整份重跑）；`5,555 ＋ 8 =` **5,563**。第 82 次只动一格：`Dsh.Tools.Tests` 272 → **276**（**+4**，§214 的 B3.9h 第一片：审批接缝适配器），另 44 格**沿用第 81 次的实测值**（本轮没有重跑它们，如实记，不假装是整份刷新）；`5,551 ＋ 4 =` **5,555**。第 83 次起整份重跑时必须逐格对撞这张表。**第 81 次报数做到「逐行相加 = 合计」**：`report_196.py` 自己验算 **42** 个有汇总行的工程 = **5,346 通过 / 5 跳过**（整份跑给出 45 格，其中三格是被 `TEST_TIMEOUT=180` 掐断的残缺数 —— `Boot.Host` 3 / `Llm` 52 / `Loader` 75，**不能入账**），另三格由 `degrade_retry.py` 的降级链逐位对撞基线：`Boot.Host` **31** ＝ 4 ＋ 9 ＋ 4 ＋ 4 ＋ 10、`Llm` **96** ＝ 20 ＋ 17 ＋ 18 ＋ 3 ＋ 17 ＋ 21、`Loader` **78** ＝ 5 ＋ 9 ＋ 8 ＋ 16 ＋ 9 ＋ 17 ＋ 14，三类相加 = **205**；`5,346 ＋ 205 =` **5,551**。另一条路验算同一数：第 79 次 **5,506** ＋ `Dsh.Tools.Tests` **+26**（B3.9g）**+1**（B3.9j）＋ 新工程 `Dsh.Sandbox.Escalation.Tests` **18** = **5,551**。逐格对撞基线，**只动两处**：`Dsh.Tools.Tests` 245 → **272**（**+27**）与新增的 `Dsh.Sandbox.Escalation.Tests` **18 / 0**，其余 43 格**逐位一致**。
⚠️ **第 81 次量出这个「残缺汇总家族」的根因，不是超时**：三个工程整份跑都停在 `Starting:` 且 **CPU 时间 ≈ 0**（90 秒里 `user 0m0.108s`），而同一份 exe 单跑一个类 1.1 秒就给汇总行、**加上 `-verbose` 整份也能跑完** —— 是**竞态**，不是"慢"。托管转储把挂住的链路钉死：主线程阻塞在运行任务上，唯一在跑的 worker 卡在 `Dsh.Cordis.Fiber.AwaitAsync` ← `RestartAsync` ← `DisposeAsync` ← `Dsh.Boot.Host.Boot.RunAsync` ← `RejectsARootConfigurationThatCannotBeRead`。⇒ 归档 `C320`（未修），做法见 `05-roadmap.md` §213。**这也是"名单每轮换人"的解释**：挂不挂取决于同一份 exe 这一次的调度，与工程名字无关。第 79 次做到「逐行相加 = 合计」（**44 格逐行相加 = 5,506 通过 / 5 跳过**）。这一轮撞 120 秒上限的是 **四位**（`AgentLoop` / `Boot.Host` / `Llm` / `Loader`，全 `TIMEOUT`）——**名单每轮换人**，所以照例逐个单独重跑：`AgentLoop` **179**（第二跑 0 秒）、`Boot.Host` **31**（第二跑 0 秒）、`Loader` **78**（第二跑 0 秒）；`Llm` 单独跑两次仍无汇总行 ⇒ 走**逐类降级** `20 ＋ 17 ＋ 18 ＋ 3 ＋ 17 ＋ 21 = 96`（六个类逐个给了汇总行，逐行相加等于基线）。逐格对撞基线，**只有两格变化**：`Dsh.Tools.Tests` 229 → **245**、`Dsh.Architecture.Tests` 32 → **34**（§209 的 B3.9f，**+18**），其余 42 格**逐位一致**；合计 `5,488 ＋ 18 = 5,506`。第 78 次做到「逐行相加 = 合计」（**逐行相加 5,034 ＋ 五格 179 ＋ 31 ＋ 70 ＋ 96 ＋ 78 = 5,488**；`report_196.py` 自己验算 **39** 个有汇总行的工程 = 5,034 / 5，另五格由单独重跑与 `degrade_baseline.py` 的降级链逐位对撞基线）；相对第 77 次**只多一个新工程**：`Dsh.Ptc.Runtime.Tests` **14 / 0**（§207 的 B3.9e），工程数 43 → **44**；其余 43 格**逐位一致**。第 77 次做到「逐行相加 = 合计」（**逐行相加 5,347 ＋ 两格 31 ＋ 96 = 5,474**；`report_196.py` 自己验算 41 个有汇总行的工程 = 5,347 / 5，另两格由 `degrade_baseline.py` 的降级链单独测出并逐位对撞基线）；相对第 76 次**只多一个新工程**：`Dsh.Session.CheckpointPolicy.Tests` **14 / 0**（§206 的 B3.9d），工程数 42 → **43**；其余 42 格**逐位一致**。第 76 次做到「逐行相加 = 合计」（**逐行相加 5,333 ＋ 两格 31 ＋ 96 = 5,460**；`report_196.py` 自己验算 40 个有汇总行的工程 = 5,333 / 5，另两格由 `degrade_baseline.py` 的降级链单独测出并逐位对撞基线）；相对第 75 次**动了三处**：`Dsh.Guard.TimeoutPolicy.Tests` **13 / 0**（新工程，§205）、`Dsh.Tools.Tests` 227 → **229**（**+2**，同片），工程数 41 → **42**；其余 40 格**逐位一致**。第 75 次做到「逐行相加 = 合计」（**逐行相加 5,263 ＋ 三格 31 ＋ 55 ＋ 96 = 5,445**；`report_196.py` 自己验算 38 个有汇总行的工程 = 5,263 / 5，另三格由降级链单独测出）；相对第 74 次**只动一格**：`Dsh.Tools.Tests` 208 → **227**（§204 的 B3.9b，**+19**），其余 40 格**逐位一致**。第 73 次做到「逐行相加 = 合计」（**逐行相加 5,396**；另一条路 `5,247 ＋ 96 ＋ 22 ＋ 31 = 5,396`，两条路同数）；相对第 72 次**只动两格**：`Dsh.Approval.Tests` **39 / 0**（新工程，§202 的 B3.8c）与 `Dsh.Session.Json.Tests` 171 → **189**（审批线格式 **+18**），其余 39 格**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`AgentLoop` **179 / 0**、`Tools` **178 / 0**、`SystemPrompt` **103 / 0**、`Architecture` **32 / 0**、`Cordis` **55 / 0**、`Llm` **96 / 0**、`Loader` **78 / 0**、`Boot.Host` **31 / 0**、`Sandbox.Policy` **20 / 0**）。第 72 次做到"逐行相加 = 合计"（**逐行相加 5,339**；另一条路 `5,319 ＋ 20 = 5,339`，两条路同数）；相对第 71 次 **只多一个新工程**：`Dsh.Sandbox.Policy.Tests` **20 / 0**（§199 的 B3.8b），其余 39 个工程**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`AgentLoop` **179 / 0**、`Tools` **178 / 0**、`SystemPrompt` **103 / 0**、`Architecture` **32 / 0**、`Cordis` **55 / 0**、`Llm` **96 / 0**、`Loader` **78 / 0**、`Boot.Host` **31 / 0**；`SystemPrompt` 与 `AgentLoop` 是"被改到的两个"之一——`IPromptSubject` 收窄与 `IAgent : IPromptSubject` 都在这两格里，**条数没动**）。第 71 次做到"逐行相加 = 合计"（**逐行相加 5,319**；另一条路 `5,295 ＋ 24 = 5,319`，两条路同数）；相对第 70 次 **只多一个新工程**：`Dsh.Infra.Tests` **24 / 0**（§197 的 B3.8a，`IdleTimeoutException` → `TimeoutReason` 的改名让 `Dsh.Ai.DeepSeek.Tests` 也重新编译，但条数仍是 **221 / 0**）。第 70 次做到"逐行相加 = 合计"（**逐行相加 5,295**；另一条路 `5,278 ＋ 17 = 5,295`，两条路同数）；相对第 69 次的 `5,278 / 5` **只动一个工程**：`Dsh.Tools.Tests` 161 → **178**（§196 的 B3.6g，**+17**）。⚠️ **本轮四格不再"沿用基线"，而是换了实测路径**：`Dsh.Boot.Host.Tests` **31**、`Dsh.Cordis.Tests` **55**、`Dsh.Llm.Tests` **96**、`Dsh.Loader.Tests` **78** —— 这四个 exe 整份跑都**卡在 `Starting:` 不出汇总行**（`Cordis` 单独跑 68 秒能出 55，另三个 120 秒上限全 `TIMEOUT`），改为**逐类/逐方法跑再把汇总行相加**（见下面第 70 次记录段）。四个的逐类相加**逐位等于基线**，所以合计与"沿用基线"同数——但**这是测出来的，不是抄的**。⚠️ **`Dsh.AgentLoop.Tests` 从第 69 次起进"挂住家族"**，但它有**复现链**（cwd 与"构建后第一跑"两个变量，见记录区）；本轮它 **179 / 0.394 秒**一次过。
⚠️ **第 59 次那一版这一行是错的，本轮回填**：格子改成了 `Dsh.AgentLoop.Tests` 92、合计却还写着第 58 次的 `5,009`（而逐行相加那时已经是 5,023）。**"格尾对≠这一格对"的反面**——这次是**格子对、合计落后**，而它刚好能被"逐行相加对撞合计"抓出来 ⇒ 这一行以后每次按实测重抄，不沿用手改。

记录时间：2026-11-03（第 91 次刷新，§223 的 B3.9h 缺运行时片）。**整份重跑**：同样 45 个测试工程 / 47 个 exe / 直接跑 exe / `cwd` 钉仓库根 / 硬上限 120 秒。**只动一格**：`Dsh.Tools.Tests` 335 → **337**（§223 的 **+2**），其余 **44 格逐位一致**（`compare_baseline_196.py` 只报这一行）。**四格撞 120 秒上限**（`Boot.Host` / `Llm` / `Loader` / `Tools`——**每轮换人**，`Tools` 是**第一次**；它单跑三次 337 / 4–7 秒、逐类降级 24 个类相加也是 337 ⇒ 记竞态，不记"这一片变慢"），`degrade_retry.py` 逐类重试后逐位等于基线：`Boot.Host` **31** ＝ 4 ＋ 9 ＋ 4 ＋ 4 ＋ 10、`Llm` **96** ＝ 20 ＋ 17 ＋ 18 ＋ 3 ＋ 17 ＋ 21、`Loader` **78** ＝ 5 ＋ 9 ＋ 8 ＋ 16 ＋ 9 ＋ 17 ＋ 14、`Tools` **337**＝逐类 [12, 17, 4, 5, 17, 18, 4, 8, 8, 16, 54, 3, 8, 10, 6, 9, 2, 2, 27, 22, 30, 16, 17, 22]。`5,074 ＋ 542 =` **5,616**（＋5 跳过 = **5,621**）；另一条路同数：`5,614 − 335 ＋ 337 = 5,616`。`dotnet build Dsh.slnx` **0 警告 0 错误（3 分 05 秒）**；`grep -c '<Project' Dsh.slnx` = **91** = `src` **42** ＋ `test` **49** ✓（这一片没开新工程，测试工程加一个文件）。

记录时间：2026-11-02（第 90 次刷新，§222 的 B3.9h 渲染面）。**整份重跑**：同样 45 个测试工程 / 47 个 exe / 直接跑 exe / `cwd` 钉仓库根 / 硬上限 120 秒。**只动一格**：`Dsh.Tools.Tests` 333 → **335**（§222 的 **+2**），其余 **44 格逐位一致**（`compare_baseline_196.py` 只报这一行）。**五格撞 120 秒上限**（`Boot.AppBoot` / `Boot.Host` / `Cordis` / `Llm` / `Loader`——**每轮换人**，`AppBoot` 是**第一次**），`degrade_retry.py` 逐类重试后逐位等于基线：`AppBoot` **399** ＝ 5 ＋ 38 ＋ 18 ＋ 20 ＋ 5 ＋ 3 ＋ 15 ＋ 31 ＋ 8 ＋ 8 ＋ 14 ＋ 27 ＋ 27 ＋ 15 ＋ 15 ＋ 7 ＋ 17 ＋ 9 ＋ 11 ＋ 18 ＋ 45 ＋ 29 ＋ 1 ＋ 13（24 个类）、`Boot.Host` **31** ＝ 4 ＋ 9 ＋ 4 ＋ 4 ＋ 10、`Cordis` **55** ＝ 14 ＋ 13 ＋ 11 ＋ 7 ＋ 2 ＋ 8、`Llm` **96** ＝ 20 ＋ 17 ＋ 18 ＋ 3 ＋ 17 ＋ 21、`Loader` **78** ＝ 5 ＋ 9 ＋ 8 ＋ 16 ＋ 9 ＋ 17 ＋ 14。`4,955 ＋ 399 ＋ 31 ＋ 55 ＋ 96 ＋ 78 =` **5,614**（＋5 跳过 = **5,619**）；另一条路同数：`5,612 − 333 ＋ 335 = 5,614`。`dotnet build Dsh.slnx --no-incremental` **0 警告 0 错误（5 分 39 秒，全量；增量 2 分 20 秒）**；`grep -c '<Project' Dsh.slnx` = **91** = `src` **42** ＋ `test` **49** ✓（这一片没开新工程，`src/Dsh.Ai` 改两个文件 ＋ 测试工程加一个文件）。

记录时间：2026-11-02（第 89 次刷新，§221 的 B3.9h 缺口片）。**整份重跑**：同样 45 个测试工程 / 47 个 exe / 直接跑 exe / `cwd` 钉仓库根 / 硬上限 120 秒。**只动一格**：`Dsh.Tools.Tests` 324 → **333**（§221 的 **+9**），其余 **44 格逐位一致**（`compare_baseline_196.py` 只报这一行）。**四格撞 120 秒上限**（`Boot.Host` / `Cli` / `Llm` / `Loader`——**每轮换人**，`Cli` 是**第一次**），`degrade_retry.py` 逐类重试后逐位等于基线：`Boot.Host` **31** ＝ 4 ＋ 9 ＋ 4 ＋ 4 ＋ 10、`Cli` **70** ＝ 6 ＋ 15 ＋ 26 ＋ 8 ＋ 15、`Llm` **96** ＝ 20 ＋ 17 ＋ 18 ＋ 3 ＋ 17 ＋ 21、`Loader` **78** ＝ 5 ＋ 9 ＋ 8 ＋ 16 ＋ 9 ＋ 17 ＋ 14。`5,337 ＋ 31 ＋ 70 ＋ 96 ＋ 78 =` **5,612**（＋5 跳过 = **5,617**）；另一条路同数：`5,603 − 324 ＋ 333 = 5,612`。`dotnet build Dsh.slnx` **0 警告 0 错误（2 分 51 秒）**；`grep -c '<Project' Dsh.slnx` = **91** = `src` **42** ＋ `test` **49** ✓（这一片没开新工程，`src/Dsh.Tools` 改一个文件 ＋ 测试工程加一个文件）。

记录时间：2026-11-02（第 88 次刷新，§220 的 B3.9h 缺口片）。**整份重跑**：同样 45 个测试工程 / 47 个 exe / 直接跑 exe / `cwd` 钉仓库根 / 硬上限 120 秒。**只动一格**：`Dsh.Tools.Tests` 320 → **324**（§220 的 **+4**），其余 **44 格逐位一致**（`compare_baseline_196.py` 只报这一行）。**四格撞 120 秒上限**（`Boot.Cmdline` / `Boot.Host` / `Llm` / `Loader`——**每轮换人**，`Boot.Cmdline` 是**第一次**），`degrade_retry.py` 逐类重试后逐位等于基线：`Boot.Cmdline` **26** ＝ 10 ＋ 2 ＋ 9 ＋ 5、`Boot.Host` **31** ＝ 4 ＋ 9 ＋ 4 ＋ 4 ＋ 10（`BootTreeTests` 类级三次都挂 ⇒ 降到逐方法 5 个）、`Llm` **96** ＝ 20 ＋ 17 ＋ 18 ＋ 3 ＋ 17 ＋ 21（六个类里三个是第 2 次才给数）、`Loader` **78** ＝ 5 ＋ 9 ＋ 8 ＋ 16 ＋ 9 ＋ 17 ＋ 14。`5,372 ＋ 26 ＋ 31 ＋ 96 ＋ 78 =` **5,603**（＋5 跳过 = **5,605**）；另一条路同数：`5,599 − 320 ＋ 324 = 5,603`。`dotnet build Dsh.slnx` **0 警告 0 错误（2 分 26 秒）**；`grep -c '<Project' Dsh.slnx` = **91** = `src` **42** ＋ `test` **49** ✓（这一片没开新工程，测试工程加一个文件）。⚠️ 记一笔自己的错：第一次给 `degrade_retry.py` 传的是 `Dsh.Boot.Cmdline.Tests=444`——444 是 **`Dsh.Cmdline.Tests`** 的基线，两张表里的名字只差一个前缀；那个数会以 MISMATCH 的形式报出来，跑 28 秒后杀掉按 **26** 重跑。

记录时间：2026-11-02（第 87 次刷新，§219 的 B3.9h 缺口片）。**整份重跑**：同样 45 个测试工程 / 47 个 exe / 直接跑 exe / `cwd` 钉仓库根 / 硬上限 120 秒。**只动一格**：`Dsh.Tools.Tests` 316 → **320**（§219 的 **+4**），其余 **44 格逐位一致**（`compare_baseline_196.py` 只报这一行）。**四格撞 120 秒上限**（`Boot.Host` / `Cordis` / `Llm` / `Loader`——**每轮换人**），`degrade_retry.py` 逐类重试后逐位等于基线：`Boot.Host` **31** ＝ 4 ＋ 9 ＋ 4 ＋ **4** ＋ 10（第一次拿到的是 `30` = 4＋9＋4＋**3**＋10，`BootTimingTests` 报 **3** —— 那是"给了汇总行、数字小一号"的**残缺数**，单跑三次都是 **4**）、`Cordis` **55** ＝ 14 ＋ 13 ＋ 11 ＋ 7 ＋ 2 ＋ 8、`Llm` **96** ＝ 20 ＋ 17 ＋ 18 ＋ 3 ＋ 17 ＋ 21、`Loader` **78** ＝ 5 ＋ 9 ＋ 8 ＋ 16 ＋ 9 ＋ 17 ＋ 14。`5,339 ＋ 31 ＋ 55 ＋ 96 ＋ 78 =` **5,599**（＋5 跳过 = **5,604**）。`dotnet build Dsh.slnx` **0 警告 0 错误（3 分 29 秒）**；`grep -c '<Project' Dsh.slnx` = **91** = `src` **42** ＋ `test` **49** ✓（这一片没开新工程，测试工程加两个文件：新判据类 ＋ 抽出来的共享夹具）。 **第 86 次（§218）**：**整份重跑**：`test/` 49 个工程减去 4 个非测试工程 ＝ **45 个测试工程**（脚本走 `test/*/bin/Debug/net11.0/*.exe` 共 **47 个 exe**，多出的两个是夹具 exe `TestSupport.LeaseHolder` / `…ProfileInitRacer`，`exit=2` 无汇总行，属正常），逐工程**直接跑 exe**、`cwd` 钉仓库根、硬上限 120 秒/个。**只动一格**：`Dsh.Tools.Tests` 310 → **316**（§218 的 **+6**），其余 **44 格逐位一致**（对撞脚本 `compare_baseline_196.py` 只报一行不一致）。**四格撞 120 秒上限**，`degrade_retry.py` 逐类重试后逐位等于基线：`AgentLoop` **179** ＝ 13 ＋ 3 ＋ 12 ＋ 12 ＋ 16 ＋ 13 ＋ 14 ＋ 5 ＋ 12 ＋ 13 ＋ 8 ＋ 18 ＋ 8 ＋ 12 ＋ 20（15 类）、`Approval` **39** ＝ 16 ＋ 23、`Llm` **96** ＝ 20 ＋ 17 ＋ 18 ＋ 3 ＋ 17 ＋ 21（`CallConfigResolutionTests` 与 `RegistrationTests` 都是第 2 次才拿到数）、`Loader` **78** ＝ 5 ＋ 9 ＋ 8 ＋ 16 ＋ 9 ＋ 17 ＋ 14（`IsolationTests` 第 3 次才拿到数——**挂住是竞态，同一级别要允许重试**）。`5,203 ＋ 179 ＋ 39 ＋ 96 ＋ 78 =` **5,595**（＋5 跳过 = **5,600**）。`dotnet build Dsh.slnx` **0 警告 0 错误（2 分 50 秒）**；`grep -c '<Project' Dsh.slnx` = **91** = `src` **42** ＋ `test` **49** ✓（这一片没开新工程，`Dsh.Tools` 改三个文件、测试工程加一个文件）。**第 85 次（§217）只动一格**：`Dsh.Tools.Tests` 284 → **310**（**+10**，同一格里补记 §216 漏下的 **+16**），其余 **44 格逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`AgentLoop` **179**、`Session.Json` **189**、`Session` **312**、`Semver` **373**、`Persistence.Jsonl` **374**、`Session.Format.V2ToV3` **483**、`Session.Format.V3ToV4` **423**、`Architecture` **34**、`Cordis` **55**、`Cmdline` **444**、`Cli` **70**、`Config` **95**、`Infra` **24**、`Sandbox.Policy` **20**、`Sandbox.Escalation` **18**、`Approval` **39**、`Scope` **22**、`Schema` **71**、`Ptc.Runtime` **14**、`Guard.TimeoutPolicy` **13**、`CheckpointPolicy` **14**、`SystemPrompt` **103**、`Projection` **39**、`Cosmokit` **51**、`Http.Proxy` **96**、`LaunchEnvironment` **18**、`Ai` **231**、`Ai.DeepSeek` **221**、`Ai.ChatClient` **96**、`Ai.Retry` **54**、`Session.Persistence` **20**、`TestSupport` **149**…）。`5,462 ＋ 31 ＋ 96 =` **5,589**（＋5 跳过 = **5,594**）。`dotnet build Dsh.slnx` **0 警告 0 错误（2 分 09 秒）**；`grep -c '<Project' Dsh.slnx` = **91** = `src` **42** ＋ `test` **49** ✓（这一片没开新工程，`Dsh.Tools` 加两个文件、测试工程加一个文件）。
⚠️ 这一轮 43 格当场给汇总行，**两格撞 120 秒上限**（`Boot.Host` 121 秒 / `Llm` 120 秒），走 `degrade_retry.py` 补回并**逐位等于基线**（`Boot.Host` **31** ＝ 4＋9＋4＋4＋10、`Llm` **96** ＝ 20＋17＋18＋3＋17＋21、`Loader` **78** ＝ 5＋9＋8＋16＋9＋17＋14，三格相加 **205**）。这一轮没有残缺数、没有 `Total: 0`、没有失败。
⚠️ **上一片的记账缺口，本轮回填**：§216 只写了第 84 次那段文字，**没改这张表的 `Dsh.Tools.Tests` 行（还停在 284）与合计行（还停在 5,563）**。抓法就是本轮的 `compare_baseline_196.py`——它只报这一处不一致，其余 44 格逐位一致 ⇒ **"写了段落"不等于"改了表"，对撞脚本抓的正是这个差**。所以这一格的 284 → 310 里，**16 条属于 §216、10 条属于 §217**。
⚠️ **这一轮 `Dsh.Tools.Tests` 在整份跑里 4 秒给 **310**，没有再撞 §216 记的那次"无汇总行挂住"**——但那一次的现象仍未查明，与 `C320`（`Fiber.DisposeAsync`）同族，仍待单独立片。

记录时间：2026-11-02（第 84 次刷新，§216 的 B3.9h 第三片）。**整份重跑**：`test/` 49 个工程减去 4 个非测试工程 ＝ **45 个测试工程**，逐工程**直接跑 exe**、`cwd` 钉仓库根、硬上限 120 秒/个（`run_tests_exe_196.py`）。**只动一格**：`Dsh.Tools.Tests` 284 → **300**（**+16**：新文件 `PtcRunBridgeTests` 16 个方法 ＝ 16 次执行），其余 **44 格逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`AgentLoop` **179**、`Session.Json` **189**、`Guard.TimeoutPolicy` **13**、`CheckpointPolicy` **14**、`Ptc.Runtime` **14**、`SystemPrompt` **103**、`Projection` **39**、`Architecture` **34**、`Cordis` **55**、`Cmdline` **444**、`Cli` **70**、`Config` **95**、`Semver` **373**、`Persistence.Jsonl` **374**、`Infra` **24**、`Sandbox.Policy` **20**、`Sandbox.Escalation` **18**、`Approval` **39**、`Session` **312**、`Scope` **22**、`Schema` **71**、`Llm` **96**、`Loader` **78**、`Boot.Host` **31**）。`5,563 ＋ 16 =` **5,579**（＋5 跳过 = **5,584**）。`dotnet build Dsh.slnx` **0 警告 0 错误（1 分 53 秒）**；`grep -c '<Project' Dsh.slnx` = **91** = `src` **42** ＋ `test` **49** ✓（这一片没开新工程，`Dsh.Ai`／`Dsh.Tools` 各加文件）。
⚠️ 整份里 **4 格撞 120 秒上限**（`Boot.Host` / `Llm` / `Loader` / `Scope`——老家族又多一个成员），四格全部走 `degrade_retry.py` 逐类重试补回且**逐位等于基线**：31 / 96 / 78 / 22（相加 **227**）。其中 `Loader.IsolationTests` 与 `Scope.ScopeGraphTests` 都是**第 2 次**才拿到数——"每一级都重试"那条纪律的用处又落在两格上。另一处照旧：`Dsh.TestSupport.LeaseHolder` 与 `…ProfileInitRacer` 是**夹具 exe**，直接跑 `exit=2` 且无汇总行，属正常（§192 记过：只跑本工程自己的那个 exe）。
⚠️ 收尾复跑 `Dsh.Tools.Tests` 时又撞到**一次无汇总行的挂住**（同一个二进制紧接着单跑 **4.5 秒 / 300 通过**）——与 §213 的 `C320` 同族，记在此处备查：**"整份跑挂住"不只发生在老面孔上**。

记录时间：2026-11-02（第 83 次刷新，§215 的 B3.9h 第二片）。**只跑一个工程**：`Dsh.Tools.Tests` 276 → **284**（**+8**：`RunCodeBridgeTests` **8 个方法 = 8 次执行**），其余 44 格沿用第 81 次实测值。同片还跑过三格确认词表搬家没有副作用：`Dsh.Sandbox.Policy.Tests` **20 / 0**、`Dsh.Sandbox.Escalation.Tests` **18 / 0**、`Dsh.Architecture.Tests` **34 / 0**（新的 `Sandbox.Policy → Sandbox.Escalation` 是向下边，架构规则放行）。`5,555 ＋ 8 =` **5,563**（＋5 跳过 = 5,568）。变异 5 红 ＋ **1 条没有牙齿**（B6：删掉桥里的 `ThrowIfAborted` 不红，外层管线先拒 —— §204 的"双闸门"再现，已写进 §215 的缺口表）。⚠️ B2 的第一版**编译不过**：整段删掉 `if (standingPolicy is null) throw` 会让下一行触发 `CS8602`（警告即错误）⇒ 变异改成"改文案"。这是"变异自己要能编译"的第二种形态。

记录时间：2026-11-02（第 82 次刷新，§214 的 B3.9h 第一片）。**只跑一个工程**：`Dsh.Tools.Tests` 272 → **276**（**+4**：`EscalationApprovalAdapterTests` 四条，审批接缝适配器）。**其余 44 格沿用第 81 次的实测值，本轮没有重跑**——不假装是整份刷新，下一片开工前必须整份跑一遍并对撞这张表。`5,551 ＋ 4 =` **5,555**（＋5 跳过 = 5,560）。`dotnet build test/Dsh.Tools.Tests` 0 警告 0 错误；变异 5 条 5 红 / 0 绿 / 0 编译失败 / 0 挂住，每条都打红它点名的那一条（M1 一个因打红 3 条）。
⚠️ **M4 的第一版是哑变异**：把 `Get(..., strict: false)` 改成 `strict: true`，结论**不变**。查了 `Context.Get` 的契约才明白：`strict` 不是"找不到就抛"，它筛的是"**已就绪的实现**"；服务**未提供**时两种取值都返回 `null`（`src/Dsh.Cordis/Context.cs:200` 的注释写着"未提供或类型不符时为 null"）。于是换成"没装也给一个空壳 approver"，立刻红。

记录时间：2026-11-02（第 81 次刷新，§212 的 B3.9j）。相对第 79 次：**新增一个测试工程** `Dsh.Sandbox.Escalation.Tests` **18 / 0**（§212 的沙箱升级面），`Dsh.Tools.Tests` 245 → **272**（**+27** ＝ B3.9g 的 **+26** ＋ B3.9j 的 **+1**），工程数 44 → **45**；其余 **43 格逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`AgentLoop` **179 / 0**、`Session.Json` **189 / 0**、`Guard.TimeoutPolicy` **13 / 0**、`CheckpointPolicy` **14 / 0**、`Ptc.Runtime` **14 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**、`Architecture` **34 / 0**、`Cordis` **55 / 0**、`Cmdline` **444 / 0**、`Cli` **70 / 0**、`Config` **95 / 0**、`Semver` **373 / 0**、`Persistence.Jsonl` **374 / 0**、`Infra` **24 / 0**、`Sandbox.Policy` **20 / 0**、`Approval` **39 / 0**、`Session` **312 / 0**、`Scope` **22 / 0**、`Schema` **71 / 0**、`Llm` **96 / 0**、`Loader` **78 / 0**、`Boot.Host` **31 / 0**）；`5,506 ＋ 18 ＋ 27 =` **5,551**（＋5 跳过 = 5,556）。`dotnet build Dsh.slnx` 0 警告 0 错误；`grep -c '<Project' Dsh.slnx` = **91** = `src` 42 ＋ `test` 49 ✓。
⚠️ **这一轮三格撞 180 秒上限**（`Boot.Host` 3 / `Llm` 52 / `Loader` 75 全是残缺数），单独重跑两次仍停在 `Starting:`。**换了一种量法才拿到根因**：`timeout 90` 跑单类 —— `BootDiagnosticsTests` 1.1 秒出 4 条、`BootErrorTests` 45 秒不出 ⇒ 逐方法跑 11 条**全部 1 秒内过**；再给整份跑加 `-verbose`，同一个"挂住"的类 0.37 秒跑完 9 条。⇒ **挂不挂与判据无关，与这一次的调度有关**。托管转储（`dotnet-dump collect` ＋ `clrstack -all`）给出的现场：8 个线程、`user` 时间 0.1 秒、主线程阻塞在 `XunitAutoGeneratedEntryPoint.Main` 的 `TaskAwaiter<int>.GetResult()`、唯一在跑的 worker 停在 `Dsh.Cordis.Fiber.AwaitAsync`（`Fiber.cs:280` 的 `while (Inertia is { } waiting) await waiting`），调用链 `RestartAsync` ← `DisposeAsync` ← `Boot.RunAsync` ← `RejectsARootConfigurationThatCannotBeRead`。归档 `C320`。
⚠️ 因此 `degrade_retry.py` 与 `degrade_baseline.py` 的差别是**每一级都重试**（默认 3 次），并对 `Total: 0` 单独判红（`-class` 传成命名空间时 xunit 一条不选 —— §212 那次 20 条变异 20 绿的假绿就是这个）。实测重试确实用上了：`BootDiagnosticsTests` 第 2 次、`BootTreeTests` 第 2 次、`Llm.AdapterStreamTests` 第 2 次、`Llm.ModelInfoTests` 第 2 次才给汇总行，`Llm.DirectoryAndDiscoveryTests` 类级 3 次都挂 ⇒ 逐方法 16 个相加 **18**（＝基线）。

记录时间：2026-11-02（第 79 次刷新，§209 的 B3.9f）。相对第 78 次：**只动两格**——`Dsh.Tools.Tests` 229 → **245**（**+16**：staged 八条 ＋ `tools/ptc-dispatch-log` 五条 ＋ cwd 三条）、`Dsh.Architecture.Tests` 32 → **34**（**+2**：`ToolSeamVisibilityTests` 的两个元数据判据），其余 **42 格逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`AgentLoop` **179 / 0**、`Session.Json` **189 / 0**、`Guard.TimeoutPolicy` **13 / 0**、`CheckpointPolicy` **14 / 0**、`Ptc.Runtime` **14 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**、`Cordis` **55 / 0**、`Llm` **96 / 0**、`Loader` **78 / 0**、`Boot.Host` **31 / 0**）。完整重跑：`test/*/bin/Debug/net11.0/*.exe` **直接跑 exe**、`cwd` 钉仓库根、上限 120 秒/个；44 格给出汇总行，4 格 `TIMEOUT` 后单独重跑/降级补回。⚠️ **这一轮四格同时撞上限、但四格都能补回**：`AgentLoop` / `Boot.Host` / `Loader` 的第二跑都是 **0 秒**，`Llm` 的整份跑**连续两次 240 秒无汇总行**（与第 75 次同形）⇒ 逐类降级一次过 96。**判据仍然是「单独重跑/降级之后对不对得上基线」**，不是「它在不在名单上」。

记录时间：2026-11-02（第 78 次刷新，§207 的 B3.9e）。相对第 77 次：**新增一个测试工程** `Dsh.Ptc.Runtime.Tests` **14 / 0**，其余 **43 格逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`AgentLoop` **179 / 0**、`Session.Json` **189 / 0**、`Tools` **229 / 0**、`Guard.TimeoutPolicy` **13 / 0**、`CheckpointPolicy` **14 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**、`Architecture` **32 / 0**、`Cordis` **55 / 0**、`Cmdline` **444 / 0**、`Cli` **70 / 0**、`Config` **95 / 0**、`Semver` **373 / 0**、`Persistence.Jsonl` **374 / 0**、`Infra` **24 / 0**、`Sandbox.Policy` **20 / 0**、`Session` **312 / 0**、`Scope` **22 / 0**、`Schema` **71 / 0**）；`5,474 ＋ 14 =` **5,488**（＋5 跳过 = 5,493）。`dotnet build Dsh.slnx` **0 警告 0 错误（1 分 29 秒）**。⚠️ **这一轮撞 90 秒上限的是五个**（`AgentLoop` / `Boot.Host` / `Cli` / `Llm` / `Loader`），比上一轮多两个——`AgentLoop` 与 `Cli` 平时是 0 秒与 1 秒，这次整份跑都停在 `Starting:`；单独重跑 `AgentLoop` 第一遍 **179**（0.67 s）、`Cli` 第二遍 **70**（5.7 s），另三个走降级链 **31 / 96 / 78**。⚠️ 降级链里 `Llm` 的 `AdapterStreamTests`（类级挂 ⇒ 逐方法 20）与 `Loader` 的 `IsolationTests`（类级挂 ⇒ 逐方法 17）又一次**只有逐方法**才拿到数 ⇒ **"降到类级"不是终点保证**，判据只剩"这一格的数等于基线"。⚠️ `grep -c '<Project' Dsh.slnx` = **89** = `src` 41 ＋ `test` 48 ✓（§206 那处流程缺口未复发）。

记录时间：2026-11-01（第 77 次刷新，§206 的 B3.9d）。相对第 76 次：**新增一个测试工程** `Dsh.Session.CheckpointPolicy.Tests` **14 / 0**，其余 **42 格逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`AgentLoop` **179 / 0**、`Session.Json` **189 / 0**、`Tools` **229 / 0**、`Guard.TimeoutPolicy` **13 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**、`Architecture` **32 / 0**、`Cordis` **55 / 0**、`Cmdline` **444 / 0**、`Cli` **70 / 0**、`Config` **95 / 0**、`Semver` **373 / 0**、`Persistence.Jsonl` **374 / 0**、`Infra` **24 / 0**、`Sandbox.Policy` **20 / 0**、`Session` **312 / 0**、`Scope` **22 / 0**、`Schema` **71 / 0**）；`5,460 ＋ 14 =` **5,474**（＋5 跳过 = 5,479）。`dotnet build Dsh.slnx` **0 警告 0 错误（2 分 29 秒）**。⚠️ **收尾复查量出一处流程缺口**：那次构建里 `Dsh.slnx` 只加了 `src/Dsh.Session.CheckpointPolicy`，**没加新测试工程**（是 86 条而不是 87）⇒ 那句"0 警告 0 错误"没有编译到它。补上条目后重构建 **0 警告 0 错误（1 分 09 秒）**、`Dsh.Session.CheckpointPolicy.Tests` 仍是 **14 / 0**、`Dsh.Architecture.Tests` 仍是 **32 / 0**。**报数直接跑 exe 是"看不见 slnx 漏条目"的那一半**，见 `05-roadmap.md` §206 第七节。⚠️ 这一轮撞上限的仍是 `Boot.Host` 与 `Llm` 两个（`Cordis` 31 秒、`Loader` 0 秒、`AgentLoop` 0 秒、`Cli` 1 秒、`Approval` 0 秒一次过）；降级链 **31 / 96** 逐位等于基线。

记录时间：2026-11-01（第 76 次刷新，§205 的 B3.9c）。相对第 75 次：**新增一个测试工程** `Dsh.Guard.TimeoutPolicy.Tests` **13 / 0**，`Dsh.Tools.Tests` 227 → **229**（**+2**），其余 40 格**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`AgentLoop` **179 / 0**、`Session.Json` **189 / 0**、`Scope` **22 / 0**、`Schema` **71 / 0**、`Session` **312 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**、`Architecture` **32 / 0**、`Cordis` **55 / 0**、`Cmdline` **444 / 0**、`Cli` **70 / 0**、`Config` **95 / 0**、`Semver` **373 / 0**、`Persistence.Jsonl` **374 / 0**、`Infra` **24 / 0**、`Sandbox.Policy` **20 / 0**）；`5,445 ＋ 13 ＋ 2 =` **5,460**（＋5 跳过 = 5,465）。`dotnet build Dsh.slnx` **0 警告 0 错误（2 分 42 秒）**。⚠️ 这一轮撞上限的只剩 `Boot.Host` 与 `Llm` 两个（`Cordis` 31 秒、`Loader` 0 秒一次过）；降级链四格 **31 / 55 / 96 / 78** 逐位等于基线。

记录时间：2026-11-01（第 75 次刷新，§204 的 B3.9b）。相对第 74 次：**条数只动一个工程**——`Dsh.Tools.Tests` 208 → **227**（**+19**），其余 40 格**逐位一致**；`5,426 ＋ 19 = 5,445`（＋5 跳过 = 5,450）。`dotnet build Dsh.slnx` **0 警告 0 错误（3 分 08 秒）**。

⚠️ **这一轮撞上限的是三个**（`Boot.Host` / `Cordis` / `Llm` 整份跑 `TIMEOUT`，上限 120 秒；`Loader` 这轮 **0 秒一次过 78**）。按「整份 → 类 → 方法」降级：`Cordis` 六类（14 ＋ 13 ＋ 11 ＋ 7 ＋ 2 ＋ 8 = **55**）、`Llm` 六类（20 ＋ 17 ＋ 18 ＋ 3 ＋ 17 ＋ 21 = **96**）、`Boot.Host` **31**（`BootTreeTests` 仍要逐方法，做法同第 74 次）。三格相加 **182**，`5,263 ＋ 182 = 5,445`。判据仍然只有一条：**这一格的数等于基线**——四格 31 / 55 / 96 / 78 **逐位等于基线**。

⚠️ **降级脚本这一轮踩了两个坑**：① `-list` 的输出**第一行是启动横幅**（`xUnit.net v3 In-Process Runner v3.2.2+…`），「原样收每一行」会把横幅当成一个类名 ⇒ `-class <横幅>` 必挂、`-methods` 前缀也对不上 ⇒ 整条链空转还打印得挺像。只认「`Dsh.` 开头且不含空格」的行，并断言单位数 > 0。② **单次上限设 180 秒是错的**：类级挂住时「两次重试」白等 6 分钟，而 60 秒内能出汇总行的类照样出（`BootDiagnosticsTests` 4、`BootErrorTests` 9 都在 60 秒内给数）。

⚠️ **能不能跑通仍然不等于解析出东西**（第 73 次那一课的第二次）：`-list` 有输出 ⇒ 第一问变成「我收了几行」。

记录时间：2026-11-01（第 73 次刷新，§202 的 B3.8c）。相对第 72 次：**新增一个测试工程** `Dsh.Approval.Tests`（**39 / 0**）＋ `Dsh.Session.Json.Tests` 171 → **189**（**+18**），其余 39 格**逐位一致**；`5,339 ＋ 39 ＋ 18 = 5,396`（＋5 跳过 = 5,401）。`dotnet build Dsh.slnx` **0 警告 0 错误（1 分 36 秒）**。

⚠️ **这一轮的新事实：给了汇总行、数字也可以是错的。** `Dsh.Boot.Host.Tests` 整份跑**当场**给了 `Total: 20, Failed: 0, Skipped: 0`——exit=0、没有 TIMEOUT、没有残缺的痕迹，而基线是 **31**。⇒ 这一族到第五种形态：整份挂住 → 逐类挂住 → 逐方法挂住 → 重试第二遍就好 → **给了一个小一号的数**。判据只有一条：**每格的数等于基线**。三个撞上限的都按降级链补回：`Llm` 类级 **6 类一次过**（20＋17＋18＋3＋17＋21 = 96）、`Scope` 类级 2 类（11＋11 = 22）、`Boot.Host` 类级 4＋9＋4＋4 再降 `BootTreeTests` 逐方法 = **31**（`BootTreeTests` 类级第 1 遍 `exit=124`、第 2 遍 1 秒给 **10**——「每个单位最多两次」这条照旧有效）。

⚠️ **降级脚本自己错过一次**：第一版按「四个空格开头」过滤 `-list classes`，而 xunit v3 的 `-list` **没有缩进、行尾带 `\r`** ⇒ 拿到 0 个类，整条降级链空转（打印「降到类级：0 个类」然后相加得 0）。`-list` 能跑通只说明**发现阶段是好的**，「能跑通」与「解析出东西」是两件事 ⇒ 循环里要断言单位数 > 0。

记录时间：2026-11-01（第 72 次刷新，§199 的 B3.8b）。相对第 71 次：**新增一个测试工程** `Dsh.Sandbox.Policy.Tests`（**20 / 0**），其余 39 个工程**逐位一致**（`AgentLoop` **179 / 0**、`Tools` **178 / 0**、`SystemPrompt` **103 / 0**、`Architecture` **32 / 0**、`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`Cordis` **55 / 0**、`Llm` **96 / 0**、`Loader` **78 / 0**、`Boot.Host` **31 / 0**、`Infra` **24 / 0**）；`5,319 ＋ 20 = 5,339`（＋5 跳过 = 5,344）。`dotnet build Dsh.slnx` **0 警告 0 错误（1 分 00 秒）**。

⚠️ **这一轮撞上限的成员是** `Boot.Host` / `Llm` / `Loader` 三个（上限从 120 秒提到 90 秒之后，`Scope` 这次一次过、`Cordis` 35 秒一次过）。三个都按"整份不行就跑逐类/逐方法"补回：`Loader` 逐类 **78**、`Llm` 逐类 **96**、`Boot.Host` 逐类 **31**（4+9+4+4+10）。合计：批量 37 个工程 **5,134 / 5**，加这三格 **205** = **5,339**，与本表逐行相加同数。⚠️ 这一轮的新事实：**`Boot.Host` 的 `BootTreeTests` 类级跑拿到 0 条**（有汇总行、数字为 0），改成逐方法才拿到它那 **10** 条（1+6+1+1+1）⇒ **"类级有汇总行"也不是终点判据，判据是"这一格的数等于基线"**。这一族到此四连：整份 → 逐类 → 逐方法 → 同一条命令重试第二遍。

⚠️ **冷构建首跑那一次红是真缺口，不是抖动**（`C294`）：基线第一跑 `RendersTheExactPolicy…(DangerFullAccess)` 拿到 `Actual: null`，第二跑绿、连跑四遍都绿。查明是 `ctx.Inject` 出来的子 fiber 在本仓 `AwaitAsync` 之后**还没被激活**（上游 cordis 会连后代一起等），于是"依赖在场就同步贡献、不在场才挂延迟注入"分了两条触发路径；修完冷构建首跑即绿。判定依据：**修完之后冷构建首跑就绿**，而不是"多跑几次总能过"。

记录时间：2026-11-01（第 71 次刷新，§197 的 B3.8a）。相对第 70 次：**新增一个测试工程** `Dsh.Infra.Tests`（**24 / 0**），其余 38 个工程**逐位一致**（`AgentLoop` **179 / 0**、`Tools` **178 / 0**、`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`Cordis` **55 / 0**、`Llm` **96 / 0**、`Loader` **78 / 0**、`Boot.Host` **31 / 0**）；`5,295 ＋ 24 = 5,319`（＋5 跳过 = 5,324）。`dotnet build Dsh.slnx` **0 警告 0 错误（3 分 28 秒）**。

⚠️ **这一轮撞 120 秒上限的成员换人了**：批量里是 `Boot.Host` / `Llm` / `Loader` / **`Scope`**（`Cordis` 这次 35 秒一次过），四个都用"整份不行就跑逐类/逐方法"补回——`Scope` 单跑 **22 / 1 秒**、`Loader` 逐类 5+9+8+16+9+17+14 = **78**、`Llm` 逐类 20+17+18+3+17+21 = **96**、`Boot.Host` 4+9+4+4+10 = **31**。⇒ **"家族成员"名单又一次被证明不是判据**（第 70 次是 `Cordis`，这次换成 `Scope`）。数字对撞：批量 35 个工程 **5,092 / 5**，加这四格 **227** = **5,319**，与本表逐行相加同数。

⚠️ **这一轮的新事实：逐类跑也会间歇性挂，而且第一遍挂、第二遍就成。** `Dsh.Loader.Tests` 的 `IsolationTests`（17）与 `LoaderTests`（14）在逐类循环里**第一次都跑满 60 秒上限、一个字的输出都没有**，各自重试第二遍 1 秒内拿到基线数。所以"降到类级"不是终点保证——**判据是"每一格都拿到汇总行且等于基线"，而不是"我用了类级"**；处置是把"每个单位最多两次"写进循环（这一轮的 `Llm` 6 类与 `Boot.Host` 前 4 类都是第一次就成，只有 `Loader` 那两格需要第二遍）。⚠️ **新增的 `Dsh.Infra.Tests` 单列一个工程的第三个理由**：`IdleWatchdog` 的判据至今住在 `Dsh.Ai.DeepSeek.Tests` 里（它是第一个用户），而 `deadline` 的用户面横跨工具执行、web 抓取、shell 与所有 `guard/*` 插件——塞进任何一个都是"借住"。**两个工程都判"超时"这件事本身不是重复**：`WatchdogTests` 判的是空闲间隔的语义（`pulse` / 未完成索取 / 处置），`TimeoutTests` 判的是共享算术（夹取 / 融合 / 分类）。

记录时间：2026-11-01（第 70 次刷新，§196 的 B3.6g）。相对第 69 次：**条数只动一个工程**——`Dsh.Tools.Tests` 161 → **178**（**+17**），其余 37 个工程**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`AgentLoop` **179 / 0**、`Session.Json` **171 / 0**、`Scope` **22 / 0**、`Schema` **71 / 0**、`Session` **312 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**、`Architecture` **32 / 0**、`Cordis` **55 / 0**、`Cmdline` **444 / 0**、`Cli` **70 / 0**、`Config` **95 / 0**、`Semver` **373 / 0**、`Persistence.Jsonl` **374 / 0**）；`5,278 ＋ 17 = 5,295`（＋5 跳过 = 5,300）。`dotnet build Dsh.slnx` **0 警告 0 错误（57 秒）**，重建后 `Dsh.Tools.Tests` **178 / 0**、`Dsh.Architecture.Tests` **32 / 0** 复核一次。

⚠️ **这一轮报数又换了一条路，而且是因为上一条走不通**：`run_tests_exe_196.py` 逐工程直接跑 exe（`cwd` 钉仓库根、单工程上限 **120 秒**、**不接管道**、超时按该 exe 自己的镜像名 `taskkill`）跑了 **9 分 06 秒 / 40 个 exe**，其中 **34 个给了汇总行（5,035 通过 / 5 跳过 / 0 失败）**，另外 6 行是：`TestSupport.LeaseHolder` 与 `TestSupport.ProfileInitRacer` 的 `NO-SUMMARY(exit=2)`（夹具 exe，无汇总行属正常）＋ **4 个 `TIMEOUT`**（`Boot.Host` / `Cordis` / `Llm` / `Loader`，都跑满 120 秒且输出停在 `Starting:`）。

**四个撞上限的工程换了判法：整份不行就跑逐类，把汇总行相加。** 这是**换路径重测**，不是"沿用基线"：
- `Dsh.Cordis.Tests` —— 单独跑 **68 秒 / 55 / exit=0**（整份在批量里 121 秒不出汇总行）。⚠️ 顺带更正一句旧印象：§192 记的"2.2 秒"不再成立，**这个工程现在就是要一分多钟**。
- `Dsh.Loader.Tests` —— 整份跑卡在 `Starting:`（`-parallel none` 也一样，150 秒）；**7 个类逐个跑全绿，相加 78**（5 / 9 / 8 / 16 / 9 / 17 / 14）。
- `Dsh.Llm.Tests` —— 整份跑卡住；**6 个类逐个跑全绿，相加 96**（20 / 17 / 18 / 3 / 17 / 21）。
- `Dsh.Boot.Host.Tests` —— 4 个类（4 / 9 / 4 / 4）绿，`BootTreeTests` **类级跑必然卡住**（100 秒无汇总行）但**逐方法跑全绿**：`BootsALeaf…` 1 ＋ `DisposesStartupAfterARequiredEntryFailure`（**6 行 `[InlineData]`**）6 ＋ `DisposesSuccessful…` 1 ＋ `KeepsSuccessful…` 1 ＋ `ResolvesBarePluginNames…` 1 = **10**，合计 **31**。那条理论的**头两遍都卡 61 秒，后两遍各 2 秒给 6 条**——是间歇，不是稳定失败。

**四条读法**（每一条都值得下次照做）：
1. **"整份挂住"与"每条都过"可以同时成立。** `Loader` 整份 150 秒不出一个字，7 个类加起来 2 秒跑完 78 条。所以"这个工程挂在家族里"**不构成"它的数字只能沿用"**——档位降一级（类 → 方法）多半就测得出来，代价只是把汇总行相加。
2. **`-parallel none` 不是万灵药。** 教训 18 说它是"挂住家族"的第一手，但这次 `Loader -parallel none` 照样卡 150 秒。它省掉的是**并发**那一层，省不掉"进程不退出"那一层。
3. **类级挂住要一直降到方法级。** `BootTreeTests` 整类 100 秒无输出，逐个方法 2 秒全绿——**降级的终点是"有汇总行的最小单位"**，不是"类和并行之间二选一"。
4. **`-list classes` / `-list methods` 必须先能跑通。** 两个都能在 60 秒内给出清单，说明**发现阶段是好的、坏在执行/退出**；如果连 `-list` 都挂，那就是另一类问题，不要往下按类拆。

⚠️ **两个报数脚本自己出过一次错，两类都得记**：① `report_196.py` 的英文汇总正则被 shell 写成了 `Total://s*(?P<total>//d+)`（`\s`／`\d` 被转义成 `//s`／`//d`）⇒ **34 行全报"无汇总行"而脚本 `exit=0`**。这正是教训 ⑦（heredoc 写正则）**第二次**发生，只是这次受害的是"直接跑 exe 的英文汇总"。处置：正则一律经 `Write`/`Edit` 落盘，**落盘后 `grep '//s\|//d'` 自查一次**。② 新加的 `compare_baseline_196.py` 第一件事就打「实测抓到几个工程 vs 基线表里有几个」——它当场抓出**合计行落后 17 条**（表里 `Dsh.Tools.Tests` 已是 178、合计还写着 5,278），也就是第 59 次那个"格子对、合计落后"的老坑**又一次**出现。⇒ 合计行**必须由逐行相加得出**，而这需要一个脚本，不是一双眼睛。

记录时间：2026-11-01（第 69 次刷新，§195 的 B3.6f 收口）。相对第 68 次那一版：**条数只动三个工程**——`Dsh.Tools.Tests` 153 → **161**、`Dsh.AgentLoop.Tests` 176 → **179**、`Dsh.Session.Json.Tests` 169 → **171**，其余 35 个工程**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`Loader` **78 / 0**、`Scope` **22 / 0**、`Schema` **71 / 0**、`Session` **312 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**、`Architecture` **32 / 0**、`Cordis` **55 / 0**、`Cmdline` **444 / 0**、`Cli` **70 / 0**、`Config` **95 / 0**、`Semver` **373 / 0**、`Persistence.Jsonl` **374 / 0**）；`5,270 ＋ 13 = 5,283`。

⚠️ **这一轮换了报数方式：逐工程直接跑 exe（不跑 `dotnet test`），且 `cwd` 钉在仓库根**。四个工程撞 45 秒上限（`AT-CAP`）：`AgentLoop`（46 秒无汇总行 ⇒ 手工连跑 **179 / 0.65–1.5 秒**，另加 15 个 `-class` 逐类合计 179）、`Loader`（46 秒 ⇒ 早前单跑 **78 / 202 ms**）、`Llm`（46 秒 ⇒ 沿用 96）、`Boot.Host`（46 秒 ⇒ 沿用 31）。

⚠️ **`Dsh.AgentLoop.Tests` 这一族有了第一个可复现的形态**（§195 教训⑤⑥）：同一个 exe、同一份二进制，**从 `bin/Debug/net11.0` 里跑停在 `Starting:`**（`-parallel none` 与默认 `collections` 都挂、`-parallel assemblies` 不挂），**从仓库根跑 179 / 0.65 秒**；而刚做完 `--no-incremental` 构建的第一跑有一半概率挂（`taskkill` ＋ `build-server shutdown` ＋ 构建 ＋ 立刻跑 ⇒ 第 1 跑挂、第 2 跑 1.09 秒）。⇒ 处置两条：**cwd 钉仓库根**、**基线连跑两遍**；根因仍未查明（同 §189 的处置）。

记录时间：2026-11-01（第 68 次刷新，§194 的 B3.6e 收口）。相对第 67 次那一版：**条数只动一个工程**——`Dsh.Tools.Tests` 97 → **153**（**+56**），其余 37 个工程**逐位一致**（`AppBoot` **401 / 0**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`Loader` **78 / 0**、`Scope` **22 / 0**、`Schema` **71 / 0**、`Session` **312 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**、`AgentLoop` **176 / 0**、`Architecture` **32 / 0**、`Cordis` **55 / 0**、`Cmdline` **444 / 0**、`Cli` **70 / 0**、`Config` **95 / 0**、`Semver` **373 / 0**、`Llm` **96 / 0**）；`5,209 ＋ 56 ＝ 5,265`。

⚠️ **这一轮那个家族四位同时撞上限，而其中三位单独重跑都拿回真值**：`Cordis`（批量 **91 秒无汇总行** ⇒ 单跑 **55 / 0.42 秒 / exit=0**）、`Scope`（**91 秒** ⇒ **22 / 0.24 秒**）、`Llm`（**91 秒** ⇒ **96 / 0.295 秒**）、`Boot.Host`（**90 秒** ⇒ 单跑 80 秒**仍无汇总行**）。⇒ **判据只能是"单独重跑对不对得上"**，与"它常不常挂"无关；`Llm` 是这一族里第一个从"连跑三次都不成"变成"0.3 秒全绿"的。

⚠️ **`Dsh.Architecture.Tests` 这一轮真红过一条，而且它红得对**：`UnionShapeTests.TheDiscriminatedSetsThatShouldBeUnionsAreUnions` 报"实测比钉住的多一个 `Dsh.Tools.PyTypes+TypeText`"——§194 落了第九个联合而**忘了改钉住的那份清单**。这正是这条护栏 2026-10-31 立它时想要的：**加一个联合必须是一次显式决定**。处置是把 `PyTypes+TypeText` 写进清单并补一行理由（3 支，多出的 `PrefixText` 是一元前缀套子），随后 **32 / 0**。

记录时间：2026-10-31（第 67 次刷新）。相对第 66 次：**条数只动一个工程**——`Dsh.Tools.Tests` 47→**64**（§193 的 TS 投影，**+17**）；其余 37 个工程**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`Loader` **78 / 0**、`Scope` **22 / 0**、`Schema` **71 / 0**、`Session` **312 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**、`AgentLoop` **176 / 0**、`Architecture` **30 / 0**、`Cordis` **55 / 0**、`Cmdline` **444 / 0**、`Cli` **70 / 0**、`Config` **95 / 0**、`Semver` **373 / 0**）；`5,157 ＋ 17 ＝ 5,174`。

⚠️ **四个工程撞上那个家族的两种形态，四行都有汇总行、两行是残缺的**：`Dsh.Boot.Host.Tests` **75 秒报 13**（同一批的第一遍 76 秒报 22）、`Dsh.Llm.Tests` **76 秒报 84**、`Dsh.Cli.Tests` **75 秒报 16**、`Dsh.Loader.Tests` **76 秒报 64**。**判据仍旧是「耗时该小于上限」，不是「有没有汇总行」**。

⚠️ **两处是直接跑 exe 拿回真值的**：`Dsh.Cli.Tests` **5 秒 / 70 / exit=0**、`Dsh.Loader.Tests` **1 秒 / 78 / exit=0`。**两处沿用基线**：`Dsh.Boot.Host.Tests` 31（exe 75 秒、无汇总行）与 `Dsh.Llm.Tests` 96（exe 101 / 60 / 56 秒三次全停在 `Starting:`——"连跑三次就好"在第 66 次已经不成立，这次是第四次）。沿用**有判据**：两个 csproj 与它们的传递依赖（`Dsh.Llm` / `Dsh.Boot.Host` / `Dsh.Boot.AppBoot`）**都不引用** `Dsh.Tools` 或 `Dsh.Cosmokit`。

⚠️ **同一批被追加了两遍**：日志里 10–17 号出现两次，两遍的 `Boot.Host` 是 22 / 13、`Cli` 是 70 / 16。处置：**按序号取最后一次**再逐位对撞——否则合计一次多出几百条，而"合计对不上"会指向错误的方向。**第 67 次之后的三次增量（前两次未单独报数，第 68 次即 §194 把它们一起并入）**：

① **引入参考 G `node-api-dotnet`** ⇒ `Dsh.Architecture.Tests` 30 → **32**（`BannedPrefixes` 6 → 8：G 的包名 `Microsoft.JavaScript.NodeApi` 与工程名 `NodeApi.*` 是两套前缀，且**都不带尾点**——写带点会漏掉最可能被误引用的那个精确包名）；

② **XID 谓词层**（`XidTables` 生成表 ＋ `XidProperties` 二分查找）⇒ `Dsh.Tools.Tests` 64 → **86**（`XidPropertiesTests` **22 条**：17 行码位对撞 ＋ 5 条结构判据）；
③ **`py-types.ts` 渲染层**（`PyTypes`：`camelCase` / `describe` / `pyScalar` / 显式栈 `renderType` / `renderToolsSdkPy`）⇒ `Dsh.Tools.Tests` 86 → **97**（`PyTypesTests` **11 条**；上游 53 个 `it` **尚未全部移植**，这是进行中的一部分）。

④ **`py-types.ts` 收口**（53 个上游 `it` 全部落地 ＋ `Nfkc` / `JsCase` 两张表的自有判据 ＋ 一条**补出来的**碰撞判据——变异 M18 第一轮绿着）⇒ `Dsh.Tools.Tests` 97 → **153**（**+56**）。

合计 **5,174 → 5,265**（＋5 跳过 = 5,270）。四条都是「加」，没有改动既有工程。

记录时间：2026-10-31（第 66 次刷新）。相对第 65 次：**条数只动一个工程**——`Dsh.Tools.Tests` 35→**47**（§192 的编译层，**+12**）；其余 37 个工程**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`Loader` **78 / 0**、`Scope` **22 / 0**、`Session` **312 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**、`Schema` **71 / 0**、`AgentLoop` **176 / 0**、`Architecture` **30 / 0**、`Cordis` **55 / 0**、`Cmdline` **444 / 0**、`Cli` **70 / 0**、`Config` **95 / 0**、`Semver` **373 / 0**）；`5,145 ＋ 12 ＝ 5,157`。
⚠️ **"被掐断但汇总行先写进文件"这一轮一次来了三个**：`Boot.Host` **101 秒报 6**（基线 31）、`Cordis` **101 秒报 54**（基线 55）、`Llm` **101 秒报 86**（基线 96）。分批脚本给每个工程 `timeout 100`（§189：脚本内 `timeout 900` 会把工具调用一起拖死），三条都写着"通过"。⇒ **判据只能是"耗时该小于上限"**（`101 > 100` 就是残缺），不是"有没有汇总行"。
⚠️ **`dotnet test` 的收尾会挂，直接跑 exe 不会**：`Dsh.Cordis.Tests` 直接跑 exe **2.2 秒 / 55 / exit=0**，同一份二进制被 `dotnet test` 跑时 100 秒只报 54。这是第 65 次那条判据的**更强版本**——不只是"被掐断"，而是"压根不会退出"。
⚠️ **`Dsh.Llm.Tests` 这一轮三次都挂住**（直接跑 exe 三次、每次 200 秒，都停在 `Starting:`）。第 65 次记的"串行不保证第一次就成、连跑两次是常规动作"要再补一格：**连跑三次也可能都不成**。它的 96 沿用基线，**有判据**：`test/Dsh.Llm.Tests/*.csproj` 不引 `Dsh.Tools` 也不引 `Dsh.Cosmokit`，§192 只在这两个工程里动手。
⚠️ **沙箱重试把 13–18 号那批追加了两遍**，而且**两遍的 Cordis 数不同**（4 秒 55 / 101 秒 54）⇒ 日志原样相加会多出 370 条。处置：按序号取最后一次去重，再拿本表逐位对撞（这次对撞当场发现合计多了一截）。

记录时间：2026-10-31（第 65 次刷新）。相对第 64 次：**条数只动一个工程**——`Dsh.Tools.Tests` 17→**35**（§191 的值校验半边，**+18**）；其余 37 个工程**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`Loader` **78 / 0**、`Scope` **22 / 0**、`Llm` **96 / 0**、`Session` **312 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**、`Schema` **71 / 0**、`AgentLoop` **176 / 0**、`Architecture` **30 / 0**、`Cordis` **55 / 0**）；`5,127 ＋ 18 ＝ 5,145`。
⚠️ **本轮抓到一条新判据："被 `timeout` 掐断但已经吐出汇总行"也算残缺汇总。** `Dsh.Cordis.Tests` 跑 **77 秒**、日志里有 `已通过! … 通过: 54`——而收集脚本的 `timeout 75` 明明已经返回 124，只是**汇总行先写进了文件**，脚本按"有汇总行就算数"把 54 收了进来（基线 55）。串行跑测试 exe 一次拿回 **55 / 40 秒 / exit=0**。⇒ **判据是"耗时该小于上限"，不是"有没有汇总行"**；这也是"同一族不出事的轮次也是随机的"的又一个面。
⚠️ **`Dsh.Llm.Tests` 又一次两面都挂**：批量报 **55**（75 秒被掐）；串行第一次 **150 秒挂住、无汇总行**，第二次 **96 / 0.5 秒 / exit=0**。§189 那句"先试串行"要再补一格：**串行不保证第一次就成**，同一个 exe 连跑两次是常规动作。
⚠️ **`Dsh.Boot.Host.Tests` 仍拿不到**：`dotnet test` 75 秒 TIMEOUT（被掐后才吐出残缺汇总），串行 exe 停在 `Starting:` 之前（150 秒）。**本片改动到不了它**：`test/Dsh.Boot.Host.Tests/*.csproj` 既不引 `Dsh.Tools` 也不引 `Dsh.Cosmokit`（§191 只在这两个工程里动手）⇒ 沿用基线 **31**，验收账写明"本轮未测"。

**第 64 次**：相对第 63 次：**条数只动一个工程**——`Dsh.Architecture.Tests` 27→**30**（§190 的 B3.7 联合形状护栏，**+3**）；其余 36 个已测工程**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`Loader` **78 / 0**、`Scope` **22 / 0**、`Llm` **96 / 0**、`Session` **312 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**、`Schema` **71 / 0**、`AgentLoop` **176 / 0**、`Cmdline` **444 / 0**）。合计 `5,124 ＋ 3 =` **5,127 通过 / 5 跳过（总计 5,132）**。`dotnet build Dsh.slnx` 0 警告 0 错误（1 分 19 秒）。
⚠️ **`Dsh.Boot.Host.Tests` 这一格本轮没拿到**：`dotnet test` 两次报 **20 / 11**（都带 `TestPipelineException`、进程不退出），`-parallel none` 直接跑 exe 停在 `Starting:` 之前。**做了 HEAD 对照**：把本轮四个文件回滚到 HEAD 再跑两次，同样挂（**6 / 22**）⇒ 与本次改动无关 ⇒ **沿用基线 31**，验收账里写明"本轮未测"。
⚠️ **`-parallel none` 是本轮新确认的处置手法**：`Dsh.Loader.Tests`（`dotnet test` 两次 74 / 76、进程不退出、报残缺汇总）与 `Dsh.Scope.Tests`（21 / 14）都在串行下**一次拿到基线**（78 / 22，`exit=0`），`Dsh.Llm.Tests` 也是 **96 / 0 / exit=0**。§189 记的"二分到用例没有信息量"那条可以往下挪一格：**先试串行，串行还挂才值得拿托管栈**。但串行不是万能的——`Boot.Host` 串行同样挂。
⚠️ **`timeout` 把自己掐了两次**：脚本内 `timeout 900` 会把我这一侧的工具调用拖过上限（跑到 `Loader` / `Llm` 那两段时 shell 直接 SIGTERM，日志 0 行）⇒ 改成「逐项目 ＋ `timeout 75` 硬上限 ＋ 只认汇总行」，先跑完能跑的，挂住的最后用 `-parallel none` 收。
⚠️ 两处独立验算：逐项相加 `5,096 ＋ 31（Boot.Host 基线）= 5,127`，与「基线合计 5,124 ＋ 3」**两条路走出同一个数**。

记录时间：2026-10-31（第 63 次刷新；**工具链升到 `net11.0` / C# 15 后的第一次全量**）。相对第 62 次：**新增一个测试工程** `Dsh.Tools.Tests`（**17 / 0**，§187 的 B3.6a）；其余 37 个工程**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`Loader` **78 / 0**、`Session` **312 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**、`Schema` **71 / 0**、`AgentLoop` **176 / 0**）。合计 `5,107 ＋ 17 =` **5,124 通过 / 5 跳过（总计 5,129）**。`dotnet build Dsh.slnx` 0 警告 0 错误（1 分 06 秒）。
⚠️ **这一轮那个挂住的家族三位，而且第一次出现"单跑也回不来"**：`Dsh.Boot.Host.Tests` 901 秒报 **4**（单跑 **31 / 1 秒**）、`Dsh.Loader.Tests` 901 秒报 **76**（单跑 **78 / 202 ms**）、`Dsh.Llm.Tests` 901 秒报 **70**（单跑 7 次尝试 57–92 条、`-parallel none` 四次里两次 96 两次挂）。日志原样相加是 **5,069**，补 `27 ＋ 2 ＋ 26 = 55` 才是 5,124。⚠️ **`Dsh.Llm.Tests` 这一格从第 63 次起"不是稳定绿"**（根因未查明，见 §189）：`96` 是能跑通那一次的数，别再当成"单跑就好"。
⚠️ 报数改成分区段（10–18 / 19–27 / 28–35 / 36–42 **追加**；前 9 个由 `run-tests-serially.sh` 跑完）：第一次整套跑到第 16 分钟被工具掐断，`testhost.exe` 成孤儿继续占着管道。**口径没变**，合计是人逐段相加再与表逐行对撞的。
⚠️ 第一次跑到 `Dsh.Boot.AppBoot.Tests` 红了两条（**397 / 2**），而实现一行没动 ⇒ 判据把"释放还在飞"赌在 `Task.Yield` 上，换成闸门后回到 **399 / 2 / 0 / 401**（§188）。
⚠️ 顺带一并说清 `lint` 的现状：`diff_register.py lint` 报 **5 处 NG**（`C119` / `C196` / `C198` / `C220` / `C256`），全部是既有 **gap** 条目没有 `test` 路径——不是本轮引入的，新增的 `C268`–`C270` 干净。

记录时间：2026-10-31（第 62 次刷新）。相对第 61 次：**条数只动一个工程**——`Dsh.AgentLoop.Tests` 163→**176**（§185 的 B3.4i 启动失败上报，**+13**）。其余 36 个工程与第 61 次**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`Loader` **78 / 0**、`Session` **312 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**、`Schema` **71 / 0**）。合计 `5,094 ＋ 13 =` **5107 通过 / 5 跳过（总计 5112）**。`dotnet build Dsh.slnx` 0 警告 0 错误（1 分 08 秒）。

⚠️ **这一轮 `Dsh.Llm.Tests` 又撞上挂住的家族**：跑满 **901 秒**、报 **92**（基线 96）、且写着 `失败: 0` ⇒ `taskkill` 后单跑 **96 / 186 ms**。日志原样相加是 **5,103**，补这 4 条才是 5,107——**只看合计不会报错，只有逐工程与基线表比条数才看得出来**。

记录时间：2026-10-30（第 61 次刷新）。相对第 60 次：**条数只动一个工程**——`Dsh.AgentLoop.Tests` 147→**163**（§184 的 B3.4h schemastery 面，**+16**）。其余 36 个工程与第 60 次**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`Loader` **78 / 0**、`Llm` **96 / 0**、`Session` **312 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**、`Schema` **71 / 0**）。合计 `5,078 ＋ 16 =` **5094 通过 / 5 跳过（总计 5099）**。`dotnet build Dsh.slnx` 0 警告 0 错误；串行跑 41 行只用了 **3 分 44 秒**（没有撞上挂住的家族），但逐位比对照做。

记录时间：2026-10-30（第 60 次刷新）。相对第 59 次：**条数只动一个工程**——`Dsh.AgentLoop.Tests` 92→**147**（§183 的 B3.4g 工厂外壳，**+55**）。其余 36 个工程与第 59 次**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`Loader` **78 / 0**、`Llm` **96 / 0**、`Session` **312 / 0**、`SystemPrompt` **103 / 0**、`Projection` **39 / 0**）。合计 `5,023 ＋ 55 =` **5078 通过 / 5 跳过（总计 5083）**。`dotnet build Dsh.slnx` 0 警告 0 错误（1 分 58 秒）。

⚠️ **这一轮日志原样相加是 5,062，差 16 条，两处都单独重跑了**：`Dsh.AtomicWrite.Tests` 批量里 **失败 1 条**（`AdmitsOneContenderAtATimeWhenSeveralTakeOverTheSameExitedHolder`，`Access to the path … is denied`）＋ 通过 31 ⇒ 单跑 **32 / 2 / 0（34）**；`Dsh.Llm.Tests` 批量报 **81** ⇒ 单跑 **96 / 0（96）**。前者是**并发抢锁**的判据（它判的正是"同一时刻只放一个接手者"），批量里有别的 testhost 在跑就会撞——**这一族又多一个成员，而且是"真的红"而不是"少条数"**。

记录时间：2026-10-30（第 58 次刷新）。相对第 57 次：**条数只动一个工程**——`Dsh.AgentLoop.Tests` 66→**78**（§181 的 B3.4f 第一片，**+12**）。其余 36 个工程与第 57 次**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`Loader` **78 / 0**、`Llm` **96 / 0**、`Session` **312 / 0**、`SystemPrompt` **103 / 0**）。合计 `4997 ＋ 12 =` **5009 通过 / 5 跳过（总计 5014）**。

⚠️ **这一轮那个挂住的家族又闹了一次，而且是"批量跑 901 秒 ＋ 报了汇总行 ＋ 写着 `失败: 0`"**：`Dsh.Session.Projection.Tests` 在串行里报 **34**（基线 **39**、耗时 **901 秒**，被 `timeout 900` 掐在半截）。先 `taskkill //F //IM testhost.exe` 再单独重跑得 **39 / 0 / 39（330 ms）**。所以日志原样相加是 **5004**，补上这 5 条才是 **5009**——**这就是"逐工程与基线表比条数"存在的理由**：光看合计 5,009 这个数字本身不会报错。

`dotnet build Dsh.slnx` 0 警告 0 错误（**1 分 48 秒**）之后分四批跑（1–10 / 11–20 / 21–30 / 31–41），**41 行**＝ 37 个测试工程 ＋ 4 个 `Dsh.TestSupport*` 夹具 exe（`NO-SUMMARY`）。比对脚本对着上一版表逐工程比条数，报「实测工程数 37 / 基线工程数 37，**唯一差异 `Dsh.AgentLoop.Tests` 66→78**，基线里有而实测没有：空」。

跳过仍是 **5**（`AtomicWrite` 2 ＋ `AppBoot` 2 ＋ `HomePaths` 1，全部环境相关）。

`dotnet build Dsh.slnx` 0 警告 0 错误（**1 分 54 秒**）之后分四批跑（1–14 / 15–28 / 29–35 / 36–41），**41 行**＝ 37 个测试工程 ＋ 4 个 `Dsh.TestSupport*` 夹具 exe（`NO-SUMMARY`）。比对脚本对着上一版表逐工程比条数，报「实测工程数 37 / 基线工程数 37，**唯一差异 `Dsh.AgentLoop.Tests` 61→66**，基线里有而实测没有：空」。

记录时间：2026-10-30（第 56 次刷新）。相对第 55 次：**条数只动一个工程**——`Dsh.AgentLoop.Tests` 38→**61**（§179 的 B3.4d，**+23**）。其余 36 个工程与第 55 次**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`Loader` **78 / 0**、`Scope` **22 / 0**、`Schema` **71 / 0**、`Llm` **96 / 0**、`Session` **312 / 0**）。合计 `4969 ＋ 23 =` **4992 通过 / 5 跳过（总计 4997）**。

**这一轮没有撞上那个挂住的家族**：37 个工程全部给了汇总行、耗时可解释（最长 `Dsh.Boot.AppBoot.Tests` 8 秒），`Dsh.Llm.Tests` 96 / `Dsh.Session.Tests` 312 / `Dsh.Loader.Tests` 78 / `Dsh.Boot.Host.Tests` 31 / `Dsh.Boot.Cmdline.Tests` 26 全部与表一致。跳过仍是 **5**（`AtomicWrite` 2 ＋ `AppBoot` 2 ＋ `HomePaths` 1，全部环境相关）。

`dotnet build Dsh.slnx` 0 警告 0 错误（**1 分 52 秒**）之后分四批跑（1–14 / 15–28 / 29–35 / 36–41），**41 行**＝ 37 个测试工程 ＋ 4 个 `Dsh.TestSupport*` 夹具 exe（`NO-SUMMARY`）。比对脚本对着上一版表逐工程比条数，报「实测工程数 37 / 基线工程数 37，**唯一差异 `Dsh.AgentLoop.Tests` 38→61**，基线里有而实测没有：空」。

记录时间：2026-10-30（第 55 次刷新）。相对第 54 次：**条数只动一个工程**——`Dsh.SystemPrompt.Tests` 82→**103**（§178 的 B3.4c，**+21**）。其余 36 个工程与第 54 次**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`Loader` **78 / 0**、`Scope` **22 / 0**、`Schema` **71 / 0**、`Llm` **96 / 0**）。合计 `4948 ＋ 21 =` **4969 通过 / 5 跳过（总计 4974）**。

⚠️ 这一轮那个挂住的家族闹了**三次**，两次是我自己的操作造出来的假数：`Dsh.Llm.Tests` 在批量里跑满 901 秒报 **90**、`timeout 300` 单跑报 **86**、再跑一次才是 **96**（三次都带 `[FATAL ERROR] Xunit.Sdk.TestPipelineException`）。⚠️ 更值得记的是**日志里出现了同一批工程的第二遍**（两次运行的耗时字段不同：一次 `Llm` 6 秒 96 条，一次 901 秒 90 条），于是"日志原样相加"这一格这一轮**不能用**——做法改成逐工程取汇总行、对不上的那一位单独重跑，再拿本表逐行相加对撞（4,948 ＋ 21 = 4,969，两侧一致）。

`dotnet build Dsh.slnx` 0 警告 0 错误（**1 分 09 秒**）之后分四批跑（1–14 / 15–28 / 29–35 / 36–41），**41 行**＝ 37 个测试工程 ＋ 4 个 `Dsh.TestSupport*` 夹具 exe（`NO-SUMMARY`）。比对脚本对着上一版表逐工程比条数，报「实测工程数 37 / 基线工程数 37，**唯一差异 `Dsh.SystemPrompt.Tests` 82→103**，基线里有而实测没有：空」。

记录时间：2026-10-30（第 54 次刷新）。相对第 53 次：**条数只动一个工程**——`Dsh.SystemPrompt.Tests` 22→**82**（§177 的 B3.4b 服务本体，**+60**）。其余 36 个工程与第 53 次**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**、`Loader` **78 / 0**、`Scope` **22 / 0**、`Schema` **71 / 0**）。合计 `4888 ＋ 60 =` **4948 通过 / 5 跳过（总计 4953）**。

⚠️ 这一轮那个挂住的家族闹了两位，**都是"跑满 901 秒 + 报了汇总行 + 写着 `失败: 0`"**：串行里 `Dsh.Boot.Host.Tests` 报 **17**（基线 **31**）、`Dsh.Llm.Tests` 报 **70**（基线 **96**），两个都被 `timeout 900` 杀掉在半截。单独重跑分别得 **31 / 0 / 31** 与 **96 / 0 / 96**（`Dsh.Llm.Tests` 第一次单独重跑还报 `Total: 94` 并抛 `Xunit.Sdk.TestPipelineException`（`exit=124`），先 `taskkill //F //IM testhost.exe` 再跑一次才得 **96 / 232 ms**）。因此**串行脚本自己算的 `通过合计` 不能直接用**：日志原样相加是 **4908**，逐工程与基线比出这两处残缺后补 **+14 ＋26** 才是 **4948**。

`dotnet build Dsh.slnx` 0 警告 0 错误（**1 分 17 秒**）之后分三批跑（1–14 / 15–28 / 29–41），**41 行**＝ 37 个测试工程 ＋ 4 个 `Dsh.TestSupport*` 夹具 exe（`NO-SUMMARY`）。比对脚本对着上一版表逐工程比条数，报「实测工程数 37 / 基线工程数 37，**唯一差异 `Dsh.SystemPrompt.Tests` 22→82**，基线里有而实测没有：空」。

**（第 53 次的报数细节）** `dotnet build Dsh.slnx` 0 警告 0 错误（**1 分 30 秒**）之后按区间分批跑（1–10 / 11–20 / 21–30 / 31–41），**41 行**＝ 37 个测试工程 ＋ 4 个 `Dsh.TestSupport*` 夹具 exe（`NO-SUMMARY`）。比对脚本对着上一版表逐工程比条数，报「**不一致 0 处**、新增 `Dsh.SystemPrompt.Tests` 22 通过 / 0 跳过」。⚠️ 那一次的批次划分是从 `for p in test/*/*.csproj` 的**实测名单**里切的，跑完又拿实测名单与 `test/*/*.csproj` 做了差集（0 处）——§173 那次「批次区间从 23 起，`Dsh.Scope.Tests` 22 条整块漏跑」的教训还在表里。

**这一轮那个挂住的家族又闹了一位，而且只少一条**：`dotnet build Dsh.slnx` 0 警告 0 错误（1 分 38 秒）之后按区间分批跑（1–10 / 10–11 / 12–21 / 23–31 / 32–40），**`Dsh.Loader.Tests` 跑了 901 秒、报 77**（基线 **78**，单独重跑 **78 / 279 ms**）。⚠️ 它**打了汇总行、写着 `失败: 0`**，与"某个用例被删了"长得一模一样——这一族的第二个"只少一条"成员（第一个是 §171 的 `Dsh.Scope.Tests` 21/22）。⚠️ `timeout 900` 杀了 `dotnet` 但**杀不掉 `testhost.exe`**：那次是 `taskkill /F /IM testhost.exe` 之后脚本才继续往下走（顺手记：`Dsh.Scope.Tests` 因为批次区间从 23 起被整块跳过，是**事后补跑**的 22 / 0——**分批的代价是"某一段整块漏跑"，而漏掉的那一段不会自己报错**，逐工程与表比对才是唯一闸门）。

记录时间：2026-10-30（第 51 次刷新）。相对第 50 次：**新增一个测试工程** `Dsh.AgentLoop.Tests`（**18 条**，§173 的 B3.2）＋ `Dsh.Session.Json.Tests` 163→**169**（§173 读侧 6 条）。其余 34 个工程与第 50 次**逐位一致**（`AppBoot` **399 / 2**、`HomePaths` **25 / 1**、`AtomicWrite` **32 / 2**——跳过仍是 **5**，全部环境相关）。合计 `4822 ＋ 18 ＋ 6 =` **4846 通过 / 5 跳过（总计 4851）**。

**这一轮也没有撞上那个挂住的家族**，40 行全部给了汇总行（36 个测试工程 ＋ 4 个 `Dsh.TestSupport*` 夹具 exe 报 `NO-SUMMARY`）；`dotnet build Dsh.slnx` 0 警告 0 错误（2 分 15 秒）。⚠️ 记录方式换了一次：一次跑完 40 个工程会超过工具的前台超时，而那条命令链被 SIGTERM 打断时 `run-tests-serially.sh` 的循环会一起死掉（实测：日志 0 行、只有第一个工程的半截输出）。于是加了 `porting/scripts/run-tests-range.sh`（区间分批、**追加**不 truncate），1–10 / 11–20 / 21–30 / 31–40 四批跑完再逐位相加——**分批不改变口径**（每批仍只认各工程自己的汇总行），但**合计是人相加的，不是脚本算的**，所以这一格以后要按"四批逐位相加"复核。
记录时间：2026-10-29（第 50 次刷新）。相对第 49 次：**条数只动一个工程**——`Dsh.Session.Projection.Tests` 38→**39**（§172 的 B3.1i2：generator effect 那 1 条）。⚠️ **但 `通过` 反而少了 2**：本轮 3 条**符号链接相关**的用例跳了（`Dsh.Boot.AppBoot.Tests` 2 ＋ `Dsh.HomePaths.Tests` 1，第 49 次它们都真跑），于是 `4824 ＋ 1 − 3 = 4822`、`跳过 2 ＋ 3 = 5`、总计 `4826 ＋ 1 = 4827`。跳过**全部是环境相关**的，不是新加的 `Assert.Skip`。

**这一轮没有撞上那个挂住的家族**，39 行全部给了汇总行（35 个测试工程 ＋ 4 个 `Dsh.TestSupport*` 夹具 exe 报 `NO-SUMMARY`）；`dotnet build Dsh.slnx` 0 警告 0 错误（22.6 秒），串行脚本自己算出的 `通过合计: 4822 / 跳过合计: 5 / 失败合计: 0` 与本表逐行相加**逐位一致**。最长的一个工程 12 秒。⚠️ 顺带记一条：`Dsh.Boot.AppBoot.Tests` 那格的 387 是**从 §168 起就没刷新**的老数（387 ＋ §168 的 14 = 401），本轮按它自己的汇总行改成 **399 / 2**——**表里"最常被引用"和"最容易过期"的都是这一类格子**。

记录时间：2026-10-29（第 49 次刷新）。相对第 48 次：**条数只动一个工程**——`Dsh.Session.Projection.Tests` 31→**38**（§171 的 B3.1j：读阶梯 6 条上游用例 ＋ 1 条自有），其余 34 个工程与第 48 次**逐位一致**（`AppBoot` **401 / 0 跳过**、`HomePaths` **26 / 0 跳过**、`AtomicWrite` **32 / 2 跳过**，跳过仍是 2 且全来自 `AtomicWrite`）。合计 4817 ＋ 7 = **4824 通过 / 2 跳过（总计 4826）**。

**这一轮那个挂住的家族又闹了两位，其中一位是新的、而且只少一条**：`dotnet build Dsh.slnx` 0 警告 0 错误（80.9 秒）之后 `test/*/*.csproj` **39 行**逐工程串行（35 个测试工程 ＋ 4 个 `Dsh.TestSupport*` 夹具 exe 报 `NO-SUMMARY`）。串行汇总打出来 `通过合计: 4810`，两个工程**跑满 901 秒**：`Dsh.Llm.Tests` 报 **83**（基线 **96**，单独重跑 96 / 270 ms）、**`Dsh.Scope.Tests` 报 21**（基线 **22**，单独重跑 22 / 157 ms）。4810 ＋ 13 ＋ 1 = **4824**。⚠️ **`Dsh.Scope.Tests` 是这一族的新成员，而且是最阴的那种：只少一条**（`Dsh.Llm.Tests` 少 13 条还会有人起疑，少 1 条与"某个用例被删了"长得一模一样）。⚠️ 两位都**打了汇总行、都写着 `失败: 0`** ⇒ 只看失败数会直接放过去；唯一的闸门仍是"逐工程与基线比条数"。

记录时间：2026-10-29（第 48 次刷新）。相对第 47 次：**新增一个测试工程** `Dsh.Session.Projection.Tests`（**31 条**，§170 的 B3.1i），其余 34 个工程条数与第 47 次**逐位一致**（`AppBoot` **401 / 0 跳过**、`HomePaths` **26 / 0 跳过**、`AtomicWrite` **32 / 2 跳过**，跳过仍是 2、全部来自 `AtomicWrite`）。合计 4786 ＋ 31 = **4817 通过 / 2 跳过（总计 4819）**。

**这一轮撞了两件事，两件都值得记**：

1. **架构护栏真的抓到了本片**（`Dsh.Architecture.Tests` 报 **2 失败**，其余 25 绿）：`TheGuardSeesExactlyTheSourceProjects` 说"护栏看不见 `Dsh.Session.Projection`（漏了 `ProjectReference`？）"，`OnlyTheAllowedSourceAssembliesUseReflection` 报 `FileNotFoundException: Dsh.Session.Projection.dll`（没有引用 ⇒ 不进输出目录）。补一行 `ProjectReference` 后 **27 条全绿**。**这就是 §169 想要的牙齿**：新加一个 `src` 工程忘了更新护栏，不会静默空扫描，而是当场红。
2. **`Dsh.Llm.Tests` 又跑满 901 秒、报 79（基线 96）** —— 那个挂住的家族仍在（`C145`），单独重跑 **96 / 219 ms**。所以本轮合计是 **4798（串行原样）− 79 ＋ 96 ＋ 2**（两条被护栏拦下的用例补引用后通过）= **4817**。

**顺带修掉一个与上游无关、但会毒化每次基线的东西**：测试进程的 stdout/stderr **接管道**时偶发不退出——同一个投影测试二进制，`out=$(exe … | grep …)` 这种跑法 **30 次里 2 次**没有汇总行、进程挂住；改成 `> file 2>&1` 之后连跑 **60 次**一次也没有。加 `-longRunning 5 -diagnostics` 抓到的是一条**正常**用例被报"已跑 9/14/…/55 秒"（两次捕获到的用例不同），而它单独跑 20 次都在 0.4 秒内 ⇒ 症状是"测试都跑完了、进程不退出"。`run-tests-serially.sh` 与 `mutate_session_projection.py` 都已改成**文件重定向**。第 47 次那两条"901 秒残缺汇总"与本轮 `Llm` 这一次，症状与这条同形；**根因仍未查明**，但 `Dsh.Cli.Tests` 这次给出了**真实的 70**（历史上串行里只报 9），这是改法有效的第一个证据。

记录时间：2026-10-29（第 47 次刷新）。相对第 46 次：**新增一个测试工程** `Dsh.Architecture.Tests`（27 条，§169 的 B4.24 架构护栏 `T007` ＋ `T008`），其余 33 个工程条数与第 46 次**逐位一致**（`AppBoot` **401 / 0 跳过**、`HomePaths` **26 / 0 跳过** —— 那三条链接用例这一轮都真跑起来了；**跳过仍是 2，全部来自 `AtomicWrite`**（符号链接创建权限与 Windows 上判不了「进程真退出」的探针），与第 46 次同形）。合计 4759 ＋ 27 = **4786 通过 / 2 跳过（总计 4788）**。

**这一轮又是完整重跑，也又一次撞上那个家族**：`dotnet build Dsh.slnx` 0 警告 0 错误（55.7 秒）之后 `test/*/*.csproj` 38 行逐工程串行（34 个测试工程 ＋ 4 个 `Dsh.TestSupport*` 夹具 exe 报 `NO-SUMMARY`）。串行汇总打出来 `通过合计: 4711`，两个工程**跑满 901 秒**：`Dsh.Cli.Tests` 报 **9**（基线 **70**，单独重跑 70 / 4.744 s）、`Dsh.Llm.Tests` 报 **82**（基线 **96**，单独重跑 96 / 0.600 s）。4711 ＋ 61 ＋ 14 = **4786**。

⚠️ **`Dsh.Cli.Tests` 是这一族的新成员，而且是"忙等"不是"死等"**：`Get-Process` 显示 `CPU 605s / 墙钟约 600s`（单核 100%），不是阻塞在某个等待上。它没有任何失败、条数只是偏少——**只看 `失败: 0` 会直接放过去**，闸门只能是逐工程比条数。另一个新症状：`timeout 900` 杀掉 `dotnet test` 之后 **`out=$(…)` 还会挂住**，因为那个 `.Tests.exe` 孤儿仍持有管道；kill 子进程 ≠ kill 脚本。

记录时间：2026-10-29（第 46 次刷新）。相对第 45 次：**条数只动一个工程**——`Dsh.Boot.AppBoot.Tests` 385→**387 通过**（§168：`startup-diagnostics` 后半 `reportStartupFailure` 本体 **14 条**：13 条 `[Fact]` ＋ 1 条禁并行的 `[Fact]`），跳过 2→**0**；`Dsh.HomePaths.Tests` 25/1→**26/0**。**后一处与那一半的 2→0 都是「环境相关的跳过」，不是条数变了**：那三条链接用例（`AppBoot` 2 ＋ `HomePaths` 1）本轮**真的建成了链接**并跑过，于是 `通过` 各多 2/1、`跳过` 各少 2/1——AppBoot 的**总计仍是 401**（387 ＋ 14），HomePaths 的**总计仍是 26**。其余 31 个工程与第 45 次**逐位一致**。合计 4734 ＋ 14（新用例）＋ 2（两条跳过的链接用例跑过）＝ **4759 通过 / 2 跳过（总计 4761）**。

**这一轮同一个家族闹了三位，还是第一次**：`Dsh.Boot.Cmdline.Tests` 串行里**跑到 900 秒超时**（`TIMEOUT`，连汇总行都没有），单独重跑 **26 / 233 ms**；`Dsh.Loader.Tests` 串行里报 **63**（基线 78），单独重跑 **78 / 291 ms**；`Dsh.Session.Tests` 串行里报 **289**（基线 312），单独重跑 **312 / 277 ms**。三个都是「**无失败、条数偏少**」，只看 `失败: 0` 会直接放过去。而**名单仍然不是闸门**：这一轮 `Dsh.Llm.Tests` 反而正常给了 96。脚本自己的 `通过合计` 打出来是 **4695**，加回这三处（＋15 ＋23 ＋26）才是 **4759**。

构建：`dotnet build Dsh.slnx --no-incremental` **0 警告 0 错误**（4 分 08 秒）。变异：`porting/scripts/mutate_reporting.py` **19 条 19/19 全红**，还原后 AppBoot 仍 **401 / 0**。
记录时间：2026-10-28（第 45 次刷新）。相对第 44 次：**只动一个工程**的条数——
`Dsh.Boot.AppBoot.Tests` 377→**385**（§167：`util.inspect` 子集 **8 个方法 / 8 次执行**），跳过仍是 **2**，
其余 32 个工程与第 44 次**逐位一致**，合计 4734 ＋ 8 = **4742**。
这一次是**完整重跑**（`dotnet build Dsh.slnx --no-incremental` 0 警告 0 错误之后，
`test/*/*.csproj` 33 个测试工程逐工程串行；4 个 `Dsh.TestSupport*` 夹具 exe 报 `NO-SUMMARY`，那是正常的）。
**这一轮把前三次「拼接」的欠账清了**：第 43/44 次都是"只单独重跑那个工程、其余沿用第 42 次"，
本轮逐工程重跑后 32 个工程与第 44 次**逐位一致**，拼接是成立的。
⚠️ 又撞上那一族：`Dsh.Llm.Tests` 批量跑报 **87**，单独重跑 **96 / 195 ms**（与第 44 次一致）
⇒ 累计行 `通过合计: 4733` ＋ 9 = **4742**。**这一格永远按单独重跑记。**
`Dsh.Session.Tests`（312 / 5 秒）与 `Dsh.Boot.Cmdline.Tests`（26）这一轮都正常，
"单独重跑对不对得上"这条闸门这次只用到一次。

记录时间：2026-10-28（第 44 次刷新）。相对第 43 次：**只动一个工程**的条数——
`Dsh.Boot.AppBoot.Tests` 374→**379**（§166：生成器 **5 个方法 / 5 次执行**），跳过仍是 **2**，
其余 32 个工程与第 43 次逐位一致，合计 4729 ＋ 5 = **4734**。
这一次同样只**单独重跑那一个工程**（`Dsh.Boot.AppBoot.Tests.exe -parallel none`：
`Total: 379, Errors: 0, Failed: 0, Skipped: 2`），其余 32 个沿用第 42 次的完整重跑——
本片只新增一个文件 ＋ 一个测试文件，没碰别的工程的可执行路径。**下次全量重跑要核对这两格拼接。**

记录时间：2026-10-28（第 43 次刷新）。相对第 42 次：**只动一个工程**的条数——
`Dsh.Boot.AppBoot.Tests` 354→**374**（§165：收集器 `walk` ＋ `indexTargets` **16 个方法 / 18 次执行**），
跳过仍是 **2**，其余 32 个工程与第 42 次**逐位一致**，合计 4711 ＋ 18 = **4729**。
这一轮实测的是**那个工程单独跑**（`Dsh.Boot.AppBoot.Tests.exe -parallel none`：
`Total: 374, Errors: 0, Failed: 0, Skipped: 2`），其余 32 个工程沿用第 42 次的**完整重跑**——
本片只往一个工程里加判据，没碰别的工程的代码路径（`Plugin.Carrier` 是 `init` 属性、默认 `None`，
`Group.Define()` / `EntryFileTree.Define(…)` 各设一个值），所以没有重跑全仓。
⚠️ 下次完整重跑时要把这一格当「待核对」：拼接出来的合计只在「没碰别的工程」成立时才等价。

记录时间：2026-10-28（第 42 次刷新）。相对第 41 次：**只动一个工程**的条数——
`Dsh.Boot.AppBoot.Tests` 323→**354**（§164：include 展开器 **14 个方法 / 31 次执行**），跳过仍是 **2**，
其余 32 个工程与第 41 次**逐位一致**，合计 4680 ＋ 31 = **4711**。这一次是**完整重跑**
（`Dsh.slnx --no-incremental` 之后 37 个工程逐位串行），不是拼接。

记录时间：2026-10-28（第 41 次刷新）。相对第 40 次：**只动一个工程**的条数——
`Dsh.Boot.AppBoot.Tests` 303→**323**（§163：文档拼装 20 条），跳过仍是 **2**，其余 32 个工程与第 40 次**逐位一致**，
合计 4660 ＋ 20 = **4680**。

⚠️ 这一轮差点被**自己的临时脚本**坑掉 7 条：为了省时间写的 `for d in test/*/` 循环用
`ls "$d"bin/Debug/net10.0/*.Tests.exe` 找被测程序，而 `Dsh.TestSupport.SessionSnapshot` 的 exe 叫
`Dsh.TestSupport.SessionSnapshot.exe`（**没有 `.Tests` 后缀**）⇒ 它整份被跳过，合计少了 7（4685 → 4678）。
基线文件头那句「glob 必须用 `test/*/*.csproj`」讲的是**枚举工程**，这里是同一个错的第二种形态：
**枚举产物**时也得按 csproj 走，或者至少把"没找到 exe"当成错误而不是 `continue`。
判据：`SKIPPROJ` 那几行里，只有三个是**真的**没有测试的夹具（`Dsh.TestSupport` / `LeaseHolder` /
`ProfileInitRacer` / `SessionFormatFixtures` 里那几个），另一个有 7 条。

记录时间：2026-10-28（第 40 次刷新）。相对第 39 次：**只动一个工程**的条数——
`Dsh.Boot.AppBoot.Tests` 236→**303**（§162：JSON Schema 投影 **67 次执行**：`JsonMap` 8 ＋
`JsonSchemaMatch` 14 ＋ `SchemaProjector` 45），跳过仍是 **2**，其余 32 个工程与第 39 次**逐位一致**，
合计 4593 ＋ 67 = **4660**。

⚠️ 这一轮又闹了那个家族，而且是**换了成员**：`Dsh.Boot.Host.Tests` 在串行里跑满 **900 秒**、
报「10 通过 / 303 ms」（真实 **31**）。**单独重跑两次也挂住**——`dotnet test` 一次、直接跑
`Dsh.Boot.Host.Tests.exe` 一次，都停在 `Starting:` 不动；换成 `./Dsh.Boot.Host.Tests.exe -parallel none`
**0.475 秒**跑完（`Total: 31, Failed: 0`）。所以这一次的机制是**并行执行**，不是用例内容：
判据是「同一份二进制，`-parallel none` 与默认并发给出两个结果」。
这条改写了家族的处理办法——**先试 `-parallel none`**，比"换一种 dotnet 调用形态"更直接
（前面几轮的形态切换只是碰巧绕开了并发）。

不加这 21 条，串行汇总会得出 **4639**（= 4660 − 21）；这个差值与第 39 次那两个
（`Boot.Cmdline` 少 25、`Llm` 少 10）是同一个错误的三种面孔。

记录时间：2026-10-28（第 39 次刷新）。相对第 38 次：**只动一个工程**的条数——
`Dsh.Boot.AppBoot.Tests` 211→**236**（§161：正则可移植性 **27 次执行**，上游零用例）。

⚠️ **这一轮的 `跳过` 从 2 变成 5，不是新增用例造成的**，别去 `PatternPortabilityTests`
里找：三个工程的**链接类判据**（`AtomicWrite` 2、`AppBoot` 2、`HomePaths` 1）
在建不出链接时走 `Assert.Skip`。它们**上一次没跳**，于是 `AppBoot` 的 `通过` 只涨了
**25**（27 条新用例 − 2 条转跳过）、`HomePaths` 跌了 1，合计 4569 ＋ 25 − 1 = **4593**。
**`跳过` 这一列是环境相关的**，逐位比对时要连它一起对，否则会得出"少了两条"的错结论。

这一轮**又**闹了那个家族，而且是两个：`Dsh.Boot.Cmdline.Tests` 跑满 **900 秒**报 **1**
（真实 26）、`Dsh.Llm.Tests` 同样 900 秒报 **86**（真实 96），单独重跑都是几百毫秒全绿。
加上这两个的差额（＋25 ＋10）之后才得到上面的 4593。

记录时间：2026-10-27（第 38 次刷新）。相对第 37 次：**只动一个工程**——
`Dsh.Cli.Tests` 55→**70**（§160：`runProfile` 本体 **15 次执行**），跳过总数仍是 **2**，
其余 32 个工程与第 37 次**逐位一致**，合计 4554 ＋ 15 = **4569**。

这一轮**没有**闹那个家族：37 个目录逐个给了汇总行或"非测试工程"的 `exit=0`，
最长的一个是 `Dsh.Boot.AppBoot.Tests` 11 秒。⚠️ 顺带记一条读法：脚本的"工程数"是 **37**，
而基线写 **33**——差的那 4 个是 `Dsh.TestSupport*` 里没有测试的夹具 exe（三份 `NO-SUMMARY(exit=0)`
＋ 一份有 7 条）。**报数时两个数都要对得上自己的口径**，别拿 37 去比 33。

记录时间：2026-10-27（第 37 次刷新）。相对第 36 次：**新增一个工程**——
`Dsh.LaunchEnvironment.Tests`（§159，**18** 条），其余 32 个工程的条数与第 36 次**逐位一致**，
合计 4536 ＋ 18 = **4554**。

⚠️ 这一轮闹的是 `Dsh.Llm.Tests`：串行里跑了 **901 秒**、报「**95** 通过 / 自报 **176 ms**」——
真实 **96**。单独重跑两次都是 96（189 / 190 ms）。**这次只少 1 条**，比前几轮少十几条更像噪声，
但它仍然是同一个家族的症状：几百秒 vs 毫秒级的自报耗时。
⚠️ 另一条操作教训：变异脚本跑完之后我用了一句打错的构建命令（多写了一个 `Server=0`），
命令没生效，`--no-build` 于是跑的是**最后一条变异留下的二进制**，看到"17 条里 1 条红"。
**变异之后不重建就跑，读到的可能不是你以为的那份代码**（与 §5 那条"增量编译吃掉变异"同族）。

记录时间：2026-10-27（第 36 次刷新）。相对第 35 次：**只动一个工程**——
`Dsh.Http.Proxy.Tests` 86→**96**（§158：`DefaultProxyTests` 5 条 ＋ `ProcessProxyInstallTests` 5 条），
跳过总数仍是 **2**，其余 31 个工程条数与第 35 次**逐位一致**，合计 4526 ＋ 10 = **4536**。

⚠️ 这一轮**又是那个家族**，而且症状比前几轮更完整：`Dsh.Boot.Host.Tests` 在串行里跑了
**453 秒**、给出一行「**15** 通过、284 ms」——真实是 **31**。看着像"无失败、通过"，只是少了 16 条，
**自报的持续时间（284 ms）也跟着残缺**。掐掉那个 `.Tests.exe` 之后脚本才往下走（`timeout` 杀不掉它：
孙进程仍握着 stdout，命令替换会一直等管道关闭）。处理照旧：单独重跑该工程 **3 次全是 31**
（356 / 361 / 362 ms），其余 31 个工程条数与第 35 次逐位一致。**"15 通过、失败 0"这种行是最危险的一种**：
它有两个数字看起来都对（0 失败、条数不为零），只有跟基线比才露。

⚠️ 同时记一条操作口径：串行日志里出现「耗时几百秒 ＋ 自报几十/几百毫秒」的组合时，
不要等 `timeout 900` 自己收工——它收不掉，脚本会卡在命令替换上。直接 `Stop-Process` 那个
`<Name>.Tests` 进程，日志里会补上一行残缺汇总，然后**单独重跑**并与基线比条数。

记录时间：2026-10-27（第 35 次刷新）。相对第 34 次：**只动一个工程**——
`Dsh.Cli.Tests` 41→**55**（§157：`ComposeProfile` 8 条 ＋ `AppReadyLatch` 6 条），
跳过总数仍是 **2**，其余 31 个工程条数与第 34 次**逐位一致**，合计 4512 ＋ 14 = **4526**。

⚠️ 这一轮是**完整重跑**（32 个测试工程逐工程串行，3 分 00 秒），32 个工程都给出了汇总行，
4 个 `NO-SUMMARY` 仍是那四个非测试工程。「主机不退出」那个家族这一轮一个都没闹
（`Llm` 96 / `Session` 312 / `Loader` 78 / `Boot.Cmdline` 26 / `Boot.Host` 31 都给了全数）——
**"这一轮没闹"依旧不是下一轮的通行证**，闸门仍然是逐工程比条数。

记录时间：2026-10-27（第 34 次刷新）。相对第 33 次：**多一个工程、动一个工程**——
新增 `Dsh.Boot.Host.Tests` **31** 条（§156：上游 `describe('boot')` 26 次执行对上 21 次，
另补 10 条自有 = 31），`Dsh.Loader.Tests` 76→**78**（同片的投影同一性 ＋ 服务表摘除），
跳过总数仍是 **2**，其余 30 个工程条数与第 33 次**逐位一致**，合计 4479 ＋ 31 ＋ 2 = **4512**。

⚠️ 这一轮是**完整重跑**（32 个测试工程逐工程串行），32 个工程都给出了汇总行（没有
`BROKEN`/`NO-SUMMARY`），4 个 `NO-SUMMARY` 仍是那四个非测试工程。

⚠️ **`Dsh.Boot.Host.Tests` 是「主机不退出」那个家族的新成员**（§156）：整套连跑 **15 次里 4 次**
测试主机不再退出（被外层 `timeout` 掐掉，自报"持续时间"几百毫秒），把本工程的测试类串行化后
降到 **12 次里 1 次**，把新用例临时跳过仍然是 12 次里 1 次，任意单条用例单跑 8 次一次不挂。
查它要一份进程 dump，本轮没做 ⇒ **别把它当成"已修"**；它的条数若对不上（少于 31），
先单独重跑这个工程。同族的 `DisposableList` / `LoggerService` 并发增删已经修掉了（两处都是生产代码），
但那条偶发中止**没修好**。

记录时间：2026-10-27（第 33 次刷新）。相对第 32 次：**动两个工程**——
`Dsh.Http.Proxy.Tests` 62→**86**（§155：`PolicyWebProxy` 15 次执行 ＋ `ChildEnvironment` 9 条）、
`Dsh.Cordis.Tests` 54→**55**（同片的 `ProcessRequest.Environment` 删除语义，一条真进程判据），
跳过总数仍是 **2**，其余 29 个工程条数与第 32 次**逐位一致**，合计 4454 ＋ 25 = **4479**。

⚠️ 这一轮是**完整重跑**（31 个测试工程逐工程串行，3 分 16 秒）。「批量跑残缺汇总」那个家族
这一轮一个都没闹（`Llm` 96、`Session` 312、`Loader` 76、`Boot.Cmdline` 26 都给了全数）。
**"这一轮没闹"依旧不是下一轮的通行证**——闸门仍然是逐工程比条数。

记录时间：2026-10-27（第 32 次刷新）。相对第 31 次：**只多一个工程**——
新增 `Dsh.Http.Proxy.Tests` **62** 条（§154 的出站代理策略），其余 30 个工程条数与第 31 次
**逐位一致**，跳过总数仍是 **2**，合计 4392 ＋ 62 = **4454**。

⚠️ 这一轮是**完整重跑**（31 个测试工程逐工程串行，3 分 29 秒）。上一轮闹过的
`Dsh.Boot.Cmdline.Tests` 这一轮给了全数 **26 / 192 ms**；`Llm` 96、`Session` 312、`Loader` 76
也都正常。**"这一轮没闹"依旧不是下一轮的通行证**——闸门仍然是逐工程比条数。

记录时间：2026-10-27（第 31 次刷新）。相对第 30 次：**只动一个工程**——
`Dsh.Boot.AppBoot.Tests` 193→**211**（§153 的根 include：6 条形状 ＋ 2 条 `[Theory]` 的 7 行
＋ 5 条真装配 ＝ 18 次执行），跳过总数仍是 **2**，其余 29 个工程条数与第 30 次**逐位一致**。

⚠️ 这一轮是**完整重跑**（30 个工程逐工程串行）。**新出现一个挂住的**：`Dsh.Boot.Cmdline.Tests`
在串行里跑满 **901 秒**（脚本的 `timeout 900` 到点，没有汇总行），而单独重跑 **26 通过 / 4 秒**，
连跑三遍都是 **26 / 4 秒**。它不在 `Llm` / `Session` / `Loader` 那三个的老名单里——**家族多了一个成员，
而"名单"本身不是判据**。合计行里的 4392 = 逐工程 4366 ＋ 这一个的 26；`Dsh.Boot.AppBoot.Tests` 那 10 秒
与 211 条对得上，所以这一轮不需要再单独重跑任何工程。

记录时间：2026-10-27（第 30 次刷新）。相对第 29 次：**动两个工程**——
`Dsh.Boot.AppBoot.Tests` 164→**193**（§152 的启动审计：上游 20 次执行 ＋ 9 条自有）、
`Dsh.Loader.Tests` 72→**76**（同片的接缝转发 4 条真树判据），跳过总数仍是 **2**，
其余 28 个工程条数与第 29 次**逐位一致**。

⚠️ 这一轮是**完整重跑**（30 个工程逐工程串行，3 分 48 秒），「批量跑残缺汇总」那个家族
这一轮一个都没闹：`Dsh.Llm.Tests` 96、`Dsh.Session.Tests` 312、`Dsh.Loader.Tests` 76 都给了全数。
**"这一轮没闹"依旧不能当下一轮的通行证。**

记录时间：2026-10-27（第 29 次刷新）。相对第 28 次：**只动一个工程**——
`Dsh.Boot.AppBoot.Tests` 125→**164**（§151 的兼容性准入层：上游 `compatibility-preflight.spec.ts`
28 次执行对上 12 次，另补 24 次自有执行，合计 39），跳过总数仍是 **2**，其余 29 个工程条数与
第 28 次**逐位一致**。

⚠️ **`Dsh.Llm.Tests` 这一轮又闹了一次**：批量跑报 **78 / 158 秒**（自报 188 ms），
单独重跑 **96 / 217 毫秒**，合计行用的是 **96**。同族的 `Dsh.Session.Tests`（312）与
`Dsh.Loader.Tests`（72）这一轮都给了全数——**"上一轮没出事"依旧不能当下一轮的通行证**。

记录时间：2026-10-27（第 28 次刷新）。相对第 27 次：**动两个工程**——
`Dsh.Boot.AppBoot.Tests` 107→**125**（§150 的 `installFailLoud` 15 次执行 ＋ 链接目标解析 2 条，
另加**那条一直跳过的链接投影用例真的跑起来了**：108→125 是 +17）、
`Dsh.HomePaths.Tests` 25→**26**（同样是那条符号链接用例不再跳过）。跳过总数 4→**2**
（只剩 `Dsh.AtomicWrite.Tests` 的两条权限位用例），其余 28 个工程条数与第 27 次逐位一致。

⚠️ **本机的符号链接能力变了**：第 27 次为止 `Directory.CreateSymbolicLink` 一直是静默空操作
（`HomePaths` 与 `AppBoot` 各有一条 `Assert.Skip`），这一轮它**真的建成了链接**。于是两条一直
自跳的判据第一次真的执行——其中 `RemovesOnlyLinksThatPointIntoTheLinkProjectionTree` **当场红了**，
暴露出一条从 §146 活到 §150 的缺陷（`PointsInto` 用 `Path.Join` 求绝对目标，见 `C197`）。
修好之后两条都绿，其中那条纯路径逻辑另补了两条**不需要文件系统**的判据（`ResolveLinkTarget`），
所以它以后在任何机器上都判得动。**这是"跳过的判据不算判据"最贵的一次账单。**

⚠️ **`Dsh.Llm.Tests` 这一轮批量跑又闹了，而且这次两次都是它**：第一次报 **85 / 874 秒**、
第二次（杀掉挂住的进程后）报 **84 / 106 秒**，自报持续时间分别是 199 ms / 185 ms。
单独重跑 **96 / 5 秒**，与基线逐位一致。合计行里的 4302 用的是 **96**（4290 − 84 ＋ 96）。
「哪一轮闹、闹几个」依旧是随机的；这一轮两个批次都闹了同一个工程，说明**同一个工程可以连着闹**。

记录时间：2026-10-27（第 27 次刷新）。相对第 26 次：**只动一个工程**——`Dsh.Boot.AppBoot.Tests`
92→**107** 通过（§149 的 `ProfileContext` 五层叠放，15 次执行），跳过仍是 1，其余 29 个工程条数与
第 26 次**逐位一致**（`Dsh.Llm.Tests` 96、`Dsh.Loader.Tests` 72、`Dsh.Session.Tests` 312 三个都命中，
「批量跑残缺汇总」这一轮没闹）。**第 27 次是完整重跑**：`bash porting/scripts/run-tests-serially.sh`
串行跑完 34 个 `test/*/*.csproj`（30 个测试工程 ＋ 4 个 `NO-SUMMARY` 的非测试工程），脚本自己给的
`通过合计 4283 / 跳过合计 4 / 失败合计 0` 与逐工程相加一致。
⚠️ **这一轮的 `92` 差点被当成「92 总计」**：那一格是「92 通过 ＋ 1 跳过」，按「92 总计」加 15 会
算出 108 总数却报成 107。**逐位比条数之前先确认每一列是什么**——这个文件已经被读错两次了
（另一次是第 25 次漏刷新合计行）。

记录时间：2026-10-27（第 26 次刷新）。相对第 25 次：**只动一个工程**——`Dsh.Cli.Tests` 15→**41**
（§148 的 B4.13：`profile-boot` 不碰 cordis 运行时的那五件，26 条新增），其余 29 个工程条数与
第 25 次**逐位一致**。**第 26 次是完整重跑**：`bash porting/scripts/run-tests-serially.sh` 串行跑完
30 个测试工程（另 4 个 `NO-SUMMARY` 的非测试工程不计条数），合计行本身给出的
`通过合计 4268 / 跳过合计 4 / 失败合计 0` 与逐工程相加一致。⚠️ 这一轮「批量跑残缺汇总」那个家族
**没闹**（`Llm` 96、`Loader` 72、`Session` 312 都命中），但口径不变：条数是逐工程对表对的，
不是看合计签的字。

⚠️ **顺手更正第 25 次漏掉的那个数字**：上面那一行「合计」在 B4.12 落地后没有刷新（写着
`4231 通过 / 4 跳过 / 0 失败（总计 4235）`），而 `Boot.AppBoot` 那一格已经改成 92 ＋ 1 跳过。
按逐工程相加，第 25 次的合计应当是 **4242 通过 / 4 跳过（总计 4246）**——与 `05-roadmap.md` §147
结尾那句「4,246 总计（4,242 通过 / 4 跳过）」一致。**表里的合计行是这个文件里最常被引用的一个数**，
它过期一次，下游所有引用都会跟着错一次。

记录时间：2026-10-26（第 25 次刷新）。相对第 24 次：**只动一个工程**——`Boot.AppBoot` 81→92（§147 的包表层：7 个方法 / 11 次执行）。**第 25 次是一次完整重跑**：30 个测试工程全部 `--no-build` 逐工程串行跑过，`已通过!` 行相加 **4214**、`失败!` 行 0 条、`跳过` 合计 4；其中**两个工程报了残缺汇总**（同一家族，这一轮同时闹两个）：`Dsh.Llm.Tests` 报 **91 / 903 秒**、`Dsh.Session.Tests` 报 **289 / 904 秒**（自报持续时间分别 195 ms / 221 ms）。各自单独重跑 → `Llm` **96 / 11 秒**、`Session` **312 / 251 ms**。**4214 + 5 + 23 = 4242 通过**，加 4 条跳过 = **4,246 总计**。除这两个以外每个工程的条数都与第 24 次逐位一致。

记录时间：2026-10-26（第 24 次刷新）。相对第 23 次：**只动一个工程**——`Dsh.Boot.AppBoot.Tests` 66→**82**（81 通过 / 1 跳过，§146 的 profile 装载层 16 次执行），其余 29 个工程条数与第 23 次**逐位一致**。完整重跑：33 个 `test/*/*.csproj` 减去 3 个非测试工程＝30 个，全部 `--no-build` 逐工程串行跑过。
**「批量跑残缺汇总」这次换了个人**：`Dsh.Loader.Tests` 报 **71 / 904 秒**（自报「持续时间 160 ms」），单独重跑 **72 / 11 秒**；而第 23 次闹过的 `Dsh.Session.Tests` 这次给了全数 **312 / 11 秒**。脚本自己的 `通过合计` 是 **4230**，加上那一个工程差的 1 条才是 4231。三个成员（`Llm` / `Session` / `Loader`）到现在为止**没有一轮是三个一起闹**，也没有一轮能预测谁闹 —— 闸门只能是逐工程比条数。

记录时间：2026-10-26（第 23 次刷新）。相对第 22 次：**只动一个工程**——`Dsh.Boot.AppBoot.Tests` 59→**66**（§145 的 `setProfileVersionExemption` 写侧 7 条），其余 29 个工程条数与第 22 次**逐位一致**。完整重跑：33 个 `test/*/*.csproj` 减去 3 个非测试工程＝30 个，全部 `--no-build` 逐工程串行跑过。
**「批量跑残缺汇总」这次只来了一位，而且换了一个**：`Dsh.Session.Tests` 批量跑给 **289**（**904 秒**，自报「持续时间 239 ms」），单独重跑 **312 / 11 秒**；而第 22 次闹过的 `Dsh.Llm.Tests`（96 / 11 秒）与 `Dsh.Loader.Tests`（72 / 11 秒）这次都正常给了全数。**所以"上一轮没出事"不能当下一轮的通行证**——闸门仍只能是逐工程比条数：脚本自己的 `通过合计` 打出来是 **4193**，比基线少 **23**，差额全部来自那一个工程。

记录时间：2026-10-26（第 22 次刷新）。相对第 21 次：**新增一个测试工程** `Dsh.AtomicWrite.Tests`（**32 通过 / 2 跳过 / 34 总计**，§144 的 `@deepseek-ai/dsh-atomic-write`），其余 29 个工程条数与第 21 次**逐位一致**。完整重跑：`test/*/*.csproj` 共 33 个，减去 3 个非测试工程＝30 个，全部 `--no-build` 逐工程串行跑过。
**这一轮「批量跑残缺汇总」家族多了一个成员，而且症状扩展了**：`Dsh.Llm.Tests` 批量跑给 **76**（905 秒），`Dsh.Loader.Tests` 批量跑给 **70**（681 秒——而且要等我手动 `taskkill` 掉那个 `Dsh.Loader.Tests.exe` 之后它才吐汇总行），两个单独重跑都是 96 / 72、**各 9 秒**。到目前为止这个家族的成员是 `Llm` / `Session` / `Loader`，共同症状是「无失败 ＋ 条数偏少 ＋ 耗时几百秒 ＋ 自报持续时间十几毫秒」，**只看 `失败: 0` 一定会放过去**。所以闸门只有一个：**每个工程的条数与上一张表逐位比，不等就单独重跑那一个**。
⚠️ `Dsh.Loader.Tests` 那次顺手验证了第 21 次记的那条：`timeout 900` 到点只杀 `dotnet`，`.Tests.exe` 孙进程仍握着 `out=$(...)` 的管道。手动 `taskkill /F /PID <那个 .Tests.exe>` 之后汇总行立刻出现——所以 681 秒是「我掐掉它的时刻」，不是它自己算出来的。

记录时间：2026-10-26（第 21 次刷新）。相对第 20 次：**没有新增工程**，`Dsh.Boot.AppBoot.Tests` 24→**59**（§143 兼容性判定 35 条），`Dsh.Config.Tests` 94→**95**（`JsonConfig.Dump(null)`，`C184`），其余 27 个工程条数与第 20 次**逐位一致**。**这一轮把那个「残缺汇总」家族的两条通道都撞上了，两条都必须单独重跑才对得上**：`Dsh.Llm.Tests` 批量跑给 **93**（基线与单独重跑都是 **96**，耗时 **907 秒**）；`Dsh.Session.Tests` 批量跑给 **289**（基线与单独重跑都是 **312**，耗时 **932 秒**，自报「持续时间 234 ms」——残缺汇总连持续时间一起残缺）。两次都是「无失败、条数偏少」，只看 `失败: 0` 会直接放过去。**下一次别再用「总数对不对」当唯一闸门**：`Dsh.Llm.Tests` 与 `Dsh.Session.Tests` 的条数要和上表**逐位**比，不等就单独重跑。

⚠️ 顺带记一条真踩到的坑：`timeout 900 dotnet test ...` **杀不掉挂住的测试进程**。xunit v3 的测试工程本身就是可执行文件（`Dsh.Session.Tests.exe`），`dotnet` 被 SIGTERM 之后孙进程仍然握着 stdout 管道，于是 `out=$(...)` 的命令替换**永远等不完**——外面看到的是「脚本卡死」，里面早就没有 `dotnet` 了。这次 `Dsh.Session.Tests` 自己撑到 932 秒才吐汇总，正好躲过；下次要么用 `--logger trx` 落盘异步收结果，要么在 `timeout` 之外**显式 `taskkill` 那个 `.Tests.exe`**。

记录时间：2026-10-26（第 20 次刷新）。相对第 19 次：**新增一个测试工程** `Dsh.Semver.Tests`（**373** 条，§142 的 B4.7 SemVer 子集），其余 28 个工程条数与第 19 次**逐位一致**。**第 20 次是完整重跑**：`test/*/*.csproj` 共 30 个，减去 3 个非测试工程（`Dsh.TestSupport` / `.SessionFormatFixtures` / `.LeaseHolder`）＝ 29 个，全部 `--no-build` 逐工程串行跑过；`已通过!` 行逐行相加 **4141**、`^失败!` 行 **0** 条、`已跳过:` 相加 **1**、`总计:` 相加 **4142**。这次 `Dsh.Llm.Tests` 与 `Dsh.Session.Tests` 都正常（96 / 312），没有复现前面几次的挂死。`dotnet build Dsh.slnx` 0 警告 0 错误。

记录时间：2026-10-26（第 19 次刷新）。相对第 18 次：**新增一个测试工程** `Dsh.Boot.AppBoot.Tests`（24 条，§141 的 B4.6 profile 文件层），`Dsh.Config.Tests` 89→**94**（`JsonConfig` 5 条，§141 的 `C180`），其余 26 个工程条数与第 18 次**逐位一致**。**第 19 次是一次完整重跑**：28 个测试工程（`test/*/*.csproj` 共 30 个，减去 3 个非测试工程）全部 `--no-build` 逐工程串行跑过，`已通过!` 行逐行相加 **3768**、`^失败!` 行 **0** 条、`已跳过:` 相加 **1**、`总计:` 相加 **3769**。这次给每个工程加了 **150 秒 `timeout`**，`Dsh.Session.Tests` 表现正常（312 通过 / 237 ms，没有出现 §140 那次的挂死）。`dotnet build Dsh.slnx` 0 警告 0 错误。

记录时间：2026-10-26（第 18 次刷新）。相对第 17 次：**只动一个工程**——`Dsh.Config.Tests` 81→**89**（§140 的 `B4.5a`：`C179` 收口，7 条 `EntryPatcher` ＋ 1 条 `PatchDocument` 端到端），其余 26 个工程条数与第 17 次**逐位一致**。**第 18 次是"批量 + 单独重跑"两段拼出来的**（与第 7/8 次同口径）：`Dsh.Session.Tests` 在批量串行里**又挂住**——前 24 个工程跑完后，它卡了 **10 分钟**没有汇总行，掐掉后单独跑 **312 通过 / 255 ms**（§130 同族；这次连 `Dsh.Llm.Tests` 都正常报了 96，所以挂的是这一个）。前 24 个工程 `已通过!` 逐行相加 **3271**（96 221 54 231 26 15 444 89 54 51 25 96 72 71 22 54 69 58 60 483 423 163 374 20），加单独重跑的 `Session` 312 ＋ `SessionSnapshot` 7 ＋ `TestSupport.Tests` 149 = **3739**；`^失败!` 行 **0** 条、`已跳过:` 相加 **1**、`总计:` 相加 **3740**。`dotnet build Dsh.slnx` 0 警告 0 错误。

⚠️ 中途一次**自己造的假数字**（留作标本）：批量跑的输出是分两次读回来的，第二次的工具返回值里写着 `chars=0-3004`——这是**输出的字符数**，我把它当成了"前 24 个工程的合计"，于是算出 3004+312+7+149=3472，与 3739 差 267，白查了一轮。合计只能从 `已通过!` 行逐行相加得来：不能靠眼睛估（同族：§134 的"条数 26 vs 32"），尤其不能把**工具输出的字符数**当成和。

记录时间：2026-10-26（第 17 次刷新）。相对第 16 次：**只动一个工程**——`Dsh.Config.Tests` 67→**81**（§139 的 B4.5 `app-boot` 补丁文件层：`PatchDocument` 上游 8 次执行 ＋ 6 条自有），其余 26 个工程条数与第 16 次**逐位一致**。**第 17 次是一次完整重跑**：27 个工程全部 `--no-build` 逐工程串行跑过，`已通过!` 行相加 **3731**、`^失败!` 行 **0** 条、`已跳过:` 相加 **1**、`总计:` 相加 **3732**（`Dsh.Llm.Tests` 本次批量跑报 **96**，没有出现残缺汇总——第 16 次那次挂 37 分钟是偶发，见头注）。`dotnet build Dsh.slnx` 0 警告 0 错误。

⚠️ 同时**更正第 14 次的一句口径**：`05-roadmap.md` §136 结尾写成"26 个测试工程 / 3,694 通过 / 1 跳过"，多算了一条——3,694 是**总计**，通过是 **3,693**。本文件第 14 次的合计行是对的（"3693 通过 / 1 跳过（总计 3694）"），错的是那处转述。

记录时间：2026-10-26（第 14 次刷新）。相对第 13 次：**新增一个测试工程** `Dsh.HomePaths.Tests`（26 条，§136 的 B4.2 `packages/util/home-paths`），其余 25 个工程条数与第 13 次**逐位一致**。**第 14 次是一次完整重跑**：26 个工程全部 `--no-build` 逐工程串行跑过，`已通过!` 行相加 **3693**、`^失败!` 行 **0** 条、`已跳过:` 相加 **1**、`总计:` 相加 **3694**（`Dsh.Llm.Tests` 本次批量跑就报 **96**，没有出现残缺汇总）。`dotnet build Dsh.slnx` 0 警告 0 错误。

⚠️ 唯一的 1 条跳过：`ResolvesAnAliasedAncestorToItsTarget`（`WatchPathTests`）。本机没有 `SeCreateSymbolicLinkPrivilege`，`Directory.CreateSymbolicLink` **不抛异常但什么也没创建**，用例先 `Directory.Exists` 确认链接真的存在，不成立就 `Assert.Skip` 并附原因。这不是"没写判据"，是**这条判据在本机无法成立**；有链接权限的机器上它会真跑。相应地 §136 的变异 M9（把 `ResolveLinkTarget` 换成"不解析"）在本机**故意报绿**——脚本里写明理由，不当成"变异没引起红灯"。

记录时间：2026-10-26（第 13 次刷新）。相对第 12 次：**新增一个测试工程** `Dsh.Boot.Cmdline.Tests`（26 条，§135 的 B4.1b `packages/boot/cmdline`），其余 24 个工程条数与第 12 次**逐位一致**。**第 13 次是一次完整重跑**：25 个工程全部 `--no-build` 逐工程串行跑过，`已通过!` 行相加 **3668**、`^失败!` 行 **0** 条、`已跳过:` 相加 **0**（`Dsh.Llm.Tests` 本次批量跑就报 **96**，没有出现残缺汇总）。`dotnet build Dsh.slnx` 0 警告 0 错误。

⚠️ 本次重跑前踩到一个会伪造结论的坑：变异脚本用 `shutil.copy2` 还原源码会**保留旧 mtime**，`.cs` 比 `bin/` 产物还旧 → MSBuild 跳过编译 → "还原后仍红"。凡是用脚本改源码的地方，还原后必须 `os.utime` 或 `touch`。

记录时间：2026-10-26（第 12 次刷新）。相对第 11 次：**新增一个测试工程** `Dsh.Cmdline.Tests`（444 条，§134 的 B4.1a 启动器参数解析），其余 23 个工程条数与第 11 次逐位一致（`Session` 312 / `Ai` 231 / `Json` 163 / `Catalog` 54 / `Jsonl` 374 / `Llm` 96 …）。**第 12 次是一次完整重跑**：24 个工程全部 `--no-build` 逐工程串行跑过，`已通过!` 行相加 **3642**、`失败!` 行 **0** 条、`已跳过:` 相加 **0**（`Dsh.Llm.Tests` 本次单独跑报 **96**，没有出现残缺汇总）。`dotnet build Dsh.slnx` 0 警告 0 错误。

记录时间：2026-10-26（第 11 次刷新）。相对第 10 次：**只动一个工程**——`Session` 308→312（§133 的 `C115` 三处深拷贝：replay envelope / tool schema / stream records / `ContentBlock` 守清单）。**第 11 次也是一次完整重跑**：23 个工程全部 `--no-build` 逐工程串行跑过，`已通过!` 行相加 **3198**、`失败!` 行 0 条；除 `Session` 外每个工程的条数都与本文件第 10 次记录逐位一致（`Ai` 231 / `Json` 163 / `Catalog` 54 / `Jsonl` 374 / `Llm` 96 等），所以不需要单独重跑任何工程。

记录时间：2026-10-26（第 10 次刷新）。相对第 9 次：`Ai` 227→231（`ContextSummaryTests` 4 条）、
`Session` 307→308（`sections` 脱钩 1 条）、`Json` 149→163（`form` 面 14 条）、`Catalog` 53→54。
**第 10 次是一次完整重跑**：23 个工程全部 `--no-build` 串行跑过（合计 **3189**）；随后 `Dsh.Ai` 又加了
`ContextSummaries.Bound` 与 `DetachSource` 的 sections 脱钩（+4 与 +1），重建后单独复跑
`Ai` 231 / `Session` 308 / `Json` 163 / `Catalog` 54 / `Jsonl` 374 五项全绿，**3189 + 5 = 3194**。

记录时间：2026-10-26（第 9 次刷新）。相对第 8 次：**只动一个工程**——`Catalog` 49→53
（§131 两条差集用例 + 两条 tripwire），其余 22 个工程未重跑（本次改动只有
`SessionFormatCatalogAssembly` 的两个位置实参变命名实参并交换，消费者只有
`Catalog.Tests` 与 `Persistence.Jsonl.Tests`，两者都实测过：**53 / 374 全绿**，
`SessionSnapshot` 7 条也实测全绿）。**合计是"第 8 次实测总数 + 本次实测增量"**，
不是又一次全仓重跑——口径与第 7/8 次一致（那两次也是"批量 + 单独重跑"拼接）。

记录时间：2026-10-26（第 8 次刷新）。相对第 7 次：`Jsonl` 373→374（§130 跨进程 e2e），
并新增非测试工程 `Dsh.TestSupport.LeaseHolder`（不进条数）。第 7 次（2026-10-25）相对第 6 次：
`Dsh.Session` 302→307（§129）、`Cordis` 52→54（§123/§128）、`Catalog` 45→49（§117–§120）、
`Jsonl` 372→373（§122）、`SessionSnapshot` 6→7（§128）。

**第 8 次的实测过程**（留证，因为合计是"批量 + 单独重跑"两段拼出来的）：
批量串行跑完 20 个工程合计 **2692**（其中 `Llm` 报 81）；`Dsh.Session.Tests` 挂到超时被掐；
单独重跑这三个 → `Session` 307 + `SessionSnapshot` 7 + `TestSupport.Tests` 149 = **463**，
`Llm` 单独跑 **96**（+15）。**2692 + 15 + 463 = 3170**。
