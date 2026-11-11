namespace Dsh.Ai.Tests;

using System.Buffers;
using System.Text;
using System.Text.Json;

/// <summary>容器 JSON 渲染：封闭形状白名单、环检测、无深度上限、失败原子性。</summary>
/// <remarks>
/// 这一份在 B1.3 从 <c>Dsh.Ai.ChatClient</c> 提升上来（<c>C085</c> 的同族），
/// 因为 DeepSeek 的 <c>tool_use.input</c> 也要用它。**测试跟着实现一起搬**：
/// 留在原处的测试会在"两份实现分叉"时继续绿。
/// </remarks>
public sealed class ContainerJsonTests
{
    private static string Encode(object? value)
    {
        Assert.True(ContainerJson.TryEncode(value, out var json, out var failure), failure?.Describe());
        return json;
    }

    [Fact]
    public void Encode_WritesPrimitives()
    {
        Assert.Equal("null", Encode(null));
        Assert.Equal("\"text\"", Encode("text"));
        Assert.Equal("true", Encode(true));
        Assert.Equal("42", Encode(42));
        Assert.Equal("-7", Encode(-7L));
        Assert.Equal("18446744073709551615", Encode(ulong.MaxValue));
        Assert.Equal("1.5", Encode(1.5d));
    }

    [Fact]
    public void Encode_WritesNestedContainers()
    {
        var value = new Dictionary<string, object?>
        {
            ["list"] = new List<object?> { 1, "two", null },
            ["inner"] = new Dictionary<string, object?> { ["deep"] = true },
        };

        Assert.Equal("{\"list\":[1,\"two\",null],\"inner\":{\"deep\":true}}", Encode(value));
    }

    [Fact]
    public void Encode_WritesNonFiniteNumbersAsNull()
    {
        // JS 的 `JSON.stringify(NaN)` 就是 `"null"`。抛错会让一条本来发得出去的请求失败。
        Assert.Equal("null", Encode(double.NaN));
        Assert.Equal("null", Encode(double.PositiveInfinity));
        Assert.Equal("null", Encode(float.NegativeInfinity));
    }

    [Fact]
    public void Encode_PreservesJsonElementText()
    {
        using var document = JsonDocument.Parse("{\"n\":1e-5,\"big\":9007199254740993}");

        Assert.Equal("{\"n\":1e-5,\"big\":9007199254740993}", Encode(document.RootElement.Clone()));
    }

    [Fact]
    public void Encode_ReportsOpaqueTypeByName()
    {
        var value = new Dictionary<string, object?> { ["x"] = new object() };

        Assert.False(ContainerJson.TryEncode(value, out var json, out var failure));
        Assert.Equal(string.Empty, json);
        Assert.Equal(ContainerJsonFailureKind.OpaqueType, failure!.Kind);
        Assert.Equal("System.Object", failure.TypeName);
        Assert.Contains("System.Object", failure.Describe(), StringComparison.Ordinal);
    }

    /// <summary>§364：5,000 层合法的深树不再被 64 层上限拒掉，逐字写进 JSON。</summary>
    /// <remarks>
    /// 旧版这条叫 <c>Encode_ReportsDepthOverflow</c>，造 65 层就断言抛——把本仓自己
    /// 发明的上限当成了规则。上游是 <c>JSON.stringify</c>，深度只受内存限制。
    /// ⚠️ 还有第二道门：<c>Utf8JsonWriter</c> 默认 1000 层就拒，所以这条同时钉住
    /// writer 的 <c>MaxDepth</c> 已放宽（否则 1001 层就挂，不是 5,000）。
    /// </remarks>
    [Fact]
    public void Encode_AcceptsFiveThousandLevelsWithoutADepthLimit()
    {
        var root = new List<object?>();
        var current = root;
        for (var index = 0; index < 5_000; index++)
        {
            var next = new List<object?>();
            current.Add(next);
            current = next;
        }

        current.Add("leaf");

        var json = Encode(root);
        Assert.StartsWith("[[[[", json, StringComparison.Ordinal);
        Assert.Contains("\"leaf\"", json, StringComparison.Ordinal);
        // 5,000 层数组各一个右方括号，钉住整棵树都写出来了、不是被静默截断。
        Assert.EndsWith(new string(']', 5_000), json, StringComparison.Ordinal);
    }

