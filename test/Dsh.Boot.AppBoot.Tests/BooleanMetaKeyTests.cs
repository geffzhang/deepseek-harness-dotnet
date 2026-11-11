namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Config;
using Dsh.Schema;

/// <summary>
/// 五个布尔 meta 键的「显式 <c>false</c>」（<c>C224</c> 的 §373 第四支）。
/// </summary>
/// <remarks>
/// <para>
/// <b>裁决者是上游 <c>vendor/schemastery/src/index.ts:390-398</c> 与
/// <c>packages/boot/app-boot/src/config-schema/projector.ts</c></b>：五个 setter
/// （<c>required</c>／<c>disabled</c>／<c>collapse</c>／<c>hidden</c>／<c>loose</c>）
/// 都接 <c>value</c> 并写 <c>schema.meta[key] = value</c>；<c>:411</c> 的 <c>copy</c>
/// <b>只跳过 <c>undefined</c></b>，所以显式 <c>false</c> 会写成
/// <c>x-cordis.hidden: false</c> 这样的键；<c>:216</c> 的 lazy 传播判断用
/// <c>Object.hasOwn(meta,key) &amp;&amp; !Object.hasOwn(next.meta,key)</c> 加
/// 布尔三键的 <c>!!meta[key]</c>；<c>:222</c> 的 <c>{ ...meta, ...next.meta }</c>
/// 按有键覆盖，内层显式 <c>false</c> 会盖掉外层的 <c>true</c>。
/// </para>
/// <para>
/// <b>⚠️ 第五次同款「设施齐备、缺一行接缝」。</b> 本仓五个工厂
/// <c>Required(bool)</c>／<c>Loose(bool)</c>／<c>Hidden(bool)</c>／
/// <c>Disabled(bool)</c>／<c>Collapse(bool)</c> 早已能写 <c>false</c>
/// （全仓零调用点），缺的只是 <c>SchemaMeta</c> 的显式键标记与三处读法。
/// 落码前投影器那句「布尔型只在为 true 时出现」是 §163 时点的错判，按 §337 保留作历史。
/// </para>
/// <para>
/// <b>本片只收这五个键。</b> <c>volatile</c> 不在上游布尔 setter 表
/// （只能用 <c>extra('volatile', …)</c> 写），本仓也没有显式 <c>false</c> 入口 ⇒
/// 按实测保持 <c>? true : null</c> 与 <c>||</c>，<b>不写假判据</b>；
/// 任意未知 meta 键、「抛非 <c>Error</c> 的 getter」与「声明不全的原生节点」
/// 逐格核完仍是真差，<c>C224</c> 因此保持 <c>gap</c>。
/// </para>
/// </remarks>
public sealed class BooleanMetaKeyTests
{
    private static readonly string[] CopiedKeys = ["hidden", "disabled", "collapse", "loose"];

    private static ConfigProjection Project(SchemaNode schema) => new SchemaProjector().Project(schema, "test");

    private static string Json(ConfigProjection result)
    {
        var root = new JsonMap();
        root.Set("schema", result.Schema);
        root.Set("definitions", result.Definitions);
        return JsonConfig.Dump(root);
    }

    private static JsonMap Cordis(ConfigProjection result) => Assert.IsType<JsonMap>(result.Schema["x-cordis"]);

    private static SchemaNode AllFalse() => SchemaNode.String()
        .Required(false).Loose(false).Hidden(false).Disabled(false).Collapse(false);

    private static SchemaNode AllTrue() => SchemaNode.String()
        .Required(true).Loose(true).Hidden(true).Disabled(true).Collapse(true);

