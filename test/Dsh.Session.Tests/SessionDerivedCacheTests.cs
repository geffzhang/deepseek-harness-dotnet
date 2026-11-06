namespace Dsh.Session.Tests;

using Dsh.Ai;

/// <summary>
/// 派生消息缓存的三条
/// （上游 <c>packages/core/session/tests/derived-cache.spec.ts</c> 的
/// <c>:31</c>／<c>:66</c>／<c>:84</c>，<c>describe('derived-message cache')</c> 整族）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 再换一次族。</b> §271 把 <c>scoped.spec.ts</c> 两个
/// <c>describe</c>／12 条整份收口后，逐 <c>describe</c> 重新量 68 个 core spec：
/// <c>tool-order</c> 余 <b>1</b>，<c>contract-regressions</c> 余 <b>20</b>
/// 分散在 9 个 <c>describe</c>、每个最多 2 条且结构性挡住 10 条，
/// <c>interception</c> 余 <b>17</b> 里 <c>worked example</c> 三条的
/// <c>agent/created</c> 必须走 <c>AgentRegistry.CreateAsync</c>／<c>AgentLoop</c>
/// 创建路径（本仓夹具直接 <c>new ReactLoopAgent(...)</c> 会绕过那次公告），
/// 夹具重量远大于收益 ⇒ 结构性挡住。
/// 按「支线凑不成一族就换族」，取
/// <b><c>packages/core/session/tests/derived-cache.spec.ts</c></b> 的
/// <c>describe('derived-message cache')</c>（<b>3</b> 条、纯同步 <c>Session</c> 夹具）：
/// <b>增量缓存 vs 从零重放 oracle／surface replace 后重建／每次返回新数组</b>。
/// 该 spec 另一个 <c>describe</c>（<c>Session.deriveEventMessage</c> 三条）
/// 已由 <c>SurfaceFoldTests</c>／<c>SurfaceManagerTests</c> 覆盖，留余账。
/// </para>
/// <para>
/// <b>⚠️ 不是既有同族判据的重复，逐一点名：</b>
/// ① <c>SurfaceFoldTests.cs</c> 的 <c>DeriveEventMessageProjectsUserAsIsAndEmptyNodesAsNothing</c>
/// 等判的是 <b>单事件投影</b> <c>SessionSurfaceGuards.DeriveEventMessage</c>，
/// 不碰 <c>Session.DeriveMessages()</c> 的缓存。
/// ② <c>SurfaceManagerTests.cs</c> 的 <c>DeriveEventMessageAppliesCommittedProjections</c>
/// 判的是「改写后的单事件投影」，同样是单事件。
/// ③ <c>SessionTests.cs</c> 的 <c>DeriveEventMessage_ProjectsWithoutTouchingTheLog</c>
/// 判的是「单事件投影不改日志」。
/// ④ <c>SessionConcurrencyTests.cs</c> 的
/// <c>ASnapshotTakenDuringAnAppendNeverDisagreesWithItself</c> 判的是
/// <b>事件快照</b>，不是派生消息数组。
/// ⑤ <c>SessionForkSeedTests.cs</c> 判的是 fork 重放后的形状（含一次 replace），
/// 不判「同一个 session 上反复调用 DeriveMessages 时缓存与从零重放逐位一致」。
/// ⑥ <c>SessionStoreTests.cs</c> 只比 <c>DeriveMessages().Select(m =&gt; m.GetType())</c>
/// 的类型序列。<b>单事件投影判过 ≠ 增量缓存判过。</b>
/// </para>
/// <para>
/// <b>生产接缝链：</b> <c>Session.DeriveMessages()</c>（<c>src/Dsh.Session/Session.cs:445</c>）
/// 先读 <c>Surface.Nodes</c> 与 <c>ContentGeneration</c>；generation 一变就
/// <c>_derived = []</c>／<c>_derivedNodes = 0</c> 全量重建；
/// 否则只从 <c>_derivedNodes</c> 折到末尾，把非空投影追加进 <c>_derived</c>；
/// 最后 <c>return [.. _derived]</c> <b>每次复制一份新数组、共享冻结的 Message 实例</b>。
/// <c>ContentGeneration</c> 在位置替换与插件改写时各自 <c>++</c>
/// （<c>src/Dsh.Session/SurfaceFold.cs:325</c>／<c>:338</c>）。
/// </para>
/// <para>
/// <b>上游盲区／形状差异：</b>
/// ① <c>expect(session.deriveMessages()).toEqual(scratch(session))</c> 的
/// <c>toEqual</c> 是 JS 深比较；本仓 <c>Message</c> 是 <c>record</c>，
/// 但 <c>Content</c> 是容器字段、record 默认按引用比 ⇒ 改成
/// <b>逐字段压到内容块一级</b>的 <c>Project</c> 投影（类型／Role／Source.Kind／
/// 每个 TextBlock 的 Text 逐位比），等价物、不新增差异号。
/// ② <c>Session.create(id, session.snapshotEvents())</c> ⇒
/// <c>Session.Create(id, seed)</c>（从零重放的 oracle）。
/// ③ <c>session.surface.nodes</c> ⇒ <c>session.Surface.Nodes</c>；
/// <c>surfaceOp: { op:'replace', ... }</c> ⇒
/// <c>SurfaceOp.Replace(start, end)</c> ＋ <c>SourceEventSeqs</c>。
/// ④ <c>checkpointSource('derived-cache-compaction')</c> ⇒
/// <c>OpaqueMessageSource</c> 保形（<c>declare module</c> 的等价物）。
/// ⑤ <c>Object.isFrozen(first[0])</c> 在 C# 无等价物；
/// <c>sealed record</c> ＋ <c>init</c>-only 已由类型系统保证 ⇒
/// 改钉等价后果 <c>Assert.Same(first[0], second[0])</c>（共享同一投影）
/// 与 <c>Assert.NotSame(first, second)</c>（每次返回新数组）。
/// ⑥ 上游第三次 append 带的 <c>usage</c> 是可选参数，空内容助手本就不进历史，
/// 省略后观察面逐位不变。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>
/// T1 补「三次比较都真的发生过」与最终恰好 3 条消息（空助手不进历史）；
/// T2 补表面节点数正对照、replace 前持有的快照不增长；
/// T3 补新数组引用不同、第三次 append 后 <c>first</c> 仍不增长且仍共享同一个投影。
/// </para>
/// </remarks>
public sealed class SessionDerivedCacheTests
{
    private static SessionId Sid(string value) => new(value);