    /// <summary>§364：上限取消后，循环引用仍必须被结构化拒绝而不是打穿栈。</summary>
    [Fact]
    public void Encode_ReportsCycleWithoutCrashing()
    {
        var cycle = new List<object?>();
        cycle.Add(cycle);

        Assert.False(ContainerJson.TryEncode(cycle, out var json, out var failure));
        Assert.Equal(string.Empty, json);
        Assert.Equal(ContainerJsonFailureKind.TooDeep, failure!.Kind);
        Assert.Equal("contains a cycle", failure.Describe());
        // 环在第 1 层就撞上，不再靠「第 65 层短路」这种副产物来发现。
        Assert.Equal(1, failure.Depth);

        // 正对照：同一只列表不装自己就能正常编码。
        Assert.Equal("[1]", Encode(new List<object?> { 1 }));
    }

    /// <summary>§364 正对照：浅树逐字可读，排除「深树通过是因为整条编码被废掉」。</summary>
    [Fact]
    public void Encode_AcceptsAShallowTreeAsPositiveControl()
    {
        var value = new Dictionary<string, object?> { ["n"] = new List<object?> { 1, "x" } };

        Assert.Equal("{\"n\":[1,\"x\"]}", Encode(value));
    }

    /// <summary>§364：5,000 层深处仍按值域分流、且键序逐字保住。</summary>
    /// <remarks>
    /// 只判「能写 5,000 层」时，"把深层容器压平成 null" 也全绿。
    /// 这一支在最深处放一个混合对象，逐字钉住 <c>long</c> 不是 <c>7.0</c>、
    /// 非整数仍是 <c>1.5</c>、JSON null 是 <c>null</c>，以及五个键的写入顺序。
    /// </remarks>
    [Fact]
    public void Encode_KeepsDeepLeafShapesAndKeyOrder()
    {
        var leaf = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["long"] = 7L,
            ["double"] = 1.5d,
            ["text"] = "x",
            ["flag"] = true,
            ["nothing"] = null,
        };

        var json = Encode(NestedObject(256, leaf));

        Assert.Contains(
            "\"long\":7,\"double\":1.5,\"text\":\"x\",\"flag\":true,\"nothing\":null",
            json,
            StringComparison.Ordinal);
    }

    /// <summary>§364：兄弟分支共享同一份子树不算环（祖先集合是路径，不是全局 visited）。</summary>
    [Fact]
    public void Encode_AllowsTheSameSubtreeInSiblingBranches()
    {
        var shared = new Dictionary<string, object?>(StringComparer.Ordinal) { ["v"] = 1 };
        var root = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["a"] = shared,
            ["b"] = shared,
        };

        Assert.Equal("{\"a\":{\"v\":1},\"b\":{\"v\":1}}", Encode(root));
    }

    /// <summary>造一棵指定深度的字典树，叶子是给定值。</summary>
    private static Dictionary<string, object?> NestedObject(int depth, object? leaf)
    {
        var root = new Dictionary<string, object?>(StringComparer.Ordinal);
        var cursor = root;
        for (var level = 0; level < depth - 1; level++)
        {
            var next = new Dictionary<string, object?>(StringComparer.Ordinal);
            cursor["n"] = next;
            cursor = next;
        }

        cursor["n"] = leaf;
        return root;
    }

    [Fact]
    public void TryWrite_LeavesWriterUntouchedOnFailure()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("before", "kept");

            var succeeded = ContainerJson.TryWrite(writer, new object(), out var failure);

            Assert.False(succeeded);
            Assert.NotNull(failure);
            // 失败之后 writer 仍然是合法的：这里可以继续收尾并产出可解析的 JSON。
            writer.WriteEndObject();
        }

        var json = Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.Equal("{\"before\":\"kept\"}", json);
    }

    [Fact]
    public void TryWrite_EmitsValueIntoExistingWriter()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("value");
            Assert.True(ContainerJson.TryWrite(writer, new List<object?> { 1, 2 }, out _));
            writer.WriteEndObject();
        }

        Assert.Equal(
            "{\"value\":[1,2]}",
            Encoding.UTF8.GetString(buffer.WrittenSpan));
    }
}