    /// <summary>上游 <c>:411</c>：显式 false 照写，三档属性组合逐位对比。</summary>
    /// <remarks>
    /// <b>正对照是 true 档与「没写」档</b>：只判 false 档时，
    /// 「一律写一个 false」或「一律不写键」都可能蒙混；三档的键集合与值必须各不相同。
    /// <c>required</c> 不在 <c>:411</c> 的十键表里，它由 <c>acceptsMissing</c> 消费
    /// （<c>projector.ts:387</c> 的 <c>if (meta.required)</c>），所以只判它不写进
    /// <c>x-cordis</c>、且显式 false 与「没写」同形为 <c>Accepts</c>。
    /// </remarks>
    [Fact]
    public void AnExplicitFalseIsWrittenForEveryBooleanKeyInTheUpstreamTable()
    {
        var allFalse = Project(AllFalse());
        var cordis = Cordis(allFalse);
        Assert.Equal(CopiedKeys, cordis.Keys);
        foreach (var name in CopiedKeys)
        {
            Assert.False(Assert.IsType<bool>(cordis[name]));
        }

        Assert.False(cordis.ContainsKey("required"));
        Assert.Equal(MissingAcceptance.Accepts, allFalse.AcceptsMissing);
        Assert.Empty(allFalse.Limitations);

        var allTrue = Project(AllTrue());
        var trueCordis = Cordis(allTrue);
        foreach (var name in CopiedKeys)
        {
            Assert.True(Assert.IsType<bool>(trueCordis[name]));
        }

        Assert.Equal(MissingAcceptance.Rejects, allTrue.AcceptsMissing);

        var absent = Project(SchemaNode.String());
        Assert.False(absent.Schema.ContainsKey("x-cordis"));
        Assert.Equal(MissingAcceptance.Accepts, absent.AcceptsMissing);

        Assert.NotEqual(Json(allFalse), Json(allTrue));
        Assert.NotEqual(Json(allFalse), Json(absent));
    }

    /// <summary>上游 <c>:222</c> 的 <c>{ ...meta, ...next.meta }</c>：按有键覆盖。</summary>
    /// <remarks>
    /// <b>三档方向各不相同</b>：内层显式 false 要盖掉外层 true／
    /// 内层显式 true 要盖掉外层 false／内层没写键时外层必须照旧生效。
    /// 只判一档时「一律覆盖」或「一律保留」都全绿。
    /// <c>required</c> 不在键表里，用 <c>AcceptsMissing</c> 读合并结果。
    /// ⚠️ **三档都避开 <c>Loose(true)</c>**：上游 <c>:198</c> 的 lazy loose fallback
    /// 会在合并之前 <c>break</c>，那一支里 <c>x-cordis</c> 根本不在根上；
    /// 按 §198「这一刻没有落差就换落点」，不假判它。
    /// </remarks>
    [Fact]
    public void AMergedInnerFalseOverridesAnOuterTrueWhicheverSetterWroteIt()
    {
        var keys = new[] { "hidden", "disabled", "collapse" };

        var a = Project(SchemaNode.Lazy(() => SchemaNode.String()
                .Required(false).Hidden(false).Disabled(false).Collapse(false))
            .Required(true).Hidden(true).Disabled(true).Collapse(true));
        var ca = Cordis(a);
        Assert.Equal(keys, ca.Keys);
        foreach (var name in keys)
        {
            Assert.False(Assert.IsType<bool>(ca[name]));
        }

        Assert.Equal(MissingAcceptance.Accepts, a.AcceptsMissing);
        Assert.Empty(a.Limitations);

        var b = Project(SchemaNode.Lazy(() => SchemaNode.String()
                .Required(true).Hidden(true).Disabled(true).Collapse(true))
            .Required(false).Hidden(false).Disabled(false).Collapse(false));
        var cb = Cordis(b);
        Assert.Equal(keys, cb.Keys);
        foreach (var name in keys)
        {
            Assert.True(Assert.IsType<bool>(cb[name]));
        }

        Assert.Equal(MissingAcceptance.Rejects, b.AcceptsMissing);

        var c = Project(SchemaNode.Lazy(() => SchemaNode.String())
            .Hidden(true).Disabled(true).Collapse(true));
        var cc = Cordis(c);
        Assert.Equal(keys, cc.Keys);
        foreach (var name in keys)
        {
            Assert.True(Assert.IsType<bool>(cc[name]));
        }

        Assert.Equal(MissingAcceptance.Accepts, c.AcceptsMissing);
        Assert.NotEqual(Json(a), Json(b));
        Assert.NotEqual(Json(a), Json(c));
    }

