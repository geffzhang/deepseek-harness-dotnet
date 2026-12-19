namespace Dsh.Acp;

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Tools;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using AiContentBlock = Dsh.Ai.ContentBlock;

/// <summary>工具注册冲突时的处置（上游 <c>ToolBridgeOptions.registrationFailure</c> 的两态）。</summary>
public enum AcpMcpRegistrationFailure
{
    /// <summary>回滚整代工具并记一条错误日志，返回空表（普通客户端与后续重同步）。</summary>
    Contain,

    /// <summary>回滚整代工具后重新抛出冲突（初始严格同步让父事务失败）。</summary>
    Throw,
}

/// <summary>工具桥接选项（上游 <c>ToolBridgeOptions</c>）。</summary>
public sealed record AcpMcpToolBridgeOptions
{
    /// <summary>稳定服务命名空间；公开名由它和原始名派生。</summary>
    public required string ServerName { get; init; }

    /// <summary>注册冲突的处置；默认 <see cref="AcpMcpRegistrationFailure.Contain"/>。</summary>
    public AcpMcpRegistrationFailure RegistrationFailure { get; init; } = AcpMcpRegistrationFailure.Contain;

    /// <summary>单次工具调用超时（毫秒；上游 <c>toolCallTimeoutMs</c>，默认 60_000）。</summary>
    public int ToolCallTimeoutMs { get; init; } = 60_000;

    /// <summary>
    /// 工具结果图片准入的宿主服务（上游工具执行上下文上的 <c>attachments</c>／<c>llm</c>）；
    /// 缺席时图片一律投影为「无附件存储」诊断文本。
    /// </summary>
    public AcpMcpImageAdmissionServices? ImageAdmission { get; init; }
}

/// <summary>一条上游 MCP 工具适配成 <see cref="ToolDefinition"/> 所需的字段与取数回调。</summary>
public sealed record AcpMcpToolDefinitionOptions
{
    /// <summary>呈现给 <see cref="ToolRuntime"/> 的模型可见名（公开名）。</summary>
    public required string Name { get; init; }

    /// <summary>上游原始工具名；只用于线上调用与结果诊断。</summary>
    public required string RawName { get; init; }

    /// <summary>上游模型可见描述；缺省为空串。</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>上游 JSON 入参 schema（<see cref="ToolSchema.Parameters"/> 的纯 JSON 树）。</summary>
    public required IReadOnlyDictionary<string, object?> InputSchema { get; init; }

    /// <summary>声明的结构化输出 schema；缺席为 <see langword="null"/>。</summary>
    public object? OutputSchema { get; init; }

    /// <summary>上游工具是否要求本桥不支持的任务式执行。</summary>
    public bool TaskRequired { get; init; }

    /// <summary>
    /// 工具结果图片准入的宿主服务；缺席时图片投影为「无附件存储」诊断文本。
    /// </summary>
    public AcpMcpImageAdmissionServices? ImageAdmission { get; init; }

    /// <summary>
    /// 取得一次上游 MCP 原始结果。
    /// </summary>
    /// <param name="args">模型参数（非对象值退化为空对象）。</param>
    /// <param name="execution">本次 <see cref="ToolRuntime"/> 执行身份（含 Agent 与取消信号）。</param>
    /// <returns>外部的原始结果值；在暴露内容之前先过 MCP <c>CallToolResult</c> 形状校验。</returns>
    public required Func<object?, ToolExecution, Task<object?>> Call { get; init; }
}

