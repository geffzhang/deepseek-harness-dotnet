namespace Dsh.Tools;

/// <summary>
/// 继承来的字节控制通道（上游 <c>subprocess/src/control.ts</c> 的
/// <c>openInheritedControlChannel</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片落<strong>消费与校验</strong>，打开动作走注入缝。</b> 上游用 <c>new Socket({ fd: 7, … })</c>
/// 把一个继承来的描述符包成双向流；C# 没有「从任意 fd 造流」的托管 API，所以那一半由调用方给。
/// 这里落的是它<strong>之前</strong>那两步——**先删标记，再校验**——以及「只能开一次」。
/// </para>
/// <para>
/// <b>⚠️ 「先删再校验」的顺序是契约，不是随手写的顺序。</b> 上游 <c>Reflect.deleteProperty(process.env, …)</c>
/// 在 <c>if (marker !== 'pipe') throw</c> <strong>之前</strong>。这意味着：一个**非法**标记也会被删掉。
/// 反过来写（先校验后删）会让非法标记留在环境里，于是目标进程继承到它、又试一次、再失败一次——
/// 而第二次失败会发生在完全不同的地方，看起来像另一个 bug。判据逐位钉这条顺序。
/// </para>
/// <para>
/// <b>⚠️ 标记必须<u>恰好</u>是 <c>'pipe'</c>。</b> 不是「非空」、不是「真值」——空串、<c>'PIPE'</c>、
/// <c>'true'</c> 全部拒绝。这个标记的唯一作用是「我确实请求过控制通道」，任何模糊接受都会让
/// 一个没请求过的启动拿到一条不存在的描述符，而那在 <c>Socket</c> 构造时才炸。
/// </para>
/// <para>
/// <b>⚠️ 「只能开一次」是消费语义的直接后果。</b> 第一次调用删掉了标记，第二次就没有标记可读
/// ⇒ 它必须失败，且**不得**再调打开动作（否则会拿到两条指向同一 fd 的流）。
/// </para>
/// </remarks>
public static class ControlChannel
{
    /// <summary>私有启动标记的环境变量名（上游 <c>SUBPROCESS_CONTROL_ENV</c>）。</summary>
    public const string MarkerVariable = "DSH_SUBPROCESS_CONTROL";

    /// <summary>标记的合法值（上游那个字面量）。</summary>
    public const string PipeMarker = "pipe";

    /// <summary>控制通道的描述符号（上游 <c>SUBPROCESS_CONTROL_FD</c>）。</summary>
    public const int FileDescriptor = 7;

    /// <summary>
    /// 消费标记并打开继承来的控制通道。
    /// </summary>
    /// <param name="environment">可变环境；标记会被<strong>删掉</strong>（无论合法与否）。</param>
    /// <param name="open">打开 fd 7 的动作；只有标记合法时才被调用。</param>
    /// <returns><paramref name="open"/> 的返回值。</returns>
    /// <exception cref="ArgumentException">标记缺席或不是 <see cref="PipeMarker"/>。</exception>
    /// <exception cref="ArgumentNullException">任一引用参数为 <see langword="null"/>。</exception>
    public static T Open<T>(IDictionary<string, string?> environment, Func<int, T> open)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(open);

        // ⚠️ 顺序是契约：**先删，再校验**。非法的标记也要被删掉，
        //    否则它会留在环境里被目标进程继承、在别的上下文里再失败一次。
        environment.TryGetValue(MarkerVariable, out var marker);
        environment.Remove(MarkerVariable);

        if (!string.Equals(marker, PipeMarker, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "subprocess control channel was not inherited",
                nameof(environment));
        }

        return open(FileDescriptor);
    }
}
