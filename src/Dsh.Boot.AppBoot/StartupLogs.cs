namespace Dsh.Boot.AppBoot;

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
    DateTimeOffset Timestamp);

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
    IReadOnlyList<StartupLogRecord> Messages);
