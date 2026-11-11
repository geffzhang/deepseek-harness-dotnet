namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Config;
using Dsh.Schema;

/// <summary>
/// <c>role(name, args)</c> 的第二参数（<c>C224</c> 的 §372 第三支）。
/// </summary>
/// <remarks>
/// <para>
/// <b>裁决者是上游 <c>vendor/schemastery/src/index.ts:464</c> 与
/// <c>tests/schemastery-json-schema.spec.ts</c></b>：
/// <c>role(role, extra)</c> 写的是 <c>schema.meta = { ...schema.meta, role, extra }</c>，
/// <b>第二参数就是 <c>meta.extra</c></b>，而且不传也把这个键写成 <c>undefined</c>；
/// <c>projector.ts:411</c> 的固定键表把 <c>role</c>／<c>extra</c> 一起搬进 <c>x-cordis</c>，
/// <c>projector.ts:216</c> 与 <c>:222</c> 的 lazy 合并按「有没有键」覆盖。
/// 上游判据是 <c>:317</c>（<c>role('credential-ref', { source: 'environment' })</c>）、
/// <c>:325</c>／<c>:326</c>（<c>'ms'</c>／<c>'secret'</c>）与
/// <c>:522</c>（<c>role('custom', { render })</c> 只记一条 omission、回调不许执行）。
/// </para>
/// <para>
/// <b>⚠️ 这不是「补一段能力」，是接一条装载接缝。</b> 落码前
/// <c>SchemaMeta.Extra</c>／<c>SchemaNode.Extra(object?)</c>／投影器的
/// <c>Copy("extra", …)</c> 三件齐备却零消费者；探针实测
/// <c>.Role("credential-ref").Extra(...)</c> 早就能写出两键。旧 decision 把
/// 「<c>role</c> 第二参数」列成不可表达，是 §163 时点的快照。
/// </para>
/// <para>
/// <b>本片只收这一支。</b> <c>extra('default', …)</c> 的 <c>default</c> 一格在本仓
/// 由 <c>Default(object?)</c> 表达（入口名不同、可观察形状相同）；其余 meta 键的键位图、
/// 布尔键「内层显式写 false」、「抛非 <c>Error</c> 的 getter」与「声明不全的原生节点」
/// 逐格核完仍是真差，<c>C224</c> 因此保持 <c>gap</c>。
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
public sealed class RoleExtraTests
{
    private static ConfigProjection Project(SchemaNode schema) => new SchemaProjector().Project(schema, "test");

