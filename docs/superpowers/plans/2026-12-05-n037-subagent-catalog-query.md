# N037 Subagent Catalog 查询实施计划

> **供实施代理使用：** 必须逐项执行本计划，并采用 `superpowers:subagent-driven-development`（推荐）或 `superpowers:executing-plans`。步骤使用复选框跟踪。

**目标：** 按锁定上游行为提供 direct-child catalog 与递归 descendant 查询，支持 live 与 persisted Session，且不加载 Agent 或枚举无关 Session。

**架构：** 在 `Dsh.SessionQuery` 增加只读、live-preferred point observation，以现有 `SessionProjectionRegistry` 恢复已注册的 catalog projection；在 `Dsh.AgentLoop` 注册版本化 `subagentCatalog` projection，并通过独立 `ISubagentCatalogQuery` 暴露 `ListChildrenAsync` 和 `ListDescendantsAsync`。不修改 `ISubagentProviderRuntime`，也不把消息投递纳入本切片。

**技术栈：** C# / .NET 11.0、`Dsh.SessionQuery`、`Dsh.Session.Persistence`、`Dsh.Session.Projection`、`Dsh.AgentLoop`、xUnit v3、`porting/scripts/diff_register.py`。

## 全局约束

- 行为基线为 `deepseek-harness` commit `687f282e8625c6b8d11ff58211a90524be2e4317`。
- 目录读取 live-first；冷读只能通过 `SessionAccess.Read`，不得创建/挂载 `Session` 或 `Agent`。
- `ListChildrenAsync` 保留 parent 自有 catalog 事件顺序，不读取 child Session。
- `ListDescendantsAsync` 稳定先序遍历可达 catalog；external 是叶子，unknown mode 产出诊断。
- Root 读取失败、服务缺失、projection 缺失及取消必须显式失败；不能伪装成空目录。
- 不得修改已有 `ISubagentProviderRuntime` 必需成员；查询使用新的独立接口。
- 不实现 `sendMessage`、`prompt`、外部 provider 消息通道、完整 SessionQuery、corpus、search、tracing、ACP 或 N008。
- N037 仍为 `gap`，因为消息 API 尚未实现；N016 与 N036 不改写。
- 所有实施计划、规格和 roadmap 使用中文；`porting/02-differences.md` 仅由 `diff_register.py` 生成。

---

## 文件与职责

- 创建 `src/Dsh.SessionQuery/SessionObservationReader.cs`：单 Session live-preferred point observation；冷读通过 persistence read handle 读取事件并以 `SessionProjectionRegistry.Restore` 还原投影快照。
- 修改 `src/Dsh.SessionQuery/Dsh.SessionQuery.csproj`：增加实现 observation 所需的现有 Session Persistence、Projection 与 Cordis 引用，不添加 NuGet 包；更新注释，明确这里只增加 point observation，不代表移植完整 SessionQuery。
- 创建 `test/Dsh.SessionQuery.Tests/SessionObservationReaderTests.cs`：live 优先、冷读、缺失服务、取消与句柄关闭判据。
- 修改 `test/Dsh.SessionQuery.Tests/Dsh.SessionQuery.Tests.csproj`：更新测试范围注释；保留现有项目引用，通过 `Dsh.SessionQuery` 的传递项目引用使用 observation 依赖。
- 修改 `src/Dsh.AgentLoop/Dsh.AgentLoop.csproj`：引用新增的 `Dsh.SessionQuery` observation service。
- 创建 `src/Dsh.AgentLoop/SubagentCatalogProjectionUnit.cs`：校验并折叠 `subagent/catalog` v0/v1/v2 事件；排除 fork inherited prefix。
- 创建 `src/Dsh.AgentLoop/SubagentCatalogQuery.cs`：catalog DTO、独立查询接口、direct/recursive 查询实现及 plugin registration。
- 创建 `test/Dsh.AgentLoop.Tests/SubagentCatalogQueryTests.cs`：版本、顺序、fork、cold、遍历、诊断和取消回归。
- 修改 `src/Dsh.Desktop.Host/DesktopHost.cs`：在 `SessionProjectionRegistry` 挂载后注册 catalog query/projection service。
- 修改 `test/Dsh.Desktop.Host.Tests/DesktopAgentLoopTests.cs`：验证 production host 挂载并可解析 catalog query service。
- 修改 `porting/differences.jsonl`：保留 N037 `gap`，补充本片已实现范围和剩余消息 API 的测试证据；通过脚本生成 `porting/02-differences.md`。
- 修改 `porting/05-roadmap.md`：新增中文 §834，记录实现范围、测试实数与 N037 残余 gap。

