namespace Dsh.Boot.AppBoot;

using System.Globalization;

/// <summary>
/// 启动期间收集到的一条告警或错误（上游 <c>StartupLogRecord</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它存在的理由是"拆树之后还要留着"。</b> 启动失败时启动器会先把半成品上下文拆掉，
/// 而插件的清理动作里还会写告警（异步清理尤其如此）——那些话在终端上没人看得见，
/// 只能落在这份记录里，随 <see cref="StartupError.Startup"/> 交给诊断报告。
/// </para>
/// <para>
/// <b><see cref="Type"/> 是字符串而不是日志级别枚举。</b> 上游的 <c>type</c> 就是
/// <c>'warn'</c>/<c>'error'</c> 两个字面量；本仓这一层（<c>Dsh.Boot.AppBoot</c>）
/// 不引用 Cordis，所以拿不到 <c>LogLevel</c>，也不该为了这个枚举把依赖方向翻过来。
/// 收集器负责把级别翻成这两个词。
/// </para>
/// <para>
/// <b><see cref="Args"/> 与上游的 <c>args</c> 同形，但来源窄一格。</b> 上游记的是
/// logger 收到的<b>原始参数数组</b>（可能是任意值）；本仓的日志条目只有
/// "一句话 ＋ 可空异常"，于是收集器给出 <c>[message]</c> 或 <c>[exception]</c> 两种形状——
/// 后者对应上游的 <c>logger.error(error)</c>，它的 <c>args</c> 里本来就只有那个异常。
/// 于是"从 <c>Args</c> 里找那个 Error"这条判据在两种语言里读法一致。
/// </para>
/// <para>
/// <b>上游还有一个 <c>name</c>（logger 实例名），本仓没有。</b> 本仓的日志服务是上下文上的
/// 单一实例，没有"这个 logger 叫什么"这个概念；凭空造一个常量名字会让诊断里多一句
/// 谁也没设定过的话。这一处差异登记在 <c>C213</c>。
/// </para>
/// <para>
/// <b><see cref="Timestamp"/> 是"收集器收到的时刻"。</b> 上游的 <c>ts</c> 由 logger 在产生
/// 记录时打，本仓的日志条目不带时间——两个时钟在同一个进程里相差微秒级，
/// 而它唯一的读者是随后的诊断报告（<c>startup-diagnostics</c>），那里还会另打一个报告时刻。
/// </para>
/// </remarks>
/// <param name="Type">级别词：<c>warn</c> 或 <c>error</c>。</param>
/// <param name="Args">记录的内容：一句话，或者那个异常。</param>
/// <param name="Timestamp">收集器收到它的时刻（UTC）。</param>
public sealed record StartupLogRecord(
    string Type,
    IReadOnlyList<object?> Args,
    DateTimeOffset Timestamp) : IDiagnosticObject
{
    /// <summary>
    /// 诊断里的样子：<c>ts</c> / <c>type</c> / <c>args</c>（上游还多一个 <c>name</c>，本仓没有，<c>C213</c>）。
    /// </summary>
    /// <remarks>
    /// <b><c>ts</c> 写 ISO 字符串而不是毫秒数。</b> 上游那个字段是 logger 自己打的数字时间戳；
    /// 本仓的载体是 <see cref="DateTimeOffset"/>，写成 ISO 才不失真（毫秒会丢掉偏移量）。
    /// </remarks>
    IEnumerable<KeyValuePair<string, object?>> IDiagnosticObject.DiagnosticObject
    {
        get
        {
            yield return new("ts", Timestamp.ToString("O", CultureInfo.InvariantCulture));
            yield return new("type", Type);
            yield return new("args", Args);
        }
    }
}

