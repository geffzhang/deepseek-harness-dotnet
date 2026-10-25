namespace Dsh.Session.Format;

using Dsh.Cosmokit;

/// <summary>一段可以**不展开**就穿过迁移的紧凑事件串（上游 <c>SessionFormatEventRun</c>）。</summary>
/// <remarks>
/// 压缩事件在日志里是"一条记录代表 N 条事件"。有对应处理器的迁移边直接改那条记录，
/// 完全没有必要把它拆成 N 个对象再拼回去——拆开就是一次 N 倍的内存峰值，
/// 而这份日志正是为了在上下文爆掉时还能读回来才写的。只有"这条边不认识这个 run"
/// 时才走 <see cref="Expand"/>。
/// </remarks>
public interface ISessionFormatEventRun
{
    /// <summary>串类型（版本专属）。</summary>
    string RunType { get; }

    /// <summary>串里第一条事件的序号。</summary>
    long FirstSeq { get; }

    /// <summary>串里的事件条数。</summary>
    long EventCount { get; }

    /// <summary>展开成逐条事件。</summary>
    /// <returns>事件序列。</returns>
    IEnumerable<SessionFormatEvent> Expand();
}

/// <summary>迁移的输出通道（上游 <c>SessionFormatMigrationContext</c>）。</summary>
/// <remarks>
/// 同步的：每一次交付都在返回之前落到下游，所以 <see cref="ISessionFormatMigrationStage.Finish"/>
/// 之后"还有东西在路上"这种状态不存在。上游把这条写进注释是因为异步通道会让
/// 继承切点的计算变成"猜什么时候算完"。
/// </remarks>
public interface ISessionFormatMigrationContext
{
    /// <summary>交付一条已定型的事件。</summary>
    /// <param name="event">事件。</param>
    void EmitEvent(SessionFormatEvent @event);

    /// <summary>交付一段紧凑串。</summary>
    /// <param name="run">串。</param>
    void EmitRun(ISessionFormatEventRun run);
}

/// <summary>把紧凑串展开成逐条事件的收集器（上游 <c>SessionFormatEventCollector</c>）。</summary>
public sealed class SessionFormatEventCollector : ISessionFormatMigrationContext
{
    private readonly List<SessionFormatEvent> _values = [];

    /// <summary>按交付顺序保留的事件。</summary>
    public IReadOnlyList<SessionFormatEvent> Values => _values;

    /// <inheritdoc />
    public void EmitEvent(SessionFormatEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        _values.Add(@event);
    }

    /// <inheritdoc />
    public void EmitRun(ISessionFormatEventRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        foreach (var @event in run.Expand())
        {
            _values.Add(@event);
        }
    }
}

/// <summary>一条相邻边创建正文阶段时拿到的输入（上游 <c>SessionFormatMigrationStageInput</c>）。</summary>
/// <param name="SourceHeader">这一条边校验过的源头。</param>
/// <param name="TargetHeader">这一条边做完头转换之后的目标头。</param>
/// <param name="SourceInheritedEventCount">源坐标系里的继承前缀长度；正文读完之前可能还不知道。</param>
/// <param name="SourceKind">这条边的输入是物理解码产物还是上一条边的产物。</param>
public sealed record SessionFormatMigrationStageInput(
    SessionFormatHeader SourceHeader,
    SessionFormatHeader TargetHeader,
    Optional<long> SourceInheritedEventCount,
    SessionFormatSourceKind SourceKind);

