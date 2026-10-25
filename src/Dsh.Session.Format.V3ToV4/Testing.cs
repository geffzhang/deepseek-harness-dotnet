namespace Dsh.Session.Format.V3ToV4;

using Dsh.Session.Format;

/// <summary>测试用的"只过编解码、不做词表解释"的整份产物校验（上游 <c>testing/validation.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它和 <see cref="ReleasedV4Validation.RestoreReleasedV4Artifact"/> 的差别只有一条：不认词表。</b>
/// 恢复那条会先问"本读者是否解释这个事件类型"，不认识就拒；这一条把每一行都当成
/// "物理形状合法就行"直接过编解码。于是同一份带未知事件的产物，两条路径给出相反结论——
/// 这正是上游那条用例要的对比。
/// </para>
/// <para>
/// 它属于 <c>src/</c>（不是测试工程），因为上游把它放在发布的包里给下游做自检用。
/// </para>
/// </remarks>
public static class ReleasedV4Testing
{
    /// <summary>只走编解码，不查词表与归属。</summary>
    /// <param name="artifact">当前代产物。</param>
    /// <exception cref="SessionFormatException">某一行连物理形状都不合法。</exception>
    public static void AssertReleasedV4Artifact(SessionFormatArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        var codec = ReleasedV4SessionFormatCodec.Instance;
        var decoder = codec.CreateDecoder(
            codec.EncodeHeader(artifact.Header, artifact.InheritedEventCount),
            SessionFormatRecovery.Strict);
        var collector = new SessionFormatEventCollector();
        foreach (var @event in artifact.Events)
        {
            decoder.DecodeRow(codec.EncodeEvent(@event), collector);
        }

        decoder.Finish(collector);
    }
}
