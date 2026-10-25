namespace Dsh.Session.Format.V3ToV4;

using Dsh.Cosmokit;
using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;
using Dsh.Session.Format.V2ToV3;

/// <summary>v3 → v4：工具结果摊平、生产者改名、以及"插一条中断的轮次结束"（上游 <c>migration.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这条边不能自己跑。</b> 上游的 <c>sessionFormatV3ToV4.createStage()</c> **直接抛错**：
/// 补全父会话的 catalog 需要"子会话的历史证据"，而那东西不在这份日志里——它在磁盘上的
/// 另一份文件里，或者压根不存在。所以这一代把迁移拆成两个：头部迁移（<c>migrateHeader</c>）
/// 随时可用，正文迁移必须由调用方显式绑定一份子会话证据（**空数组也是一个声明**）。
/// 这个设计选择是这一代最容易被误读的地方：它不是"没写完"，是"缺证据就必须拒绝猜"。
/// </para>
/// <para>
/// <b>正文改写按固定顺序发生，顺序即行为：</b> 先看要不要插入 <c>turn/end</c>（这会改变
/// 后续所有序号）→ 再搬引用 → 再把插件来源lift成生产者 → 再摊平工具结果 → 最后改内容标签。
/// 把"改内容标签"提到"摊平工具结果"之前，摊平出来的 <c>content</c> 里就会多一层
/// <c>plugin:</c> 前缀（因为摊平是从包装块里取内容，而包装块会被改名）。
/// </para>
/// <para>
/// <b>"中断的轮次"判据是三条同时成立：</b> 当前有一轮开着、没有开着的步、
/// 且上一条事件是"下一轮插话"的 <c>agent/inbox/spliced</c>、并且这条 <c>turn/start</c>
/// 的轮次恰好是下一轮。三条缺一条都不是"重启"，比如"跨轮的插话"就不是。
/// </para>
/// </remarks>
public static class SessionFormatV3ToV4Migration
{
    /// <summary>这条边的名字。</summary>
    public const string MigrationName = "@deepseek-ai/dsh-session-format-v3-to-v4";

    /// <summary>只做头转换的那条边（正文不可用）。</summary>
    public static ISessionFormatMigration Declaration { get; } = new HeaderOnly();

    /// <summary>把一份历史子会话证据绑定到这条边上。</summary>
    /// <param name="children">完整的子会话证据；空数组表示"这个父会话没有子会话"。</param>
    /// <returns>一条会为每次调用建独立阶段的新边。</returns>
    public static ISessionFormatMigration Create(IReadOnlyList<SessionJsonValue> children)
    {
        ArgumentNullException.ThrowIfNull(children);
        return new Bound(children);
    }

    private sealed class HeaderOnly : ISessionFormatMigration
    {
        public string Name => MigrationName;

        public long FromVersion => 3;

        public long ToVersion => 4;

        public SessionFormatHeader MigrateHeader(SessionFormatHeader header)
        {
            ArgumentNullException.ThrowIfNull(header);
            ReleasedV3Validation.AssertReleasedV3Header(header);
            return header.WithVersion(4);
        }

        public ISessionFormatMigrationStage CreateStage(SessionFormatMigrationStageInput input) =>
            throw new SessionFormatUnsupportedMigrationException(
                "V3 catalog migration requires explicit historical child facts, including an empty array for a parent without children");

        public void ValidateTargetHeader(SessionFormatHeader header) =>
            ReleasedV4Validation.AssertReleasedV4Header(header);
    }

    private sealed class Bound(IReadOnlyList<SessionJsonValue> children) : ISessionFormatMigration
    {
        public string Name => MigrationName;

        public long FromVersion => 3;

        public long ToVersion => 4;

        public SessionFormatHeader MigrateHeader(SessionFormatHeader header) => Declaration.MigrateHeader(header);

        public ISessionFormatMigrationStage CreateStage(SessionFormatMigrationStageInput input) =>
            new Stage(input, children);

        public void ValidateTargetHeader(SessionFormatHeader header) => Declaration.ValidateTargetHeader(header);
    }

    /// <summary>v3→v4 的正文阶段（上游 <c>ReleasedV3ToV4Stage</c>）。</summary>
    private sealed class Stage : ISessionFormatMigrationStage
    {
        private readonly SessionFormatMigrationStageInput _input;
        private readonly List<SessionJsonObject> _candidates;
        private readonly List<SessionJsonValue> _catalogs = [];
        private readonly List<long> _mapping = [];
        private long? _cut;
        private long? _sourceCut;
        private double? _turn;
        private bool _stepOpen;
        private bool _nextTurnSpliced;
        private long _nextSeq;
        private long _time;
        private long? _foreignDeliverySeq;

