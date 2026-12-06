namespace Dsh.Session.Persistence;

using Dsh.Session.Format;

/// <summary>所有后端共用的存储校验：版本闸门、失败即拒的词表、追加批的物化、连续性（上游 <c>storage-contract.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这一段存在的理由是"同一份坏输入在每个后端下报同一句话"。</b> 校验散在各后端里，
/// 症状是同一份日志在 jsonl 下说"版本太新"、在内存后端下说"头缺字段"——
/// 用户拿着两条消息去搜，只会找到两份互相矛盾的文档。
/// </para>
/// <para>
/// <b>本层的 adopt 不做"冻结"。</b> 上游 <c>adoptSessionEvent</c> 会
/// <c>deepFreeze</c> 消息载荷；本仓的事件是不可变 record，构造之后改不了，
/// 冻结这一步**无对等物也用不上**（`C126` 记过同一件事）。
/// 剩下真正要做的是"校验"：载荷局部自洽 + 表面元数据。
/// </para>
/// </remarks>
public static class StorageContract
{
    /// <summary>拒绝一份并非绑定到所请求会话 id 的元数据（上游 <c>assertStoredId</c>）。</summary>
    /// <param name="id">请求的会话 id。</param>
    /// <param name="meta">存储的头。</param>
    /// <exception cref="InvalidOperationException">两者不同。</exception>
    /// <remarks>
    /// 上游抛的是裸 <see cref="Exception"/>；本仓用 <see cref="InvalidOperationException"/>，
    /// 与格式层"校验失败"的取法一致（`C141` 同款判断）。
    /// </remarks>
    public static void AssertStoredId(SessionId id, SessionHeader meta)
    {
        ArgumentNullException.ThrowIfNull(meta);

        if (!string.Equals(meta.Id.Value, id.Value, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"stored session identity mismatch: requested \"{id}\", header contains \"{meta.Id}\"");
        }
    }

    /// <summary>拒绝一个尚未还原到当前逻辑格式的头（上游 <c>assertVersion</c>）。</summary>
    /// <param name="meta">存储的**格式层**头。</param>
    /// <param name="location">后端的产物位置（存在时），用于拒绝诊断。</param>
    /// <exception cref="SessionFormatUnsupportedException">版本不是当前版本。</exception>
    /// <remarks>
    /// <b>形参是格式层头，不是活会话头。</b> 上游写成结构类型 <c>{id, version}</c>，
    /// 而它吃的是物理头（可能 v0–v4）；本仓的 <see cref="SessionHeader"/> 是**已经迁移过**的
    /// 逻辑头，它的 <c>Version</c> 恒等于当前版本，拿它做这条判断永远通过。
    /// 所以这里收 <see cref="SessionFormatHeader"/>——它有真的、可变的版本号。
    /// </remarks>
    public static void AssertVersion(SessionFormatHeader meta, SessionLocation? location = null)
    {
        ArgumentNullException.ThrowIfNull(meta);

        if (meta.Version != SessionFormats.Version)
        {
            throw Unsupported(SessionFormatRefusals.SessionFormatVersionRefusal(meta.Id, meta.Version), location);
        }
    }

