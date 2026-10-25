namespace Dsh.Ai.DeepSeek;

using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Dsh.Infra;

/// <summary>使用 Messages 内容与原生思考回放的 DeepSeek provider（上游 <c>adapter.ts</c>，178 行）。</summary>
/// <remarks>
/// <para>
/// <b>一次模型请求一个可取消的生命周期。</b> 三层取消在这里汇合：调用方的
/// <see cref="GenerateOptions.Signal"/>、空闲看门狗的截止时间、以及本适配器自己的
/// 消费端令牌。<b>只看其中一层就够了，但必须是正确的那一层</b>——
/// 上游为此专门写了一段"被抛下的索取不许 await"的注释（见
/// <see cref="GenerateAsync"/> 的 <c>finally</c>）。
/// </para>
/// <para>
/// <b>凭据逐请求解析，绝不缓存到字段。</b> 这是 <c>N001</c> 的落点：
/// <c>ResolveAuth(connection)</c> 在每次 <see cref="RequestAsync"/> 里被调用一次，
/// 拿到的 <see cref="DeepSeekRequestAuth"/> 只活这一次请求。
/// 适配器上没有"当前 key"这种字段——有了它，"用户换了 key 但仍然是 401 直到重启"
/// 就会成为唯一可观察的症状。
/// </para>
/// <para>
/// <b>本批不接的三块：</b> 图片准备与 Files API（<c>prepareImages</c> / <c>RequestFiles</c> /
/// <c>inlineImages</c> 的重试循环）、插件贡献的顶层字段（<c>prepareRequestExtensions</c>
/// 及其 <c>accept</c> 回调）、以及图片计价。前两块各有独立的能力缺口，
/// 把它们留成空实现而不是删掉，会让"这条请求真的只发了这些头"变得不可验证。
/// </para>
/// </remarks>
public sealed class DeepSeekAdapter : LlmAdapter
{
    private readonly DeepSeekAdapterOptions _dependencies;

    /// <summary>构造一个适配器。</summary>
    /// <param name="dependencies">操作级的解析钩子。</param>
    /// <exception cref="ArgumentNullException"><paramref name="dependencies"/> 为 <see langword="null"/>。</exception>
    public DeepSeekAdapter(DeepSeekAdapterOptions dependencies)
    {
        ArgumentNullException.ThrowIfNull(dependencies);
        _dependencies = dependencies;
    }

    /// <inheritdoc />
    public override LlmProviderInfo ProviderInfo(string provider) =>
        new(provider, _dependencies.ProviderName ?? "DeepSeek");

    /// <inheritdoc />
    /// <remarks>
    /// 每次调用都重新读连接事实：重试策略是配置的一部分，而配置可以在会话中途改。
    /// 缓存它会让"改配置立刻生效"变成"重启生效"。
    /// </remarks>
    public override ResolvedRetryPolicy? ProviderRetryPolicy(string provider) =>
        _dependencies.Options().RetryPolicy;

    /// <inheritdoc />
    public override Task<IReadOnlyList<LlmModelInfo>> ListModelsAsync(string provider) =>
        _dependencies.DiscoverModels is { } discover
            ? discover(provider)
            : Task.FromResult<IReadOnlyList<LlmModelInfo>>([]);

    /// <inheritdoc />
    public override async Task<LlmResolvedModelInfo> ResolveModelAsync(
        string provider,
        string model,
        CancellationToken signal = default) =>
        DeepSeekModelInfo.ModelInfo(await ConnectionAsync(signal).ConfigureAwait(false), provider, model);

    /// <inheritdoc />
    /// <remarks>
    /// <b>拒绝模型发生在任何网络 I/O 之前。</b> <c>Admit</c> 抛出的
    /// <see cref="LlmError"/> 直接冒泡，于是"这个模型不可用"不会被一次
    /// 已经发出去的请求的 400 掩盖掉。
    /// </remarks>
    public override async Task<PreparedAdapterCall> PrepareCallAsync(
        string provider,
        string model,
        CancellationToken signal = default)
    {
        var connection = await ConnectionAsync(signal).ConfigureAwait(false);
        _dependencies.Admit?.Invoke(connection, model);
        return new PreparedAdapterCall(
            DeepSeekModelInfo.ModelInfo(connection, provider, model),
            options => GenerateAsync(options, connection));
    }

