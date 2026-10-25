namespace Dsh.Session.Format.Catalog.Tests;

using Dsh.TestSupport.SessionFormatFixtures;

/// <summary>`InheritedEventCount` 是**推导**出来的，不是从文件里读出来的（`C143`/§104 的实测）。</summary>
/// <remarks>
/// <para>
/// §104 用一个**逻辑论证**收掉了 `C143` 的候选 2："切点不在文件头里，所以还原出的切点只能是算出来的，
/// 于是'切点与标记矛盾'在还原路径上不可能存在"。这一条把那个论证变成可测量的：
/// 标记放在哪个 seq，算出来的切点就落到哪个 seq。
/// </para>
/// <para>
/// <b>为什么现在才写得出。</b> 以前没有共享的产物构造器（§108 才搬出来），
/// 只能靠手写 JSON 猜形状，七轮都没成形。
/// </para>
/// </remarks>
public sealed class CutDerivationTests
{
    /// <summary>标在 seq 0 的继承标记 → 切点为 0。</summary>
    [Fact]
    public void ACutFollowsTheMarkerPosition()
    {
        var artifact = V4.Restore(
            V4.Timed(
            [
                V4.Row("session/end-seed", V4.Obj(("inherited", V4.Bool(true)))),
            ]),
            V4.Header(isSeeded: true, version: 3));

        Assert.Equal(0, artifact.InheritedEventCount);
    }

    /// <summary>标在 seq 1 → 切点为 1（同一条推导，位置变了结果也变）。</summary>
    [Fact]
    public void ACutFollowsTheMarkerPositionWhenItIsLater()
    {
        var artifact = V4.Restore(
            V4.Timed(
            [
                V4.Row("turn/start", V4.Obj(("turn", V4.Num(1)))),
                V4.Row("session/end-seed", V4.Obj(("inherited", V4.Bool(true)))),
            ]),
            V4.Header(isSeeded: true, version: 3));

        Assert.Equal(1, artifact.InheritedEventCount);
    }
}