    /// <summary>上游 <c>:216</c>：内层显式 false 算「有键」，不误报传播 limitation。</summary>
    /// <remarks>
    /// 上游条件是 <c>Object.hasOwn(meta,key) &amp;&amp; !Object.hasOwn(next.meta,key)
    /// &amp;&amp; !!meta[key]</c>。<b>三档逐位</b>：<c>required</c> 的内层显式 false／
    /// 内层没写键／外层显式 false。否定断言必须配成功路径正对照，
    /// 否则「把整条传播判断废掉」也全绿。
    /// ⚠️ **<c>loose</c> 那一格按实测不判**：外层 <c>Loose(true)</c> 会走
    /// <c>:198</c> 的 lazy loose fallback、<c>:216</c> 不可达；外层 <c>Loose(false)</c>
    /// 又因 <c>!!meta[key]</c> 恒不报 ⇒ 没有可观察落差（§368 M6 同款）。
    /// </remarks>
    [Fact]
    public void AnInnerExplicitFalseSilencesTheLazyPropagationLimitation()
    {
        const string propagation = "lazy metadata propagation may affect shared schemas";

        var requiredFalse = Project(SchemaNode.Lazy(() => SchemaNode.String().Required(false)).Required(true));
        Assert.Empty(requiredFalse.Limitations);
        Assert.Equal(MissingAcceptance.Accepts, requiredFalse.AcceptsMissing);

        var requiredAbsent = Project(SchemaNode.Lazy(() => SchemaNode.String()).Required(true));
        Assert.Contains(propagation, string.Join(" ", requiredAbsent.Limitations), StringComparison.Ordinal);
        Assert.Equal(MissingAcceptance.Unknown, requiredAbsent.AcceptsMissing);

        var outerFalse = Project(SchemaNode.Lazy(() => SchemaNode.String()).Required(false));
        Assert.Empty(outerFalse.Limitations);

        Assert.NotEqual(Json(requiredFalse), Json(requiredAbsent));
    }

    /// <summary>键表顺序按上游字面量钉；<c>volatile</c> 不在 setter 表这一边界也要看得出。</summary>
    /// <remarks>
    /// <b>§370 教训</b>：判据跟着生产常量改名会集体假绿，所以这里直接写
    /// <c>projector.ts:411</c> 的键名与顺序。造一个不触发 limitation 的形状
    /// （<c>loose</c>／<c>volatile</c> 都不写），逐位对撞前八键。
    /// <c>Volatile()</c> 只能写 <c>true</c>，显式 false 无入口 ⇒ 只判它在键表里照写，
    /// 不假装判它「能写 false」（如实留 <c>C224</c>）。
    /// </remarks>
    [Fact]
    public void TheBooleanKeyNamesFollowTheUpstreamLiteralTableAndVolatileStaysOutsideIt()
    {
        var ordered = Project(SchemaNode.String()
            .Role("credential-ref")
            .Extra("x")
            .Hidden(true)
            .Disabled(true)
            .Collapse(true)
            .Link("https://example.com")
            .Comment("note")
            .Badges("badge"));
        Assert.Equal(
            new[] { "role", "extra", "hidden", "disabled", "collapse", "link", "comment", "badges" },
            Cordis(ordered).Keys);

        var volatileNode = Project(SchemaNode.String().Volatile());
        Assert.True(Assert.IsType<bool>(Cordis(volatileNode)["volatile"]));

        var plain = Project(SchemaNode.String().Hidden(false));
        Assert.Equal(new[] { "hidden" }, Cordis(plain).Keys);
        Assert.False(Assert.IsType<bool>(Cordis(plain)["hidden"]));
    }
}
