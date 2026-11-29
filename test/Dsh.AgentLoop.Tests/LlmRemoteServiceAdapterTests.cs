namespace Dsh.AgentLoop.Tests;

using System.Text.Json;
using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Rpc;
using Dsh.Rpc.Host;

/// <summary>
/// <c>LlmRuntime</c> 的远端适配器：不改 Llm 的依赖方向，也不覆盖进程内 <c>llm</c> 服务。
/// </summary>
public sealed class LlmRemoteServiceAdapterTests
{
    [Fact]
    public void T2457TheBindingNamesTheLlmServiceButPointsAtTheAdapter()
    {
        var adapter = new LlmRemoteServiceAdapter(new LlmRuntime(new Context()));

        Assert.Same(adapter, adapter.RemoteBinding.Service);
        Assert.Equal("llm", adapter.RemoteBinding.ServiceKey);
        Assert.Equal("llm", adapter.RemoteBinding.Namespace);
    }

    [Fact]
    public async Task T2458ListProvidersRunsTheRealRuntime()
    {
        var adapter = new LlmRemoteServiceAdapter(new LlmRuntime(new Context()));
        var descriptor = LlmRuntime.RemoteMethods.Find("llm", "listProviders")!;

        var result = await adapter.InvokeAsync(
            descriptor,
            new Dictionary<string, object?>(StringComparer.Ordinal));

        Assert.NotNull(result);
    }

    [Fact]
    public async Task T2459ADiscoverModelsRequestOfTheWrongShapeFailsLoudly()
    {
        var adapter = new LlmRemoteServiceAdapter(new LlmRuntime(new Context()));
        var descriptor = LlmRuntime.RemoteMethods.Find("llm", "discoverModels")!;
        var args = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["settingsNs"] = JsonSerializer.SerializeToElement("ns"),
            ["request"] = JsonSerializer.SerializeToElement(1),
        };

        var failure = await Assert.ThrowsAsync<RemoteInvocationException>(
            () => adapter.InvokeAsync(descriptor, args));

        Assert.Equal("gateway/input-invalid", failure.Code);
    }

    [Fact]
    public async Task T2460AnUnknownExportNameIsNotGuessed()
    {
        var adapter = new LlmRemoteServiceAdapter(new LlmRuntime(new Context()));
        var descriptor = new RemoteMethodDescriptor
        {
            Service = "llm",
            Method = "Unknown",
            ExportName = "unknown",
        };

        var failure = await Assert.ThrowsAsync<RemoteInvocationException>(
            () => adapter.InvokeAsync(descriptor, new Dictionary<string, object?>(StringComparer.Ordinal)));

        Assert.Equal("gateway/method-unavailable", failure.Code);
    }
}
