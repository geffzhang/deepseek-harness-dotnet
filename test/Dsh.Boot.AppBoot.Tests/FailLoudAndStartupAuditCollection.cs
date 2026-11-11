namespace Dsh.Boot.AppBoot.Tests;

/// <summary>
/// <see cref="FailLoud"/> 与 <see cref="StartupAudit"/> 共用的串行集合。
/// </summary>
/// <remarks>
/// <b>不是为了让测试变慢，是因为那张影子表是进程级的。</b>
/// <c>AssembledActivationRejections</c> 与上游的模块级 <c>Map</c> 一样是全局单例，
/// <c>StartupAudit.AuditAsync</c> 每跑一次就开一段窗口；如果它和
/// <c>FailLoudTests</c> 并行，后者的 <c>onRejection</c> 会随机落到别人的窗口里，
/// 症状是"某些判据偶发红、落点随机"。同一 collection 内 xunit 串行调度，
/// 三段窗口互不重叠；其它 collection 既不装 FailLoud 也不跑审计，不受影响
/// （所以**不**用 <c>DisableParallelization</c> 把整个工程拖成串行）。
/// ⚠️ 这条是 §366 的 M4 首轮 flaky 实测逼出来的，不是事先设计。
/// </remarks>
[CollectionDefinition("FailLoudAndStartupAudit")]
public sealed class FailLoudAndStartupAuditCollection;
