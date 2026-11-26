namespace Dsh.Fs;

using Dsh.Ai;

/// <summary>
/// 目标的不透明身份键（上游 <c>FsTargetKey = Branded&lt;'FsTargetKey'&gt;</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>消费者不许解析它，也不许假设它是本地绝对路径。</b> 本地后端给的是 realpath 样的串；
/// 远端后端可能给 workspace URI 或文件 id。它是"过期判定与目标查表用的键"，不是路径。
/// </para>
/// <para>
/// <b><see cref="Of"/> 不做任何校验，这是照抄上游。</b> 上游注释写明 factory
/// *"no validation is performed"*——空串、带换行的串、超长串在品牌这一层都合法，
/// 因为它是"后端给的不透明串"。在这里拒空串会把"后端给了一个空 key"这种后端 bug
/// 变成词表层的异常，而那时最该说话的是后端自己。
/// </para>
/// <para>
/// <b>为什么是 <c>readonly record struct</c> 而不是裸 <c>string</c>。</b> 与
/// <c>SessionId</c>／<c>ToolCallId</c>／<c>GoalId</c> 同款：上游的 brand 是编译期标签、
/// 运行期就是 string；本仓没有 <c>Dsh.Brand</c> 工程，用值类型承载身份，既不退化成裸串，
/// 也不引新基座。值相等性在这里就是语义（两个键相等当且仅当串相等）。
/// </para>
/// </remarks>
/// <param name="Value">后端给的不透明串。</param>
public readonly record struct FsTargetKey(string Value)
{
    /// <summary>把一个后端串标成目标键（上游 <c>FsTargetKey(key)</c>，无校验）。</summary>
    /// <param name="key">后端原始串。</param>
    /// <returns>同一个串。</returns>
    public static FsTargetKey Of(string key) => new(key);

    /// <summary>取回后端串。</summary>
    /// <remarks>上游 <c>String(targetKey)</c> 就是它自己；C# 需要一个显式出口。</remarks>
    public override string ToString() => Value;
}

/// <summary>
/// 文件版本令牌（上游 <c>FsVersion = Branded&lt;'FsVersion'&gt;</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>带守卫的写与编辑拿它判"内容是不是我读到的那个"。</b> 本地后端用高精度 stat 身份与
/// 新鲜度字段派生；远端后端可能用修订号。策略层只记录它、不解释它；
/// 消费者可以展示相关元数据，但**不许解释这个令牌**。
/// </para>
/// <para>
/// 与 <see cref="FsTargetKey"/> 同一条：<see cref="Of"/> 无校验。
/// </para>
/// </remarks>
/// <param name="Value">后端给的版本串。</param>
public readonly record struct FsVersion(string Value)
{
    /// <summary>把一个后端串标成版本令牌（上游 <c>FsVersion(v)</c>，无校验）。</summary>
    /// <param name="v">后端原始串。</param>
    /// <returns>同一个串。</returns>
    public static FsVersion Of(string v) => new(v);

    /// <summary>取回后端串。</summary>
    public override string ToString() => Value;
}

/// <summary>
/// 一次权威观测（上游 <c>FsObservation</c>：<c>{kind:'present',version}</c> 或 <c>{kind:'absent'}</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>"在场"的观测带着守卫替换要用的版本；"不在场"只授权一次带守卫的创建，永不授权编辑。</b>
/// 这一句是整条过期判定链的前提，所以它必须是一个**封闭两态**而不是
/// <c>FsVersion?</c>——可空值会让"没有版本"与"不确定"混成一个 <see langword="null"/>。
/// </para>
/// <para>
/// 本仓用抽象记录 ＋ 两个子类表达 TS 的封闭联合（与 <c>GoalVerb</c> 同款）：<c>switch</c> 到
/// 子类就有载荷，漏一支编译期就报。
/// </para>
/// </remarks>
public abstract record FsObservation
{
    /// <summary>目标在场，并给出它此刻的版本。</summary>
    /// <param name="Version">此刻的新鲜度令牌。</param>
    public sealed record Present(FsVersion Version) : FsObservation;

    /// <summary>目标确认不在场。</summary>
    /// <remarks>这一格没有载荷：缺席没有"版本"可言，编一个空串会让守卫读成"某个版本"。</remarks>
    public sealed record Absent : FsObservation
    {
        /// <summary>唯一实例（无载荷的记录，两个实例在语义上不可区分）。</summary>
        public static Absent Instance { get; } = new();
    }
}

