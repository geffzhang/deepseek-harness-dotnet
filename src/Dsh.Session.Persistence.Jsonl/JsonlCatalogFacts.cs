namespace Dsh.Session.Persistence.Jsonl;

using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;
using Dsh.Session.Format.V3ToV4;

/// <summary>收集子会话事实时某个子会话读不出来（上游 `failures` 数组的元素）。</summary>
/// <param name="Path">那个子会话的产物路径。</param>
/// <param name="Error">读它时的失败。</param>
public sealed record JsonlCatalogFactFailure(string Path, Exception Error);

/// <summary>一次子会话事实收集的结果，连同一个"源还没变"的复检（上游 <c>PreparedCatalogFacts</c>）。</summary>
/// <param name="Facts">每个子会话一条紧凑事实（含 <c>sourcePath</c>）。</param>
/// <param name="Failures">读不出来的子会话；它们各自对应一条 <c>unavailable</c> 事实。</param>
/// <param name="Validate">复检每个被检查过的子会话仍在收集时那个物理修订上。</param>
public sealed record JsonlCatalogFactsDraft(
    IReadOnlyList<SessionJsonObject> Facts,
    IReadOnlyList<JsonlCatalogFactFailure> Failures,
    Func<Task> Validate);

/// <summary>
/// 从一个会话的**子会话**里收集目录事实（上游 <c>catalog-migration.ts</c>，92 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么这件事单独一层。</b> v3→v4 的迁移要把"这个父会话下面有哪些子会话"写进目录，
/// 而那些子会话的**目录描述**在 v3 里就得先用 v3 的读回器解出来——用当前的读回器解一份 v3
/// 的子会话会得到另一套语义（还可能直接拒）。所以这一层是"用**当时的**目录读**当时的**产物"。
/// </para>
/// <para>
/// <b>读不出来的子会话不是失败，是一条"unavailable"事实。</b> 一个子会话坏了，父会话的迁移
/// 仍然应该能进行——它只是把那个位置记成"描述符数量 0、描述符为空"，并把真正的错误
/// 交给调用方去记日志。把这一步做成"一个坏就全崩"，症状是"一个子会话损坏之后，
/// 父会话再也打不开"。
/// </para>
/// <para>
/// <b>但"头对不上"不是"读不出来"。</b> 如果解出来的头与索引里记的那份不一致（id/createdAt/
/// parentSession/origin/cwd/isSeeded/delegationDepth/agentPreset 任一不同），说明**源在收集期间
/// 被换过**——那必须立刻抛 <see cref="JsonlGenerationSourceChangedException"/>，而不是记成
/// unavailable 继续往下走。
/// </para>
/// </remarks>
public static class JsonlCatalogFacts
{
    /// <summary>收集每个相关子会话自己的描述符。</summary>
    /// <param name="parentId">要吃这些事实的父会话。</param>
    /// <param name="sources">选中源语料里的直接子会话（带索引时的头与路径）。</param>
    /// <param name="compression">配置的源编码。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>紧凑事实、子会话本地失败，以及一个复检动作。</returns>
    /// <exception cref="SessionFormatUnsupportedMigrationException">子会话的文件名不是可识别的世代名。</exception>
    /// <exception cref="JsonlGenerationSourceChangedException">子会话的头与索引里的不一致。</exception>
    public static async Task<JsonlCatalogFactsDraft> PrepareAsync(
        SessionId parentId,
        IReadOnlyList<(SessionHeader Header, string Path)> sources,
        JsonlCompression compression,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sources);

        var facts = new List<SessionJsonObject>();
        var failures = new List<JsonlCatalogFactFailure>();
        var witnesses = new List<(string Path, JsonlPhysicalIdentity Identity)>();