    /// <summary>校验一份**独占持有**的已存储事件序列：逐条 adopt，遇到这一份构建不认识的类型就拒。</summary>
    /// <param name="meta">事件所属的存储头。</param>
    /// <param name="events">独占的已解码事件；本仓不可变，故不做就地替换。</param>
    /// <param name="location">后端的产物位置（存在时），用于拒绝诊断。</param>
    /// <returns>同一份事件序列。</returns>
    /// <exception cref="SessionFormatUnsupportedException">事件类型本构建不认识。</exception>
    /// <exception cref="SessionPersistenceCorruptionException">某条记录没通过校验。</exception>
    /// <remarks>
    /// <para>
    /// <b>"不认识且必需"必须拒，不能悄悄跳过。</b> 跳过一条必需事件会重建出一个
    /// **错误的会话**——而且看起来完全正常。只有写入方显式标了可忽略才允许跳过，
    /// 那是"更新的 harness 写下的东西，本构建可以安全地不知道"。
    /// </para>
    /// <para>
    /// <b>两遍扫描的顺序是契约。</b> 先扫完所有事件的类型，再统一 adopt。于是
    /// "第 0 条载荷坏了 + 第 1 条类型不认识"报的是**类型不认识**——上游同样的顺序，
    /// 因为"读不懂"比"坏了"更需要用户去升级。
    /// </para>
    /// <para>
    /// <b>退役的 <c>request/header</c> <c>fallback</c> 原因在本仓这条函数里不可表达。</b>
    /// 上游第一遍扫描还有第二条判据：已知类型下面藏着的退役形状——已移除的 delta codec 的
    /// <c>reason: 'fallback'</c>。<see cref="RequestHeaderReason"/> 是只有四个成员的枚举，
    /// <c>fallback</c> 造不出来，所以这条在<b>这一层</b>恒不触发。它不是被放弃了，而是
    /// **下移到了 JSON 读取器**：从日志里读到 <c>"reason":"fallback"</c> 必须当场拒（用上游同一条消息），
    /// 而不是宽容地落到某个默认成员上——那会把一份退役日志读成一份语义不同的当代日志。
    /// 那座读取器属于 `B3.1h1`，所以这条判据当前是**未交付的 gap**（`C149`）。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<SessionEvent> ValidateStoredEvents(
        SessionHeader meta,
        IReadOnlyList<SessionEvent> events,
        SessionLocation? location = null)
    {
        ArgumentNullException.ThrowIfNull(meta);
        ArgumentNullException.ThrowIfNull(events);

        foreach (var @event in events)
        {
            ArgumentNullException.ThrowIfNull(@event);
            if (@event is UnknownSessionEvent unknown && !@event.Ignorable && !KnownSessionEventTypes.All.Contains(unknown.Type))
            {
                throw Unsupported(
                    $"session \"{meta.Id}\" contains event type \"{unknown.Type}\" (seq {@event.Seq}) unknown to this harness and not marked ignorable; refusing to interpret the log — it was likely written by a newer harness",
                    location);
            }
        }

        foreach (var @event in events)
        {
            try
            {
                Adopt(@event);
            }
            catch (SessionFormatUnsupportedException)
            {
                // adopt 自己也可能判"读不懂"；那种拒绝必须原样到调用方，
                // 绝不能被重新包装成"日志损坏"。
                //
                // **本仓这一支目前不可达，而且在本架构下不可达**（`C150`）：上游能触发它，
                // 是因为 `adoptSessionEvent` 对 JS 对象**惰性**求值（测试用 `get data()` 陷阱让格式拒绝
                // 在 adopt 期间才冒出来）。本仓的事件在进这里之前**已经是类型化的 `SessionEvent`**——
                // 解码发生在读路径上（那里抛 `SessionFormatUnsupportedException` 并已原样透传），
                // 而 `Adopt` 只调两个校验器，它们**只抛 `InvalidOperationException`**。
                // 保留这一支是**前向保险**：若哪天某个校验器开始抛格式拒绝，这里仍然不会把它误包装成损坏。
                throw;
            }
            catch (Exception error)
            {
                throw new SessionPersistenceCorruptionException(
                    $"stored session \"{meta.Id}\" failed validation: {error.Message}",
                    error);
            }
        }

        return events;
    }

    /// <summary>校验并深快照一份交给 <c>Create</c> 的头（上游 <c>materializeCreateHeader</c>）。</summary>
    /// <param name="header">调用方的头。</param>
    /// <returns>脱离的、无损 JSON 的头。</returns>
    /// <exception cref="ArgumentException"><c>CreatedAt</c> 不是非负安全整数。</exception>
    /// <remarks>
    /// <para>
    /// <b>上游那条"必须无损 JSON"的判据在本仓不可达。</b> <see cref="SessionHeader"/> 的
    /// 字段全是标量（id / 时刻 / 路径 / 深度 / 预设名），构造不出非 JSON 值；
    /// 上游能塞进函数、Symbol、循环引用是因为它的头是开放对象。
    /// </para>
    /// <para>
    /// <b><c>CreatedAt</c> 那条仍然要逐字保留。</b> 它是"负的时刻"与"超出 2^53 的时刻"的
    /// 出口，而这两个在 C# 里都构造得出（<see cref="long"/> 没有非负约束）。
    /// </para>
    /// <para>
    /// <b>返回副本而不是原实例。</b> 上游 <c>snapshotJsonValue</c> 产出一个脱离的对象
    /// （spec 用 <c>not.toBe</c> 断言过）。本仓的头不可变，浅拷贝换不来安全性，
    /// 但"交出去的东西不是调用方手上那个"这件事保留了——
    /// 于是将来头变成带可变子结构时，行为不会悄悄变化。
    /// </para>
    /// </remarks>
    public static SessionHeader MaterializeCreateHeader(SessionHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);

        if (header.CreatedAt < 0 || header.CreatedAt > SessionPositions.MaxSafeInteger)
        {
            throw new ArgumentException(
                "session metadata createdAt must be a non-negative safe integer",
                nameof(header));
        }

        return header with { };
    }

    /// <summary>校验一份追加批里每一个值都能无损往返 JSON（上游 <c>materializeAppendBatch</c>）。</summary>
    /// <param name="events">调用方的批次。</param>
    /// <returns>脱离的批次。</returns>
    /// <exception cref="ArgumentException">某个事件里含不能无损往返 JSON 的值。</exception>
    /// <remarks>
    /// <para>
    /// <b>上游判整棵树，本仓判七条通道。</b> 上游 <c>snapshotJsonValue(events)</c> 走遍每个字段；
    /// 本仓的事件是强类型 record，绝大多数字段在类型层面就只能是合法 JSON，
    /// 能装坏值的只有 <c>object?</c> 与 <c>double</c> 两类通道，共七条——
    /// 逐条列在 <see cref="EventLossless"/> 的文档里。那张表是**手写清单**，
    /// 它靠默认分支 fail-closed 兜底（新增事件类型忘了登记会被当场拒，不会被静默放行）。
    /// </para>
    /// <para>
    /// <b>为什么这件事必须在落盘前做。</b> 一个塞了委托或循环引用的
    /// <c>Meta</c> 一旦写进日志，后面**每一次重放**都得面对它，而且是在一个
    /// 更不可能给出好错误的地方（读回来时已经不知道是谁写的）。
    /// </para>
    /// <para>
    /// <b>交付的是独立的列表。</b> 上游的关联判据是 <c>not.toBe(original)</c> 加"改调用方的批次不会改变副本"；
    /// 本仓事件不可变，改不了内容，但外层列表可变——所以副本必须是新列表。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<SessionEvent> MaterializeAppendBatch(IReadOnlyList<SessionEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);

        foreach (var @event in events)
        {
            ArgumentNullException.ThrowIfNull(@event);
            if (!EventLossless.CanStore(@event))
            {
                throw new ArgumentException(
                    "session event batch is not losslessly JSON-serializable because it contains non-JSON-serializable data",
                    nameof(events));
            }
        }

        return [.. events];
    }

    /// <summary>拒绝一批没有连续接上已存储日志的事件（上游 <c>assertContiguous</c>）。</summary>
    /// <param name="id">这批事件所属的会话。</param>
    /// <param name="events">按序号排好的批次。</param>
    /// <param name="cursor">已存储的下一个序号。</param>
    /// <exception cref="InvalidOperationException">某条事件的序号不等于 <paramref name="cursor"/> 加下标。</exception>
    public static void AssertContiguous(SessionId id, IReadOnlyList<SessionEvent> events, long cursor)
    {
        ArgumentNullException.ThrowIfNull(events);

        for (var index = 0; index < events.Count; index++)
        {
            var @event = events[index];
            ArgumentNullException.ThrowIfNull(@event);
            if (@event.Seq.Value != cursor + index)
            {
                throw new InvalidOperationException(
                    $"append seq mismatch for \"{id}\": expected {cursor + index} at index {index}, got {@event.Seq.Value}");
            }
        }
    }

    /// <summary>本仓的 <c>adoptSessionEvent</c> 等价：两遍校验，不做冻结。</summary>
    /// <param name="event">事件。</param>
    /// <exception cref="InvalidOperationException">载荷或表面元数据不自洽。</exception>
    private static void Adopt(SessionEvent @event)
    {
        SessionEventValidation.ValidateEventData(@event, $"session event at seq {@event.Seq}");
        SessionEventValidation.ValidateSurfaceMetadata(@event);
    }

    /// <summary>给拒绝加上"原始日志在哪"的后缀（上游同名私有函数）。</summary>
    /// <param name="reason">原因。</param>
    /// <param name="location">产物位置。</param>
    /// <returns>拒绝异常。</returns>
    private static SessionFormatUnsupportedException Unsupported(string reason, SessionLocation? location) =>
        new(
            location is null ? reason : $"{reason} (raw log: {location.Path})",
            location);
}
