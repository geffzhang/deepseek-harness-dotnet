namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Boot.AppBoot;
using Dsh.Schema;

/// <summary>
/// <c>default</c> 这个 meta 键「写没写过」与「值是不是 null」是两件事（<c>C224</c> 的 §367 收口）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游裁决者是 <c>projector.ts:385</c> 与 <c>:216</c>：</b>
/// <c>meta.default === undefined ? undefined : annotation(meta.default, 'default')</c>
/// —— 键在不在取决于有没有写过，值完全可以是 <c>null</c>；
/// lazy 合并判的是 <c>Object.hasOwn(meta,key) &amp;&amp; !Object.hasOwn(next.meta,key)</c>，
/// 也是「有没有这个键」。旧版本仓两处都用「值是不是 null／非默认」近似，
/// 于是「显式写成默认值」这一格方向往保守倒。
/// </para>
/// <para>
/// <b>§361 同款、只加一格显式标记。</b> <see cref="SchemaMeta.DefaultPresent"/>
/// 把「写过」显式记下来，<see cref="SchemaMeta.HasDefault"/> 是唯一读法；
/// 全仓 <c>SchemaMeta</c> 构造点一处不改（可选参数带默认值），
/// 只有真的写过 <c>default</c> 的四个天然默认值工厂与 <c>Default()</c> 置位。
/// </para>
/// <para>
/// <b>⚠️ 这四条只收 <c>default</c> 这一支。</b> 其余 meta 键的「没写 vs 写成默认值」、
/// 本地化 <c>description</c>、<c>badges</c>、<c>role</c> 第二参数仍不可表达，
/// <c>C224</c> 因此保持 <c>gap</c>（本片只追加【§367 更正】）。
/// ⚠️ **§368 时效标注**：上面的「本地化 <c>description</c>、<c>badges</c> 仍不可表达」
/// 是 §367 时点的快照，按 §337 保留作历史。§368 已把这两支收进
/// <c>LocalizedDescriptionTests</c>；其余 meta 键的键位图、<c>role</c> 第二参数、
/// 任意 meta 键与两条畸形输入仍不可表达，<c>C224</c> 仍保持 <c>gap</c>。
/// ⚠️ **§372 时效标注**：上面把「<c>role</c> 第二参数」列成不可表达，是 §163 时点的快照，
/// 按 §337 保留作历史。§372 已收口这一支：上游 <c>vendor/schemastery/src/index.ts:464</c>
/// 的 <c>role(role, extra)</c> 写的就是 <c>meta.extra</c>，而本仓 <c>SchemaMeta.Extra</c>、
/// <c>SchemaNode.Extra(object?)</c> 与投影器搬运 <c>extra</c> 那一行三件齐备却零消费者；
/// <c>Role(string, object?)</c> 接上第二参数、<c>SchemaMeta.ExtraPresent</c> 让 lazy 合并
/// 按有键覆盖，落点见 <c>RoleExtraTests</c>。⚠️ 逐格重判同批候选：
/// <c>extra('default', …)</c> 的 <c>default</c> 一格在本仓由 <c>Default(object?)</c> 表达
/// （入口名不同、可观察形状相同）；其余 meta 键的键位图、布尔键「内层显式写 false」、
/// 「抛非 <c>Error</c> 的 getter」与「声明不全的原生节点」仍是真差，
/// <c>C224</c> **仍保持 <c>gap</c>**。
/// </para>
/// ⚠️ **§373 时效标注**：上面把「布尔键『内层显式写 false』／其余 meta 键的键位图」
/// 整条列成不可表达，是 §163–§372 的时点快照，按 §337 保留作历史。
/// §373 已收口五个布尔键（<c>required</c>／<c>loose</c>／<c>hidden</c>／
/// <c>disabled</c>／<c>collapse</c>）：上游 <c>vendor/schemastery/src/index.ts:390-398</c>
/// 的 setter 能写显式 <c>false</c>，<c>projector.ts:411</c> 的 <c>copy</c> 只跳过
/// <c>undefined</c>，<c>:216</c>／<c>:222</c> 按 <c>Object.hasOwn</c> 判；
/// <c>SchemaMeta</c> 加五格显式键标记，<c>Copy</c>／<c>MergeMeta</c>／
/// <c>PropagatesMetadata</c> 三处改判，落点见 <c>BooleanMetaKeyTests</c>。
/// ⚠️ <c>volatile</c> 不在上游 setter 表、本仓无显式 <c>false</c> 入口，按实测不动；
/// 任意未知 meta 键、非 Error getter、声明不全的原生节点仍是真差，
/// <c>C224</c> **仍保持 <c>gap</c>**。
/// </remarks>
public sealed class ExplicitDefaultKeyTests
{
    private static ConfigProjection Project(SchemaNode schema) =>
        new SchemaProjector().Project(schema, "test");

    private static Dictionary<string, SchemaNode> Decl(params (string Name, SchemaNode Schema)[] entries)
    {
        var map = new Dictionary<string, SchemaNode>(StringComparer.Ordinal);
        foreach (var (name, schema) in entries)
        {
            map[name] = schema;
        }

        return map;
    }

