namespace Dsh.Infra;

/// <summary>office-to-pdf 的部分配置输入。</summary>
public sealed record OfficeToPdfConfigInput
{
    public long? MaxConcurrentConversions { get; init; }
    public long? MaxQueuedJobs { get; init; }
    public long? MaxReaders { get; init; }
    public long? MaxSourceBytes { get; init; }
    public long? MaxBackgroundConversions { get; init; }
    public long? MaxCachedEntries { get; init; }
    public long? MaxCachedBytes { get; init; }
    public long? MaxSourceEntries { get; init; }
    public long? TimeoutMs { get; init; }
    public long? MaxInputBytes { get; init; }
    public long? MaxOutputBytes { get; init; }
    public long? MaxImageResolution { get; init; }
    public long? MaxArchiveEntries { get; init; }
    public long? MaxUncompressedBytes { get; init; }
    public IReadOnlyList<string>? FontDirectories { get; init; }
    public IReadOnlyList<IReadOnlyList<string>>? FontFallbacks { get; init; }
    public long? MaxFontFiles { get; init; }
    public long? MaxFontFileBytes { get; init; }
    public long? MaxLoadedFontBytes { get; init; }
}

/// <summary>office-to-pdf 的已解析配置。</summary>
public sealed record OfficeToPdfConfig
{
    public required long MaxConcurrentConversions { get; init; }
    public required long MaxQueuedJobs { get; init; }
    public required long MaxReaders { get; init; }
    public required long MaxSourceBytes { get; init; }
    public required long MaxBackgroundConversions { get; init; }
    public required long MaxCachedEntries { get; init; }
    public required long MaxCachedBytes { get; init; }
    public required long MaxSourceEntries { get; init; }
    public required long TimeoutMs { get; init; }
    public required long MaxInputBytes { get; init; }
    public required long MaxOutputBytes { get; init; }
    public required long MaxImageResolution { get; init; }
    public required long MaxArchiveEntries { get; init; }
    public required long MaxUncompressedBytes { get; init; }
    public IReadOnlyList<string>? FontDirectories { get; init; }
    public IReadOnlyList<IReadOnlyList<string>>? FontFallbacks { get; init; }
    public required long MaxFontFiles { get; init; }
    public required long MaxFontFileBytes { get; init; }
    public required long MaxLoadedFontBytes { get; init; }
}

/// <summary>部署默认值与 provider 构造前的配置门禁。</summary>
public static class OfficeToPdfConfigRules
{
    private const long SafeMax = long.MaxValue - 1;

    /// <summary>解析部分配置并校验 provider 前置条件。</summary>
    public static OfficeToPdfConfig Resolve(OfficeToPdfConfigInput? input)
    {
        input ??= new OfficeToPdfConfigInput();
        var config = new OfficeToPdfConfig
        {
            MaxConcurrentConversions = input.MaxConcurrentConversions ?? 2,
            MaxQueuedJobs = input.MaxQueuedJobs ?? 8,
            MaxReaders = input.MaxReaders ?? 32,
            MaxSourceBytes = input.MaxSourceBytes ?? 104_857_600,
            MaxBackgroundConversions = input.MaxBackgroundConversions ?? 1,
            MaxCachedEntries = input.MaxCachedEntries ?? 8,
            MaxCachedBytes = input.MaxCachedBytes ?? 134_217_728,
            MaxSourceEntries = input.MaxSourceEntries ?? 64,
            TimeoutMs = input.TimeoutMs ?? 60_000,
            MaxInputBytes = input.MaxInputBytes ?? 50 * 1024 * 1024,
            MaxOutputBytes = input.MaxOutputBytes ?? 100 * 1024 * 1024,
            MaxImageResolution = input.MaxImageResolution ?? 192,
            MaxArchiveEntries = input.MaxArchiveEntries ?? 10_000,
            MaxUncompressedBytes = input.MaxUncompressedBytes ?? 250 * 1024 * 1024,
            FontDirectories = input.FontDirectories,
            FontFallbacks = input.FontFallbacks,
            MaxFontFiles = input.MaxFontFiles ?? 20_000,
            MaxFontFileBytes = input.MaxFontFileBytes ?? 256L * 1024 * 1024,
            MaxLoadedFontBytes = input.MaxLoadedFontBytes ?? 512L * 1024 * 1024,
        };

        Require(config.MaxConcurrentConversions >= 1, "maxConcurrentConversions must be at least 1");
        Require(config.MaxQueuedJobs >= 1, "maxQueuedJobs must be at least 1");
        Require(config.MaxReaders >= 1, "maxReaders must be at least 1");
        Require(config.MaxBackgroundConversions >= 0, "maxBackgroundConversions must be non-negative");
        Require(config.TimeoutMs is >= 1 and <= int.MaxValue, "timeoutMs must be between 1 and 2147483647");
        Require(config.MaxInputBytes is >= 1 and <= SafeMax, "maxInputBytes is out of range");
        Require(config.MaxOutputBytes is >= 1 and <= SafeMax, "maxOutputBytes is out of range");
        if (config.FontDirectories is not null)
            Require(config.FontDirectories.All(Path.IsPathFullyQualified), "fontDirectories must contain absolute paths");
        if (config.FontFallbacks is not null)
            Require(config.FontFallbacks.All(group => group.Count >= 2 && group.All(name => !string.IsNullOrWhiteSpace(name))),
                "fontFallbacks groups must hold at least two non-blank families");
        Require(config.MaxSourceBytes >= config.MaxInputBytes, "maxSourceBytes must be at least maxInputBytes");
        return config;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new ArgumentException(message);
    }
}
