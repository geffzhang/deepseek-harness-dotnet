namespace Dsh.Session.Persistence.Jsonl;

using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;

/// <summary>
/// 当前真实格式目录的适配器（运行时装配用）：读的是
/// <see cref="SessionFormatCatalogAssembly.Catalog"/>，让写入方与读取方用同一份当前格式编解码。
/// </summary>
/// <remarks>
/// <para>
/// <b>不是测试替身。</b> 它与各测试工程里那份只供夹具用的 <c>CatalogFormat</c> 同形，
/// 但这是产品路径上的那一份：格式版本、header 编码、事件编码都必须与核心自己的写入方一致，
/// 否则"日志写成功了、重开读不回来"会在几个月后才显形。
/// </para>
/// <para>
/// <b>§1076 起收在 JSONL 后端工程里，成为唯一实现。</b> 此前只有
/// <c>Dsh.Desktop.Host</c> 的 <c>DesktopCatalogFormat</c> 有这份实现；ACP 最小链要装真后端时
/// 若另抄一份，两处各写一遍"当前格式怎么编解码"，迟早有一处落后——于是把实现收进
/// <c>Dsh.Session.Persistence.Jsonl</c>（本工程本来就引 <c>Dsh.Session.Format.Catalog</c>），
/// 桌面与 ACP 都指向这一个类型。
/// </para>
/// </remarks>
public sealed class CatalogGenerationFormat : IJsonlGenerationFormatAdapter
{
    /// <inheritdoc />
    public int CurrentVersion { get; } = (int)SessionFormatCatalogAssembly.Catalog.CurrentVersion;

    /// <inheritdoc />
    public ISessionFormatRestore CreateRestore(SessionJsonValue header) =>
        ChildrenCatalog.Create([]).CreateRestore(
            header,
            new SessionFormatRestoreOptions(
                SessionFormatRecovery.Recoverable,
                SessionFormatValidation.Transformed));

    /// <inheritdoc />
    public SessionJsonValue EncodeHeader(SessionFormatHeader header, long inheritedEventCount) =>
        SessionFormatCatalogAssembly.Catalog.EncodeCurrentHeader(header, inheritedEventCount);

    /// <inheritdoc />
    public SessionJsonValue EncodeEvent(SessionFormatEvent @event) =>
        SessionFormatCatalogAssembly.Catalog.EncodeCurrentEvent(@event);
}