    private static IReadOnlyDictionary<string, object?> Table(params (string Key, object? Value)[] entries)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            map[key] = value;
        }

        return map;
    }

    private static string Json(ConfigProjection result)
    {
        var root = new JsonMap();
        root.Set("schema", result.Schema);
        root.Set("definitions", result.Definitions);
        return JsonConfig.Dump(root);
    }

    private static JsonMap Cordis(ConfigProjection result) => Assert.IsType<JsonMap>(result.Schema["x-cordis"]);

    private static bool Accepts(ConfigProjection result, object? value)
    {
        var definitions = result.Definitions.Copy();
        definitions.Set("loaderExpression", SchemaProjector.LoaderExpressionSchema);

        var document = new JsonMap();
        document.Set("$defs", definitions);
        document.Set("allOf", new List<object?> { result.Schema });
        return JsonSchemaMatch.Matches(document, value);
    }

    /// <summary>上游 <c>:317</c>：第二参数逐字落在 <c>x-cordis.extra</c>，且是深拷。</summary>
    /// <remarks>
    /// <b>独立 oracle</b>：期望值全部抄上游字面量，不从生产常量读；再用另一条入口
    /// （<c>Extra</c>）造同一份 meta 逐位对撞，钉「第二参数写的就是 <c>meta.extra</c>」。
    /// <b>正对照是不带第二参数</b>：少了它，「一律写一份空 extra」也全绿。
    /// </remarks>
    [Fact]
    public void ASecondRoleArgumentReachesTheUpstreamExtraKey()
    {
        var source = Table(("source", "environment"));
        var withExtra = Project(SchemaNode.String().Role("credential-ref", source));
        var cordis = Cordis(withExtra);

        // 位置也是判据：projector.ts:411 的键表里 role 排在 extra 之前。
        Assert.Equal(new[] { "role", "extra" }, cordis.Keys);
        Assert.Equal("credential-ref", Assert.IsType<string>(cordis["role"]));
        var extra = Assert.IsType<JsonMap>(cordis["extra"]);
        Assert.Equal(new[] { "source" }, extra.Keys);
        Assert.Equal("environment", Assert.IsType<string>(extra["source"]));
        Assert.NotSame(source, extra);
        Assert.Empty(withExtra.Limitations);

        var bySeparateEntry = Project(SchemaNode.String().Role("credential-ref").Extra(source));
        Assert.Equal(Json(withExtra), Json(bySeparateEntry));

        var without = Project(SchemaNode.String().Role("credential-ref"));
        var plain = Cordis(without);
        Assert.Equal(new[] { "role" }, plain.Keys);
        Assert.Equal("credential-ref", Assert.IsType<string>(plain["role"]));
        Assert.False(plain.ContainsKey("extra"));
        Assert.NotEqual(Json(withExtra), Json(without));
    }

    /// <summary>上游 <c>:522</c>：不可表示的第二参数只记一条 omission、不执行回调。</summary>
    /// <remarks>
    /// 上游用 <c>vi.fn()</c>；本仓用 <c>Func&lt;string&gt;</c>（<c>JsonValue</c> 对
    /// Delegate 直接抛、不会 invoke），计数器钉「确实没执行」。
    /// <b>成功路径正对照</b>：可表示的第二参数照写、零 limitations，
    /// 否则「把整支投影废掉」也全绿；<c>accepts</c> 两档是上游同一条 <c>it</c> 的成功路径。
    /// </remarks>
    [Fact]
    public void AnUnrepresentableRoleExtraIsOmittedWithoutExecutingItsCallback()
    {
        var calls = 0;
        Func<string> render = () =>
        {
            calls++;
            return "DO_NOT_CALL_RENDER";
        };

        var result = Project(SchemaNode.String()
            .Default("value")
            .Description("Field label")
            .Role("custom", Table(("render", render))));

        var cordis = Cordis(result);
        Assert.Equal("custom", Assert.IsType<string>(cordis["role"]));
        Assert.False(cordis.ContainsKey("extra"));
        Assert.Contains(
            "extra: annotation omitted",
            string.Join(" ", result.Limitations),
            StringComparison.Ordinal);
        Assert.Equal(0, calls);
        Assert.DoesNotContain("DO_NOT_CALL_RENDER", Json(result), StringComparison.Ordinal);
        Assert.Equal("Field label", Assert.IsType<string>(result.Schema["description"]));
        Assert.True(Accepts(result, "value"));
        Assert.False(Accepts(result, 3.0));

        var fine = Project(SchemaNode.String().Role("custom", Table(("render", "fine"))));
        Assert.True(Cordis(fine).ContainsKey("extra"));
        Assert.Empty(fine.Limitations);
        Assert.Equal(0, calls);
    }

    /// <summary>上游 <c>:222</c> 的 <c>{ ...meta, ...next.meta }</c>：extra 按有键覆盖。</summary>
    /// <remarks>
    /// <b>这是 <c>ExtraPresent</c> 唯一真正有牙齿的观察面</b>：单项投影里
    /// 「写过键但值是 null」与「没写键」都产出「不写 <c>x-cordis.extra</c>」，
    /// 只有 lazy 合并能把两者分开。<b>三档方向各不相同</b>：内层不带第二参数要清掉外层、
    /// 内层带第二参数要用内层值、内层没写 role 则外层照旧生效；
    /// 只判其中一档时「一律覆盖」或「一律保留」都能全绿。
    /// </remarks>
    [Fact]
    public void AMergedRoleClearsAnOuterExtraWhicheverArgumentItHas()
    {
        var outer = Table(("source", "outer"));
        var inner = Table(("source", "inner"));

        var cleared = Project(SchemaNode.Lazy(() => SchemaNode.String().Role("inner")).Extra(outer));
        var a = Cordis(cleared);
        Assert.Equal(new[] { "role" }, a.Keys);
        Assert.Equal("inner", Assert.IsType<string>(a["role"]));
        Assert.DoesNotContain("outer", Json(cleared), StringComparison.Ordinal);

        var replaced = Project(SchemaNode.Lazy(() => SchemaNode.String().Role("inner", inner)).Extra(outer));
        var bExtra = Assert.IsType<JsonMap>(Cordis(replaced)["extra"]);
        Assert.Equal("inner", Assert.IsType<string>(bExtra["source"]));
        Assert.DoesNotContain("outer", Json(replaced), StringComparison.Ordinal);

        var kept = Project(SchemaNode.Lazy(() => SchemaNode.String()).Extra(outer));
        var cExtra = Assert.IsType<JsonMap>(Cordis(kept)["extra"]);
        Assert.Equal("outer", Assert.IsType<string>(cExtra["source"]));
        Assert.False(Cordis(kept).ContainsKey("role"));

        Assert.NotEqual(Json(cleared), Json(replaced));
        Assert.NotEqual(Json(cleared), Json(kept));
    }

    /// <summary>键名按上游字面量钉，显式 <c>null</c> 与「没写」同形。</summary>
    /// <remarks>
    /// <b>§370 教训</b>：判据若跟着生产常量改名会集体假绿，所以这里直接写
    /// <c>"role"</c>／<c>"extra"</c> 与上游 <c>:325</c>／<c>:326</c> 的字面量。
    /// 上游 <c>copy</c> 的 <c>value === undefined</c> 分支不写键；
    /// 否定断言配 T1 的成功路径（有值那一档确实写出 <c>extra</c>）。
    /// </remarks>
    [Fact]
    public void TheExtraKeyNameMatchesTheUpstreamLiteralAndAnExplicitNullStaysAbsent()
    {
        var written = Project(SchemaNode.String().Role("credential-ref", Table(("source", "environment"))));
        Assert.True(Cordis(written).ContainsKey("extra"));
        Assert.True(Cordis(written).ContainsKey("role"));

        var explicitNull = Project(SchemaNode.String().Role("credential-ref", null));
        Assert.False(Cordis(explicitNull).ContainsKey("extra"));
        Assert.Equal(new[] { "role" }, Cordis(explicitNull).Keys);
        Assert.Empty(explicitNull.Limitations);
        Assert.NotEqual(Json(written), Json(explicitNull));

        Assert.Equal(
            "ms",
            Assert.IsType<string>(Cordis(Project(SchemaNode.Natural().Role("ms").Default(100.0)))["role"]));
        Assert.Equal(
            "secret",
            Assert.IsType<string>(Cordis(Project(SchemaNode.String().Role("secret")))["role"]));
    }
}
