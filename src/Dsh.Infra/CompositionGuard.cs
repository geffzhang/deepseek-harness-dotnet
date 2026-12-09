namespace Dsh.Infra;

/// <summary>
/// 输入法合成守卫：合成期间、刚结束的关闭键、以及引擎自报的合成态都阻挡本地快捷键。
/// </summary>
public sealed class CompositionGuard
{
    private bool composing;
    private bool ended;

    /// <summary>合成开始。</summary>
    public void Start() => composing = true;

    /// <summary>合成结束：关闭键仍要被挡一次。</summary>
    public void End()
    {
        composing = false;
        ended = true;
    }

    /// <summary>关闭键释放，清掉「刚结束」位。</summary>
    public void Release() => ended = false;

    /// <summary>窗口失焦，合成与刚结束位一起清掉。</summary>
    public void Blur()
    {
        composing = false;
        ended = false;
    }

    /// <summary>查询本次键事件是否被合成态挡住；「刚结束」位读取后即消耗。</summary>
    public bool Guards(bool isComposing = false, int keyCode = 0)
    {
        var guarded = composing || ended || isComposing || keyCode == 229;
        ended = false;
        return guarded;
    }
}
