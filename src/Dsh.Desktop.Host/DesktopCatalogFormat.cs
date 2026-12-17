namespace Dsh.Desktop.Host;

using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;
using Dsh.Session.Persistence.Jsonl;

/// <summary>
/// 桌面装配用的真实格式目录适配器（P3b）。
/// </summary>
/// <remarks>
/// **不是测试替身。** 它读的是当前真实目录（<see cref="SessionFormatCatalogAssembly.Catalog"/>）：
/// 格式版本、header 编码、事件编码都必须与核心自己的写入方一致，
/// 否则"日志写成功了、重开读不回来"会在几个月后才显形。
/// <para>
/// §1076 起实现收进 <see cref="CatalogGenerationFormat"/>（JSONL 后端工程）作为唯一真源，
/// 桌面与 ACP 最小链共用同一份；本类型保留为桌面装配面的名字并原样转发。
/// </para>
/// </remarks>
public sealed class DesktopCatalogFormat : IJsonlGenerationFormatAdapter
{
    private readonly CatalogGenerationFormat _inner = new();

    /// <inheritdoc />
    public int CurrentVersion => _inner.CurrentVersion;

    /// <inheritdoc />
    public ISessionFormatRestore CreateRestore(SessionJsonValue header) => _inner.CreateRestore(header);

    /// <inheritdoc />
    public SessionJsonValue EncodeHeader(SessionFormatHeader header, long inheritedEventCount) =>
        _inner.EncodeHeader(header, inheritedEventCount);

    /// <inheritdoc />
    public SessionJsonValue EncodeEvent(SessionFormatEvent @event) => _inner.EncodeEvent(@event);
}