    private static UserMessageEvent UserText(string text) =>
        new(Messages.CreateUserMessage([new TextBlock(text)]))
        {
            SurfaceOp = SurfaceOp.Append,
        };

    private static AssistantMessageEvent AssistantText(string text) =>
        new(1, 1, Messages.CreateAssistantMessage([new TextBlock(text)], "mock", "mock"), [])
        {
            SurfaceOp = SurfaceOp.Append,
        };

    private static AssistantMessageEvent EmptyAssistant() =>
        new(1, 2, Messages.CreateAssistantMessage([], "mock", "mock"), [])
        {
            SurfaceOp = SurfaceOp.Append,
        };

    /// <summary>上游 <c>scratch(session)</c>：把日志重放进一个全新会话再派生。</summary>
    private static IReadOnlyList<Message> Scratch(Session session) =>
        Session.Create(
            Sid($"{session.Id.Value}-scratch-{session.SnapshotEvents().Count}"),
            session.SnapshotEvents()).DeriveMessages();

    /// <summary>
    /// 上游 <c>toEqual</c> 的等价物：把消息逐字段压到内容块一级再逐位比，
    /// 避开 record 容器字段按引用比较的形状差。
    /// </summary>
    private static List<string> Project(IReadOnlyList<Message> messages) =>
        messages.Select(message => string.Join(
            "|",
            message.GetType().Name,
            message.Role,
            message.Source.Kind,
            string.Join(",", message.Content.Select(block => block switch
            {
                TextBlock text => "text:" + text.Text,
                _ => block.GetType().Name,
            })))).ToList();

    private static void AssertMatchesScratch(Session session) =>
        Assert.Equal(Project(Scratch(session)), Project(session.DeriveMessages()));

