namespace Dsh.Ai.Tests;

using System.Buffers;
using System.Text;
using System.Text.Json;

/// <summary>容器 JSON 渲染：封闭形状白名单、深度上限、失败原子性。</summary>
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

    [Fact]
    public void Encode_ReportsDepthOverflow()
    {
        var root = new List<object?>();
        var current = root;
        for (var index = 0; index <= ContainerJson.MaxDepth; index++)
        {
            var next = new List<object?>();
            current.Add(next);
            current = next;
        }

        Assert.False(ContainerJson.TryEncode(root, out _, out var failure));
        Assert.Equal(ContainerJsonFailureKind.TooDeep, failure!.Kind);
        Assert.Contains("nests deeper than 64", failure.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public void Encode_ReportsCycleAsDepthOverflowRatherThanCrashing()
    {
        // 循环引用没有深度上限就是不可捕获的 StackOverflowException——进程直接死。
        var cycle = new List<object?>();
        cycle.Add(cycle);

        Assert.False(ContainerJson.TryEncode(cycle, out _, out var failure));
        Assert.Equal(ContainerJsonFailureKind.TooDeep, failure!.Kind);
    }

    [Fact]
    public void Encode_AcceptsExactlyMaxDepth()
    {
        var root = new List<object?>();
        var current = root;
        for (var index = 0; index < ContainerJson.MaxDepth; index++)
        {
            var next = new List<object?>();
            current.Add(next);
            current = next;
        }

        Assert.True(ContainerJson.TryEncode(root, out _, out _));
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
