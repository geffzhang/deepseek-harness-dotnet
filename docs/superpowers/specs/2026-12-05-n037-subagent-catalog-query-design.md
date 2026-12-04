# N037 Subagent Catalog 查询设计

## 状态

设计方案已分节获用户批准，本文待用户审阅。本文只定义 direct-child catalog 与 recursive
descendant 查询，不代表 N037 或完整上游 `SubagentRuntime` 方法表已完成。

## 背景与行为基线

行为源为 `deepseek-harness` commit
`687f282e8625c6b8d11ff58211a90524be2e4317`，目标为 .NET 11.0，验收标准是可观察行为与锁定
上游一致。

当前 [SubagentCatalog.cs](../../../src/Dsh.AgentLoop/SubagentCatalog.cs) 只负责写入 external
child 的 `subagent/catalog` v2 membership；仓库尚无该事件的运行时 projection，也没有
`SessionQuery` 的 live-preferred observation runtime。[Dsh.SessionQuery.csproj](../../../src/Dsh.SessionQuery/Dsh.SessionQuery.csproj)
目前只承载纯过滤判定。`SessionStore` 只保存 live Session；冷读取必须使用
`SessionPersistence` 的只读句柄，并通过 `SessionProjectionRegistry` 恢复 projection。

锁定上游的主要依据：

- `packages/subagent/subagent/src/catalog.ts`：catalog v0/v1/v2 事件 schema、fork 前缀排除与
  有序 projection。
- `packages/subagent/subagent/src/list-children.ts`：`listChildren` 与
  `listDescendants` 的读取、遍历、取消及诊断语义。
- `packages/subagent/subagent/src/index.ts`：公开服务入口与 API 契约。
- `packages/subagent/subagent/tests/list-children.spec.ts`：历史/cold Session、fork、event order、
  external leaf、cycle、branch error 与取消判据。

## 目标

- 增加 `ListChildrenAsync`：读取一个 parent 自有的 durable direct-child catalog，保留事件顺序，
  不读取或恢复每个 child。
- 增加 `ListDescendantsAsync`：按 parent catalog 递归、稳定先序遍历；保留 parent、depth、
  activity、hasChildren 或明确诊断。
- 目录读取 live-first；Session 不在内存时可以从 persistence 冷读并恢复所需 projection。
- 不通过枚举所有 Sessions、创建 Agent、恢复 Agent 或启动 provider 来发现子代理。
- 保持 `N016` SDK handler gap、`N036` 本地 `failureAt` 和 `N037` external lifecycle gap 各自独立。

## 非目标与范围拆分

- 本切片只实现目录查询：不实现 `sendMessage`、`prompt` 等消息投递 API、provider 的外部消息通道、
  搜索/corpus/tracing 或完整 SessionQuery API。
- 不更改 external provider registration、activation、interrupt、drain 或现有 `ISubagentRuntime`
  行为。
- 消息投递是另一组有独立授权与 admission 语义的 API，应另立设计与实施计划。
- 本切片不改变 ACP、N008 或 SDK wire contract。

## 架构与服务边界

### 只读 Session observation

在 `Dsh.SessionQuery` 增加仅服务于 point observation 的能力，不移植整个上游查询包：

1. 先查 `SessionStore`；若 Session live，读取该 Session 的注册 projection snapshot。
2. 若不在内存中，使用 `SessionPersistence.OpenAsync(..., SessionAccess.Read)` 读取完整连续事件，
   由已注册 projection 单元从日志起点恢复所需视图；不创建或挂载 `Session`/`Agent`。
3. 读取过程中若发现 Session 已转为 live，live Session 优先。
4. 冷读句柄在所有成功和失败路径释放；取消传入 open/read。读取失败必须显式传播；不能把缺少
   persistence、projection 或数据损坏伪装成空目录。

该能力不提供 `ListSessions`、事件搜索、corpus、tracing 或通用查询规划。冷目录从连续日志恢复，
本片不引入跨调用 cache。

### Catalog projection 与查询接口

- 在 `Dsh.AgentLoop` 增加 `subagentCatalog` projection：只折叠 parent 自身事件
  （忽略 `seq < InheritedEventCount` 的 fork 前缀），按事件顺序保留版本 0/1/2 的成员。
- 新增独立 `ISubagentCatalogQuery` 服务，提供 `ListChildrenAsync` 与
  `ListDescendantsAsync`。不向现有 `ISubagentProviderRuntime` 添加必需成员，避免破坏已有实现者。
