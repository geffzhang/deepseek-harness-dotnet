namespace Dsh.Loader.Tests;

using Dsh.Cordis;

/// <summary>一个把写回次数与快照都记下来的测试树。</summary>
/// <remarks>
/// 上游的持久化是抽象方法，CLI 与测试各给一个实现。这里记"写了什么"而不是"写了几次"，
/// 因为更要紧的追问是：<b>用户改的东西有没有真的进到要写出去的那份里</b>。
/// </remarks>
internal sealed class TestTree : EntryTree
{
    public TestTree(Context ctx, IPluginSource plugins)
        : base(ctx, plugins)
    {
    }

    /// <summary>写回次数。</summary>
    public int WriteCount { get; private set; }

    /// <summary>每次写回时根组的声明快照（形如 <c>a:alpha | b:beta</c>）。</summary>
    public List<string> Snapshots { get; } = [];

    /// <inheritdoc />
    public override void Write()
    {
        WriteCount++;
        Snapshots.Add(string.Join(
            " | ",
            Root.Data.Select(options => $"{options.Id}:{options.Name}")));
    }
}

/// <summary>一个只数自己被执行了几次的插件。</summary>
/// <remarks>
/// <b>"执行了几次"是判断有没有重挂的唯一可靠观测点。</b> fiber 的 <c>Uid</c> 在重载前后
/// 不一定变、<c>State</c> 也可能一直是 Active，唯有"插件体又跑了一遍"才是重载的确凿证据。
/// </remarks>
internal sealed class CountingPlugin
{
    /// <summary>被执行的次数。</summary>
    public int Loads { get; private set; }

    /// <summary>每次执行时拿到的配置。</summary>
    public List<object?> Configs { get; } = [];

    /// <summary>最后一次执行时拿到的配置。</summary>
    public object? LastConfig => Configs.Count == 0 ? null : Configs[^1];

    /// <summary>可直接当插件入口用。</summary>
    /// <param name="ctx">上下文。</param>
    /// <param name="config">配置。</param>
    /// <returns>空 effect。</returns>
    public Effect Callback(Context ctx, object? config)
    {
        Loads++;
        Configs.Add(config);
        return Effect.None.Instance;
    }
}

/// <summary>造测试树的便捷方法。</summary>
internal static class TestSetup
{
    /// <summary>建一棵树，插件表由调用方填。</summary>
    /// <param name="root">根上下文。</param>
    /// <param name="plugins">插件表。</param>
    /// <returns>树。</returns>
    public static TestTree Tree(Context root, PluginTable plugins) => new(root, plugins);

    /// <summary>建一个独立的根上下文。</summary>
    /// <returns>根上下文。</returns>
    public static Context Root() => new();
}
