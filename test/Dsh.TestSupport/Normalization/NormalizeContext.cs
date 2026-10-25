namespace Dsh.TestSupport.Normalization;

/// <summary>归一化上下文：本次运行需要识别的易变值。</summary>
/// <remarks>
/// 与上游 <c>NormalizeContext</c> 一一对应。注意 <see cref="SessionIds"/> 是**列表**：
/// 一次运行里主会话与子会话可能发出不同的 id，全部要换成同一个 token。
/// </remarks>
public sealed class NormalizeContext
{
    /// <summary>本次运行发出的会话 id，一律替换为 <c>{{sessionId}}</c>。</summary>
    public required IReadOnlyList<string> SessionIds { get; init; }

    /// <summary>本次运行使用的工作目录，替换为 <c>{{cwd}}</c>。</summary>
    public required string Cwd { get; init; }

    /// <summary>
    /// 同一个 cwd 的其它文件系统拼写（例如 Windows 的短路径与长路径）。
    /// </summary>
    /// <remarks>
    /// 必须一起给：文件系统 API 可能用其中任意一种拼写回报同一个目录，
    /// 只替换 <see cref="Cwd"/> 会漏。替换按**长度降序**进行，避免短别名先吃掉长别名的一部分。
    /// </remarks>
    public IReadOnlyList<string> CwdAliases { get; init; } = [];

    /// <summary>创建一个只有 cwd 的上下文（用于夹具 cwd 记号化）。</summary>
    /// <param name="cwd">工作目录。</param>
    /// <returns>上下文。</returns>
    public static NormalizeContext ForCwd(string cwd)
    {
        ArgumentNullException.ThrowIfNull(cwd);
        return new NormalizeContext { SessionIds = [], Cwd = cwd };
    }
}

/// <summary>cwd 被记号化之后，cwd 之下的路径分隔符如何表示。</summary>
public enum CwdPathMode
{
    /// <summary>一律 <c>/</c>。共享 golden 用这个（默认）。</summary>
    Canonical,

    /// <summary>保留采集时的分隔符。平台专属 golden 用这个。</summary>
    Native,
}

/// <summary>身份脱敏模式。</summary>
public enum IdentityMode
{
    /// <summary>旧行为：把 <c>messageId</c> 与**任何**形如 UUID 的字符串都换成 <c>{{sessionId}}</c> / <c>{{messageId}}</c>。</summary>
    Legacy,

    /// <summary>保留已经脱敏过的类型化 token，以及散文中出现的 UUID。</summary>
    Preserve,
}

/// <summary>stdout 与会话日志归一化共用的可选开关。</summary>
public sealed class NormalizeOptions
{
    /// <summary>cwd 之下路径分隔符的表示方式；默认 <see cref="CwdPathMode.Canonical"/>。</summary>
    public CwdPathMode CwdPathMode { get; init; } = CwdPathMode.Canonical;

    /// <summary>身份脱敏模式；默认 <see cref="IdentityMode.Legacy"/>。</summary>
    public IdentityMode IdentityMode { get; init; } = IdentityMode.Legacy;

    /// <summary>默认选项（canonical + legacy），与上游不传 options 等价。</summary>
    public static NormalizeOptions Default { get; } = new();
}