## 固定 API

### Session observation

```csharp
public enum SessionObservationSource
{
    Live,
    Persisted,
}

public sealed record SessionObservationSnapshot(
    SessionHeader Header,
    SessionLogOffset InheritedEventCount,
    SessionObservationSource Source,
    ProjectionSnapshot Projections);
```

`SessionObservationReader` 提供 `public const string ServiceName = "sessionQuery.observationReader"`、
`public SessionObservationReader(Context context)`、`ObserveAsync(SessionId,
CancellationToken)` 与 `static Plugin Plugin`；`Plugin` 在 Context 中注册 reader，并只声明
`SessionStore`/`SessionProjectionRegistry` 为必需依赖。`SessionPersistence` 仅在 live miss 后解析。

`ObserveAsync` 先从构造时的 `Context` 获取 `SessionStore` 与 `SessionProjectionRegistry`。live 命中读取
`Snapshot(session, keys: null)`，不要求 `SessionPersistence` 已注册；冷读才解析
`SessionPersistence`，通过只读句柄读
连续事件，以 `ProjectionCheckpoint.Empty`、base sequence `0`、存储头与 inherited event count 调用
`Restore`，返回只读 observation snapshot。读取 handle 在方法返回前关闭；读取失败时保留读取异常，
并执行与上游 `cold-read.ts` 一致的清理纪律。

### Catalog query

```csharp
public enum SubagentCatalogMode
{
    OneShot,
    Continuable,
    External,
    Unknown,
}

public sealed record SubagentCatalogEntry(
    SessionId Id,
    long CreatedAt,
    SubagentCatalogMode Mode,
    string? Label);

public enum SubagentCatalogDiagnosticReason
{
    Corrupt,
    Unsupported,
    Unavailable,
}

public enum SubagentActivity
{
    Running,
    Inactive,
}

public abstract record SubagentListEntry(
    SessionId Id,
    SessionId ParentId,
    int Depth);

public sealed record SubagentChildListEntry(
    SessionId Id,
    SessionId ParentId,
    int Depth,
    long CreatedAt,
    SubagentCatalogMode Mode,
    string? Label,
    SubagentActivity Activity,
    bool HasChildren)
    : SubagentListEntry(Id, ParentId, Depth);

public sealed record SubagentDiagnosticListEntry(
    SessionId Id,
    SessionId ParentId,
    int Depth,
    SubagentCatalogDiagnosticReason Reason)
    : SubagentListEntry(Id, ParentId, Depth);

public interface ISubagentCatalogQuery
{
    Task<IReadOnlyList<SubagentCatalogEntry>> ListChildrenAsync(
        SessionId parentId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SubagentListEntry>> ListDescendantsAsync(
        SessionId rootId,
        CancellationToken cancellationToken = default);
}
```

以上类型与成员名作为本切片的固定 API。不得向
`ISubagentProviderRuntime` 或 `ISubagentRuntime` 添加必需成员。

---

## Task 1：建立 live-first Session observation

**文件：**
- 创建：`src/Dsh.SessionQuery/SessionObservationReader.cs`
- 修改：`src/Dsh.SessionQuery/Dsh.SessionQuery.csproj`
- 创建：`test/Dsh.SessionQuery.Tests/SessionObservationReaderTests.cs`
- 修改：`test/Dsh.SessionQuery.Tests/Dsh.SessionQuery.Tests.csproj`

**接口：**
- 消费：`SessionStore.Get`、`SessionProjectionRegistry.Snapshot/Restore`、
  `SessionPersistence.OpenAsync`、`ISessionHandle.ReadAsync/CloseAsync`。
- 产出：`SessionObservationReader.ObserveAsync(SessionId, CancellationToken)`；
  `SessionObservationSnapshot` 提供 header、inherited event count、source 和 projection snapshot。

- [x] **Step 1：先写 live 优先与冷读测试**