    /// <inheritdoc />
    public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var connection = _dependencies.Options();
        _dependencies.Admit?.Invoke(connection, options.Model);
        return GenerateAsync(options, connection);
    }

    private Task<DeepSeekConnectionOptions> ConnectionAsync(CancellationToken signal) =>
        _dependencies.Connect is { } connect
            ? connect(signal)
            : Task.FromResult(_dependencies.Options());

    /// <summary>把一次请求包进空闲看门狗，并把捕获值归成三种结局。</summary>
    /// <remarks>
    /// <para>
    /// <b>为什么 <c>try/catch</c> 只包住一次 <c>NextAsync</c> 而不包住 <c>yield</c>：</b>
    /// C# 的异步迭代器不允许在带 <c>catch</c> 的 <c>try</c> 里 <c>yield</c>。
    /// 上游把整个 <c>while</c> 包在 <c>try</c> 里，本仓把 catch 提到循环体内、
    /// 只覆盖"取下一个值"这一步——两者覆盖的失败集合完全相同，
    /// 因为循环体里除了取值就只有 <c>yield</c>，而 <c>yield</c> 本身不抛。
    /// </para>
    /// <para>
    /// <b>结局的判定顺序就是上游的顺序：</b> 超时 → 取消 → 已经是 <see cref="LlmError"/>
    /// → 其余归传输失败。顺序一换，"用户按了停止"会被归成 <c>TIMEOUT</c>，
    /// 而重试策略会去重发一个用户明确取消的请求。
    /// </para>
    /// </remarks>
    private async IAsyncEnumerable<StreamChunk> GenerateAsync(
        GenerateOptions options,
        DeepSeekConnectionOptions connection)
    {
        using var watchdog = IdleWatchdog.Create(
            options.Signal,
            connection.StreamIdleTimeoutMs,
            IdleTimeoutCode);

        var inner = RequestAsync(options, connection, watchdog.Signal, watchdog.Pulse)
            .GetAsyncEnumerator(CancellationToken.None);
        try
        {
            while (true)
            {
                bool moved;
                try
                {
                    // 内层枚举器拿 `None` 是刻意的：取消只走 `watchdog.Signal` 一条通道。
                    // 给它再传一份令牌，会让"用户取消"绕过看门狗的归类直接变成
                    // 一次裸的 OperationCanceledException。
                    moved = await watchdog.NextAsync(inner).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    throw Classify(error, watchdog, options);
                }

                if (!moved)
                {
                    yield break;
                }

                yield return inner.Current;
            }
        }
        finally
        {
            // 脱手，不 await：异步迭代器把自己的 return 排在未完成的 MoveNextAsync 之后，
            // 而这次索取可能永远不会完成（被抛下的那次读）。等它收尾会把
            // 已经定下来的结局重新挂回那次永不到来的索取上。
            _ = DisposeQuietlyAsync(inner);
        }
    }

    private async IAsyncEnumerable<StreamChunk> RequestAsync(
        GenerateOptions options,
        DeepSeekConnectionOptions connection,
        [EnumeratorCancellation] CancellationToken signal,
        Action activity)
    {
        signal.ThrowIfCancellationRequested();

        // 每次请求解析一次凭据，永不落到字段上（`N001`）。
        var auth = await _dependencies.ResolveAuth(connection).ConfigureAwait(false);

        HttpResponseMessage response;
        try
        {
            response = await PostAsync(options, connection, auth, signal).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            throw await RemapAsync(auth, error).ConfigureAwait(false);
        }

        using (response)
        {
            Stream body;
            try
            {
                body = await response.Content.ReadAsStreamAsync(signal).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                throw await RemapAsync(auth, error).ConfigureAwait(false);
            }

            var inner = DeepSeekTranslator
                .TranslateAsync(DeepSeekSse.ParseAsync(body, activity, signal), options.Model, signal)
                .GetAsyncEnumerator(CancellationToken.None);
            try
            {
                while (true)
                {
                    bool moved;
                    try
                    {
                        moved = await inner.MoveNextAsync().ConfigureAwait(false);
                    }
                    catch (Exception error)
                    {
                        // 上游的 try 也覆盖 `yield* translate(...)`：流式阶段的失败
                        // 同样要过一次 `onRequestError`（比如"凭据在流中途过期"）。
                        throw await RemapAsync(auth, error).ConfigureAwait(false);
                    }

                    if (!moved)
                    {
                        yield break;
                    }

                    yield return inner.Current;
                }
            }
            finally
            {
                _ = DisposeQuietlyAsync(inner);
            }
        }
    }

    private async Task<HttpResponseMessage> PostAsync(
        GenerateOptions options,
        DeepSeekConnectionOptions connection,
        DeepSeekRequestAuth auth,
        CancellationToken signal)
    {
        var wire = DeepSeekSerializer.Serialize(
            options,
            connection,
            options.Messages,
            reason => _dependencies.OnReplayDegrade?.Invoke(options.Provider, options.Model, reason));

        var payload = DeepSeekWireJson.Write(wire);
        using var request = new HttpRequestMessage(HttpMethod.Post, MessagesApi.MessagesUrl(connection.BaseUrl))
        {
            Content = new ByteArrayContent(payload),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        var hasToolChanges = false;
        for (var message = 0; message < wire.Messages.Count && !hasToolChanges; message++)
        {
            var blocks = wire.Messages[message].Content;
            for (var block = 0; block < blocks.Count; block++)
            {
                if (blocks[block] is DeepSeekWireToolChange)
                {
                    hasToolChanges = true;
                    break;
                }
            }
        }

        foreach (var header in BuildHeaders(options, auth, hasToolChanges))
        {
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        var response = await _dependencies.Client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, signal)
            .ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        try
        {
            var text = await response.Content.ReadAsStringAsync(signal).ConfigureAwait(false);
            var raw = default(JsonElement);
            try
            {
                // 网关不返回 JSON 时以 HTTP 状态为准：解析失败就留 `default`，
                // 于是分类只看状态码，消息回落到 "request failed (418)"。
                using var document = JsonDocument.Parse(text);
                raw = document.RootElement.Clone();
            }
            catch (JsonException)
            {
            }

            var failure = DeepSeekTransport.ProviderError(raw, (int)response.StatusCode, response.Headers);
            throw new LlmError(failure.Message, failure.Code, failure.Failure, new Exception(text));
        }
        finally
        {
            response.Dispose();
        }
    }

    /// <summary>组装出站头集合。</summary>
    /// <remarks>
    /// <para>
    /// <b>顺序就是覆盖顺序：</b> 归属 → 内容协商 → 凭据 → 协议版本 → beta → harness 元数据。
    /// 凭据在内容协商**之后**合并，所以一个自定义的凭据头可以覆盖
    /// <c>accept</c>（上游的展开顺序如此；这是刻意的，因为某些网关要求凭据头里带
    /// 一个额外的协商字段）。
    /// </para>
    /// <para>
    /// <b><c>content-type</c> 不在这里</b>：.NET 把它归为内容头，
    /// 从 <see cref="HttpRequestMessage.Headers"/> 加会静默失败。它由
    /// <see cref="PostAsync"/> 设在内容上，值与上游相同（<c>application/json</c>，无 charset）。
    /// </para>
    /// <para>
    /// <b><c>anthropic-beta</c> 只在真的需要时出现。</b> 无条件发送会把一条用不到的
    /// 能力挂到每一轮纯对话上；无条件不发会让一次工具变更请求被端点拒。
    /// </para>
    /// </remarks>
    private Dictionary<string, string> BuildHeaders(
        GenerateOptions options,
        DeepSeekRequestAuth auth,
        bool hasToolChanges)
    {
        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var header in AppIdentities.AttributionHeaders())
        {
            headers[header.Key] = header.Value;
        }

        headers["accept"] = "text/event-stream";
        foreach (var header in auth.Headers)
        {
            headers[header.Key] = header.Value;
        }

        headers["anthropic-version"] = "2023-06-01";
        if (hasToolChanges)
        {
            headers["anthropic-beta"] = MessagesApi.ToolChangesBeta;
        }

        headers["x-deepseek-harness-user-id"] = _dependencies.ResolveUserId();
        if (options.SessionId is { } sessionId)
        {
            headers["x-deepseek-harness-session-id"] = sessionId;
        }

        if (options.Purpose == RequestPurpose.Compaction)
        {
            headers["x-deepseek-harness-compact"] = "1";
        }

        return headers;
    }

    private static LlmError Classify(Exception error, IdleWatchdog watchdog, GenerateOptions options)
    {
        if (watchdog.HasElapsed)
        {
            return new LlmError(
                "DeepSeek Messages stream idle timeout",
                DeepSeekErrorCodes.Timeout,
                innerException: error);
        }

        if (options.Signal.IsCancellationRequested)
        {
            return new LlmError(
                "DeepSeek Messages request aborted",
                LlmErrorCodes.Aborted,
                innerException: error);
        }

        return error is LlmError known
            ? known
            : new LlmError(
                "DeepSeek Messages transport failed",
                DeepSeekErrorCodes.Transport,
                innerException: error);
    }

    private static async Task<Exception> RemapAsync(DeepSeekRequestAuth auth, Exception error)
    {
        if (auth.OnRequestError is not { } onRequestError)
        {
            return error;
        }

        try
        {
            return await onRequestError(error).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 回调自己失败时保留原始错误：凭据刷新路径的 bug 不该把真正的失败掩盖掉。
            return error;
        }
    }

    private static async Task DisposeQuietlyAsync(IAsyncEnumerator<StreamChunk> inner)
    {
        try
        {
            await inner.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 处置只释放资源；它失败不改变已经定下来的结局，
            // 也不该把一条成功的流变成失败。
        }
    }

    /// <summary>看门狗声明的码。</summary>
    private const string IdleTimeoutCode = "MESSAGES_IDLE";
}
