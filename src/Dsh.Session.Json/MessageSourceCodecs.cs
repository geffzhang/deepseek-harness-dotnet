namespace Dsh.Session.Json;

using Dsh.Ai;
using Dsh.Session.Format;

/// <summary>
/// 插件自带的消息来源类型到会话 JSON 的**显式编解码注册表**（`N035` 的强类型路径）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 上游的 <c>MessageSourceMap</c> 是开放接口，本仓的来源是封闭 switch。</b>
/// 上游每个包用 <c>declare module</c> 往那张表里加一条 <c>kind</c>，运行期来源就是一个
/// 带 <c>kind</c> 的普通对象 —— 没有任何注册动作。本仓为了"类型即判别"与静态穷尽，
/// 把来源做成 <see cref="MessageSource"/> 的子类，于是 <c>MessageJson.EncodeSource</c>
/// 与 <c>MessageReader.ReadSource</c> 各有一张封闭 switch：
/// <b>插件新造一个子类会落不了盘</b>（症状 <c>invalid persisted inbox splice</c>，§647 抓到）。
/// </para>
/// <para>
/// <b>⚠️ 注册表是"等价物"，不是"翻译成上游的 declare module"。</b>
/// 插件在装载时**显式**调用 <see cref="Register"/>，把 kind 与两端的编解码委托交出来；
/// 之后那条来源就能以**自己的强类型**往返，而不只是 <see cref="OpaqueMessageSource"/>
/// 那种「字节保形、判别靠字符串」。未注册的 kind 仍然走 <see cref="OpaqueMessageSource"/>
/// 回落（上游开放表里的大量私有 kind 本仓不逐个建模）——注册是可选增强，不是准入门槛。
/// </para>
/// <para>
/// <b>⚠️ 只认 kind 字符串，不用反射按程序集名发现。</b> 本仓 AOT/裁剪安全
/// （路线图批次范围）：注册是宿主/插件的显式配置，加一条委托就多一条编解码路径。
/// </para>
/// <para>
/// <b>⚠️ 可变静态面与测试隔离。</b> 与 <c>CmdlineInternals</c> 同一族：判据注册完
/// 必须在 <see langword="finally"/> 里 <see cref="Reset"/>；正常使用只有一个进程级表，
/// 插件在装载时注册、卸载时不摘（注册表描述的是**字节格式**，不是运行时订阅）。
/// </para>
/// </remarks>
public static class MessageSourceCodecs
{
    /// <summary>把一个强类型来源写成来源对象（<c>kind</c> 由注册方写进去）。</summary>
    public delegate SessionJsonObject Encode(MessageSource source);

    /// <summary>从来源对象与已解析的 form 读回强类型来源。</summary>
    /// <remarks>返回 <see langword="null"/> 表示"这次没认出来"，让调用方回落 Opaque。</remarks>
    public delegate MessageSource? Decode(SessionJsonObject declared, MessageSourceForm? form);

    private static readonly Dictionary<string, (Encode Encode, Decode Decode)> Entries =
        new(StringComparer.Ordinal);

    // 进程级表 + 插件可能在各自 fiber 上并发装载 ⇒ 所有访问都要串行。
    // 竞态的现场是"两个插件同时注册不同 kind" ⇒ `Dictionary` 内部结构被撕裂，
    // 抛的是一句与真正原因无关的 "Operations that change non-concurrent collections..."。
    private static readonly Lock Gate = new();

    /// <summary>注册一个 kind 的编解码对；同名重复注册是错误（fail-loud）。</summary>
    /// <param name="kind">线上的判别标记（与来源的 <see cref="MessageSource.Kind"/> 一致）。</param>
    /// <param name="encode">写盘侧的编码委托。</param>
    /// <param name="decode">读回侧的解码委托。</param>
    /// <exception cref="ArgumentException">kind 为空或已注册。</exception>
    public static void Register(string kind, Encode encode, Decode decode)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        ArgumentNullException.ThrowIfNull(encode);
        ArgumentNullException.ThrowIfNull(decode);

        lock (Gate)
        {
            if (!Entries.TryAdd(kind, (encode, decode)))
            {
                throw new ArgumentException($"message source kind \"{kind}\" is already registered");
            }
        }
    }

    /// <summary>确保某个 kind 已注册；已存在则不再重写。</summary>
    /// <param name="kind">线上的判别标记。</param>
    /// <param name="encode">写盘侧的编码委托。</param>
    /// <param name="decode">读回侧的解码委托。</param>
    /// <returns>本次是否真的写入了（已存在时为 <see langword="false"/>）。</returns>
    /// <remarks>
    /// <b>这是 <see cref="IsRegistered"/> ＋ <see cref="Register"/> 的原子版。</b>
    /// 两步分开写时，"查"与"写"之间有一个窗口：两个插件同时构造、都查到"没有"、
    /// 都去 <see cref="Register"/> ⇒ 后者按重名抛，整次装载失败。合在一次锁里，
    /// 语义就是调用方想要的"这份字节格式在表里出现一次就够"。
    /// </remarks>
    public static bool EnsureRegistered(string kind, Encode encode, Decode decode)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        ArgumentNullException.ThrowIfNull(encode);
        ArgumentNullException.ThrowIfNull(decode);

        lock (Gate)
        {
            return Entries.TryAdd(kind, (encode, decode));
        }
    }

    /// <summary>某个 kind 是否已注册。</summary>
    /// <param name="kind">线上的判别标记。</param>
    /// <returns>已注册为真。</returns>
    /// <remarks>
    /// <b>给"插件装载时注册一次"的调用方用的幂等闸。</b> 这张表是进程级、注册对重名 fail-loud；
    /// 而插件在 HMR 重载时会再构造一遍服务——没有这条查询，第二次装载要么整插件起不来、
    /// 要么得吞掉 <see cref="ArgumentException"/> 假装成功。两种都不对：前者让重载失败，
    /// 后者掩盖真正的重名。先查再注册，语义是"这份字节格式只要在表里一次就够了"。
    /// </remarks>
    public static bool IsRegistered(string kind)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        lock (Gate)
        {
            return Entries.ContainsKey(kind);
        }
    }

    /// <summary>按来源自己的 kind 查编码器；未注册时返回 <see langword="false"/>。</summary>
    public static bool TryEncode(MessageSource source, out SessionJsonObject json)
    {
        ArgumentNullException.ThrowIfNull(source);

        (Encode Encode, Decode Decode) entry;
        lock (Gate)
        {
            if (!Entries.TryGetValue(source.Kind, out entry))
            {
                json = null!;
                return false;
            }
        }

        json = entry.Encode(source);
        return json is not null;
    }

    /// <summary>按 kind 查解码器；未注册或解码器认不出时返回 <see langword="false"/>。</summary>
    public static bool TryDecode(
        string kind, SessionJsonObject declared, MessageSourceForm? form, out MessageSource source)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        ArgumentNullException.ThrowIfNull(declared);

        (Encode Encode, Decode Decode) entry;
        lock (Gate)
        {
            if (!Entries.TryGetValue(kind, out entry))
            {
                source = null!;
                return false;
            }
        }

        if (entry.Decode(declared, form) is { } decoded)
        {
            source = decoded;
            return true;
        }

        source = null!;
        return false;
    }

    /// <summary>清空注册表（仅供判据隔离使用）。</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            Entries.Clear();
        }
    }
}
