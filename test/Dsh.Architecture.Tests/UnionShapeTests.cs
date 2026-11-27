namespace Dsh.Architecture.Tests;

/// <summary>钉住"哪些判别集必须写成 C# 15 的 <c>union</c>"，以及"哪些类型明确不许写成联合"。</summary>
/// <remarks>
/// <para>
/// <b>为什么这条护栏存在。</b> 把一组"只能取其中一个形态"的类型写成 <c>abstract record</c> 层次，
/// 编译期只能靠 `CS8509` 的**表达式**穷尽性拦住一半，其余全靠人记得写 <c>default</c>；
/// 写成 <c>union</c> 之后，漏一支就是编译错误，而且事例类型是**封闭集**——这正是本仓要的。
/// 但反过来也有一半类型**不能**换，理由各不相同（有的是插件扩展点、有的跨 <c>object?</c> 边界）：
/// 那些理由写在 <c>porting/differences.jsonl</c> 的 <c>C271</c> 里，这里把它们变成可执行的断言。
/// </para>
/// <para>
/// <b>判据读的是元数据，不是源码文本</b>（<see cref="UnionScanner"/>）：注释里出现
/// <c>union</c> 这个词的地方本仓有很多，把它们算进来这条护栏会立刻恒红。
/// </para>
/// <para>
/// <b>两面都要钉，否则两个方向各剩一种绿。</b> 只钉"该是的都已经是" ⇒ 有人把第十个类型也改成联合，
/// 没有任何判据会问一句"凭什么"；只钉"不该是的都不是" ⇒ 有人把 <c>DshParseResult</c>
/// 改回抽象记录，全绿。两边都写，任何一次挪动都会迫使一次显式决定。
/// </para>
/// </remarks>
public sealed class UnionShapeTests
{
    /// <summary>今天真正写成联合的类型（全名与元数据一致：嵌套类型用 <c>+</c>）。</summary>
    /// <remarks>
    /// 只有十六个，而且每一个都有独立理由：
    /// <list type="bullet">
    /// <item><description><c>Dsh.AgentLoop.AssistantStreamFrame</c>（3 支）／<c>AssistantStreamOutcome</c>（2 支）—— §231 落的实时流帧与它的结局：前者是"开始／增量／结束"三个各有载荷的形态，后者是"提交了（带序号）／放弃了（什么都不带）"。上游两个都是字面量联合，本仓按同一条判据收成联合；**帧不是** <c>AgentEventPayload</c> 那种要过 <c>object?</c> 边界的值，它活在载荷里面，只被按事例分派。</description></item>
    /// <item><description><c>Dsh.Cmdline.DshParseResult</c> —— 两种结局，消费方按结局分派后再也不看它。</description></item>
    /// <item><description><c>Dsh.Cmdline.DshInvocation</c> —— 四种调用形态，启动器必须逐支处理。</description></item>
    /// <item><description><c>Dsh.Session.SurfacePlan</c> —— 三种表面跃迁，internal，只在本工程内分派。</description></item>
    /// <item><description><c>Dsh.Tools.JsonSchemaGuard+SchemaWalkTask</c> —— §187 的 B3.6a 里就写成了联合。</description></item>
    /// <item><description><c>Dsh.Tools.AuthorSchema+NodeDestination</c>（4 支）／<c>+PropertyMapDestination</c>（2 支）／<c>+CompileTask</c>（5 支）—— §192 落的三条，都是"一个值属于封闭的一组事例"，只在本文件内分派、没有共享成员。</description></item>
    /// <item><description><c>Dsh.Tools.TsTypes+DocumentPart</c>（2 支）—— §193 落的那条：一段类型文本要么是字面量、要么是嵌套文档，展平函数必须逐支处理。</description></item>
    /// <item><description><c>Dsh.Tools.PyTypes+TypeText</c>（3 支）—— §194 落的那条，与 <c>DocumentPart</c> 判据相同但多一支：<c>PrefixText</c> 只有联合才用得上（一元前缀套子），叶子的 <c>Prefix</c> 恒空。</description></item>
    /// <item><description><c>Dsh.Tools.ToolCallView</c>（3 支）／<c>ToolResultView</c>（8 支）—— §196 落的渲染意图词表：上游 <c>card</c> 是判别字符串，本仓的判别是事例类型。结果侧那八支是**展平**的（上游把 <c>SearchResultView</c>／<c>WebResultView</c> 嵌在联合里，TS 会自动展平，C# 不能把联合当事例），所以 <c>Card</c> 留在记录上——它比事例类型**粗**（两个检索共用一个 <c>search</c>），不是同一件事写两遍。</description></item>
    /// <item><description><c>Dsh.Tools.ToolSchedulerStep</c>（3 支）—— §232 落的调度门面：第 1／2 步的结论要么是"还没跑，去派发"，要么是"有结论了，策略还看得见（<c>PostResult</c>）／已经绕过策略（<c>FinalResult</c>）"。**第三支不能并成布尔**：那会把"这条结论是管线失败"变成一个参数，而调用点可以把 <c>false</c> 传成 <c>true</c>（§204 的老坑）。它与 <c>StagedStep</c> 的分工见 <c>C340</c>：开出去的是能力，阶段的形状仍留在程序集内。</description></item>
    /// <item><description><c>Dsh.Tools.ToolExecutionResult</c>（2 支）—— §196 落的那条：成功与失败的 <c>value</c>／<c>error</c> 互斥（上游写成 <c>?: never</c>），一条记录加可空字段会造出"失败却带成功值"这个状态。</description></item>
    /// <item><description><c>Dsh.Tools.WindowsRunnerResult</c>（2 支）—— §483 落的 runner 直接结果：「目标退出了（带退出码）」与「runner 自己失败了（带错误记录）」互斥。这一族<strong>不过</strong> <c>object?</c> 边界（父进程与 runner 经 IPC 消息分派），所以联合的穷尽性检查用得上；写成抽象记录的话，"既有退出码又有错误"就只是一个能构造出来的状态。</description></item>
    /// </list>
    /// <para>
    /// <b>同一份代码里还有两台状态机没换（<c>JsonSchemaValueValidation.ValueFrame</c> 与
    /// <c>TsTypes.SchemaRenderFrame</c>）。</b> 它们**不是**联合，理由见 §191 与 §193：同一帧跨相位
    /// 共享聚合状态，而且（前者）异常扫描要求所有帧同形。这份清单只收"判别集"，不收"状态机的一步"
    /// ——两者在语法上都能写成一组类型，在语义上差得很远。
    /// </para>
    /// </remarks>
    private static readonly string[] UnionsToday =
    [
        "Dsh.AgentLoop.AssistantStreamFrame",
        "Dsh.AgentLoop.AssistantStreamOutcome",
        "Dsh.Cmdline.DshInvocation",
        "Dsh.Cmdline.DshParseResult",
        // §688/`C399`：桌面交给视图层的五支封闭事件。它**必须**是联合——
        // 视图按支渲染，少处理一支就该在编译期显形，而不是在界面上少画一块。
        "Dsh.Desktop.Host.DesktopTurnEvent",
        "Dsh.Session.SurfacePlan",
        "Dsh.Tools.AuthorSchema+CompileTask",
        "Dsh.Tools.AuthorSchema+NodeDestination",
        "Dsh.Tools.AuthorSchema+PropertyMapDestination",
        "Dsh.Tools.JsonSchemaGuard+SchemaWalkTask",
        "Dsh.Tools.PyTypes+TypeText",
        "Dsh.Tools.ToolCallView",
        "Dsh.Tools.ToolExecutionResult",
        "Dsh.Tools.ToolResultView",
        "Dsh.Tools.ToolSchedulerStep",
        "Dsh.Tools.TsTypes+DocumentPart",
        "Dsh.Tools.WindowsRunnerResult",
    ];

