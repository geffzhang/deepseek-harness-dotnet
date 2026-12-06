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

    /// <inheritdoc />
    public override Task<LlmResolvedModelInfo> ResolveModelAsync(string provider, string model, CancellationToken signal = default) =>
        Task.FromResult(new LlmResolvedModelInfo { Provider = provider, Id = model, Name = model, InputModalities = [ModelModality.Text] });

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
        using var response = await _http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, options.Signal).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(options.Signal).ConfigureAwait(false);
            throw new InvalidOperationException(
                $"LLM endpoint returned {(int)response.StatusCode}: {error}");
        }

        // ⚠️ **真 SSE**：一行 `data: {...}` 就是一帧，末尾 `[DONE]` 收口。
        //    不攒整条回复——那样"分几帧到"就被吞掉了，界面无法证明增量真的在路上。
        await using var stream = await response.Content
            .ReadAsStreamAsync(options.Signal).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var index = 0;
        string? line;
        while ((line = await reader.ReadLineAsync(options.Signal).ConfigureAwait(false)) is not null)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            var payload = line["data:".Length..].TrimStart();
            if (payload == "[DONE]")
            {
                yield break;
            }

            var root = JsonNode.Parse(payload)?.AsObject()
                ?? throw new InvalidOperationException("SSE data was not a JSON object");
            var choice = root["choices"]?.AsArray().FirstOrDefault()?.AsObject();
            if (choice is null)
            {
                continue;
            }

            var delta = choice["delta"]?.AsObject();
            if (delta?["content"]?.GetValue<string>() is { Length: > 0 } text)
            {
                yield return new TextDeltaChunk(index++, text);
            }

            if (delta?["tool_calls"] is JsonArray calls)
            {
                foreach (var callNode in calls)
                {
                    if (callNode?.AsObject() is not { } call)
                    {
                        continue;
                    }

                    var callIndex = call["index"]?.GetValue<int>() ?? 0;
                    var id = call["id"]?.GetValue<string>() ?? string.Empty;
                    var function = call["function"]?.AsObject();
                    var name = function?["name"]?.GetValue<string>() ?? string.Empty;
                    var args = function?["arguments"]?.GetValue<string>() ?? string.Empty;
                    if (id.Length > 0 || name.Length > 0 || args.Length > 0)
                    {
                        yield return new ToolCallDeltaChunk(
                            callIndex, new ToolCallId(id), name, args);
                    }
                }
            }

            if (choice["finish_reason"]?.GetValue<string>() is { Length: > 0 } reason)
            {
                yield return new FinishChunk(
                    string.Equals(reason, "tool_calls", StringComparison.Ordinal)
                        ? ToolCallsFinish.Instance
                        : StopFinish.Instance);
            }
        }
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
            .Append(",\"stream\":true,\"messages\":[");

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