/// <summary>一条**相邻**版本转换的声明（上游 <c>SessionFormatMigration</c>）。</summary>
/// <remarks>
/// <para>
/// 相邻是硬约束：<c>toVersion === fromVersion + 1</c>。整条链由
/// <see cref="SessionFormatChain.Create"/> 从 v0 一路拼到当前版本，
/// 不允许"跳版"声明——跳版声明会让"v0→v2"与"v0→v1→v2"两条路径同时存在，
/// 而它们一旦不一致，日志的可读性就取决于当初是谁写的。
/// </para>
/// <para>
/// <b>三个方法各自负责一段失败语义。</b> <see cref="MigrateHeader"/> 只碰头，
/// 于是"这份日志的正文能不能读"在读完头之后就能回答；
/// <see cref="CreateStage"/> 建立**有状态**的正文阶段（同一份产物内的跨事件关系要靠它）；
/// <see cref="ValidateTargetHeader"/> 声明"我这条边写出来的头，目标版本的写出方能不能接"。
/// 三者抛出的任何错误都会在上层被提成
/// <see cref="SessionFormatUnsupportedMigrationException"/>——见那边对"读不懂 vs 程序有 bug"的说明。
/// </para>
/// </remarks>
public interface ISessionFormatMigration
{
    /// <summary>名字（进错误消息，也必须唯一）。</summary>
    string Name { get; }

    /// <summary>源版本。</summary>
    long FromVersion { get; }

    /// <summary>目标版本，必须是 <see cref="FromVersion"/> + 1。</summary>
    long ToVersion { get; }

    /// <summary>只转换头，不读任何正文。</summary>
    /// <param name="header">源头。</param>
    /// <returns>目标头。</returns>
    SessionFormatHeader MigrateHeader(SessionFormatHeader header);

    /// <summary>为一份源产物建立有状态的正文阶段。</summary>
    /// <param name="input">两个头、继承切点与输入种类。</param>
    /// <returns>正文阶段。</returns>
    ISessionFormatMigrationStage CreateStage(SessionFormatMigrationStageInput input);

    /// <summary>拒收目标版本的写出方接不住的头。</summary>
    /// <param name="header">目标头。</param>
    void ValidateTargetHeader(SessionFormatHeader header);
}

/// <summary>一条相邻边的有状态正文阶段（上游 <c>SessionFormatMigrationStage</c>）。</summary>
public interface ISessionFormatMigrationStage
{
    /// <summary>
    /// 目标继承切点：**只有在正文读完之前就能确定**时才有值。
    /// </summary>
    /// <remarks>
    /// 有值就构成承诺：<see cref="Finish"/> 必须返回同一个数，否则抛
    /// "changed its predeclared inherited cut"。没值表示"要读完才知道"，
    /// 于是下游只能等。
    /// </remarks>
    Optional<long> HeaderInheritedEventCount { get; }

    /// <summary>转换一条源事件，并同步交付它产生的全部目标项。</summary>
    /// <param name="event">源事件。</param>
    /// <param name="context">输出通道。</param>
    void TransformEvent(SessionFormatEvent @event, ISessionFormatMigrationContext context);

    /// <summary>转换一段源紧凑串，不需要中间的展开数组。</summary>
    /// <param name="run">源串。</param>
    /// <param name="context">输出通道。</param>
    void TransformRun(ISessionFormatEventRun run, ISessionFormatMigrationContext context);

    /// <summary>补齐尾部项，并返回精确的目标继承切点。</summary>
    /// <param name="context">输出通道。</param>
    /// <returns>目标继承切点。</returns>
    long Finish(ISessionFormatMigrationContext context);
}

/// <summary>整条链拼好之后的事件入口（上游 <c>SessionFormatMigrationStream</c>）。</summary>
public interface ISessionFormatMigrationStream : ISessionFormatMigrationContext
{
    /// <summary>迁移到当前格式之后的头。</summary>
    SessionFormatHeader Header { get; }

    /// <summary>把每一段都收尾，并返回精确的当前格式继承切点。</summary>
    /// <returns>继承切点。</returns>
    long Finish();
}

