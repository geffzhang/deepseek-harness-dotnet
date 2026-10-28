namespace Dsh.Boot.AppBoot.Tests;

using Dsh.Config;

/// <summary>
/// <see cref="JsonMap"/> 的判据：顺序是契约、<c>null</c> 与"没有这个键"是两件事、子树共用不复制。
/// </summary>
/// <remarks>
/// <para>
/// <b>这三条都不是"实现细节"。</b> 这一层的输出最终要逐字节比对
/// （<c>--dump-config-schema</c> 打出来的 JSON 文档），键序进输出；而"有键但是 null"
/// 与"没有这个键"在 JSON 里是两个不同的文档（上游 <c>Object.hasOwn</c> 判的正是前者）。
/// 子树共用则决定"同一个 schema 节点出现两次时是不是同一个对象"——投影器的缓存靠这一条。
/// </para>
/// <para>
/// <b>⚠️ 与 JS 的差别要说清</b>：JS 的对象是原型链上的字典，键序规则是"字符串键按插入顺序、
/// 整数样子的键排在最前"。本仓没有整数键语序那一层——投影产出的键全是
/// <c>properties</c> / <c>title</c> / <c>$ref</c> 这种，没有纯数字键。差异登记在 <c>C224</c>。
/// </para>
/// </remarks>
public class JsonMapTests
{
    /// <summary>按下标赋值不改变已有键的位置，新键排到最后。</summary>
    /// <remarks>
    /// <b>这是 JS <c>obj[k] = v</c> 的语义</b>，也是投影器满篇 <c>result.properties = …</c> 依赖的东西。
    /// 若实现成"删掉再插入"，键序会悄悄变——而键序进输出。
    /// </remarks>
    [Fact]
    public void KeepsAPositionWhenAKeyIsAssignedTwice()
    {
        var map = new JsonMap();
        map.Set("title", "first");
        map.Set("type", "string");
        map.Set("title", "second");

        Assert.Equal(["title", "type"], map.Keys);
        Assert.Equal("second", map["title"]);
    }

    /// <summary>"有键且值为 null" 与 "没有这个键" 是两件事。</summary>
    /// <remarks>
    /// 上游 <c>Object.hasOwn(result, key)</c> 判的是"键在不在"，而不是"值是不是 null"。
    /// 用 <c>map[key] is not null</c> 代替它，会让 <c>description: null</c> 被当成"没有描述"
    /// 而漏进 <c>anyOf</c> 的注解搬移。
    /// </remarks>
    [Fact]
    public void DistinguishesAPresentNullFromAnAbsentKey()
    {
        var map = new JsonMap();
        map.Set("default", null);

        Assert.True(map.ContainsKey("default"));
        Assert.True(map.TryGet("default", out var value));
        Assert.Null(value);

        Assert.False(map.ContainsKey("description"));
        Assert.False(map.TryGet("description", out _));
        Assert.Null(map["description"]);
    }

    /// <summary>删键之后剩下的保持原序；重新插入的键排在最后。</summary>
    /// <remarks>
    /// <b>这一条是在钉<q>不要用 <see cref="Dictionary{TKey,TValue}"/> 的"恰好保序"</q>。</b>
    /// <c>Dictionary</c> 删键会留下空槽，下一次插入会**复用那个槽位**——于是"删了 b 再加 b"
    /// 在 <c>Dictionary</c> 上碰巧还是原位置，在 JS 上则排到最后。两种行为都能让"顺序看起来对"，
    /// 只有把两个动作连起来测才分得清。
    /// </remarks>
    [Fact]
    public void AppendsAKeyThatIsInsertedAfterBeingRemoved()
    {
        var map = new JsonMap();
        map.Set("a", 1);
        map.Set("b", 2);
        map.Set("c", 3);

        Assert.True(map.Remove("b"));
        Assert.Equal(["a", "c"], map.Keys);

        map.Set("b", 4);
        Assert.Equal(["a", "c", "b"], map.Keys);
    }