增加 `LiveSessionIsObservedWithoutOpeningPersistence` 与
`MissingLiveSessionIsReadThroughAReadOnlyPersistenceHandle` 两个测试。两者使用本测试文件定义并注册的
`ProbeProjectionUnit`，避免 SessionQuery 测试依赖 AgentLoop。前者构造 live Session，断言 source 为
`Live` 且 Context 未注册 persistence service。后者用包含 probe event 的假只读 handle，验证
observation 返回 `SessionObservationSource.Persisted`、projection snapshot 含 probe view、handle 已关闭，并且
`SessionStore.Get(id)` 仍为空。Agent 不加载的断言放在 `Dsh.AgentLoop.Tests` 的冷读 catalog 查询测试中，
避免 SessionQuery 测试项目依赖 AgentLoop。

`ProbeProjectionUnit` 使用固定 key `"observationProbe"`；其 `Init` 返回空 state，`Apply` 将 probe event
折叠到 state，`Wire.View` 输出 event 中的值。测试在 `SessionProjectionRegistry` 注册该 unit 后执行断言。

- [x] **Step 2：运行新测试确认 observation API 缺失**

Run:

```powershell
dotnet test .\test\Dsh.SessionQuery.Tests\Dsh.SessionQuery.Tests.csproj -c Release --filter "FullyQualifiedName~SessionObservationReaderTests"
```

Expected: 编译失败，指出 `SessionObservationReader`/`SessionObservationSnapshot` 尚不存在；不得先添加实现再补失败判据。

- [x] **Step 3：增加服务缺失、冷读失败和取消判据**

添加以下可观察行为测试：

- `MissingPersistenceFailsInsteadOfReturningAnEmptyProjection`
- `MissingProjectionRegistryFailsExplicitly`
- `ReadFailureRemainsTheObservedFailureAndStillClosesTheHandle`
- `ReadAndCloseFailuresAreBothReported`
- `CloseFailureIsPropagatedWhenReadSucceeds`
- `CancellationIsForwardedToOpenAndReadAndClosesTheHandle`
- `SessionThatBecomesLiveDuringColdReadUsesTheLiveSnapshot`

假 persistence 记录 `OpenAsync` 与 `ReadAsync` 收到的 `CancellationToken`；handle 记录 `CloseAsync`
调用次数。读取失败且关闭成功时原始读取异常直接传播；读取与关闭都失败时以 `AggregateException`
报告两者并保留原始读取异常为 inner exception；只有关闭失败时直接传播关闭异常。

- [x] **Step 4：扩展项目引用并实现只读 observation**

在 `Dsh.SessionQuery.csproj` 加入项目引用，将顶部说明改为“纯过滤判定与单 Session point observation”，
删除“observation/cold-read 不落地”及“只依赖 Dsh.Session”的过期描述；同步更新
`Dsh.SessionQuery.Tests.csproj` 的范围注释，保留其纯过滤测试并说明新增 observation 测试：

```xml
<ProjectReference Include="..\Dsh.Cordis\Dsh.Cordis.csproj" />
<ProjectReference Include="..\Dsh.Session.Persistence\Dsh.Session.Persistence.csproj" />
<ProjectReference Include="..\Dsh.Session.Projection\Dsh.Session.Projection.csproj" />
```

实现 `SessionObservationReader`：先读 live `SessionStore.Get` 并 snapshot；只有 miss 才解析
`SessionPersistence`，随后打开 `SessionAccess.Read` 句柄并读
完整连续日志；若 await 期间 session 已进入 `SessionStore`，关闭只读句柄后改用 live snapshot；否则调用
`SessionProjectionRegistry.Restore(ProjectionCheckpoint.Empty, events, new SessionLogOffset(0), header,
inheritedEventCount)`。不得调用 `SessionStore.Enter`、`Prepare`、Agent factory 或任何写路径。

- [x] **Step 5：运行 SessionQuery 定向测试**

Run:

```powershell
dotnet test .\test\Dsh.SessionQuery.Tests\Dsh.SessionQuery.Tests.csproj -c Release --filter "FullyQualifiedName~SessionObservationReaderTests"
```

Expected: 新增 observation 判据全通过，且原有 SessionQuery 纯过滤测试通过；统计实际 passed/failed/skipped。

---

## Task 2：实现版本化 catalog projection 与 `ListChildrenAsync`

**文件：**
- 创建：`src/Dsh.AgentLoop/SubagentCatalogProjectionUnit.cs`
- 创建：`src/Dsh.AgentLoop/SubagentCatalogQuery.cs`
- 修改：`src/Dsh.AgentLoop/Dsh.AgentLoop.csproj`
- 创建：`test/Dsh.AgentLoop.Tests/SubagentCatalogQueryTests.cs`
- 修改：`src/Dsh.Desktop.Host/DesktopHost.cs`
- 修改：`test/Dsh.Desktop.Host.Tests/DesktopAgentLoopTests.cs`