/// <summary>编译整条唯一完整迁移链的输入（上游 <c>SessionFormatChainOptions</c>）。</summary>
/// <param name="CurrentVersion">当前版本。</param>
/// <param name="Migrations">相邻边声明（顺序无关，编译时按版本排）。</param>
/// <param name="RestoreCurrentHeader">当前格式头的还原与校验。</param>
public sealed record SessionFormatChainOptions(
    long CurrentVersion,
    IReadOnlyList<ISessionFormatMigration> Migrations,
    Func<SessionFormatHeader, SessionFormatHeader> RestoreCurrentHeader);

/// <summary>只做纯相邻规划的迁移链（上游 <c>SessionFormatChain</c>）。</summary>
public interface ISessionFormatChain
{
    /// <summary>当前版本。</summary>
    long CurrentVersion { get; }

    /// <summary>为一份已解码的源产物拼出完整的阶段链。</summary>
    /// <param name="sourceHeader">源头。</param>
    /// <param name="sourceCut">源坐标系的继承切点；未知时为空。</param>
    /// <param name="output">最终输出的通道。</param>
    /// <returns>拼好的流。</returns>
    ISessionFormatMigrationStream CreateStream(
        SessionFormatHeader sourceHeader,
        Optional<long> sourceCut,
        ISessionFormatMigrationContext output);

    /// <summary>只把头转到当前格式。</summary>
    /// <param name="source">源头。</param>
    /// <returns>当前格式的头。</returns>
    SessionFormatHeader MigrateHeader(SessionFormatHeader source);
}

/// <summary>某个版本的纯物理 JSON 编解码器（上游 <c>SessionFormatCodec</c>）。</summary>
/// <remarks>
/// <b>一个版本一个 codec，且必须有 0 到当前版本的全部 codec。</b> 这是"读得回来"的
/// 前提：迁移链只能把 v0 变成 v4，把**物理行**变成逻辑事件这件事只有 codec 会做。
/// 只带迁移边不带 codec 的话，v0 的头转得过去、正文读不出来。
/// </remarks>
public interface ISessionFormatCodec
{
    /// <summary>这个 codec 认的版本。</summary>
    long Version { get; }

    /// <summary>把物理头解成与正文无关的逻辑头。</summary>
    /// <param name="headerValue">物理头。</param>
    /// <returns>逻辑头。</returns>
    SessionFormatHeader DecodeHeader(SessionJsonValue headerValue);

    /// <summary>建一个逐行解码器，并选定失败策略。</summary>
    /// <param name="headerValue">物理头。</param>
    /// <param name="recovery">坏行怎么办。</param>
    /// <returns>解码器。</returns>
    ISessionFormatArtifactDecoder CreateDecoder(SessionJsonValue headerValue, SessionFormatRecovery recovery);
}

/// <summary>有状态的物理行解码器（上游 <c>SessionFormatArtifactDecoder</c>）。</summary>
public interface ISessionFormatArtifactDecoder
{
    /// <summary>解码出来的逻辑头。</summary>
    SessionFormatHeader Header { get; }

    /// <summary>正文读完之前就能确定的继承切点；当前格式可能在文件末尾才算得出来。</summary>
    Optional<long> HeaderInheritedEventCount { get; }

    /// <summary>解码一行物理记录，并同步交付它的事件或紧凑串。</summary>
    /// <param name="rowValue">物理行。</param>
    /// <param name="context">输出通道。</param>
    void DecodeRow(SessionJsonValue rowValue, ISessionFormatMigrationContext context);

    /// <summary>收尾校验，并返回精确的继承切点。</summary>
    /// <param name="context">输出通道。</param>
    /// <returns>继承切点。</returns>
    long Finish(ISessionFormatMigrationContext context);
}