    /// <summary>明确**不许**写成联合的类型，每条都带着"为什么"。空集合会让这条判据变成哑的。</summary>
    /// <remarks>
    /// <b>这些不是"还没改"，是"不能改"。</b> 三条主要理由：
    /// ① <b>插件扩展点</b>——上游是 merge-extensible，本仓靠"继承这个基类"表达"插件加一种"；
    /// 联合是封闭集，改了就没有扩展点。<c>ContentBlock</c>／<c>StreamChunk</c>／<c>FinishReason</c>／
    /// <c>MessageSource</c>／<c>MessageSourceForm</c>／<c>ProjectionUnit</c> 属于这一族，而且
    /// <c>TurnEndReason</c> 有**真判据**在守这件事
    /// （<c>StorageContractTests.AdoptsAMergeExtendedTurnEndReasonOutsideTheClosedBuiltInSet</c>）。
    /// ② <b>跨 <c>object?</c> 边界的协议值</b>——<c>PreStepDecision</c>／<c>PreToolDecision</c>／
    /// <c>PostToolDecision</c>：瀑布监听器的返回值是 <c>object?</c>，联合事例不是子类，
    /// 装箱的事例过不了 <c>case T</c>，实测抛
    /// <c>InvalidCastException: Unable to cast object of type 'EnterPreStep' to type 'PreStepDecision'</c>
    /// （<c>AgentEvents.SettleAsync</c>；工具那两条在 §204 落管线时撞了同一面墙）。
    /// 于是它们写成"抽象记录 + 派生事例"，而**不是**联合。
    /// ③ <b>有共享成员或身份语义</b>——<c>RetryOutcome</c> 的单例是为了 <c>Assert.Same</c> 与引用比较；
    /// <c>ResolvedRetryPolicy</c>／<c>RetryPolicyConfig</c>／<c>LlmRetryEventData</c> 是带共享字段的载体；
    /// <c>SessionEvent</c>／<c>SessionJsonValue</c> 是落盘载体。
    /// <para>
    /// <b><c>Dsh.Rpc.RemoteFrame</c> 属于第 ③ 条（§569 判定）：七个事例全部共享
    /// <c>StreamId</c>，而联合的事例是封闭集、不带共享基类成员。</b> 它的形态与
    /// <c>StreamChunk</c> 同族——都是"流上的一帧"，每帧都必须回答"我属于哪条流"。
    /// 改成联合只有两个代价可选：每个事例重复声明 <c>StreamId</c>（七个字段，改一处要改七处），
    /// 或在外层包一个 <c>(StreamId, 联合)</c> 记录（于是"取流 id"从属性读变成两跳）。
    /// <b>两条都不如现状。</b>
    /// 另一层理由：本仓 <c>src</c> 里没有一分派这七支的地方（只有测试在用 <c>is</c>／<c>OfType</c>），
    /// 而联合的全部价值是穷尽性检查——<b>分派点为零时，这个价值也为零</b>。
    /// <b>实测证据（§569）</b>：把它临时改成 <c>union</c> 并尝试编译，<c>Dsh.Rpc.Contract</c> 报 <b>16 个 CS 错误</b>——union 的事例不能携带共享基类成员，所以那七个事例连 <c>StreamId</c> 都拿不到。
    /// 这条不是"风格偏好"，是**语言层面不可行**。
    /// </para>
    /// </remarks>
    private static readonly string[] MustNotBeUnions =
    [
        "Dsh.AgentLoop.AgentEventPayload",
        "Dsh.AgentLoop.PreStepDecision",
        "Dsh.Ai.ContentBlock",
        "Dsh.Ai.FinishReason",
        "Dsh.Ai.MessageSource",
        "Dsh.Ai.MessageSourceForm",
        "Dsh.Ai.StreamChunk",
        "Dsh.Ai.RetryPolicyConfig",
        "Dsh.Ai.ResolvedRetryPolicy",
        "Dsh.Ai.Retry.RetryOutcome",
        "Dsh.Tools.PostToolDecision",
        "Dsh.Tools.PreToolDecision",
        "Dsh.Session.SessionEvent",
        "Dsh.Session.TurnEndReason",
        "Dsh.Session.AgentCancelCause",
        "Dsh.Session.Projection.ProjectionUnit",
        "Dsh.Rpc.RemoteFrame",
    ];

