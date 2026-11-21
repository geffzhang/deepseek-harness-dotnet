namespace Dsh.Tools;

using Dsh.Ai;

/// <summary>
/// <c>ctx.fs</c> 这套词汇里的两个不透明身份（上游 <c>packages/fs/fs/src/types.ts</c> 的
/// <c>FsTargetKey</c>／<c>FsVersion</c>）与带码的文件系统错误（同文件 <c>FsError</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> <c>fs</c> 本体 499 行、13 条判据，其中**前 10 条依赖 <c>Context</c>**
/// （注册 <c>ctx.fs</c>、重复服务抛、dispose 摘服务，以及十余个 provider 原语）⇒ 随
/// <c>FileSystem</c> 服务本体留后。本片只落**后 3 条纯函数档**：两个品牌的运行时身份、
/// <c>FsError</c> 的稳定 code 与 name、形参链 <c>cause</c>。
/// </para>
/// <para>
/// <b>⚠️ 落点：<c>Dsh.Tools</c>。</b> <see cref="FsError"/> 要继承 <see cref="HarnessError"/>，
/// 而后者在 <c>Dsh.Ai</c>；<c>Dsh.Infra</c>／<c>Dsh.AtomicWrite</c> 是**零引用最底层**、不能引
/// （§460／§463 两次撞过这个方向约束）。<c>Dsh.Tools</c> 引用 <c>Dsh.Ai</c>，且 fs 工具族
/// （<c>tool-fs</c>／<c>tool-fs-search</c>）本来就归它管 ⇒ 语义与依赖都合适。
/// </para>
/// <para>
/// <b>⚠️ 判重（§466 落片时）：</b> 全仓 <c>FsTargetKey</c>／<c>FsVersion</c>／<c>FsError</c> 零引用
/// （<c>Dsh.AtomicWrite</c> 的 <c>AtomicFileErrorCode</c> 是**按 errno 分类的另一件事**，
/// 不是这一层）。
/// <para>
/// <b>后续：这三个类型已被同族正常复用</b>——§469 <c>FileSystem.cs</c> 用 <c>FsVersion</c>／
/// <c>FsError</c>／<c>FsTargetKey</c> 作抽象层签名，§472 起的 <c>LocalFs*</c> 族用 <c>FsVocabulary.TargetKey</c>。
/// 上面那条「零引用」是**落片那一刻的快照**，不是「不许别处用」的约束。
/// </para>
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// </para>
/// <list type="number">
/// <item>
/// 上游 <c>FsTargetKey(key: string): FsTargetKey</c> 是**恒等转换 ＋ 编译期品牌**，
/// <b>不做任何校验</b>（注释明写 <c>no validation is performed</c>）。本仓用
/// <c>readonly struct</c> 包一个 string 表达同一件事——判据的观察点是
/// <b>运行时身份</b>（<c>FsTargetKey('k') === 'k'</c>），而 C# 的值相等正好给出它。
/// </item>
/// <item>
/// 上游 <c>readonly code: string</c> ＋ <c>name = new.target.name</c> → 本仓
/// <see cref="HarnessError.Code"/> 与 <see cref="HarnessError.Name"/>（后者取运行时类型名，
/// 与 <c>new.target.name</c> 同义）。<c>FsError</c> 覆盖 <c>Name</c> 为固定字面量，
/// 与上游「子类不覆盖时就是类名」等价。
/// </item>
/// <item>
/// 上游 <c>options.cause</c> → 本仓 <c>innerException</c>（<see cref="Exception.InnerException"/>）。
/// </item>
/// </list>
/// <para>
/// <b>⚠️ 为什么不校验。</b> 上游注释两次强调「消费者**不得**解析这个 key、也不得假定它是本地绝对路径」
/// ——它是后端给的，消费者只接收。加校验会凭空多出一条上游没有的失败路径。
/// </para>
/// </remarks>
public static class FsVocabulary
{
    /// <summary>
    /// 把一个后端原始字符串标成目标键（上游 <c>FsTargetKey</c>）。
    /// </summary>
    /// <param name="key">后端的原始键串（本地后端传的是 realpath）。</param>
    /// <returns>同一个字符串，带上品牌；**不做校验**。</returns>
    /// <remarks>
    /// <b>只供后端使用。</b> 消费者从不自己造键，它从 <c>resolve()</c> 拿到一个。
    /// </remarks>
    public static FsTargetKey TargetKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return new FsTargetKey(key);
    }

    /// <summary>
    /// 把一个后端原始字符串标成文件版本令牌（上游 <c>FsVersion</c>）。
    /// </summary>
    /// <param name="version">后端的原始版本串。</param>
    /// <returns>同一个字符串，带上品牌；**不做校验**。</returns>
    /// <remarks>
    /// <b>只供后端使用。</b> 消费者从 <c>stat</c>／写入／编辑结果拿到它，
    /// 可以展示相关元数据，但**不得解释这个令牌**。
    /// </remarks>
    public static FsVersion Version(string version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return new FsVersion(version);
    }
}

