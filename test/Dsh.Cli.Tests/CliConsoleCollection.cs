namespace Dsh.Cli.Tests;

/// <summary>
/// 这些类都会临时改写 `CmdlineInternals.Out/Error` 这对进程级静态量。
/// xUnit 默认按类并行，两个类同时换流时判据会互相踩（症状是断言看到空串）。
/// </summary>
[CollectionDefinition("CliConsole", DisableParallelization = true)]
public sealed class CliConsoleCollection;
