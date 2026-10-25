namespace Dsh.TestSupport.Normalization;

/// <summary>归一化产出的全部稳定记号。</summary>
/// <remarks>
/// 上游把它们写成模块私有常量。这里公开，理由是测试要拿它做断言锚点——
/// 断言 <c>"{{cwd}}"</c> 这种字面量散落在测试里，改一处漏三处。
/// </remarks>
public static class NormalizationTokens
{
    /// <summary>会话 id。</summary>
    public const string SessionId = "{{sessionId}}";

    /// <summary>消息 id。</summary>
    public const string MessageId = "{{messageId}}";

    /// <summary>token 用量读数。</summary>
    public const string UsedTokens = "{{usedTokens}}";

    /// <summary>运行工作目录。</summary>
    public const string Cwd = "{{cwd}}";

    /// <summary>系统提示正文。</summary>
    public const string System = "{{system}}";

    /// <summary>工具 schema 体量。</summary>
    public const string Tools = "{{tools}}";

    /// <summary>事件时间戳。</summary>
    public const string EventTime = "{{eventTime}}";

    /// <summary>事件读出被省略的字节数。</summary>
    public const string EventOmittedBytes = "{{eventOmittedBytes}}";

    /// <summary>迁移前原始会话格式代次。</summary>
    public const string SourceSessionFormatVersion = "{{sourceSessionFormatVersion}}";

    /// <summary>spill 文件定位记号的前缀，完整形态为 <c>{{spillLocator:&lt;name&gt;}}</c>。</summary>
    public const string SpillLocatorPrefix = "{{spillLocator:";

    /// <summary>构造 spill 定位记号。</summary>
    /// <param name="name">spill 文件名。</param>
    /// <returns>完整记号。</returns>
    public static string SpillLocator(string name) => SpillLocatorPrefix + name + "}}";
}
