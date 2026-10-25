namespace Dsh.Ai.ChatClient.Tests;

using Microsoft.Extensions.AI;

/// <summary>测试用的 chunk 构造与装配辅助。</summary>
internal static class Chunks
{
    public static TokenUsage Usage(long input, long output, long? total = null) =>
        new(input, output, total);

    public static UsageChunk UsageChunk(long input, long output, long? total = null) =>
        new(Usage(input, output, total));

    public static ErrorFinish Error(string code, string message = "boom") =>
        new(new LlmFailure(message, code));
}

/// <summary>把一串 chunk 推进装配器，模拟真实消费方。</summary>
internal static class Assembly
{
    public static BlockAssembler Of(IEnumerable<StreamChunk> chunks)
    {
        var assembler = new BlockAssembler();
        foreach (var chunk in chunks)
        {
            assembler.Push(chunk);
        }

        return assembler;
    }
}

/// <summary>一个受控的"供应商"：按给定脚本吐 chunk，并记住收到的请求。</summary>
internal sealed class ScriptedStream
{
    private readonly List<StreamChunk> _chunks;
    private readonly Exception? _fault;

    private ScriptedStream(List<StreamChunk> chunks, Exception? fault = null)
    {
        _chunks = chunks;
        _fault = fault;
    }

    /// <summary>收到过的请求（按调用顺序）。</summary>
    public List<GenerateOptions> Requests { get; } = [];

    /// <summary>被枚举了几次。</summary>
    public int Enumerations { get; private set; }

    /// <summary>最后一次收到的请求。</summary>
    public GenerateOptions LastRequest =>
        Requests.Count > 0
            ? Requests[^1]
            : throw new InvalidOperationException("no request was projected yet");

    public static ScriptedStream Of(params StreamChunk[] chunks) => new([.. chunks]);

    /// <summary>吐完脚本里的 chunk 之后再抛——演练"迭代中途出事"。</summary>
    public static ScriptedStream Throwing(Exception error, params StreamChunk[] before) =>
        new([.. before], error);

    /// <summary>可以被当成 <c>Func&lt;GenerateOptions, IAsyncEnumerable&lt;StreamChunk&gt;&gt;</c> 用。</summary>
    public IAsyncEnumerable<StreamChunk> Stream(GenerateOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Requests.Add(options);
        Enumerations++;
        return Enumerate();
    }

    private async IAsyncEnumerable<StreamChunk> Enumerate()
    {
        foreach (var chunk in _chunks)
        {
            yield return chunk;
        }

        if (_fault is not null)
        {
            throw _fault;
        }
    }
}

/// <summary>流式收取辅助。</summary>
internal static class Collect
{
    public static async Task<List<T>> AllAsync<T>(IAsyncEnumerable<T> source)
    {
        var items = new List<T>();
        await foreach (var item in source.ConfigureAwait(false))
        {
            items.Add(item);
        }

        return items;
    }

    /// <summary>只取前 <paramref name="count"/> 条就停（用来演练"消费方提前 break"）。</summary>
    public static async Task<List<T>> TakeAsync<T>(IAsyncEnumerable<T> source, int count)
    {
        var items = new List<T>();
        await foreach (var item in source.ConfigureAwait(false))
        {
            items.Add(item);
            if (items.Count >= count)
            {
                break;
            }
        }

        return items;
    }
}

/// <summary>构造请求侧输入的辅助。</summary>
internal static class Inputs
{
    public static ChatMessage User(string text) => new(ChatRole.User, text);

    public static ChatMessage Assistant(string text) => new(ChatRole.Assistant, text);

    // 刻意不叫 `System`：本类里还有一个 `System.Text.Json.JsonElement` 返回类型，
    // 成员名会把 `System` 解析成这个方法，得到一个"方法不能出现在这里"的编译错误。
    public static ChatMessage SystemPrompt(string text) => new(ChatRole.System, text);

    public static ChatMessage AssistantBlocks(params AIContent[] contents) =>
        new(ChatRole.Assistant, [.. contents]);

    public static ChatOptions Options(string model = "deepseek-chat") => new() { ModelId = model };

    public static ChatOptions Options(Action<ChatOptions> configure, string model = "deepseek-chat")
    {
        var options = new ChatOptions { ModelId = model };
        configure(options);
        return options;
    }

    /// <summary>一个最小的可声明函数工具。</summary>
    public static AIFunctionDeclaration Tool(string name, string schema = """{"type":"object"}""") =>
        AIFunctionFactory.CreateDeclaration(name, $"{name} tool", Json(schema));

    public static System.Text.Json.JsonElement Json(string json) =>
        System.Text.Json.JsonDocument.Parse(json).RootElement.Clone();
}