    /// <summary>该是联合的都已经是，而且不多不少。</summary>
    [Fact]
    public void TheDiscriminatedSetsThatShouldBeUnionsAreUnions()
    {
        var (unions, typeCount) = ScanAll();

        Assert.True(
            typeCount >= 500,
            $"只读到 {typeCount} 个类型定义 —— 扫描器没看见东西，这条判据等于没写。");

        Assert.True(
            unions.Select(static union => union.Name).SequenceEqual(UnionsToday, StringComparer.Ordinal),
            "联合清单与钉住的那一份不同："
            + Environment.NewLine + "实测：" + string.Join(", ", unions.Select(static union => union.Name))
            + Environment.NewLine + "钉住：" + string.Join(", ", UnionsToday));
    }

    /// <summary>每一个联合都真的带齐三个痕迹——只贴一个特性和手抄一份标记不算。</summary>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 这一条弄不红，写在这里免得以后有人以为它在守什么。</b> 试过的那个变异
    /// （手写一个只贴 <c>[Union]</c> 的 <c>struct</c>）**编译不过**：
    /// <c>CS9385: 联合类型必须至少包含一个联合创建成员</c> —— 缺创建成员/缺 <c>Value</c> 的"假联合"
    /// 到不了运行期，编译器先拦住了。所以本方法是一行**记录**（三个痕迹缺一不可），
    /// 不计入覆盖账，与 <c>GuardInventoryTests</c> 里那条"任何单一变异都弄不红"的先例同族。
    /// </para>
    /// <para>
    /// 留着它的理由：它把"联合该有什么"写成了可执行的形式，改这份护栏的人跑一遍就知道
    /// 自己读的字段是不是还在。
    /// </para>
    /// </remarks>
    [Fact]
    public void EveryUnionCarriesTheRuntimeMarkers()
    {
        var (unions, _) = ScanAll();

        Assert.NotEmpty(unions);
        foreach (var union in unions)
        {
            Assert.True(union.ImplementsIUnion, $"{union.Name} 是联合，但没有实现 IUnion");
            Assert.True(union.HasValueProperty, $"{union.Name} 是联合，但没有 Value 属性");
        }
    }

