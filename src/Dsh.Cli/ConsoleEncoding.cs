namespace Dsh.Cli;

using System.Text;

/// <summary>
/// <c>T003</c>：进程启动即把控制台输入／输出固定为**无 BOM 的 UTF-8**，
/// 且全仓只有这一处设置。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Encoding.UTF8"/> 会带 3 字节 UTF-8 BOM；对 stream-json／NDJSON 这类
/// 行协议来说，第一帧前面多出 EF BB BF 就等于把帧头弄脏。所以这里用
/// <see cref="UTF8Encoding(bool)"/> 显式关掉前导，而不是"看起来差不多"的默认实例。
/// </para>
/// <para>
/// ⚠️ <see cref="Apply"/> 在输出被重定向时直接返回：测试／CI 会捕获 stdout，
/// 一个库的启动路径不该反过来改写调用方进程的全局 Console 编码。
/// 这不是吞异常，是宿主边界；真正跑在终端上时才设置。
/// </para>
/// <para>
/// ⚠️ 设置点唯一性由 <c>ConsoleEncodingTests</c> 的全仓源码扫描锁定，
/// 启动接线由「<c>RunProfileAsync</c> 里恰好调用一次」那一格锁定。
/// </para>
/// </remarks>
public static class ConsoleEncoding
{
    /// <summary>无 BOM 的 UTF-8 实例（每次新造，避免共享可变编码实例）。</summary>
    public static UTF8Encoding CreateEncoding() =>
        new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>把控制台输入／输出编码固定下来；输出重定向时不动宿主全局状态。</summary>
    public static void Apply()
    {
        if (Console.IsOutputRedirected)
        {
            return;
        }

        Console.OutputEncoding = CreateEncoding();
        Console.InputEncoding = CreateEncoding();
    }
}