/// <summary>一个由后端解析出来的稳定目标（上游 <c>FsTarget</c>）。</summary>
/// <param name="TargetKey">过期判定与查表用的不透明键。</param>
/// <param name="DisplayPath">给模型与 UI 看的路径：可能是本地绝对路径、工作区相对路径或远端 URI。</param>
/// <remarks>
/// <b>身份与展示分开两格，是这条接缝最重要的一刀。</b> 同一个文件可以通过多个别名解析到，
/// 但 <see cref="TargetKey"/> 必须稳定；而 <see cref="DisplayPath"/> 只负责"人读得懂"。
/// 把两者合成一个串，就会在"用相对路径展示、用真实身份判过期"之间反复出错。
/// </remarks>
public sealed record FsTarget(FsTargetKey TargetKey, string DisplayPath);

/// <summary><see cref="FileSystem.StatAsync"/> 能报出的目标种类（上游 <c>'file'|'directory'|'other'</c>）。</summary>
/// <remarks>
/// <b>没有 <c>Symlink</c>，这是刻意的。</b> <c>stat</c> 走的是跟随符号链接之后的目标；
/// "不许跟随"的探针是 <see cref="FileSystem.LstatAsync"/>，它用另一张类型
/// <see cref="FsPathEntryType"/>。两张类型而不是一张，是为了让"stat 报不出 symlink"成为
/// 编译期事实，而不是一句注释。
/// </remarks>
public enum FsEntryType
{
    /// <summary>常规文件。</summary>
    File,

    /// <summary>目录。</summary>
    Directory,

    /// <summary>其它（设备、套接字、FIFO…）。</summary>
    Other,
}

/// <summary>路径级探针能报出的种类（上游 <c>'file'|'directory'|'symlink'|'other'</c>）。</summary>
/// <remarks>
/// 比 <see cref="FsEntryType"/> 多一个 <see cref="Symlink"/>：路径级探针**不跟随**最后一段，
/// 于是"仓库里放了一个指向外面的链接"这种信任边界问题能在解析目标之前被拒掉。
/// </remarks>
public enum FsPathEntryType
{
    /// <summary>常规文件。</summary>
    File,

    /// <summary>目录。</summary>
    Directory,

    /// <summary>符号链接（路径本身，不跟随）。</summary>
    Symlink,

    /// <summary>其它。</summary>
    Other,
}

/// <summary>目标元数据（上游 <c>FsInfo</c>）。</summary>
/// <param name="Version">目标此刻的新鲜度令牌。</param>
/// <param name="Type">常规文件／目录／其它。</param>
/// <param name="Size">
/// 常规文件的字节数，后端报得出时给。
/// <b>类型是 <see langword="long"/> 不是 <see cref="int"/></b>：上游是 JS number，
/// 而 <see cref="int"/> 在 2 GiB 上就溢出（§651 的 goal 时间戳踩过同一个坑，C382）。
/// </param>
/// <remarks>
/// <b>它存在是为了"先判、再读"，不是为了好看。</b> 策略层拿它在读之前拒掉目录与特殊文件，
/// 并据 <see cref="Size"/> 在 <c>ReadTextAsync</c> 与 <c>StreamTextAsync</c> 之间选路——
/// 而不是"先试着读、失败了再说"。<see cref="FileSystem.StatAsync"/> 返回
/// <see langword="null"/> 表示目标不在场。
/// </remarks>
public sealed record FsInfo(FsVersion Version, FsEntryType Type, long? Size = null);

/// <summary>路径级元数据（上游 <c>FsPathInfo</c>）：不跟随最后一段。</summary>
/// <param name="Version">该路径条目此刻的新鲜度令牌。</param>
/// <param name="Type">常规文件／目录／符号链接／其它。</param>
/// <param name="Size">字节数，后端报得出时给（<see langword="long"/>，理由同 <see cref="FsInfo"/>）。</param>
public sealed record FsPathInfo(FsVersion Version, FsPathEntryType Type, long? Size = null);

/// <summary>目录的一个直接子项（上游 <c>FsDirEntry</c>）。</summary>
/// <param name="Name">在所列目录里的基名。</param>
/// <param name="Type">常规文件／目录／其它。</param>
/// <param name="Target">已解析的子目标，供后续操作直接用。</param>
/// <param name="Version">后端能廉价报出元数据时的新鲜度令牌。</param>
/// <param name="Size">常规文件的字节数。</param>
/// <remarks>
/// <b>列目录只给元数据与已解析目标，绝不读文件内容。</b> 一次 <c>ls</c> 顺手把每个文件读出来的实现，
/// 在大目录上会把一次纯列举变成 N 次 IO——而调用方无从察觉。
/// </remarks>
public sealed record FsDirEntry(
    string Name,
    FsEntryType Type,
    FsTarget Target,
    FsVersion? Version = null,
    long? Size = null);