    /// <summary>显式 <c>null</c> 要写出 <c>default: null</c>；没写不写键；写了值写值。</summary>
    /// <remarks>
    /// <b>三档必须各自跑完并对比。</b> 只判「显式 null 有键」时，
    /// 把「有值就写」改成「一律写」也全绿；只判「没写不写键」时，
    /// 把整个写出废掉也全绿。期望值逐字照上游 <c>annotation</c> 的形状。
    /// </remarks>
    [Fact]
    public void WritesADefaultKeyForAnExplicitNullDefault()
    {
        var explicitNull = Project(SchemaNode.String().Default(null));
        var absent = Project(SchemaNode.String());
        var withValue = Project(SchemaNode.String().Default("x"));

        Assert.True(explicitNull.Schema.ContainsKey("default"));
        Assert.Null(explicitNull.Schema["default"]);

        Assert.False(absent.Schema.ContainsKey("default"));

        Assert.True(withValue.Schema.ContainsKey("default"));
        Assert.Equal("x", Assert.IsType<string>(withValue.Schema["default"]));
    }

    /// <summary>正对照：写得出 <c>default: null</c> 之后，缺席语义一点都不能变。</summary>
    /// <remarks>
    /// 上游 <c>:389</c> 是 <c>meta.default == null</c>（<c>null</c> 与 <c>undefined</c> 同一支），
    /// 所以 <c>acceptsMissing</c> 与「没有 limitation」都不该因为这一格而改变。
    /// 少了这条，"把 acceptsMissing 的分支也一起改成按键判" 会一路绿到底。
    /// </remarks>
    [Fact]
    public void AnExplicitNullDefaultStillAcceptsMissingValues()
    {
        foreach (var schema in new[]
        {
            SchemaNode.String(),
            SchemaNode.String().Default(null),
            SchemaNode.String().Default("x"),
        })
        {
            var result = Project(schema);
            Assert.Equal(MissingAcceptance.Accepts, result.AcceptsMissing);
            Assert.Empty(result.Limitations);
        }
    }

    /// <summary>lazy 合并时，内层「写过这个键」要盖住外层的值，哪怕值是 <c>null</c>。</summary>
    /// <remarks>
    /// 上游是 <c>{ ...meta, ...next.meta }</c>：内层有键就覆盖，与值无关。
    /// 旧版 <c>inner.Default ?? outer.Default</c> 会把「用户明确写了 null」悄悄换成外层的
    /// <c>"outer"</c>——一次静默的配置改写。
    /// </remarks>
    [Fact]
    public void AMergedInnerDefaultKeyWinsOverTheOuterValue()
    {
        var innerExplicitNull = SchemaNode.String().Default(null);
        var merged = Project(SchemaNode.Lazy(() => innerExplicitNull).Default("outer"));

        Assert.True(merged.Schema.ContainsKey("default"));
        Assert.Null(merged.Schema["default"]);

        // 正对照：内层显式写了另一个值时，合并结果用内层那个值（不是"一律用外层"）。
        // ⚠️ 探针实测四档 + 旧写法对比：内层**完全没写** default 的那一档会触发
        // `lazy metadata propagation` limitation、投影走保守路径不带 default 键，
        // 落码前后同形 ⇒ 那是既有行为，不拿它当本片判据（按实测写形状，不照抄预期）。
        var innerValue = SchemaNode.String().Default("inner");
        var innerWins = Project(SchemaNode.Lazy(() => innerValue).Default("outer"));
        Assert.True(innerWins.Schema.ContainsKey("default"));
        Assert.Equal("inner", Assert.IsType<string>(innerWins.Schema["default"]));
    }

    /// <summary>lazy 元数据传播按「有没有键」判，不按「值是不是默认」判。</summary>
    /// <remarks>
    /// 上游 <c>projector.ts:216</c> 的 <c>!Object.hasOwn(next.meta,key)</c>：
    /// 内层显式写成默认值时**不**报 limitation。旧版本仓看的是
    /// <c>inner.Default is null</c>，于是把「写了 null」误当成「没写」多报一条。
    /// </remarks>
    [Fact]
    public void LazyMetadataPropagationUsesKeyPresenceNotDefaultness()
    {
        var withKey = SchemaNode.String().Default(null);
        var keyed = Project(SchemaNode.Object(Decl(
            ("first", SchemaNode.Lazy(() => withKey).Default("outer")),
            ("later", withKey))));
        Assert.DoesNotContain(
            "metadata propagation",
            string.Join(" ", keyed.Limitations),
            StringComparison.Ordinal);

        // 正对照：内层确实没写这个键时仍要报（挡"把整条传播判断废掉"）。
        var bare = SchemaNode.String();
        var keyless = Project(SchemaNode.Object(Decl(
            ("first", SchemaNode.Lazy(() => bare).Default("outer")),
            ("later", bare))));
        Assert.Contains(
            "metadata propagation",
            string.Join(" ", keyless.Limitations),
            StringComparison.Ordinal);
    }
}
