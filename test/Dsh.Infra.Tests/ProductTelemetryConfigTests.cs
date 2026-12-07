namespace Dsh.Infra.Tests;

public sealed class ProductTelemetryConfigTests
{
    private static ProductTelemetryConfig Base() => new()
    {
        ServiceName = "dsh",
        ServiceVersion = "1.0",
    };

    [Fact]
    public void T489DefaultsTheCollectorAndBatchSettings()
    {
        var config = ProductTelemetrySettings.Resolve(Base());

        Assert.Equal("https://dsh-otel-collector.deepseeksvc.com/v1/logs", config.Endpoint);
        Assert.Equal("dsh_otel_report", config.Channel);
        Assert.Equal(512, config.MaxExportBatchSize);
        Assert.Equal(2048, config.MaxQueueSize);
        Assert.Equal(30000, config.ScheduledDelayMillis);
        Assert.Equal(15000, config.TimeoutMillis);
        Assert.Equal(20000, config.ExportTimeoutMillis);
        Assert.Equal(21000, config.ShutdownTimeoutMillis);
    }

    [Fact]
    public void T490OnlyHttpAndHttpsCollectorUrlsAreAccepted()
    {
        Assert.Equal("https://collector.example.com/v1/logs", ProductTelemetrySettings.Resolve(new ProductTelemetryConfig
        {
            ServiceName = "dsh",
            ServiceVersion = "1.0",
            Endpoint = "https://collector.example.com/v1/logs",
        }).Endpoint);

        Assert.Throws<ArgumentException>(() => ProductTelemetrySettings.Resolve(new ProductTelemetryConfig
        {
            ServiceName = "dsh",
            ServiceVersion = "1.0",
            Endpoint = "not a url",
        }));
        Assert.Throws<ArgumentException>(() => ProductTelemetrySettings.Resolve(new ProductTelemetryConfig
        {
            ServiceName = "dsh",
            ServiceVersion = "1.0",
            Endpoint = "ftp://collector.example.com/v1/logs",
        }));
    }

    [Fact]
    public void T491ChannelMustBeAValidHeaderValue()
    {
        Assert.Throws<ArgumentException>(() => ProductTelemetrySettings.Resolve(new ProductTelemetryConfig
        {
            ServiceName = "dsh",
            ServiceVersion = "1.0",
            Channel = "bad\r\nvalue",
        }));
        Assert.Throws<ArgumentException>(() => ProductTelemetrySettings.Resolve(new ProductTelemetryConfig
        {
            ServiceName = "dsh",
            ServiceVersion = "1.0",
            Channel = "",
        }));
    }

    [Fact]
    public void T492ExportBatchCannotExceedTheQueue()
    {
        Assert.Throws<ArgumentException>(() => ProductTelemetrySettings.Resolve(new ProductTelemetryConfig
        {
            ServiceName = "dsh",
            ServiceVersion = "1.0",
            MaxExportBatchSize = 2049,
            MaxQueueSize = 2048,
        }));
    }
}