/// <summary>
/// 一次写入的守卫意图（上游 <c>FsWriteIntent</c>：<c>createIfAbsent</c> 或 <c>replaceIfVersion</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>省略意图 = 无条件创建或覆盖，**不是**第三种状态。</b> 上游注释原话：
/// *"Omitting the intent from `writeText` means unconditional create-or-overwrite, not a
/// third union arm."* —— <see langword="null"/> 就承担这个语义，不编一个 <c>Unconditional</c> 成员。
/// </para>
/// <para>
/// <c>createIfAbsent</c> 遇到已存在的目标报 <c>FS_NOT_OBSERVED</c>；<c>replaceIfVersion</c>
/// 遇到缺席或版本不符报 <c>FS_STALE_VERSION</c>。<b>两个码不同是刻意的</b>：
/// "我本以为它不存在"与"它被别人改过"是两种完全不同的补救。
/// </para>
/// </remarks>
public abstract record FsWriteIntent
{
    /// <summary>只在目标**不在场**时创建；在场则失败。</summary>
    public sealed record CreateIfAbsent : FsWriteIntent
    {
        /// <summary>唯一实例。</summary>
        public static CreateIfAbsent Instance { get; } = new();
    }

    /// <summary>只在目标版本**等于**给定时替换；缺席或版本不符则失败。</summary>
    /// <param name="Version">读到的那个版本。</param>
    public sealed record ReplaceIfVersion(FsVersion Version) : FsWriteIntent;
}

/// <summary>一次写入干了什么（上游 <c>FsWriteOutcome.operation</c>）。</summary>
public enum FsWriteOperation
{
    /// <summary>目标之前不存在，这次是创建。</summary>
    Create,

    /// <summary>目标之前存在，这次是替换。</summary>
    Update,
}

/// <summary>整文件写入的结果（上游 <c>FsWriteOutcome</c>）。</summary>
/// <param name="Operation">创建还是替换。</param>
/// <param name="Version">写入之后的版本。</param>
/// <param name="Before">
/// 写入**之前**的内容，或 <see langword="null"/>（创建，或后端拒绝给上下文基准——
/// 比如原文件是二进制／非 UTF-8，或任一侧触到它的独占上限）。
/// </param>
/// <param name="After">写入**之后**的内容，已按 LF 归一，与 <see cref="Before"/> 同一基准。</param>
/// <remarks>
/// <para>
/// <b><see cref="Before"/>／<see cref="After"/> 是"文本基准"，不是 diff。</b> 上游让消费者在
/// <see cref="Before"/> 在场时自己算带上下文的差异，不在场时退回整文件差异。
/// 后端只负责给出可比的原始文本——把 diff 生成放进后端，等于让每个后端各写一份 diff 算法。
/// </para>
/// <para>
/// <b><see cref="Before"/> 可空是有信息的。</b> 它同时表示"创建"与"后端不给基准"两种情况，
/// 消费者用 <see cref="Operation"/> 分辨：<c>Create</c> 加 null 是正常的，
/// <c>Update</c> 加 null 才意味着"这次没有上下文差异可算"。
/// </para>
/// </remarks>
public sealed record FsWriteOutcome(
    FsWriteOperation Operation,
    FsVersion Version,
    string? Before,
    string After);

/// <summary>一次字面量替换请求（上游 <c>FsEditRequest</c>）。</summary>
/// <param name="OldString">要替换的字面量非空文本；按行尾归一之后**精确**匹配。</param>
/// <param name="NewString">替换文本；空串表示删除匹配到的文本。</param>
/// <param name="ReplaceAll">替换全部匹配，而不是要求恰好一个。</param>
/// <remarks>
/// <b>三个字段是一组语义，拆开就没有意义。</b> 尤其是"空 <paramref name="NewString"/> 是删除"
/// ——把空串当成"没给替换文本"的实现会把一次删除变成一次静默不改。
/// </remarks>
public sealed record FsEditRequest(string OldString, string NewString, bool ReplaceAll);

/// <summary>一次字面量编辑的结果（上游 <c>FsEditOutcome</c>）。</summary>
/// <param name="Version">编辑之后的版本。</param>
/// <param name="Before">编辑**之前**的内容（原始存储文本，后端按 LF 归一）；不是 diff。</param>
/// <param name="After">编辑**之后**的内容。</param>
/// <remarks>
/// 与 <see cref="FsWriteOutcome"/> 的差别只有一处：<see cref="Before"/> **不可空**——
/// 编辑的前提是目标存在且读得成文本，没有"创建"这一支。
/// </remarks>
public sealed record FsEditOutcome(FsVersion Version, string Before, string After);

