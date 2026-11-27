namespace Dsh.Desktop.Host;

using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;
using Dsh.Session.Persistence.Jsonl;

/// <summary>
/// 桌面装配用的真实格式目录适配器（P3b）。
/// </summary>
/// <remarks>
/// **不是测试替身。** 它与 `Dsh.AgentLoop.Tests` 里那份 `CatalogFormat` 同形，
/// 但读的是当前真实目录（`SessionFormatCatalogAssembly.Catalog`）：
/// 格式版本、header 编码、事件编码都必须与核心自己的写入方一致，
/// 否则"日志写成功了、重开读不回来"会在几个月后才显形。
/// </remarks>
public sealed class DesktopCatalogFormat : IJsonlGenerationFormatAdapter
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
