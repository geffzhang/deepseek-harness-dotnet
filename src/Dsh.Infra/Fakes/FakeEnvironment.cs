namespace Dsh.Infra.Fakes;

/// <summary>
/// 完全脱离真实环境的 <see cref="IEnvironment"/>。
/// </summary>
/// <remarks>
/// <para>
/// 判据⑥要求"假实现能覆盖时钟/文件/进程，测试不碰真实环境"。做到"能覆盖"很容易，
/// 难的是<b>证明真的没碰</b>：只要有一个调用点偷偷用了 <c>DateTimeOffset.UtcNow</c> 或
/// <c>File.Exists</c>，测试照样绿，但它在 CI 上会随机器而变。
/// </para>
/// <para>
/// 本类的做法是把三样能力<b>全部</b>收进来，并且不提供任何静态默认值——
/// 没有"忘了注入就退回真实环境"这条路，所以"忘了注入"表现为编译错误或空引用，
/// 而不是一个只在某些机器上出现的偶发失败。
/// </para>
/// </remarks>
public sealed class FakeEnvironment : IEnvironment
{
    private readonly Dictionary<string, string> _variables = new(StringComparer.Ordinal);

    /// <summary>创建假环境。</summary>
    /// <param name="clock">时钟；为空则新建一个。</param>
    /// <param name="files">文件系统；为空则新建一个。</param>
    /// <param name="processes">进程执行器；为空则新建一个。</param>
    public FakeEnvironment(
        FakeClock? clock = null,
        InMemoryFileSystem? files = null,
        ScriptedProcessRunner? processes = null)
    {
        Clock = clock ?? new FakeClock();
        Files = files ?? new InMemoryFileSystem();
        Processes = processes ?? new ScriptedProcessRunner();
    }

    /// <inheritdoc />
    public FakeClock Clock { get; }

    /// <inheritdoc />
    public InMemoryFileSystem Files { get; }

    /// <inheritdoc />
    public ScriptedProcessRunner Processes { get; }

    /// <inheritdoc cref="IClock" />
    IClock IEnvironment.Clock => Clock;

    /// <inheritdoc cref="IFileSystem" />
    IFileSystem IEnvironment.Files => Files;

    /// <inheritdoc cref="IProcessRunner" />
    IProcessRunner IEnvironment.Processes => Processes;

    /// <summary>设置一个环境变量。</summary>
    /// <param name="name">变量名。</param>
    /// <param name="value">变量值。</param>
    /// <returns>自身，便于链式构造。</returns>
    public FakeEnvironment WithVariable(string name, string value)
    {
        _variables[name] = value;
        return this;
    }

    /// <inheritdoc />
    public string? GetVariable(string name) => _variables.GetValueOrDefault(name);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> GetVariables()
    {
        var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in _variables)
        {
            sorted[name] = value;
        }

        return sorted;
    }
}