    /// <summary>明确不许是联合的那批，一个都不是。</summary>
    /// <remarks>
    /// <b>这条会在有人把其中一个改成联合时红</b>，而且必须红——那些理由各自都有一条判据或一段
    /// 注释在背书，改之前得先推翻它（比如 <c>TurnEndReason</c> 要先让 <c>PluginTurnEnd</c> 那条
    /// 用例消失，而那本身就说明"扩展点没了"）。
    /// 同时它也充当扫描器的**负对照**：正对照只证明"看得见联合"，这一句证明"不会把抽象记录误认成联合"。
    /// </remarks>
    [Fact]
    public void TheTypesThatMustStayAbstractRecordsAreNotUnions()
    {
        var (unions, _) = ScanAll();
        var names = unions.Select(static union => union.Name).ToHashSet(StringComparer.Ordinal);

        var violated = MustNotBeUnions.Where(names.Contains).ToArray();
        Assert.True(
            violated.Length == 0,
            "这些类型被改成了联合，但它们的理由还没被推翻：" + string.Join(", ", violated));
    }

    private static (IReadOnlyList<UnionScanner.UnionType> Unions, int TypeCount) ScanAll()
    {
        var unions = new List<UnionScanner.UnionType>();
        var typeCount = 0;
        // 桌面宿主不参与程序集级护栏（`C396`）：读它会连 Avalonia 一起拖进这个测试工程。
        var assemblies = DshRepository.SourceAssemblyNames()
            .Where(n => !DshRepository.AssemblyGuardExemptProjects.Contains(n, StringComparer.Ordinal))
            .ToList();
        Assert.True(assemblies.Count >= 32, $"只看到 {assemblies.Count} 个 src 工程 —— 护栏看不见东西。");

        foreach (var assembly in assemblies)
        {
            using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, assembly + ".dll"));
            var (found, count) = UnionScanner.Scan(stream);
            unions.AddRange(found);
            typeCount += count;
        }

        unions.Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));
        return (unions, typeCount);
    }
}