/// <summary>带守卫的编辑所用的版本前置条件（上游内联形状 <c>{ version: FsVersion }</c>）。</summary>
/// <param name="Version">读到的那个版本。</param>
/// <remarks>
/// <b>它为什么不复用 <see cref="FsWriteIntent.ReplaceIfVersion"/></b>：上游这里是**内联对象类型**
/// 而不是写意图的一个成员。合并会让"编辑的守卫"与"写入的意图"在类型上变成同一件事，
/// 而它们的失败码与语义不同（编辑只比版本，写入还分"本以为什么都不在"）。
/// </remarks>
public sealed record FsVersionGuard(FsVersion Version);

/// <summary>
/// 文件系统失败的稳定机器码（上游 <c>FsErrorCode</c> 的十三个成员）。
/// </summary>
/// <remarks>
/// <para>
/// 上游写成 TS 字符串联合（编译期标签，运行期就是字符串）。本仓用常量类承载，取值逐字照抄
/// ——这些字符串是协议：重试层、权限层、UI 都按码分支，**永不按消息文本**。
/// </para>
/// <para>
/// <b>这是<u>两套</u>词表共用的十三个码。</b> <c>dsh-fs</c> 拥有它们，后端与策略层报同一套码，
/// 而不是各自发明消息串——那条纪律在上游注释里写得很直白：*"backends and the policy layer raise
/// the same codes instead of each inventing message strings."*
/// </para>
/// </remarks>
public static class FsErrorCodes
{
    /// <summary>目标不存在。</summary>
    public const string NotFound = "FS_NOT_FOUND";

    /// <summary>目标不是目录（对目录的操作落在非目录上）。</summary>
    public const string NotDirectory = "FS_NOT_DIRECTORY";

    /// <summary>目标不是可解码的文本（二进制或非 UTF-8）。</summary>
    public const string NotText = "FS_NOT_TEXT";

    /// <summary>目标不是常规文件（目录、设备、套接字…）。</summary>
    public const string NotRegularFile = "FS_NOT_REGULAR_FILE";

    /// <summary>超出体积上限（<c>ReadBytesAsync</c> 的字节帽、图片/上传的部署上限）。</summary>
    public const string TooLarge = "FS_TOO_LARGE";

    /// <summary>宿主文件权限拒绝。</summary>
    public const string PermissionDenied = "FS_PERMISSION_DENIED";

    /// <summary>被沙箱策略拒绝（不是"文件系统不让"，是"这次执行不该碰"）。</summary>
    public const string SandboxDenied = "FS_SANDBOX_DENIED";

    /// <summary>底层 IO 失败（也用于"这个后端根本不支持这件事"）。</summary>
    public const string IoError = "FS_IO_ERROR";

    /// <summary>版本守卫失败：目标存在但已不是读到的那个版本。</summary>
    public const string StaleVersion = "FS_STALE_VERSION";

    /// <summary>观测守卫失败：目标是"创建"但已经存在。</summary>
    public const string NotObserved = "FS_NOT_OBSERVED";

    /// <summary>字面量匹配到多处，而调用方没有要求全部替换。</summary>
    public const string AmbiguousEdit = "FS_AMBIGUOUS_EDIT";

    /// <summary>字面量一次都没匹配到。</summary>
    public const string EditNotFound = "FS_EDIT_NOT_FOUND";

    /// <summary>调用方取消了。</summary>
    public const string Aborted = "FS_ABORTED";
}

/// <summary>文件系统失败（上游 <c>FsError extends HarnessError</c>）。</summary>
/// <remarks>
/// <para>
/// <b>必须继承 <see cref="HarnessError"/>，不能只带一个 <see cref="Code"/> 属性。</b>
/// 上游把它挂在 <c>HarnessError</c> 下面，是为了让"这是不是一次 harness 错误"成为调用方
/// （错误链、重试策略、RPC 结果映射）**观察得到**的行为，而不是实现细节。
/// </para>
/// <para>
/// <b>一处如实缩减（<c>C386</c>）：<see cref="Code"/> 的类型是 <see cref="string"/>，
/// 不是收窄后的 <c>FsErrorCode</c> 联合。</b> 上游 <c>override readonly code: FsErrorCode</c>
/// 把基类的 <c>string</c> 收窄成联合；C# 的属性覆盖不允许协变返回类型，而这十三个码在
/// <see cref="FsErrorCodes"/> 里是常量而不是类型。想收窄只能把 <c>HarnessError.Code</c> 改成
/// 泛型或虚属性——那是为了一个 cast 去改全仓错误基类的形状，不值得。
/// 判据仍然钉"码的值逐字相同 + 类型是 HarnessError"。
/// </para>
/// </remarks>
public sealed class FsError(string message, string code, Exception? innerException = null)
    : HarnessError(message, code, innerException);
