namespace Dsh.Loader.Tests;

using Dsh.Cordis;
using Dsh.Schema;

/// <summary>配置写回的 <c>simplify</c> 真入口判据（<c>C057</c>，§374）。</summary>
/// <remarks>
/// <para>
/// <b>裁决者是上游 <c>vendor/loader/src/index.ts:115-122</c></b>：
/// <c>const unparse = this.runtime?.Config?.['simplify']</c>；
/// <c>this.entry.options.config = unparse ? unparse.call(Config, config) : config</c>。
/// 本仓的 <c>Fiber.Runtime.Config</c> 就是 <c>this.runtime.Config</c>，
/// <c>SchemaNode.Simplify</c> 就是 <c>simplify</c>，缺的原本只是这一行接线。
/// </para>
/// <para>
/// <b>⚠️ 单元判据 ≠ 入口判据</b>：<c>Dsh.Schema.Tests/SimplifyTests.cs</c> 只证明函数算得对；
/// 这里从 <c>tree.CreateAsync → entry.Fiber.Update → internal/update → SetConfigFromPlugin</c>
/// 真入口钉「落盘的是简化后的值」，并逐位对撞「没有 simplify 面」的两档正对照。
/// <c>C057.test</c> 自承既有 <c>LoaderTests</c> 只判「新值被写回」、不判「默认值被剥掉」。
/// </para>
/// </remarks>
public sealed class ConfigWriteBackSimplifyTests
{
    /// <summary>把写盘次数记下来的加载器（既有 <c>LoaderTests</c> 的同款夹具，不复制树本身）。</summary>
    private sealed class RecordingLoader(Context ctx, IPluginSource plugins) : Loader(ctx, plugins)
    {
        public int WriteCount { get; private set; }

        public override void Write() => WriteCount++;
    }

    /// <summary>没有 simplify 面的自定义校验器（上游 standard-schema 实现的等价物）。</summary>
    private sealed class ForeignSchema : IConfigSchema
    {
        public ConfigValidationResult Validate(object? value) => ConfigValidationResult.Ok(value);
    }

    private static Dictionary<string, object?> D(params (string Key, object? Value)[] pairs)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            map[key] = value;
        }

        return map;
    }

    private static SchemaNode ObjectSchema() => SchemaNode.Object(
        new Dictionary<string, SchemaNode>(StringComparer.Ordinal)
        {
            ["count"] = SchemaNode.Number().Default(10.0),
            ["name"] = SchemaNode.String().Default("n"),
        });

    private static async Task<(RecordingLoader Tree, Entry Entry)> Stage(
        IConfigSchema? schema,
        object? initial)
    {
        var plugins = new PluginTable().Register(
            "noop", static (_, _) => Effect.None.Instance, config: schema);
        var tree = new RecordingLoader(new Context(), plugins);
        await tree.CreateAsync(new EntryOptions { Id = "a", Name = "noop", Config = initial });
        await tree.AwaitAsync();
        return (tree, tree.Find("a")!);
    }

    private static Dictionary<string, object?> Written(Entry entry) =>
        Assert.IsType<Dictionary<string, object?>>(entry.Options.Config);

    /// <summary>三档属性组合：默认全写／改一个非默认值／只写默认，写盘结果逐位不同。</summary>
    /// <remarks>
    /// <b>独立 oracle</b>：期望值手算自上游 <c>simplify</c>，不从本仓实现读常量。
    /// 「只写默认」那一档上游 <c>unparse</c> 返回 <c>null</c>，于是
    /// <c>entry.options.config</c> 落成 null —— 这是「整支没接」也全绿不了的一格。
    /// 写盘次数是真入口的动作后果，缺了它「只改内存」也会全绿。
    /// </remarks>
    [Fact]
    public async Task ASchemaBackedPluginStripsDefaultsBeforeWritingBack()
    {
        var initial = D(("count", 10.0), ("name", "n"), ("extra", "x"));
        var (tree, entry) = await Stage(ObjectSchema(), initial);

        var writes = tree.WriteCount;
        entry.Fiber!.Update(D(("count", 10.0), ("name", "n"), ("extra", "x")));
        await tree.AwaitAsync();
        var first = Written(entry);
        Assert.Equal(new[] { "extra" }, first.Keys);
        Assert.Equal("x", first["extra"]);
        Assert.True(tree.WriteCount > writes, "配置行变了就必须落盘");

        entry.Fiber!.Update(D(("count", 11.0), ("name", "n"), ("extra", "x")));
        await tree.AwaitAsync();
        var second = Written(entry);
        Assert.Equal(new[] { "count", "extra" }, second.Keys);
        Assert.Equal(11.0, second["count"]);
        Assert.Equal("x", second["extra"]);

        entry.Fiber!.Update(D(("count", 10.0), ("name", "n")));
        await tree.AwaitAsync();
        Assert.Null(entry.Options.Config);
    }

    /// <summary>「没有 simplify 面」的两档正对照：无 schema 与自定义 IConfigSchema 都原样写回。</summary>
    /// <remarks>
    /// 只判带 schema 那一档时，「把整个写回钩子换成一律简化」也全绿。
    /// 两档分别钉住上游 else 分支的两种真实形态（<c>runtime.Config</c> 为空、
    /// 以及有 Config 但没有 <c>simplify</c> 方法）。
    /// </remarks>
    [Fact]
    public async Task APluginWithoutASimplifySurfaceKeepsItsConfigVerbatim()
    {
        var input = D(("count", 10.0), ("name", "n"), ("extra", "x"));

        foreach (var schema in new IConfigSchema?[] { null, new ForeignSchema() })
        {
            var (tree, entry) = await Stage(schema, input);
            var writes = tree.WriteCount;
            entry.Fiber!.Update(D(("count", 10.0), ("name", "n"), ("extra", "x")));
            await tree.AwaitAsync();

            var written = Written(entry);
            Assert.Equal(new[] { "count", "name", "extra" }, written.Keys);
            Assert.Equal(10.0, written["count"]);
            Assert.Equal("n", written["name"]);
            Assert.Equal("x", written["extra"]);
            Assert.True(tree.WriteCount > writes);
        }
    }

    /// <summary><c>noSave</c> 那一支既不简化也不写盘（既有跳过条件的正对照）。</summary>
    /// <remarks>否定断言配成功路径正对照：上一条已经证明同一个夹具能真写盘。</remarks>
    [Fact]
    public async Task ANoSavingUpdateIsNeitherSimplifiedNorWritten()
    {
        var initial = D(("count", 10.0), ("name", "n"), ("extra", "x"));
        var (tree, entry) = await Stage(ObjectSchema(), initial);

        var before = entry.Options.Config;
        var writes = tree.WriteCount;
        entry.Fiber!.Update(D(("count", 10.0), ("name", "n")), noSave: true);
        await tree.AwaitAsync();

        Assert.Equal(writes, tree.WriteCount);
        Assert.Same(before, entry.Options.Config);
    }
}
