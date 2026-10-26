namespace Dsh.Boot.Cmdline;

/// <summary>应用自己的命令行：由应用声明旗标、动作与帮助文本。</summary>
/// <remarks>
/// <para>
/// <b>这是本仓对上游 <c>commander#Command</c> 参数位置的替代（`C172`）。</b> 上游
/// <c>parseCmdline(ctx, program)</c> 收的是 commander 的 <see cref="object"/>树，并且
/// 直接伸手进去改它（<c>exitOverride()</c>、<c>configureOutput()</c>、读 <c>_actionHandler</c>）。
/// 本仓禁用 commander，所以换成这个三成员接缝——**只保留上游真正依赖的那三条能力**。
/// </para>
/// <para>
/// <b>换成接缝之后，两条判据从"应该"变成"不可能"。</b>
/// <list type="bullet">
/// <item>上游要遍历整棵树调 <c>exitOverride()</c>，因为 commander 只在<b>注册那一刻</b>
/// 把退出与输出配置抄进子命令——只改根，已注册子命令的拒绝会直接写进程流并
/// <c>process.exit</c>。本仓没有"注册时刻"，实现方也无法绕过 <see cref="AppExit"/>：
/// 它唯一的出口是抛 <see cref="AppExitRequestedException"/>，由 <c>Cmdline.Parse</c> 交给服务。</item>
/// <item>上游用 <c>instanceof</c> 的替代品（结构化识别 <c>code</c> 与 <c>exitCode</c>）来判断
/// "这是 commander 在要求退出"，因为树外插件可能自带一份 commander、类身份不同。
/// 本仓这个异常类型在唯一一个程序集里，直接 <c>catch</c> 即可。</item>
/// </list>
/// </para>
/// <para>
/// <b>动作的时机是契约。</b> 解析成功时由 <see cref="Parse"/> 同步跑动作；帮助、版本、语法拒绝
/// **都不跑动作**。动作必须在"发布自己的服务"之前做完校验——因为它在抛
/// <see cref="AppExitRequestedException"/> 之前的语句都已经执行过了。
/// </para>
/// </remarks>
public interface IAppProgram
{
    /// <summary>程序名（只用在报错文案里）。</summary>
    string Name { get; }

    /// <summary>命令树里是否有任何一个命令声明了动作。</summary>
    /// <remarks>
    /// <b>这是一个前置条件，不是可选项。</b> 忘了声明动作的程序会"解析成功但什么都不发布"，
    /// 症状是依赖它的行永远停在 pending——那是最难查的一类故障（没有异常、没有日志）。
    /// 上游用结构化的 <c>_actionHandler</c> 读法得到它，本仓由实现方自己回答。
    /// </remarks>
    bool HasAction { get; }

    /// <summary>解析参数；成功时同步跑动作。</summary>
    /// <param name="args">内层参数快照。</param>
    /// <exception cref="AppExitRequestedException">
    /// 帮助、版本、语法拒绝、或动作自己的用法错误——总之"该把文本打完然后退出"。
    /// 文本必须<b>已经写完</b>（写到 <see cref="CmdlineInternals.Out"/> / <see cref="CmdlineInternals.Error"/>）。
    /// </exception>
    /// <remarks>
    /// 其它任何异常都表示"真的坏了"，会被 <see cref="Parse"/> 原样抛出去——
    /// 把应用自己的崩溃改写成"退出码 1"会让它看起来像一次用法错误。
    /// </remarks>
    void Parse(IReadOnlyList<string> args);
}

/// <summary>这个应用要求进程以某个码退出（帮助、版本、用法错误都走这条路）。</summary>
/// <remarks>
/// <b>不是"异常"意义上的错误，是控制流。</b> 上游对应 commander 的 <c>CommanderError</c>：
/// 一次 <c>--help</c> 在 JS 里是 throw，因为 commander 用异常做提前返回。
/// 本仓沿用它，是为了让"帮助打印完就结束"与"应用真的抛了"在同一层能被分开——
/// 前者交给 <see cref="AppExit"/>，后者继续往上抛。
/// </remarks>
public sealed class AppExitRequestedException : Exception
{
    /// <summary>创建异常。</summary>
    /// <param name="code">请求的退出码。</param>
    public AppExitRequestedException(int code)
        : base($"the app command line requested exit {code}")
    {
        Code = code;
    }

    /// <summary>请求的退出码。</summary>
    public int Code { get; }
}
