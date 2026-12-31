namespace Dsh.Desktop.Host;

using Dsh.AgentLoop;
using Dsh.Cordis;

/// <summary>
/// 桌面子代理设置控制器：把 preset 编辑、配置写盘与运行中的 provider 热切换接在一起（N037）。
/// </summary>
/// <remarks>
/// <para>
/// <b>配置即真相，热切换不重启宿主。</b> 每次改动先全量校验并原子写盘，再用当前
/// <see cref="Context"/> 卸载旧 provider 注册句柄、按新配置重新注册；
/// 运行中已启动的 provider run 不受影响，新建的 agent 通过
/// <see cref="DesktopSubagent"/> 读取当前选中 preset 的 provider／model 路由。
/// </para>
/// <para>
/// <b>失败回滚：</b> 若重新注册失败，恢复改盘前的配置文件字节并把改动前的 provider 重新挂回，
/// 不让运行时停在半切换状态；原始异常照常抛出给 UI 显示。
/// </para>
/// </remarks>
public sealed class DesktopSubagentSettingsController : IDesktopSubagentSettingsCard
{
    /// <summary>挂进宿主上下文的服务名。</summary>
    public const string ServiceName = "desktop-subagent-settings";

    private readonly Context _ctx;
    private readonly string _configPath;
    private readonly object _gate = new();
    private IEffectHandle? _installed;
    private byte[]? _lastAppliedBytes;
    private DesktopSubagentCard? _card;

    /// <summary>按当前宿主上下文与配置文件建立控制器。</summary>
    /// <param name="ctx">宿主上下文。</param>
    /// <param name="configPath">桌面配置文件路径。</param>
    /// <param name="initialHandle">宿主启动时已安装的 provider 注册句柄（若已由 <c>DesktopHost</c> 安装）。</param>
    public DesktopSubagentSettingsController(
        Context ctx,
        string configPath,
        IEffectHandle? initialHandle = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentException.ThrowIfNullOrEmpty(configPath);
        _ctx = ctx;
        _configPath = configPath;
        _installed = initialHandle;
        _lastAppliedBytes = File.Exists(configPath) ? File.ReadAllBytes(configPath) : null;
    }

    /// <summary>控制器读写的桌面配置文件路径。</summary>
    public string ConfigPath => _configPath;

    /// <summary>分段 limits／model-selection 组合卡片（按控制器缓存）。</summary>
    public DesktopSubagentCard Card => _card ??= new DesktopSubagentCard(_configPath);

    /// <summary>读取当前 preset 文档。</summary>
    public DesktopSubagentPresetDocument Snapshot() => DesktopSubagentPresetSettings.Read(_configPath);

    /// <summary>当前已注册的外部 provider 名称（按字典序）。</summary>
    public IReadOnlyList<string> ProviderNames() =>
        _ctx.Get<SubagentRuntime>(SubagentRuntime.ServiceName)?.ProviderNames
        ?? DesktopSubagentProviderSettings.Read(_configPath).Select(item => item.ProviderName).ToArray();

    /// <summary>按配置重新装配运行中的外部 provider（热切换）。</summary>
    public void Apply()
    {
        lock (_gate)
        {
            var rollbackBytes = _lastAppliedBytes;
            var previous = _installed;
            try
            {
                // 在卸载旧句柄前完成全量解析与校验，避免读到半截配置就动运行时。
                _ = DesktopSubagentProviderSettings.Read(_configPath);
                _ = DesktopSubagentPresetSettings.Read(_configPath);
                previous?.Dispose();
                _installed = null;
                _installed = DesktopSubagentProviderSettings.Install(_ctx, _configPath);
                _lastAppliedBytes = File.Exists(_configPath) ? File.ReadAllBytes(_configPath) : null;
                _card?.Models.RefreshCatalog();
            }
            catch
            {
                Restore(rollbackBytes);
                _installed?.Dispose();
                _installed = null;
                if (previous is not null)
                {
                    try
                    {
                        _installed = DesktopSubagentProviderSettings.Install(_ctx, _configPath);
                    }
                    catch
                    {
                        // 不掩盖触发回滚的原始异常。
                    }
                }
                throw;
            }
        }
    }

    /// <inheritdoc />
    public void SavePreset(SubagentPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        Commit(Snapshot().Upsert(preset));
    }

    /// <inheritdoc />
    public void DeletePreset(string id) => Commit(Snapshot().Delete(id));

    /// <inheritdoc />
    public void SelectPreset(string id) => Commit(Snapshot().Select(id));

    private void Commit(DesktopSubagentPresetDocument document)
    {
        lock (_gate)
        {
            var configured = DesktopSubagentProviderSettings.Read(_configPath)
                .Select(item => item.ProviderName).ToArray();
            DesktopSubagentPresetSettings.Write(_configPath, document, configured);
            Apply();
        }
    }

    private void Restore(byte[]? bytes)
    {
        if (bytes is null)
        {
            if (File.Exists(_configPath)) File.Delete(_configPath);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_configPath))!);
        File.WriteAllBytes(_configPath, bytes);
    }
}