        public Stage(SessionFormatMigrationStageInput input, IReadOnlyList<SessionJsonValue> children)
        {
            ArgumentNullException.ThrowIfNull(input);
            ArgumentNullException.ThrowIfNull(children);
            _input = input;
            _candidates = children.Select(V4Facts.ChildCatalogSource).ToList();
            _candidates.Sort(CompareCandidates);
            if (!input.SourceHeader.IsSeeded)
            {
                _cut = 0;
                _sourceCut = 0;
                HeaderInheritedEventCount = Optional<long>.Of(0);
            }
            else
            {
                HeaderInheritedEventCount = Optional<long>.Unset;
            }

            _time = input.SourceHeader.CreatedAt;
        }

        public Optional<long> HeaderInheritedEventCount { get; }

        public void TransformEvent(SessionFormatEvent @event, ISessionFormatMigrationContext context)
        {
            ArgumentNullException.ThrowIfNull(@event);
            ArgumentNullException.ThrowIfNull(context);
            if (@event.Seq != _mapping.Count)
            {
                throw new SessionFormatException("V3 source events must be dense");
            }

            var interrupted = ObserveRestart(@event);
            if (interrupted is not null)
            {
                var data = new SessionJsonObject(
                [
                    new("turn", SessionJsonNumber.Of(interrupted.Value)),
                    new("reason", new SessionJsonObject([new("kind", new SessionJsonString("interrupted"))])),
                ]);
                context.EmitEvent(new SessionFormatEvent(
                [
                    new("type", new SessionJsonString("turn/end")),
                    new("seq", SessionJsonNumber.Of(_nextSeq++)),
                    new("time", SessionJsonNumber.Of(@event.Time)),
                    new("data", data),
                ]));
            }

            var targetSeq = _nextSeq++;
            _time = @event.Time;
            if (@event.Type == "session/end-seed"
                && @event.Data is SessionJsonObject seed
                && seed.Get("inherited") is SessionJsonBoolean { Value: true })
            {
                if (!_input.SourceHeader.IsSeeded)
                {
                    throw new SessionFormatException("unseeded format v3 Session contains an inherited end-seed marker");
                }

                _sourceCut = @event.Seq;
                _cut = targetSeq;
                _catalogs.Clear();
            }
            else if (@event.Type == "subagent/catalog")
            {
                _catalogs.Add(@event.Data);
            }

            var deliveryId = ReleasedV4Validation.ValidateDeliveryAccepted(@event, 3);
            if (@event.Type == "session-log-deepseek/delivery-accepted")
            {
                if (@event.Data is SessionJsonObject delivery
                    && V4Js.SameValue(delivery.Get("sessionFormatVersion"), SessionJsonNumber.Of(4)))
                {
                    throw new SessionFormatUnsupportedMigrationException(
                        "format v3 delivery marker claims target format v4");
                }

                if (deliveryId is not null
                    && !string.Equals(deliveryId, _input.SourceHeader.Id, StringComparison.Ordinal))
                {
                    _foreignDeliverySeq = @event.Seq;
                }
            }

            var opaque = V4ExtensionIdentities.NamespaceOpaqueEvent(@event);
            if (!ReferenceEquals(opaque, @event))
            {
                // 未知可忽略事件保留未校验的信封引用：v3 准入从没查过它们的 sourceEventSeqs
                // 与 surfaceOp，v4 也不解释这两样，所以只有 seq 会移动。
                _mapping.Add(targetSeq);
                context.EmitEvent(opaque.Seq == targetSeq
                    ? opaque
                    : opaque.With("seq", SessionJsonNumber.Of(targetSeq)));
                return;
            }

            if (!V4ExtensionIdentities.ReleasedV3EventTypes.Contains(@event.Type))
            {
                throw new SessionFormatUnsupportedMigrationException(
                    $"format v3 contains unknown event type {ReleasedV0Js.JsonString(new SessionJsonString(@event.Type))} at seq {@event.Seq}");
            }

            var remapped = V4References.RemapV3References(@event, targetSeq, _mapping);
            _mapping.Add(targetSeq);
            var rewritten = V4Sources.MapEventMessages(remapped, message =>
            {
                if (message.Get("source") is not SessionJsonObject source)
                {
                    return message;
                }

                var converted = V4Sources.RewriteV3MessageSource(source, @event.Seq, message.Get("role"));
                return ReferenceEquals(converted, source) ? message : message.With("source", converted);
            });
            context.EmitEvent(V4Content.MigrateV3EventContent(V4ToolRole.LiftToolResult(rewritten)));
        }