    /// <summary>
    /// 上游 <c>:31</c>：日志每长一段，增量派生的消息仍与从零重放
    /// （scratch oracle）逐位一致；空内容的助手消息不进历史。
    /// </summary>
    [Fact]
    public void DerivedMessagesStayEqualToAScratchReplayAsTheLogGrows()
    {
        var session = Session.Create(Sid("cache-grow"));
        session.Append(new TurnStartEvent(1));
        session.Append(UserText("one"));
        AssertMatchesScratch(session);

        session.Append(UserText("two"));
        session.Append(AssistantText("reply"));
        AssertMatchesScratch(session);

        session.Append(EmptyAssistant());
        AssertMatchesScratch(session);

        // 补格：三次比较真的覆盖了增长过程，空内容助手确实没进派生历史。
        Assert.Equal(3, session.DeriveMessages().Count);
        Assert.Equal(
            ["text:one", "text:two", "text:reply"],
            session.DeriveMessages()
                .SelectMany(message => message.Content)
                .OfType<TextBlock>()
                .Select(block => "text:" + block.Text)
                .ToList());
    }

    /// <summary>
    /// 上游 <c>:66</c>：一次 surface replace 会换掉内容代，缓存必须整份重建并
    /// 仍与从零重放一致；此前持有的那份快照不许跟着变。
    /// </summary>
    [Fact]
    public void DerivedMessagesRebuildOnASurfaceReplaceAndStillMatchScratch()
    {
        var session = Session.Create(Sid("cache-replace"));
        session.Append(new TurnStartEvent(1));
        session.Append(UserText("one"));
        session.Append(UserText("two"));

        var before = session.DeriveMessages();
        Assert.Equal(2, before.Count);

        var nodes = session.Surface.Nodes;
        // 补格：turn/start 不进表面，这里恰好两个可替换节点。
        Assert.Equal(2, nodes.Count);

        var replacement = new UserMessageEvent(
            Messages.CreateUserMessage(
                [new TextBlock("summary")],
                new OpaqueMessageSource(
                    "compact-checkpoint",
                    "{\"compactionId\":\"derived-cache-compaction\"}")))
        {
            SurfaceOp = SurfaceOp.Replace(nodes[0], nodes[1]),
            SourceEventSeqs = [nodes[0], nodes[1]],
        };
        session.Append(replacement);

        Assert.Single(session.DeriveMessages());
        AssertMatchesScratch(session);
        // 上游 `expect(beforeReplace).toHaveLength(2)`：之前持有的快照不增长也不缩短。
        Assert.Equal(2, before.Count);
        Assert.Equal("text:one", "text:" + Assert.IsType<TextBlock>(before[0].Content[0]).Text);
    }

    /// <summary>
    /// 上游 <c>:84</c>：每次 <c>DeriveMessages()</c> 都返回一份新数组，
    /// 后来追加的消息不会长进一份已被持有的快照；数组之间共享冻结的 Message 投影。
    /// </summary>
    [Fact]
    public void DeriveMessagesReturnsAFreshArrayPerCall()
    {
        var session = Session.Create(Sid("cache-snapshot"));
        session.Append(new TurnStartEvent(1));
        session.Append(UserText("one"));

        var first = session.DeriveMessages();
        session.Append(UserText("two"));
        var second = session.DeriveMessages();

        Assert.Single(first);
        Assert.Equal(2, second.Count);
        // 上游 `expect(second[0]).toBe(first[0])`（共享冻结投影）。
        Assert.Same(first[0], second[0]);
        // 补格：`Object.isFrozen` 的等价后果 —— 每次真的是一份新数组。
        Assert.NotSame(first, second);
        Assert.Equal("one", Assert.IsType<TextBlock>(first[0].Content[0]).Text);

        // 补格：再追加一次，first 仍不增长，且仍共享同一个投影。
        session.Append(UserText("three"));
        var third = session.DeriveMessages();
        Assert.Single(first);
        Assert.Equal(3, third.Count);
        Assert.Same(first[0], third[0]);
        Assert.NotSame(first, third);
    }
}
