namespace Dsh.Infra.Host;

/// <inheritdoc />
/// <remarks>
/// 真实环境的组合根。它存在的意义只有一个：让 `Dsh.Cli` 在进程入口处装配一次，
/// 其余所有代码只认 <see cref="IEnvironment"/>。
/// </remarks>
public sealed class SystemEnvironment : IEnvironment
{
    /// <summary>共享实例。</summary>
    public static SystemEnvironment Instance { get; } = new();

    /// <inheritdoc />
    public IClock Clock => SystemClock.Instance;

    /// <inheritdoc />
    public IFileSystem Files => PhysicalFileSystem.Instance;

    /// <inheritdoc />
    public IProcessRunner Processes => SystemProcessRunner.Instance;

    /// <inheritdoc />
    public string? GetVariable(string name) => Environment.GetEnvironmentVariable(name);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> GetVariables()
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name && entry.Value is string value)
            {
                result[name] = value;
            }
        }

        return result;
    }
}