        foreach (var (indexedHeader, path) in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var version = JsonlNaming.ParseGenerationLogFilename(Path.GetFileName(path), compression);
            if (!version.HasValue)
            {
                throw new SessionFormatUnsupportedMigrationException(
                    $"unrecognized historical child generation {path}");
            }

            var witnessIndex = witnesses.Count;
            witnesses.Add((path, await JsonlPhysicalFileSystem.Instance.StatAsync(path).ConfigureAwait(false)));

            var unavailable = Unavailable(indexedHeader, path);
            DecodedJsonlSource restored;
            try
            {
                restored = await JsonlGeneration.ReadDecodedJsonlSourceAsync(
                    path,
                    (int)version.Value,
                    compression,
                    new CatalogVersionFormat((int)version.Value),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                failures.Add(new JsonlCatalogFactFailure(path, error));
                facts.Add(unavailable);
                continue;
            }

            witnesses[witnessIndex] = (path, restored.Identity);
            var header = restored.Artifact.Header;
            if (header.Id != indexedHeader.Id.Value
                || header.CreatedAt != indexedHeader.CreatedAt
                || FormatString(header, "parentSession") != indexedHeader.ParentSession?.Value
                || FormatString(header, "origin") != (indexedHeader.IsSubagentOrigin ? "subagent" : null)
                || FormatString(header, "cwd") != indexedHeader.Cwd
                || header.IsSeeded != indexedHeader.IsSeeded
                || header.DelegationDepth != (indexedHeader.DelegationDepth ?? 0)
                || FormatString(header, "agentPreset") != indexedHeader.AgentPreset)
            {
                // 头对不上不是"读不出来"，是**源被换过**：继续往下走会把错的事实喂给迁移。
                throw new JsonlGenerationSourceChangedException(path);
            }

            SessionJsonObject fact;
            try
            {
                fact = V4Facts.HistoricalChildCatalogSource(restored.Artifact);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                failures.Add(new JsonlCatalogFactFailure(path, error));
                facts.Add(unavailable);
                continue;
            }

            facts.Add(fact.With("sourcePath", new SessionJsonString(path)));
        }

        return new JsonlCatalogFactsDraft(
            facts,
            failures,
            async () =>
            {
                foreach (var (path, identity) in witnesses)
                {
                    var current = await JsonlPhysicalFileSystem.Instance.StatAsync(path).ConfigureAwait(false);
                    if (current.Dev != identity.Dev
                        || current.Ino != identity.Ino
                        || current.Size != identity.Size
                        || current.MtimeNs != identity.MtimeNs
                        || current.CtimeNs != identity.CtimeNs)
                    {
                        throw new JsonlGenerationSourceChangedException(path);
                    }
                }
            });
    }

    /// <summary>一条"这个子会话的描述符读不出来"的事实。</summary>
    private static SessionJsonObject Unavailable(SessionHeader header, string path) =>
        new(
        [
            new("childId", new SessionJsonString(header.Id.Value)),
            new("childCreatedAt", SessionJsonNumber.Of(header.CreatedAt)),
            new("descriptorCount", SessionJsonNumber.Of(0)),
            new("descriptor", SessionJsonNull.Instance),
            new("sourcePath", new SessionJsonString(path)),
        ]);

    private static string? FormatString(SessionFormatHeader header, string key) =>
        header.Get(key) is SessionJsonString value ? value.Value : null;

    /// <summary>按**产物自己的版本**选读回器：v3 及更早用历史目录，v4 用当前目录。</summary>
    /// <remarks>
    /// <b>这一层只用来解码。</b> 编码那两个方法在这个用途里没有调用方，
    /// 所以它们明确抛 <see cref="NotSupportedException"/>——比返回一个假值好，
    /// 因为假值会让"为什么迁出来的头不对"变成一场猜谜。
    /// </remarks>
    private sealed class CatalogVersionFormat(int version) : IJsonlGenerationFormatAdapter
    {
        public int CurrentVersion => version;

        public ISessionFormatRestore CreateRestore(SessionJsonValue header) =>
            (version <= 3 ? HistoricalCatalog.Catalog : SessionFormatCatalogAssembly.Catalog)
                .CreateRestore(
                    header,
                    new SessionFormatRestoreOptions(SessionFormatRecovery.Recoverable, SessionFormatValidation.Current));

        public SessionJsonValue EncodeHeader(SessionFormatHeader header, long inheritedEventCount) =>
            throw new NotSupportedException("catalog facts only decode");

        public SessionJsonValue EncodeEvent(SessionFormatEvent @event) =>
            throw new NotSupportedException("catalog facts only decode");
    }
}