/// <summary>
/// 目标键的不透明身份（上游品牌 <c>FsTargetKey</c>）。
/// </summary>
/// <param name="Value">后端给的原始键串。</param>
/// <remarks>
/// <b>⚠️ 用于失效守卫与目标查找，内容对消费者不透明。</b> 本地后端用近似 realpath 的字符串，
/// 远端后端可能用工作区 URI 或文件 id ——**所以不能解析它、也不能假定它是本地绝对路径**。
/// </remarks>
public readonly struct FsTargetKey(string value) : IEquatable<FsTargetKey>
{
    /// <summary>后端给的原始键串。</summary>
    public string Value { get; } = value ?? throw new ArgumentNullException(nameof(value));

    /// <inheritdoc/>
    public bool Equals(FsTargetKey other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is FsTargetKey other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc/>
    public override string ToString() => Value;
}

/// <summary>
/// 一个不透明的文件版本令牌（上游品牌 <c>FsVersion</c>）。
/// </summary>
/// <param name="Value">后端给的原始版本串。</param>
/// <remarks>
/// <b>⚠️ 这是写入／编辑时的新鲜度守卫。</b> 本地后端从高分辨率 stat 身份与新鲜度字段派生它；
/// 远端后端可能是修订 id。策略层记录它做失效检查；消费者可以展示相关元数据，
/// 但**不得解释这个令牌**。
/// </remarks>
public readonly struct FsVersion(string value) : IEquatable<FsVersion>
{
    /// <summary>后端给的原始版本串。</summary>
    public string Value { get; } = value ?? throw new ArgumentNullException(nameof(value));

    /// <inheritdoc/>
    public bool Equals(FsVersion other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is FsVersion other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <inheritdoc/>
    public override string ToString() => Value;
}

/// <summary>
/// 文件系统接线处抛出的错误（上游 <c>FsError</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b><see cref="HarnessError.Code"/> 是消费者可以路由的稳定分类，<see cref="Exception.Message"/>
/// 只是诊断文字</b>——上游注释明写「route on this, never by parsing message」。
/// </para>
/// <para>
/// <b>⚠️ <see cref="Name"/> 固定为 <c>"FsError"</c>。</b> 上游的 <c>name</c> 取 <c>new.target.name</c>，
/// 对本类就是常量；本仓把它写死，判据才能钉住「不是父类的名字」。
/// </para>
/// </remarks>
public sealed class FsError : HarnessError
{
    /// <summary>创建一条文件系统错误。</summary>
    /// <param name="message">人类可读的失败摘要。</param>
    /// <param name="code">稳定的机器可路由失败分类，例如 <c>FS_NOT_FOUND</c>。</param>
    /// <param name="innerException">被包装的原始失败（上游 <c>options.cause</c>）。</param>
    public FsError(string message, string code, Exception? innerException = null)
        : base(message, code, innerException)
    {
    }

    /// <summary>错误的名字；本类固定为 <c>FsError</c>（上游取 <c>new.target.name</c>）。</summary>
    public new string Name => "FsError";
}
