namespace Dsh.Infra;

/// <summary>
/// 进程外部世界的总入口：时钟、文件、子进程、环境变量。
/// </summary>
/// <remarks>
/// <para>
/// 这个接口只有一个成员之外的用途：<b>让"测试不碰真实环境"成为结构上的事实</b>，
/// 而不是一句纪律。凡是要读时间、读盘、起进程的代码，都必须从 <see cref="IEnvironment"/>
/// 拿到能力；拿不到就只能显式传参。
/// </para>
/// <para>
/// 不提供"默认实例"或静态单例。一个静态默认值会让"忘了注入"变成"悄悄用了真实环境"，
/// 而那正是这个抽象要防的事。
/// </para>
/// </remarks>
public interface IEnvironment
{
    /// <summary>时间来源。</summary>
    IClock Clock { get; }

    /// <summary>文件系统。</summary>
    IFileSystem Files { get; }

    /// <summary>子进程执行器。</summary>
    IProcessRunner Processes { get; }

    /// <summary>读取一个环境变量。</summary>
    /// <param name="name">变量名。</param>
    /// <returns>变量值；未定义时返回 <see langword="null"/>。</returns>
    string? GetVariable(string name);

    /// <summary>全部环境变量快照。</summary>
    /// <returns>名字 → 值（按名字序数升序，便于稳定比较）。</returns>
    IReadOnlyDictionary<string, string> GetVariables();
}
