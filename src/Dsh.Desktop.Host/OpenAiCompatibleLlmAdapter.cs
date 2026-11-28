namespace Dsh.Desktop.Host;

using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.Ai;

/// <summary>
/// 走真 HTTP 的 OpenAI-compatible 适配器（§697）：base URL 指向本地仿真服务，
/// 其余请求路径与生产 SDK 相同。
/// </summary>
/// <remarks>
/// **为什么不用流式请求。** LlmTestServer 的普通回复与流式回复共用同一条脚本队列；
/// 本适配器先把一条完整回复收下来，再按我们自己的 chunk 协议发出去。
/// 这样"模型说了什么"与"UI 分几帧收到"是两件事，判据也不会被分块策略绑架。
/// 真正的 SSE 流式是下一步，不在这里假装已经有。
/// </remarks>
public sealed class OpenAiCompatibleLlmAdapter(string baseUrl, string model, string apiKey) : LlmAdapter
{
    private readonly HttpClient _http = CreateClient(baseUrl, apiKey);

    private static HttpClient CreateClient(string url, string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(url);
        ArgumentException.ThrowIfNullOrEmpty(key);
        var client = new HttpClient
        {
            BaseAddress = new Uri(url.EndsWith('/', StringComparison.Ordinal) ? url : url + "/"),
            Timeout = TimeSpan.FromSeconds(30),
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return client;
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        using var request = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = new StringContent(
                BuildBody(options),
                Encoding.UTF8,
                new MediaTypeHeaderValue("application/json")),
        };
        using var response = await _http.SendAsync(request, options.Signal).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(options.Signal).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"LLM endpoint returned {(int)response.StatusCode}: {body}");
        }

        var root = JsonNode.Parse(body)?.AsObject()
            ?? throw new InvalidOperationException("LLM endpoint returned a non-object response");
        var message = root["choices"]?.AsArray().FirstOrDefault()?["message"]?.AsObject()
            ?? throw new InvalidOperationException("LLM response has no choices[0].message");

        var text = message["content"]?.GetValue<string>() ?? string.Empty;
        var index = 0;
        if (text.Length > 0)
        {
            yield return new BlockStartChunk(index, "text");
            yield return new TextDeltaChunk(index, text);
            yield return new BlockEndChunk(index, new TextBlock(text));
            index++;
        }

        var calls = message["tool_calls"]?.AsArray() ?? [];
        foreach (var callNode in calls)
        {
            var call = callNode?.AsObject()
                ?? throw new InvalidOperationException("tool_calls contains a non-object");
            var id = new ToolCallId(call["id"]?.GetValue<string>() ?? string.Empty);
            var function = call["function"]?.AsObject()
                ?? throw new InvalidOperationException("tool call has no function");
            var name = function["name"]?.GetValue<string>() ?? string.Empty;
            var arguments = function["arguments"]?.GetValue<string>() ?? "{}";

            yield return new BlockStartChunk(index, "tool-call");
            yield return new ToolCallDeltaChunk(index, id, name, arguments);
            yield return new BlockEndChunk(index, new ToolCallBlock(id, name, arguments));
            index++;
        }

        yield return new FinishChunk(calls.Count > 0 ? ToolCallsFinish.Instance : StopFinish.Instance);
    }

    /// <summary>把本仓的请求词汇翻成 OpenAI Chat wire 格式。</summary>
    /// <param name="options">本仓请求。</param>
    /// <returns>wire JSON 文本。</returns>
    /// <remarks>
    /// ⚠️ **手写 JSON，不用 `JsonObject`/`JsonArray.Add&lt;T&gt;`。** 那两个泛型重载在 AOT 下带
    /// `RequiresDynamicCode`，警告即错误；而这里只是几个已知字段的字符串拼接。
    /// `JsonNodes.To` 是仓内既有的 AOT 安全 JSON→节点规则，用它翻参数表。
    /// </remarks>
    private string BuildBody(GenerateOptions options)
    {
        var json = new StringBuilder();
        json.Append("{\"model\":").Append(Q(model))
            .Append(",\"stream\":false,\"messages\":[");

        var first = true;
        void AddMessage(string role, string content, string? toolCallId = null)
        {
            if (!first)
            {
                json.Append(',');
            }

            first = false;
            json.Append("{\"role\":").Append(Q(role))
                .Append(",\"content\":").Append(Q(content));
            if (toolCallId is not null)
            {
                json.Append(",\"tool_call_id\":").Append(Q(toolCallId));
            }

            json.Append('}');
        }

        if (!string.IsNullOrEmpty(options.System))
        {
            AddMessage("system", options.System);
        }

        foreach (var message in options.Messages)
        {
            var text = string.Concat(message.Content.OfType<TextBlock>().Select(block => block.Text));
            var role = message is Message typed ? typed.Role : "user";
            AddMessage(role, text, message is ToolResultMessage result ? result.ToolCallId.Value : null);
        }

        json.Append(']');
        if (options.Temperature is { } temperature)
        {
            json.Append(",\"temperature\":").Append(temperature.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (options.MaxTokens is { } maxTokens)
        {
            json.Append(",\"max_tokens\":").Append(maxTokens.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (options.Tools is { Count: > 0 } tools)
        {
            json.Append(",\"tools\":[");
            var firstTool = true;
            foreach (var tool in tools)
            {
                if (!firstTool)
                {
                    json.Append(',');
                }

                firstTool = false;
                var parameters = JsonNodes.To(tool.Parameters)?.ToJsonString() ?? "{}";
                json.Append("{\"type\":\"function\",\"function\":{")
                    .Append("\"name\":").Append(Q(tool.Name))
                    .Append(",\"description\":").Append(Q(tool.Description))
                    .Append(",\"parameters\":").Append(parameters)
                    .Append("}}");
            }

            json.Append(']');
        }

        return json.Append('}').ToString();
    }

    /// <summary>把一个字符串写成 JSON 字面量（含两侧引号）。</summary>
    private static string Q(string value) =>
        "\"" + System.Text.Json.JsonEncodedText.Encode(value).ToString() + "\"";
}