        public void TransformRun(ISessionFormatEventRun run, ISessionFormatMigrationContext context)
        {
            ArgumentNullException.ThrowIfNull(run);
            ArgumentNullException.ThrowIfNull(context);
            foreach (var @event in run.Expand())
            {
                TransformEvent(@event, context);
            }
        }

        public long Finish(ISessionFormatMigrationContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            var cut = SessionFormatJson.Count(Box(_cut), "V3 inherited event count");
            var sourceCut = SessionFormatJson.Count(Box(_sourceCut), "V3 source inherited event count");

            // catalog 载荷只有在最后一条继承切点之后才属于本会话。
            var existing = new Dictionary<string, SessionJsonObject>(StringComparer.Ordinal);
            foreach (var data in _catalogs)
            {
                var fact = V4Facts.CatalogFact(data);
                var id = ((SessionJsonString)fact.Get("childId")!).Value;
                if (!existing.TryAdd(id, fact))
                {
                    throw new SessionFormatUnsupportedMigrationException($"duplicate catalog child {id}");
                }
            }

            if (_input.SourceInheritedEventCount.HasValue && sourceCut != _input.SourceInheritedEventCount.Value)
            {
                throw new SessionFormatException("format v3 inherited cut disagrees with its source marker");
            }

            if (_foreignDeliverySeq is not null
                && (!_input.SourceHeader.ParentSession.HasValue || _foreignDeliverySeq.Value >= sourceCut))
            {
                throw new SessionFormatException("current-generation delivery marker names the wrong Session");
            }

            foreach (var source in _candidates)
            {
                var id = ((SessionJsonString)source.Get("childId")!).Value;
                var fact = V4Facts.ChildCatalogFact(source);
                if (existing.TryGetValue(id, out var known))
                {
                    if (!V4Js.SameValue(known.Get("childCreatedAt"), source.Get("childCreatedAt"))
                        || (fact is not null && new[] { "mode", "label" }.Any(key => !V4Js.SameValue(known.Get(key), fact.Get(key)))))
                    {
                        throw new SessionFormatUnsupportedMigrationException(
                            $"{V4Facts.ChildCatalogSubject(source)} conflicts with its parent catalog");
                    }

                    continue;
                }

                var entry = fact ?? new SessionJsonObject(
                [
                    new("version", SessionJsonNumber.Of(1)),
                    new("childId", new SessionJsonString(id)),
                    new("childCreatedAt", source.Get("childCreatedAt")!),
                    new("mode", new SessionJsonString("unknown")),
                ]);
                existing[id] = entry;
                context.EmitEvent(new SessionFormatEvent(
                [
                    new("type", new SessionJsonString("subagent/catalog")),
                    new("seq", SessionJsonNumber.Of(_nextSeq++)),
                    new("time", SessionJsonNumber.Of(_time)),
                    new("data", entry),
                ]));
            }

            return cut;
        }

        private static SessionJsonValue? Box(long? value) =>
            value is null ? null : SessionJsonNumber.Of(value.Value);

        private static int CompareCandidates(SessionJsonObject left, SessionJsonObject right)
        {
            var byTime = SessionFormatJson.Count(left.Get("childCreatedAt"), "catalog child creation time")
                .CompareTo(SessionFormatJson.Count(right.Get("childCreatedAt"), "catalog child creation time"));
            if (byTime != 0)
            {
                return byTime;
            }

            var leftId = ((SessionJsonString)left.Get("childId")!).Value;
            var rightId = ((SessionJsonString)right.Get("childId")!).Value;
            return string.CompareOrdinal(leftId, rightId);
        }

        private double? ObserveRestart(SessionFormatEvent @event)
        {
            var data = @event.Data;
            var interrupted = @event.Type == "turn/start"
                && _turn is not null
                && !_stepOpen
                && _nextTurnSpliced
                && data is SessionJsonObject start
                && V4Js.SameValue(start.Get("turn"), SessionJsonNumber.Of(_turn.Value + 1))
                ? _turn
                : null;
            _nextTurnSpliced = @event.Type == "agent/inbox/spliced"
                && data is SessionJsonObject splice
                && splice.Get("target") is SessionJsonString { Value: "next-turn" }
                && splice.Get("inserted") is SessionJsonArray { Items.Count: > 0 };
            if (@event.Type == "turn/start" && data is SessionJsonObject opened && opened.Get("turn") is SessionJsonNumber turn)
            {
                _turn = turn.Value;
            }
            else if (@event.Type == "turn/end")
            {
                // 目标校验拒绝"跨着开着的步"结束一轮，所以只有 step/* 会清 stepOpen。
                _turn = null;
            }
            else if (@event.Type == "step/start")
            {
                _stepOpen = true;
            }
            else if (@event.Type == "step/end")
            {
                _stepOpen = false;
            }

            return interrupted;
        }
    }
}