**接口：**
- 消费：`SessionObservationReader.ObserveAsync` 与 `ProjectionSnapshot.Values`。
- 产出：`SubagentCatalogEntry`、`ISubagentCatalogQuery.ListChildrenAsync`、
  `SubagentCatalogProjectionUnit` 和独立 catalog-query plugin。

在 `Dsh.AgentLoop.csproj` 加入对 `Dsh.SessionQuery` 的项目引用：

```xml
<ProjectReference Include="..\Dsh.SessionQuery\Dsh.SessionQuery.csproj" />
```

- [x] **Step 1：写 catalog fold 和 schema 判据**

在 `SubagentCatalogQueryTests` 添加以下 schema/fold 用例：

- `ProjectionFoldsV0OneShotWithoutLabel`
- `ProjectionRejectsV0ContinuableWithoutLabel`
- `ProjectionFoldsV1UnknownAndPreservesOrder`
- `ProjectionFoldsV2External`
- `ProjectionRejectsMalformedOrUnsupportedVersion`
- `ProjectionIgnoresForkInheritedPrefix`

这些用例分别验证 v0 `one-shot` 可省略 label、v0 `continuable` 必须有 label、v1 支持 `unknown`、
v2 只允许 `external`，以及 malformed/unsupported payload 按上游 schema 语义失败；fork 用例断言
仅 `Seq >= InheritedEventCount` 的自身事件进入 view。

构造事件使用真实 `UnknownSessionEvent("subagent/catalog", payload)` 与测试用 `SessionHeader`；
断言最终 entries，不检查 projection registry 内部 cell。

- [x] **Step 2：运行 catalog fold 判据确认缺少实现**

Run:

```powershell
dotnet test .\test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentCatalogQueryTests"
```

Expected: 编译失败，指出 `SubagentCatalogProjectionUnit`/catalog result 类型尚不存在。

- [x] **Step 3：实现版本化 projection unit**

新增 `ProjectionUnit`，其 key 为 `"subagentCatalog"`；`StateSchema` 校验 entry array 与版本化 event
schema；`Init` 返回空目录；`Apply` 对非 `subagent/catalog` 事件返回原 state 引用，对继承序号之前的
catalog event 返回原 state，对自身有效事件按顺序追加规范化 entry。`Wire.View` 输出与
`SubagentCatalogEntry` 字段一一对应的 JSON array。

- [x] **Step 4：实现类型化 catalog reader 与 direct listing**

新增 `ISubagentCatalogQuery`、模式/诊断枚举和 catalog records；查询 service 使用 observation 的
`subagentCatalog` view 反序列化为只读 `SubagentCatalogEntry` 列表。缺少 service、projection view 或
注册 projection 时显式失败，不得用空数组替代。

`ListChildrenAsync(parentId, token)` 只观察 parent 一次，返回 parent 自有目录成员，保留事件顺序；
不得读取 child Session、扫描 `SessionStore.List()` 或 `SessionPersistence.ListAsync()`。
catalog query plugin 将 `SessionObservationReader.ServiceName` 声明为必需依赖；reader 未挂载时 Host
装配显式失败，不得延迟成空目录结果。

- [x] **Step 5：把 catalog query/projection 挂载到生产 Host**

在 `DesktopHost.cs` 的 `SessionProjectionRegistry.Plugin` 后挂载
`SessionObservationReader.Plugin`，再挂载 catalog query plugin；catalog plugin 注册
`SubagentCatalogProjectionUnit` 与 `ISubagentCatalogQuery` service，再挂载 `AgentRegistry`/`SubagentRuntime`。plugin effect 的 disposer
必须撤销 projection 注册和 query service；不要修改 `SubagentRuntime` 的既有 interface 成员。

在 `DesktopAgentLoopTests.cs` 增加 `CatalogQueryIsRegisteredAndListsParentCatalog` host integration
test，启动配置过 projection、persistence 和 catalog query 的 Host，验证 `ctx` 可解析
`ISubagentCatalogQuery`，并能读 parent catalog。

- [x] **Step 6：验证 direct listing 行为**

