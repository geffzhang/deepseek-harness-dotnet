namespace Dsh.Tools;

/// <summary>
/// 一次受管进程的落盘绑定（上游 <c>output.ts</c> 的 <c>ManagedProcessBinding</c>）。
/// </summary>
/// <param name="SpillDir">接收落盘文件的目录。</param>
/// <param name="OnSpillFailure">落盘打开或写入失败时的上报者。</param>
public sealed record ManagedProcessBinding(
    string SpillDir,
    Action<Exception, string> OnSpillFailure);

/// <summary>
/// 落盘输入在启动前的显式解析（上游 <c>output.ts</c> 的 <c>prepareManagedProcessBinding</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 两个默认值都只在<strong>调用方没给</strong>时才生效。</b> 缺省目录走
/// <see cref="PrivateSpillDirectory"/>（懒建）；缺省上报者走 stderr 那一行
/// （<see cref="SpillFailureMessages.StderrLine"/>）——裸调用方没有 plugin logger，但失败仍必须
/// 到达进程诊断。这与 §498 落的两条文案直接对接。
/// </para>
/// <para>
/// <b>⚠️ 这是「解析」不是「判断」。</b> 上游把它单列成一个函数，就是为了让「用哪个目录」在
/// 启动之前就有答案——而不是等第一次溢出时才现算，那时调用方已经在等输出。
/// </para>
/// </remarks>
public static class ManagedProcessBindingPreparation
{
    /// <summary>
    /// 解析落盘输入。
    /// </summary>
    /// <param name="spillDirectory">调用方给的目录；<see langword="null"/> 表示用私有的。</param>
    /// <param name="onSpillFailure">调用方给的上报者；<see langword="null"/> 表示写一行 stderr。</param>
    /// <param name="privateDirectory">私有目录的懒建器；<paramref name="spillDirectory"/> 非空时不碰它。</param>
    /// <param name="writeStderr">stderr 行的出口（缺省上报者用）。</param>
    /// <returns>解析后的绑定。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="privateDirectory"/> 或 <paramref name="writeStderr"/> 为 <see langword="null"/>。</exception>
    public static ManagedProcessBinding Prepare(
        string? spillDirectory,
        Action<Exception, string>? onSpillFailure,
        PrivateSpillDirectory privateDirectory,
        Action<string> writeStderr)
    {
        ArgumentNullException.ThrowIfNull(privateDirectory);
        ArgumentNullException.ThrowIfNull(writeStderr);

        var directory = spillDirectory ?? privateDirectory.Ensure();
        var reporter = onSpillFailure ?? ((error, label) =>
            writeStderr(SpillFailureMessages.StderrLine(label, error.ToString())));

        return new ManagedProcessBinding(directory, reporter);
    }
}