/// <summary>
/// 工具桥：把已发现 MCP 工具按稳定公开名注册进 <see cref="ToolRuntime"/>，并把结果适配成
/// 规范 JSON 值与模型可见内容（上游 <c>dsh-mcp-client/src/tools.ts::syncTools</c> 与
/// <c>createMcpToolDefinition</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>§1083 收"工具定义适配 ＋ 两阶段注册进 ToolRuntime"，§1087 收图像准入与投影。</b> 上游
/// <c>tools.ts</c> 里的公开名派生已在 §1082 落地；§1083 补上 <see cref="SyncToolsAsync"/> 的
/// 抓取／换代替换、冲突回滚与 <see cref="CreateMcpToolDefinition"/> 的输出契约、结果校验、
/// 文本投影与图像拒绝路径；§1087 把 <c>prepareImageProjection</c>／<c>resolveImageAdmission</c>
/// 全链接入 <see cref="AcpMcpImageAdmissionServices"/>（附件存储、模型目录与执行身份路由），
/// 准入成功时把图片块按原位置投影成 <see cref="ImageBlock"/> 并持久化，拒绝时仍整批降级为诊断文本
/// 而保留程序化规范值。真实附件存储后端（<c>dsh-attachment</c>／<c>attachment-local</c>）在本仓
/// 尚未移植，因此宿主未注入接缝时仍走"未挂载附件存储"的拒绝分支。
/// </para>
/// <para>
/// <b>形状差（不新增差异号）：</b>官方 C# SDK 2.5.0 的 <c>Tool</c> 类型不暴露
/// <c>execution.taskSupport</c>（反序列化直接丢弃），因此 <see cref="SyncToolsAsync"/> 从
/// 发现的工具上读到的 <see cref="AcpMcpTool.TaskRequired"/> 恒为 <see langword="false"/>；
/// <see cref="AcpMcpToolDefinitionOptions.TaskRequired"/> 的执行期拒绝仍按上游实现并可直接判据。
/// 上游 <c>ctx.tools.register</c> 返回 disposer 闭包，本仓用 <see cref="ToolRuntime.Register"/>
/// 返回的 <see cref="Action"/> 一一对应。
/// </para>
/// <para>
/// <b>投影复检按上游保留为防御分支：</b><see cref="ProjectPreparedContent"/> 对规范值与内容的
/// 两道相等复检在 <see cref="ToolRuntime"/> 的"投影先于 post-execute、投影回调只用一次"管线下
/// 不会观察到改写（进入回调时结果仍是准备时的那份）；保留它们是为了与上游结构同形，不另造判据。
/// </para>
/// </remarks>
public static class AcpMcpToolBridge
{
    private static readonly IReadOnlyDictionary<string, object?> EmptyArguments =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>
    /// 把服务端的工具表同步进 <see cref="ToolRuntime"/>（上游 <c>syncTools</c>）。
    /// </summary>
    /// <param name="connection">已连接的 MCP 客户端会话（列表与调用都用同一实例）。</param>
    /// <param name="tools">目标工具运行时。</param>
    /// <param name="caller">注册落层与日志使用的调用方上下文。</param>
    /// <param name="options">服务端命名空间、调用超时与冲突处置。</param>
    /// <param name="previous">上一代同步的 disposer 表；只在抓取阶段成功之后释放。</param>
    /// <param name="cancellationToken">抓取阶段的取消。</param>
    /// <returns>本代已注册公开名到撤销句柄的新表；冲突被容纳时为空表。</returns>
    /// <exception cref="InvalidOperationException">
    /// 抓取阶段失败、同一公开名出现两次，或 <paramref name="options"/> 要求抛出注册冲突。
    /// </exception>
    public static async Task<IReadOnlyDictionary<string, Action>> SyncToolsAsync(
        AcpMcpConnection connection,
        ToolRuntime tools,
        Context caller,
        AcpMcpToolBridgeOptions options,
        IReadOnlyDictionary<string, Action>? previous = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.ServerName);

        // 第一阶段：抓取并构造下一代定义，不碰注册表；任何失败都保持上一代原样。
        var definitions = new Dictionary<string, ToolDefinition>(StringComparer.Ordinal);
        var listed = await connection.ListToolsAsync(cancellationToken).ConfigureAwait(false);
        foreach (var tool in listed)
        {
            var publicName = AcpMcpClient.PublicToolName(options.ServerName, tool.RawName);
            if (definitions.ContainsKey(publicName))
            {
                throw new InvalidOperationException(
                    $"mcp-client({options.ServerName}): server listed tool \"{tool.RawName}\" more than once — invalid tool list");
            }

            definitions[publicName] = CreateMcpToolDefinition(new AcpMcpToolDefinitionOptions
            {
                Name = publicName,
                RawName = tool.RawName,
                Description = tool.Description,
                InputSchema = (IReadOnlyDictionary<string, object?>)FromJsonElement(tool.InputSchema)!,
                OutputSchema = tool.OutputSchema is { } outputSchema ? FromJsonElement(outputSchema) : null,
                TaskRequired = tool.TaskRequired,
                ImageAdmission = options.ImageAdmission,
                Call = CreateCall(connection, options, tool.RawName),
            });
        }

        // 第二阶段：替换世代。冲突只可能是外来注册占住了本服务的命名空间 ⇒ 全有或全无。
        if (previous is not null)
        {
            foreach (var dispose in previous.Values)
            {
                dispose();
            }
        }

        var disposers = new Dictionary<string, Action>(StringComparer.Ordinal);
        try
        {
            foreach (var (publicName, definition) in definitions)
            {
                disposers[publicName] = tools.Register(definition, caller);
            }
        }
        catch (Exception error)
        {
            foreach (var dispose in disposers.Values)
            {
                dispose();
            }

            caller.Logger.Log(
                LogLevel.Error,
                $"mcp-client({options.ServerName}): tool registration failed, no tools registered: {error}");
            if (options.RegistrationFailure == AcpMcpRegistrationFailure.Throw)
            {
                throw;
            }

            return new Dictionary<string, Action>(StringComparer.Ordinal);
        }

