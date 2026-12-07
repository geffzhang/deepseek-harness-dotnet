namespace Dsh.Infra;

/// <summary>应用组合给出的 product telemetry 配置。</summary>
public sealed record ProductTelemetryConfig
{
    /// <summary>完整 HTTP(S) logs URL。</summary>
    public string? Endpoint { get; init; }

    /// <summary>Collector 路由头。</summary>
    public string? Channel { get; init; }

    /// <summary>资源 service.name，必填。</summary>
    public required string ServiceName { get; init; }

    /// <summary>资源 service.version，必填。</summary>
    public required string ServiceVersion { get; init; }

    /// <summary>单次导出的最大记录数。</summary>
    public int? MaxExportBatchSize { get; init; }

    /// <summary>队列上限。</summary>
    public int? MaxQueueSize { get; init; }

    /// <summary>半批导出的延迟毫秒。</summary>
    public int? ScheduledDelayMillis { get; init; }

    /// <summary>导出器 HTTP 超时毫秒。</summary>
    public int? TimeoutMillis { get; init; }

    /// <summary>单批导出的处理器超时毫秒。</summary>
    public int? ExportTimeoutMillis { get; init; }

    /// <summary>停机排空期限毫秒。</summary>
    public int? ShutdownTimeoutMillis { get; init; }
}

/// <summary>完成默认填充后的 product telemetry 配置。</summary>
public sealed record ResolvedProductTelemetryConfig
{
    /// <summary>完整 logs URL。</summary>
    public required string Endpoint { get; init; }

    /// <summary>路由头值。</summary>
    public required string Channel { get; init; }

    /// <inheritdoc cref="ProductTelemetryConfig.ServiceName"/>
    public required string ServiceName { get; init; }

    /// <inheritdoc cref="ProductTelemetryConfig.ServiceVersion"/>
    public required string ServiceVersion { get; init; }

    /// <inheritdoc cref="ProductTelemetryConfig.MaxExportBatchSize"/>
    public required int MaxExportBatchSize { get; init; }

    /// <inheritdoc cref="ProductTelemetryConfig.MaxQueueSize"/>
    public required int MaxQueueSize { get; init; }

    /// <inheritdoc cref="ProductTelemetryConfig.ScheduledDelayMillis"/>
    public required int ScheduledDelayMillis { get; init; }

    /// <inheritdoc cref="ProductTelemetryConfig.TimeoutMillis"/>
    public required int TimeoutMillis { get; init; }

    /// <inheritdoc cref="ProductTelemetryConfig.ExportTimeoutMillis"/>
    public required int ExportTimeoutMillis { get; init; }

    /// <inheritdoc cref="ProductTelemetryConfig.ShutdownTimeoutMillis"/>
    public required int ShutdownTimeoutMillis { get; init; }
}

/// <summary>product telemetry 的默认填充与启动期校验。</summary>
public static class ProductTelemetrySettings
{
    /// <summary>缺省 collector 地址。</summary>
    public const string DefaultEndpoint = "https://dsh-otel-collector.deepseeksvc.com/v1/logs";

    /// <summary>缺省路由头值。</summary>
    public const string DefaultChannel = "dsh_otel_report";

    /// <summary>把可选配置补成运行配置，并拒绝非法地址、路由头与队列形状。</summary>
    public static ResolvedProductTelemetryConfig Resolve(ProductTelemetryConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var endpoint = config.Endpoint ?? DefaultEndpoint;
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException(
                "product-telemetry-otel: endpoint must be a valid HTTP(S) URL", nameof(config));
        }

        var channel = config.Channel ?? DefaultChannel;
        if (channel.Length == 0 || channel.Any(IsInvalidHeaderChar))
        {
            throw new ArgumentException(
                "product-telemetry-otel: channel must be a valid HTTP header value", nameof(config));
        }

        var maxExportBatchSize = config.MaxExportBatchSize ?? 512;
        var maxQueueSize = config.MaxQueueSize ?? 2048;
        if (maxExportBatchSize > maxQueueSize)
        {
            throw new ArgumentException(
                "product-telemetry-otel: maxExportBatchSize must not exceed maxQueueSize", nameof(config));
        }

        return new ResolvedProductTelemetryConfig
        {
            Endpoint = endpoint,
            Channel = channel,
            ServiceName = config.ServiceName,
            ServiceVersion = config.ServiceVersion,
            MaxExportBatchSize = maxExportBatchSize,
            MaxQueueSize = maxQueueSize,
            ScheduledDelayMillis = config.ScheduledDelayMillis ?? 30000,
            TimeoutMillis = config.TimeoutMillis ?? 15000,
            ExportTimeoutMillis = config.ExportTimeoutMillis ?? 20000,
            ShutdownTimeoutMillis = config.ShutdownTimeoutMillis ?? 21000,
        };
    }

    private static bool IsInvalidHeaderChar(char value) => value < 0x20 || value == 0x7f;
}
