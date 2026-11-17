namespace Dsh.AgentLoop.Tests;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// 子代理描述符的快照与折叠（上游 <c>packages/subagent/subagent/src/descriptor.ts</c>；
/// 判据 <c>packages/subagent/subagent/tests/service.spec.ts</c> 的
/// <c>describe('subagent descriptors')</c> 两条 <c>it</c>，其中第二条是 12 档 <c>it.each</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片与判重：</b> §448 尾主推荐量 <c>subagent/catalog.ts</c> 的
/// <c>subagentCatalogEntries</c>——它没有判据直呼（两条判据都经 <c>fold(events)</c> ＋
/// <c>subagentCatalogProjectionDefinition</c>）⇒ 只落 <c>wire.view</c> 那个纯函数是自造
/// 期望值、不选。改量同包 <c>descriptor.ts</c>：三条判据**全部直呼**，输入是
/// 「事件数组」与「描述符字典」两种纯值 ⇒ 零新增依赖。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> <c>SnapshotSubagentDescriptor</c>／<c>FoldSubagentDescriptor</c>／
/// <c>ParseSubagentDescriptor</c> 全仓零引用；
/// <c>ReleasedV0PayloadValidation.SubagentDescriptorValue</c> 是**格式迁移期**的载荷校验
/// （只认 version 3、按 V0 released schema 拒旧版本），与本条**不是同一观察点**：
/// 本条含「version 不符 ⇒ 返回 <see langword="null"/> 而不是抛」这条运行时分流。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// ① 上游判别联合 ⇒ 一个记录 ＋ <see cref="SubagentDescriptorMode"/> 两态；
/// ② 上游「键缺席」⇒ 本仓 <see langword="null"/>（判据断言 <c>null</c>）；
/// ③ 上游 <c>snapshotJsonValue</c> 判「能否无损 JSON 序列化」——
/// <see cref="JsonNode"/> 天生是 JSON 纯值、构造不出不可序列化的值 ⇒ 这条改钉成
/// 「快照是脱钩的深拷贝」（判据用改输入不影响快照来钉）；
/// ④ <c>fold</c> 只看**第一条**同类型事件（后面的不能改写已声明的组合）。
/// </para>
/// </remarks>
public sealed class SubagentDescriptorTests
{
    private static UnknownSessionEvent Event(JsonNode? payload) =>
        new(SubagentDescriptors.EventType, payload);

    private static JsonObject Json(string text) => (JsonObject)JsonNode.Parse(text)!;

    /// <summary>
    /// 一比一 <c>service.spec.ts:460</c>：缺席字段被省略、完整载荷可恢复、
    /// 不支持的版本被拒。
    /// </summary>
    [Fact]
    public void OmitsAbsentFieldsRecoversACompletePayloadAndRejectsUnsupportedVersions()
    {
        // 日志里没有该事件 ⇒ null。
        Assert.Null(SubagentDescriptors.Fold([]));

        // 最小 one-shot：label 缺席就保持 null。
        var minimal = Json("""
            {"version":3,"mode":"one-shot","provider":"spawn"}
            """);
        var folded = SubagentDescriptors.Fold([Event(minimal)]);
        Assert.NotNull(folded);
        Assert.Equal(SubagentDescriptors.Version, folded!.Version);
        Assert.Equal(SubagentDescriptorMode.OneShot, folded.Mode);
        Assert.Equal("spawn", folded.Provider);
        Assert.Null(folded.Label);

        // 带 label 的 one-shot。
        var labelled = Json("""
            {"version":3,"mode":"one-shot","provider":"spawn","label":"child work"}
            """);
        Assert.Equal("child work", SubagentDescriptors.Fold([Event(labelled)])!.Label);

        // snapshot 盖上版本号并强制续跑模式。
        var snapshot = SubagentDescriptors.Snapshot(new SubagentDescriptor
        {
            Provider = "spawn",
            Label = "child",
        });
        Assert.Equal(3, snapshot.Version);
        Assert.Equal(SubagentDescriptorMode.Continuable, snapshot.Mode);
        Assert.Equal("child", snapshot.Label);

        // 完整载荷：所有可选字段都在。
        var complete = Json("""
            {
              "version": 3,
              "mode": "continuable",
              "provider": "spawn",
              "label": "complete child",
              "agentProvider": "deepseek",
              "agentModel": "chat",
              "agentReasoningEffort": "high",
              "persona": "reviewer",
              "toolFilter": { "allow": ["read"], "deny": ["bash"] }
            }
            """);
        var recovered = SubagentDescriptors.Fold([Event(complete)])!;
        Assert.Equal(SubagentDescriptorMode.Continuable, recovered.Mode);
        Assert.Equal("complete child", recovered.Label);
        Assert.Equal("deepseek", recovered.AgentProvider);
        Assert.Equal("chat", recovered.AgentModel);
        Assert.Equal(new ReasoningEffortId("high"), recovered.AgentReasoningEffort);
        Assert.Equal("reviewer", recovered.Persona);
        Assert.NotNull(recovered.ToolFilter);
        Assert.Equal(["read"], recovered.ToolFilter!.Allow);
        Assert.Equal(["bash"], recovered.ToolFilter.Deny);

        // toolFilter 只给一侧时另一侧是 null（不是空数组）。
        var allowOnly = SubagentDescriptors.Fold([Event(Json("""
            {"version":3,"mode":"continuable","provider":"spawn","label":"l","toolFilter":{"allow":["read"]}}
            """))])!;
        Assert.Equal(["read"], allowOnly.ToolFilter!.Allow);
        Assert.Null(allowOnly.ToolFilter.Deny);

        var denyOnly = SubagentDescriptors.Fold([Event(Json("""
            {"version":3,"mode":"continuable","provider":"spawn","label":"l","toolFilter":{"deny":["bash"]}}
            """))])!;
        Assert.Null(denyOnly.ToolFilter!.Allow);
        Assert.Equal(["bash"], denyOnly.ToolFilter.Deny);

        // ⚠️ 版本不符 ⇒ **null**（不是抛）——这是本片最关键的分流。
        Assert.Null(SubagentDescriptors.Fold([Event(Json("""
            {"version":4,"provider":"spawn"}
            """))]));

        // 快照脱钩：改输入不影响已快照的值（上游 snapshotJsonValue 的等价后果）。
        var filter = new ToolRestriction(["read"], ["bash"]);
        var detachSource = new SubagentDescriptor { Provider = "spawn", Label = "x", ToolFilter = filter };
        var detached = SubagentDescriptors.Snapshot(detachSource);
        Assert.NotSame(filter, detached.ToolFilter);
    }

