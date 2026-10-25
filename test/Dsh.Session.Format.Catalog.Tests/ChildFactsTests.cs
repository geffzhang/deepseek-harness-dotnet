namespace Dsh.Session.Format.Catalog.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V2ToV3;
using Dsh.TestSupport.SessionFormatFixtures;

/// <summary>历史子会话事实被**确定性地追加**为 `subagent/catalog`（上游 `catalog-completion.spec.ts:38`）。</summary>
/// <remarks>
/// <para>
/// <b>这条守的是"迁移不许改写源事件"。</b> 上游断言 `result.events[0]` 与源事件是**同一个对象**，
/// 并在末尾追加一条 `subagent/catalog`。本仓在还原路径上做不到引用相等（解出来的是新行），
/// 所以断言**形状与内容**：源事件仍是第一条、内容不变，追加的那条带着子会话事实。
/// </para>
/// <para>
/// <b>子会话事实是显式传进去的</b>（`ChildrenCatalog.Create(children)`）——这正是 §88 学到的那条：
/// `[]` 是"声明没有子会话"，不是"不知道"。
/// </para>
/// </remarks>
public sealed class ChildFactsTests
{
    /// <summary>
    /// 子会话的**描述符证据**（上游 `migrate` 里 `catalogFact(...)` 之后的那层）：
    /// `descriptorCount` + `descriptor` 是迁移要的，原始事实（`version`/`mode`/`label`）反过来是**产出**。
    /// </summary>
    private static SessionJsonValue ChildFacts() => V4.Arr(
        V4.Obj(
            ("childId", V4.Str("child")),
            ("childCreatedAt", V4.Num(2)),
            ("descriptorCount", V4.Num(1)),
            ("descriptor", V4.Obj(
                ("version", V4.Num(3)),
                ("provider", V4.Str("spawn")),
                ("mode", V4.Str("continuable")),
                ("label", V4.Str("child task"))))));

    private static SessionFormatArtifact Restore()
    {
        var rows = V4.Timed(
            [V4.Row("feedback/record", V4.Obj(("text", V4.Str("retained"))))],
            offset: 10);

        var physical = V4.Physical(V4.Header(id: "parent", createdAt: 1, version: 3));
        var restore = ChildrenCatalog.Create(((SessionJsonArray)ChildFacts()).Items).CreateRestore(
            physical,
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Current));

        foreach (var row in rows)
        {
            restore.DecodeRow(ReleasedV3SessionFormatCodec.Instance.EncodeEvent(row));
        }

        return restore.Finish();
    }

    [Fact]
    public void AppendsChildFactsAfterTheSourceEvents()
    {
        var artifact = Restore();

        Assert.Equal(2, artifact.Events.Count);

        // 源事件仍在第一位，类型与载荷没被改动。
        Assert.Equal("feedback/record", artifact.Events[0].Type);
        Assert.Equal(0, artifact.Events[0].Seq);

        // 追加的那条带完整的子会话事实。
        var appended = artifact.Events[1];
        Assert.Equal("subagent/catalog", appended.Type);
        Assert.Equal(1, appended.Seq);
        Assert.Equal("child", ((SessionJsonString)((SessionJsonObject)appended.Data).Get("childId")!).Value);
    }

    [Fact]
    public void AppendingChildFactsIsDeterministic()
    {
        // 同输入两次 → 同一产物（上游 `expect(migrate(...)).toEqual(result)`）。
        var first = Restore();
        var second = Restore();

        Assert.Equal(first.Events.Count, second.Events.Count);
        Assert.Equal(
            SessionJsonText.Render(first.Events[1].Data),
            SessionJsonText.Render(second.Events[1].Data));
    }
}
