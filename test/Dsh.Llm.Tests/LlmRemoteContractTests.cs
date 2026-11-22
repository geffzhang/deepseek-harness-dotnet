namespace Dsh.Llm.Tests;

using Dsh.Rpc;
using Dsh.Tools;

/// <summary>
/// <see cref="LlmRuntime"/> 的远端方法契约判据：**标注、描述符、守卫三者的第一次联调**。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组判据的意义不在"LlmRuntime 有三个远端方法"，而在"这条链能钉住脱节"。</b>
/// 差异账 <c>C081</c> 记着这三个方法"少的只是暴露给远端那层包装"；<c>N030</c> 记着
/// "手写 descriptor 必然与实现脱节"。这组判据就是把两件事接起来：
/// 一旦有人给 <c>DiscoverModelsAsync</c> 加了个参数却忘了改契约，这里会红。
/// </para>
/// <para>
/// <b>⚠️ 它仍然不是载具判据。</b> 载具未落（<c>C081</c> 仍是 <c>accepted</c>），
/// 所以这里判的是"契约与实现一致"，不是"远端能调到"。后者的前置条件是真载具。
/// </para>
/// </remarks>
public sealed class LlmRemoteContractTests
{
    [Fact]
    public void DeclaresExactlyTheThreeUpstreamRemoteMethods()
    {
        var endpoints = LlmRuntime.RemoteMethods.Descriptors
            .Select(RemoteMethodCatalog.EndpointOf)
            .ToArray();

        // 上游 `@Remote` 三个方法：listProviders / listConfigurableProviders / discoverModels。
        Assert.Equal(
            ["llm/listProviders", "llm/listConfigurableProviders", "llm/discoverModels"],
            endpoints);
    }

    [Fact]
    public void ExportsDiscoverModelsUnderTheUpstreamEndpointName()
    {
        // ⚠️ 实现名是 DiscoverModelsAsync，线上名必须是 discoverModels——
        // 否则渲染进程按上游的名字找不到它。
        var descriptor = LlmRuntime.RemoteMethods.Find("llm", "discoverModels");

        Assert.NotNull(descriptor);
        // 实现名是 PascalCase（C# 规范），线上名是 camelCase（沿用上游）。
        Assert.Equal("DiscoverModelsAsync", descriptor.Method);
        Assert.Equal("discoverModels", descriptor.WireMethod);
    }

    [Fact]
    public void EveryDescriptorMatchesTheRealMethodSignature()
    {
        // 这是守卫的判决点：一旦方法签名变了而契约没跟着改，这里会红。
        var problems = RemoteDescriptorGuard.CheckType(typeof(LlmRuntime), LlmRuntime.RemoteMethods.Descriptors);

        Assert.Empty(problems);
    }

    [Fact]
    public void EveryMarkedMethodHasADescriptor()
    {
        // 反向：标了 [RemoteMethod] 却没有契约的方法，线上不可达而开发者以为可达。
        var marked = typeof(LlmRuntime)
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(method => method.GetCustomAttributes(typeof(RemoteMethodAttribute), inherit: true).Length > 0)
            .Select(method => method.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            ["DiscoverModelsAsync", "ListConfigurableProviders", "ListProviders"],
            marked);
    }

    [Fact]
    public void DeclaresCancellationWithoutPuttingItOnTheWire()
    {
        // 上游 `remoteDiscoverModels(settingsNs, request, signal)`：signal 占末尾参数位，
        // 但**不进线上 args**——线上只有两个业务字段。
        var descriptor = LlmRuntime.RemoteMethods.Find("llm", "discoverModels");

        Assert.NotNull(descriptor);
        Assert.True(descriptor.HasCancellationParameter);
        Assert.Equal(["settingsNs", "request"], descriptor.Parameters.Select(parameter => parameter.WireName));
    }

    [Fact]
    public void RejectsTwoDescriptorsOnTheSameEndpoint()
    {
        // 端点重复是不可复现行为的来源：调用方拿到哪一个取决于字典插入顺序。
        var duplicate = new RemoteMethodDescriptor
        {
            Service = "llm",
            Method = "listProviders",
            Parameters = [],
        };

        var error = Assert.Throws<ArgumentException>(
            () => new RemoteMethodCatalog([.. LlmRuntime.RemoteMethods.Descriptors, duplicate]));

        Assert.Contains("duplicate Remote endpoint 'llm/listProviders'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FallsBackToTheServiceKeyWhenNoNamespaceIsDeclared()
    {
        // 上游 `namespace: options.namespace ?? serviceKey`——本仓只在 EndpointOf 里回落一次。
        var descriptor = new RemoteMethodDescriptor { Service = "llm", Method = "x", Parameters = [] };

        Assert.Equal("llm/x", RemoteMethodCatalog.EndpointOf(descriptor));

        var explicitNamespace = descriptor with { Namespace = "other" };
        Assert.Equal("other/x", RemoteMethodCatalog.EndpointOf(explicitNamespace));
    }
}