- 新增强类型 catalog 和 descendant result：catalog mode 为 `one-shot`、`continuable`、
  `external` 或 `unknown`；递归行区分 child 与 diagnostic。字段对应上游 `id`、`createdAt`、
  `parentId`、`depth`、`activity`、`hasChildren`、`reason`。
- Catalog query 使用已恢复的 projection，不自行重新解释 Session event 或另建第二份 membership
  状态。若查询服务或 projection 未挂载，显式失败。

## 可观察行为

### `ListChildrenAsync`

- 返回 parent catalog 的 direct children，严格保持事件顺序，不排序、不去重、不扫描 child Session。
- 版本 0 接受 `one-shot`/`continuable`；版本 1 另接受 `unknown`；版本 2 接受 `external`。
- 不返回 fork 继承前缀中的 membership；只返回该 parent 自己追加的 catalog 事实。
- 对历史 Session 可冷读；不要求存在 live Agent 或 child descriptor。
- 调用取消与根 Session 读取失败均显式失败；缺少 query/projection service 不返回空数组。

### `ListDescendantsAsync`

- 从 root catalog 开始稳定先序遍历，兄弟节点保持 parent catalog event order；每个 SessionId 最多
  访问一次，避免重复 membership 与 cycle。
- 每个 child 行包含 direct `parentId`、从 root 开始的边数 `depth`、是否 live (`running`/`inactive`)
  及 catalog 是否有 direct children (`hasChildren`)。
- `external` 是叶子，不尝试读取不存在的 external child Session。
- `one-shot` 与已知模式一样可以继续遍历其 catalog；`unknown` 输出 `unsupported` diagnostic，
  但仍可尝试读取其 catalog 以到达更深层节点。
- 非 root 分支的 Session 读取损坏映射为 `corrupt`，读取不可用映射为 `unavailable`；仅终止该分支，
  后续 sibling 继续。Root 读取失败、query/projection 配置缺失和 caller cancellation 使整个调用失败。
- 只读取可达 catalog；不会枚举无关 Session。不可达或不存在于 catalogs 的 Session 不进入结果。
- 每次 observation 在继续下一个分支前释放；任何异常和取消路径也必须释放资源。

## 错误与并发

- 数据损坏不能成为空成功结果。冷读底层 persistence 异常保留原始失败；catalog projection schema
  错误映射为可识别的损坏错误。
- 子分支诊断只捕获可归为该 child catalog 读取失败的错误；依赖缺失、projection 缺失及取消不得
  降级成 branch diagnostic。
- 一次遍历使用每次 observation 返回的完整一致 projection snapshot；各 child catalog 按需读取，
  不承诺跨多个 Session 的同一时间点全局快照。
- 不因查询而取得 Agent 生命周期所有权或 Session 写所有权。

## 验收判据

以锁定 `list-children.spec.ts` 的行为为基准，至少覆盖：

1. 直接 catalog 的版本形状、事件顺序、fork inherited prefix 排除、可选/必需 label 与错误 schema。
2. live-first 查询和 persisted/cold 查询；cold parent 不加载 Agent，不读 child Session（`ListChildrenAsync`）。
3. external child 为叶子；递归保持稳定先序、正确 parent/depth/activity/hasChildren。
4. one-shot/unknown 节点递归、unknown diagnostic、重复 ID 与 cycle 去重。
5. 不可读/损坏子分支形成 diagnostic 并继续 sibling；root read failure 保持失败。
6. query/projection 缺失、取消传递、读取句柄在成功/失败/取消时均释放。
7. 多于 1000 个无关 Session 不影响查询；查询不得枚举所有 Session。

测试使用 deterministic persistence/query fakes，并以真实 persistence 冷读判据验证关键路径；不需要
API key、ACP 服务或真实 provider。运行 `Dsh.AgentLoop.Tests`、`Dsh.SessionQuery.Tests` Release，
并执行 `python porting\scripts\diff_register.py check` 与 `git diff --check`。

## 差异账与交付

- N037 继续为 `gap`，本片只关闭 direct/recursive catalog query 行为；消息投递仍未纳入。
- 新的 Session observation 能力限制在本切片所需的 point read；其余上游 SessionQuery 方法不标记完成。
- 实施计划和 roadmap 使用中文；机器差异账通过 `porting/scripts/diff_register.py` 更新并生成渲染表。
- 规格审阅通过后再编写实施计划；计划确认后才开始实现。