/// <summary>
/// 落到 <c>logs/</c> 下的那份报告的顶层（上游 <c>reportStartupFailure</c> 里那句
/// <c>inspect({ timestamp, dshVersion, nodeVersion, platform, arch, profile, error })</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>七个键名与顺序是契约。</b> 它们在上游源码里就是一串字面量（<c>startup-diagnostics.ts</c> 第 45-53 行），
/// 用户拿两份报告对比时读的是这些名字；顺序也照抄，因为人是从上往下读的——
/// 时间、版本、环境，然后才是那个错误。
/// </para>
/// <para>
/// <b><see cref="RuntimeVersion"/> 打出去的键叫 <c>nodeVersion</c>。</b> 那就是上游的键名，
/// 本仓往里放的是运行时版本（<c>.NET 10.0.x</c>）。改键名会让两份报告无法逐行对照，
/// 改属性名会让读代码的人以为这里真有 Node。所以：<b>键照抄，属性名叫本仓的东西</b>（<c>C230</c>）。
/// </para>
/// <para>
/// <b>值从哪来不在这一层。</b> 这一层只管"怎么打印"；<c>home</c>、profile 名、版本号是启动器给的
/// （下一片 <c>reportStartupFailure</c>）。把取值也塞进来，这一层就要认识 <c>DSH_HOME</c>，
/// 而它现在的全部职责是排版。
/// </para>
/// </remarks>
/// <param name="Timestamp">报告时刻（<b>会转成 UTC 再打</b>）。</param>
/// <param name="DshVersion">应用版本。</param>
/// <param name="RuntimeVersion">运行时版本（上游那个位置是 <c>process.version</c>）。</param>
/// <param name="Platform">平台（上游是 <c>process.platform</c>）。</param>
/// <param name="Arch">架构（上游是 <c>process.arch</c>）。</param>
/// <param name="Profile">本次启动选中的 profile 名。</param>
/// <param name="Error">启动审计的失败。</param>
public sealed record StartupReport(
    DateTimeOffset Timestamp,
    string DshVersion,
    string RuntimeVersion,
    string Platform,
    string Arch,
    string Profile,
    Exception Error) : IDiagnosticObject
{
    /// <summary>把一个时刻写成上游 <c>toISOString()</c> 的样子。</summary>
    /// <param name="moment">时刻。</param>
    /// <returns>形如 <c>2026-10-28T12:34:56.789Z</c> 的串。</returns>
    /// <remarks>
    /// <para>
    /// <b>必须先转 UTC。</b> <c>ToString("…Z")</c> 打的是"这个钟面时间"，把 +08:00 的时刻直接写进去
    /// 会得到一句谎话（差八小时，而且看起来完全正常）。上游 <c>toISOString()</c> 也是这样转的。
    /// </para>
    /// <para>
    /// <b>毫秒三位、不带偏移量。</b> 报告的文件名也用这一个串（上游把冒号换成短横），
    /// 所以它在这里只能有一个实现。
    /// </para>
    /// </remarks>
    public static string IsoTimestamp(DateTimeOffset moment) =>
        moment.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>诊断里的样子：七个键，按上游顺序。</summary>
    IEnumerable<KeyValuePair<string, object?>> IDiagnosticObject.DiagnosticObject
    {
        get
        {
            yield return new("timestamp", IsoTimestamp(Timestamp));
            yield return new("dshVersion", DshVersion);
            yield return new("nodeVersion", RuntimeVersion);
            yield return new("platform", Platform);
            yield return new("arch", Arch);
            yield return new("profile", Profile);
            yield return new("error", Error);
        }
    }
}

/// <summary>
/// <see cref="StartupError.Startup"/> 那一页：根配置路径与本次启动攒下的日志。
/// </summary>
/// <remarks>
/// <b>为什么把路径也放在这里，而不是从错误里推。</b> 报错的那句话里有插件名，但<b>没有</b>
/// "是哪份配置把它拉起来的"——一个用户可能有四五个 profile，出错时第一件要回答的就是这件事。
/// 上游同样把它放在这一页，且同样<b>不可枚举</b>。
/// </remarks>
/// <param name="ConfigurationPath">根配置文件的绝对路径。</param>
/// <param name="Messages">按发生顺序收集到的告警与错误。</param>
public sealed record StartupDiagnostic(
    string ConfigurationPath,
    IReadOnlyList<StartupLogRecord> Messages) : IDiagnosticObject
{
    /// <summary>诊断里的样子：<c>configurationPath</c> 与 <c>messages</c>。</summary>
    IEnumerable<KeyValuePair<string, object?>> IDiagnosticObject.DiagnosticObject
    {
        get
        {
            yield return new("configurationPath", ConfigurationPath);
            yield return new("messages", Messages);
        }
    }
}