    /// <summary>删掉一个不存在的键返回 <see langword="false"/>，什么也不改。</summary>
    [Fact]
    public void ReportsWhetherAKeyWasActuallyRemoved()
    {
        var map = new JsonMap();
        map.Set("a", 1);

        Assert.False(map.Remove("missing"));
        Assert.Equal(["a"], map.Keys);
    }

    /// <summary>浅拷贝：键序一致，子对象是**同一个**对象。</summary>
    /// <remarks>
    /// <b>这条判的是"共用"而不是"相等"。</b> 上游是 <c>{ ...schema }</c>，子对象不复制；
    /// 投影器靠这个让"同一个 schema 节点出现两次"在输出里也是同一个对象（缓存命中），
    /// 深拷贝会让它变成两份，虽然 JSON 文本一样，但缓存与后续改写就分岔了。
    /// </remarks>
    [Fact]
    public void CopiesShallowlySoChildrenStayShared()
    {
        var child = new JsonMap();
        child.Set("type", "string");
        var map = new JsonMap();
        map.Set("properties", child);
        map.Set("title", "t");

        var copy = map.Copy();
        copy.Set("title", "changed");

        Assert.Equal(["properties", "title"], copy.Keys);
        Assert.Same(child, copy["properties"]);
        Assert.Same(child, map["properties"]);
        Assert.Equal("t", map["title"]);
    }

    /// <summary>构造函数里重复的键按 upsert 处理：位置留第一次，值取最后一次。</summary>
    /// <remarks>
    /// 与 JS 的对象字面量一致（<c>{a: 1, b: 2, a: 3}</c> 的 <c>a</c> 在前面、值是 3）。
    /// 这一条是 <c>Copy()</c> 与"按对构造"共用的入口。
    /// </remarks>
    [Fact]
    public void UpsertsDuplicateKeysFromTheConstructorKeepingTheFirstPosition()
    {
        var map = new JsonMap(
        [
            new KeyValuePair<string, object?>("a", 1),
            new KeyValuePair<string, object?>("b", 2),
            new KeyValuePair<string, object?>("a", 3),
        ]);

        Assert.Equal(["a", "b"], map.Keys);
        Assert.Equal(3, map["a"]);
        Assert.Equal(2, map.Count);
    }

    /// <summary>键不能是 <see langword="null"/>（JS 里会被转成字符串 <c>"null"</c>，本仓不模仿）。</summary>
    [Fact]
    public void RejectsANullKey()
    {
        var map = new JsonMap();

        Assert.Throws<ArgumentNullException>(() => map.Set(null!, 1));
        Assert.Throws<ArgumentNullException>(() => map.ContainsKey(null!));
        Assert.Throws<ArgumentNullException>(() => map.Remove(null!));
        Assert.Throws<ArgumentNullException>(() => new JsonMap(null!));
    }

    /// <summary>它能直接交给仓里既有的 JSON 写出器，且键序就是插入序。</summary>
    /// <remarks>
    /// <b>这条判的是"这一层不需要自己实现序列化"。</b>
    /// <see cref="JsonConfig.Dump(object?)"/> 按
    /// <c>IEnumerable&lt;KeyValuePair&lt;string, object?&gt;&gt;</c> 认出映射，
    /// 所以 <see cref="JsonMap"/> 只要实现那个接口就够了。不实现的话，
    /// <c>--dump-config-schema</c> 那一头会把它写成 <c>"[object Object]"</c> 之类的东西。
    /// </remarks>
    [Fact]
    public void SerializesThroughTheExistingJsonDumperInInsertionOrder()
    {
        var map = new JsonMap();
        map.Set("type", "string");
        map.Set("minLength", 1.0);
        map.Set("nullable", null);

        var text = JsonConfig.Dump(map);

        Assert.Contains("\"type\": \"string\"", text, StringComparison.Ordinal);
        Assert.Contains("\"nullable\": null", text, StringComparison.Ordinal);

        var typeAt = text.IndexOf("\"type\"", StringComparison.Ordinal);
        var lengthAt = text.IndexOf("\"minLength\"", StringComparison.Ordinal);
        Assert.True(typeAt < lengthAt, "键序应当与插入序一致");
    }
}