        return disposers;
    }

    /// <summary>
    /// 把一条上游 MCP 工具适配成 <see cref="ToolDefinition"/>（上游
    /// <c>tools.ts::createMcpToolDefinition</c>）。
    /// </summary>
    /// <param name="options">工具字段与原始结果回调。</param>
    /// <returns>尚未注册的工具定义。</returns>
    public static ToolDefinition CreateMcpToolDefinition(AcpMcpToolDefinitionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Name);
        ArgumentNullException.ThrowIfNull(options.RawName);
        ArgumentNullException.ThrowIfNull(options.Description);
        ArgumentNullException.ThrowIfNull(options.InputSchema);
        ArgumentNullException.ThrowIfNull(options.Call);

        var projections = new ConditionalWeakTable<ToolExecution, PreparedProjection>();
        return new ToolDefinition(
            Schema: new ToolSchema(options.Name, options.Description, options.InputSchema),
            Output: CreateOutput(options.RawName, SupportedOutputSchema(options.OutputSchema)),
            Execute: CreateExecutor(options, projections),
            ProjectContent: (execution, result) => ProjectPreparedContent(projections, execution, result));
    }

    /// <summary>把一条已连接会话的原始调用映射成 <see cref="AcpMcpToolDefinitionOptions.Call"/>。</summary>
    private static Func<object?, ToolExecution, Task<object?>> CreateCall(
        AcpMcpConnection connection,
        AcpMcpToolBridgeOptions options,
        string rawName)
    {
        return async (args, execution) =>
        {
            var argsObj = args as IReadOnlyDictionary<string, object?> ?? EmptyArguments;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(execution.Signal.Token);
            timeoutCts.CancelAfter(Math.Max(0, options.ToolCallTimeoutMs));
            CallToolResult result;
            try
            {
                result = await connection.Client.CallToolAsync(
                    rawName,
                    argsObj,
                    progress: null,
                    options: null,
                    cancellationToken: timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!execution.Signal.IsAborted)
            {
                throw new TimeoutException(
                    $"mcp-client({options.ServerName}): tool call \"{rawName}\" timed out after {options.ToolCallTimeoutMs}ms");
            }

            return ToJsonResult(result);
        };
    }

    /// <summary>只保留受支持子集的输出 schema；不支持的 MCP 词汇退回无约束（上游 <c>supportedOutputSchema</c>）。</summary>
    private static JsonSchemaNode? SupportedOutputSchema(object? candidate)
    {
        if (candidate is null)
        {
            return null;
        }

        try
        {
            return JsonSchemaGuard.AssertSupportedJsonSchema(candidate);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>构造规范结果 schema 与现有 Native 文本投影（上游 <c>createOutput</c>）。</summary>
    private static ToolOutputDefinition CreateOutput(string rawName, JsonSchemaNode? structuredSchema)
    {
        var properties = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["content"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["type"] = JsonSchemaTypes.Array,
                ["items"] = new Dictionary<string, object?>(StringComparer.Ordinal),
            },
            ["structuredContent"] = structuredSchema is null
                ? new Dictionary<string, object?>(StringComparer.Ordinal)
                : structuredSchema.Raw,
        };
        var raw = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = JsonSchemaTypes.Object,
            ["properties"] = properties,
            ["required"] = structuredSchema is null
                ? new List<object?> { "content" }
                : new List<object?> { "content", "structuredContent" },
            ["additionalProperties"] = false,
        };

        return new ToolOutputDefinition(
            JsonSchemaGuard.AssertSupportedJsonSchema(raw),
            (_, value) => [new TextBlock(ExtractText(ValueContent(value), rawName))]);
    }

    private static IReadOnlyList<object?> ValueContent(object? value) =>
        value is IReadOnlyDictionary<string, object?> record
        && record.TryGetValue("content", out var content)
        && content is IReadOnlyList<object?> list
            ? list
            : [];

    /// <summary>
    /// 调原始结果回调、校验 <c>CallToolResult</c> 形状并准备规范内容（上游 <c>createExecutor</c>）。
    /// MCP <c>isError</c> 在图像存储之前就抛，让 <see cref="ToolRuntime"/> 记为失败。
    /// </summary>
    private static Func<object?, ToolRunContext, Task<object?>> CreateExecutor(
        AcpMcpToolDefinitionOptions options,
        ConditionalWeakTable<ToolExecution, PreparedProjection> projections)
    {
        var rawName = options.RawName;
        return async (args, run) =>
        {
            if (options.TaskRequired)
            {
                throw new InvalidOperationException(
                    $"Tool \"{rawName}\" requires task-based execution, which this bridge does not support");
            }

            // 模型偶尔会输出裸字符串／数字／null；退化成空对象让服务端给出具体的缺参错误。
            var argsObj = args as IReadOnlyDictionary<string, object?> ?? EmptyArguments;
            var validated = ValidateCallToolResult(await options.Call(argsObj, run.Execution).ConfigureAwait(false), rawName);

            var content = validated.Content;
            var text = ExtractText(content, rawName);
            if (validated.IsError)
            {
                throw new InvalidOperationException(text);
            }

            var value = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["content"] = content,
            };
            if (validated.HasStructuredContent)
            {
                value["structuredContent"] = validated.StructuredContent;
            }

            if (ContainsImage(content))
            {
                var fallback = new List<AiContentBlock> { new TextBlock(ExtractText(content, rawName)) };
                var projected = await PrepareImageProjectionAsync(
                    content, rawName, options.ImageAdmission, run.Execution).ConfigureAwait(false);
                projections.AddOrUpdate(run.Execution, new PreparedProjection(value, fallback, projected));
            }

            return value;
        };
    }

    /// <summary>执行期准备好的一次投影（上游 <c>PreparedProjection</c>）。</summary>
    private sealed record PreparedProjection(
        object Value,
        IReadOnlyList<AiContentBlock> Fallback,
        IReadOnlyList<AiContentBlock> Content);

    /// <summary>
    /// 只对同一次精确执行、且值／内容都没被策略改写的成功结论装入准备内容（上游
    /// <c>createMcpToolDefinition.projectContent</c>）。
    /// </summary>
    private static IReadOnlyList<AiContentBlock>? ProjectPreparedContent(
        ConditionalWeakTable<ToolExecution, PreparedProjection> projections,
        ToolExecution execution,
        ToolExecutionResult result)
    {
        if (!projections.TryGetValue(execution, out var projection))
        {
            return null;
        }

        projections.Remove(execution);
        if (result is not ToolExecutionResult.Success success)
        {
            return null;
        }

        if (!JsonDeepEquals(success.Value, projection.Value))
        {
            return null;
        }

        if (!ContentEquals(success.Content, projection.Fallback))
        {
            return null;
        }

        return projection.Content;
    }

    /// <summary>一次已通过外部形状校验的 MCP 结果。</summary>
    private sealed record ValidatedCallToolResult(
        List<object?> Content,
        bool HasStructuredContent,
        object? StructuredContent,
        bool IsError);

    /// <summary>校验外部返回的 <c>CallToolResult</c> 形状（上游 <c>specTypeSchemas.CallToolResult</c>）。</summary>
    private static ValidatedCallToolResult ValidateCallToolResult(object? raw, string rawName)
    {
        var issues = new List<string>();
        var content = new List<object?>();
        var hasStructuredContent = false;
        object? structuredContent = null;
        var isError = false;

        if (raw is not IReadOnlyDictionary<string, object?> record)
        {
            issues.Add("result: expected an object");
        }
        else
        {
            if (!record.TryGetValue("content", out var contentValue)
                || contentValue is not IReadOnlyList<object?> blocks)
            {
                issues.Add("content: expected an array");
            }
            else
            {
                for (var index = 0; index < blocks.Count; index++)
                {
                    if (ValidateContentBlock(blocks[index], index, issues))
                    {
                        content.Add(blocks[index]);
                    }
                }
            }

            if (record.TryGetValue("structuredContent", out var structuredValue))
            {
                // 上游规范类型把它声明成任意 JsonValue（工具可以返回数组等非对象结构）；
                // 是否需要对象形由工具自己声明的输出 schema 决定。
                hasStructuredContent = true;
                structuredContent = structuredValue;
            }

            if (record.TryGetValue("isError", out var isErrorValue))
            {
                if (isErrorValue is bool flag)
                {
                    isError = flag;
                }
                else
                {
                    issues.Add("isError: expected a boolean");
                }
            }
        }

        if (issues.Count > 0)
        {
            throw new InvalidOperationException(
                $"Tool \"{rawName}\" returned an invalid MCP result: {string.Join("; ", issues)}");
        }

        return new ValidatedCallToolResult(content, hasStructuredContent, structuredContent, isError);
    }

    /// <summary>按 MCP 内容块的闭合联合校验一个块；不合法时记一条问题并回 <see langword="false"/>。</summary>
    private static bool ValidateContentBlock(object? block, int index, List<string> issues)
    {
        if (block is not IReadOnlyDictionary<string, object?> record)
        {
            issues.Add($"content[{index}]: expected an object");
            return false;
        }

        if (!record.TryGetValue("type", out var typeValue) || typeValue is not string type)
        {
            issues.Add($"content[{index}].type: expected a string");
            return false;
        }

        switch (type)
        {
            case "text":
                return RequireString(record, "text", $"content[{index}]", issues);
            case "image":
            case "audio":
                return RequireBase64String(record, "data", $"content[{index}]", issues)
                    & RequireString(record, "mimeType", $"content[{index}]", issues);
            case "resource_link":
                return RequireString(record, "name", $"content[{index}]", issues)
                    & RequireString(record, "uri", $"content[{index}]", issues);
            case "resource":
            {
                if (!record.TryGetValue("resource", out var resourceValue)
                    || resourceValue is not IReadOnlyDictionary<string, object?> resource)
                {
                    issues.Add($"content[{index}].resource: expected an object");
                    return false;
                }

                var valid = RequireString(resource, "uri", $"content[{index}].resource", issues);
                if (resource.TryGetValue("text", out var textValue) && textValue is string)
                {
                    return valid;
                }

                if (resource.TryGetValue("blob", out var blobValue)
                    && blobValue is string blob
                    && IsBase64(blob))
                {
                    return valid;
                }

                issues.Add($"content[{index}].resource: expected text or base64 blob");
                return false;
            }

            default:
                issues.Add($"content[{index}].type: unsupported content type \"{type}\"");
                return false;
        }
    }

    private static bool RequireString(
        IReadOnlyDictionary<string, object?> record,
        string field,
        string path,
        List<string> issues)
    {
        if (record.TryGetValue(field, out var value) && value is string)
        {
            return true;
        }

        issues.Add($"{path}.{field}: expected a string");
        return false;
    }

    private static bool RequireBase64String(
        IReadOnlyDictionary<string, object?> record,
        string field,
        string path,
        List<string> issues)
    {
        if (record.TryGetValue(field, out var value) && value is string text && IsBase64(text))
        {
            return true;
        }

        issues.Add($"{path}.{field}: expected a base64 string");
        return false;
    }

    /// <summary>
    /// 与上游校验形状时调用的 <c>atob</c>（WHATWG forgiving-base64）等价：忽略 ASCII 空白、
    /// padding 可省略，拒绝长度 mod 4 == 1 与字母表外字符。规范化与否留给 <see cref="IsCanonicalBase64"/>。
    /// </summary>
    private static bool IsBase64(string value)
    {
        Span<char> buffer = value.Length <= 512 ? stackalloc char[value.Length] : new char[value.Length];
        var length = 0;
        foreach (var character in value)
        {
            if (character is ' ' or '\t' or '\n' or '\f' or '\r')
            {
                continue;
            }

            buffer[length++] = character;
        }

        if (length % 4 == 0)
        {
            if (length > 0 && buffer[length - 1] == '=')
            {
                length--;
                if (length > 0 && buffer[length - 1] == '=')
                {
                    length--;
                }
            }
        }

        if (length % 4 == 1)
        {
            return false;
        }

        for (var index = 0; index < length; index++)
        {
            var character = buffer[index];
            if (!(character is >= 'A' and <= 'Z'
                or >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '+'
                or '/'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>一个未经校验的 MCP 内容数组里有没有声明的图像块。</summary>
    private static bool ContainsImage(IReadOnlyList<object?> content)
    {
        foreach (var value in content)
        {
            if (value is IReadOnlyDictionary<string, object?> record
                && record.TryGetValue("type", out var type)
                && type is string name
                && string.Equals(name, "image", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 解码、预检并持久化一批有序图像，再按原位置投影成模型内容（上游
    /// <c>prepareImageProjection</c>）。任一环节拒绝时整批图像都投影为诊断文本，
    /// 同时程序化规范值保持原样。
    /// </summary>
    private static async Task<IReadOnlyList<AiContentBlock>> PrepareImageProjectionAsync(
        IReadOnlyList<object?> content,
        string toolName,
        AcpMcpImageAdmissionServices? services,
        ToolExecution execution)
    {
        var decoded = new List<AcpSavedImage>();
        var validationErrors = new Dictionary<int, string>();
        var imageIndexes = new List<int>();
        for (var index = 0; index < content.Count; index++)
        {
            if (content[index] is not IReadOnlyDictionary<string, object?> block
                || !block.TryGetValue("type", out var type)
                || type is not string name
                || !string.Equals(name, "image", StringComparison.Ordinal))
            {
                continue;
            }

            imageIndexes.Add(index);
            try
            {
                decoded.Add(DecodeImage(block));
            }
            catch (InvalidOperationException error)
            {
                validationErrors[index] = error.Message;
            }
        }

        if (validationErrors.Count > 0)
        {
            return ProjectContent(
                content,
                toolName,
                (block, index) => new TextBlock(ImageDiagnostic(
                    block,
                    validationErrors.TryGetValue(index, out var reason)
                        ? reason
                        : "another image in the same result was invalid")));
        }

        AcpMcpImageAdmissionServices attachments;
        try
        {
            attachments = await ResolveImageAdmissionAsync(services, execution).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            return ProjectContent(
                content,
                toolName,
                (block, _) => new TextBlock(ImageDiagnostic(block, error.Message)));
        }

        IReadOnlyList<ImageAttachmentRef> refs;
        try
        {
            refs = await attachments.SaveImages(decoded).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            var reason = AcpAttachmentCodes.IsImageAdmissionError(error)
                ? $"image admission rejected the result: {error.Message}"
                : "durable image storage rejected the result";
            return ProjectContent(
                content,
                toolName,
                (block, _) => new TextBlock(ImageDiagnostic(block, reason)));
        }

        var byIndex = new Dictionary<int, ImageAttachmentRef>(imageIndexes.Count);
        for (var offset = 0; offset < imageIndexes.Count; offset++)
        {
            byIndex[imageIndexes[offset]] = refs[offset];
        }

        return ProjectContent(
            content,
            toolName,
            (_, index) => new ImageBlock(byIndex[index]));
    }

    /// <summary>
    /// 解析当前模型路由并确认它声明了图片输入（上游 <c>resolveImageAdmission</c>）。
    /// 失败原因以稳定诊断文本随图片块投影，不向上抛成工具失败。
    /// </summary>
    private static async ValueTask<AcpMcpImageAdmissionServices> ResolveImageAdmissionAsync(
        AcpMcpImageAdmissionServices? services,
        ToolExecution execution)
    {
        if (services is null || !services.StoreMounted)
        {
            throw new InvalidOperationException("no attachment store is mounted");
        }

        var route = services.ResolveRoute(execution);
        if (route is null || !services.LlmMounted)
        {
            throw new InvalidOperationException("the current model route could not be resolved");
        }

        LlmModelInfo? info;
        try
        {
            info = await services.ResolveModelInfo(route.Provider, route.Model, execution.Signal.Token)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            throw new InvalidOperationException("the current model route could not be verified");
        }

        if (!ModelModalities.Contains(info?.InputModalities, ModelModality.Image))
        {
            throw new InvalidOperationException($"model \"{route.Model}\" does not declare image input");
        }

        if (execution.Signal.IsAborted)
        {
            throw new InvalidOperationException("the tool call was canceled before image storage");
        }

        return services;
    }

    /// <summary>校验一张声明图像的可接受媒体类型与规范 base64 并解码（上游 <c>decodeImage</c>）。</summary>
    private static AcpSavedImage DecodeImage(IReadOnlyDictionary<string, object?> block)
    {
        var mediaType = block.TryGetValue("mimeType", out var mimeValue) ? mimeValue as string : null;
        if (mediaType is not ("image/png" or "image/jpeg" or "image/webp" or "image/gif"))
        {
            throw new InvalidOperationException("the declared media type is not PNG, JPEG, WebP, or GIF");
        }

        var data = block.TryGetValue("data", out var dataValue) ? dataValue as string : null;
        if (data is null || !IsCanonicalBase64(data))
        {
            throw new InvalidOperationException("the image data is not canonical base64");
        }

        return new AcpSavedImage(Convert.FromBase64String(data), mediaType);
    }

    /// <summary>只有规范 RFC 4648 base64（无空白、无 URL 安全别名、可往返）才被接受。</summary>
    private static bool IsCanonicalBase64(string value)
    {
        if (value.Length % 4 != 0)
        {
            return false;
        }

        var padding = 0;
        if (value.Length > 0 && value[^1] == '=')
        {
            padding++;
        }

        if (value.Length > 1 && value[^2] == '=')
        {
            padding++;
        }

        if (padding > 2)
        {
            return false;
        }

        for (var index = 0; index < value.Length - padding; index++)
        {
            var character = value[index];
            if (!(character is >= 'A' and <= 'Z'
                or >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '+'
                or '/'))
            {
                return false;
            }
        }

        try
        {
            // .NET 的 FromBase64String 比 Node 的 Buffer.from 严：非零填充位（如 "AR=="）也判
            // FormatException，所以这一句同时覆盖上游的正则匹配与往返再编码两道校验。
            _ = Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            return false;
        }

        return true;
    }

    /// <summary>未准入图像的稳定诊断文本（上游 <c>imageDiagnostic</c>）。</summary>
    private static string ImageDiagnostic(IReadOnlyDictionary<string, object?> block, string reason)
    {
        var mediaType = block.TryGetValue("mimeType", out var mimeValue) && mimeValue is string declared
            ? declared
            : "unknown media type";
        return $"[image unavailable: {mediaType}; {reason}; raw image data remains available to programmatic callers]";
    }

    /// <summary>从 MCP 内容数组抽出单一文本（上游 <c>extractText</c>）。</summary>
    private static string ExtractText(IReadOnlyList<object?> mcpContent, string toolName)
    {
        var content = ProjectContent(mcpContent, toolName);
        var parts = new string[content.Count];
        for (var index = 0; index < content.Count; index++)
        {
            parts[index] = ((TextBlock)content[index]).Text;
        }

        return string.Join('\n', parts);
    }

    /// <summary>
    /// 把有序 MCP 块投影成核心内容词汇：连续文本段以换行合并，图像在原位置切开文本段
    /// （上游 <c>projectContent</c>）。
    /// </summary>
    private static IReadOnlyList<AiContentBlock> ProjectContent(
        IReadOnlyList<object?> mcpContent,
        string toolName,
        Func<IReadOnlyDictionary<string, object?>, int, AiContentBlock>? image = null)
    {
        var projected = new List<AiContentBlock>();
        var text = new List<string>();

        void FlushText()
        {
            if (text.Count == 0)
            {
                return;
            }

            projected.Add(new TextBlock(string.Join('\n', text)));
            text.Clear();
        }

        for (var index = 0; index < mcpContent.Count; index++)
        {
            var value = mcpContent[index];
            if (value is not IReadOnlyDictionary<string, object?> block)
            {
                text.Add("[unsupported MCP content block: expected an object]");
                continue;
            }

            var type = block.TryGetValue("type", out var typeValue) ? typeValue as string : null;
            switch (type)
            {
                case "text":
                    if (block.TryGetValue("text", out var textValue))
                    {
                        text.Add(FormatValue(textValue));
                    }

                    break;
                case "image":
                    FlushText();
                    if (image is not null)
                    {
                        projected.Add(image(block, index));
                    }
                    else
                    {
                        projected.Add(new TextBlock(ImageDiagnostic(
                            block, "this result was not admitted to durable model context")));
                    }

                    break;
                case "resource_link":
                    if (!block.ContainsKey("name") || !block.ContainsKey("uri"))
                    {
                        text.Add("[resource link unavailable: the MCP block is missing its name or URI]");
                    }
                    else
                    {
                        text.Add($"Resource link: {FormatValue(block["name"])} ({FormatValue(block["uri"])})");
                    }

                    break;
                case "audio":
                {
                    var mediaType = block.TryGetValue("mimeType", out var mimeValue) && mimeValue is string declared
                        ? declared
                        : "unknown media type";
                    text.Add(
                        $"[audio result unsupported: {mediaType}; raw audio data remains available to programmatic callers]");
                    break;
                }

                case "resource":
                    text.Add("[embedded resource unsupported; raw resource data remains available to programmatic callers]");
                    break;
                default:
                    text.Add($"[unsupported MCP content type: {type ?? "undefined"}]");
                    break;
            }
        }

        FlushText();
        return projected.Count > 0
            ? projected
            : [new TextBlock($"({toolName} returned no model-visible content)")];
    }

    private static string FormatValue(object? value) => value switch
    {
        null => "null",
        string text => text,
        bool flag => flag ? "true" : "false",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "null",
    };

    /// <summary>把官方 SDK 的结果类型还原成 MCP 线上 JSON 形状（保留规范值的块顺序与声明字段）。</summary>
    private static Dictionary<string, object?> ToJsonResult(CallToolResult result)
    {
        var content = new List<object?>(result.Content.Count);
        foreach (var block in result.Content)
        {
            content.Add(ToJsonBlock(block));
        }

        var value = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["content"] = content,
        };
        if (result.StructuredContent is { } structured)
        {
            value["structuredContent"] = FromJsonElement(structured);
        }

        if (result.IsError is { } isError)
        {
            value["isError"] = isError;
        }

        return value;
    }

    private static Dictionary<string, object?> ToJsonBlock(ModelContextProtocol.Protocol.ContentBlock block)
    {
        var json = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = block.Type,
        };
        switch (block)
        {
            case TextContentBlock text:
                json["text"] = text.Text;
                break;
            case ImageContentBlock image:
                json["data"] = Encoding.UTF8.GetString(image.Data.Span);
                json["mimeType"] = image.MimeType;
                break;
            case AudioContentBlock audio:
                json["data"] = Encoding.UTF8.GetString(audio.Data.Span);
                json["mimeType"] = audio.MimeType;
                break;
            case ResourceLinkBlock link:
                json["name"] = link.Name;
                json["uri"] = link.Uri;
                if (link.Title is not null)
                {
                    json["title"] = link.Title;
                }

                if (link.Description is not null)
                {
                    json["description"] = link.Description;
                }

                if (link.MimeType is not null)
                {
                    json["mimeType"] = link.MimeType;
                }

                if (link.Size is { } size)
                {
                    json["size"] = size;
                }

                break;
            case EmbeddedResourceBlock embedded:
                json["resource"] = ToJsonResource(embedded.Resource);
                break;
        }

        if (block.Annotations is { } annotations)
        {
            json["annotations"] = ToJsonAnnotations(annotations);
        }

        if (block.Meta is { } meta)
        {
            json["_meta"] = JsonNodes.From(meta);
        }

        return json;
    }

    private static Dictionary<string, object?> ToJsonResource(ResourceContents resource)
    {
        var json = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["uri"] = resource.Uri,
        };
        if (resource.MimeType is not null)
        {
            json["mimeType"] = resource.MimeType;
        }

        if (resource.Meta is { } meta)
        {
            json["_meta"] = JsonNodes.From(meta);
        }

        switch (resource)
        {
            case TextResourceContents text:
                json["text"] = text.Text;
                break;
            case BlobResourceContents blob:
                json["blob"] = Encoding.UTF8.GetString(blob.Blob.Span);
                break;
        }

        return json;
    }

    private static Dictionary<string, object?> ToJsonAnnotations(Annotations annotations)
    {
        var json = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (annotations.Audience is { Count: > 0 } audience)
        {
            var roles = new List<object?>(audience.Count);
            foreach (var role in audience)
            {
                roles.Add(role == Role.User ? "user" : "assistant");
            }

            json["audience"] = roles;
        }

        if (annotations.Priority is { } priority)
        {
            json["priority"] = (double)priority;
        }

        if (annotations.LastModified is { } lastModified)
        {
            json["lastModified"] = lastModified.ToString("O", CultureInfo.InvariantCulture);
        }

        return json;
    }

    /// <summary>把 <see cref="JsonElement"/> 换成注册表用的纯 JSON 形状（对象→字典、数组→列表）。</summary>
    private static object? FromJsonElement(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Undefined)
        {
            return null;
        }

        return JsonNodes.From(JsonNode.Parse(element.GetRawText()));
    }

    /// <summary>纯 JSON 值的结构相等（对应上游 <c>isDeepStrictEqual</c> 的两侧比较）。</summary>
    private static bool JsonDeepEquals(object? left, object? right)
    {
        var pending = new Stack<(object? Left, object? Right)>();
        pending.Push((left, right));
        while (pending.Count > 0)
        {
            var (a, b) = pending.Pop();
            if (a is null || b is null)
            {
                if (a is not null || b is not null)
                {
                    return false;
                }

                continue;
            }

            if (a is IReadOnlyDictionary<string, object?> mapA && b is IReadOnlyDictionary<string, object?> mapB)
            {
                if (mapA.Count != mapB.Count)
                {
                    return false;
                }

                foreach (var (key, value) in mapA)
                {
                    if (!mapB.TryGetValue(key, out var other))
                    {
                        return false;
                    }

                    pending.Push((value, other));
                }

                continue;
            }

            if (a is IReadOnlyList<object?> listA && b is IReadOnlyList<object?> listB)
            {
                if (listA.Count != listB.Count)
                {
                    return false;
                }

                for (var index = 0; index < listA.Count; index++)
                {
                    pending.Push((listA[index], listB[index]));
                }

                continue;
            }

            if (a is JsonNode nodeA && b is JsonNode nodeB)
            {
                if (!JsonNode.DeepEquals(nodeA, nodeB))
                {
                    return false;
                }

                continue;
            }

            if (!ScalarEquals(a, b))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ScalarEquals(object left, object right)
    {
        if (IsNumber(left) && IsNumber(right))
        {
            return Convert.ToDouble(left, CultureInfo.InvariantCulture)
                == Convert.ToDouble(right, CultureInfo.InvariantCulture);
        }

        return left.Equals(right);
    }

    private static bool IsNumber(object value) =>
        value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;

    private static bool ContentEquals(IReadOnlyList<AiContentBlock> left, IReadOnlyList<AiContentBlock> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var index = 0; index < left.Count; index++)
        {
            if (!Equals(left[index], right[index]))
            {
                return false;
            }
        }

        return true;
    }
}