新增 `ListChildrenPreservesEventOrderAndDoesNotReadChildSessions`、
`ListChildrenReadsHistoricalParentWithoutLoadingAnAgent`、
`ListChildrenReadsHistoricalParentFromRealPersistenceWithoutLoadingAnAgent`、
`ListChildrenExcludesInheritedForkFacts` 与
`ListChildrenFailsWhenCatalogProjectionIsUnavailable`。
real-persistence 用例使用临时目录创建并写入历史 parent，再释放 live handle 后查询；断言结果正确、
没有 live Agent，且没有读取 child Session。

Run:

```powershell
dotnet test .\test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentCatalogQueryTests"
```

Expected: v0/v1/v2、live/cold、fork 和服务缺失判据通过，0 failed。

---

## Task 3：实现 `ListDescendantsAsync` 与分支诊断

**文件：**
- 修改：`src/Dsh.AgentLoop/SubagentCatalogQuery.cs`
- 修改：`test/Dsh.AgentLoop.Tests/SubagentCatalogQueryTests.cs`

**接口：**
- 消费：`ListChildrenAsync`、`SessionStore.Get`、`SubagentCatalogEntry`。
- 产出：`ISubagentCatalogQuery.ListDescendantsAsync(SessionId, CancellationToken)`，返回 child/
  diagnostic discriminated records。

- [x] **Step 1：先写成功路径遍历判据**

添加以下测试：

- `ListDescendantsUsesStablePreOrderAndCatalogEventOrder`
- `ListDescendantsMarksExternalChildrenAsLeaves`
- `ListDescendantsTraversesOneShotAndUnknownCatalogs`
- `ListDescendantsDeduplicatesRepeatedIdsAndCycles`
- `ListDescendantsMarksOnlyLiveSessionsAsRunning`
- `ListDescendantsReturnsEmptyForAnEmptyRootCatalog`
- `ListDescendantsDoesNotEnumerateUnrelatedSessions`

断言结果行包含 `Id`、`CreatedAt`、direct `ParentId`、从 root 开始的 `Depth`、`Mode`、`Activity`、
`HasChildren` 或 `Unsupported` diagnostic；同时捕获 observation id 序列，证明 external leaf 不被读取。
`ListDescendantsDoesNotEnumerateUnrelatedSessions` 创建至少 1001 个无关 Session/catalog，记录 observation
读取的 SessionId 并断言其中无无关 ID；同时断言 fake persistence 的全局枚举调用数为 0，查询结果只由
root 可达 catalog 决定。

- [x] **Step 2：运行递归测试确认实现缺失**

Run:

```powershell
dotnet test .\test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentCatalogQueryTests"
```

Expected: 编译失败，指出 `ListDescendantsAsync` 或 child/diagnostic record 不存在。

- [x] **Step 3：用显式栈实现有序、无环遍历**

以 root direct children 建立反向 stack，使 pop 顺序仍是 catalog event order；用
`HashSet<SessionId>` 从 root id 开始去重；每个 node 使用独立 observation 读取其 child catalog。
对非 external 项读取下一层；external 直接形成 `HasChildren = false` 的 leaf。Unknown mode 追加
`Unsupported` diagnostic，但仍读取其 catalog 继续向下。不得递归调用系统栈，也不得全局枚举 sessions。

- [x] **Step 4：添加 branch failure、root failure 和 cancellation 判据**

添加测试：

- `ListDescendantsReportsCorruptBranchAndContinuesSiblings`
- `ListDescendantsReportsUnavailableBranchAndContinuesSiblings`
- `ListDescendantsPropagatesRootFailure`
- `ListDescendantsPropagatesMissingServicesAndProjectionErrors`
- `ListDescendantsStopsWhenCallerCancelsBetweenBranchReads`
- `ListDescendantsDisposesEveryColdReadHandleOnAllPaths`
- `ListDescendantsDoesNotEnumerateUnrelatedSessions`

损坏/不可用的非 root Session read 只形成对应 diagnostic 并停止该支；依赖缺失、projection 缺失与
cancellation 直接失败整个调用。不得捕获所有异常后统一降级为 `unavailable`。

- [x] **Step 5：运行递归行为判据**

Run:

```powershell
dotnet test .\test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release --filter "FullyQualifiedName~SubagentCatalogQueryTests"
```

Expected: 顺序、depth、external leaf、unknown mode、cycle、branch diagnostics、root errors 与取消判据
全部通过，0 failed。

