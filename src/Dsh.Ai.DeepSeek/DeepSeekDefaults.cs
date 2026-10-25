namespace Dsh.Ai.DeepSeek;

/// <summary>DeepSeek 路由的共享上界与缺省值（上游 <c>defaults.ts</c>，24 行）。</summary>
/// <remarks>
/// <para>
/// <b>每个常量为什么在这里而不是在它唯一的消费者里：</b> 这些值同时被适配器、
/// 配置面、模型目录与图片投影读取，写两遍就会分叉。本批没有配置面与图片投影，
/// 但它们的取值已经被契约固定（判据④要的是"同一条配置产出同一份请求"），
/// 所以照抄下来。**只为当前消费者服务的那几条**（图片卸载量子、Files API 截止时间）
/// 没有搬：本仓没有消费者，搬过来只会是一串没人读过第二眼的数字。
/// </para>
/// </remarks>
public static class DeepSeekDefaults
{
    /// <summary>一次适配器流读取未完成期间允许的最大空闲时间（默认）。</summary>
    /// <remarks>
    /// 五分钟。取值理由是"比任何一次正常的首字节延迟都长，比任何一个真的挂死的连接短"。
    /// 它管的是**空闲**，不是整条流的时长：一条吐了一小时的流不会被它打断。
    /// </remarks>
    public const int StreamIdleTimeoutMs = 300_000;

    /// <summary>请求与回复合计的上下文容量（默认）。</summary>
    public const int ContextWindow = 1_000_000;

    /// <summary>单次请求的输出 token 上限（默认）。</summary>
    public const int MaxTokens = 256_000;
}