    /// <summary>
    /// 一比一 <c>service.spec.ts:520</c> 的 12 档 <c>it.each</c>：每档断言**逐字**消息。
    /// </summary>
    [Fact]
    public void RejectsAMalformedPayloadWithTheExactMessage()
    {
        (string Payload, string Message)[] cases =
        [
            ("\"invalid\"", "persisted subagent descriptor payload must be an object"),
            ("null", "persisted subagent descriptor payload must be an object"),
            ("[]", "persisted subagent descriptor payload must be an object"),
            ("""{"provider":"spawn"}""", "persisted subagent descriptor version must be a number"),
            ("""{"version":"1","provider":"spawn"}""", "persisted subagent descriptor version must be a number"),
            ("""{"version":3}""", "persisted subagent descriptor mode must be \"one-shot\" or \"continuable\""),
            ("""{"version":3,"mode":"later"}""", "persisted subagent descriptor mode must be \"one-shot\" or \"continuable\""),
        ];

        foreach (var (payload, message) in cases)
        {
            var error = Assert.Throws<SubagentDescriptorException>(
                () => SubagentDescriptors.Parse(JsonNode.Parse(payload)!));
            Assert.Equal(message, error.Message);
        }

        // provider 不是字符串。
        Assert.Equal(
            "persisted subagent descriptor provider must be a string",
            Assert.Throws<SubagentDescriptorException>(
                () => SubagentDescriptors.Parse(Json("""
                    {"version":3,"mode":"one-shot","provider":1}
                    """))).Message);

        // continuable 缺 label。
        Assert.Equal(
            "persisted subagent descriptor label must be a string",
            Assert.Throws<SubagentDescriptorException>(
                () => SubagentDescriptors.Parse(Json("""
                    {"version":3,"mode":"continuable","provider":"spawn"}
                    """))).Message);

        // 未知字段（payload 级）。
        Assert.Equal(
            "persisted subagent descriptor payload has unknown field \"extra\"",
            Assert.Throws<SubagentDescriptorException>(
                () => SubagentDescriptors.Parse(Json("""
                    {"version":3,"mode":"one-shot","provider":"spawn","extra":1}
                    """))).Message);

        // toolFilter 不是对象。
        Assert.Equal(
            "persisted subagent descriptor toolFilter must be an object",
            Assert.Throws<SubagentDescriptorException>(
                () => SubagentDescriptors.Parse(Json("""
                    {"version":3,"mode":"continuable","provider":"spawn","label":"l","toolFilter":1}
                    """))).Message);

        // toolFilter 两侧都缺席。
        Assert.Equal(
            "persisted subagent descriptor toolFilter must declare allow and/or deny",
            Assert.Throws<SubagentDescriptorException>(
                () => SubagentDescriptors.Parse(Json("""
                    {"version":3,"mode":"continuable","provider":"spawn","label":"l","toolFilter":{}}
                    """))).Message);

        // toolFilter.allow 不是字符串数组。
        Assert.Equal(
            "persisted subagent descriptor toolFilter.allow must be an array of strings",
            Assert.Throws<SubagentDescriptorException>(
                () => SubagentDescriptors.Parse(Json("""
                    {"version":3,"mode":"continuable","provider":"spawn","label":"l","toolFilter":{"allow":[1]}}
                    """))).Message);

        // 正对照：同一入口下合法载荷确实能读出来（否则「整条校验被废掉」也全绿）。
        var ok = SubagentDescriptors.Parse(Json("""
            {"version":3,"mode":"one-shot","provider":"spawn"}
            """));
        Assert.NotNull(ok);
        Assert.Equal("spawn", ok!.Provider);
    }

    /// <summary>
    /// 一比一 <c>descriptor.ts</c> 的核心纪律：只看**第一条**同类型事件。
    /// </summary>
    [Fact]
    public void FoldsOnlyTheFirstDescriptorEvent()
    {
        var first = Event(Json("""
            {"version":3,"mode":"one-shot","provider":"first"}
            """));
        var second = Event(Json("""
            {"version":3,"mode":"one-shot","provider":"second"}
            """));

        var folded = SubagentDescriptors.Fold([first, second]);
        Assert.Equal("first", folded!.Provider);

        // 正对照：反过来排就是 "second"（证明顺序真的被读，而不是固定取某个）。
        Assert.Equal("second", SubagentDescriptors.Fold([second, first])!.Provider);
    }
}