---

## Task 4：更新差异账、roadmap 并完成验收

**文件：**
- 修改：`porting/differences.jsonl`（仅 `diff_register.py`）
- 生成：`porting/02-differences.md`
- 修改：`porting/05-roadmap.md`
- 覆盖：`Dsh.SessionQuery.Tests`、`Dsh.AgentLoop.Tests`、`Dsh.Desktop.Host.Tests`

- [x] **Step 1：更新 N037 的已完成切片与剩余 gap**

从现有 JSONL 读取 N037 的 test 字段并保留原测试证据，然后执行以下 PowerShell 命令；更新说明和
行为证据，状态仍为 `gap`，因为 `sendMessage`/`prompt` 与 provider 外部消息通道仍未移植：

```powershell
$entry = Get-Content .\porting\differences.jsonl | ForEach-Object { ConvertFrom-Json $_ } | Where-Object id -eq 'N037'
$testEvidence = @($entry.test, 'SessionObservationReaderTests', 'SubagentCatalogQueryTests', 'DesktopAgentLoopTests.CatalogQueryIsRegisteredAndListsParentCatalog') -join ';'
python .\porting\scripts\diff_register.py update N037 --what '已实现 live/cold point observation、catalog v0/v1/v2 projection、direct listing 与 recursive descendants 查询；尚未覆盖完整上游 subagents 方法与远端消息/prompt 流程。' --decision 'N037 保持 gap；新增只读 catalog 查询行为证据，但 sendMessage/prompt 与 provider 外部消息通道仍未移植。' --test $testEvidence --status gap
python .\porting\scripts\diff_register.py render
```

不得手改生成表。

- [x] **Step 2：追加中文 roadmap §834**

记录 live/cold observation、projection 恢复、event order、fork 排除、external leaf、遍历诊断与取消
行为；写入三套 Release 测试的实际总数/通过数/失败数/跳过数。明确未运行全量 71 工程、ACP 或 AOT
时不得写成通过；N037 继续为 gap。

- [x] **Step 3：运行三个受影响的完整 Release 测试项目**

Run:

```powershell
dotnet test .\test\Dsh.SessionQuery.Tests\Dsh.SessionQuery.Tests.csproj -c Release
dotnet test .\test\Dsh.AgentLoop.Tests\Dsh.AgentLoop.Tests.csproj -c Release
dotnet test .\test\Dsh.Desktop.Host.Tests\Dsh.Desktop.Host.Tests.csproj -c Release
```

Expected: 每条命令退出码为 0；实际测试总数、通过、失败和跳过数写入 roadmap。

- [x] **Step 4：验证差异账与 staged whitespace**

同时手工检查新增的 public API；仓库无 `PublicAPI.*.txt`、ApiCompat 或 package-validation 门禁，因此
不新增门禁工具，并确认既有 `ISubagentProviderRuntime`/`ISubagentRuntime` 签名保持不变。

Run:

```powershell
python .\porting\scripts\diff_register.py check
git diff --check
```

Expected: 差异账 0 hard errors、whitespace 检查退出码 0；`N016` 与 `N036` 内容和状态不变，
`N037` 继续为 `gap`。

- [ ] **Step 5：按范围提交**

只暂存本计划列出的 SessionQuery observation、catalog 查询/投影、对应测试、Host wiring、N037 ledger
及 roadmap 文件；先运行 `git diff --cached --check`，再提交：

```powershell
git commit -m "feat: add subagent catalog queries" -m "Co-authored-by: Copilot <223556219+Copilot@users.noreply.github.com>"
```

提交后仅检查 `git status --short --branch` 与提交号；不得改写既有提交。

## 验收覆盖自审

- Live-preferred / persisted point observation、read-only 权限、取消与关闭：Task 1。
- v0/v1/v2 schema、event order、fork inherited prefix：Task 2。
- direct listing 不读取 child、不扫描无关 Session：Task 2。
- descendant pre-order、depth、parent、activity、hasChildren、external leaf、unknown diagnostic：Task 3。
- cycle/重复 ID、branch-local errors、root failure、missing services、取消与资源释放：Task 3。
- 生产 Host wiring、N037 保持 gap、roadmap 测试实数、完整 Release 验收：Task 2 与 Task 4。
- 消息 API `sendMessage`/`prompt`、完整 SessionQuery、ACP、N008 与 AOT：本计划明确不做。