/// <summary>当前格式的无状态物理记录编码器（上游 <c>SessionFormatCurrentEncoder</c>）。</summary>
/// <remarks>
/// 无状态是契约：编码一行动一行，不许攒。日志可能很长，而写出方在每一条事件之后都要
/// 立刻把它落盘（崩溃时丢了尾部事件是允许的，攒在内存里然后一条都没落是不允许的）。
/// </remarks>
public interface ISessionFormatCurrentEncoder
{
    /// <summary>编码一份当前格式产物的物理头记录。</summary>
    /// <param name="header">头。</param>
    /// <param name="inheritedEventCount">继承切点。</param>
    /// <returns>物理记录。</returns>
    SessionJsonObject EncodeHeader(SessionFormatHeader header, long inheritedEventCount);

    /// <summary>编码一条当前格式事件。</summary>
    /// <param name="event">事件。</param>
    /// <returns>物理记录。</returns>
    SessionJsonObject EncodeEvent(SessionFormatEvent @event);
}

/// <summary>一次物理行重建（上游 <c>SessionFormatRestore</c>）。</summary>
public interface ISessionFormatRestore
{
    /// <summary>读正文之前就能拿到的当前格式头。</summary>
    SessionFormatHeader Header { get; }

    /// <summary>按文件顺序解码一行。</summary>
    /// <param name="rowValue">物理行。</param>
    void DecodeRow(SessionJsonValue rowValue);

    /// <summary>收尾，并返回当前格式的完整逻辑产物。</summary>
    /// <returns>产物。</returns>
    SessionFormatArtifact Finish();
}

/// <summary>编译一份构建静态的编解码目录的输入（上游 <c>SessionFormatCatalogOptions</c>）。</summary>
/// <param name="CurrentVersion">当前版本。</param>
/// <param name="Codecs">从 v0 到当前版本的每一个 codec。</param>
/// <param name="Migrations">相邻迁移边。</param>
/// <param name="RestoreCurrentHeader">当前格式头的还原与校验。</param>
/// <param name="RestoreCurrent">完整当前格式产物的还原与校验。</param>
/// <param name="RestoreTransformedCurrent">
/// 迁移产物用的**已发布**校验：不复制、不冻结（产物已经是独占的了）。
/// </param>
/// <param name="CurrentEncoder">当前格式的写出方。</param>
public sealed record SessionFormatCatalogOptions(
    long CurrentVersion,
    IReadOnlyList<ISessionFormatCodec> Codecs,
    IReadOnlyList<ISessionFormatMigration> Migrations,
    Func<SessionFormatHeader, SessionFormatHeader> RestoreCurrentHeader,
    Func<SessionFormatArtifact, SessionFormatArtifact> RestoreCurrent,
    Func<SessionFormatArtifact, SessionFormatArtifact> RestoreTransformedCurrent,
    ISessionFormatCurrentEncoder CurrentEncoder);

/// <summary>构建静态的物理分派与相邻迁移目录（上游 <c>SessionFormatCatalog</c>）。</summary>
public interface ISessionFormatCatalog
{
    /// <summary>当前版本。</summary>
    long CurrentVersion { get; }

    /// <summary>不读事件行，只分类并翻译一个头。</summary>
    /// <param name="headerValue">物理头。</param>
    /// <returns>分类结论。</returns>
    SessionFormatHeaderReadResult ReadHeader(SessionJsonValue headerValue);

    /// <summary>建一次单遍的物理行重建。</summary>
    /// <param name="headerValue">物理头。</param>
    /// <param name="options">策略。</param>
    /// <returns>重建句柄。</returns>
    ISessionFormatRestore CreateRestore(SessionJsonValue headerValue, SessionFormatRestoreOptions options);

    /// <summary>编码一条当前格式的物理头记录。</summary>
    /// <param name="header">头。</param>
    /// <param name="inheritedEventCount">继承切点。</param>
    /// <returns>物理记录。</returns>
    SessionJsonObject EncodeCurrentHeader(SessionFormatHeader header, long inheritedEventCount);

    /// <summary>编码一条当前格式的物理事件记录。</summary>
    /// <param name="event">事件。</param>
    /// <returns>物理记录。</returns>
    SessionJsonObject EncodeCurrentEvent(SessionFormatEvent @event);
}
