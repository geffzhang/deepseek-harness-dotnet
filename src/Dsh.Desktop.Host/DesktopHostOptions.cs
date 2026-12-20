namespace Dsh.Desktop.Host;

using Dsh.Ai;
using Dsh.Attachment.Local;
using Dsh.RemoteAccess;

/// <summary>一个可注入的模型路由（`C399` / P2.2）。</summary>
/// <param name="Provider">提供方名（与 <c>AgentOptions.Provider</c> 对得上才行）。</param>
/// <param name="Adapter">真正流式吐字的适配器。</param>
/// <remarks>
/// <b>注册进 <c>LlmRuntime</c>，不直接塞给代理。</b> 上游的调用链走
/// <c>llm/stream</c> 瀑布；只 Put 一个假的 <c>ILlmCallSource</c> 会绕过那条瀑布，
/// 于是判据看起来过了，而真实的重试／投影／事件路径根本没跑。
/// </remarks>
public sealed record DesktopLlmAdapter(string Provider, LlmAdapter Adapter);

/// <summary>桌面装配的可注入部分（`C399` / P2.2）。</summary>
/// <remarks>
/// <para>
/// <b>只有模型适配器这一格是缝。</b> 文件系统、工具、会话这些都不给替换点——
/// 桌面与 headless 跑的是同一条装配，差别只应该落在"模型从哪来"。
/// 每多开一格缝，就多一种"测试装的和真机装的不是同一套"的可能。
/// </para>
/// <para>
/// 缺省是空表：桌面可以在**还没配任何提供方**时启动（窗口显示工具与工作区），
/// 只是此刻发一句会失败。把"没配模型"做成启动失败会让用户连界面都看不到。
/// </para>
/// </remarks>
public sealed record DesktopHostOptions
{
    /// <summary>Host admission policy for remote peers. Guests are denied unless a policy grants the action.</summary>
    public RemoteAccessDecider RemoteAccess { get; init; } = new();

    /// <summary>模型适配器表。</summary>
    public IReadOnlyList<DesktopLlmAdapter> LlmAdapters { get; init; } = [];

    /// <summary>
    /// 会话日志的落盘根目录；<see langword="null"/> 表示这一版不落盘（内存会话）。
    /// </summary>
    /// <remarks>
    /// 落盘根**不是工作区**：日志是应用的私有数据，不该混进用户的项目文件里。
    /// </remarks>
    public string? PersistenceRoot { get; init; }

    /// <summary>
    /// §1093：本地附件存储配置（上游 base bundle 的 <c>attachment-local</c> 一行）；
    /// <see langword="null"/> 时走默认（<c>DSH_HOME/attachments/v1</c>）。
    /// </summary>
    public AttachmentLocalConfig? Attachments { get; init; }
}
