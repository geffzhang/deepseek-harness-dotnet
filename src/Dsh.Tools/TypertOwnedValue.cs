namespace Dsh.Tools;

/// <summary>
/// 一次调用拥有的值（上游 <c>typert/protocol/src/owned-value.ts</c>）：
/// 调用方拿到值，但清理动作的所有权属于这次调用。
/// </summary>
/// <remarks>
/// <b>⚠️ 判别走接口＋标记，不是具体类型。</b> 上游用 <c>Symbol.for('dsh.typert.owned-value')</c>
/// 让**独立打包的 Context provider 与 Gateway** 拿到同一个全局注册符号，所以
/// "另一个 bundle 造的 owned value" 也必须被认出。C# 没有 <c>Symbol.for</c>，但同一接口
/// 就是跨 bundle 的共享身份：判别只看 <see cref="IsTypertOwnedValue"/> 接口与标记严格为
/// <see langword="true"/>，不看是不是 <see cref="OwnedValue{T}"/> 这个具体类。
/// </remarks>
public interface ITypertOwnedValue : IDisposable
{
    /// <summary>共享标记；必须是 <see langword="true"/> 才算 owned。</summary>
    bool OwnedValueMarker { get; }

    /// <summary>借来的载荷本身（不改、不包装）。</summary>
    object Value { get; }
}

/// <summary>owned-value 的共享标记名与判别（上游 <c>TYPERT_OWNED_VALUE</c> ＋ <c>isTypertOwnedValue</c>）。</summary>
public static class TypertOwnedValues
{
    /// <summary>上游 <c>TYPERT_OWNED_VALUE</c> 的标记名（C# 里作诊断用，判别不靠字符串）。</summary>
    public const string MarkerName = "dsh.typert.owned-value";

    /// <summary>
    /// 判别一个 resolver 结果是否携带调用级清理。
    /// </summary>
    /// <param name="value">待判的任意结果。</param>
    /// <returns>实现 <see cref="ITypertOwnedValue"/> 且 <see cref="ITypertOwnedValue.OwnedValueMarker"/>
    /// 严格为 <see langword="true"/> 时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 只看接口不够。</b> 上游还要求 <c>value[MARKER] === true</c>——标记键在场但值为
    /// <see langword="false"/> 的不算（"假标记"）。同样，<see langword="null"/>、数字、普通对象、
    /// 只实现接口但标记为 false 的都要拒。借来的值不带所有权，误判会让调用方释放不属于它的资源。
    /// </remarks>
    public static bool IsOwned(object? value) =>
        value is ITypertOwnedValue owned && owned.OwnedValueMarker;
}

/// <summary>
/// 把借来的载荷与一次幂等释放配对（上游 <c>typertOwnedValue</c>）。
/// </summary>
/// <typeparam name="T">载荷类型。</typeparam>
/// <param name="value">调用拿到的载荷。</param>
/// <param name="release">非抛的同步释放，最多调用一次。</param>
/// <returns>可被 <see cref="IsTypertOwnedValue"/> 认出的 owned 包装。</returns>
/// <remarks>
/// <b>⚠️ 释放必须幂等。</b> 调用可能在显式 dispose 之后又被 <c>using</c> 作用域再 dispose 一次；
/// 重复释放会二次关句柄/二次回收。第一次把 <c>_active</c> 翻成 false 之后，后续 dispose
/// 直接返回，不调 <paramref name="release"/>。
/// </remarks>
public sealed class OwnedValue<T>(T value, Action release) : ITypertOwnedValue
{
    private bool _active = true;

    /// <inheritdoc />
    public bool OwnedValueMarker => true;

    /// <summary>借来的载荷原样返回。</summary>
    public T Value => value;

    /// <inheritdoc />
    object ITypertOwnedValue.Value => value!;

    /// <summary>释放一次；后续调用是空操作。</summary>
    public void Dispose()
    {
        if (!_active)
        {
            return;
        }

        _active = false;
        release();
    }
}
